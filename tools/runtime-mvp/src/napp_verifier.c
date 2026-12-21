#include "napp_verifier.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static void set_verify_err(mvp_diag_t *diag, np_status abi, mvp_proto_diag_t proto,
                           uint32_t fi, uint32_t pc, const char *msg) {
    if (!diag) return;
    memset(diag, 0, sizeof(*diag));
    diag->abi_status = abi;
    diag->proto_diag = proto;
    diag->func_index = fi;
    diag->pc = pc;
    diag->has_pc = true;
    snprintf(diag->message, sizeof(diag->message), "%s", msg);
}

/* ---------------- Pass 1: Interned Typed Stack & Lexical Env ---------------- */

typedef enum {
    CELL_VALUE = 1,
    CELL_PLACE = 2,
    CELL_ROW   = 3,
    CELL_ARG   = 4,
    CELL_ROWARG = 5,
    CELL_INNER_OWNER = 6
} stack_cell_kind_t;

typedef struct {
    stack_cell_kind_t kind;
    uint32_t          sig_idx; /* for CELL_INNER_OWNER */
    uint32_t          sym_str; /* for CELL_INNER_OWNER */
} stack_cell_t;

typedef struct {
    uint32_t     parent;
    stack_cell_t cell;
    uint32_t     height;
} stack_node_t;

typedef struct {
    uint32_t parent;
    uint32_t slots;
} env_node_t;

typedef enum {
    POOL_OK = 0,
    POOL_ERR_VERIFY = 1,
    POOL_ERR_OOM = 2,
    POOL_ERR_BUDGET = 3
} pool_status_t;

typedef struct {
    stack_node_t *nodes;
    uint32_t      count;
    uint32_t      cap;
    uint32_t     *buckets; /* 0 = empty, else node index >= 1 */
    uint32_t      bcap;    /* power of two */
} stack_pool_t;

typedef struct {
    env_node_t *nodes;
    uint32_t    count;
    uint32_t    cap;
    uint32_t   *buckets;
    uint32_t    bcap;
} env_pool_t;

static uint32_t hash_u32_mix(uint32_t x) {
    x ^= x >> 16;
    x *= 0x7FEB352Du;
    x ^= x >> 15;
    x *= 0x846CA68Bu;
    x ^= x >> 16;
    return x;
}

static uint32_t hash_stack_key(uint32_t parent, stack_cell_t cell) {
    uint32_t h = hash_u32_mix(parent);
    h ^= hash_u32_mix((uint32_t)cell.kind * 2654435761u);
    h ^= hash_u32_mix(cell.sig_idx + 0x9E3779B9u);
    h ^= hash_u32_mix(cell.sym_str + 0x85EBCA6Bu);
    return hash_u32_mix(h);
}

static uint32_t hash_env_key(uint32_t parent, uint32_t slots) {
    uint32_t h = hash_u32_mix(parent);
    h ^= hash_u32_mix(slots + 0x9E3779B9u);
    return hash_u32_mix(h);
}

static bool stack_pool_init(stack_pool_t *p) {
    p->cap = 64u;
    p->bcap = 128u;
    p->nodes = (stack_node_t *)calloc(p->cap, sizeof(stack_node_t));
    p->buckets = (uint32_t *)calloc(p->bcap, sizeof(uint32_t));
    if (!p->nodes || !p->buckets) {
        free(p->nodes); free(p->buckets);
        p->nodes = NULL; p->buckets = NULL;
        return false;
    }
    p->count = 1u; /* node 0 = empty stack */
    return true;
}

static void stack_pool_free(stack_pool_t *p) {
    free(p->nodes);
    free(p->buckets);
    p->nodes = NULL;
    p->buckets = NULL;
    p->count = 0;
    p->cap = 0;
    p->bcap = 0;
}

static bool stack_cell_eq(stack_cell_t a, stack_cell_t b) {
    return a.kind == b.kind && a.sig_idx == b.sig_idx && a.sym_str == b.sym_str;
}

static bool stack_pool_rehash(stack_pool_t *p, uint32_t new_bcap) {
    uint32_t *nb = (uint32_t *)calloc(new_bcap, sizeof(uint32_t));
    if (!nb) return false;
    uint32_t mask = new_bcap - 1u;
    for (uint32_t id = 1u; id < p->count; id++) {
        uint32_t idx = hash_stack_key(p->nodes[id].parent, p->nodes[id].cell) & mask;
        while (nb[idx] != 0u) idx = (idx + 1u) & mask;
        nb[idx] = id;
    }
    free(p->buckets);
    p->buckets = nb;
    p->bcap = new_bcap;
    return true;
}

static pool_status_t stack_pool_push(stack_pool_t *p, uint32_t parent, stack_cell_t cell,
                                     uint32_t max_allowed, uint64_t *steps_used,
                                     uint64_t max_steps, uint32_t *out_id) {
    uint32_t h = p->nodes[parent].height;
    if (h >= max_allowed || h >= NAPP_MAX_STACK) return POOL_ERR_VERIFY;

    uint32_t mask = p->bcap - 1u;
    uint32_t idx = hash_stack_key(parent, cell) & mask;
    for (;;) {
        if (++(*steps_used) > max_steps) return POOL_ERR_BUDGET;
        uint32_t id = p->buckets[idx];
        if (id == 0u) break;
        if (p->nodes[id].parent == parent && stack_cell_eq(p->nodes[id].cell, cell)) {
            *out_id = id;
            return POOL_OK;
        }
        idx = (idx + 1u) & mask;
    }

    if (p->count == p->cap) {
        if (p->cap > UINT32_MAX / 2u) return POOL_ERR_OOM;
        uint32_t ncap = p->cap * 2u;
        stack_node_t *nn = (stack_node_t *)realloc(p->nodes, (size_t)ncap * sizeof(stack_node_t));
        if (!nn) return POOL_ERR_OOM;
        p->nodes = nn;
        p->cap = ncap;
    }
    if ((uint64_t)(p->count + 1u) * 2ULL >= (uint64_t)p->bcap) {
        if (p->bcap > UINT32_MAX / 2u) return POOL_ERR_OOM;
        if (!stack_pool_rehash(p, p->bcap * 2u)) return POOL_ERR_OOM;
        mask = p->bcap - 1u;
        idx = hash_stack_key(parent, cell) & mask;
        while (p->buckets[idx] != 0u) {
            if (++(*steps_used) > max_steps) return POOL_ERR_BUDGET;
            idx = (idx + 1u) & mask;
        }
    }
    uint32_t id = p->count++;
    p->nodes[id].parent = parent;
    p->nodes[id].cell = cell;
    p->nodes[id].height = h + 1u;
    p->buckets[idx] = id;
    *out_id = id;
    return POOL_OK;
}

static bool env_pool_init(env_pool_t *p) {
    p->cap = 32u;
    p->bcap = 64u;
    p->nodes = (env_node_t *)calloc(p->cap, sizeof(env_node_t));
    p->buckets = (uint32_t *)calloc(p->bcap, sizeof(uint32_t));
    if (!p->nodes || !p->buckets) {
        free(p->nodes); free(p->buckets);
        p->nodes = NULL; p->buckets = NULL;
        return false;
    }
    p->count = 1u; /* node 0 = null/rootless parent */
    return true;
}

static void env_pool_free(env_pool_t *p) {
    free(p->nodes);
    free(p->buckets);
    p->nodes = NULL;
    p->buckets = NULL;
    p->count = 0;
    p->cap = 0;
    p->bcap = 0;
}

static bool env_pool_rehash(env_pool_t *p, uint32_t new_bcap) {
    uint32_t *nb = (uint32_t *)calloc(new_bcap, sizeof(uint32_t));
    if (!nb) return false;
    uint32_t mask = new_bcap - 1u;
    for (uint32_t id = 1u; id < p->count; id++) {
        uint32_t idx = hash_env_key(p->nodes[id].parent, p->nodes[id].slots) & mask;
        while (nb[idx] != 0u) idx = (idx + 1u) & mask;
        nb[idx] = id;
    }
    free(p->buckets);
    p->buckets = nb;
    p->bcap = new_bcap;
    return true;
}

