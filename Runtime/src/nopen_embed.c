#include "nopen_embed.h"

#include "napp_loader.h"
#include "napp_native.h"
#include "napp_verifier.h"
#include "napp_vm.h"

#include <inttypes.h>
#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* Built-in std native provider hooks (defined in nopen_std_native.c). */
typedef void (*nopen_std_stdout_hook_t)(void *user_data, const uint8_t *utf8, size_t len);
typedef size_t (*nopen_std_stdin_hook_t)(void *user_data, uint8_t *buf, size_t cap);
extern void nopen_std_native_set_io_hooks_ex(nopen_std_stdout_hook_t on_stdout,
                                             nopen_std_stdout_hook_t on_stdout_raw,
                                             nopen_std_stdin_hook_t on_stdin,
                                             void *user_data);
extern const np_module_v1 *NP_CALL nopen_native_v1(void);

#define EMBED_MAX_LIBS   64u
#define EMBED_MAX_GRANTS 64u

typedef struct {
    char    *host_root;
    char    *path;
    uint32_t granted_mask;
} embed_grant_t;

struct nopen_runtime {
    nopen_embed_callbacks_t cb;
    uint64_t                max_steps;
    size_t                  max_arena_bytes;
    uint32_t                max_frames;

    bool                    has_app;
    napp_package_t          app_pkg;
    napp_verified_t         app_ver;

    napp_package_t          lib_pkgs[EMBED_MAX_LIBS];
    napp_verified_t         lib_vers[EMBED_MAX_LIBS];
    uint32_t                lib_count;

    embed_grant_t           grants[EMBED_MAX_GRANTS];
    uint32_t                grant_count;

    napp_native_registry_t  native_reg;
    bool                    builtin_std_native;
    nopen_std_stdout_hook_t on_stdout_raw;

    atomic_bool             cancel_requested;

    int                     last_status;
    nopen_embed_error_code  last_code;
    uint32_t                last_source_line;
    char                    last_error[512];
};

static void embed_clear_error(nopen_runtime_t *rt) {
    if (!rt) return;
    rt->last_status = (int)NP_OK;
    rt->last_code = NOPEN_EMBED_ERROR_NONE;
    rt->last_source_line = 0;
    rt->last_error[0] = '\0';
}

static void embed_report_diag(nopen_runtime_t *rt, const mvp_diag_t *diag) {
    if (!rt || !diag) return;
    rt->last_status = (int)diag->abi_status;
    rt->last_source_line = diag->source_line;
    rt->last_code = diag->proto_diag == MVP_PROTO_TIMEOUT ? NOPEN_EMBED_ERROR_STEP_LIMIT :
                    diag->proto_diag == MVP_PROTO_VERIFY_LIMIT ? NOPEN_EMBED_ERROR_VERIFY_LIMIT :
                    NOPEN_EMBED_ERROR_OTHER;
    snprintf(rt->last_error, sizeof(rt->last_error), "%s", diag->message);
    if (rt->cb.on_error) {
        rt->cb.on_error(rt->cb.user_data,
                        (int)diag->abi_status,
                        diag->has_pc ? diag->func_index : 0u,
                        diag->has_pc ? diag->pc : 0u,
                        rt->last_error);
    }
}

static void embed_report_msg(nopen_runtime_t *rt, np_status st, const char *msg) {
    if (!rt) return;
    rt->last_status = (int)st;
    rt->last_code = NOPEN_EMBED_ERROR_OTHER;
    rt->last_source_line = 0;
    snprintf(rt->last_error, sizeof(rt->last_error), "%s", msg ? msg : "error");
    if (rt->cb.on_error) {
        rt->cb.on_error(rt->cb.user_data, (int)st, 0u, 0u, rt->last_error);
    }
}

/* Dynamic UTF-8 buffer for formatting published `tut` values for host callback. */
typedef struct {
    char  *data;
    size_t len;
    size_t cap;
} strbuf_t;

static bool sb_append(strbuf_t *sb, const char *s, size_t n) {
    if (sb->len + n + 1u > sb->cap) {
        size_t ncap = sb->cap == 0u ? 128u : sb->cap * 2u;
        while (ncap < sb->len + n + 1u) ncap *= 2u;
        char *p = (char *)realloc(sb->data, ncap);
        if (!p) return false;
        sb->data = p;
        sb->cap = ncap;
    }
    if (n > 0u) memcpy(sb->data + sb->len, s, n);
    sb->len += n;
    sb->data[sb->len] = '\0';
    return true;
}

static bool sb_append_cstr(strbuf_t *sb, const char *s) {
    return sb_append(sb, s, strlen(s));
}

