#ifndef NAPP_VM_H
#define NAPP_VM_H

#include "napp_native.h"
#include "napp_verifier.h"

#include <stdatomic.h>

#define NAPP_DEFAULT_MAX_STEPS       1000000ULL
#define NAPP_DEFAULT_MAX_ARENA_BYTES (1024ULL * 1024ULL) /* 1 MiB bounded GC heap */

/* ABI 1.1 §1 16-byte Value layout */
typedef struct {
    uint8_t  tag;
    uint8_t  flags;
    uint16_t reserved;
    uint32_t aux;
    uint64_t bits;
} np_value_t;

/* Explicit host policy grant entry (default policy is DENY ALL). */
typedef struct {
    const char     *host_root;
    const char     *path;           /* "" for root path, or "*" wildcard under host_root */
    uint32_t        granted_mask;   /* allowed ABI §2 role bitmask */
    const uint64_t *live_epoch_ptr; /* optional host-owned revocation epoch counter */
} napp_host_policy_grant_t;

typedef struct {
    uint64_t                        max_steps;
    size_t                          max_arena_bytes; /* hard GC managed heap byte cap */
    uint32_t                        max_frames;
    const napp_host_policy_grant_t *policy_grants;
    uint32_t                        policy_grant_count;
    const napp_native_registry_t   *native_registry; /* NULL = default DENY all native imports */
    atomic_bool                    *cancel_flag;     /* optional thread-safe external cancel flag */
} napp_vm_opts_t;

/* Host-owned deep snapshot of a published Value (safe after VM heap is freed). */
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
    uint32_t           mod_idx;
    uint32_t           func_idx;
    uint64_t           invocation;
    napp_tut_record_t *outgoing;
    uint32_t           outgoing_count;
} napp_callee_trace_t;

typedef struct {
    bool                 completed;
    uint64_t             steps_executed;
    size_t               arena_bytes_used;  /* live managed heap bytes at completion/abort */
    size_t               peak_heap_bytes;   /* peak live managed heap bytes */
    uint64_t             gc_collections;    /* number of Mark/Sweep GC cycles run */
    uint64_t             gc_bytes_reclaimed;/* total managed heap bytes reclaimed by GC */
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
 * Execute a verified single-module NAPP package inside a bounded Mark/Sweep GC heap.
 */
bool napp_vm_run(const napp_package_t *pkg,
                 const napp_verified_t *ver,
                 const napp_vm_opts_t *opts,
                 napp_vm_output_t *out,
                 mvp_diag_t *diag);

/*
 * Execute a verified multi-module linked program (entry .app + linked .nbl libraries).
 * ver_by_mod[0 .. linked->module_count - 1] must all be verified with mvp_admitted == true.
 */
bool napp_vm_run_linked(const napp_linked_t *linked,
                        const napp_verified_t *const *ver_by_mod,
                        const napp_vm_opts_t *opts,
                        napp_vm_output_t *out,
                        mvp_diag_t *diag);

void napp_vm_output_free(napp_vm_output_t *out);

#endif /* NAPP_VM_H */