static pool_status_t env_pool_intern(env_pool_t *p, uint32_t parent, uint32_t slots,
                                     uint64_t *steps_used, uint64_t max_steps,
                                     uint32_t *out_id) {
    if (slots > NAPP_MAX_LOCALS) return POOL_ERR_VERIFY;

    uint32_t mask = p->bcap - 1u;
    uint32_t idx = hash_env_key(parent, slots) & mask;
    for (;;) {
        if (++(*steps_used) > max_steps) return POOL_ERR_BUDGET;
        uint32_t id = p->buckets[idx];
        if (id == 0u) break;
        if (p->nodes[id].parent == parent && p->nodes[id].slots == slots) {
            *out_id = id;
            return POOL_OK;
        }
        idx = (idx + 1u) & mask;
    }

    if (p->count == p->cap) {
        if (p->cap > UINT32_MAX / 2u) return POOL_ERR_OOM;
        uint32_t ncap = p->cap * 2u;
        env_node_t *nn = (env_node_t *)realloc(p->nodes, (size_t)ncap * sizeof(env_node_t));
        if (!nn) return POOL_ERR_OOM;
        p->nodes = nn;
        p->cap = ncap;
    }
    if ((uint64_t)(p->count + 1u) * 2ULL >= (uint64_t)p->bcap) {
        if (p->bcap > UINT32_MAX / 2u) return POOL_ERR_OOM;
        if (!env_pool_rehash(p, p->bcap * 2u)) return POOL_ERR_OOM;
        mask = p->bcap - 1u;
        idx = hash_env_key(parent, slots) & mask;
        while (p->buckets[idx] != 0u) {
            if (++(*steps_used) > max_steps) return POOL_ERR_BUDGET;
            idx = (idx + 1u) & mask;
        }
    }
    uint32_t id = p->count++;
    p->nodes[id].parent = parent;
    p->nodes[id].slots = slots;
    p->buckets[idx] = id;
    *out_id = id;
    return POOL_OK;
}

typedef struct {
    bool     visited;
    uint32_t stack_id;
    uint32_t env_id;
} cfg_state_t;

static const napp_param_t *sig_ordinal_param(const napp_package_t *pkg, const napp_sig_t *sig, uint32_t ord) {
    if (ord == 0u) return NULL;
    if (sig->convention == NP_CONV_EXTERNAL) {
        if (ord == 1u) {
            return sig->receiver_param == NAPP_NONE ? NULL : &pkg->params[sig->receiver_param];
        }
        ord--;
    } else if (sig->convention == NP_CONV_INNER && sig->destination_param != NAPP_NONE) {
        if (ord == 1u) return &pkg->params[sig->destination_param];
        ord--;
    }
    if (ord <= sig->explicit_count) {
        return &pkg->params[sig->first_param + (ord - 1u)];
    }
    return NULL;
}

static bool check_unused_operands(const napp_insn_t *ins) {
    switch (ins->op) {
        case NP_OP_NOP:
        case NP_OP_DROP:
        case NP_OP_DUP:
        case NP_OP_SLOT_REF:
        case NP_OP_BIND:
        case NP_OP_SELF:
        case NP_OP_DESTINATION:
        case NP_OP_REPLACE:
        case NP_OP_DESTROY:
        case NP_OP_CLEAR_ROW:
        case NP_OP_ENV_EXIT:
        case NP_OP_IS_INIT:
        case NP_OP_APPEND:
        case NP_OP_SET_PAYLOAD:
        case NP_OP_MARK_SPAN:
        case NP_OP_ADD:
        case NP_OP_SUB:
        case NP_OP_MUL:
        case NP_OP_DIV:
        case NP_OP_NEG:
        case NP_OP_EQ:
        case NP_OP_NOT:
        case NP_OP_REPEAT_MARK:
        case NP_OP_EMIT:
        case NP_OP_END:
            return ins->x == 0u && ins->y == 0u && ins->z == 0u;
        case NP_OP_CONST:
        case NP_OP_GLOBAL:
        case NP_OP_CHILD:
        case NP_OP_HOST_REF:
        case NP_OP_READ:
        case NP_OP_LIST:
        case NP_OP_GROUP:
        case NP_OP_SELECT:
        case NP_OP_ROW_TARGET:
        case NP_OP_MAKE_ARG:
        case NP_OP_ENV_ENTER:
        case NP_OP_EXEC_BLOCK:
        case NP_OP_HAS_CHILD:
        case NP_OP_MAKE_ROW_ARG:
        case NP_OP_PARAM_REF:
        case NP_OP_PARAM_ROW:
        case NP_OP_READ_ROW:
        case NP_OP_JUMP:
        case NP_OP_BR_FALSE:
        case NP_OP_CALL_REF:
            return ins->y == 0u && ins->z == 0u;
        case NP_OP_LOCAL:
        case NP_OP_NEW:
        case NP_OP_PARAM:
        case NP_OP_PREP_INNER:
        case NP_OP_CALL_STATIC:
        case NP_OP_CALL_IMPORT:
        case NP_OP_CALL_INNER:
            return ins->z == 0u;
        case NP_OP_NEW_CHILD:
            return true;
        default:
            return false;
    }
}

static bool verify_pass1_abi(const napp_package_t *pkg,
                             uint64_t max_steps,
                             napp_verified_t *out_ver,
                             mvp_diag_t *diag) {
    stack_pool_t stacks;
    env_pool_t envs;
    if (!stack_pool_init(&stacks) || !env_pool_init(&envs)) {
        stack_pool_free(&stacks);
        env_pool_free(&envs);
        set_verify_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, 0, "OOM initializing verifier pools");
        return false;
    }

    /* Map each global PC -> child function index if it is a capture site */
    uint32_t *cap_child_by_pc = (uint32_t *)malloc((size_t)(pkg->code_count > 0 ? pkg->code_count : 1u) * sizeof(uint32_t));
    uint32_t *captured_env_for_func = (uint32_t *)calloc(pkg->func_count, sizeof(uint32_t));
    bool *has_captured_env = (bool *)calloc(pkg->func_count, sizeof(bool));
    if (!cap_child_by_pc || !captured_env_for_func || !has_captured_env) {
        free(cap_child_by_pc);
        free(captured_env_for_func);
        free(has_captured_env);
        stack_pool_free(&stacks);
        env_pool_free(&envs);
        set_verify_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, 0, "OOM allocating capture tables");
        return false;
    }
    for (uint32_t i = 0; i < pkg->code_count; i++) cap_child_by_pc[i] = NAPP_NONE;

    for (uint32_t fi = 0; fi < pkg->func_count; fi++) {
        const napp_func_t *f = &pkg->funcs[fi];
        if (f->lexical_parent_func != NAPP_NONE) {
            uint32_t site = f->capture_site_pc;
            if (cap_child_by_pc[site] != NAPP_NONE) {
                set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, site,
                               "Duplicate closure/block capture site PC");
                goto fail_p1;
            }
            const napp_insn_t *cins = &pkg->code[site];
            bool ok_site = false;
            if (cins->op == NP_OP_NEW && cins->y == fi && f->flags == NP_FUNC_CALLABLE) ok_site = true;
            if (cins->op == NP_OP_NEW_CHILD && cins->z == fi && f->flags == NP_FUNC_CALLABLE) ok_site = true;
            if (cins->op == NP_OP_EXEC_BLOCK && cins->x == fi && f->flags == NP_FUNC_BLOCK) ok_site = true;
            if (!ok_site) {
                set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, site,
                               "Capture site opcode does not match child FUNC descriptor");
                goto fail_p1;
            }
            cap_child_by_pc[site] = fi;
        }
    }

    for (uint32_t fi = 0; fi < pkg->func_count; fi++) {
        const napp_func_t *f = &pkg->funcs[fi];
        const napp_sig_t *fsig = &pkg->sigs[f->sig_idx];
        uint32_t captured_parent = 0;
        if (f->lexical_parent_func != NAPP_NONE) {
            if (!has_captured_env[fi]) {
                set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, f->capture_site_pc,
                               "Capture site was unreachable and did not establish lexical env");
                goto fail_p1;
            }
            captured_parent = captured_env_for_func[fi];
        }
        uint32_t base_env = 0;
        pool_status_t eps = env_pool_intern(&envs, captured_parent, f->local_count,
                                            &out_ver->verify_steps_used, max_steps, &base_env);
        if (eps != POOL_OK) {
            set_verify_err(diag,
                           eps == POOL_ERR_VERIFY ? NP_E_VERIFY : NP_E_RESOURCE,
                           eps == POOL_ERR_BUDGET ? MVP_PROTO_VERIFY_LIMIT :
                           (eps == POOL_ERR_OOM ? MVP_PROTO_OOM : MVP_PROTO_NONE),
                           fi, f->code_start, "Failed to intern base lexical env");
            goto fail_p1;
        }

        cfg_state_t *states = (cfg_state_t *)calloc(f->code_count, sizeof(cfg_state_t));
        uint32_t *queue = (uint32_t *)malloc((size_t)f->code_count * sizeof(uint32_t));
        if (!states || !queue) {
            free(states);
            free(queue);
            set_verify_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, f->code_start,
                           "OOM allocating CFG verifier buffers");
            goto fail_p1;
        }

        uint32_t q_head = 0, q_tail = 0;
        uint32_t peak_stack = 0;
        states[0].visited = true;
        states[0].stack_id = 0u;
        states[0].env_id = base_env;
        queue[q_tail++] = 0u;

        bool fn_ok = true;
        while (q_head < q_tail && fn_ok) {
            if (++out_ver->verify_steps_used > max_steps) {
                set_verify_err(diag, NP_E_RESOURCE, MVP_PROTO_VERIFY_LIMIT, fi, f->code_start,
                               "Verification work budget exceeded");
                fn_ok = false;
                break;
            }
            uint32_t lpc = queue[q_head++];
            uint32_t gpc = f->code_start + lpc;
            const napp_insn_t *ins = &pkg->code[gpc];
            uint32_t st = states[lpc].stack_id;
            uint32_t env = states[lpc].env_id;

            if (!check_unused_operands(ins)) {
                set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc,
                               "Nonzero unused instruction operand");
                fn_ok = false;
                break;
            }

            if (cap_child_by_pc[gpc] != NAPP_NONE) {
                uint32_t ch = cap_child_by_pc[gpc];
                captured_env_for_func[ch] = env;
                has_captured_env[ch] = true;
            }

