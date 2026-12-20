#include "napp_vm.h"

#include <limits.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* ---------------- Bounded Arena Allocator ---------------- */

typedef struct {
    uint8_t *base;
    size_t   cap;
    size_t   used;
} vm_arena_t;

static bool vm_arena_init(vm_arena_t *a, size_t cap) {
    a->base = (uint8_t *)calloc(1u, cap > 0u ? cap : 1u);
    if (!a->base) return false;
    a->cap = cap;
    a->used = 0u;
    return true;
}

static void vm_arena_free(vm_arena_t *a) {
    free(a->base);
    a->base = NULL;
    a->cap = 0u;
    a->used = 0u;
}

static void *vm_arena_alloc(vm_arena_t *a, size_t nbytes) {
    size_t align_mask = 7u;
    size_t start = (a->used + align_mask) & ~align_mask;
    if (start < a->used) return NULL;
    if (nbytes > a->cap || start > a->cap - nbytes) return NULL;
    void *ptr = a->base + start;
    memset(ptr, 0, nbytes);
    a->used = start + nbytes;
    return ptr;
}

/* ---------------- Generation-Checked Handle Table ---------------- */

typedef enum {
    HOBJ_NONE        = 0,
    HOBJ_ENTITY      = 1,
    HOBJ_REF         = 2,
    HOBJ_PATH        = 3,
    HOBJ_ROOT_ANCHOR = 4,
    HOBJ_CLOSURE     = 5,
    HOBJ_ARG         = 6,
    HOBJ_LVALUE      = 7,
    HOBJ_ENV         = 8,
    HOBJ_TUT_EVENT   = 9,
    HOBJ_VECTOR      = 10
} hobj_kind_t;

typedef struct {
    void     *body;
    uint32_t  generation;
    uint8_t   kind;
    uint8_t   alive;
    uint16_t  flags;
} handle_slot_t;

static inline uint64_t make_handle(uint32_t slot, uint32_t gen) {
    return ((uint64_t)gen << 32) | (uint64_t)slot;
}

static inline uint32_t handle_slot(uint64_t h) {
    return (uint32_t)(h & 0xFFFFFFFFULL);
}

static inline uint32_t handle_gen(uint64_t h) {
    return (uint32_t)(h >> 32);
}

/* ---------------- ABI 1.1 Runtime Objects ---------------- */

#define LOCAL_OWNER_MASK (NP_ROLE_ACCESS | NP_ROLE_READ | NP_ROLE_TRANSFER | \
                          NP_ROLE_CONFIGURE | NP_ROLE_ENTER | NP_ROLE_CALL | \
                          NP_ROLE_BIND | NP_ROLE_DESTROY)

typedef struct {
    uint32_t   nominal_type;
    uint32_t   ceiling;
    np_value_t payload;
    uint64_t   children_map;
    uint64_t   closure;
} rt_entity_t;

typedef struct {
    uint64_t entity;
    uint64_t route;
    uint64_t borrow_frame_id;
    uint32_t ceiling;
    uint32_t policy_id;
} rt_ref_t;

typedef struct {
    uint64_t parent_route;
    uint64_t root_anchor;
    uint32_t symbol;
    uint32_t approved_mask;
} rt_path_t;

typedef struct {
    uint64_t target;
    uint32_t kind; /* 0 = lexical Env */
    uint32_t policy_index;
} rt_root_anchor_t;

typedef struct {
    uint32_t module;
    uint32_t function;
    uint64_t lexical_env;
    uint64_t owner_ref;
} rt_closure_t;

typedef struct {
    np_value_t operand;
    uint32_t   requested_mask;
    uint32_t   origin_pc;
} rt_arg_t;

typedef struct {
    uint64_t owner;
    uint64_t route;
    uint32_t index;
    uint16_t kind; /* 0 = LOCAL */
    uint16_t depth;
    uint32_t source_module;
    uint32_t role_pc;
    uint64_t borrow_frame_id;
} rt_lvalue_t;

typedef struct {
    uint64_t    parent_env;
    uint32_t    slot_count;
    np_value_t *bound_refs;
    uint8_t    *init_bitmap;
} rt_env_t;

typedef struct {
    uint64_t   invocation;
    uint64_t   iteration;
    uint64_t   seq;
    np_value_t contribution;
} rt_tut_event_t;

typedef struct {
    uint32_t    length;
    np_value_t *items;
} rt_vector_t;

typedef struct {
    np_value_t value;
    uint32_t   effective_mask;
    uint32_t   param_idx;
    uint32_t   origin_module;
    uint32_t   origin_pc;
} rt_param_sidecar_t;

typedef struct {
    uint64_t *handles;
    uint32_t  count;
    uint32_t  cap;
} rt_event_vec_t;

typedef struct {
    uint64_t            frame_id;
    uint64_t            dynamic_parent;
    uint64_t            invocation;
    uint64_t            iteration;
    uint64_t            base_env;
    uint64_t            current_env;
    uint64_t            receiver_ref;
    uint32_t            func_idx;
    uint32_t            pc;
    uint32_t            call_pc;
    uint32_t            return_pc;
    uint32_t            stack_base;
    uint32_t            local_count;
    bool                repeat_flag;
    rt_param_sidecar_t *params;
    uint32_t            param_count;
    rt_event_vec_t      outgoing;
    rt_event_vec_t      incoming;
} rt_frame_t;

typedef struct {
    uint32_t       func_idx;
    uint64_t       invocation;
    rt_event_vec_t outgoing_snapshot;
} rt_callee_log_t;

typedef struct {
    const napp_package_t  *pkg;
    const napp_verified_t *ver;
    vm_arena_t             arena;

    handle_slot_t         *htable;
    uint32_t               hcount;
    uint32_t               hcap;

    np_value_t            *op_stack;
    uint32_t              *origin_stack;
    uint32_t               sp;
    uint32_t               op_cap;

    rt_frame_t            *frames;
    uint32_t               frame_depth;
    uint32_t               max_frames;
    uint32_t               peak_frames;

    uint64_t               next_frame_id;
    uint64_t               next_invocation;
    uint64_t               next_event_seq;
    uint64_t               steps_executed;
    uint64_t               max_steps;

    rt_callee_log_t       *callee_logs;
    uint32_t               callee_log_count;
    uint32_t               callee_log_cap;
} vm_state_t;

