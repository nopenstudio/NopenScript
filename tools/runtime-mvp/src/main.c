#include "napp_disasm.h"
#include "napp_loader.h"
#include "napp_verifier.h"
#include "napp_vm.h"

#include <inttypes.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static void print_diag(const mvp_diag_t *d, FILE *out) {
    fprintf(out, "DIAG: abi=%s(%d) proto=%s",
            np_status_name(d->abi_status), (int)d->abi_status,
            mvp_proto_diag_name(d->proto_diag));
    if (d->has_offset) fprintf(out, " offset=0x%" PRIx64 "(%" PRIu64 ")", d->byte_offset, d->byte_offset);
    if (d->has_pc) fprintf(out, " func=%u pc=%u", d->func_index, d->pc);
    fprintf(out, " msg=%s\n", d->message);
}

static void print_escaped_text(const uint8_t *bytes, uint32_t len, FILE *out) {
    fputc('"', out);
    for (uint32_t i = 0; i < len; i++) {
        uint8_t c = bytes[i];
        if (c == '"' || c == '\\') {
            fputc('\\', out);
            fputc((int)c, out);
        } else if (c == '\n') {
            fputs("\\n", out);
        } else if (c == '\r') {
            fputs("\\r", out);
        } else if (c == '\t') {
            fputs("\\t", out);
        } else if (c < 0x20u || c == 0x7Fu) {
            fprintf(out, "\\x%02x", (unsigned)c);
        } else {
            fputc((int)c, out);
        }
    }
    fputc('"', out);
}

static void print_val_view(const napp_val_view_t *v, FILE *out) {
    switch (v->raw.tag) {
        case NP_TAG_NULL:
            fputs("null", out);
            break;
        case NP_TAG_INT:
            fprintf(out, "%" PRId64, (int64_t)v->raw.bits);
            break;
        case NP_TAG_BYTE:
            fprintf(out, "0x%02x", (unsigned)(v->raw.bits & 0xFFu));
            break;
        case NP_TAG_CHAR:
            fprintf(out, "U+%04" PRIX64, v->raw.bits);
            break;
        case NP_TAG_DEC: {
            double d = 0.0;
            memcpy(&d, &v->raw.bits, sizeof(double));
            fprintf(out, "%.17g", d);
            break;
        }
        case NP_TAG_TEXT:
            print_escaped_text(v->text_bytes, v->text_len, out);
            break;
        case NP_TAG_LIST:
            fputc('[', out);
            for (uint32_t i = 0; i < v->list_len; i++) {
                if (i > 0u) fputs(", ", out);
                print_val_view(&v->list_items[i], out);
            }
            fputc(']', out);
            break;
        case NP_TAG_REF:
            fprintf(out, "ref(mask=0x%x)", v->ref_effective_mask);
            break;
        default:
            fprintf(out, "tag%u(0x%" PRIx64 ")", v->raw.tag, v->raw.bits);
            break;
    }
}

static void print_tut_record(const napp_tut_record_t *rec, FILE *out) {
    napp_val_view_t view;
    view.raw = rec->value;
    view.ref_effective_mask = rec->ref_effective_mask;
    view.text_bytes = rec->text_bytes;
    view.text_len = rec->text_len;
    view.list_items = rec->list_items;
    view.list_len = rec->list_len;
    print_val_view(&view, out);
}

static void print_tut_list(const napp_tut_record_t *recs, uint32_t count, FILE *out) {
    fputc('[', out);
    for (uint32_t i = 0; i < count; i++) {
        if (i > 0u) fputs(", ", out);
        print_tut_record(&recs[i], out);
    }
    fputc(']', out);
}

static void usage(FILE *out) {
    fprintf(out,
            "Usage:\n"
            "  napp_mvp disasm <file.app|file.nbl>\n"
            "  napp_mvp verify [--abi-only] [--max-verify-steps N] [--lib <lib.nbl>]... <file.app|file.nbl>\n"
            "  napp_mvp run [--max-steps N] [--max-arena BYTES] [--lib <lib.nbl>]... [--allow-policy root:path:mask]... <file.app>\n");
}

#define CLI_MAX_LIBS   64u
#define CLI_MAX_GRANTS 64u

static bool parse_policy_grant(char *arg, napp_host_policy_grant_t *out) {
    char *c1 = strchr(arg, ':');
    if (!c1) return false;
    char *c2 = strchr(c1 + 1, ':');
    if (!c2) return false;
    *c1 = '\0';
    *c2 = '\0';
    char *endp = NULL;
    unsigned long mask = strtoul(c2 + 1, &endp, 0);
    if (!endp || *endp != '\0') return false;
    out->host_root = arg;
    out->path = c1 + 1;
    out->granted_mask = (uint32_t)mask;
    return true;
}