#define V_POP(expected_kind, errmsg) do { \
    if (st == 0u || stacks.nodes[st].cell.kind != (expected_kind)) { \
        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, (errmsg)); \
        fn_ok = false; \
    } else { \
        st = stacks.nodes[st].parent; \
    } \
} while (0)

#define V_PUSH(ckind, csig, csym) do { \
    stack_cell_t _c = { (ckind), (csig), (csym) }; \
    pool_status_t _ps = stack_pool_push(&stacks, st, _c, f->max_stack, \
                                        &out_ver->verify_steps_used, max_steps, &st); \
    if (_ps != POOL_OK) { \
        if (_ps == POOL_ERR_BUDGET) { \
            set_verify_err(diag, NP_E_RESOURCE, MVP_PROTO_VERIFY_LIMIT, fi, gpc, "Verification work budget exceeded"); \
        } else if (_ps == POOL_ERR_OOM) { \
            set_verify_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, gpc, "OOM growing verifier stack pool"); \
        } else { \
            set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "Operand stack exceeds FUNC maxStack or ABI cap"); \
        } \
        fn_ok = false; \
    } \
} while (0)

#define V_SEND(target_lpc) do { \
    uint32_t _t = (target_lpc); \
    if (_t >= f->code_count) { \
        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "Control flow leaves function bounds"); \
        fn_ok = false; \
    } else if (states[_t].visited) { \
        if (states[_t].stack_id != st || states[_t].env_id != env) { \
            set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "Incompatible CFG join (stack or lexical env mismatch)"); \
            fn_ok = false; \
        } \
    } else { \
        states[_t].visited = true; \
        states[_t].stack_id = st; \
        states[_t].env_id = env; \
        queue[q_tail++] = _t; \
    } \
} while (0)

            bool fallthrough = true;
            switch (ins->op) {
                case NP_OP_NOP:
                case NP_OP_REPEAT_MARK:
                    break;
                case NP_OP_CONST:
                    if (ins->x >= pkg->const_count) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "CONST index out of range");
                        fn_ok = false;
                        break;
                    }
                    V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_DROP:
                    V_POP(CELL_VALUE, "DROP requires V on operand stack");
                    break;
                case NP_OP_DUP:
                    V_POP(CELL_VALUE, "DUP requires V on operand stack");
                    if (fn_ok) V_PUSH(CELL_VALUE, 0, 0);
                    if (fn_ok) V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_LOCAL: {
                    uint32_t anc = env;
                    for (uint32_t d = 0; d < ins->y; d++) {
                        if (anc == 0u) break;
                        anc = envs.nodes[anc].parent;
                    }
                    if (anc == 0u || ins->x >= envs.nodes[anc].slots) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc,
                                       "LOCAL slot or lexicalDepth out of range");
                        fn_ok = false;
                        break;
                    }
                    V_PUSH(CELL_PLACE, 0, 0);
                    break;
                }
                case NP_OP_GLOBAL:
                    if (ins->x >= pkg->global_count) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "GLOBAL index out of range");
                        fn_ok = false;
                        break;
                    }
                    V_PUSH(CELL_PLACE, 0, 0);
                    break;
                case NP_OP_SLOT_REF:
                    V_POP(CELL_PLACE, "SLOT_REF requires L on stack");
                    if (fn_ok) V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_NEW:
                    if (ins->x >= pkg->type_count) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "NEW type index out of range");
                        fn_ok = false;
                        break;
                    }
                    if (ins->y != NAPP_NONE) {
                        if (ins->y >= pkg->func_count || pkg->funcs[ins->y].flags != NP_FUNC_CALLABLE) {
                            set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "NEW function index invalid");
                            fn_ok = false;
                            break;
                        }
                        if (pkg->funcs[ins->y].lexical_parent_func != NAPP_NONE &&
                            cap_child_by_pc[gpc] != ins->y) {
                            set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc,
                                           "NEW closure does not match captureSitePc");
                            fn_ok = false;
                            break;
                        }
                    }
                    V_POP(CELL_PLACE, "NEW requires L on stack");
                    if (fn_ok) V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_BIND:
                    V_POP(CELL_VALUE, "BIND requires RHS V on top of stack");
                    if (fn_ok) V_POP(CELL_PLACE, "BIND requires target L beneath V");
                    break;
                case NP_OP_CHILD:
                    if (ins->x >= pkg->string_count || pkg->strings[ins->x].length == 0u ||
                        pkg->strings[ins->x].has_nul) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "CHILD symbol STR invalid");
                        fn_ok = false;
                        break;
                    }
                    V_POP(CELL_VALUE, "CHILD requires parent Ref V");
                    if (fn_ok) V_PUSH(CELL_PLACE, 0, 0);
                    break;
                case NP_OP_NEW_CHILD:
                    if (ins->x >= pkg->string_count || pkg->strings[ins->x].length == 0u ||
                        pkg->strings[ins->x].has_nul || ins->y >= pkg->type_count) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "NEW_CHILD operand out of range");
                        fn_ok = false;
                        break;
                    }
                    if (ins->z != NAPP_NONE) {
                        if (ins->z >= pkg->func_count || pkg->funcs[ins->z].flags != NP_FUNC_CALLABLE) {
                            set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "NEW_CHILD function invalid");
                            fn_ok = false;
                            break;
                        }
                        if (pkg->funcs[ins->z].lexical_parent_func != NAPP_NONE &&
                            cap_child_by_pc[gpc] != ins->z) {
                            set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc,
                                           "NEW_CHILD closure does not match captureSitePc");
                            fn_ok = false;
                            break;
                        }
                    }
                    V_POP(CELL_VALUE, "NEW_CHILD requires owner Ref V");
                    if (fn_ok) V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_HOST_REF:
                    if (ins->x >= pkg->policy_count) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "HOST_REF policy index out of range");
                        fn_ok = false;
                        break;
                    }
                    V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_READ:
                    if (ins->x != NP_ROLE_READ && ins->x != NP_ROLE_CONFIGURE) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "READ role must be 2 or 8");
                        fn_ok = false;
                        break;
                    }
                    V_POP(CELL_VALUE, "READ requires Ref V");
                    if (fn_ok) V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_SELF:
                    if (fsig->receiver_param == NAPP_NONE) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "SELF outside receiver frame");
                        fn_ok = false;
                        break;
                    }
                    V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_DESTINATION:
                    if (fsig->destination_param == NAPP_NONE) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "DESTINATION outside destination frame");
                        fn_ok = false;
                        break;
                    }
                    V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_PARAM: {
                    if (ins->y != NP_ROLE_READ && ins->y != NP_ROLE_CONFIGURE) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "PARAM role must be 2 or 8");
                        fn_ok = false;
                        break;
                    }
                    const napp_param_t *p = sig_ordinal_param(pkg, fsig, ins->x);
                    if (!p || (p->required_roles & ins->y) != ins->y) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "PARAM ordinal or role invalid");
                        fn_ok = false;
                        break;
                    }
                    V_PUSH(CELL_VALUE, 0, 0);
                    break;
                }
                case NP_OP_PARAM_REF: {
                    const napp_param_t *p = sig_ordinal_param(pkg, fsig, ins->x);
                    if (!p || p->mode != NP_MODE_REF) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "PARAM_REF ordinal not REF");
                        fn_ok = false;
                        break;
                    }
                    V_PUSH(CELL_VALUE, 0, 0);
                    break;
                }
                case NP_OP_PARAM_ROW: {
                    const napp_param_t *p = sig_ordinal_param(pkg, fsig, ins->x);
                    if (!p || p->mode != NP_MODE_ROW) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "PARAM_ROW ordinal not ROW");
                        fn_ok = false;
                        break;
                    }
                    V_PUSH(CELL_ROW, 0, 0);
                    break;
                }
                case NP_OP_LIST:
                case NP_OP_GROUP:
                    if (ins->x > stacks.nodes[st].height) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "LIST/GROUP stack underflow");
                        fn_ok = false;
                        break;
                    }
                    for (uint32_t k = 0; k < ins->x && fn_ok; k++) {
                        V_POP(CELL_VALUE, "LIST/GROUP requires V elements");
                    }
                    if (fn_ok) V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_SELECT:
                case NP_OP_ROW_TARGET:
                    if (ins->x == 0u || ins->x > stacks.nodes[st].height) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "SELECT/ROW_TARGET invalid dims or underflow");
                        fn_ok = false;
                        break;
                    }
                    for (uint32_t k = 0; k < ins->x && fn_ok; k++) {
                        V_POP(CELL_VALUE, "SELECT/ROW_TARGET coordinates must be V");
                    }
                    if (fn_ok) V_POP(CELL_VALUE, "SELECT/ROW_TARGET base must be V");
                    if (fn_ok) V_PUSH(ins->op == NP_OP_SELECT ? CELL_VALUE : CELL_ROW, 0, 0);
                    break;
                case NP_OP_REPLACE:
                    V_POP(CELL_VALUE, "REPLACE requires V");
                    if (fn_ok) V_POP(CELL_ROW, "REPLACE requires Lrow");
                    break;
                case NP_OP_DESTROY:
                    V_POP(CELL_VALUE, "DESTROY requires V");
                    break;
                case NP_OP_CLEAR_ROW:
                    V_POP(CELL_ROW, "CLEAR_ROW requires Lrow");
                    break;
                case NP_OP_READ_ROW:
                    if (ins->x != NP_ROLE_READ && ins->x != NP_ROLE_CONFIGURE) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "READ_ROW role must be 2 or 8");
                        fn_ok = false;
                        break;
                    }
                    V_POP(CELL_ROW, "READ_ROW requires Lrow");
                    if (fn_ok) V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_MAKE_ARG:
                    if ((ins->x & ~NP_ROLE_ALL_MASK) != 0u) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "MAKE_ARG mask invalid");
                        fn_ok = false;
                        break;
                    }
                    V_POP(CELL_VALUE, "MAKE_ARG requires V");
                    if (fn_ok) V_PUSH(CELL_ARG, 0, 0);
                    break;
                case NP_OP_MAKE_ROW_ARG:
                    if ((ins->x & ~NP_ROLE_ALL_MASK) != 0u || (ins->x & NP_ROLE_ROW) == 0u) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "MAKE_ROW_ARG mask invalid");
                        fn_ok = false;
                        break;
                    }
                    V_POP(CELL_ROW, "MAKE_ROW_ARG requires Lrow");
                    if (fn_ok) V_PUSH(CELL_ROWARG, 0, 0);
                    break;
                case NP_OP_MARK_SPAN:
                    if (st == 0u || (stacks.nodes[st].cell.kind != CELL_VALUE &&
                                     stacks.nodes[st].cell.kind != CELL_ROW)) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc,
                                       "MARK_SPAN requires V or Lrow on stack");
                        fn_ok = false;
                    }
                    break;
                case NP_OP_ENV_ENTER: {
                    pool_status_t eps2 = env_pool_intern(&envs, env, ins->x,
                                                         &out_ver->verify_steps_used, max_steps, &env);
                    if (eps2 != POOL_OK) {
                        set_verify_err(diag,
                                       eps2 == POOL_ERR_VERIFY ? NP_E_VERIFY : NP_E_RESOURCE,
                                       eps2 == POOL_ERR_BUDGET ? MVP_PROTO_VERIFY_LIMIT :
                                       (eps2 == POOL_ERR_OOM ? MVP_PROTO_OOM : MVP_PROTO_NONE),
                                       fi, gpc, "ENV_ENTER invalid size or verifier budget exceeded");
                        fn_ok = false;
                    }
                    break;
                }
                case NP_OP_ENV_EXIT:
                    if (env == base_env) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "ENV_EXIT underflows base frame env");
                        fn_ok = false;
                        break;
                    }
                    env = envs.nodes[env].parent;
                    break;
                case NP_OP_EXEC_BLOCK:
                    if (cap_child_by_pc[gpc] != ins->x) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "EXEC_BLOCK capture mismatch");
                        fn_ok = false;
                        break;
                    }
                    V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_IS_INIT:
                    V_POP(CELL_PLACE, "IS_INIT requires L");
                    if (fn_ok) V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_HAS_CHILD:
                    if (ins->x >= pkg->string_count || pkg->strings[ins->x].length == 0u ||
                        pkg->strings[ins->x].has_nul) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "HAS_CHILD symbol STR invalid");
                        fn_ok = false;
                        break;
                    }
                    V_POP(CELL_VALUE, "HAS_CHILD requires owner Ref V");
                    if (fn_ok) V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_APPEND:
                case NP_OP_SET_PAYLOAD:
                    V_POP(CELL_VALUE, "APPEND/SET_PAYLOAD requires value V");
                    if (fn_ok) V_POP(CELL_VALUE, "APPEND/SET_PAYLOAD requires target Ref V");
                    break;
                case NP_OP_ADD:
                case NP_OP_SUB:
                case NP_OP_MUL:
                case NP_OP_DIV:
                case NP_OP_EQ:
                    V_POP(CELL_VALUE, "Binary op requires RHS V");
                    if (fn_ok) V_POP(CELL_VALUE, "Binary op requires LHS V");
                    if (fn_ok) V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_NEG:
                case NP_OP_NOT:
                    V_POP(CELL_VALUE, "Unary op requires V");
                    if (fn_ok) V_PUSH(CELL_VALUE, 0, 0);
                    break;
                case NP_OP_PREP_INNER:
                    if (ins->x >= pkg->string_count || pkg->strings[ins->x].length == 0u ||
                        pkg->strings[ins->x].has_nul || ins->y >= pkg->sig_count ||
                        pkg->sigs[ins->y].convention != NP_CONV_INNER) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "PREP_INNER invalid symbol or SIG");
                        fn_ok = false;
                        break;
                    }
                    V_POP(CELL_VALUE, "PREP_INNER requires owner Ref V");
                    if (fn_ok) V_PUSH(CELL_INNER_OWNER, ins->y, ins->x);
                    break;
                case NP_OP_CALL_STATIC:
                case NP_OP_CALL_IMPORT:
                case NP_OP_CALL_REF:
                case NP_OP_CALL_INNER: {
                    uint32_t sig_idx = (ins->op == NP_OP_CALL_REF) ? ins->x : ins->y;
                    if (sig_idx >= pkg->sig_count) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "CALL sig index out of range");
                        fn_ok = false;
                        break;
                    }
                    const napp_sig_t *csig = &pkg->sigs[sig_idx];
                    for (uint32_t k = csig->explicit_count; k > 0 && fn_ok; k--) {
                        const napp_param_t *ep = &pkg->params[csig->first_param + (k - 1u)];
                        stack_cell_kind_t need = (ep->mode == NP_MODE_ROW) ? CELL_ROWARG : CELL_ARG;
                        V_POP(need, "CALL explicit argument stack kind mismatch");
                    }
                    if (!fn_ok) break;
                    if (ins->op == NP_OP_CALL_INNER) {
                        if (csig->convention != NP_CONV_INNER) {
                            set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "CALL_INNER requires inner SIG");
                            fn_ok = false;
                            break;
                        }
                        if (csig->destination_param != NAPP_NONE) {
                            V_POP(CELL_ARG, "CALL_INNER destination must be A");
                        }
                        if (fn_ok) {
                            if (st == 0u || stacks.nodes[st].cell.kind != CELL_INNER_OWNER ||
                                stacks.nodes[st].cell.sym_str != ins->x ||
                                !napp_sigs_structurally_equal(pkg, stacks.nodes[st].cell.sig_idx, sig_idx)) {
                                set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc,
                                               "CALL_INNER missing matching prepared owner");
                                fn_ok = false;
                                break;
                            }
                            st = stacks.nodes[st].parent;
                        }
                    } else {
                        if (csig->convention == NP_CONV_INNER || csig->destination_param != NAPP_NONE) {
                            set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc,
                                           "CALL_STATIC/IMPORT/REF cannot use inner SIG or destination");
                            fn_ok = false;
                            break;
                        }
                        if (csig->receiver_param != NAPP_NONE) {
                            V_POP(CELL_ARG, "External call receiver must be A");
                        }
                        if (!fn_ok) break;
                        if (ins->op == NP_OP_CALL_IMPORT) {
                            if (ins->x >= pkg->import_count ||
                                !napp_sigs_structurally_equal(pkg, pkg->imports[ins->x].sig_idx, sig_idx)) {
                                set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc,
                                               "CALL_IMPORT index or signature mismatch");
                                fn_ok = false;
                                break;
                            }
                        } else {
                            V_POP(CELL_VALUE, "CALL_STATIC/CALL_REF requires callable Ref V");
                            if (fn_ok && ins->op == NP_OP_CALL_STATIC) {
                                if (ins->x >= pkg->func_count ||
                                    pkg->funcs[ins->x].flags != NP_FUNC_CALLABLE ||
                                    pkg->funcs[ins->x].lexical_parent_func != NAPP_NONE ||
                                    !napp_sigs_structurally_equal(pkg, pkg->funcs[ins->x].sig_idx, sig_idx)) {
                                    set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc,
                                                   "CALL_STATIC target must be capture-free callable with matching SIG");
                                    fn_ok = false;
                                    break;
                                }
                            }
                        }
                    }
                    if (fn_ok) V_PUSH(CELL_VALUE, 0, 0);
                    break;
                }
                case NP_OP_JUMP:
                    if (ins->x < f->code_start || ins->x >= f->code_start + f->code_count) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc,
                                       "JUMP target outside current function");
                        fn_ok = false;
                        break;
                    }
                    V_SEND(ins->x - f->code_start);
                    fallthrough = false;
                    break;
                case NP_OP_BR_FALSE:
                    V_POP(CELL_VALUE, "BR_FALSE requires condition V");
                    if (!fn_ok) break;
                    if (ins->x < f->code_start || ins->x >= f->code_start + f->code_count) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc,
                                       "BR_FALSE target outside current function");
                        fn_ok = false;
                        break;
                    }
                    V_SEND(ins->x - f->code_start);
                    break;
                case NP_OP_EMIT:
                    V_POP(CELL_VALUE, "EMIT requires V");
                    break;
                case NP_OP_END:
                    if (st != 0u || env != base_env) {
                        set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc,
                                       "END requires empty operand stack and base lexical env");
                        fn_ok = false;
                        break;
                    }
                    fallthrough = false;
                    break;
                default:
                    set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, gpc, "Unhandled opcode in verifier");
                    fn_ok = false;
                    break;
            }

            if (fn_ok) {
                uint32_t h = stacks.nodes[st].height;
                if (h > peak_stack) peak_stack = h;
                if (fallthrough) {
                    V_SEND(lpc + 1u);
                }
            }
