#ifndef NAPP_NATIVE_H
#define NAPP_NATIVE_H

#include "napp_loader.h"

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/* ---------------- Normative ABI 1.1 §6 C Native ABI ---------------- */

#if defined(_WIN32)
#define NP_CALL __cdecl
#define NP_EXPORT __declspec(dllexport)
#else
#define NP_CALL
#define NP_EXPORT __attribute__((visibility("default")))
#endif

typedef uint64_t np_token;
typedef struct np_context np_context;

typedef struct {
    uint32_t        byte_size;
    uint32_t        explicit_count;
    const np_token *explicit_args;
    np_token        receiver;
    np_token        destination;
    uint64_t        invocation;
    uint64_t        iteration;
} np_call_v1;

typedef struct {
    uint32_t byte_size;
    uint32_t abi_major;
    uint32_t abi_minor;
    uint32_t reserved;
    np_status (NP_CALL *inspect)(np_context *, np_token, uint32_t *tag, uint64_t *scalar_bits);
    np_status (NP_CALL *text)(np_context *, np_token, const uint8_t **, uint64_t *);
    np_status (NP_CALL *length)(np_context *, np_token, uint32_t *);
    np_status (NP_CALL *at)(np_context *, np_token, uint32_t one_based, np_token *);
    np_status (NP_CALL *scalar)(np_context *, uint32_t tag, uint64_t bits, np_token *);
    np_status (NP_CALL *make_text)(np_context *, const uint8_t *, uint64_t, np_token *);
    np_status (NP_CALL *make_list)(np_context *, const np_token *, uint32_t, np_token *);
    np_status (NP_CALL *read)(np_context *, np_token ref, uint32_t role, np_token *);
    np_status (NP_CALL *append)(np_context *, np_token ref, np_token value);
    np_status (NP_CALL *replace)(np_context *, np_token ref, np_token value);
    np_status (NP_CALL *destroy)(np_context *, np_token ref);
    np_status (NP_CALL *clear_row)(np_context *, np_token ref, const uint64_t *, uint32_t);
    np_status (NP_CALL *emit)(np_context *, np_token);
    np_status (NP_CALL *fail)(np_context *, np_status, const uint8_t *, uint64_t);
    np_status (NP_CALL *row_read)(np_context *, np_token row, uint32_t role, np_token *);
    np_status (NP_CALL *row_replace)(np_context *, np_token row, np_token value);
    np_status (NP_CALL *row_clear)(np_context *, np_token row);
} np_api_v1;

typedef np_status (NP_CALL *np_callback_v1)(np_context *, const np_api_v1 *, const np_call_v1 *);

typedef struct {
    uint32_t       byte_size;
    uint32_t       symbol_index;
    np_callback_v1 callback;
} np_export_v1;

typedef struct np_module_v1 {
    uint32_t            byte_size;
    uint32_t            abi_major;
    uint32_t            abi_minor;
    uint32_t            export_count;
    const uint8_t      *manifest;
    uint64_t            manifest_size;
    const np_export_v1 *exports;
} np_module_v1;

typedef const np_module_v1 *(NP_CALL *nopen_native_v1_fn)(void);

#if defined(__x86_64__) || defined(_M_X64) || defined(__aarch64__)
_Static_assert(sizeof(np_call_v1)   == 48u,  "ABI 1.1 §6: np_call_v1 must be 48 bytes");
_Static_assert(sizeof(np_api_v1)    == 152u, "ABI 1.1 §6: np_api_v1 must be 152 bytes");
_Static_assert(sizeof(np_export_v1) == 16u,  "ABI 1.1 §6: np_export_v1 must be 16 bytes");
_Static_assert(sizeof(np_module_v1) == 40u,  "ABI 1.1 §6: np_module_v1 must be 40 bytes");
_Static_assert(_Alignof(np_call_v1)   == 8u, "ABI 1.1 §6: np_call_v1 align must be 8");
_Static_assert(_Alignof(np_api_v1)    == 8u, "ABI 1.1 §6: np_api_v1 align must be 8");
_Static_assert(_Alignof(np_export_v1) == 8u, "ABI 1.1 §6: np_export_v1 align must be 8");
_Static_assert(_Alignof(np_module_v1) == 8u, "ABI 1.1 §6: np_module_v1 align must be 8");
#endif

/* ---------------- Parsed NPM2 Manifest & Host Native Registry ---------------- */

#define NAPP_NPM2_MAGIC 0x324D504Eu /* "NPM2" LE */

typedef struct {
    uint32_t kind;
    uint32_t required_roles;
    uint32_t mode;
    char    *nominal_owner; /* NULL unless kind == 9 */
    char    *nominal_name;  /* NULL unless kind == 9 */
} napp_npm2_slot_t;

