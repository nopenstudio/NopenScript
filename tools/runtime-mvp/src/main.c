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

static void print_value(np_value_t v, FILE *out) {
    switch (v.tag) {
        case NP_TAG_INT:  fprintf(out, "%" PRId64, (int64_t)v.bits); break;
        case NP_TAG_BYTE: fprintf(out, "0x%02x", (unsigned)(v.bits & 0xFFu)); break;
        case NP_TAG_CHAR: fprintf(out, "U+%04" PRIX64, v.bits); break;
        case NP_TAG_DEC:  fprintf(out, "dec(0x%016" PRIx64 ")", v.bits); break;
        case NP_TAG_LIST: fprintf(out, "[]"); break;
        default:          fprintf(out, "tag%u(0x%" PRIx64 ")", v.tag, v.bits); break;
    }
}

static void print_tut_list(const napp_tut_record_t *recs, uint32_t count, FILE *out) {
    fputc('[', out);
    for (uint32_t i = 0; i < count; i++) {
        if (i > 0u) fputs(", ", out);
        print_value(recs[i].value, out);
    }
    fputc(']', out);
}

static void usage(FILE *out) {
    fprintf(out,
            "Usage:\n"
            "  napp_mvp disasm <file.app>\n"
            "  napp_mvp verify [--abi-only] [--max-verify-steps N] <file.app>\n"
            "  napp_mvp run [--max-steps N] [--max-arena BYTES] <file.app>\n");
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

    for (int i = 2; i < argc; i++) {
        if (strcmp(argv[i], "--abi-only") == 0) {
            abi_only = true;
        } else if (strcmp(argv[i], "--max-steps") == 0 && i + 1 < argc) {
            max_steps = strtoull(argv[++i], NULL, 10);
        } else if (strcmp(argv[i], "--max-arena") == 0 && i + 1 < argc) {
            max_arena = (size_t)strtoull(argv[++i], NULL, 10);
        } else if (strcmp(argv[i], "--max-verify-steps") == 0 && i + 1 < argc) {
            max_vsteps = strtoull(argv[++i], NULL, 10);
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

    if (strcmp(cmd, "verify") == 0) {
        printf("VERIFY_OK: funcs=%u code=%u verify_steps=%" PRIu64 " mvp_admitted=%s\n",
               pkg.func_count, pkg.code_count, ver.verify_steps_used,
               ver.mvp_admitted ? "true" : "false");
        for (uint32_t pc = 0; pc < pkg.code_count; pc++) {
            if (ver.proven_call_targets[pc] != NAPP_NONE) {
                printf("  PROVEN_CALL_REF: pc=%u -> FUNC[%u] (slot=%u)\n",
                       pc, ver.proven_call_targets[pc], ver.proven_call_slots[pc]);
            }
        }
        napp_verified_free(&ver);
        napp_package_free(&pkg);
        return 0;
    }

    if (strcmp(cmd, "run") == 0) {
        napp_vm_opts_t vm_opts = { max_steps, max_arena, 256u };
        napp_vm_output_t out;
        if (!napp_vm_run(&pkg, &ver, &vm_opts, &out, &diag)) {
            print_diag(&diag, stderr);
            napp_vm_output_free(&out);
            napp_verified_free(&ver);
            napp_package_free(&pkg);
            return (diag.proto_diag == MVP_PROTO_TIMEOUT) ? 30 :
                   (diag.proto_diag == MVP_PROTO_OOM) ? 31 : 12;
        }
        printf("RUN_OK: steps=%" PRIu64 " arena_bytes=%zu peak_frames=%u\n",
               out.steps_executed, out.arena_bytes_used, out.peak_frames);
        printf("ROOT_OUTGOING: ");
        print_tut_list(out.root_outgoing, out.root_outgoing_count, stdout);
        printf("\nROOT_INCOMING: ");
        print_tut_list(out.root_incoming, out.root_incoming_count, stdout);
        printf("\n");
        for (uint32_t i = 0; i < out.callee_count; i++) {
            printf("CALLEE_OUTGOING[func=%u inv=%" PRIu64 "]: ",
                   out.callees[i].func_idx, out.callees[i].invocation);
            print_tut_list(out.callees[i].outgoing, out.callees[i].outgoing_count, stdout);
            printf("\n");
        }
        napp_vm_output_free(&out);
        napp_verified_free(&ver);
        napp_package_free(&pkg);
        return 0;
    }

    fprintf(stderr, "Unknown command: %s\n", cmd);
    usage(stderr);
    napp_verified_free(&ver);
    napp_package_free(&pkg);
    return 2;
}