#undef V_POP
#undef V_PUSH
#undef V_SEND
        }

        if (fn_ok) {
            for (uint32_t lpc = 0; lpc < f->code_count; lpc++) {
                if (!states[lpc].visited) {
                    set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, f->code_start + lpc,
                                   "Unreachable instruction detected");
                    fn_ok = false;
                    break;
                }
            }
            if (fn_ok && pkg->code[f->code_start + f->code_count - 1u].op != NP_OP_END) {
                set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, f->code_start + f->code_count - 1u,
                               "Function must terminate with END");
                fn_ok = false;
            }
            if (fn_ok && peak_stack != f->max_stack) {
                set_verify_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, f->code_start,
                               "FUNC maxStack does not match exact static peak stack height");
                fn_ok = false;
            }
        }

        free(states);
        free(queue);

        if (!fn_ok) goto fail_p1;
        out_ver->computed_max_stack[fi] = peak_stack;
    }

    free(cap_child_by_pc);
    free(captured_env_for_func);
    free(has_captured_env);
    stack_pool_free(&stacks);
    env_pool_free(&envs);
    return true;

fail_p1:
    free(cap_child_by_pc);
    free(captured_env_for_func);
    free(has_captured_env);
    stack_pool_free(&stacks);
    env_pool_free(&envs);
    return false;
}