static bool format_val_view(const napp_val_view_t *v, strbuf_t *sb) {
    char tmp[64];
    switch (v->raw.tag) {
        case NP_TAG_NULL:
            return sb_append_cstr(sb, "null");
        case NP_TAG_INT: {
            int n = snprintf(tmp, sizeof(tmp), "%" PRId64, (int64_t)v->raw.bits);
            return n > 0 && sb_append(sb, tmp, (size_t)n);
        }
        case NP_TAG_BYTE: {
            int n = snprintf(tmp, sizeof(tmp), "0x%02x", (unsigned)(v->raw.bits & 0xFFu));
            return n > 0 && sb_append(sb, tmp, (size_t)n);
        }
        case NP_TAG_CHAR: {
            int n = snprintf(tmp, sizeof(tmp), "U+%04" PRIX64, v->raw.bits);
            return n > 0 && sb_append(sb, tmp, (size_t)n);
        }
        case NP_TAG_DEC: {
            double d = 0.0;
            memcpy(&d, &v->raw.bits, sizeof(double));
            int n = snprintf(tmp, sizeof(tmp), "%.17g", d);
            return n > 0 && sb_append(sb, tmp, (size_t)n);
        }
        case NP_TAG_TEXT:
            return sb_append(sb, (const char *)v->text_bytes, v->text_len);
        case NP_TAG_LIST:
            if (!sb_append_cstr(sb, "[")) return false;
            for (uint32_t i = 0; i < v->list_len; i++) {
                if (i > 0u && !sb_append_cstr(sb, ", ")) return false;
                if (!format_val_view(&v->list_items[i], sb)) return false;
            }
            return sb_append_cstr(sb, "]");
        case NP_TAG_REF: {
            int n = snprintf(tmp, sizeof(tmp), "ref(mask=0x%x)", v->ref_effective_mask);
            return n > 0 && sb_append(sb, tmp, (size_t)n);
        }
        default: {
            int n = snprintf(tmp, sizeof(tmp), "tag%u", v->raw.tag);
            return n > 0 && sb_append(sb, tmp, (size_t)n);
        }
    }
}

NOPEN_EMBED_API nopen_runtime_t *nopen_embed_create(const nopen_embed_callbacks_t *callbacks) {
    nopen_runtime_t *rt = (nopen_runtime_t *)calloc(1u, sizeof(nopen_runtime_t));
    if (!rt) return NULL;
    if (callbacks) rt->cb = *callbacks;
    rt->max_steps = NAPP_DEFAULT_MAX_STEPS;
    rt->max_arena_bytes = NAPP_DEFAULT_MAX_ARENA_BYTES;
    rt->max_frames = 256u;
    atomic_init(&rt->cancel_requested, false);
    napp_native_registry_init(&rt->native_reg);
    embed_clear_error(rt);
    return rt;
}

NOPEN_EMBED_API void nopen_embed_destroy(nopen_runtime_t *rt) {
    if (!rt) return;
    napp_native_registry_free(&rt->native_reg);
    for (uint32_t i = 0; i < rt->lib_count; i++) {
        napp_verified_free(&rt->lib_vers[i]);
        napp_package_free(&rt->lib_pkgs[i]);
    }
    if (rt->has_app) {
        napp_verified_free(&rt->app_ver);
        napp_package_free(&rt->app_pkg);
    }
    for (uint32_t i = 0; i < rt->grant_count; i++) {
        free(rt->grants[i].host_root);
        free(rt->grants[i].path);
    }
    free(rt);
}

NOPEN_EMBED_API void nopen_embed_set_limits(nopen_runtime_t *rt,
                                            uint64_t max_steps,
                                            size_t max_arena_bytes,
                                            uint32_t max_frames) {
    if (!rt) return;
    if (max_steps > 0ULL) rt->max_steps = max_steps;
    if (max_arena_bytes > 0u) rt->max_arena_bytes = max_arena_bytes;
    if (max_frames > 0u) rt->max_frames = max_frames;
}

static char *dup_cstr(const char *s) {
    if (!s) return NULL;
    size_t n = strlen(s);
    char *p = (char *)malloc(n + 1u);
    if (p) memcpy(p, s, n + 1u);
    return p;
}

