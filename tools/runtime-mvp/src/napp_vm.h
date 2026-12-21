#ifndef NAPP_VM_H
#define NAPP_VM_H

#include "napp_verifier.h"

#define NAPP_DEFAULT_MAX_STEPS       100000ULL
#define NAPP_DEFAULT_MAX_ARENA_BYTES (1024ULL * 1024ULL) /* 1 MiB bounded VM arena */

/* ABI 1.1 §1 16-byte Value layout */
typedef struct {
    uint8_t  tag;
    uint8_t  flags;
    uint16_t reserved;
    uint32_t aux;
    uint64_t bits;
} np_value_t;

typedef struct {
    uint64_t max_steps;
    size_t   max_arena_bytes;
    uint32_t max_frames;
} napp_vm_opts_t;

/* Host-owned deep snapshot of a published Value (safe after VM arena is freed). */
typedef struct napp_val_view_s {
    np_value_t              raw;
    uint32_t                ref_effective_mask; /* populated when raw.tag == NP_TAG_REF */
    uint8_t                *text_bytes;         /* NUL-safe copy when raw.tag == NP_TAG_TEXT */
    uint32_t                text_len;
    struct napp_val_view_s *list_items;         /* element snapshots when raw.tag == NP_TAG_LIST */
    uint32_t                list_len;
} napp_val_view_t;

typedef struct {
    uint64_t         invocation;
    uint64_t         iteration;
    uint64_t         seq;
    np_value_t       value;
    uint32_t         ref_effective_mask; /* populated when value.tag == NP_TAG_REF */
    uint32_t         list_len;           /* populated when value.tag == NP_TAG_LIST */
    uint8_t         *text_bytes;         /* NUL-safe copy when value.tag == NP_TAG_TEXT */
    uint32_t         text_len;
    napp_val_view_t *list_items;         /* element snapshots when value.tag == NP_TAG_LIST */
} napp_tut_record_t;

typedef struct {
    uint32_t           func_idx;
    uint64_t           invocation;
    napp_tut_record_t *outgoing;
    uint32_t           outgoing_count;
} napp_callee_trace_t;

typedef struct {
    bool                 completed;
    uint64_t             steps_executed;
    size_t               arena_bytes_used;
    uint32_t             peak_frames;

    /* Published ONLY when execution completes with NP_OK (zero side effects on failure). */
    napp_tut_record_t   *root_outgoing;
    uint32_t             root_outgoing_count;

    napp_tut_record_t   *root_incoming;
    uint32_t             root_incoming_count;

    napp_callee_trace_t *callees;
    uint32_t             callee_count;
} napp_vm_output_t;

/*
 * Execute a verified, MVP-admitted NAPP package inside a bounded arena and step budget.
 * Refuses to execute any package unless ver->mvp_admitted is true.
 */
bool napp_vm_run(const napp_package_t *pkg,
                 const napp_verified_t *ver,
                 const napp_vm_opts_t *opts,
                 napp_vm_output_t *out,
                 mvp_diag_t *diag);

void napp_vm_output_free(napp_vm_output_t *out);

#endif /* NAPP_VM_H */