/* ---------------- Pass 2: Strict MVP Admission & CALL_REF Prover ---------------- */

#define NAPP_MAX_PASS2_ARENA_BYTES (16ULL * 1024ULL * 1024ULL)

typedef enum {
    PROV_UNKNOWN = 0,
    PROV_SCALAR,
    PROV_PLACE,
    PROV_INNER_PLACE,
    PROV_NEW_REF,
    PROV_SLOT_REF,
    PROV_ARG_SCALAR,
    PROV_CALL_RESULT
} prov_kind_t;

typedef struct {
    prov_kind_t kind;
    uint32_t    slot;     /* for PROV_PLACE, PROV_NEW_REF, PROV_SLOT_REF */
    uint32_t    req_mask; /* for PROV_ARG_SCALAR */
    bool        clean;    /* for PROV_SLOT_REF: true iff no side effects since selection */
} prov_cell_t;

typedef struct {
    bool         visited;
    uint32_t     height;
    prov_cell_t *cells; /* allocated length = ms */
} prov_state_t;

static bool prov_cell_eq(prov_cell_t a, prov_cell_t b) {
    return a.kind == b.kind && a.slot == b.slot && a.req_mask == b.req_mask && a.clean == b.clean;
}

static prov_cell_t prov_cell_join(prov_cell_t a, prov_cell_t b,
                                  bool *slot_escaped, uint32_t nloc) {
    if (prov_cell_eq(a, b)) return a;
    if ((a.kind == PROV_SLOT_REF || a.kind == PROV_NEW_REF) && a.slot < nloc) {
        slot_escaped[a.slot] = true;
    }
    if ((b.kind == PROV_SLOT_REF || b.kind == PROV_NEW_REF) && b.slot < nloc) {
        slot_escaped[b.slot] = true;
    }
    prov_cell_t u = { PROV_UNKNOWN, NAPP_NONE, 0u, false };
    return u;
}

static bool is_mvp_admitted_opcode(uint8_t op) {
    switch (op) {
        case NP_OP_NOP:
        case NP_OP_CONST:
        case NP_OP_DROP:
        case NP_OP_DUP:
        case NP_OP_LOCAL:
        case NP_OP_SLOT_REF:
        case NP_OP_NEW:
        case NP_OP_BIND:
        case NP_OP_CHILD:
        case NP_OP_NEW_CHILD:
        case NP_OP_READ:
        case NP_OP_PARAM:
        case NP_OP_LIST:
        case NP_OP_GROUP:
        case NP_OP_SELECT:
        case NP_OP_ROW_TARGET:
        case NP_OP_REPLACE:
        case NP_OP_DESTROY:
        case NP_OP_CLEAR_ROW:
        case NP_OP_MAKE_ARG:
        case NP_OP_ENV_ENTER:
        case NP_OP_ENV_EXIT:
        case NP_OP_EXEC_BLOCK:
        case NP_OP_IS_INIT:
        case NP_OP_HAS_CHILD:
        case NP_OP_APPEND:
        case NP_OP_SET_PAYLOAD:
        case NP_OP_MARK_SPAN:
        case NP_OP_ADD:
        case NP_OP_SUB:
        case NP_OP_MUL:
        case NP_OP_DIV:
        case NP_OP_NEG:
        case NP_OP_EQ:
        case NP_OP_NOT:
        case NP_OP_READ_ROW:
        case NP_OP_JUMP:
        case NP_OP_BR_FALSE:
        case NP_OP_REPEAT_MARK:
        case NP_OP_EMIT:
        case NP_OP_END:
        case NP_OP_CALL_REF:
            return true;
        default:
            return false;
    }
}

static bool is_mvp_const_tag(uint8_t tag) {
    return tag == NP_TAG_NULL || tag == NP_TAG_INT || tag == NP_TAG_DEC ||
           tag == NP_TAG_BYTE || tag == NP_TAG_CHAR || tag == NP_TAG_TEXT ||
           tag == NP_TAG_LIST;
}

static bool is_mvp_param_type_kind(uint32_t kind) {
    return kind == NP_TAG_INT || kind == NP_TAG_DEC || kind == NP_TAG_BYTE ||
           kind == NP_TAG_CHAR || kind == NP_TAG_TEXT || kind == NP_TAG_LIST ||
           kind == NP_TAG_RESULT;
}