NOPEN_EMBED_API bool nopen_embed_allow_policy(nopen_runtime_t *rt,
                                              const char *host_root,
                                              const char *path,
                                              uint32_t granted_mask) {
    if (!rt || !host_root || !host_root[0]) {
        embed_report_msg(rt, NP_E_PERMISSION, "Invalid policy host_root");
        return false;
    }
    if (rt->grant_count >= EMBED_MAX_GRANTS) {
        embed_report_msg(rt, NP_E_RESOURCE, "Maximum embed policy grant count exceeded");
        return false;
    }
    char *rdup = dup_cstr(host_root);
    char *pdup = dup_cstr(path ? path : "");
    if (!rdup || !pdup) {
        free(rdup);
        free(pdup);
        embed_report_msg(rt, NP_E_RESOURCE, "OOM allocating policy grant");
        return false;
    }
    embed_grant_t *g = &rt->grants[rt->grant_count++];
    g->host_root = rdup;
    g->path = pdup;
    g->granted_mask = granted_mask;
    embed_clear_error(rt);
    return true;
}

static bool embed_install_app(nopen_runtime_t *rt, napp_package_t *pkg, mvp_diag_t *diag) {
    if (pkg->is_library) {
        napp_package_free(pkg);
        embed_report_msg(rt, NP_E_LINK, "Expected NAPP entry package, got NNBL library");
        return false;
    }
    napp_verified_t ver;
    napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
    if (!napp_verify_package(pkg, &vopts, &ver, diag)) {
        napp_package_free(pkg);
        embed_report_diag(rt, diag);
        return false;
    }
    if (rt->has_app) {
        napp_verified_free(&rt->app_ver);
        napp_package_free(&rt->app_pkg);
    }
    rt->app_pkg = *pkg;
    rt->app_ver = ver;
    rt->has_app = true;
    embed_clear_error(rt);
    return true;
}

NOPEN_EMBED_API bool nopen_embed_load_app_bytes(nopen_runtime_t *rt, const uint8_t *bytes, size_t len) {
    if (!rt || !bytes || len == 0u) {
        embed_report_msg(rt, NP_E_VERIFY, "Empty or NULL .app buffer");
        return false;
    }
    napp_package_t pkg;
    mvp_diag_t diag;
    if (!napp_load_bytes(bytes, len, &pkg, &diag)) {
        embed_report_diag(rt, &diag);
        return false;
    }
    return embed_install_app(rt, &pkg, &diag);
}

NOPEN_EMBED_API bool nopen_embed_load_app_file(nopen_runtime_t *rt, const char *path) {
    if (!rt || !path || !path[0]) {
        embed_report_msg(rt, NP_E_VERIFY, "Invalid .app file path");
        return false;
    }
    napp_package_t pkg;
    mvp_diag_t diag;
    if (!napp_load_file(path, &pkg, &diag)) {
        embed_report_diag(rt, &diag);
        return false;
    }
    return embed_install_app(rt, &pkg, &diag);
}

static bool embed_install_lib(nopen_runtime_t *rt, napp_package_t *pkg, mvp_diag_t *diag) {
    if (!pkg->is_library) {
        napp_package_free(pkg);
        embed_report_msg(rt, NP_E_LINK, "Expected NNBL library package");
        return false;
    }
    if (rt->lib_count >= EMBED_MAX_LIBS) {
        napp_package_free(pkg);
        embed_report_msg(rt, NP_E_RESOURCE, "Maximum embed library count exceeded");
        return false;
    }
    napp_verified_t ver;
    napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
    if (!napp_verify_package(pkg, &vopts, &ver, diag)) {
        napp_package_free(pkg);
        embed_report_diag(rt, diag);
        return false;
    }
    rt->lib_pkgs[rt->lib_count] = *pkg;
    rt->lib_vers[rt->lib_count] = ver;
    rt->lib_count++;
    embed_clear_error(rt);
    return true;
}

NOPEN_EMBED_API bool nopen_embed_add_lib_bytes(nopen_runtime_t *rt, const uint8_t *bytes, size_t len) {
    if (!rt || !bytes || len == 0u) {
        embed_report_msg(rt, NP_E_VERIFY, "Empty or NULL .nbl buffer");
        return false;
    }
    napp_package_t pkg;
    mvp_diag_t diag;
    if (!napp_load_bytes(bytes, len, &pkg, &diag)) {
        embed_report_diag(rt, &diag);
        return false;
    }
    return embed_install_lib(rt, &pkg, &diag);
}

NOPEN_EMBED_API bool nopen_embed_add_lib_file(nopen_runtime_t *rt, const char *path) {
    if (!rt || !path || !path[0]) {
        embed_report_msg(rt, NP_E_VERIFY, "Invalid .nbl file path");
        return false;
    }
    napp_package_t pkg;
    mvp_diag_t diag;
    if (!napp_load_file(path, &pkg, &diag)) {
        embed_report_diag(rt, &diag);
        return false;
    }
    return embed_install_lib(rt, &pkg, &diag);
}

