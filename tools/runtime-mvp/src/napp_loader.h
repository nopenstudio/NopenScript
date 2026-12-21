#ifndef NAPP_LOADER_H
#define NAPP_LOADER_H

#include "napp_common.h"

typedef struct {
    uint16_t id;
    uint16_t flags;
    uint32_t count;
    uint64_t offset;
    uint64_t length;
    uint32_t stride;
    uint32_t reserved;
} napp_section_dir_t;

typedef struct {
    uint8_t  magic[4];
    uint16_t major;
    uint16_t minor;
    uint32_t header_size;
    uint32_t section_count;
    uint64_t file_size;
    uint32_t entry_func;
    uint32_t module_name_str;
    uint64_t section_dir_offset;
    uint32_t flags;
    uint32_t reserved;
} napp_header_t;

typedef struct {
    const uint8_t *bytes;
    uint32_t       length;
    bool           has_nul;
} napp_str_t;

typedef struct {
    uint32_t kind;
    uint32_t name_str;
    uint32_t owner_module_str;
} napp_type_t;

typedef struct {
    uint8_t   tag;
    uint32_t  body_len;
    uint64_t  bits;      /* INT (signed64 bits), DEC (binary64 bits), BYTE (u8), CHAR (u32), TEXT (str idx) */
    uint32_t  list_len;  /* for LIST */
    uint32_t *list_ids;  /* for LIST (owned by package) */
} napp_const_t;

typedef struct {
    uint32_t type_idx;
    uint32_t required_roles;
    uint32_t mode;
} napp_param_t;

typedef struct {
    uint32_t first_param;
    uint32_t explicit_count;
    uint32_t destination_param;
    uint32_t receiver_param;
    uint32_t result_type;
    uint32_t convention;
} napp_sig_t;

typedef struct {
    uint32_t name_str;
    uint32_t sig_idx;
    uint32_t code_start;
    uint32_t code_count;
    uint32_t local_count;
    uint32_t max_stack;
    uint32_t flags;
    uint32_t lexical_parent_func;
    uint32_t capture_site_pc;
} napp_func_t;

typedef struct {
    uint8_t  op;
    uint8_t  flags;
    uint16_t reserved;
    uint32_t x;
    uint32_t y;
    uint32_t z;
} napp_insn_t;

typedef struct {
    uint32_t display_name_str;
    uint32_t original_byte_len;
} napp_source_t;

typedef struct {
    uint32_t pc;
    uint32_t source_idx;
    uint32_t byte_start;
    uint32_t byte_end;
    uint32_t line_start;
    uint32_t col_start;
    uint32_t line_end;
    uint32_t col_end;
} napp_map_t;

typedef struct {
    uint32_t provider_kind;
    uint32_t provider_name_str;
    uint32_t symbol_str;
    uint32_t sig_idx;
} napp_import_t;

typedef struct {
    uint32_t symbol_str;
    uint32_t func_idx;
} napp_export_t;

typedef struct {
    uint32_t name_str;
    uint32_t type_idx;
    uint32_t initial_const;
} napp_global_t;

typedef struct {
    uint32_t host_root_str;
    uint32_t path_str;
    uint32_t requested_mask;
    uint32_t nominal_type_idx;
} napp_policy_req_t;

typedef struct {
    uint8_t          *raw_copy;
    size_t            raw_size;
    bool              is_library; /* false = NAPP (.app), true = NNBL (.nbl) */
    napp_header_t     header;
    napp_section_dir_t dirs[NAPP_SECTION_COUNT];

    napp_str_t       *strings;
    uint32_t          string_count;

    napp_type_t      *types;
    uint32_t          type_count;

    napp_const_t     *consts;
    uint32_t          const_count;

    napp_param_t     *params;
    uint32_t          param_count;

    napp_sig_t       *sigs;
    uint32_t          sig_count;

    napp_func_t      *funcs;
    uint32_t          func_count;

    napp_insn_t      *code;
    uint32_t          code_count;

    napp_source_t    *sources;
    uint32_t          source_count;

    napp_map_t       *maps;
    uint32_t          map_count;

    napp_import_t    *imports;
    uint32_t          import_count;

    napp_export_t    *exports;
    uint32_t          export_count;

    napp_global_t    *globals;
    uint32_t          global_count;

    napp_policy_req_t *policies;
    uint32_t           policy_count;
} napp_package_t;

typedef struct {
    uint32_t target_module; /* module index in napp_linked_t.modules[] */
    uint32_t target_func;   /* exported FUNC index in target_module */
    bool     is_native;     /* provider_kind == 2 (Block 3 native guard) */
} napp_resolved_import_t;

typedef struct {
    const napp_package_t   **modules;        /* modules[0] = entry .app, 1..N-1 = .nbl libs */
    uint32_t                 module_count;
    napp_resolved_import_t **imports_by_mod; /* imports_by_mod[mi][imp_idx] */
} napp_linked_t;

/* Load and strictly validate canonical NAPP or NNBL v1.1 wire bytes. */
bool napp_load_bytes(const uint8_t *bytes, size_t size, napp_package_t *out_pkg, mvp_diag_t *diag);

/* Load from filesystem path. */
bool napp_load_file(const char *path, napp_package_t *out_pkg, mvp_diag_t *diag);

/* Free all heap memory owned by a loaded package. */
void napp_package_free(napp_package_t *pkg);

/* Bytewise string equality across packages. */
bool napp_str_equal(const napp_str_t *a, const napp_str_t *b);

/* Cross-module structural type & signature equality per ABI 1.1 §4 and §8.1. */
bool napp_types_equal_cross(const napp_package_t *pa, uint32_t ta_idx,
                            const napp_package_t *pb, uint32_t tb_idx);
bool napp_sigs_equal_cross(const napp_package_t *pa, uint32_t sig_a,
                           const napp_package_t *pb, uint32_t sig_b);
bool napp_sigs_structurally_equal(const napp_package_t *pkg, uint32_t sig_a, uint32_t sig_b);

/* Deterministic cross-module .nbl linker (validates providers, symbols, SIGs, nominal types, cycles). */
bool napp_link_modules(const napp_package_t *entry_app,
                       const napp_package_t *const *libs,
                       uint32_t lib_count,
                       napp_linked_t *out_linked,
                       mvp_diag_t *diag);

void napp_linked_free(napp_linked_t *linked);

#endif /* NAPP_LOADER_H */