static bool verify_pass2_mvp(const napp_package_t *pkg,
                             uint64_t max_steps,
                             napp_verified_t *out_ver,
                             mvp_diag_t *diag) {
    if (pkg->import_count != 0u || pkg->export_count != 0u ||
        pkg->global_count != 0u || pkg->policy_count != 0u) {
        set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, 0, 0,
                       "Nonempty IMPORT/EXPORT/GLOBAL/POLICY_REQUEST rejected in isolated MVP");
        return false;
    }

    /* Track if any synchronous block accesses outer locals of an ancestor function */
    bool *func_has_outer_block_access = (bool *)calloc(pkg->func_count, sizeof(bool));
    if (!func_has_outer_block_access) {
        set_verify_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, 0, "OOM allocating block access table");
        return false;
    }

    /* 1. Check all functions, signatures, and opcodes against Block 1 allowlist */
    for (uint32_t fi = 0; fi < pkg->func_count; fi++) {
        const napp_func_t *f = &pkg->funcs[fi];
        if (f->flags == NP_FUNC_BLOCK) {
            /* Block functions are admitted only inside root/block chain (not inside CALL_REF callees) */
            uint32_t anc = f->lexical_parent_func;
            while (anc != NAPP_NONE && pkg->funcs[anc].flags == NP_FUNC_BLOCK) {
                anc = pkg->funcs[anc].lexical_parent_func;
            }
            if (anc == NAPP_NONE || pkg->funcs[anc].flags != NP_FUNC_ROOT) {
                free(func_has_outer_block_access);
                set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, f->code_start,
                               "EXEC_BLOCK inside callable closure outside Block 1 subset");
                return false;
            }
        }
        const napp_sig_t *fsig = &pkg->sigs[f->sig_idx];
        if (fsig->convention != NP_CONV_ORDINARY ||
            fsig->receiver_param != NAPP_NONE ||
            fsig->destination_param != NAPP_NONE) {
            free(func_has_outer_block_access);
            set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, f->code_start,
                           "Only ordinary receiverless/destinationless SIG admitted in Block 1");
            return false;
        }
        for (uint32_t k = 0; k < fsig->explicit_count; k++) {
            const napp_param_t *p = &pkg->params[fsig->first_param + k];
            if (p->mode != NP_MODE_VALUE ||
                (p->required_roles & ~NP_ROLE_READ) != 0u ||
                !is_mvp_param_type_kind(pkg->types[p->type_idx].kind)) {
                free(func_has_outer_block_access);
                set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, f->code_start,
                               "Only Read-only VALUE parameters admitted in Block 1");
                return false;
            }
        }

        for (uint32_t lpc = 0; lpc < f->code_count; lpc++) {
            uint32_t gpc = f->code_start + lpc;
            const napp_insn_t *ins = &pkg->code[gpc];
            if (!is_mvp_admitted_opcode(ins->op)) {
                free(func_has_outer_block_access);
                set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                               "Opcode outside Block 1 allowlist");
                return false;
            }
            if (ins->op == NP_OP_CONST) {
                uint8_t tag = pkg->consts[ins->x].tag;
                if (!is_mvp_const_tag(tag)) {
                    free(func_has_outer_block_access);
                    set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                                   "Non-admitted CONST tag outside Block 1 subset");
                    return false;
                }
            }
            if (f->flags == NP_FUNC_CALLABLE) {
                /* Callable closures MUST remain strictly capture-free (Block 2 for captured closures) */
                if ((ins->op == NP_OP_LOCAL && ins->y != 0u) ||
                    ins->op == NP_OP_ENV_ENTER || ins->op == NP_OP_EXEC_BLOCK) {
                    free(func_has_outer_block_access);
                    set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                                   "Captured closure or nested scope inside callable rejected in Block 1");
                    return false;
                }
            } else if (f->flags == NP_FUNC_BLOCK && ins->op == NP_OP_LOCAL && ins->y > 0u) {
                /* Mark ancestors so no outer callable slot can be covertly mutated by a block */
                uint32_t anc = f->lexical_parent_func;
                while (anc != NAPP_NONE) {
                    func_has_outer_block_access[anc] = true;
                    anc = pkg->funcs[anc].lexical_parent_func;
                }
            }
            if (ins->op == NP_OP_PARAM && ins->y != NP_ROLE_READ) {
                free(func_has_outer_block_access);
                set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                               "Configure PARAM read rejected in Block 1");
                return false;
            }
            if (ins->op == NP_OP_MAKE_ARG && ins->x != NP_ROLE_READ) {
                free(func_has_outer_block_access);
                set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                               "MAKE_ARG with non-Read role mask rejected in Block 1");
                return false;
            }
            if (ins->op == NP_OP_NEW) {
                uint32_t tkind = pkg->types[ins->x].kind;
                if (ins->y == NAPP_NONE) {
                    if (tkind != NP_TAG_LIST) {
                        free(func_has_outer_block_access);
                        set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                                       "NEW without closure only admitted for built-in LIST object");
                        return false;
                    }
                } else {
                    if (tkind != NP_TAG_KOMUT || f->flags != NP_FUNC_ROOT) {
                        free(func_has_outer_block_access);
                        set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                                       "Closure NEW only admitted for root-local KOMUT callable");
                        return false;
                    }
                }
            }
            if (ins->op == NP_OP_NEW_CHILD) {
                uint32_t tkind = pkg->types[ins->y].kind;
                if (ins->z != NAPP_NONE || tkind != NP_TAG_LIST) {
                    free(func_has_outer_block_access);
                    set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                                   "NEW_CHILD callable closure or nominal type rejected in Block 1");
                    return false;
                }
            }
        }
    }

    /*
     * 2. Full-function CFG provenance & immutability analysis for CALL_REF.
     *    Proves all 5 conditions of NS-RUNTIME-MVP-001 Section C before execution.
     */
    for (uint32_t fi = 0; fi < pkg->func_count; fi++) {
        const napp_func_t *f = &pkg->funcs[fi];
        uint32_t ms = out_ver->computed_max_stack[fi] > 0u ? out_ver->computed_max_stack[fi] : 1u;
        uint32_t nloc = f->local_count;

        uint64_t total_cells = 0, arena_bytes = 0;
        if (!napp_checked_mul_u64((uint64_t)f->code_count, (uint64_t)ms, &total_cells) ||
            !napp_checked_mul_u64(total_cells, (uint64_t)sizeof(prov_cell_t), &arena_bytes) ||
            arena_bytes > NAPP_MAX_PASS2_ARENA_BYTES) {
            free(func_has_outer_block_access);
            set_verify_err(diag, NP_E_RESOURCE, MVP_PROTO_VERIFY_LIMIT, fi, f->code_start,
                           "Pass 2 provenance arena exceeds hard memory cap");
            return false;
        }

        uint32_t *slot_func_id = (uint32_t *)malloc((size_t)(nloc > 0u ? nloc : 1u) * sizeof(uint32_t));
        uint32_t *slot_new_cnt = (uint32_t *)calloc(nloc > 0u ? nloc : 1u, sizeof(uint32_t));
        bool *slot_noncall_new = (bool *)calloc(nloc > 0u ? nloc : 1u, sizeof(bool));
        bool *slot_has_bind    = (bool *)calloc(nloc > 0u ? nloc : 1u, sizeof(bool));
        bool *slot_escaped     = (bool *)calloc(nloc > 0u ? nloc : 1u, sizeof(bool));
        bool *slot_read_data   = (bool *)calloc(nloc > 0u ? nloc : 1u, sizeof(bool));
        prov_state_t *pstates  = (prov_state_t *)calloc(f->code_count, sizeof(prov_state_t));
        uint32_t *env_depths   = (uint32_t *)calloc(f->code_count, sizeof(uint32_t));
        prov_cell_t  *arena    = (prov_cell_t *)calloc((size_t)total_cells, sizeof(prov_cell_t));
        prov_cell_t  *work_stk = (prov_cell_t *)calloc(ms, sizeof(prov_cell_t));
        bool         *in_queue = (bool *)calloc(f->code_count, sizeof(bool));
        uint32_t     qcap      = f->code_count + 1u;
        uint32_t     *queue    = (uint32_t *)malloc((size_t)qcap * sizeof(uint32_t));

        if (!slot_func_id || !slot_new_cnt || !slot_noncall_new || !slot_has_bind ||
            !slot_escaped || !slot_read_data || !pstates || !env_depths || !arena ||
            !work_stk || !in_queue || !queue) {
            free(slot_func_id); free(slot_new_cnt); free(slot_noncall_new); free(slot_has_bind);
            free(slot_escaped); free(slot_read_data); free(pstates); free(env_depths); free(arena);
            free(work_stk); free(in_queue); free(queue); free(func_has_outer_block_access);
            set_verify_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, f->code_start,
                           "OOM allocating provenance verifier state");
            return false;
        }
        for (uint32_t s = 0; s < nloc; s++) {
            slot_func_id[s] = NAPP_NONE;
            if (func_has_outer_block_access[fi]) {
                /* Conservative closure: if a child block accesses outer locals, no slot is proven immutable for CALL_REF */
                slot_has_bind[s] = true;
                slot_escaped[s] = true;
            }
        }
        for (uint32_t lpc = 0; lpc < f->code_count; lpc++) {
            pstates[lpc].cells = arena + (size_t)lpc * (size_t)ms;
        }

        uint32_t qh = 0u, qt = 0u;
        pstates[0].visited = true;
        pstates[0].height = 0u;
        env_depths[0] = 0u;
        queue[qt] = 0u;
        qt = (qt + 1u) % qcap;
        in_queue[0] = true;

        bool ok = true;
        while (qh != qt && ok) {
            if (++out_ver->verify_steps_used > max_steps) {
                set_verify_err(diag, NP_E_RESOURCE, MVP_PROTO_VERIFY_LIMIT, fi, f->code_start,
                               "Provenance verifier work budget exceeded");
                ok = false;
                break;
            }
            uint32_t lpc = queue[qh];
            qh = (qh + 1u) % qcap;
            in_queue[lpc] = false;

            uint32_t gpc = f->code_start + lpc;
            const napp_insn_t *ins = &pkg->code[gpc];
            uint32_t h = pstates[lpc].height;
            uint32_t cur_edepth = env_depths[lpc];
            if (h > 0u) memcpy(work_stk, pstates[lpc].cells, (size_t)h * sizeof(prov_cell_t));

            bool mutates_state = false;
            bool fallthrough = true;
            uint32_t branch_target = NAPP_NONE;

#define MARK_ESC(cell) do { \
    if (((cell).kind == PROV_SLOT_REF || (cell).kind == PROV_NEW_REF) && (cell).slot < nloc) { \
        slot_escaped[(cell).slot] = true; \
    } \
} while (0)

            switch (ins->op) {
                case NP_OP_NOP:
                    break;
                case NP_OP_CONST:
                    work_stk[h++] = (prov_cell_t){ PROV_SCALAR, NAPP_NONE, 0u, false };
                    break;
                case NP_OP_DROP:
                    h--;
                    break;
                case NP_OP_DUP: {
                    prov_cell_t top = work_stk[h - 1u];
                    MARK_ESC(top);
                    work_stk[h++] = (top.kind == PROV_SCALAR)
                        ? top
                        : (prov_cell_t){ PROV_UNKNOWN, NAPP_NONE, 0u, false };
                    break;
                }
                case NP_OP_LOCAL:
                    if (ins->y == cur_edepth && ins->x < nloc) {
                        work_stk[h++] = (prov_cell_t){ PROV_PLACE, ins->x, 0u, false };
                    } else if (ins->y < cur_edepth) {
                        work_stk[h++] = (prov_cell_t){ PROV_INNER_PLACE, NAPP_NONE, 0u, false };
                    } else {
                        work_stk[h++] = (prov_cell_t){ PROV_UNKNOWN, NAPP_NONE, 0u, false };
                    }
                    break;
                case NP_OP_IS_INIT:
                    h--;
                    work_stk[h++] = (prov_cell_t){ PROV_SCALAR, NAPP_NONE, 0u, false };
                    break;
                case NP_OP_SLOT_REF: {
                    prov_cell_t pl = work_stk[--h];
                    if (pl.kind == PROV_PLACE && pl.slot < nloc) {
                        work_stk[h++] = (prov_cell_t){ PROV_SLOT_REF, pl.slot, 0u, true };
                    } else {
                        work_stk[h++] = (prov_cell_t){ PROV_UNKNOWN, NAPP_NONE, 0u, false };
                    }
                    break;
                }
                case NP_OP_NEW: {
                    prov_cell_t pl = work_stk[--h];
                    mutates_state = true;
                    if (pl.kind == PROV_PLACE && pl.slot < nloc) {
                        uint32_t s = pl.slot;
                        if (ins->y == NAPP_NONE) {
                            slot_noncall_new[s] = true;
                        } else {
                            if (slot_new_cnt[s] == 0u) {
                                slot_func_id[s] = ins->y;
                                slot_new_cnt[s] = 1u;
                            } else if (slot_func_id[s] != ins->y) {
                                slot_new_cnt[s] = 2u; /* multiple distinct targets */
                            }
                        }
                        work_stk[h++] = (prov_cell_t){ PROV_NEW_REF, s, 0u, false };
                    } else if (pl.kind == PROV_INNER_PLACE) {
                        work_stk[h++] = (prov_cell_t){ PROV_UNKNOWN, NAPP_NONE, 0u, false };
                    } else {
                        for (uint32_t s = 0; s < nloc; s++) slot_noncall_new[s] = true;
                        work_stk[h++] = (prov_cell_t){ PROV_UNKNOWN, NAPP_NONE, 0u, false };
                    }
                    break;
                }
                case NP_OP_BIND: {
                    prov_cell_t rhs = work_stk[--h];
                    prov_cell_t dst = work_stk[--h];
                    mutates_state = true;
                    MARK_ESC(rhs);
                    if (dst.kind == PROV_PLACE && dst.slot < nloc) {
                        slot_has_bind[dst.slot] = true;
                    } else if (dst.kind != PROV_INNER_PLACE) {
                        for (uint32_t s = 0; s < nloc; s++) slot_has_bind[s] = true;
                    }
                    break;
                }
                case NP_OP_CHILD: {
                    prov_cell_t parent = work_stk[--h];
                    MARK_ESC(parent);
                    work_stk[h++] = (prov_cell_t){ PROV_INNER_PLACE, NAPP_NONE, 0u, false };
                    break;
                }
                case NP_OP_NEW_CHILD: {
                    prov_cell_t owner = work_stk[--h];
                    MARK_ESC(owner);
                    mutates_state = true;
                    work_stk[h++] = (prov_cell_t){ PROV_UNKNOWN, NAPP_NONE, 0u, false };
                    break;
                }
                case NP_OP_HAS_CHILD: {
                    prov_cell_t owner = work_stk[--h];
                    MARK_ESC(owner);
                    work_stk[h++] = (prov_cell_t){ PROV_SCALAR, NAPP_NONE, 0u, false };
                    break;
                }
                case NP_OP_ENV_ENTER:
                    cur_edepth++;
                    break;
                case NP_OP_ENV_EXIT:
                    if (cur_edepth > 0u) cur_edepth--;
                    break;
                case NP_OP_EXEC_BLOCK:
                    mutates_state = true;
                    work_stk[h++] = (prov_cell_t){ PROV_CALL_RESULT, NAPP_NONE, 0u, false };
                    break;
                case NP_OP_LIST:
                case NP_OP_GROUP: {
                    for (uint32_t k = 0; k < ins->x; k++) {
                        prov_cell_t el = work_stk[--h];
                        MARK_ESC(el);
                    }
                    work_stk[h++] = (prov_cell_t){ PROV_SCALAR, NAPP_NONE, 0u, false };
                    break;
                }
                case NP_OP_SELECT: {
                    for (uint32_t k = 0; k < ins->x; k++) {
                        prov_cell_t ax = work_stk[--h];
                        MARK_ESC(ax);
                    }
                    prov_cell_t base = work_stk[--h];
                    MARK_ESC(base);
                    work_stk[h++] = (prov_cell_t){ PROV_UNKNOWN, NAPP_NONE, 0u, false };
                    break;
                }
                case NP_OP_ROW_TARGET: {
                    for (uint32_t k = 0; k < ins->x; k++) {
                        prov_cell_t ax = work_stk[--h];
                        MARK_ESC(ax);
                    }
                    prov_cell_t base = work_stk[--h];
                    MARK_ESC(base);
                    work_stk[h++] = (prov_cell_t){ PROV_UNKNOWN, NAPP_NONE, 0u, false };
                    break;
                }
                case NP_OP_READ_ROW: {
                    h--; /* Lrow */
                    work_stk[h++] = (prov_cell_t){ PROV_UNKNOWN, NAPP_NONE, 0u, false };
                    break;
                }
                case NP_OP_REPLACE: {
                    prov_cell_t rhs = work_stk[--h];
                    h--; /* Lrow */
                    MARK_ESC(rhs);
                    mutates_state = true;
                    break;
                }
                case NP_OP_CLEAR_ROW:
                    h--; /* Lrow */
                    mutates_state = true;
                    break;
                case NP_OP_DESTROY: {
                    prov_cell_t tgt = work_stk[--h];
                    MARK_ESC(tgt);
                    if (tgt.kind == PROV_SLOT_REF && tgt.slot < nloc) slot_has_bind[tgt.slot] = true;
                    mutates_state = true;
                    break;
                }
                case NP_OP_APPEND:
                case NP_OP_SET_PAYLOAD: {
                    prov_cell_t val = work_stk[--h];
                    prov_cell_t ref = work_stk[--h];
                    MARK_ESC(val);
                    MARK_ESC(ref);
                    mutates_state = true;
                    break;
                }
                case NP_OP_READ: {
                    prov_cell_t ref = work_stk[--h];
                    if (ref.kind == PROV_NEW_REF && ref.slot < nloc) slot_escaped[ref.slot] = true;
                    if (ref.kind == PROV_SLOT_REF && ref.slot < nloc) slot_read_data[ref.slot] = true;
                    work_stk[h++] = (prov_cell_t){ PROV_SCALAR, NAPP_NONE, 0u, false };
                    break;
                }
                case NP_OP_PARAM:
                    work_stk[h++] = (prov_cell_t){ PROV_SCALAR, NAPP_NONE, 0u, false };
                    break;
                case NP_OP_MARK_SPAN:
                    /* Preserves provenance (including PROV_SLOT_REF and PROV_SCALAR) */
                    break;
                case NP_OP_MAKE_ARG: {
                    prov_cell_t v = work_stk[--h];
                    MARK_ESC(v);
                    if (v.kind == PROV_SCALAR) {
                        work_stk[h++] = (prov_cell_t){ PROV_ARG_SCALAR, NAPP_NONE, ins->x, false };
                    } else {
                        work_stk[h++] = (prov_cell_t){ PROV_UNKNOWN, NAPP_NONE, 0u, false };
                    }
                    break;
                }
                case NP_OP_ADD:
                case NP_OP_SUB:
                case NP_OP_MUL:
                case NP_OP_DIV:
                case NP_OP_EQ: {
                    prov_cell_t r = work_stk[--h];
                    prov_cell_t l = work_stk[--h];
                    MARK_ESC(r);
                    MARK_ESC(l);
                    work_stk[h++] = (prov_cell_t){ PROV_SCALAR, NAPP_NONE, 0u, false };
                    break;
                }
                case NP_OP_NEG:
                case NP_OP_NOT: {
                    prov_cell_t v = work_stk[--h];
                    MARK_ESC(v);
                    work_stk[h++] = (prov_cell_t){ PROV_SCALAR, NAPP_NONE, 0u, false };
                    break;
                }
                case NP_OP_EMIT: {
                    prov_cell_t v = work_stk[--h];
                    mutates_state = true;
                    MARK_ESC(v);
                    break;
                }
                case NP_OP_REPEAT_MARK:
                    mutates_state = true;
                    break;
                case NP_OP_JUMP:
                    branch_target = ins->x - f->code_start;
                    fallthrough = false;
                    break;
                case NP_OP_BR_FALSE: {
                    prov_cell_t cond = work_stk[--h];
                    MARK_ESC(cond);
                    branch_target = ins->x - f->code_start;
                    break;
                }
                case NP_OP_CALL_REF: {
                    const napp_sig_t *csig = &pkg->sigs[ins->x];
                    h -= csig->explicit_count;
                    h--; /* callable ref */
                    mutates_state = true;
                    work_stk[h++] = (prov_cell_t){ PROV_CALL_RESULT, NAPP_NONE, 0u, false };
                    break;
                }
                case NP_OP_END:
                    fallthrough = false;
                    break;
                default:
                    break;
            }