int main(int argc, char **argv) {
    if (argc < 3) {
        usage(stderr);
        return 2;
    }
    const char *cmd = argv[1];
    bool abi_only = false;
    uint64_t max_steps = NAPP_DEFAULT_MAX_STEPS;
    size_t max_arena = NAPP_DEFAULT_MAX_ARENA_BYTES;
    uint64_t max_vsteps = NAPP_DEFAULT_VERIFY_BUDGET;
    const char *path = NULL;
    const char *lib_paths[CLI_MAX_LIBS];
    uint32_t lib_count = 0u;
    napp_host_policy_grant_t grants[CLI_MAX_GRANTS];
    uint32_t grant_count = 0u;

    for (int i = 2; i < argc; i++) {
        if (strcmp(argv[i], "--abi-only") == 0) {
            abi_only = true;
        } else if (strcmp(argv[i], "--max-steps") == 0 && i + 1 < argc) {
            max_steps = strtoull(argv[++i], NULL, 10);
        } else if (strcmp(argv[i], "--max-arena") == 0 && i + 1 < argc) {
            max_arena = (size_t)strtoull(argv[++i], NULL, 10);
        } else if (strcmp(argv[i], "--max-verify-steps") == 0 && i + 1 < argc) {
            max_vsteps = strtoull(argv[++i], NULL, 10);
        } else if (strcmp(argv[i], "--lib") == 0 && i + 1 < argc) {
            if (lib_count >= CLI_MAX_LIBS) {
                fprintf(stderr, "Too many --lib arguments (max %u)\n", CLI_MAX_LIBS);
                return 2;
            }
            lib_paths[lib_count++] = argv[++i];
        } else if (strcmp(argv[i], "--allow-policy") == 0 && i + 1 < argc) {
            if (grant_count >= CLI_MAX_GRANTS) {
                fprintf(stderr, "Too many --allow-policy arguments (max %u)\n", CLI_MAX_GRANTS);
                return 2;
            }
            if (!parse_policy_grant(argv[++i], &grants[grant_count])) {
                fprintf(stderr, "Invalid --allow-policy format (expected root:path:mask)\n");
                return 2;
            }
            grant_count++;
        } else if (argv[i][0] == '-') {
            fprintf(stderr, "Unknown option: %s\n", argv[i]);
            usage(stderr);
            return 2;
        } else {
            path = argv[i];
        }
    }
    if (!path) {
        usage(stderr);
        return 2;
    }

    napp_package_t pkg;
    mvp_diag_t diag;
    if (!napp_load_file(path, &pkg, &diag)) {
        print_diag(&diag, stderr);
        return 10;
    }

    if (strcmp(cmd, "disasm") == 0) {
        napp_disasm_package(&pkg, stdout);
        napp_package_free(&pkg);
        return 0;
    }

    napp_verify_opts_t vopts = { max_vsteps, !abi_only };
    napp_verified_t ver;
    if (!napp_verify_package(&pkg, &vopts, &ver, &diag)) {
        print_diag(&diag, stderr);
        napp_package_free(&pkg);
        return (diag.proto_diag == MVP_PROTO_UNSUPPORTED_MVP) ? 20 : 11;
    }

    napp_package_t lib_pkgs[CLI_MAX_LIBS];
    napp_verified_t lib_vers[CLI_MAX_LIBS];
    const napp_package_t *lib_pkg_ptrs[CLI_MAX_LIBS];
    const napp_verified_t *ver_by_mod[CLI_MAX_LIBS + 1u];
    uint32_t loaded_libs = 0u;
    uint32_t verified_libs = 0u;
    ver_by_mod[0] = &ver;

    for (uint32_t i = 0; i < lib_count; i++) {
        if (!napp_load_file(lib_paths[i], &lib_pkgs[i], &diag)) {
            print_diag(&diag, stderr);
            for (uint32_t j = 0; j < verified_libs; j++) napp_verified_free(&lib_vers[j]);
            for (uint32_t j = 0; j < loaded_libs; j++) napp_package_free(&lib_pkgs[j]);
            napp_verified_free(&ver);
            napp_package_free(&pkg);
            return 10;
        }
        loaded_libs++;
        if (!napp_verify_package(&lib_pkgs[i], &vopts, &lib_vers[i], &diag)) {
            print_diag(&diag, stderr);
            int rc = (diag.proto_diag == MVP_PROTO_UNSUPPORTED_MVP) ? 20 : 11;
            for (uint32_t j = 0; j < verified_libs; j++) napp_verified_free(&lib_vers[j]);
            for (uint32_t j = 0; j < loaded_libs; j++) napp_package_free(&lib_pkgs[j]);
            napp_verified_free(&ver);
            napp_package_free(&pkg);
            return rc;
        }
        verified_libs++;
        lib_pkg_ptrs[i] = &lib_pkgs[i];
        ver_by_mod[i + 1u] = &lib_vers[i];
    }

    if (strcmp(cmd, "verify") == 0) {
        if (!pkg.is_library && lib_count > 0u) {
            napp_linked_t linked;
            if (!napp_link_modules(&pkg, lib_pkg_ptrs, lib_count, &linked, &diag)) {
                print_diag(&diag, stderr);
                for (uint32_t j = 0; j < verified_libs; j++) napp_verified_free(&lib_vers[j]);
                for (uint32_t j = 0; j < loaded_libs; j++) napp_package_free(&lib_pkgs[j]);
                napp_verified_free(&ver);
                napp_package_free(&pkg);
                return 13;
            }
            napp_linked_free(&linked);
        }
        printf("VERIFY_OK: kind=%s funcs=%u code=%u libs=%u verify_steps=%" PRIu64 " mvp_admitted=%s\n",
               pkg.is_library ? "NNBL" : "NAPP",
               pkg.func_count, pkg.code_count, lib_count, ver.verify_steps_used,
               ver.mvp_admitted ? "true" : "false");
        for (uint32_t pc = 0; pc < pkg.code_count; pc++) {
            if (ver.proven_call_targets[pc] != NAPP_NONE) {
                printf("  PROVEN_CALL_REF: pc=%u -> FUNC[%u] (slot=%u)\n",
                       pc, ver.proven_call_targets[pc], ver.proven_call_slots[pc]);
            }
        }
        for (uint32_t j = 0; j < verified_libs; j++) napp_verified_free(&lib_vers[j]);
        for (uint32_t j = 0; j < loaded_libs; j++) napp_package_free(&lib_pkgs[j]);
        napp_verified_free(&ver);
        napp_package_free(&pkg);
        return 0;
    }

    if (strcmp(cmd, "run") == 0) {
        if (pkg.is_library) {
            fprintf(stderr, "Cannot execute an NNBL library directly; pass it via --lib to a NAPP entry package.\n");
            for (uint32_t j = 0; j < verified_libs; j++) napp_verified_free(&lib_vers[j]);
            for (uint32_t j = 0; j < loaded_libs; j++) napp_package_free(&lib_pkgs[j]);
            napp_verified_free(&ver);
            napp_package_free(&pkg);
            return 13;
        }
        napp_linked_t linked;
        if (!napp_link_modules(&pkg, lib_pkg_ptrs, lib_count, &linked, &diag)) {
            print_diag(&diag, stderr);
            for (uint32_t j = 0; j < verified_libs; j++) napp_verified_free(&lib_vers[j]);
            for (uint32_t j = 0; j < loaded_libs; j++) napp_package_free(&lib_pkgs[j]);
            napp_verified_free(&ver);
            napp_package_free(&pkg);
            return 13;
        }
        napp_vm_opts_t vm_opts = { max_steps, max_arena, 256u,
                                   grant_count > 0u ? grants : NULL, grant_count };
        napp_vm_output_t out;
        if (!napp_vm_run_linked(&linked, ver_by_mod, &vm_opts, &out, &diag)) {
            print_diag(&diag, stderr);
            int rc = (diag.proto_diag == MVP_PROTO_TIMEOUT) ? 30 :
                     (diag.proto_diag == MVP_PROTO_OOM) ? 31 : 12;
            napp_vm_output_free(&out);
            napp_linked_free(&linked);
            for (uint32_t j = 0; j < verified_libs; j++) napp_verified_free(&lib_vers[j]);
            for (uint32_t j = 0; j < loaded_libs; j++) napp_package_free(&lib_pkgs[j]);
            napp_verified_free(&ver);
            napp_package_free(&pkg);
            return rc;
        }
        printf("RUN_OK: steps=%" PRIu64 " arena_bytes=%zu peak_heap=%zu gc_runs=%" PRIu64 " gc_reclaimed=%" PRIu64 " peak_frames=%u\n",
               out.steps_executed, out.arena_bytes_used, out.peak_heap_bytes,
               out.gc_collections, out.gc_bytes_reclaimed, out.peak_frames);
        printf("ROOT_OUTGOING: ");
        print_tut_list(out.root_outgoing, out.root_outgoing_count, stdout);
        printf("\nROOT_INCOMING: ");
        print_tut_list(out.root_incoming, out.root_incoming_count, stdout);
        printf("\n");
        for (uint32_t i = 0; i < out.callee_count; i++) {
            if (out.callees[i].mod_idx != 0u) {
                printf("CALLEE_OUTGOING[mod=%u func=%u inv=%" PRIu64 "]: ",
                       out.callees[i].mod_idx, out.callees[i].func_idx, out.callees[i].invocation);
            } else {
                printf("CALLEE_OUTGOING[func=%u inv=%" PRIu64 "]: ",
                       out.callees[i].func_idx, out.callees[i].invocation);
            }
            print_tut_list(out.callees[i].outgoing, out.callees[i].outgoing_count, stdout);
            printf("\n");
        }
        napp_vm_output_free(&out);
        napp_linked_free(&linked);
        for (uint32_t j = 0; j < verified_libs; j++) napp_verified_free(&lib_vers[j]);
        for (uint32_t j = 0; j < loaded_libs; j++) napp_package_free(&lib_pkgs[j]);
        napp_verified_free(&ver);
        napp_package_free(&pkg);
        return 0;
    }

    fprintf(stderr, "Unknown command: %s\n", cmd);
    usage(stderr);
    for (uint32_t j = 0; j < verified_libs; j++) napp_verified_free(&lib_vers[j]);
    for (uint32_t j = 0; j < loaded_libs; j++) napp_package_free(&lib_pkgs[j]);
    napp_verified_free(&ver);
    napp_package_free(&pkg);
    return 2;
}