static void vm_set_err(mvp_diag_t *diag, np_status abi, mvp_proto_diag_t proto,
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

static bool vm_alloc_handle(vm_state_t *vm, hobj_kind_t kind, size_t body_size,
                            uint64_t *out_handle, void **out_body) {
    if (vm->hcount >= vm->hcap) {
        uint32_t new_cap = (vm->hcap == 0u) ? 64u : vm->hcap * 2u;
        if (new_cap < vm->hcap) return false;
        handle_slot_t *nt = (handle_slot_t *)vm_arena_alloc(&vm->arena, (size_t)new_cap * sizeof(handle_slot_t));
        if (!nt) return false;
        if (vm->htable && vm->hcount > 0u) {
            memcpy(nt, vm->htable, (size_t)vm->hcount * sizeof(handle_slot_t));
        }
        vm->htable = nt;
        vm->hcap = new_cap;
        if (vm->hcount == 0u) vm->hcount = 1u; /* slot 0 reserved */
    }
    void *body = vm_arena_alloc(&vm->arena, body_size);
    if (!body) return false;
    uint32_t slot = vm->hcount++;
    vm->htable[slot].body = body;
    vm->htable[slot].generation = 1u;
    vm->htable[slot].kind = (uint8_t)kind;
    vm->htable[slot].alive = 1u;
    vm->htable[slot].flags = 0u;
    *out_handle = make_handle(slot, 1u);
    *out_body = body;
    return true;
}

static void *vm_resolve_handle(const vm_state_t *vm, uint64_t h, hobj_kind_t expected) {
    uint32_t slot = handle_slot(h);
    uint32_t gen = handle_gen(h);
    if (slot == 0u || gen == 0u || slot >= vm->hcount) return NULL;
    const handle_slot_t *s = &vm->htable[slot];
    if (!s->alive || s->generation != gen || s->kind != (uint8_t)expected) return NULL;
    return s->body;
}

static bool vm_is_frame_active(const vm_state_t *vm, uint64_t frame_id) {
    if (frame_id == 0ULL) return true;
    for (uint32_t i = 0; i < vm->frame_depth; i++) {
        if (vm->frames[i].frame_id == frame_id) return true;
    }
    return false;
}

static bool vm_event_vec_reserve(vm_state_t *vm, rt_event_vec_t *v, uint32_t extra) {
    uint32_t need = 0;
    if (!napp_checked_add_u32(v->count, extra, &need)) return false;
    if (need <= v->cap) return true;
    uint32_t ncap = (v->cap == 0u) ? 4u : v->cap;
    while (ncap < need) {
        if (ncap > UINT32_MAX / 2u) return false;
        ncap *= 2u;
    }
    uint64_t *nh = (uint64_t *)vm_arena_alloc(&vm->arena, (size_t)ncap * sizeof(uint64_t));
    if (!nh) return false;
    if (v->handles && v->count > 0u) {
        memcpy(nh, v->handles, (size_t)v->count * sizeof(uint64_t));
    }
    v->handles = nh;
    v->cap = ncap;
    return true;
}

static bool vm_alloc_env(vm_state_t *vm, uint64_t parent_env, uint32_t slots, uint64_t *out_h) {
    rt_env_t *env = NULL;
    if (!vm_alloc_handle(vm, HOBJ_ENV, sizeof(rt_env_t), out_h, (void **)&env)) return false;
    env->parent_env = parent_env;
    env->slot_count = slots;
    if (slots > 0u) {
        env->bound_refs = (np_value_t *)vm_arena_alloc(&vm->arena, (size_t)slots * sizeof(np_value_t));
        env->init_bitmap = (uint8_t *)vm_arena_alloc(&vm->arena, (size_t)slots * sizeof(uint8_t));
        if (!env->bound_refs || !env->init_bitmap) return false;
    }
    return true;
}

static bool vm_create_local_binding(vm_state_t *vm, uint64_t env_h, uint32_t slot,
                                    uint32_t nominal_type, np_value_t payload,
                                    uint64_t closure_h, uint64_t *out_ref_h) {
    uint64_t ent_h = 0, anchor_h = 0, path_h = 0, ref_h = 0;
    rt_entity_t *ent = NULL;
    rt_root_anchor_t *anc = NULL;
    rt_path_t *path = NULL;
    rt_ref_t *ref = NULL;

    if (!vm_alloc_handle(vm, HOBJ_ENTITY, sizeof(rt_entity_t), &ent_h, (void **)&ent)) return false;
    ent->nominal_type = nominal_type;
    ent->ceiling = LOCAL_OWNER_MASK;
    ent->payload = payload;
    ent->children_map = 0ULL;
    ent->closure = closure_h;

    if (!vm_alloc_handle(vm, HOBJ_ROOT_ANCHOR, sizeof(rt_root_anchor_t), &anchor_h, (void **)&anc)) return false;
    anc->target = env_h;
    anc->kind = 0u; /* lexical Env */
    anc->policy_index = NAPP_NONE;

    if (!vm_alloc_handle(vm, HOBJ_PATH, sizeof(rt_path_t), &path_h, (void **)&path)) return false;
    path->parent_route = 0ULL;
    path->root_anchor = anchor_h;
    path->symbol = slot;
    path->approved_mask = LOCAL_OWNER_MASK;

    if (!vm_alloc_handle(vm, HOBJ_REF, sizeof(rt_ref_t), &ref_h, (void **)&ref)) return false;
    ref->entity = ent_h;
    ref->route = path_h;
    ref->borrow_frame_id = 0ULL;
    ref->ceiling = LOCAL_OWNER_MASK;
    ref->policy_id = 0u;

    rt_env_t *env = (rt_env_t *)vm_resolve_handle(vm, env_h, HOBJ_ENV);
    if (!env || slot >= env->slot_count) return false;
    env->bound_refs[slot] = (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, ref_h };
    env->init_bitmap[slot] = 1u;
    *out_ref_h = ref_h;
    return true;
}

static np_value_t make_singleton_result(np_value_t inner) {
    /* ABI §1: singleton Result cannot wrap another Result */
    if (inner.tag == NP_TAG_RESULT) return inner;
    np_value_t r = { NP_TAG_RESULT, 1u, 0u, (uint32_t)inner.tag, inner.bits };
    return r;
}

static bool unwrap_singleton_for_op(np_value_t v, np_value_t *out, np_status *err_status) {
    if (v.tag == NP_TAG_RESULT) {
        if (v.flags == 1u) {
            out->tag = (uint8_t)v.aux;
            out->flags = 0u;
            out->reserved = 0u;
            out->aux = 0u;
            out->bits = v.bits;
            return true;
        }
        if (v.bits == 0ULL) {
            *err_status = NP_E_EMPTY;
            return false;
        }
        *err_status = NP_E_TYPE;
        return false;
    }
    *out = v;
    return true;
}

static bool value_to_i64(np_value_t v, int64_t *out, np_status *err) {
    np_value_t u;
    if (!unwrap_singleton_for_op(v, &u, err)) return false;
    if (u.tag == NP_TAG_NULL) { *err = NP_E_NULL; return false; }
    if (u.tag == NP_TAG_INT) {
        *out = (int64_t)u.bits;
        return true;
    }
    if (u.tag == NP_TAG_BYTE) {
        *out = (int64_t)(u.bits & 0xFFULL);
        return true;
    }
    *err = NP_E_TYPE;
    return false;
}

static bool checked_add_i64(int64_t a, int64_t b, int64_t *out) {
    if ((b > 0 && a > INT64_MAX - b) || (b < 0 && a < INT64_MIN - b)) return false;
    *out = a + b;
    return true;
}

static bool checked_sub_i64(int64_t a, int64_t b, int64_t *out) {
    if ((b < 0 && a > INT64_MAX + b) || (b > 0 && a < INT64_MIN + b)) return false;
    *out = a - b;
    return true;
}

static bool checked_mul_i64(int64_t a, int64_t b, int64_t *out) {
    if (a == 0 || b == 0) { *out = 0; return true; }
    if (a == -1 && b == INT64_MIN) return false;
    if (b == -1 && a == INT64_MIN) return false;
    if (a > 0) {
        if (b > 0) { if (a > INT64_MAX / b) return false; }
        else       { if (b < INT64_MIN / a) return false; }
    } else {
        if (b > 0) { if (a < INT64_MIN / b) return false; }
        else       { if (b < INT64_MAX / a) return false; }
    }
    *out = a * b;
    return true;
}

static bool vm_push(vm_state_t *vm, np_value_t val, uint32_t origin_pc) {
    if (vm->sp >= vm->op_cap) return false;
    vm->op_stack[vm->sp] = val;
    vm->origin_stack[vm->sp] = origin_pc;
    vm->sp++;
    return true;
}

static bool vm_pop(vm_state_t *vm, np_value_t *val, uint32_t *origin_pc) {
    if (vm->sp == 0u) return false;
    vm->sp--;
    if (val) *val = vm->op_stack[vm->sp];
    if (origin_pc) *origin_pc = vm->origin_stack[vm->sp];
    return true;
}

static bool vm_record_callee_log(vm_state_t *vm, const rt_frame_t *callee) {
    if (vm->callee_log_count >= vm->callee_log_cap) {
        uint32_t ncap = (vm->callee_log_cap == 0u) ? 8u : vm->callee_log_cap * 2u;
        if (ncap < vm->callee_log_cap) return false;
        rt_callee_log_t *nl = (rt_callee_log_t *)vm_arena_alloc(&vm->arena, (size_t)ncap * sizeof(rt_callee_log_t));
        if (!nl) return false;
        if (vm->callee_logs && vm->callee_log_count > 0u) {
            memcpy(nl, vm->callee_logs, (size_t)vm->callee_log_count * sizeof(rt_callee_log_t));
        }
        vm->callee_logs = nl;
        vm->callee_log_cap = ncap;
    }
    rt_callee_log_t *entry = &vm->callee_logs[vm->callee_log_count++];
    entry->func_idx = callee->func_idx;
    entry->invocation = callee->invocation;
    entry->outgoing_snapshot.count = callee->outgoing.count;
    entry->outgoing_snapshot.cap = callee->outgoing.count;
    if (callee->outgoing.count > 0u) {
        entry->outgoing_snapshot.handles = (uint64_t *)vm_arena_alloc(
            &vm->arena, (size_t)callee->outgoing.count * sizeof(uint64_t));
        if (!entry->outgoing_snapshot.handles) return false;
        memcpy(entry->outgoing_snapshot.handles, callee->outgoing.handles,
               (size_t)callee->outgoing.count * sizeof(uint64_t));
    }
    return true;
}

/* ---------------- Cycle-Safe Graph Scanners (BIND, EMIT, EQ) ---------------- */

#define VM_GRAPH_MAX_VISITED 4096u
#define VM_GRAPH_MAX_DEPTH   64u

typedef struct {
    uint64_t old_h;
    uint64_t new_h;
} vm_hmap_entry_t;

typedef struct {
    vm_hmap_entry_t *entries;
    uint32_t         count;
    uint32_t         cap;
} vm_hmap_t;

static bool vm_hmap_lookup(const vm_hmap_t *m, uint64_t old_h, uint64_t *out_new) {
    for (uint32_t i = 0; i < m->count; i++) {
        if (m->entries[i].old_h == old_h) {
            if (out_new) *out_new = m->entries[i].new_h;
            return true;
        }
    }
    return false;
}

static bool vm_hmap_insert(vm_state_t *vm, vm_hmap_t *m, uint64_t old_h, uint64_t new_h) {
    if (m->count >= VM_GRAPH_MAX_VISITED) return false;
    if (m->count >= m->cap) {
        uint32_t ncap = (m->cap == 0u) ? 16u : m->cap * 2u;
        if (ncap > VM_GRAPH_MAX_VISITED) ncap = VM_GRAPH_MAX_VISITED;
        vm_hmap_entry_t *ne = (vm_hmap_entry_t *)vm_arena_alloc(&vm->arena, (size_t)ncap * sizeof(vm_hmap_entry_t));
        if (!ne) return false;
        if (m->entries && m->count > 0u) {
            memcpy(ne, m->entries, (size_t)m->count * sizeof(vm_hmap_entry_t));
        }
        m->entries = ne;
        m->cap = ncap;
    }
    m->entries[m->count].old_h = old_h;
    m->entries[m->count].new_h = new_h;
    m->count++;
    return true;
}

/* Iterative cycle-safe borrow escape check for BIND (ABI §8.4) */
static bool vm_check_borrow_escape(vm_state_t *vm, np_value_t root_val,
                                   np_status *err, mvp_proto_diag_t *proto_err) {
    *err = NP_OK;
    *proto_err = MVP_PROTO_NONE;

    uint32_t wcap = 32u, wcnt = 0u;
    np_value_t *work = (np_value_t *)vm_arena_alloc(&vm->arena, (size_t)wcap * sizeof(np_value_t));
    if (!work) { *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM; return false; }

    vm_hmap_t visited = { NULL, 0u, 0u };
    work[wcnt++] = root_val;

    while (wcnt > 0u) {
        np_value_t v = work[--wcnt];
        if (v.tag == NP_TAG_RESULT && v.flags == 1u) {
            np_value_t inner = { (uint8_t)v.aux, 0u, 0u, 0u, v.bits };
            if (wcnt >= wcap) {
                if (wcap >= VM_GRAPH_MAX_VISITED) { *err = NP_E_RESOURCE; return false; }
                uint32_t ncap = wcap * 2u;
                np_value_t *nw = (np_value_t *)vm_arena_alloc(&vm->arena, (size_t)ncap * sizeof(np_value_t));
                if (!nw) { *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM; return false; }
                memcpy(nw, work, (size_t)wcnt * sizeof(np_value_t));
                work = nw;
                wcap = ncap;
            }
            work[wcnt++] = inner;
            continue;
        }
        if (v.tag == NP_TAG_REF) {
            if (vm_hmap_lookup(&visited, v.bits, NULL)) continue;
            if (!vm_hmap_insert(vm, &visited, v.bits, v.bits)) {
                *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM; return false;
            }
            const rt_ref_t *r = (const rt_ref_t *)vm_resolve_handle(vm, v.bits, HOBJ_REF);
            if (!r) { *err = NP_E_NULL; return false; }
            if (r->borrow_frame_id != 0ULL) { *err = NP_E_PERMISSION; return false; }
            const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(vm, r->entity, HOBJ_ENTITY);
            const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(vm, r->route, HOBJ_PATH);
            if (!ent || !path) { *err = NP_E_NULL; return false; }
        } else if ((v.tag == NP_TAG_LIST || v.tag == NP_TAG_RESULT) && v.bits != 0ULL) {
            if (vm_hmap_lookup(&visited, v.bits, NULL)) continue;
            if (!vm_hmap_insert(vm, &visited, v.bits, v.bits)) {
                *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM; return false;
            }
            const rt_vector_t *vec = (const rt_vector_t *)vm_resolve_handle(vm, v.bits, HOBJ_VECTOR);
            if (!vec) { *err = NP_E_NULL; return false; }
            for (uint32_t i = 0; i < vec->length; i++) {
                if (wcnt >= wcap) {
                    if (wcap >= VM_GRAPH_MAX_VISITED) { *err = NP_E_RESOURCE; return false; }
                    uint32_t ncap = wcap * 2u;
                    if (ncap > VM_GRAPH_MAX_VISITED) ncap = VM_GRAPH_MAX_VISITED;
                    np_value_t *nw = (np_value_t *)vm_arena_alloc(&vm->arena, (size_t)ncap * sizeof(np_value_t));
                    if (!nw) { *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM; return false; }
                    memcpy(nw, work, (size_t)wcnt * sizeof(np_value_t));
                    work = nw;
                    wcap = ncap;
                }
                work[wcnt++] = vec->items[i];
            }
        } else if (v.tag == NP_TAG_KOMUT) {
            if (vm_hmap_lookup(&visited, v.bits, NULL)) continue;
            if (!vm_hmap_insert(vm, &visited, v.bits, v.bits)) {
                *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM; return false;
            }
            const rt_closure_t *cl = (const rt_closure_t *)vm_resolve_handle(vm, v.bits, HOBJ_CLOSURE);
            if (!cl) { *err = NP_E_NULL; return false; }
            if (cl->owner_ref != 0ULL) {
                if (wcnt >= wcap) { *err = NP_E_RESOURCE; return false; }
                work[wcnt++] = (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, cl->owner_ref };
            }
        }
    }
    return true;
}

/* Cycle-safe EMIT graph projection: rejects borrowed Refs, attenuates permanent Refs to ACCESS|READ */
static bool vm_project_emit_rec(vm_state_t *vm, np_value_t v, vm_hmap_t *map, uint32_t depth,
                                np_value_t *out_v, np_status *err, mvp_proto_diag_t *proto_err) {
    if (depth > VM_GRAPH_MAX_DEPTH) {
        *err = NP_E_RESOURCE;
        return false;
    }
    if (v.tag == NP_TAG_RESULT && v.flags == 1u) {
        np_value_t inner = { (uint8_t)v.aux, 0u, 0u, 0u, v.bits };
        np_value_t proj;
        if (!vm_project_emit_rec(vm, inner, map, depth + 1u, &proj, err, proto_err)) return false;
        *out_v = make_singleton_result(proj);
        return true;
    }
    if (v.tag == NP_TAG_REF) {
        uint64_t mapped = 0ULL;
        if (vm_hmap_lookup(map, v.bits, &mapped)) {
            *out_v = (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, mapped };
            return true;
        }
        const rt_ref_t *r = (const rt_ref_t *)vm_resolve_handle(vm, v.bits, HOBJ_REF);
        if (!r) { *err = NP_E_NULL; return false; }
        if (r->borrow_frame_id != 0ULL) { *err = NP_E_PERMISSION; return false; }
        const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(vm, r->entity, HOBJ_ENTITY);
        const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(vm, r->route, HOBJ_PATH);
        if (!ent || !path) { *err = NP_E_NULL; return false; }

        uint32_t eff = path->approved_mask & r->ceiling & ent->ceiling;
        uint32_t att = eff & (NP_ROLE_ACCESS | NP_ROLE_READ);

        uint64_t new_path_h = 0ULL, new_ref_h = 0ULL;
        rt_path_t *npath = NULL;
        rt_ref_t *nref = NULL;
        if (!vm_alloc_handle(vm, HOBJ_PATH, sizeof(rt_path_t), &new_path_h, (void **)&npath) ||
            !vm_alloc_handle(vm, HOBJ_REF, sizeof(rt_ref_t), &new_ref_h, (void **)&nref)) {
            *err = NP_E_RESOURCE;
            *proto_err = MVP_PROTO_OOM;
            return false;
        }
        /* Re-resolve after potential handle table growth */
        r = (const rt_ref_t *)vm_resolve_handle(vm, v.bits, HOBJ_REF);
        path = (const rt_path_t *)vm_resolve_handle(vm, r->route, HOBJ_PATH);
        npath->parent_route = path->parent_route;
        npath->root_anchor = path->root_anchor;
        npath->symbol = path->symbol;
        npath->approved_mask = att;
        nref->entity = r->entity;
        nref->route = new_path_h;
        nref->borrow_frame_id = 0ULL;
        nref->ceiling = att;
        nref->policy_id = r->policy_id;

        if (!vm_hmap_insert(vm, map, v.bits, new_ref_h)) {
            *err = NP_E_RESOURCE;
            *proto_err = MVP_PROTO_OOM;
            return false;
        }
        *out_v = (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, new_ref_h };
        return true;
    }
    if ((v.tag == NP_TAG_LIST || v.tag == NP_TAG_RESULT) && v.bits != 0ULL) {
        uint64_t mapped = 0ULL;
        if (vm_hmap_lookup(map, v.bits, &mapped)) {
            *out_v = (np_value_t){ v.tag, 0u, 0u, 0u, mapped };
            return true;
        }
        const rt_vector_t *src = (const rt_vector_t *)vm_resolve_handle(vm, v.bits, HOBJ_VECTOR);
        if (!src) { *err = NP_E_NULL; return false; }
        uint32_t len = src->length;

        uint64_t new_vec_h = 0ULL;
        rt_vector_t *dst = NULL;
        if (!vm_alloc_handle(vm, HOBJ_VECTOR, sizeof(rt_vector_t), &new_vec_h, (void **)&dst)) {
            *err = NP_E_RESOURCE;
            *proto_err = MVP_PROTO_OOM;
            return false;
        }
        dst->length = len;
        if (len > 0u) {
            dst->items = (np_value_t *)vm_arena_alloc(&vm->arena, (size_t)len * sizeof(np_value_t));
            if (!dst->items) {
                *err = NP_E_RESOURCE;
                *proto_err = MVP_PROTO_OOM;
                return false;
            }
        }
        /* Register before children so cycles terminate without infinite recursion */
        if (!vm_hmap_insert(vm, map, v.bits, new_vec_h)) {
            *err = NP_E_RESOURCE;
            *proto_err = MVP_PROTO_OOM;
            return false;
        }
        for (uint32_t i = 0; i < len; i++) {
            /* Re-resolve src and dst in case handle table reallocated */
            src = (const rt_vector_t *)vm_resolve_handle(vm, v.bits, HOBJ_VECTOR);
            np_value_t elem_proj;
            if (!vm_project_emit_rec(vm, src->items[i], map, depth + 1u, &elem_proj, err, proto_err)) {
                return false;
            }
            dst = (rt_vector_t *)vm_resolve_handle(vm, new_vec_h, HOBJ_VECTOR);
            dst->items[i] = elem_proj;
        }
        *out_v = (np_value_t){ v.tag, 0u, 0u, 0u, new_vec_h };
        return true;
    }
    if (v.tag == NP_TAG_KOMUT) {
        uint64_t mapped = 0ULL;
        if (vm_hmap_lookup(map, v.bits, &mapped)) {
            *out_v = (np_value_t){ NP_TAG_KOMUT, 0u, 0u, 0u, mapped };
            return true;
        }
        const rt_closure_t *cl = (const rt_closure_t *)vm_resolve_handle(vm, v.bits, HOBJ_CLOSURE);
        if (!cl) { *err = NP_E_NULL; return false; }
        if (cl->owner_ref != 0ULL) {
            np_value_t oref_in = { NP_TAG_REF, 0u, 0u, 0u, cl->owner_ref };
            np_value_t oref_out;
            if (!vm_project_emit_rec(vm, oref_in, map, depth + 1u, &oref_out, err, proto_err)) return false;
            uint64_t ncl_h = 0ULL;
            rt_closure_t *ncl = NULL;
            if (!vm_alloc_handle(vm, HOBJ_CLOSURE, sizeof(rt_closure_t), &ncl_h, (void **)&ncl)) {
                *err = NP_E_RESOURCE;
                *proto_err = MVP_PROTO_OOM;
                return false;
            }
            cl = (const rt_closure_t *)vm_resolve_handle(vm, v.bits, HOBJ_CLOSURE);
            *ncl = *cl;
            ncl->owner_ref = oref_out.bits;
            if (!vm_hmap_insert(vm, map, v.bits, ncl_h)) {
                *err = NP_E_RESOURCE;
                *proto_err = MVP_PROTO_OOM;
                return false;
            }
            *out_v = (np_value_t){ NP_TAG_KOMUT, 0u, 0u, 0u, ncl_h };
            return true;
        }
    }
    *out_v = v;
    return true;
}

static bool vm_project_for_emit(vm_state_t *vm, np_value_t v, np_value_t *out_contrib,
                                np_status *err, mvp_proto_diag_t *proto_err) {
    *err = NP_OK;
    *proto_err = MVP_PROTO_NONE;
    /* ABI §1 & §3: unwrap singleton Result; empty and multi-element Result become LIST */
    np_value_t top = v;
    if (v.tag == NP_TAG_RESULT) {
        if (v.flags == 1u) {
            top = (np_value_t){ (uint8_t)v.aux, 0u, 0u, 0u, v.bits };
        } else {
            top = (np_value_t){ NP_TAG_LIST, 0u, 0u, 0u, v.bits };
        }
    }
    vm_hmap_t map = { NULL, 0u, 0u };
    return vm_project_emit_rec(vm, top, &map, 0u, out_contrib, err, proto_err);
}

/* Structural recursive equality per ABI 1.1 §3 */
static np_value_t normalize_result_for_eq(np_value_t v) {
    if (v.tag == NP_TAG_RESULT) {
        if (v.flags == 1u) {
            return (np_value_t){ (uint8_t)v.aux, 0u, 0u, 0u, v.bits };
        }
        return (np_value_t){ NP_TAG_LIST, 0u, 0u, 0u, v.bits };
    }
    return v;
}

static bool vm_values_equal_rec(const vm_state_t *vm, np_value_t a, np_value_t b,
                                bool in_list, uint32_t depth,
                                bool *out_eq, np_status *err) {
    if (depth > VM_GRAPH_MAX_DEPTH) {
        *err = NP_E_RESOURCE;
        return false;
    }
    a = normalize_result_for_eq(a);
    b = normalize_result_for_eq(b);

    if (a.tag == NP_TAG_KOMUT || b.tag == NP_TAG_KOMUT ||
        a.tag == NP_TAG_LVALUE || b.tag == NP_TAG_LVALUE ||
        a.tag == NP_TAG_ARG || b.tag == NP_TAG_ARG) {
        *err = NP_E_TYPE;
        return false;
    }
    if (!in_list && (a.tag == NP_TAG_NULL || b.tag == NP_TAG_NULL)) {
        *err = NP_E_NULL;
        return false;
    }
    if (a.tag == NP_TAG_REF) {
        const rt_ref_t *ra = (const rt_ref_t *)vm_resolve_handle(vm, a.bits, HOBJ_REF);
        const rt_entity_t *ea = ra ? (const rt_entity_t *)vm_resolve_handle(vm, ra->entity, HOBJ_ENTITY) : NULL;
        if (!ra || !ea) { *err = NP_E_NULL; return false; }
        if (ea->closure != 0ULL) { *err = NP_E_TYPE; return false; }
    }
    if (b.tag == NP_TAG_REF) {
        const rt_ref_t *rb = (const rt_ref_t *)vm_resolve_handle(vm, b.bits, HOBJ_REF);
        const rt_entity_t *eb = rb ? (const rt_entity_t *)vm_resolve_handle(vm, rb->entity, HOBJ_ENTITY) : NULL;
        if (!rb || !eb) { *err = NP_E_NULL; return false; }
        if (eb->closure != 0ULL) { *err = NP_E_TYPE; return false; }
    }
    if (a.tag != b.tag) {
        *out_eq = false;
        return true;
    }
    switch (a.tag) {
        case NP_TAG_NULL:
            *out_eq = true;
            return true;
        case NP_TAG_INT:
        case NP_TAG_BYTE:
        case NP_TAG_CHAR:
            *out_eq = (a.bits == b.bits);
            return true;
        case NP_TAG_DEC: {
            double da = 0.0, db = 0.0;
            memcpy(&da, &a.bits, sizeof(double));
            memcpy(&db, &b.bits, sizeof(double));
            *out_eq = (da == db); /* IEEE binary64: -0.0 == +0.0 is true */
            return true;
        }
        case NP_TAG_REF: {
            const rt_ref_t *ra = (const rt_ref_t *)vm_resolve_handle(vm, a.bits, HOBJ_REF);
            const rt_ref_t *rb = (const rt_ref_t *)vm_resolve_handle(vm, b.bits, HOBJ_REF);
            *out_eq = (ra->entity == rb->entity);
            return true;
        }
        case NP_TAG_LIST: {
            if (a.bits == 0ULL && b.bits == 0ULL) { *out_eq = true; return true; }
            if (a.bits == 0ULL || b.bits == 0ULL) { *out_eq = false; return true; }
            if (a.bits == b.bits) { *out_eq = true; return true; }
            const rt_vector_t *va = (const rt_vector_t *)vm_resolve_handle(vm, a.bits, HOBJ_VECTOR);
            const rt_vector_t *vb = (const rt_vector_t *)vm_resolve_handle(vm, b.bits, HOBJ_VECTOR);
            if (!va || !vb) { *err = NP_E_NULL; return false; }
            if (va->length != vb->length) { *out_eq = false; return true; }
            for (uint32_t i = 0; i < va->length; i++) {
                bool elem_eq = false;
                if (!vm_values_equal_rec(vm, va->items[i], vb->items[i], true, depth + 1u, &elem_eq, err)) {
                    return false;
                }
                if (!elem_eq) { *out_eq = false; return true; }
            }
            *out_eq = true;
            return true;
        }
        default:
            *err = NP_E_TYPE;
            return false;
    }
}

static bool copy_event_vec_to_output(const vm_state_t *vm, const rt_event_vec_t *src,
                                     napp_tut_record_t **out_arr, uint32_t *out_cnt) {
    *out_arr = NULL;
    *out_cnt = 0u;
    if (src->count == 0u) return true;
    napp_tut_record_t *arr = (napp_tut_record_t *)calloc(src->count, sizeof(napp_tut_record_t));
    if (!arr) return false;
    for (uint32_t i = 0; i < src->count; i++) {
        const rt_tut_event_t *ev = (const rt_tut_event_t *)vm_resolve_handle(vm, src->handles[i], HOBJ_TUT_EVENT);
        if (!ev) {
            free(arr);
            return false;
        }
        arr[i].invocation = ev->invocation;
        arr[i].iteration = ev->iteration;
        arr[i].seq = ev->seq;
        arr[i].value = ev->contribution;
        if (ev->contribution.tag == NP_TAG_REF) {
            const rt_ref_t *r = (const rt_ref_t *)vm_resolve_handle(vm, ev->contribution.bits, HOBJ_REF);
            const rt_entity_t *e = r ? (const rt_entity_t *)vm_resolve_handle(vm, r->entity, HOBJ_ENTITY) : NULL;
            const rt_path_t *p = r ? (const rt_path_t *)vm_resolve_handle(vm, r->route, HOBJ_PATH) : NULL;
            if (r && e && p) {
                arr[i].ref_effective_mask = p->approved_mask & r->ceiling & e->ceiling;
            }
        } else if (ev->contribution.tag == NP_TAG_LIST && ev->contribution.bits != 0ULL) {
            const rt_vector_t *vec = (const rt_vector_t *)vm_resolve_handle(vm, ev->contribution.bits, HOBJ_VECTOR);
            if (vec) arr[i].list_len = vec->length;
        }
    }
    *out_arr = arr;
    *out_cnt = src->count;
    return true;
}

void napp_vm_output_free(napp_vm_output_t *out) {
    if (!out) return;
    free(out->root_outgoing);
    free(out->root_incoming);
    if (out->callees) {
        for (uint32_t i = 0; i < out->callee_count; i++) {
            free(out->callees[i].outgoing);
        }
        free(out->callees);
    }
    memset(out, 0, sizeof(*out));
}

bool napp_vm_run(const napp_package_t *pkg,
                 const napp_verified_t *ver,
                 const napp_vm_opts_t *opts,
                 napp_vm_output_t *out,
                 mvp_diag_t *diag) {
    memset(out, 0, sizeof(*out));
    if (diag) memset(diag, 0, sizeof(*diag));

    if (!pkg || !ver || !ver->mvp_admitted) {
        vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_UNSUPPORTED_MVP, 0, 0,
                   "Refusing to execute unverified or non-MVP-admitted package");
        return false;
    }

    vm_state_t vm;
    memset(&vm, 0, sizeof(vm));
    vm.pkg = pkg;
    vm.ver = ver;
    vm.max_steps = (opts && opts->max_steps > 0ULL) ? opts->max_steps : NAPP_DEFAULT_MAX_STEPS;
    vm.max_frames = (opts && opts->max_frames > 0u) ? opts->max_frames : 256u;
    if (vm.max_frames > NAPP_MAX_FRAMES) vm.max_frames = NAPP_MAX_FRAMES;
    size_t arena_cap = (opts && opts->max_arena_bytes > 0u)
                           ? opts->max_arena_bytes
                           : NAPP_DEFAULT_MAX_ARENA_BYTES;

    if (!vm_arena_init(&vm.arena, arena_cap)) {
        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, 0, "Failed to allocate VM arena");
        return false;
    }

    /* Compute bounded operand stack capacity inside the arena */
    uint32_t max_fn_stack = 16u;
    for (uint32_t i = 0; i < pkg->func_count; i++) {
        if (pkg->funcs[i].max_stack > max_fn_stack) max_fn_stack = pkg->funcs[i].max_stack;
    }
    uint32_t op_cap = max_fn_stack * 16u;
    if (op_cap < 64u) op_cap = 64u;
    if (op_cap > 65536u) op_cap = 65536u;

    vm.op_cap = op_cap;
    vm.op_stack = (np_value_t *)vm_arena_alloc(&vm.arena, (size_t)op_cap * sizeof(np_value_t));
    vm.origin_stack = (uint32_t *)vm_arena_alloc(&vm.arena, (size_t)op_cap * sizeof(uint32_t));
    vm.frames = (rt_frame_t *)vm_arena_alloc(&vm.arena, (size_t)vm.max_frames * sizeof(rt_frame_t));
    if (!vm.op_stack || !vm.origin_stack || !vm.frames) {
        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, 0,
                   "Bounded arena exhausted initializing VM stacks/frames");
        vm_arena_free(&vm.arena);
        return false;
    }

    /* Push root frame */
    uint32_t entry_fi = pkg->header.entry_func;
    const napp_func_t *entry_fn = &pkg->funcs[entry_fi];
    uint64_t root_env_h = 0;
    if (!vm_alloc_env(&vm, 0ULL, entry_fn->local_count, &root_env_h)) {
        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, entry_fi, entry_fn->code_start,
                   "Bounded arena exhausted allocating root lexical env");
        vm_arena_free(&vm.arena);
        return false;
    }

    vm.next_frame_id = 1ULL;
    vm.next_invocation = 1ULL;
    vm.next_event_seq = 1ULL;
    vm.frame_depth = 1u;
    vm.peak_frames = 1u;

    rt_frame_t *rf = &vm.frames[0];
    memset(rf, 0, sizeof(*rf));
    rf->frame_id = vm.next_frame_id++;
    rf->dynamic_parent = 0ULL;
    rf->invocation = vm.next_invocation++;
    rf->iteration = 0ULL;
    rf->base_env = root_env_h;
    rf->current_env = root_env_h;
    rf->func_idx = entry_fi;
    rf->pc = entry_fn->code_start;
    rf->stack_base = 0u;
    rf->local_count = entry_fn->local_count;

    bool finished = false;
    while (!finished) {
        rt_frame_t *fr = &vm.frames[vm.frame_depth - 1u];
        uint32_t fi = fr->func_idx;
        uint32_t pc = fr->pc;

        if (vm.steps_executed >= vm.max_steps) {
            vm_set_err(diag, NP_E_STOP, MVP_PROTO_TIMEOUT, fi, pc,
                       "Instruction execution budget exhausted (prototype E_TIMEOUT)");
            goto abort_clean;
        }
        vm.steps_executed++;

        const napp_func_t *fn = &pkg->funcs[fi];
        if (pc < fn->code_start || pc >= fn->code_start + fn->code_count) {
            vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "PC escaped function bounds");
            goto abort_clean;
        }
        const napp_insn_t *ins = &pkg->code[pc];
        uint32_t next_pc = pc + 1u;

        switch (ins->op) {
            case NP_OP_NOP:
                break;

            case NP_OP_CONST: {
                const napp_const_t *c = &pkg->consts[ins->x];
                np_value_t v = { c->tag, 0u, 0u, 0u, c->bits };
                if (!vm_push(&vm, v, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Operand stack overflow");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_DROP:
                if (!vm_pop(&vm, NULL, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on DROP");
                    goto abort_clean;
                }
                break;

            case NP_OP_DUP: {
                np_value_t v;
                uint32_t opc = 0;
                if (!vm_pop(&vm, &v, &opc) || !vm_push(&vm, v, opc) || !vm_push(&vm, v, opc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack error on DUP");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_LOCAL: {
                /* MVP verified ins->y == 0 */
                uint64_t lv_h = 0;
                rt_lvalue_t *lv = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_LVALUE, sizeof(rt_lvalue_t), &lv_h, (void **)&lv)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on LOCAL");
                    goto abort_clean;
                }
                lv->owner = fr->current_env;
                lv->route = 0ULL;
                lv->index = ins->x;
                lv->kind = 0u; /* LOCAL */
                lv->depth = 0u;
                lv->source_module = 0u;
                lv->role_pc = pc;
                lv->borrow_frame_id = 0ULL;
                np_value_t v = { NP_TAG_LVALUE, 0u, 0u, 0u, lv_h };
                if (!vm_push(&vm, v, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Operand stack overflow on LOCAL");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_IS_INIT: {
                np_value_t lval;
                if (!vm_pop(&vm, &lval, NULL) || lval.tag != NP_TAG_LVALUE) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "IS_INIT expects Lvalue");
                    goto abort_clean;
                }
                const rt_lvalue_t *lv = (const rt_lvalue_t *)vm_resolve_handle(&vm, lval.bits, HOBJ_LVALUE);
                if (!lv) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale Lvalue on IS_INIT");
                    goto abort_clean;
                }
                const rt_env_t *env = (const rt_env_t *)vm_resolve_handle(&vm, lv->owner, HOBJ_ENV);
                if (!env || lv->index >= env->slot_count) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Invalid env/slot on IS_INIT");
                    goto abort_clean;
                }
                np_value_t res = { NP_TAG_INT, 0u, 0u, 0u, env->init_bitmap[lv->index] ? 1ULL : 0ULL };
                if (!vm_push(&vm, res, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on IS_INIT");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_NEW: {
                np_value_t lval;
                if (!vm_pop(&vm, &lval, NULL) || lval.tag != NP_TAG_LVALUE) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "NEW expects Lvalue");
                    goto abort_clean;
                }
                const rt_lvalue_t *lv = (const rt_lvalue_t *)vm_resolve_handle(&vm, lval.bits, HOBJ_LVALUE);
                if (!lv) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale Lvalue on NEW");
                    goto abort_clean;
                }
                const rt_env_t *env = (const rt_env_t *)vm_resolve_handle(&vm, lv->owner, HOBJ_ENV);
                if (!env || lv->index >= env->slot_count) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Invalid env on NEW");
                    goto abort_clean;
                }
                if (env->init_bitmap[lv->index]) {
                    vm_set_err(diag, NP_E_DUPLICATE, MVP_PROTO_NONE, fi, pc, "Duplicate NEW on initialized slot");
                    goto abort_clean;
                }
                uint64_t closure_h = 0ULL;
                if (ins->y != NAPP_NONE) {
                    rt_closure_t *cl = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_CLOSURE, sizeof(rt_closure_t), &closure_h, (void **)&cl)) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM allocating Closure");
                        goto abort_clean;
                    }
                    cl->module = 0u;
                    cl->function = ins->y;
                    cl->lexical_env = (pkg->funcs[ins->y].lexical_parent_func != NAPP_NONE) ? fr->current_env : 0ULL;
                    cl->owner_ref = 0ULL;
                }
                np_value_t empty_list = { NP_TAG_LIST, 0u, 0u, 0u, 0ULL };
                uint64_t ref_h = 0ULL;
                if (!vm_create_local_binding(&vm, lv->owner, lv->index, ins->x, empty_list, closure_h, &ref_h)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on NEW binding");
                    goto abort_clean;
                }
                np_value_t ref_val = { NP_TAG_REF, 0u, 0u, 0u, ref_h };
                if (!vm_push(&vm, ref_val, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on NEW");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_BIND: {
                np_value_t rhs, lval;
                if (!vm_pop(&vm, &rhs, NULL) || !vm_pop(&vm, &lval, NULL) || lval.tag != NP_TAG_LVALUE) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "BIND expects Lvalue and Value");
                    goto abort_clean;
                }
                const rt_lvalue_t *lv = (const rt_lvalue_t *)vm_resolve_handle(&vm, lval.bits, HOBJ_LVALUE);
                if (!lv) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale Lvalue on BIND");
                    goto abort_clean;
                }
                {
                    np_status berr = NP_OK;
                    mvp_proto_diag_t bproto = MVP_PROTO_NONE;
                    if (!vm_check_borrow_escape(&vm, rhs, &berr, &bproto)) {
                        vm_set_err(diag, berr, bproto, fi, pc,
                                   berr == NP_E_PERMISSION
                                       ? "Borrowed Ref cannot escape into permanent BIND"
                                       : "Invalid or resource-exceeded RHS graph on BIND");
                        goto abort_clean;
                    }
                    /* Re-resolve lv after potential arena growth during borrow scan */
                    lv = (const rt_lvalue_t *)vm_resolve_handle(&vm, lval.bits, HOBJ_LVALUE);
                }
                if (rhs.tag == NP_TAG_REF) {
                    const rt_ref_t *sref = (const rt_ref_t *)vm_resolve_handle(&vm, rhs.bits, HOBJ_REF);
                    if (!sref) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale Ref RHS on BIND");
                        goto abort_clean;
                    }
                    if (sref->borrow_frame_id != 0ULL) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc,
                                   "Borrowed Ref cannot escape into permanent BIND");
                        goto abort_clean;
                    }
                    const rt_entity_t *sent = (const rt_entity_t *)vm_resolve_handle(&vm, sref->entity, HOBJ_ENTITY);
                    const rt_path_t *spath = (const rt_path_t *)vm_resolve_handle(&vm, sref->route, HOBJ_PATH);
                    if (!sent || !spath) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale entity/route on alias BIND");
                        goto abort_clean;
                    }
                    uint32_t eff_ceil = spath->approved_mask & sref->ceiling & sent->ceiling & LOCAL_OWNER_MASK;
                    uint64_t anchor_h = 0, path_h = 0, ref_h = 0;
                    rt_root_anchor_t *anc = NULL;
                    rt_path_t *npath = NULL;
                    rt_ref_t *nref = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_ROOT_ANCHOR, sizeof(rt_root_anchor_t), &anchor_h, (void **)&anc) ||
                        !vm_alloc_handle(&vm, HOBJ_PATH, sizeof(rt_path_t), &path_h, (void **)&npath) ||
                        !vm_alloc_handle(&vm, HOBJ_REF, sizeof(rt_ref_t), &ref_h, (void **)&nref)) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on alias BIND");
                        goto abort_clean;
                    }
                    anc->target = lv->owner;
                    anc->kind = 0u;
                    anc->policy_index = NAPP_NONE;
                    npath->parent_route = 0ULL;
                    npath->root_anchor = anchor_h;
                    npath->symbol = lv->index;
                    npath->approved_mask = eff_ceil;
                    nref->entity = sref->entity;
                    nref->route = path_h;
                    nref->borrow_frame_id = 0ULL;
                    nref->ceiling = eff_ceil;
                    nref->policy_id = 0u;
                    rt_env_t *env = (rt_env_t *)vm_resolve_handle(&vm, lv->owner, HOBJ_ENV);
                    if (!env || lv->index >= env->slot_count) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Invalid target env on alias BIND");
                        goto abort_clean;
                    }
                    env->bound_refs[lv->index] = (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, ref_h };
                    env->init_bitmap[lv->index] = 1u;
                } else {
                    uint64_t ref_h = 0;
                    if (!vm_create_local_binding(&vm, lv->owner, lv->index, 0u, rhs, 0ULL, &ref_h)) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on value BIND");
                        goto abort_clean;
                    }
                }
                break;
            }

            case NP_OP_SLOT_REF: {
                np_value_t lval;
                if (!vm_pop(&vm, &lval, NULL) || lval.tag != NP_TAG_LVALUE) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "SLOT_REF expects Lvalue");
                    goto abort_clean;
                }
                const rt_lvalue_t *lv = (const rt_lvalue_t *)vm_resolve_handle(&vm, lval.bits, HOBJ_LVALUE);
                if (!lv) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale Lvalue on SLOT_REF");
                    goto abort_clean;
                }
                const rt_env_t *env = (const rt_env_t *)vm_resolve_handle(&vm, lv->owner, HOBJ_ENV);
                if (!env || lv->index >= env->slot_count || !env->init_bitmap[lv->index]) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "SLOT_REF on uninitialized slot");
                    goto abort_clean;
                }
                np_value_t bound = env->bound_refs[lv->index];
                if (bound.tag != NP_TAG_REF) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Slot does not hold Ref");
                    goto abort_clean;
                }
                const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, bound.bits, HOBJ_REF);
                if (!ref) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale Ref in slot");
                    goto abort_clean;
                }
                const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                if (!ent || !path) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed Entity or Path on SLOT_REF");
                    goto abort_clean;
                }
                uint32_t eff = path->approved_mask & ref->ceiling & ent->ceiling;
                if ((eff & NP_ROLE_ACCESS) == 0u) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Access grant on SLOT_REF");
                    goto abort_clean;
                }
                if (!vm_push(&vm, bound, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on SLOT_REF");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_READ: {
                np_value_t rv;
                if (!vm_pop(&vm, &rv, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on READ");
                    goto abort_clean;
                }
                if (rv.tag != NP_TAG_REF) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "READ requires Ref tag 9");
                    goto abort_clean;
                }
                const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, rv.bits, HOBJ_REF);
                if (!ref) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale Ref on READ");
                    goto abort_clean;
                }
                if (!vm_is_frame_active(&vm, ref->borrow_frame_id)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired borrow on READ");
                    goto abort_clean;
                }
                const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                if (!ent || !path) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed entity on READ");
                    goto abort_clean;
                }
                uint32_t eff = path->approved_mask & ref->ceiling & ent->ceiling;
                if ((eff & NP_ROLE_ACCESS) == 0u || (eff & ins->x) != ins->x) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Read grant on READ");
                    goto abort_clean;
                }
                if (ent->payload.tag == NP_TAG_NULL) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "READ selected NULL payload");
                    goto abort_clean;
                }
                if (!vm_push(&vm, ent->payload, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on READ");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_MARK_SPAN:
                if (vm.sp == 0u) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on MARK_SPAN");
                    goto abort_clean;
                }
                vm.origin_stack[vm.sp - 1u] = pc;
                break;

            case NP_OP_MAKE_ARG: {
                np_value_t v;
                uint32_t opc = 0;
                if (!vm_pop(&vm, &v, &opc)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on MAKE_ARG");
                    goto abort_clean;
                }
                uint64_t arg_h = 0;
                rt_arg_t *arg = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_ARG, sizeof(rt_arg_t), &arg_h, (void **)&arg)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on MAKE_ARG");
                    goto abort_clean;
                }
                arg->operand = v;
                arg->requested_mask = ins->x;
                arg->origin_pc = opc;
                np_value_t av = { NP_TAG_ARG, 0u, 0u, 0u, arg_h };
                if (!vm_push(&vm, av, opc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on MAKE_ARG");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_PARAM: {
                if (ins->x == 0u || ins->x > fr->param_count) {
                    vm_set_err(diag, NP_E_INDEX, MVP_PROTO_NONE, fi, pc, "PARAM ordinal out of range");
                    goto abort_clean;
                }
                const rt_param_sidecar_t *ps = &fr->params[ins->x - 1u];
                if ((ps->effective_mask & ins->y) != ins->y) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing parameter role grant");
                    goto abort_clean;
                }
                if (!vm_push(&vm, ps->value, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on PARAM");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_ADD:
            case NP_OP_SUB:
            case NP_OP_MUL:
            case NP_OP_DIV: {
                np_value_t rv, lv;
                if (!vm_pop(&vm, &rv, NULL) || !vm_pop(&vm, &lv, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on arithmetic");
                    goto abort_clean;
                }
                int64_t a = 0, b = 0, res = 0;
                np_status err = NP_OK;
                if (!value_to_i64(lv, &a, &err) || !value_to_i64(rv, &b, &err)) {
                    vm_set_err(diag, err, MVP_PROTO_NONE, fi, pc, "Invalid operand type for integer arithmetic");
                    goto abort_clean;
                }
                if (ins->op == NP_OP_ADD) {
                    if (!checked_add_i64(a, b, &res)) {
                        vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "Signed 64-bit ADD overflow");
                        goto abort_clean;
                    }
                } else if (ins->op == NP_OP_SUB) {
                    if (!checked_sub_i64(a, b, &res)) {
                        vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "Signed 64-bit SUB overflow");
                        goto abort_clean;
                    }
                } else if (ins->op == NP_OP_MUL) {
                    if (!checked_mul_i64(a, b, &res)) {
                        vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "Signed 64-bit MUL overflow");
                        goto abort_clean;
                    }
                } else {
                    if (b == 0) {
                        vm_set_err(diag, NP_E_DIV_ZERO, MVP_PROTO_NONE, fi, pc, "Integer division by zero");
                        goto abort_clean;
                    }
                    if (a == INT64_MIN && b == -1) {
                        vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "INT64_MIN / -1 overflow");
                        goto abort_clean;
                    }
                    res = a / b;
                }
                np_value_t inner = { NP_TAG_INT, 0u, 0u, 0u, (uint64_t)res };
                if (!vm_push(&vm, make_singleton_result(inner), pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on arithmetic");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_NEG: {
                np_value_t v;
                if (!vm_pop(&vm, &v, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on NEG");
                    goto abort_clean;
                }
                int64_t a = 0;
                np_status err = NP_OK;
                if (!value_to_i64(v, &a, &err)) {
                    vm_set_err(diag, err, MVP_PROTO_NONE, fi, pc, "Invalid operand for NEG");
                    goto abort_clean;
                }
                if (a == INT64_MIN) {
                    vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "INT64_MIN negation overflow");
                    goto abort_clean;
                }
                np_value_t inner = { NP_TAG_INT, 0u, 0u, 0u, (uint64_t)(-a) };
                if (!vm_push(&vm, make_singleton_result(inner), pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on NEG");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_EQ: {
                np_value_t rv, lv;
                if (!vm_pop(&vm, &rv, NULL) || !vm_pop(&vm, &lv, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on EQ");
                    goto abort_clean;
                }
                bool eq = false;
                np_status err = NP_OK;
                if (!vm_values_equal_rec(&vm, lv, rv, false, 0u, &eq, &err)) {
                    vm_set_err(diag, err, MVP_PROTO_NONE, fi, pc, "Invalid operand on EQ");
                    goto abort_clean;
                }
                np_value_t inner = { NP_TAG_INT, 0u, 0u, 0u, eq ? 1ULL : 0ULL };
                if (!vm_push(&vm, make_singleton_result(inner), pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on EQ");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_NOT: {
                np_value_t v, u;
                if (!vm_pop(&vm, &v, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on NOT");
                    goto abort_clean;
                }
                np_status err = NP_OK;
                if (!unwrap_singleton_for_op(v, &u, &err)) {
                    vm_set_err(diag, err, MVP_PROTO_NONE, fi, pc, "Invalid operand on NOT");
                    goto abort_clean;
                }
                if (u.tag != NP_TAG_INT || (u.bits != 0ULL && u.bits != 1ULL)) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "NOT requires INT singleton 0 or 1");
                    goto abort_clean;
                }
                np_value_t inner = { NP_TAG_INT, 0u, 0u, 0u, 1ULL - u.bits };
                if (!vm_push(&vm, make_singleton_result(inner), pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on NOT");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_JUMP:
                next_pc = ins->x;
                break;

            case NP_OP_BR_FALSE: {
                np_value_t v, u;
                if (!vm_pop(&vm, &v, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on BR_FALSE");
                    goto abort_clean;
                }
                np_status err = NP_OK;
                if (!unwrap_singleton_for_op(v, &u, &err)) {
                    vm_set_err(diag, err, MVP_PROTO_NONE, fi, pc, "Invalid condition on BR_FALSE");
                    goto abort_clean;
                }
                if (u.tag != NP_TAG_INT || (u.bits != 0ULL && u.bits != 1ULL)) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "BR_FALSE requires INT 0 or 1");
                    goto abort_clean;
                }
                if (u.bits == 0ULL) next_pc = ins->x;
                break;
            }

            case NP_OP_REPEAT_MARK:
                fr->repeat_flag = true;
                break;

            case NP_OP_EMIT: {
                np_value_t v;
                if (!vm_pop(&vm, &v, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on EMIT");
                    goto abort_clean;
                }
                /* ABI §1, §3, §8.4: cycle-safe borrow check, Ref attenuation to ACCESS|READ, multi-Result->LIST */
                np_value_t contrib;
                np_status eerr = NP_OK;
                mvp_proto_diag_t eproto = MVP_PROTO_NONE;
                if (!vm_project_for_emit(&vm, v, &contrib, &eerr, &eproto)) {
                    vm_set_err(diag, eerr, eproto, fi, pc,
                               eerr == NP_E_PERMISSION
                                   ? "Borrowed Ref cannot escape via EMIT"
                                   : "EMIT projection/attenuation failed");
                    goto abort_clean;
                }
                if (vm.next_event_seq == UINT64_MAX) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "Tut event sequence overflow");
                    goto abort_clean;
                }
                /* ABI §3 atomic commit: reserve BOTH outgoing and caller incoming BEFORE publishing */
                rt_frame_t *parent_fr = (vm.frame_depth > 1u) ? &vm.frames[vm.frame_depth - 2u] : NULL;
                if (!vm_event_vec_reserve(&vm, &fr->outgoing, 1u)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM reserving outgoing Tut");
                    goto abort_clean;
                }
                if (parent_fr && !vm_event_vec_reserve(&vm, &parent_fr->incoming, 1u)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM reserving parent incoming Tut");
                    goto abort_clean;
                }
                uint64_t ev_h = 0;
                rt_tut_event_t *ev = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_TUT_EVENT, sizeof(rt_tut_event_t), &ev_h, (void **)&ev)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM allocating TutEvent");
                    goto abort_clean;
                }
                ev->invocation = fr->invocation;
                ev->iteration = fr->iteration;
                ev->seq = vm.next_event_seq++;
                ev->contribution = contrib;

                fr->outgoing.handles[fr->outgoing.count++] = ev_h;
                if (parent_fr) {
                    parent_fr->incoming.handles[parent_fr->incoming.count++] = ev_h;
                }
                break;
            }

            case NP_OP_CALL_REF: {
                /*
                 * Full ABI 1.1 §8.4 dynamic callable Ref, generation, lexical route/binding,
                 * Call grant, structural SIG, and per-argument mode/type/role validation.
                 */
                uint32_t expected_target = ver->proven_call_targets[pc];
                uint32_t expected_slot = ver->proven_call_slots[pc];
                if (expected_target == NAPP_NONE || expected_slot == NAPP_NONE) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_UNSUPPORTED_MVP, fi, pc,
                               "CALL_REF without verified immutable-target proof");
                    goto abort_clean;
                }

                const napp_sig_t *csig = &pkg->sigs[ins->x];
                uint32_t nargs = csig->explicit_count;
                if (vm.sp < nargs + 1u) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on CALL_REF");
                    goto abort_clean;
                }

                /* Pop explicit args (preserve order 0..nargs-1) and their originPc shadow values */
                rt_param_sidecar_t *sidecar = NULL;
                np_value_t *arg_vals = NULL;
                uint32_t *arg_origins = NULL;
                if (nargs > 0u) {
                    sidecar = (rt_param_sidecar_t *)vm_arena_alloc(&vm.arena, (size_t)nargs * sizeof(rt_param_sidecar_t));
                    arg_vals = (np_value_t *)vm_arena_alloc(&vm.arena, (size_t)nargs * sizeof(np_value_t));
                    arg_origins = (uint32_t *)vm_arena_alloc(&vm.arena, (size_t)nargs * sizeof(uint32_t));
                    if (!sidecar || !arg_vals || !arg_origins) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on CALL_REF arg temps");
                        goto abort_clean;
                    }
                    for (uint32_t k = nargs; k > 0u; k--) {
                        vm_pop(&vm, &arg_vals[k - 1u], &arg_origins[k - 1u]);
                    }
                }

                np_value_t callee_v;
                uint32_t callee_origin = pc;
                vm_pop(&vm, &callee_v, &callee_origin);
                if (callee_v.tag != NP_TAG_REF) {
                    vm_set_err(diag, NP_E_NOT_CALLABLE, MVP_PROTO_NONE, fi, callee_origin,
                               "CALL_REF operand is not a live Ref");
                    goto abort_clean;
                }

                /* 1. Resolve live Ref + borrow lifetime */
                const rt_ref_t *cref = (const rt_ref_t *)vm_resolve_handle(&vm, callee_v.bits, HOBJ_REF);
                if (!cref) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, callee_origin, "Stale callable Ref handle");
                    goto abort_clean;
                }
                if (!vm_is_frame_active(&vm, cref->borrow_frame_id)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, callee_origin, "Expired callable borrow");
                    goto abort_clean;
                }

                /* 2. Resolve live Entity, Path, RootAnchor */
                const rt_entity_t *cent = (const rt_entity_t *)vm_resolve_handle(&vm, cref->entity, HOBJ_ENTITY);
                const rt_path_t *cpath = (const rt_path_t *)vm_resolve_handle(&vm, cref->route, HOBJ_PATH);
                if (!cent || !cpath) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, callee_origin, "Destroyed callable Entity or Path");
                    goto abort_clean;
                }
                const rt_root_anchor_t *canc = (const rt_root_anchor_t *)vm_resolve_handle(&vm, cpath->root_anchor, HOBJ_ROOT_ANCHOR);
                if (!canc || canc->kind != 0u) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, callee_origin, "Callable root anchor invalid");
                    goto abort_clean;
                }

                /* 3. Re-verify live lexical route & current binding matches selected Entity (ABI §8.4) */
                const rt_env_t *cenv = (const rt_env_t *)vm_resolve_handle(&vm, canc->target, HOBJ_ENV);
                if (!cenv || cpath->symbol >= cenv->slot_count || !cenv->init_bitmap[cpath->symbol]) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, callee_origin, "Callable lexical binding no longer live");
                    goto abort_clean;
                }
                const rt_ref_t *live_slot_ref = (const rt_ref_t *)vm_resolve_handle(&vm, cenv->bound_refs[cpath->symbol].bits, HOBJ_REF);
                if (!live_slot_ref || live_slot_ref->entity != cref->entity) {
                    vm_set_err(diag, NP_E_NOT_CALLABLE, MVP_PROTO_NONE, fi, callee_origin,
                               "Callable slot was rebound after target selection");
                    goto abort_clean;
                }
                if (cpath->symbol != expected_slot) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_UNSUPPORTED_MVP, fi, callee_origin,
                               "Live callable route slot disagrees with static proof");
                    goto abort_clean;
                }

                /* 4. Check live Call + Access grant (Read never substitutes for Call) */
                uint32_t eff_grant = cpath->approved_mask & cref->ceiling & cent->ceiling;
                if ((eff_grant & NP_ROLE_ACCESS) == 0u || (eff_grant & NP_ROLE_CALL) == 0u) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, callee_origin,
                               "Missing live Access/Call grant on CALL_REF");
                    goto abort_clean;
                }

                /* 5. Resolve live Closure and verify exact proven FUNC + structural SIG */
                if (cent->closure == 0ULL) {
                    vm_set_err(diag, NP_E_NOT_CALLABLE, MVP_PROTO_NONE, fi, callee_origin, "Entity has no callable closure");
                    goto abort_clean;
                }
                const rt_closure_t *cl = (const rt_closure_t *)vm_resolve_handle(&vm, cent->closure, HOBJ_CLOSURE);
                if (!cl || cl->module != 0u || cl->owner_ref != 0ULL || cl->function != expected_target) {
                    vm_set_err(diag, NP_E_NOT_CALLABLE, MVP_PROTO_NONE, fi, callee_origin,
                               "Live closure target disagrees with proven local capture-free FUNC");
                    goto abort_clean;
                }
                const napp_func_t *tfn = &pkg->funcs[cl->function];
                if (!napp_sigs_structurally_equal(pkg, ins->x, tfn->sig_idx)) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc,
                               "Structural SIG mismatch at live CALL_REF gate");
                    goto abort_clean;
                }

                /* 6. Validate each explicit Arg (mode, exact runtime tag, role ceiling B), reporting arg->origin_pc */
                for (uint32_t a = 0; a < nargs; a++) {
                    if (arg_vals[a].tag != NP_TAG_ARG) {
                        vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, arg_origins[a],
                                   "CALL_REF arg is not Arg handle");
                        goto abort_clean;
                    }
                    const rt_arg_t *arg = (const rt_arg_t *)vm_resolve_handle(&vm, arg_vals[a].bits, HOBJ_ARG);
                    if (!arg) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, arg_origins[a],
                                   "Stale Arg handle on CALL_REF");
                        goto abort_clean;
                    }
                    const napp_param_t *p = &pkg->params[csig->first_param + a];
                    const napp_type_t *pt = &pkg->types[p->type_idx];
                    if (p->mode != NP_MODE_VALUE || arg->operand.tag != (uint8_t)pt->kind) {
                        vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, arg->origin_pc,
                                   "CALL_REF explicit argument tag/mode mismatch");
                        goto abort_clean;
                    }
                    uint32_t eff_b = arg->requested_mask & (NP_ROLE_READ | NP_ROLE_CONFIGURE);
                    if ((eff_b & p->required_roles) != p->required_roles) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, arg->origin_pc,
                                   "CALL_REF explicit argument role ceiling insufficient");
                        goto abort_clean;
                    }
                    sidecar[a].value = arg->operand;
                    sidecar[a].effective_mask = eff_b;
                    sidecar[a].param_idx = csig->first_param + a;
                    sidecar[a].origin_module = 0u;
                    sidecar[a].origin_pc = arg->origin_pc;
                }

                /* 7. Push new callee Frame */
                if (vm.frame_depth >= vm.max_frames) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "Frame depth limit exceeded");
                    goto abort_clean;
                }
                if (vm.next_frame_id == UINT64_MAX || vm.next_invocation == UINT64_MAX) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "Frame/invocation counter overflow");
                    goto abort_clean;
                }
                uint64_t callee_env_h = 0;
                if (!vm_alloc_env(&vm, 0ULL, tfn->local_count, &callee_env_h)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM allocating callee env");
                    goto abort_clean;
                }

                fr->call_pc = pc;
                fr->return_pc = next_pc;
                rt_frame_t *cf = &vm.frames[vm.frame_depth++];
                if (vm.frame_depth > vm.peak_frames) vm.peak_frames = vm.frame_depth;
                memset(cf, 0, sizeof(*cf));
                cf->frame_id = vm.next_frame_id++;
                cf->dynamic_parent = fr->frame_id;
                cf->invocation = vm.next_invocation++;
                cf->iteration = 0ULL;
                cf->base_env = callee_env_h;
                cf->current_env = callee_env_h;
                cf->func_idx = cl->function;
                cf->pc = tfn->code_start;
                cf->stack_base = vm.sp;
                cf->local_count = tfn->local_count;
                cf->params = sidecar;
                cf->param_count = nargs;
                continue; /* execute callee at cf->pc */
            }

            case NP_OP_END: {
                if (vm.sp != fr->stack_base || fr->current_env != fr->base_env) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc,
                               "Unbalanced stack or lexical env at END");
                    goto abort_clean;
                }
                if (fr->repeat_flag) {
                    if (fr->iteration == UINT64_MAX) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "Iteration counter overflow");
                        goto abort_clean;
                    }
                    fr->repeat_flag = false;
                    fr->iteration++;
                    fr->pc = fn->code_start;
                    continue;
                }
                if (vm.frame_depth == 1u) {
                    finished = true;
                    break;
                }
                /* Callee returning to caller */
                if (!vm_record_callee_log(&vm, fr)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM recording callee trace");
                    goto abort_clean;
                }
                np_value_t ret_val = { NP_TAG_RESULT, 0u, 0u, 0u, 0ULL };
                if (fr->outgoing.count == 1u) {
                    const rt_tut_event_t *ev = (const rt_tut_event_t *)vm_resolve_handle(&vm, fr->outgoing.handles[0], HOBJ_TUT_EVENT);
                    if (!ev) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale outgoing TutEvent on return");
                        goto abort_clean;
                    }
                    ret_val = make_singleton_result(ev->contribution);
                } else if (fr->outgoing.count > 1u) {
                    uint64_t vec_h = 0;
                    rt_vector_t *vec = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_VECTOR, sizeof(rt_vector_t), &vec_h, (void **)&vec)) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on Result vector");
                        goto abort_clean;
                    }
                    vec->length = fr->outgoing.count;
                    vec->items = (np_value_t *)vm_arena_alloc(&vm.arena, (size_t)vec->length * sizeof(np_value_t));
                    if (!vec->items) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on Result items");
                        goto abort_clean;
                    }
                    for (uint32_t k = 0; k < vec->length; k++) {
                        const rt_tut_event_t *ev = (const rt_tut_event_t *)vm_resolve_handle(&vm, fr->outgoing.handles[k], HOBJ_TUT_EVENT);
                        if (!ev) {
                            vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale TutEvent building Result");
                            goto abort_clean;
                        }
                        vec->items[k] = ev->contribution;
                    }
                    ret_val = (np_value_t){ NP_TAG_RESULT, 0u, 0u, 0u, vec_h };
                }

                vm.frame_depth--;
                rt_frame_t *caller = &vm.frames[vm.frame_depth - 1u];
                uint32_t origin_call_pc = caller->call_pc;
                caller->pc = caller->return_pc;
                if (!vm_push(&vm, ret_val, origin_call_pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, caller->func_idx, origin_call_pc,
                               "Stack overflow pushing callee Result");
                    goto abort_clean;
                }
                continue;
            }

            default:
                vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_UNSUPPORTED_MVP, fi, pc,
                           "Unsupported opcode reached VM dispatch");
                goto abort_clean;
        }

        if (!finished) {
            fr->pc = next_pc;
        }
    }

    /* Success! Publish buffered outputs only AFTER full completion */
    {
        const rt_frame_t *root = &vm.frames[0];
        if (!copy_event_vec_to_output(&vm, &root->outgoing, &out->root_outgoing, &out->root_outgoing_count) ||
            !copy_event_vec_to_output(&vm, &root->incoming, &out->root_incoming, &out->root_incoming_count)) {
            napp_vm_output_free(out);
            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, entry_fi, 0, "Host OOM publishing root Tut channels");
            goto abort_clean;
        }
        if (vm.callee_log_count > 0u) {
            out->callees = (napp_callee_trace_t *)calloc(vm.callee_log_count, sizeof(napp_callee_trace_t));
            if (!out->callees) {
                napp_vm_output_free(out);
                vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, entry_fi, 0, "Host OOM publishing callee traces");
                goto abort_clean;
            }
            out->callee_count = vm.callee_log_count;
            for (uint32_t i = 0; i < vm.callee_log_count; i++) {
                out->callees[i].func_idx = vm.callee_logs[i].func_idx;
                out->callees[i].invocation = vm.callee_logs[i].invocation;
                if (!copy_event_vec_to_output(&vm, &vm.callee_logs[i].outgoing_snapshot,
                                              &out->callees[i].outgoing, &out->callees[i].outgoing_count)) {
                    napp_vm_output_free(out);
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, entry_fi, 0, "Host OOM publishing callee Tut");
                    goto abort_clean;
                }
            }
        }
        out->completed = true;
        out->steps_executed = vm.steps_executed;
        out->arena_bytes_used = vm.arena.used;
        out->peak_frames = vm.peak_frames;
    }

    vm_arena_free(&vm.arena);
    return true;

abort_clean:
    /* Guarantee zero external side effects on any abort */
    napp_vm_output_free(out);
    out->completed = false;
    out->steps_executed = vm.steps_executed;
    out->arena_bytes_used = vm.arena.used;
    out->peak_frames = vm.peak_frames;
    vm_arena_free(&vm.arena);
    return false;
}