#undef MARK_ESC

            /* Side effects invalidate clean selection on any live PROV_SLOT_REF on stack */
            if (mutates_state) {
                for (uint32_t k = 0; k < h; k++) {
                    if (work_stk[k].kind == PROV_SLOT_REF) {
                        work_stk[k].clean = false;
                    }
                }
            }

            uint32_t succs[2];
            uint32_t nsucc = 0u;
            if (branch_target != NAPP_NONE) succs[nsucc++] = branch_target;
            if (fallthrough) succs[nsucc++] = lpc + 1u;

            for (uint32_t si = 0; si < nsucc; si++) {
                uint32_t nl = succs[si];
                if (!pstates[nl].visited) {
                    pstates[nl].visited = true;
                    pstates[nl].height = h;
                    env_depths[nl] = cur_edepth;
                    if (h > 0u) memcpy(pstates[nl].cells, work_stk, (size_t)h * sizeof(prov_cell_t));
                    if (!in_queue[nl]) {
                        queue[qt] = nl;
                        qt = (qt + 1u) % qcap;
                        in_queue[nl] = true;
                    }
                } else {
                    bool changed = false;
                    for (uint32_t k = 0; k < h; k++) {
                        prov_cell_t j = prov_cell_join(pstates[nl].cells[k], work_stk[k],
                                                       slot_escaped, nloc);
                        if (!prov_cell_eq(j, pstates[nl].cells[k])) {
                            pstates[nl].cells[k] = j;
                            changed = true;
                        }
                    }
                    if (changed && !in_queue[nl]) {
                        queue[qt] = nl;
                        qt = (qt + 1u) % qcap;
                        in_queue[nl] = true;
                    }
                }
            }
        }

        /* Now audit every CALL_REF in FUNC[fi] against converged provenance + slot immutability */
        if (ok) {
            for (uint32_t lpc = 0; lpc < f->code_count; lpc++) {
                uint32_t gpc = f->code_start + lpc;
                const napp_insn_t *ins = &pkg->code[gpc];
                if (ins->op != NP_OP_CALL_REF) continue;

                const napp_sig_t *csig = &pkg->sigs[ins->x];
                if (csig->convention != NP_CONV_ORDINARY ||
                    csig->receiver_param != NAPP_NONE ||
                    csig->destination_param != NAPP_NONE) {
                    set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                                   "CALL_REF requires ordinary receiverless/destinationless SIG");
                    ok = false;
                    break;
                }

                uint32_t h = pstates[lpc].height;
                uint32_t base_args = h - csig->explicit_count;
                uint32_t callable_idx = base_args - 1u;

                /* Check every explicit argument is pure Read-only VALUE */
                for (uint32_t a = 0; a < csig->explicit_count; a++) {
                    const napp_param_t *p = &pkg->params[csig->first_param + a];
                    prov_cell_t ac = pstates[lpc].cells[base_args + a];
                    if (p->mode != NP_MODE_VALUE ||
                        !is_mvp_param_type_kind(pkg->types[p->type_idx].kind) ||
                        (p->required_roles & ~NP_ROLE_READ) != 0u ||
                        ac.kind != PROV_ARG_SCALAR ||
                        ac.req_mask != NP_ROLE_READ ||
                        (ac.req_mask & p->required_roles) != p->required_roles) {
                        set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                                       "CALL_REF argument failed pure Read-only VALUE provenance proof");
                        ok = false;
                        break;
                    }
                }
                if (!ok) break;

                prov_cell_t ccell = pstates[lpc].cells[callable_idx];
                if (ccell.kind != PROV_SLOT_REF || !ccell.clean || ccell.slot >= nloc) {
                    set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                                   "CALL_REF target is dynamic, side-effect-tainted, or unproven");
                    ok = false;
                    break;
                }
                uint32_t slot = ccell.slot;
                if (slot_new_cnt[slot] != 1u || slot_noncall_new[slot] ||
                    slot_has_bind[slot] || slot_escaped[slot] || slot_read_data[slot]) {
                    set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                                   "CALL_REF local slot is mutable, aliased, escaped, or non-unique");
                    ok = false;
                    break;
                }
                uint32_t target_func = slot_func_id[slot];
                if (target_func >= pkg->func_count ||
                    pkg->funcs[target_func].flags != NP_FUNC_CALLABLE ||
                    target_func == fi) {
                    set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                                   "CALL_REF proven target is invalid or self-recursive");
                    ok = false;
                    break;
                }
                if (!napp_sigs_structurally_equal(pkg, ins->x, pkg->funcs[target_func].sig_idx)) {
                    set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                                   "CALL_REF SIG does not structurally match proven target FUNC SIG");
                    ok = false;
                    break;
                }
                if (fi != pkg->header.entry_func) {
                    set_verify_err(diag, NP_OK, MVP_PROTO_UNSUPPORTED_MVP, fi, gpc,
                                   "Nested CALL_REF inside callee rejected in narrow MVP");
                    ok = false;
                    break;
                }

                out_ver->proven_call_targets[gpc] = target_func;
                out_ver->proven_call_slots[gpc] = slot;
            }
        }

        free(slot_func_id); free(slot_new_cnt); free(slot_noncall_new); free(slot_has_bind);
        free(slot_escaped); free(slot_read_data); free(pstates); free(env_depths); free(arena);
        free(work_stk); free(in_queue); free(queue);

        if (!ok) {
            free(func_has_outer_block_access);
            return false;
        }
    }

    free(func_has_outer_block_access);
    out_ver->mvp_admitted = true;
    return true;
}

