/*
 * NopenScript Embeddable Runtime C API
 *
 * Concurrency & I/O Hook Contract:
 * - Built-in `std_native` I/O hooks (`on_stdout`, `on_stdin_line`) are wired via process-global
 *   state while `nopen_embed_run()` is active. Hosts MUST NOT run multiple `nopen_embed_run()`
 *   calls concurrently in the same process when using built-in `std_native` I/O hooks
 *   (single-concurrent execution per process).
 * - `nopen_embed_request_cancel(rt)` is thread-safe (atomic) and may be invoked from a separate
 *   UI/control thread (e.g., Android Stop button) to cleanly cancel an active `nopen_embed_run()`.
 */
#ifndef NOPEN_EMBED_H
#define NOPEN_EMBED_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#if defined(_WIN32)
#  if defined(NOPEN_EMBED_BUILDING_DLL)
#    define NOPEN_EMBED_API __declspec(dllexport)
#  elif defined(NOPEN_EMBED_USE_DLL)
#    define NOPEN_EMBED_API __declspec(dllimport)
#  else
#    define NOPEN_EMBED_API
#  endif
#else
#  define NOPEN_EMBED_API __attribute__((visibility("default")))
#endif

typedef struct nopen_runtime nopen_runtime_t;
struct np_module_v1;

/* Host callbacks invoked by an embedded NopenScript Runtime instance (no subprocess needed). */
typedef struct {
    /* Called when a native output verb (e.g. demo.yazdır / demo.sayı_yazdır) writes UTF-8 text. */
    void (*on_stdout)(void *user_data, const uint8_t *utf8, size_t len);

    /* Called once per published ROOT_OUTGOING `tut` event on successful completion. */
    void (*on_tut)(void *user_data, uint32_t value_tag, const uint8_t *formatted_utf8, size_t len, uint64_t seq);

    /* Called on any load, verify, link, permission, or runtime error. */
    void (*on_error)(void *user_data, int abi_status, uint32_t func_index, uint32_t pc, const char *message);

    /* Called by demo.satir_oku to read a UTF-8 input line from host UI / stdin into buf[0..cap]. */
    size_t (*on_stdin_line)(void *user_data, uint8_t *buf, size_t cap);

    void *user_data;
} nopen_embed_callbacks_t;

typedef struct {
    uint64_t steps_executed;
    size_t   arena_bytes_used;
    size_t   peak_heap_bytes;
    uint64_t gc_collections;
    uint64_t gc_bytes_reclaimed;
    uint32_t peak_frames;
    uint32_t root_outgoing_count;
    uint32_t root_incoming_count;
} nopen_embed_stats_t;

/* Create/destroy an isolated embeddable runtime instance. */
NOPEN_EMBED_API nopen_runtime_t *nopen_embed_create(const nopen_embed_callbacks_t *callbacks);
NOPEN_EMBED_API void             nopen_embed_destroy(nopen_runtime_t *rt);

/* Optional: register raw stdout callback for demo.bas (writes immediately without auto-newline). */
NOPEN_EMBED_API void nopen_embed_set_stdout_raw_callback(
    nopen_runtime_t *rt,
    void (*on_stdout_raw)(void *user_data, const uint8_t *utf8, size_t len));

/* Configure deterministic VM execution & GC bounds (0 leaves default). */
NOPEN_EMBED_API void nopen_embed_set_limits(nopen_runtime_t *rt,
                                            uint64_t max_steps,
                                            size_t max_arena_bytes,
                                            uint32_t max_frames);

/* Grant an explicit host policy capability (default policy is DENY ALL). */
NOPEN_EMBED_API bool nopen_embed_allow_policy(nopen_runtime_t *rt,
                                              const char *host_root,
                                              const char *path,
                                              uint32_t granted_mask);

/* Load and verify the entry .app package (from memory or filesystem). */
NOPEN_EMBED_API bool nopen_embed_load_app_bytes(nopen_runtime_t *rt, const uint8_t *bytes, size_t len);
NOPEN_EMBED_API bool nopen_embed_load_app_file(nopen_runtime_t *rt, const char *path);

/* Load and verify an .nbl library package (from memory or filesystem). */
NOPEN_EMBED_API bool nopen_embed_add_lib_bytes(nopen_runtime_t *rt, const uint8_t *bytes, size_t len);
NOPEN_EMBED_API bool nopen_embed_add_lib_file(nopen_runtime_t *rt, const char *path);

/* Validate an .npm2 native manifest buffer against ABI 1.1 §6 rules. */
NOPEN_EMBED_API bool nopen_embed_verify_npm2_bytes(nopen_runtime_t *rt, const uint8_t *bytes, size_t len);

/* Load an external allowlisted native .so/.dll plugin with SHA-256 verification. */
NOPEN_EMBED_API bool nopen_embed_load_native_so(nopen_runtime_t *rt,
                                                const char *provider_name,
                                                const char *so_path,
                                                const char *sha256_hex);

/* Register trusted native provider state, borrowed until the runtime is destroyed. */
NOPEN_EMBED_API bool nopen_embed_register_native(nopen_runtime_t *rt, const char *provider,
                                                const struct np_module_v1 *module, void *host_data);
NOPEN_EMBED_API bool nopen_embed_load_native_with_context(nopen_runtime_t *rt, const char *provider,
                                                         const char *path, const char *sha256_hex,
                                                         void *host_data);
NOPEN_EMBED_API bool nopen_embed_cancel_pending(const nopen_runtime_t *rt);

/* Register built-in in-process `demo` std native provider wired to on_stdout & on_stdin_line. */
NOPEN_EMBED_API bool nopen_embed_register_builtin_std_native(nopen_runtime_t *rt);

/* Thread-safe cancellation request for an active nopen_embed_run() call (reset when run starts). */
NOPEN_EMBED_API void nopen_embed_request_cancel(nopen_runtime_t *rt);

/* Link, execute, and dispatch `on_stdout` / `on_tut` / `on_error` callbacks. */
NOPEN_EMBED_API bool nopen_embed_run(nopen_runtime_t *rt, nopen_embed_stats_t *out_stats);

/* Inspect last diagnostic status (0 = NP_OK) and human-readable message. */
NOPEN_EMBED_API int         nopen_embed_last_status(const nopen_runtime_t *rt);
NOPEN_EMBED_API const char *nopen_embed_last_error(const nopen_runtime_t *rt);

/* Stable, text-independent diagnostic details for hosts. The ABI status and
 * existing error string remain available for older clients. Line 0 means
 * that the bundle did not contain a matching source map. */
typedef enum {
    NOPEN_EMBED_ERROR_NONE,
    NOPEN_EMBED_ERROR_VERIFY_LIMIT,
    NOPEN_EMBED_ERROR_STEP_LIMIT,
    NOPEN_EMBED_ERROR_OTHER
} nopen_embed_error_code;

NOPEN_EMBED_API nopen_embed_error_code nopen_embed_last_code(const nopen_runtime_t *rt);
NOPEN_EMBED_API uint32_t nopen_embed_last_source_line(const nopen_runtime_t *rt);
/* Copy the entry module name, returning its full byte length. */
NOPEN_EMBED_API size_t nopen_embed_app_module(const nopen_runtime_t *rt, char *out, size_t capacity);

#ifdef __cplusplus
}
#endif

#endif /* NOPEN_EMBED_H */