NOPEN_EMBED_API bool nopen_embed_verify_npm2_bytes(nopen_runtime_t *rt, const uint8_t *bytes, size_t len) {
    if (!rt || !bytes || len == 0u) {
        embed_report_msg(rt, NP_E_LINK, "Empty or NULL .npm2 manifest");
        return false;
    }
    napp_npm2_manifest_t m;
    mvp_diag_t diag;
    if (!napp_npm2_parse(bytes, len, &m, &diag)) {
        embed_report_diag(rt, &diag);
        return false;
    }
    napp_npm2_free(&m);
    embed_clear_error(rt);
    return true;
}

NOPEN_EMBED_API bool nopen_embed_load_native_so(nopen_runtime_t *rt,
                                                const char *provider_name,
                                                const char *so_path,
                                                const char *sha256_hex) {
    if (!rt) return false;
    mvp_diag_t diag;
    if (!napp_native_registry_load_so(&rt->native_reg, provider_name, so_path, sha256_hex, NULL, &diag)) {
        embed_report_diag(rt, &diag);
        return false;
    }
    embed_clear_error(rt);
    return true;
}

NOPEN_EMBED_API bool nopen_embed_register_native(nopen_runtime_t *rt, const char *provider,
                                                const np_module_v1 *module, void *host_data) {
    if (!rt || !provider || !module) return false;
    mvp_diag_t diag;
    if (!napp_native_registry_register_static(&rt->native_reg, provider, module, NULL, &diag)) {
        embed_report_diag(rt, &diag);
        return false;
    }
    rt->native_reg.providers[rt->native_reg.count - 1u].host_data = host_data;
    embed_clear_error(rt);
    return true;
}

NOPEN_EMBED_API bool nopen_embed_load_native_with_context(nopen_runtime_t *rt, const char *provider,
                                                         const char *path, const char *sha256_hex,
                                                         void *host_data) {
    if (!nopen_embed_load_native_so(rt, provider, path, sha256_hex)) return false;
    rt->native_reg.providers[rt->native_reg.count - 1u].host_data = host_data;
    return true;
}

NOPEN_EMBED_API bool nopen_embed_cancel_pending(const nopen_runtime_t *rt) {
    return rt && atomic_load_explicit(&rt->cancel_requested, memory_order_acquire);
}

NOPEN_EMBED_API bool nopen_embed_register_builtin_std_native(nopen_runtime_t *rt) {
    if (!rt) return false;
    mvp_diag_t diag;
    if (!napp_native_registry_register_static(&rt->native_reg, "demo", nopen_native_v1(), NULL, &diag)) {
        embed_report_diag(rt, &diag);
        return false;
    }
    rt->builtin_std_native = true;
    embed_clear_error(rt);
    return true;
}

NOPEN_EMBED_API void nopen_embed_set_stdout_raw_callback(
    nopen_runtime_t *rt,
    void (*on_stdout_raw)(void *user_data, const uint8_t *utf8, size_t len)) {
    if (!rt) return;
    rt->on_stdout_raw = on_stdout_raw;
}

NOPEN_EMBED_API void nopen_embed_request_cancel(nopen_runtime_t *rt) {
    if (!rt) return;
    atomic_store_explicit(&rt->cancel_requested, true, memory_order_release);
}

