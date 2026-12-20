#ifndef NAPP_VERIFIER_H
#define NAPP_VERIFIER_H

#include "napp_loader.h"

#define NAPP_DEFAULT_VERIFY_BUDGET 200000ULL

typedef struct {
    uint64_t max_verify_steps;
    bool     enforce_mvp_subset;
} napp_verify_opts_t;

typedef struct {
    uint32_t *proven_call_targets; /* length code_count; NAPP_NONE if not proven CALL_REF */
    uint32_t *proven_call_slots;   /* length code_count; caller local slot for proven CALL_REF */
    uint32_t *computed_max_stack;  /* length func_count */
    uint64_t  verify_steps_used;
    bool      mvp_admitted;
} napp_verified_t;

/*
 * Independent full-package verifier:
 *   Pass 1: Full ABI 1.1 structural, CFG, typed stack (V/L/Lrow/A/Arow/InnerOwner),
 *           lexical env chain, capture-site, maxStack, and reachability check.
 *   Pass 2 (when opts->enforce_mvp_subset is true):
 *           Strict MVP opcode/section allowlist + 5-point CALL_REF immutability,
 *           capture-free, side-effect-free, and structural SIG proof.
 */
bool napp_verify_package(const napp_package_t *pkg,
                         const napp_verify_opts_t *opts,
                         napp_verified_t *out_ver,
                         mvp_diag_t *diag);

void napp_verified_free(napp_verified_t *ver);

#endif /* NAPP_VERIFIER_H */