typedef struct {
    char             *name;
    uint32_t          name_len;
    uint32_t          convention;      /* NP_CONV_ORDINARY / EXTERNAL / INNER */
    uint32_t          flags;           /* 0, 6, 10, 11 */
    bool              has_receiver;
    napp_npm2_slot_t  receiver;
    bool              has_destination;
    napp_npm2_slot_t  destination;
    napp_npm2_slot_t *explicit_slots;
    uint32_t          explicit_count;
} napp_npm2_symbol_t;

typedef struct {
    char               *module_name;
    uint32_t            module_name_len;
    napp_npm2_symbol_t *symbols;
    uint32_t            symbol_count;
} napp_npm2_manifest_t;

typedef struct {
    char                 *provider_name;     /* host allowlist name (matches manifest.module_name) */
    char                 *so_path;           /* NULL for in-process test providers */
    uint8_t               sha256[32];
    void                 *dl_handle;         /* NULL for in-process static providers */
#ifndef _WIN32
    int                   dl_fd;             /* verified POSIX file, held until dlclose */
#endif
    const np_module_v1   *module_desc;
    napp_npm2_manifest_t  manifest;
    uint64_t              expected_epoch;    /* capability epoch captured at registration */
    const uint64_t       *live_epoch_ptr;    /* optional host-owned epoch counter for O(1) revocation */
    void                 *host_data;        /* borrowed instance state */
} napp_native_provider_t;

typedef struct {
    napp_native_provider_t *providers;
    uint32_t                count;
    uint32_t                cap;
} napp_native_registry_t;

/* Pure-C11 FIPS 180-4 SHA-256 helpers */
void napp_sha256_bytes(const uint8_t *data, size_t len, uint8_t out_digest[32]);
bool napp_sha256_fd(int fd, uint8_t out_digest[32]);
bool napp_sha256_file(const char *path, uint8_t out_digest[32]);
bool napp_sha256_hex_parse(const char *hex64, uint8_t out_digest[32]);
void napp_sha256_hex_format(const uint8_t digest[32], char out_hex65[65]);
bool napp_sha256_consttime_eq(const uint8_t a[32], const uint8_t b[32]);

/* Parse & validate canonical ABI 1.1 §6 NPM2 manifest bytes (E_LINK on error). */
bool napp_npm2_parse(const uint8_t *bytes, size_t size,
                     napp_npm2_manifest_t *out_manifest, mvp_diag_t *diag);
void napp_npm2_free(napp_npm2_manifest_t *manifest);

/* Compare a bytecode IMPORT SIG against an NPM2 symbol descriptor (ABI 1.1 §6 & §8.3). */
bool napp_sig_matches_npm2(const napp_package_t *pkg, uint32_t sig_idx,
                           const napp_npm2_symbol_t *sym);

/* Host native provider registry (default DENY: only explicitly loaded/registered providers exist). */
void napp_native_registry_init(napp_native_registry_t *reg);
void napp_native_registry_free(napp_native_registry_t *reg);

/*
 * TOCTOU-safe dynamic .so loader:
 *  - Opens path with O_RDONLY | O_NOFOLLOW | O_CLOEXEC (rejects symlinks with NP_E_PERMISSION)
 *  - Verifies fstat() regular file and bounded size
 *  - Computes SHA-256 over the open fd and constant-time compares with expected_sha256_hex
 *  - Loads from the verified descriptor, which stays open until the provider is released
 *  - Resolves nopen_native_v1, validates ABI 1.1 struct sizes/version and NPM2 manifest
 */
bool napp_native_registry_load_so(napp_native_registry_t *reg,
                                  const char *expected_provider_name,
                                  const char *so_path,
                                  const char *expected_sha256_hex,
                                  const uint64_t *live_epoch_ptr,
                                  mvp_diag_t *diag);

/* Register an in-process static np_module_v1 provider (for unit/security tests). */
bool napp_native_registry_register_static(napp_native_registry_t *reg,
                                          const char *expected_provider_name,
                                          const np_module_v1 *mod_desc,
                                          const uint64_t *live_epoch_ptr,
                                          mvp_diag_t *diag);

/* Lookup allowlisted provider and symbol index by exact bytewise name. */
const napp_native_provider_t *napp_native_registry_find(const napp_native_registry_t *reg,
                                                        const uint8_t *provider_name,
                                                        uint32_t provider_len);
bool napp_native_provider_find_symbol(const napp_native_provider_t *prov,
                                      const uint8_t *symbol_name,
                                      uint32_t symbol_len,
                                      uint32_t *out_sym_idx);

#endif /* NAPP_NATIVE_H */