bool napp_verify_package(const napp_package_t *pkg,
                         const napp_verify_opts_t *opts,
                         napp_verified_t *out_ver,
                         mvp_diag_t *diag) {
    memset(out_ver, 0, sizeof(*out_ver));
    if (diag) memset(diag, 0, sizeof(*diag));

    uint64_t budget = (opts && opts->max_verify_steps > 0ULL)
                          ? opts->max_verify_steps
                          : NAPP_DEFAULT_VERIFY_BUDGET;
    bool enforce_mvp = opts ? opts->enforce_mvp_subset : true;

    out_ver->proven_call_targets = (uint32_t *)malloc((size_t)(pkg->code_count > 0u ? pkg->code_count : 1u) * sizeof(uint32_t));
    out_ver->proven_call_slots = (uint32_t *)malloc((size_t)(pkg->code_count > 0u ? pkg->code_count : 1u) * sizeof(uint32_t));
    out_ver->computed_max_stack = (uint32_t *)calloc(pkg->func_count > 0u ? pkg->func_count : 1u, sizeof(uint32_t));
    if (!out_ver->proven_call_targets || !out_ver->proven_call_slots || !out_ver->computed_max_stack) {
        napp_verified_free(out_ver);
        set_verify_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, 0, "OOM allocating verifier output");
        return false;
    }
    for (uint32_t i = 0; i < pkg->code_count; i++) {
        out_ver->proven_call_targets[i] = NAPP_NONE;
        out_ver->proven_call_slots[i] = NAPP_NONE;
    }

    if (!verify_pass1_abi(pkg, budget, out_ver, diag)) {
        napp_verified_free(out_ver);
        return false;
    }

    if (enforce_mvp) {
        if (!verify_pass2_mvp(pkg, budget, out_ver, diag)) {
            napp_verified_free(out_ver);
            return false;
        }
    }

    return true;
}

void napp_verified_free(napp_verified_t *ver) {
    if (!ver) return;
    free(ver->proven_call_targets);
    free(ver->proven_call_slots);
    free(ver->computed_max_stack);
    memset(ver, 0, sizeof(*ver));
}