NOPEN_EMBED_API bool nopen_embed_run(nopen_runtime_t *rt, nopen_embed_stats_t *out_stats) {
    if (out_stats) *out_stats = (nopen_embed_stats_t){0};
    if (!rt || !rt->has_app) {
        embed_report_msg(rt, NP_E_VERIFY, "No .app package loaded");
        return false;
    }
    embed_clear_error(rt);
    atomic_store_explicit(&rt->cancel_requested, false, memory_order_release);

    const napp_package_t *lib_ptrs[EMBED_MAX_LIBS];
    const napp_verified_t *ver_by_mod[EMBED_MAX_LIBS + 1u];
    ver_by_mod[0] = &rt->app_ver;
    for (uint32_t i = 0; i < rt->lib_count; i++) {
        lib_ptrs[i] = &rt->lib_pkgs[i];
        ver_by_mod[i + 1u] = &rt->lib_vers[i];
    }

    napp_linked_t linked;
    mvp_diag_t diag;
    if (!napp_link_modules(&rt->app_pkg, lib_ptrs, rt->lib_count, &linked, &diag)) {
        embed_report_diag(rt, &diag);
        return false;
    }

    napp_host_policy_grant_t vm_grants[EMBED_MAX_GRANTS];
    for (uint32_t i = 0; i < rt->grant_count; i++) {
        vm_grants[i].host_root = rt->grants[i].host_root;
        vm_grants[i].path = rt->grants[i].path;
        vm_grants[i].granted_mask = rt->grants[i].granted_mask;
        vm_grants[i].live_epoch_ptr = NULL;
    }

    napp_vm_opts_t vm_opts = {
        rt->max_steps,
        rt->max_arena_bytes,
        rt->max_frames,
        rt->grant_count > 0u ? vm_grants : NULL,
        rt->grant_count,
        rt->native_reg.count > 0u ? &rt->native_reg : NULL,
        &rt->cancel_requested
    };

    if (rt->builtin_std_native)
        nopen_std_native_set_io_hooks_ex(rt->cb.on_stdout, rt->on_stdout_raw, rt->cb.on_stdin_line, rt->cb.user_data);

    napp_vm_output_t out;
    bool ok = napp_vm_run_linked(&linked, ver_by_mod, &vm_opts, &out, &diag);

    if (rt->builtin_std_native)
        nopen_std_native_set_io_hooks_ex(NULL, NULL, NULL, NULL);

    if (!ok) {
        if (out_stats) {
            out_stats->steps_executed = out.steps_executed;
            out_stats->arena_bytes_used = out.arena_bytes_used;
            out_stats->peak_heap_bytes = out.peak_heap_bytes;
            out_stats->gc_collections = out.gc_collections;
            out_stats->gc_bytes_reclaimed = out.gc_bytes_reclaimed;
            out_stats->peak_frames = out.peak_frames;
            out_stats->root_outgoing_count = 0u;
            out_stats->root_incoming_count = 0u;
        }
        embed_report_diag(rt, &diag);
        napp_vm_output_free(&out);
        napp_linked_free(&linked);
        return false;
    }

    if (rt->cb.on_tut) {
        for (uint32_t i = 0; i < out.root_outgoing_count; i++) {
            const napp_tut_record_t *rec = &out.root_outgoing[i];
            napp_val_view_t view;
            view.raw = rec->value;
            view.ref_effective_mask = rec->ref_effective_mask;
            view.text_bytes = rec->text_bytes;
            view.text_len = rec->text_len;
            view.list_items = rec->list_items;
            view.list_len = rec->list_len;
            strbuf_t sb = { NULL, 0u, 0u };
            if (format_val_view(&view, &sb) && sb.data) {
                rt->cb.on_tut(rt->cb.user_data, rec->value.tag,
                              (const uint8_t *)sb.data, sb.len, rec->seq);
            }
            free(sb.data);
        }
    }

    if (out_stats) {
        out_stats->steps_executed = out.steps_executed;
        out_stats->arena_bytes_used = out.arena_bytes_used;
        out_stats->peak_heap_bytes = out.peak_heap_bytes;
        out_stats->gc_collections = out.gc_collections;
        out_stats->gc_bytes_reclaimed = out.gc_bytes_reclaimed;
        out_stats->peak_frames = out.peak_frames;
        out_stats->root_outgoing_count = out.root_outgoing_count;
        out_stats->root_incoming_count = out.root_incoming_count;
    }

    napp_vm_output_free(&out);
    napp_linked_free(&linked);
    return true;
}

NOPEN_EMBED_API int nopen_embed_last_status(const nopen_runtime_t *rt) {
    return rt ? rt->last_status : (int)NP_E_VERIFY;
}

NOPEN_EMBED_API const char *nopen_embed_last_error(const nopen_runtime_t *rt) {
    return rt ? rt->last_error : "NULL runtime";
}


NOPEN_EMBED_API nopen_embed_error_code nopen_embed_last_code(const nopen_runtime_t *rt) {
    return rt ? rt->last_code : NOPEN_EMBED_ERROR_OTHER;
}

NOPEN_EMBED_API uint32_t nopen_embed_last_source_line(const nopen_runtime_t *rt) {
    return rt ? rt->last_source_line : 0;
}

NOPEN_EMBED_API size_t nopen_embed_app_module(const nopen_runtime_t *rt, char *out, size_t capacity) {
    const napp_str_t *name = NULL;
    if (rt && rt->has_app && rt->app_pkg.header.module_name_str < rt->app_pkg.string_count)
        name = &rt->app_pkg.strings[rt->app_pkg.header.module_name_str];
    size_t length = name ? name->length : 0;
    if (out && capacity) {
        size_t count = length < capacity ? length : capacity - 1;
        if (count) memcpy(out, name->bytes, count);
        out[count] = 0;
    }
    return length;
}
