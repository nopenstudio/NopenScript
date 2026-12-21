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
    HOBJ_VECTOR      = 10,
    HOBJ_TEXT        = 11,
    HOBJ_CHILD_MAP   = 12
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
                          NP_ROLE_BIND | NP_ROLE_DESTROY | NP_ROLE_ROW)

typedef struct {
    uint64_t byte_len;
    uint8_t *bytes;
} rt_text_t;

typedef struct {
    uint32_t   sym_str;
    np_value_t bound_ref; /* NP_TAG_REF */
} rt_child_entry_t;

typedef struct {
    rt_child_entry_t *entries;
    uint32_t          count;
    uint32_t          cap;
} rt_child_map_t;

typedef struct {
    uint32_t   nominal_type;
    uint32_t   ceiling;
    np_value_t payload;
    uint64_t   children_map; /* HOBJ_CHILD_MAP or 0 */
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
    bool     is_creator_owner;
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
    uint64_t one_based;
    uint32_t source_pc;
    uint32_t reserved;
} rt_row_coord_t;

typedef struct {
    uint64_t        owner;
    uint64_t        route;
    uint32_t        index;
    uint16_t        kind; /* 0 = LOCAL, 1 = CHILD, 2 = ROW */
    uint16_t        depth;
    uint32_t        source_module;
    uint32_t        role_pc;
    uint64_t        borrow_frame_id;
    uint64_t        borrow_env_h;
    rt_row_coord_t *coords;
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

static void vm_invalidate_handle(vm_state_t *vm, uint64_t h) {
    uint32_t slot = handle_slot(h);
    uint32_t gen = handle_gen(h);
    if (slot == 0u || gen == 0u || slot >= vm->hcount) return;
    handle_slot_t *s = &vm->htable[slot];
    if (s->alive && s->generation == gen) {
        s->alive = 0u;
        s->generation++;
    }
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

static bool vm_alloc_text(vm_state_t *vm, const uint8_t *bytes, uint64_t byte_len, uint64_t *out_h) {
    if (byte_len > NAPP_MAX_STRING_BYTES) return false;
    rt_text_t *txt = NULL;
    if (!vm_alloc_handle(vm, HOBJ_TEXT, sizeof(rt_text_t), out_h, (void **)&txt)) return false;
    txt->byte_len = byte_len;
    if (byte_len > 0ULL) {
        txt->bytes = (uint8_t *)vm_arena_alloc(&vm->arena, (size_t)byte_len);
        if (!txt->bytes) return false;
        memcpy(txt->bytes, bytes, (size_t)byte_len);
    } else {
        txt->bytes = NULL;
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
    path->is_creator_owner = true;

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

static rt_child_entry_t *vm_find_child(const vm_state_t *vm, const rt_entity_t *ent, uint32_t sym_str) {
    if (!ent || ent->children_map == 0ULL) return NULL;
    rt_child_map_t *cm = (rt_child_map_t *)vm_resolve_handle(vm, ent->children_map, HOBJ_CHILD_MAP);
    if (!cm) return NULL;
    for (uint32_t i = 0; i < cm->count; i++) {
        if (cm->entries[i].sym_str == sym_str) return &cm->entries[i];
    }
    return NULL;
}

static bool vm_add_child_entry(vm_state_t *vm, uint64_t parent_ent_h, uint32_t sym_str, np_value_t child_ref_val) {
    rt_entity_t *pent = (rt_entity_t *)vm_resolve_handle(vm, parent_ent_h, HOBJ_ENTITY);
    if (!pent) return false;
    uint64_t cm_h = pent->children_map;
    rt_child_map_t *cm = NULL;
    if (cm_h == 0ULL) {
        if (!vm_alloc_handle(vm, HOBJ_CHILD_MAP, sizeof(rt_child_map_t), &cm_h, (void **)&cm)) return false;
        pent = (rt_entity_t *)vm_resolve_handle(vm, parent_ent_h, HOBJ_ENTITY);
        pent->children_map = cm_h;
    } else {
        cm = (rt_child_map_t *)vm_resolve_handle(vm, cm_h, HOBJ_CHILD_MAP);
        if (!cm) return false;
    }
    if (cm->count >= cm->cap) {
        uint32_t ncap = (cm->cap == 0u) ? 4u : cm->cap * 2u;
        if (ncap < cm->cap) return false;
        rt_child_entry_t *ne = (rt_child_entry_t *)vm_arena_alloc(
            &vm->arena, (size_t)ncap * sizeof(rt_child_entry_t));
        if (!ne) return false;
        if (cm->entries && cm->count > 0u) {
            memcpy(ne, cm->entries, (size_t)cm->count * sizeof(rt_child_entry_t));
        }
        cm->entries = ne;
        cm->cap = ncap;
    }
    cm->entries[cm->count].sym_str = sym_str;
    cm->entries[cm->count].bound_ref = child_ref_val;
    cm->count++;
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

static bool convert_to_list_element(np_value_t v, np_value_t *out, np_status *err) {
    if (v.tag == NP_TAG_LVALUE || v.tag == NP_TAG_ARG) {
        *err = NP_E_TYPE;
        return false;
    }
    if (v.tag == NP_TAG_RESULT) {
        if (v.flags == 1u) {
            uint8_t inner_tag = (uint8_t)v.aux;
            if (inner_tag == NP_TAG_LVALUE || inner_tag == NP_TAG_ARG) {
                *err = NP_E_TYPE;
                return false;
            }
            *out = (np_value_t){ inner_tag, 0u, 0u, 0u, v.bits };
            return true;
        }
        /* Empty or multi-element Result becomes an inner LIST */
        *out = (np_value_t){ NP_TAG_LIST, 0u, 0u, 0u, v.bits };
        return true;
    }
    *out = v;
    return true;
}

static bool value_to_num(np_value_t v, bool *is_dec, int64_t *out_i, double *out_d, np_status *err) {
    np_value_t u;
    if (!unwrap_singleton_for_op(v, &u, err)) return false;
    if (u.tag == NP_TAG_NULL) { *err = NP_E_NULL; return false; }
    if (u.tag == NP_TAG_INT) {
        *is_dec = false;
        *out_i = (int64_t)u.bits;
        *out_d = (double)(int64_t)u.bits;
        return true;
    }
    if (u.tag == NP_TAG_BYTE) {
        *is_dec = false;
        *out_i = (int64_t)(u.bits & 0xFFULL);
        *out_d = (double)(u.bits & 0xFFULL);
        return true;
    }
    if (u.tag == NP_TAG_DEC) {
        double d = 0.0;
        memcpy(&d, &u.bits, sizeof(double));
        if (!isfinite(d)) { *err = NP_E_RANGE; return false; }
        *is_dec = true;
        *out_i = 0;
        *out_d = d;
        return true;
    }
    *err = NP_E_TYPE;
    return false;
}

static bool parse_coord_1based(np_value_t cv, uint64_t *out_idx, np_status *err) {
    np_value_t u;
    if (!unwrap_singleton_for_op(cv, &u, err)) return false;
    if (u.tag == NP_TAG_NULL) { *err = NP_E_NULL; return false; }
    int64_t iv = 0;
    if (u.tag == NP_TAG_INT) {
        iv = (int64_t)u.bits;
    } else if (u.tag == NP_TAG_BYTE) {
        iv = (int64_t)(u.bits & 0xFFULL);
    } else {
        *err = NP_E_TYPE;
        return false;
    }
    if (iv <= 0) {
        *err = NP_E_INDEX;
        return false;
    }
    *out_idx = (uint64_t)iv;
    return true;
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

/* Materialize a CONST table entry (supports NULL, INT, DEC, BYTE, CHAR, TEXT, LIST) */
static bool vm_materialize_const_rec(vm_state_t *vm, uint32_t const_idx, uint32_t depth,
                                     np_value_t *out_val, np_status *err, mvp_proto_diag_t *proto_err) {
    if (depth > VM_GRAPH_MAX_DEPTH) {
        *err = NP_E_RESOURCE;
        return false;
    }
    const napp_const_t *c = &vm->pkg->consts[const_idx];
    switch (c->tag) {
        case NP_TAG_NULL:
        case NP_TAG_INT:
        case NP_TAG_DEC:
        case NP_TAG_BYTE:
        case NP_TAG_CHAR:
            *out_val = (np_value_t){ c->tag, 0u, 0u, 0u, c->bits };
            return true;
        case NP_TAG_TEXT: {
            uint32_t sidx = (uint32_t)c->bits;
            const napp_str_t *s = &vm->pkg->strings[sidx];
            uint64_t th = 0ULL;
            if (!vm_alloc_text(vm, s->bytes, (uint64_t)s->length, &th)) {
                *err = NP_E_RESOURCE;
                *proto_err = MVP_PROTO_OOM;
                return false;
            }
            *out_val = (np_value_t){ NP_TAG_TEXT, 0u, 0u, 0u, th };
            return true;
        }
        case NP_TAG_LIST: {
            if (c->list_len == 0u) {
                *out_val = (np_value_t){ NP_TAG_LIST, 0u, 0u, 0u, 0ULL };
                return true;
            }
            uint64_t vh = 0ULL;
            rt_vector_t *vec = NULL;
            if (!vm_alloc_handle(vm, HOBJ_VECTOR, sizeof(rt_vector_t), &vh, (void **)&vec)) {
                *err = NP_E_RESOURCE;
                *proto_err = MVP_PROTO_OOM;
                return false;
            }
            vec->length = c->list_len;
            vec->items = (np_value_t *)vm_arena_alloc(&vm->arena, (size_t)c->list_len * sizeof(np_value_t));
            if (!vec->items) {
                *err = NP_E_RESOURCE;
                *proto_err = MVP_PROTO_OOM;
                return false;
            }
            for (uint32_t i = 0; i < c->list_len; i++) {
                np_value_t elem;
                if (!vm_materialize_const_rec(vm, c->list_ids[i], depth + 1u, &elem, err, proto_err)) {
                    return false;
                }
                vec = (rt_vector_t *)vm_resolve_handle(vm, vh, HOBJ_VECTOR);
                vec->items[i] = elem;
            }
            *out_val = (np_value_t){ NP_TAG_LIST, 0u, 0u, 0u, vh };
            return true;
        }
        default:
            *err = NP_E_VERIFY;
            return false;
    }
}

/* Iterative cycle-safe borrow escape check for BIND / REPLACE / APPEND / SET_PAYLOAD (ABI §8.4) */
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
        if (v.tag == NP_TAG_LVALUE || v.tag == NP_TAG_ARG) {
            *err = NP_E_PERMISSION;
            return false;
        }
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
        if (v.tag == NP_TAG_TEXT) {
            if (!vm_resolve_handle(vm, v.bits, HOBJ_TEXT)) { *err = NP_E_NULL; return false; }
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

/* Cycle-safe EMIT graph projection: rejects borrowed Refs/Lvalues, attenuates permanent Refs to ACCESS|READ */
static bool vm_project_emit_rec(vm_state_t *vm, np_value_t v, vm_hmap_t *map, uint32_t depth,
                                np_value_t *out_v, np_status *err, mvp_proto_diag_t *proto_err) {
    if (depth > VM_GRAPH_MAX_DEPTH) {
        *err = NP_E_RESOURCE;
        return false;
    }
    if (v.tag == NP_TAG_LVALUE || v.tag == NP_TAG_ARG) {
        *err = NP_E_PERMISSION;
        return false;
    }
    if (v.tag == NP_TAG_RESULT && v.flags == 1u) {
        np_value_t inner = { (uint8_t)v.aux, 0u, 0u, 0u, v.bits };
        np_value_t proj;
        if (!vm_project_emit_rec(vm, inner, map, depth + 1u, &proj, err, proto_err)) return false;
        *out_v = make_singleton_result(proj);
        return true;
    }
    if (v.tag == NP_TAG_TEXT) {
        if (!vm_resolve_handle(vm, v.bits, HOBJ_TEXT)) { *err = NP_E_NULL; return false; }
        *out_v = v;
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
        r = (const rt_ref_t *)vm_resolve_handle(vm, v.bits, HOBJ_REF);
        path = (const rt_path_t *)vm_resolve_handle(vm, r->route, HOBJ_PATH);
        npath->parent_route = path->parent_route;
        npath->root_anchor = path->root_anchor;
        npath->symbol = path->symbol;
        npath->approved_mask = att;
        npath->is_creator_owner = false;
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
        if (!vm_hmap_insert(vm, map, v.bits, new_vec_h)) {
            *err = NP_E_RESOURCE;
            *proto_err = MVP_PROTO_OOM;
            return false;
        }
        for (uint32_t i = 0; i < len; i++) {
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

/* ---------------- Structural Recursive Equality (ABI §3) ---------------- */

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
            if (!isfinite(da) || !isfinite(db)) { *err = NP_E_RANGE; return false; }
            *out_eq = (da == db); /* IEEE binary64: -0.0 == +0.0 is true */
            return true;
        }
        case NP_TAG_TEXT: {
            if (a.bits == b.bits) { *out_eq = true; return true; }
            const rt_text_t *ta = (const rt_text_t *)vm_resolve_handle(vm, a.bits, HOBJ_TEXT);
            const rt_text_t *tb = (const rt_text_t *)vm_resolve_handle(vm, b.bits, HOBJ_TEXT);
            if (!ta || !tb) { *err = NP_E_NULL; return false; }
            if (ta->byte_len != tb->byte_len) { *out_eq = false; return true; }
            *out_eq = (ta->byte_len == 0ULL || memcmp(ta->bytes, tb->bytes, (size_t)ta->byte_len) == 0);
            return true;
        }
        case NP_TAG_REF: {
            const rt_ref_t *ra = (const rt_ref_t *)vm_resolve_handle(vm, a.bits, HOBJ_REF);
            const rt_ref_t *rb = (const rt_ref_t *)vm_resolve_handle(vm, b.bits, HOBJ_REF);
            *out_eq = (ra->entity == rb->entity);
            return true;
        }
        case NP_TAG_LIST: {
            uint32_t la = 0u, lb = 0u;
            const rt_vector_t *va = NULL, *vb = NULL;
            if (a.bits != 0ULL) {
                va = (const rt_vector_t *)vm_resolve_handle(vm, a.bits, HOBJ_VECTOR);
                if (!va) { *err = NP_E_NULL; return false; }
                la = va->length;
            }
            if (b.bits != 0ULL) {
                vb = (const rt_vector_t *)vm_resolve_handle(vm, b.bits, HOBJ_VECTOR);
                if (!vb) { *err = NP_E_NULL; return false; }
                lb = vb->length;
            }
            if (la != lb) { *out_eq = false; return true; }
            if (la == 0u || a.bits == b.bits) { *out_eq = true; return true; }
            for (uint32_t i = 0; i < la; i++) {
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

/* ---------------- Selection & Copy-on-Write Row Helpers (ABI §8.2) ---------------- */

static bool vm_traverse_coords(const vm_state_t *vm, np_value_t container,
                               const rt_row_coord_t *coords, uint32_t depth,
                               np_value_t *out_elem, uint32_t *out_err_pc, np_status *err) {
    for (uint32_t k = 0; k < depth; k++) {
        uint64_t idx = coords[k].one_based;
        uint32_t cpc = coords[k].source_pc;
        if (idx == 0ULL) {
            *err = NP_E_INDEX;
            *out_err_pc = cpc;
            return false;
        }
        if (container.tag == NP_TAG_NULL) {
            *err = NP_E_NULL;
            *out_err_pc = cpc;
            return false;
        }
        if (container.tag == NP_TAG_LIST) {
            if (container.bits == 0ULL) {
                *err = NP_E_INDEX;
                *out_err_pc = cpc;
                return false;
            }
            const rt_vector_t *vec = (const rt_vector_t *)vm_resolve_handle(vm, container.bits, HOBJ_VECTOR);
            if (!vec) { *err = NP_E_NULL; *out_err_pc = cpc; return false; }
            if (idx > (uint64_t)vec->length) {
                *err = NP_E_INDEX;
                *out_err_pc = cpc;
                return false;
            }
            container = vec->items[idx - 1ULL];
        } else if (container.tag == NP_TAG_RESULT) {
            if (container.flags == 1u) {
                if (idx != 1ULL) {
                    *err = NP_E_INDEX;
                    *out_err_pc = cpc;
                    return false;
                }
                container = (np_value_t){ (uint8_t)container.aux, 0u, 0u, 0u, container.bits };
            } else if (container.bits == 0ULL) {
                *err = NP_E_INDEX;
                *out_err_pc = cpc;
                return false;
            } else {
                const rt_vector_t *vec = (const rt_vector_t *)vm_resolve_handle(vm, container.bits, HOBJ_VECTOR);
                if (!vec) { *err = NP_E_NULL; *out_err_pc = cpc; return false; }
                if (idx > (uint64_t)vec->length) {
                    *err = NP_E_INDEX;
                    *out_err_pc = cpc;
                    return false;
                }
                container = vec->items[idx - 1ULL];
            }
        } else {
            *err = NP_E_TYPE;
            *out_err_pc = cpc;
            return false;
        }
    }
    *out_elem = container;
    return true;
}

static bool vm_resolve_row_lvalue(const vm_state_t *vm, np_value_t lval, uint32_t required_roles,
                                  uint32_t fallback_pc,
                                  const rt_lvalue_t **out_lv, const rt_ref_t **out_ref,
                                  rt_entity_t **out_ent, np_value_t *out_elem,
                                  uint32_t *out_err_pc, np_status *err) {
    *out_err_pc = fallback_pc;
    if (lval.tag != NP_TAG_LVALUE) { *err = NP_E_TYPE; return false; }
    const rt_lvalue_t *lv = (const rt_lvalue_t *)vm_resolve_handle(vm, lval.bits, HOBJ_LVALUE);
    if (!lv) { *err = NP_E_NULL; return false; }
    if (lv->kind != 2u || lv->depth == 0u || !lv->coords) { *err = NP_E_TYPE; return false; }

    *out_err_pc = lv->role_pc;
    /* 1. Active borrow lifetime (both frame and lexical env) */
    if (!vm_is_frame_active(vm, lv->borrow_frame_id)) {
        *err = NP_E_PERMISSION;
        return false;
    }
    if (lv->borrow_env_h != 0ULL && !vm_resolve_handle(vm, lv->borrow_env_h, HOBJ_ENV)) {
        *err = NP_E_PERMISSION;
        return false;
    }
    /* 2. Owner Ref & Entity & exact route liveness */
    const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(vm, lv->owner, HOBJ_REF);
    if (!ref) { *err = NP_E_NULL; return false; }
    if (!vm_is_frame_active(vm, ref->borrow_frame_id)) { *err = NP_E_PERMISSION; return false; }
    if (ref->route != lv->route) { *err = NP_E_NULL; return false; }
    rt_entity_t *ent = (rt_entity_t *)vm_resolve_handle(vm, ref->entity, HOBJ_ENTITY);
    const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(vm, lv->route, HOBJ_PATH);
    if (!ent || !path) { *err = NP_E_NULL; return false; }

    /* 3. Exact route + Row + operation role grants */
    uint32_t eff = path->approved_mask & ref->ceiling & ent->ceiling;
    uint32_t need = NP_ROLE_ACCESS | NP_ROLE_ROW | required_roles;
    if ((eff & need) != need) {
        *err = NP_E_PERMISSION;
        return false;
    }

    /* 4. Re-validate tuple bounds left-to-right on current entity payload */
    np_value_t elem;
    if (!vm_traverse_coords(vm, ent->payload, lv->coords, lv->depth, &elem, out_err_pc, err)) {
        return false;
    }

    *out_lv = lv;
    *out_ref = ref;
    *out_ent = ent;
    *out_elem = elem;
    return true;
}

static bool vm_cow_set_coord(vm_state_t *vm, np_value_t container,
                             const rt_row_coord_t *coords, uint32_t idx_pos, uint32_t depth,
                             np_value_t new_leaf, np_value_t *out_new,
                             np_status *err, mvp_proto_diag_t *proto_err) {
    if (idx_pos >= depth) {
        *out_new = new_leaf;
        return true;
    }
    if (idx_pos >= VM_GRAPH_MAX_DEPTH) {
        *err = NP_E_RESOURCE;
        return false;
    }
    uint64_t one_based = coords[idx_pos].one_based;
    if (container.tag == NP_TAG_RESULT && container.flags == 1u) {
        np_value_t cur_child = { (uint8_t)container.aux, 0u, 0u, 0u, container.bits };
        np_value_t updated_child;
        if (!vm_cow_set_coord(vm, cur_child, coords, idx_pos + 1u, depth, new_leaf,
                              &updated_child, err, proto_err)) {
            return false;
        }
        *out_new = make_singleton_result(updated_child);
        return true;
    }
    const rt_vector_t *old_vec = (const rt_vector_t *)vm_resolve_handle(vm, container.bits, HOBJ_VECTOR);
    if (!old_vec || one_based == 0ULL || one_based > (uint64_t)old_vec->length) {
        *err = NP_E_INDEX;
        return false;
    }
    uint32_t len = old_vec->length;
    uint32_t pos = (uint32_t)(one_based - 1ULL);
    np_value_t cur_child = old_vec->items[pos];

    np_value_t updated_child;
    if (!vm_cow_set_coord(vm, cur_child, coords, idx_pos + 1u, depth, new_leaf,
                          &updated_child, err, proto_err)) {
        return false;
    }

    uint64_t new_vh = 0ULL;
    rt_vector_t *new_vec = NULL;
    if (!vm_alloc_handle(vm, HOBJ_VECTOR, sizeof(rt_vector_t), &new_vh, (void **)&new_vec)) {
        *err = NP_E_RESOURCE;
        *proto_err = MVP_PROTO_OOM;
        return false;
    }
    new_vec->length = len;
    new_vec->items = (np_value_t *)vm_arena_alloc(&vm->arena, (size_t)len * sizeof(np_value_t));
    if (!new_vec->items) {
        *err = NP_E_RESOURCE;
        *proto_err = MVP_PROTO_OOM;
        return false;
    }
    old_vec = (const rt_vector_t *)vm_resolve_handle(vm, container.bits, HOBJ_VECTOR);
    memcpy(new_vec->items, old_vec->items, (size_t)len * sizeof(np_value_t));
    new_vec->items[pos] = updated_child;
    *out_new = (np_value_t){ container.tag, 0u, 0u, 0u, new_vh };
    return true;
}

/* ---------------- Host Output Snapshot Publishing ---------------- */

static void napp_val_view_free_inner(napp_val_view_t *v) {
    if (!v) return;
    free(v->text_bytes);
    v->text_bytes = NULL;
    v->text_len = 0u;
    if (v->list_items) {
        for (uint32_t i = 0; i < v->list_len; i++) {
            napp_val_view_free_inner(&v->list_items[i]);
        }
        free(v->list_items);
        v->list_items = NULL;
    }
    v->list_len = 0u;
}

static bool vm_snapshot_value_rec(const vm_state_t *vm, np_value_t val, uint32_t depth,
                                  napp_val_view_t *out_view) {
    memset(out_view, 0, sizeof(*out_view));
    out_view->raw = val;
    if (depth > VM_GRAPH_MAX_DEPTH) return true;

    if (val.tag == NP_TAG_REF) {
        const rt_ref_t *r = (const rt_ref_t *)vm_resolve_handle(vm, val.bits, HOBJ_REF);
        const rt_entity_t *e = r ? (const rt_entity_t *)vm_resolve_handle(vm, r->entity, HOBJ_ENTITY) : NULL;
        const rt_path_t *p = r ? (const rt_path_t *)vm_resolve_handle(vm, r->route, HOBJ_PATH) : NULL;
        if (r && e && p) {
            out_view->ref_effective_mask = p->approved_mask & r->ceiling & e->ceiling;
        }
        return true;
    }
    if (val.tag == NP_TAG_TEXT) {
        const rt_text_t *t = (const rt_text_t *)vm_resolve_handle(vm, val.bits, HOBJ_TEXT);
        if (!t) return false;
        out_view->text_len = (uint32_t)t->byte_len;
        if (t->byte_len > 0ULL) {
            out_view->text_bytes = (uint8_t *)malloc((size_t)t->byte_len + 1u);
            if (!out_view->text_bytes) return false;
            memcpy(out_view->text_bytes, t->bytes, (size_t)t->byte_len);
            out_view->text_bytes[t->byte_len] = 0u;
        }
        return true;
    }
    if (val.tag == NP_TAG_LIST && val.bits != 0ULL) {
        const rt_vector_t *vec = (const rt_vector_t *)vm_resolve_handle(vm, val.bits, HOBJ_VECTOR);
        if (!vec) return false;
        out_view->list_len = vec->length;
        if (vec->length > 0u) {
            out_view->list_items = (napp_val_view_t *)calloc(vec->length, sizeof(napp_val_view_t));
            if (!out_view->list_items) return false;
            for (uint32_t i = 0; i < vec->length; i++) {
                if (!vm_snapshot_value_rec(vm, vec->items[i], depth + 1u, &out_view->list_items[i])) {
                    napp_val_view_free_inner(out_view);
                    return false;
                }
            }
        }
        return true;
    }
    return true;
}

static void free_tut_records(napp_tut_record_t *recs, uint32_t count) {
    if (!recs) return;
    for (uint32_t i = 0; i < count; i++) {
        free(recs[i].text_bytes);
        if (recs[i].list_items) {
            for (uint32_t k = 0; k < recs[i].list_len; k++) {
                napp_val_view_free_inner(&recs[i].list_items[k]);
            }
            free(recs[i].list_items);
        }
    }
    free(recs);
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
            free_tut_records(arr, i);
            return false;
        }
        napp_val_view_t view;
        if (!vm_snapshot_value_rec(vm, ev->contribution, 0u, &view)) {
            free_tut_records(arr, i);
            return false;
        }
        arr[i].invocation = ev->invocation;
        arr[i].iteration = ev->iteration;
        arr[i].seq = ev->seq;
        arr[i].value = ev->contribution;
        arr[i].ref_effective_mask = view.ref_effective_mask;
        arr[i].list_len = view.list_len;
        arr[i].text_bytes = view.text_bytes;
        arr[i].text_len = view.text_len;
        arr[i].list_items = view.list_items;
    }
    *out_arr = arr;
    *out_cnt = src->count;
    return true;
}

void napp_vm_output_free(napp_vm_output_t *out) {
    if (!out) return;
    free_tut_records(out->root_outgoing, out->root_outgoing_count);
    free_tut_records(out->root_incoming, out->root_incoming_count);
    if (out->callees) {
        for (uint32_t i = 0; i < out->callee_count; i++) {
            free_tut_records(out->callees[i].outgoing, out->callees[i].outgoing_count);
        }
        free(out->callees);
    }
    memset(out, 0, sizeof(*out));
}

/* ---------------- Main VM Dispatch Loop ---------------- */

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
                np_value_t v;
                np_status cerr = NP_OK;
                mvp_proto_diag_t cproto = MVP_PROTO_NONE;
                if (!vm_materialize_const_rec(&vm, ins->x, 0u, &v, &cerr, &cproto)) {
                    vm_set_err(diag, cerr, cproto, fi, pc, "Failed materializing CONST");
                    goto abort_clean;
                }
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

            case NP_OP_ENV_ENTER: {
                uint64_t new_env_h = 0ULL;
                if (!vm_alloc_env(&vm, fr->current_env, ins->x, &new_env_h)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on ENV_ENTER");
                    goto abort_clean;
                }
                fr->current_env = new_env_h;
                break;
            }

            case NP_OP_ENV_EXIT: {
                if (fr->current_env == fr->base_env) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "ENV_EXIT underflows base env");
                    goto abort_clean;
                }
                const rt_env_t *cur = (const rt_env_t *)vm_resolve_handle(&vm, fr->current_env, HOBJ_ENV);
                if (!cur) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale current env on ENV_EXIT");
                    goto abort_clean;
                }
                uint64_t popped = fr->current_env;
                fr->current_env = cur->parent_env;
                /* Invalidate exited lexical env so dangling Lvalues/borrows fail cleanly */
                vm_invalidate_handle(&vm, popped);
                break;
            }

            case NP_OP_LOCAL: {
                uint64_t env_h = fr->current_env;
                for (uint32_t d = 0; d < ins->y; d++) {
                    const rt_env_t *e = (const rt_env_t *)vm_resolve_handle(&vm, env_h, HOBJ_ENV);
                    if (!e || e->parent_env == 0ULL) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Lexical parent env missing on LOCAL");
                        goto abort_clean;
                    }
                    env_h = e->parent_env;
                }
                const rt_env_t *tenv = (const rt_env_t *)vm_resolve_handle(&vm, env_h, HOBJ_ENV);
                if (!tenv || ins->x >= tenv->slot_count) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Invalid lexical env/slot on LOCAL");
                    goto abort_clean;
                }
                uint64_t lv_h = 0;
                rt_lvalue_t *lv = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_LVALUE, sizeof(rt_lvalue_t), &lv_h, (void **)&lv)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on LOCAL");
                    goto abort_clean;
                }
                lv->owner = env_h;
                lv->route = 0ULL;
                lv->index = ins->x;
                lv->kind = 0u; /* LOCAL */
                lv->depth = (uint16_t)ins->y;
                lv->source_module = 0u;
                lv->role_pc = pc;
                lv->borrow_frame_id = 0ULL;
                lv->borrow_env_h = env_h;
                lv->coords = NULL;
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
                uint64_t is_init = 0ULL;
                if (lv->kind == 0u) {
                    const rt_env_t *env = (const rt_env_t *)vm_resolve_handle(&vm, lv->owner, HOBJ_ENV);
                    if (!env || lv->index >= env->slot_count) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Invalid/exited env on IS_INIT");
                        goto abort_clean;
                    }
                    is_init = env->init_bitmap[lv->index] ? 1ULL : 0ULL;
                } else if (lv->kind == 1u) {
                    const rt_ref_t *pref = (const rt_ref_t *)vm_resolve_handle(&vm, lv->owner, HOBJ_REF);
                    if (!pref) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale parent Ref on child IS_INIT");
                        goto abort_clean;
                    }
                    if (!vm_is_frame_active(&vm, pref->borrow_frame_id)) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired borrow on child IS_INIT");
                        goto abort_clean;
                    }
                    const rt_entity_t *pent = (const rt_entity_t *)vm_resolve_handle(&vm, pref->entity, HOBJ_ENTITY);
                    const rt_path_t *ppath = (const rt_path_t *)vm_resolve_handle(&vm, pref->route, HOBJ_PATH);
                    if (!pent || !ppath) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed parent on child IS_INIT");
                        goto abort_clean;
                    }
                    uint32_t peff = ppath->approved_mask & pref->ceiling & pent->ceiling;
                    if ((peff & (NP_ROLE_ACCESS | NP_ROLE_ENTER)) != (NP_ROLE_ACCESS | NP_ROLE_ENTER)) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Enter grant on child IS_INIT");
                        goto abort_clean;
                    }
                    const rt_child_entry_t *ce = vm_find_child(&vm, pent, lv->index);
                    if (ce && ce->bound_ref.tag == NP_TAG_REF) {
                        const rt_ref_t *cref = (const rt_ref_t *)vm_resolve_handle(&vm, ce->bound_ref.bits, HOBJ_REF);
                        if (cref && vm_resolve_handle(&vm, cref->entity, HOBJ_ENTITY)) is_init = 1ULL;
                    }
                } else {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "IS_INIT invalid Lvalue kind");
                    goto abort_clean;
                }
                np_value_t res = { NP_TAG_INT, 0u, 0u, 0u, is_init };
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
                if (!lv || lv->kind != 0u) {
                    vm_set_err(diag, lv ? NP_E_TYPE : NP_E_NULL, MVP_PROTO_NONE, fi, pc,
                               "Stale or non-local Lvalue on NEW");
                    goto abort_clean;
                }
                const rt_env_t *env = (const rt_env_t *)vm_resolve_handle(&vm, lv->owner, HOBJ_ENV);
                if (!env || lv->index >= env->slot_count) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Invalid/exited env on NEW");
                    goto abort_clean;
                }
                if (env->init_bitmap[lv->index]) {
                    vm_set_err(diag, NP_E_DUPLICATE, MVP_PROTO_NONE, fi, pc, "Duplicate NEW on initialized slot");
                    goto abort_clean;
                }
                uint64_t target_env_h = lv->owner;
                uint32_t target_slot = lv->index;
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
                if (!vm_create_local_binding(&vm, target_env_h, target_slot, ins->x, empty_list, closure_h, &ref_h)) {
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

            case NP_OP_CHILD: {
                np_value_t pv;
                uint32_t porig = pc;
                if (!vm_pop(&vm, &pv, &porig)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on CHILD");
                    goto abort_clean;
                }
                if (pv.tag != NP_TAG_REF) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, porig, "CHILD requires parent Ref");
                    goto abort_clean;
                }
                const rt_ref_t *pref = (const rt_ref_t *)vm_resolve_handle(&vm, pv.bits, HOBJ_REF);
                if (!pref) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, porig, "Stale parent Ref on CHILD");
                    goto abort_clean;
                }
                if (!vm_is_frame_active(&vm, pref->borrow_frame_id)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, porig, "Expired parent borrow on CHILD");
                    goto abort_clean;
                }
                const rt_entity_t *pent = (const rt_entity_t *)vm_resolve_handle(&vm, pref->entity, HOBJ_ENTITY);
                const rt_path_t *ppath = (const rt_path_t *)vm_resolve_handle(&vm, pref->route, HOBJ_PATH);
                if (!pent || !ppath) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, porig, "Destroyed parent Entity/Path on CHILD");
                    goto abort_clean;
                }
                uint32_t peff = ppath->approved_mask & pref->ceiling & pent->ceiling;
                if ((peff & (NP_ROLE_ACCESS | NP_ROLE_ENTER)) != (NP_ROLE_ACCESS | NP_ROLE_ENTER)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Access/Enter grant on CHILD");
                    goto abort_clean;
                }
                const rt_child_entry_t *ce = vm_find_child(&vm, pent, ins->x);
                if (!ce) {
                    vm_set_err(diag, NP_E_NOT_FOUND, MVP_PROTO_NONE, fi, pc, "Child symbol not found on CHILD");
                    goto abort_clean;
                }
                const rt_ref_t *cref = (const rt_ref_t *)vm_resolve_handle(&vm, ce->bound_ref.bits, HOBJ_REF);
                if (!cref) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale child Ref on CHILD");
                    goto abort_clean;
                }
                uint64_t child_route = cref->route;
                uint64_t pborrow = pref->borrow_frame_id;
                uint64_t lv_h = 0ULL;
                rt_lvalue_t *lv = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_LVALUE, sizeof(rt_lvalue_t), &lv_h, (void **)&lv)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on CHILD");
                    goto abort_clean;
                }
                lv->owner = pv.bits;
                lv->route = child_route;
                lv->index = ins->x;
                lv->kind = 1u; /* CHILD */
                lv->depth = 0u;
                lv->source_module = 0u;
                lv->role_pc = pc;
                lv->borrow_frame_id = pborrow;
                lv->borrow_env_h = 0ULL;
                lv->coords = NULL;
                np_value_t out_lv = { NP_TAG_LVALUE, 0u, 0u, 0u, lv_h };
                if (!vm_push(&vm, out_lv, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on CHILD");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_NEW_CHILD: {
                np_value_t pv;
                uint32_t porig = pc;
                if (!vm_pop(&vm, &pv, &porig)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on NEW_CHILD");
                    goto abort_clean;
                }
                if (pv.tag != NP_TAG_REF) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, porig, "NEW_CHILD requires owner Ref");
                    goto abort_clean;
                }
                const rt_ref_t *pref = (const rt_ref_t *)vm_resolve_handle(&vm, pv.bits, HOBJ_REF);
                if (!pref) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, porig, "Stale owner Ref on NEW_CHILD");
                    goto abort_clean;
                }
                if (!vm_is_frame_active(&vm, pref->borrow_frame_id)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, porig, "Expired borrow on NEW_CHILD");
                    goto abort_clean;
                }
                const rt_entity_t *pent = (const rt_entity_t *)vm_resolve_handle(&vm, pref->entity, HOBJ_ENTITY);
                const rt_path_t *ppath = (const rt_path_t *)vm_resolve_handle(&vm, pref->route, HOBJ_PATH);
                if (!pent || !ppath) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, porig, "Destroyed owner Entity/Path on NEW_CHILD");
                    goto abort_clean;
                }
                uint32_t peff = ppath->approved_mask & pref->ceiling & pent->ceiling;
                if ((peff & (NP_ROLE_ACCESS | NP_ROLE_ENTER)) != (NP_ROLE_ACCESS | NP_ROLE_ENTER) ||
                    !ppath->is_creator_owner) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc,
                               "Missing creator/Enter grant on NEW_CHILD");
                    goto abort_clean;
                }
                if (vm_find_child(&vm, pent, ins->x) != NULL) {
                    vm_set_err(diag, NP_E_DUPLICATE, MVP_PROTO_NONE, fi, pc, "Duplicate child on NEW_CHILD");
                    goto abort_clean;
                }
                uint64_t parent_ent_h = pref->entity;
                uint64_t parent_route_h = pref->route;
                uint64_t parent_anchor_h = ppath->root_anchor;

                uint64_t cent_h = 0ULL, cpath_h = 0ULL, cref_h = 0ULL;
                rt_entity_t *cent = NULL;
                rt_path_t *cpath = NULL;
                rt_ref_t *cref = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_ENTITY, sizeof(rt_entity_t), &cent_h, (void **)&cent) ||
                    !vm_alloc_handle(&vm, HOBJ_PATH, sizeof(rt_path_t), &cpath_h, (void **)&cpath) ||
                    !vm_alloc_handle(&vm, HOBJ_REF, sizeof(rt_ref_t), &cref_h, (void **)&cref)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on NEW_CHILD");
                    goto abort_clean;
                }
                cent->nominal_type = ins->y;
                cent->ceiling = LOCAL_OWNER_MASK;
                cent->payload = (np_value_t){ NP_TAG_LIST, 0u, 0u, 0u, 0ULL };
                cent->children_map = 0ULL;
                cent->closure = 0ULL;

                cpath->parent_route = parent_route_h;
                cpath->root_anchor = parent_anchor_h;
                cpath->symbol = ins->x;
                cpath->approved_mask = LOCAL_OWNER_MASK;
                cpath->is_creator_owner = true;

                cref->entity = cent_h;
                cref->route = cpath_h;
                cref->borrow_frame_id = 0ULL;
                cref->ceiling = LOCAL_OWNER_MASK;
                cref->policy_id = 0u;

                np_value_t child_ref_val = { NP_TAG_REF, 0u, 0u, 0u, cref_h };
                if (!vm_add_child_entry(&vm, parent_ent_h, ins->x, child_ref_val)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM updating child map");
                    goto abort_clean;
                }
                if (!vm_push(&vm, child_ref_val, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on NEW_CHILD");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_HAS_CHILD: {
                np_value_t pv;
                uint32_t porig = pc;
                if (!vm_pop(&vm, &pv, &porig)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on HAS_CHILD");
                    goto abort_clean;
                }
                if (pv.tag != NP_TAG_REF) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, porig, "HAS_CHILD requires owner Ref");
                    goto abort_clean;
                }
                const rt_ref_t *pref = (const rt_ref_t *)vm_resolve_handle(&vm, pv.bits, HOBJ_REF);
                if (!pref) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, porig, "Stale owner Ref on HAS_CHILD");
                    goto abort_clean;
                }
                if (!vm_is_frame_active(&vm, pref->borrow_frame_id)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, porig, "Expired borrow on HAS_CHILD");
                    goto abort_clean;
                }
                const rt_entity_t *pent = (const rt_entity_t *)vm_resolve_handle(&vm, pref->entity, HOBJ_ENTITY);
                const rt_path_t *ppath = (const rt_path_t *)vm_resolve_handle(&vm, pref->route, HOBJ_PATH);
                if (!pent || !ppath) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, porig, "Destroyed owner on HAS_CHILD");
                    goto abort_clean;
                }
                uint32_t peff = ppath->approved_mask & pref->ceiling & pent->ceiling;
                if ((peff & (NP_ROLE_ACCESS | NP_ROLE_ENTER)) != (NP_ROLE_ACCESS | NP_ROLE_ENTER)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Access/Enter grant on HAS_CHILD");
                    goto abort_clean;
                }
                uint64_t found = 0ULL;
                const rt_child_entry_t *ce = vm_find_child(&vm, pent, ins->x);
                if (ce && ce->bound_ref.tag == NP_TAG_REF) {
                    const rt_ref_t *cref = (const rt_ref_t *)vm_resolve_handle(&vm, ce->bound_ref.bits, HOBJ_REF);
                    const rt_entity_t *cent = cref ? (const rt_entity_t *)vm_resolve_handle(&vm, cref->entity, HOBJ_ENTITY) : NULL;
                    const rt_path_t *cpath = cref ? (const rt_path_t *)vm_resolve_handle(&vm, cref->route, HOBJ_PATH) : NULL;
                    if (cref && cent && cpath) {
                        uint32_t ceff = cpath->approved_mask & cref->ceiling & cent->ceiling;
                        if ((ceff & NP_ROLE_ACCESS) != 0u) found = 1ULL;
                    }
                }
                np_value_t res = { NP_TAG_INT, 0u, 0u, 0u, found };
                if (!vm_push(&vm, res, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on HAS_CHILD");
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
                                       ? "Borrowed Ref/Lrow cannot escape into permanent BIND"
                                       : "Invalid or resource-exceeded RHS graph on BIND");
                        goto abort_clean;
                    }
                    lv = (const rt_lvalue_t *)vm_resolve_handle(&vm, lval.bits, HOBJ_LVALUE);
                }

                if (lv->kind == 0u) {
                    uint64_t target_env_h = lv->owner;
                    uint32_t target_slot = lv->index;
                    if (!vm_resolve_handle(&vm, target_env_h, HOBJ_ENV)) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Exited lexical env on BIND");
                        goto abort_clean;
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
                        uint64_t sent_h = sref->entity;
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
                        anc->target = target_env_h;
                        anc->kind = 0u;
                        anc->policy_index = NAPP_NONE;
                        npath->parent_route = 0ULL;
                        npath->root_anchor = anchor_h;
                        npath->symbol = target_slot;
                        npath->approved_mask = eff_ceil;
                        npath->is_creator_owner = false;
                        nref->entity = sent_h;
                        nref->route = path_h;
                        nref->borrow_frame_id = 0ULL;
                        nref->ceiling = eff_ceil;
                        nref->policy_id = 0u;
                        rt_env_t *env = (rt_env_t *)vm_resolve_handle(&vm, target_env_h, HOBJ_ENV);
                        if (!env || target_slot >= env->slot_count) {
                            vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Invalid target env on alias BIND");
                            goto abort_clean;
                        }
                        env->bound_refs[target_slot] = (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, ref_h };
                        env->init_bitmap[target_slot] = 1u;
                    } else {
                        uint64_t ref_h = 0;
                        if (!vm_create_local_binding(&vm, target_env_h, target_slot, 0u, rhs, 0ULL, &ref_h)) {
                            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on value BIND");
                            goto abort_clean;
                        }
                    }
                } else if (lv->kind == 1u) {
                    /* CHILD BIND */
                    uint64_t parent_ref_h = lv->owner;
                    uint32_t sym_str = lv->index;
                    const rt_ref_t *pref = (const rt_ref_t *)vm_resolve_handle(&vm, parent_ref_h, HOBJ_REF);
                    if (!pref) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale parent Ref on child BIND");
                        goto abort_clean;
                    }
                    if (!vm_is_frame_active(&vm, pref->borrow_frame_id)) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired borrow on child BIND");
                        goto abort_clean;
                    }
                    const rt_entity_t *pent = (const rt_entity_t *)vm_resolve_handle(&vm, pref->entity, HOBJ_ENTITY);
                    const rt_path_t *ppath = (const rt_path_t *)vm_resolve_handle(&vm, pref->route, HOBJ_PATH);
                    if (!pent || !ppath) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed parent on child BIND");
                        goto abort_clean;
                    }
                    uint32_t peff = ppath->approved_mask & pref->ceiling & pent->ceiling;
                    if ((peff & (NP_ROLE_ACCESS | NP_ROLE_ENTER)) != (NP_ROLE_ACCESS | NP_ROLE_ENTER)) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Enter grant on child BIND");
                        goto abort_clean;
                    }
                    rt_child_entry_t *ce = vm_find_child(&vm, pent, sym_str);
                    if (!ce) {
                        vm_set_err(diag, NP_E_NOT_FOUND, MVP_PROTO_NONE, fi, pc, "Child missing on child BIND");
                        goto abort_clean;
                    }
                    const rt_ref_t *old_cref = (const rt_ref_t *)vm_resolve_handle(&vm, ce->bound_ref.bits, HOBJ_REF);
                    const rt_entity_t *old_cent = old_cref ? (const rt_entity_t *)vm_resolve_handle(&vm, old_cref->entity, HOBJ_ENTITY) : NULL;
                    const rt_path_t *old_cpath = old_cref ? (const rt_path_t *)vm_resolve_handle(&vm, old_cref->route, HOBJ_PATH) : NULL;
                    if (old_cref && old_cent && old_cpath) {
                        uint32_t ceff = old_cpath->approved_mask & old_cref->ceiling & old_cent->ceiling;
                        if ((ceff & NP_ROLE_BIND) == 0u) {
                            vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Bind grant on child BIND");
                            goto abort_clean;
                        }
                    }
                    uint64_t parent_ent_h = pref->entity;
                    uint64_t parent_route_h = pref->route;
                    uint64_t parent_anchor_h = ppath->root_anchor;

                    uint64_t new_ref_h = 0ULL;
                    if (rhs.tag == NP_TAG_REF) {
                        const rt_ref_t *sref = (const rt_ref_t *)vm_resolve_handle(&vm, rhs.bits, HOBJ_REF);
                        const rt_entity_t *sent = sref ? (const rt_entity_t *)vm_resolve_handle(&vm, sref->entity, HOBJ_ENTITY) : NULL;
                        const rt_path_t *spath = sref ? (const rt_path_t *)vm_resolve_handle(&vm, sref->route, HOBJ_PATH) : NULL;
                        if (!sref || !sent || !spath) {
                            vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale Ref RHS on child alias BIND");
                            goto abort_clean;
                        }
                        if (sref->borrow_frame_id != 0ULL) {
                            vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Borrowed Ref cannot escape into child BIND");
                            goto abort_clean;
                        }
                        uint32_t eff_ceil = spath->approved_mask & sref->ceiling & sent->ceiling & LOCAL_OWNER_MASK;
                        uint64_t sent_h = sref->entity;
                        uint64_t path_h = 0ULL;
                        rt_path_t *npath = NULL;
                        rt_ref_t *nref = NULL;
                        if (!vm_alloc_handle(&vm, HOBJ_PATH, sizeof(rt_path_t), &path_h, (void **)&npath) ||
                            !vm_alloc_handle(&vm, HOBJ_REF, sizeof(rt_ref_t), &new_ref_h, (void **)&nref)) {
                            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on child alias BIND");
                            goto abort_clean;
                        }
                        npath->parent_route = parent_route_h;
                        npath->root_anchor = parent_anchor_h;
                        npath->symbol = sym_str;
                        npath->approved_mask = eff_ceil;
                        npath->is_creator_owner = false;
                        nref->entity = sent_h;
                        nref->route = path_h;
                        nref->borrow_frame_id = 0ULL;
                        nref->ceiling = eff_ceil;
                        nref->policy_id = 0u;
                    } else {
                        uint64_t ent_h = 0ULL, path_h = 0ULL;
                        rt_entity_t *nent = NULL;
                        rt_path_t *npath = NULL;
                        rt_ref_t *nref = NULL;
                        if (!vm_alloc_handle(&vm, HOBJ_ENTITY, sizeof(rt_entity_t), &ent_h, (void **)&nent) ||
                            !vm_alloc_handle(&vm, HOBJ_PATH, sizeof(rt_path_t), &path_h, (void **)&npath) ||
                            !vm_alloc_handle(&vm, HOBJ_REF, sizeof(rt_ref_t), &new_ref_h, (void **)&nref)) {
                            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on child value BIND");
                            goto abort_clean;
                        }
                        nent->nominal_type = 0u;
                        nent->ceiling = LOCAL_OWNER_MASK;
                        nent->payload = rhs;
                        nent->children_map = 0ULL;
                        nent->closure = 0ULL;
                        npath->parent_route = parent_route_h;
                        npath->root_anchor = parent_anchor_h;
                        npath->symbol = sym_str;
                        npath->approved_mask = LOCAL_OWNER_MASK;
                        npath->is_creator_owner = true;
                        nref->entity = ent_h;
                        nref->route = path_h;
                        nref->borrow_frame_id = 0ULL;
                        nref->ceiling = LOCAL_OWNER_MASK;
                        nref->policy_id = 0u;
                    }
                    pent = (const rt_entity_t *)vm_resolve_handle(&vm, parent_ent_h, HOBJ_ENTITY);
                    ce = vm_find_child(&vm, pent, sym_str);
                    if (!ce) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Child map vanished during BIND");
                        goto abort_clean;
                    }
                    ce->bound_ref = (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, new_ref_h };
                } else {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "BIND target cannot be ROW Lvalue");
                    goto abort_clean;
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
                np_value_t bound = { NP_TAG_NULL, 0u, 0u, 0u, 0ULL };
                if (lv->kind == 0u) {
                    const rt_env_t *env = (const rt_env_t *)vm_resolve_handle(&vm, lv->owner, HOBJ_ENV);
                    if (!env || lv->index >= env->slot_count || !env->init_bitmap[lv->index]) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "SLOT_REF on uninitialized/exited slot");
                        goto abort_clean;
                    }
                    bound = env->bound_refs[lv->index];
                } else if (lv->kind == 1u) {
                    const rt_ref_t *pref = (const rt_ref_t *)vm_resolve_handle(&vm, lv->owner, HOBJ_REF);
                    if (!pref) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale parent Ref on child SLOT_REF");
                        goto abort_clean;
                    }
                    if (!vm_is_frame_active(&vm, pref->borrow_frame_id)) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired borrow on child SLOT_REF");
                        goto abort_clean;
                    }
                    const rt_entity_t *pent = (const rt_entity_t *)vm_resolve_handle(&vm, pref->entity, HOBJ_ENTITY);
                    const rt_path_t *ppath = (const rt_path_t *)vm_resolve_handle(&vm, pref->route, HOBJ_PATH);
                    if (!pent || !ppath) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed parent on child SLOT_REF");
                        goto abort_clean;
                    }
                    uint32_t peff = ppath->approved_mask & pref->ceiling & pent->ceiling;
                    if ((peff & (NP_ROLE_ACCESS | NP_ROLE_ENTER)) != (NP_ROLE_ACCESS | NP_ROLE_ENTER)) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Enter grant on child SLOT_REF");
                        goto abort_clean;
                    }
                    const rt_child_entry_t *ce = vm_find_child(&vm, pent, lv->index);
                    if (!ce) {
                        vm_set_err(diag, NP_E_NOT_FOUND, MVP_PROTO_NONE, fi, pc, "Child missing on SLOT_REF");
                        goto abort_clean;
                    }
                    bound = ce->bound_ref;
                } else {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "SLOT_REF invalid Lvalue kind");
                    goto abort_clean;
                }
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
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Read/Configure grant on READ");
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

            case NP_OP_LIST:
            case NP_OP_GROUP: {
                uint32_t n = ins->x;
                if (vm.sp < n) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on LIST/GROUP");
                    goto abort_clean;
                }
                np_value_t out_v;
                if (n == 0u) {
                    out_v = (np_value_t){ ins->op == NP_OP_LIST ? NP_TAG_LIST : NP_TAG_RESULT, 0u, 0u, 0u, 0ULL };
                } else if (ins->op == NP_OP_GROUP && n == 1u) {
                    np_value_t raw, elem;
                    vm_pop(&vm, &raw, NULL);
                    np_status cerr = NP_OK;
                    if (!convert_to_list_element(raw, &elem, &cerr)) {
                        vm_set_err(diag, cerr, MVP_PROTO_NONE, fi, pc, "Invalid element in GROUP");
                        goto abort_clean;
                    }
                    out_v = make_singleton_result(elem);
                } else {
                    uint64_t vh = 0ULL;
                    rt_vector_t *vec = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_VECTOR, sizeof(rt_vector_t), &vh, (void **)&vec)) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on LIST/GROUP");
                        goto abort_clean;
                    }
                    vec->length = n;
                    vec->items = (np_value_t *)vm_arena_alloc(&vm.arena, (size_t)n * sizeof(np_value_t));
                    if (!vec->items) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on LIST/GROUP items");
                        goto abort_clean;
                    }
                    for (uint32_t k = n; k > 0u; k--) {
                        np_value_t raw, elem;
                        vm_pop(&vm, &raw, NULL);
                        np_status cerr = NP_OK;
                        if (!convert_to_list_element(raw, &elem, &cerr)) {
                            vm_set_err(diag, cerr, MVP_PROTO_NONE, fi, pc, "Invalid element in LIST/GROUP");
                            goto abort_clean;
                        }
                        vec->items[k - 1u] = elem;
                    }
                    out_v = (np_value_t){ ins->op == NP_OP_LIST ? NP_TAG_LIST : NP_TAG_RESULT, 0u, 0u, 0u, vh };
                }
                if (!vm_push(&vm, out_v, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on LIST/GROUP");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_SELECT: {
                uint32_t dims = ins->x;
                if (dims == 0u || dims > VM_GRAPH_MAX_DEPTH || vm.sp < dims + 1u) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Invalid dims or underflow on SELECT");
                    goto abort_clean;
                }
                np_value_t *raw_coords = (np_value_t *)vm_arena_alloc(&vm.arena, (size_t)dims * sizeof(np_value_t));
                rt_row_coord_t *coords = (rt_row_coord_t *)vm_arena_alloc(&vm.arena, (size_t)dims * sizeof(rt_row_coord_t));
                if (!raw_coords || !coords) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on SELECT coords");
                    goto abort_clean;
                }
                for (uint32_t k = dims; k > 0u; k--) {
                    uint32_t cpc = pc;
                    vm_pop(&vm, &raw_coords[k - 1u], &cpc);
                    coords[k - 1u].source_pc = cpc;
                    coords[k - 1u].reserved = 0u;
                }
                np_value_t base_v;
                uint32_t base_pc = pc;
                vm_pop(&vm, &base_v, &base_pc);

                np_value_t container = base_v;
                if (base_v.tag == NP_TAG_REF) {
                    const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, base_v.bits, HOBJ_REF);
                    if (!ref) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, base_pc, "Stale base Ref on SELECT");
                        goto abort_clean;
                    }
                    if (!vm_is_frame_active(&vm, ref->borrow_frame_id)) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, base_pc, "Expired borrow on SELECT");
                        goto abort_clean;
                    }
                    const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                    const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                    if (!ent || !path) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, base_pc, "Destroyed base entity on SELECT");
                        goto abort_clean;
                    }
                    uint32_t eff = path->approved_mask & ref->ceiling & ent->ceiling;
                    if ((eff & (NP_ROLE_ACCESS | NP_ROLE_READ)) != (NP_ROLE_ACCESS | NP_ROLE_READ)) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Access/Read grant on SELECT");
                        goto abort_clean;
                    }
                    container = ent->payload;
                }
                if (container.tag == NP_TAG_NULL) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, base_pc, "SELECT on NULL container");
                    goto abort_clean;
                }

                for (uint32_t k = 0; k < dims; k++) {
                    np_status cerr = NP_OK;
                    if (!parse_coord_1based(raw_coords[k], &coords[k].one_based, &cerr)) {
                        vm_set_err(diag, cerr, MVP_PROTO_NONE, fi, coords[k].source_pc, "Invalid SELECT coordinate");
                        goto abort_clean;
                    }
                }
                np_value_t elem;
                uint32_t err_pc = pc;
                np_status serr = NP_OK;
                if (!vm_traverse_coords(&vm, container, coords, dims, &elem, &err_pc, &serr)) {
                    vm_set_err(diag, serr, MVP_PROTO_NONE, fi, err_pc, "SELECT out of bounds or non-indexable");
                    goto abort_clean;
                }
                if (elem.tag == NP_TAG_NULL) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, coords[dims - 1u].source_pc,
                               "SELECT consumed NULL slot");
                    goto abort_clean;
                }
                if (!vm_push(&vm, elem, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on SELECT");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_ROW_TARGET: {
                uint32_t dims = ins->x;
                if (dims == 0u || dims > VM_GRAPH_MAX_DEPTH || vm.sp < dims + 1u) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Invalid dims or underflow on ROW_TARGET");
                    goto abort_clean;
                }
                np_value_t *raw_coords = (np_value_t *)vm_arena_alloc(&vm.arena, (size_t)dims * sizeof(np_value_t));
                rt_row_coord_t *coords = (rt_row_coord_t *)vm_arena_alloc(&vm.arena, (size_t)dims * sizeof(rt_row_coord_t));
                if (!raw_coords || !coords) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on ROW_TARGET coords");
                    goto abort_clean;
                }
                for (uint32_t k = dims; k > 0u; k--) {
                    uint32_t cpc = pc;
                    vm_pop(&vm, &raw_coords[k - 1u], &cpc);
                    coords[k - 1u].source_pc = cpc;
                    coords[k - 1u].reserved = 0u;
                }
                np_value_t base_v;
                uint32_t base_pc = pc;
                vm_pop(&vm, &base_v, &base_pc);

                if (base_v.tag != NP_TAG_REF) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, base_pc, "ROW_TARGET requires live Ref base");
                    goto abort_clean;
                }
                const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, base_v.bits, HOBJ_REF);
                if (!ref) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, base_pc, "Stale owner Ref on ROW_TARGET");
                    goto abort_clean;
                }
                if (!vm_is_frame_active(&vm, ref->borrow_frame_id)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, base_pc, "Expired borrow on ROW_TARGET");
                    goto abort_clean;
                }
                const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                if (!ent || !path) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, base_pc, "Destroyed entity/route on ROW_TARGET");
                    goto abort_clean;
                }
                uint32_t eff = path->approved_mask & ref->ceiling & ent->ceiling;
                if ((eff & (NP_ROLE_ACCESS | NP_ROLE_ROW)) != (NP_ROLE_ACCESS | NP_ROLE_ROW)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Access/Row grant on ROW_TARGET");
                    goto abort_clean;
                }
                for (uint32_t k = 0; k < dims; k++) {
                    np_status cerr = NP_OK;
                    if (!parse_coord_1based(raw_coords[k], &coords[k].one_based, &cerr)) {
                        vm_set_err(diag, cerr, MVP_PROTO_NONE, fi, coords[k].source_pc, "Invalid ROW_TARGET coordinate");
                        goto abort_clean;
                    }
                }
                np_value_t elem;
                uint32_t err_pc = pc;
                np_status serr = NP_OK;
                if (!vm_traverse_coords(&vm, ent->payload, coords, dims, &elem, &err_pc, &serr)) {
                    vm_set_err(diag, serr, MVP_PROTO_NONE, fi, err_pc, "ROW_TARGET bounds/type failure");
                    goto abort_clean;
                }

                uint64_t route_h = ref->route;
                uint64_t lv_h = 0ULL;
                rt_lvalue_t *lv = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_LVALUE, sizeof(rt_lvalue_t), &lv_h, (void **)&lv)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on ROW_TARGET Lvalue");
                    goto abort_clean;
                }
                lv->owner = base_v.bits;
                lv->route = route_h;
                lv->index = 0u;
                lv->kind = 2u; /* ROW */
                lv->depth = (uint16_t)dims;
                lv->source_module = 0u;
                lv->role_pc = pc;
                lv->borrow_frame_id = fr->frame_id;
                lv->borrow_env_h = fr->current_env;
                lv->coords = coords;

                np_value_t out_lv = { NP_TAG_LVALUE, 0u, 0u, 0u, lv_h };
                if (!vm_push(&vm, out_lv, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on ROW_TARGET");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_READ_ROW: {
                np_value_t lval;
                if (!vm_pop(&vm, &lval, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on READ_ROW");
                    goto abort_clean;
                }
                const rt_lvalue_t *lv = NULL;
                const rt_ref_t *ref = NULL;
                rt_entity_t *ent = NULL;
                np_value_t elem;
                uint32_t err_pc = pc;
                np_status rerr = NP_OK;
                if (!vm_resolve_row_lvalue(&vm, lval, ins->x, pc, &lv, &ref, &ent, &elem, &err_pc, &rerr)) {
                    vm_set_err(diag, rerr, MVP_PROTO_NONE, fi, err_pc, "READ_ROW validation failed");
                    goto abort_clean;
                }
                if (elem.tag == NP_TAG_NULL) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, lv->coords[lv->depth - 1u].source_pc,
                               "READ_ROW consumed NULL slot");
                    goto abort_clean;
                }
                if (!vm_push(&vm, elem, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on READ_ROW");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_REPLACE: {
                np_value_t rhs, lval;
                if (!vm_pop(&vm, &rhs, NULL) || !vm_pop(&vm, &lval, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on REPLACE");
                    goto abort_clean;
                }
                {
                    np_status berr = NP_OK;
                    mvp_proto_diag_t bproto = MVP_PROTO_NONE;
                    if (!vm_check_borrow_escape(&vm, rhs, &berr, &bproto)) {
                        vm_set_err(diag, berr, bproto, fi, pc, "Borrowed handle cannot escape into REPLACE");
                        goto abort_clean;
                    }
                }
                np_value_t elem_val;
                np_status cerr = NP_OK;
                if (!convert_to_list_element(rhs, &elem_val, &cerr)) {
                    vm_set_err(diag, cerr, MVP_PROTO_NONE, fi, pc, "Invalid RHS value on REPLACE");
                    goto abort_clean;
                }
                const rt_lvalue_t *lv = NULL;
                const rt_ref_t *ref = NULL;
                rt_entity_t *ent = NULL;
                np_value_t old_elem;
                uint32_t err_pc = pc;
                np_status rerr = NP_OK;
                if (!vm_resolve_row_lvalue(&vm, lval, NP_ROLE_CONFIGURE, pc,
                                           &lv, &ref, &ent, &old_elem, &err_pc, &rerr)) {
                    vm_set_err(diag, rerr, MVP_PROTO_NONE, fi, err_pc, "REPLACE target/grant/bounds check failed");
                    goto abort_clean;
                }
                uint64_t ent_h = ref->entity;
                np_value_t old_payload = ent->payload;
                const rt_row_coord_t *coords = lv->coords;
                uint32_t depth = lv->depth;

                np_value_t new_payload;
                mvp_proto_diag_t cproto = MVP_PROTO_NONE;
                if (!vm_cow_set_coord(&vm, old_payload, coords, 0u, depth, elem_val,
                                      &new_payload, &rerr, &cproto)) {
                    vm_set_err(diag, rerr, cproto, fi, pc, "REPLACE copy-on-write failed");
                    goto abort_clean;
                }
                ent = (rt_entity_t *)vm_resolve_handle(&vm, ent_h, HOBJ_ENTITY);
                ent->payload = new_payload;
                break;
            }

            case NP_OP_CLEAR_ROW: {
                np_value_t lval;
                if (!vm_pop(&vm, &lval, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on CLEAR_ROW");
                    goto abort_clean;
                }
                const rt_lvalue_t *lv = NULL;
                const rt_ref_t *ref = NULL;
                rt_entity_t *ent = NULL;
                np_value_t old_elem;
                uint32_t err_pc = pc;
                np_status rerr = NP_OK;
                if (!vm_resolve_row_lvalue(&vm, lval, NP_ROLE_CONFIGURE | NP_ROLE_DESTROY, pc,
                                           &lv, &ref, &ent, &old_elem, &err_pc, &rerr)) {
                    vm_set_err(diag, rerr, MVP_PROTO_NONE, fi, err_pc, "CLEAR_ROW target/grant/bounds check failed");
                    goto abort_clean;
                }
                uint64_t ent_h = ref->entity;
                np_value_t old_payload = ent->payload;
                const rt_row_coord_t *coords = lv->coords;
                uint32_t depth = lv->depth;

                np_value_t null_val = { NP_TAG_NULL, 0u, 0u, 0u, 0ULL };
                np_value_t new_payload;
                mvp_proto_diag_t cproto = MVP_PROTO_NONE;
                if (!vm_cow_set_coord(&vm, old_payload, coords, 0u, depth, null_val,
                                      &new_payload, &rerr, &cproto)) {
                    vm_set_err(diag, rerr, cproto, fi, pc, "CLEAR_ROW copy-on-write failed");
                    goto abort_clean;
                }
                ent = (rt_entity_t *)vm_resolve_handle(&vm, ent_h, HOBJ_ENTITY);
                ent->payload = new_payload;
                /* ABI §2 & §5: if cleared slot held a NESNE Ref, invalidate that entity across all aliases */
                if (old_elem.tag == NP_TAG_REF) {
                    const rt_ref_t *oref = (const rt_ref_t *)vm_resolve_handle(&vm, old_elem.bits, HOBJ_REF);
                    if (oref) vm_invalidate_handle(&vm, oref->entity);
                }
                break;
            }

            case NP_OP_DESTROY: {
                np_value_t rv;
                uint32_t rorig = pc;
                if (!vm_pop(&vm, &rv, &rorig)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on DESTROY");
                    goto abort_clean;
                }
                if (rv.tag != NP_TAG_REF) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, rorig, "DESTROY requires live Ref");
                    goto abort_clean;
                }
                const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, rv.bits, HOBJ_REF);
                if (!ref) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, rorig, "Stale Ref on DESTROY");
                    goto abort_clean;
                }
                if (!vm_is_frame_active(&vm, ref->borrow_frame_id)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, rorig, "Expired borrow on DESTROY");
                    goto abort_clean;
                }
                const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                if (!ent || !path) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, rorig, "Already destroyed Entity on DESTROY");
                    goto abort_clean;
                }
                uint32_t eff = path->approved_mask & ref->ceiling & ent->ceiling;
                uint32_t need = NP_ROLE_ACCESS | NP_ROLE_CONFIGURE | NP_ROLE_DESTROY;
                if ((eff & need) != need) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc,
                               "Missing Configure/Destroy grant on DESTROY");
                    goto abort_clean;
                }
                vm_invalidate_handle(&vm, ref->entity);
                break;
            }

            case NP_OP_SET_PAYLOAD: {
                np_value_t rhs, rv;
                if (!vm_pop(&vm, &rhs, NULL) || !vm_pop(&vm, &rv, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on SET_PAYLOAD");
                    goto abort_clean;
                }
                if (rv.tag != NP_TAG_REF) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "SET_PAYLOAD requires target Ref");
                    goto abort_clean;
                }
                {
                    np_status berr = NP_OK;
                    mvp_proto_diag_t bproto = MVP_PROTO_NONE;
                    if (!vm_check_borrow_escape(&vm, rhs, &berr, &bproto)) {
                        vm_set_err(diag, berr, bproto, fi, pc, "Borrowed handle cannot escape into SET_PAYLOAD");
                        goto abort_clean;
                    }
                }
                const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, rv.bits, HOBJ_REF);
                if (!ref) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale target Ref on SET_PAYLOAD");
                    goto abort_clean;
                }
                if (!vm_is_frame_active(&vm, ref->borrow_frame_id)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired borrow on SET_PAYLOAD");
                    goto abort_clean;
                }
                rt_entity_t *ent = (rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                if (!ent || !path) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed target entity on SET_PAYLOAD");
                    goto abort_clean;
                }
                uint32_t eff = path->approved_mask & ref->ceiling & ent->ceiling;
                if ((eff & (NP_ROLE_ACCESS | NP_ROLE_CONFIGURE)) != (NP_ROLE_ACCESS | NP_ROLE_CONFIGURE)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Configure grant on SET_PAYLOAD");
                    goto abort_clean;
                }
                np_value_t new_payload = rhs;
                if (rhs.tag == NP_TAG_REF) {
                    /* ABI §8.1: Ref RHS requires authorized Read snapshot */
                    const rt_ref_t *sref = (const rt_ref_t *)vm_resolve_handle(&vm, rhs.bits, HOBJ_REF);
                    if (!sref) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale RHS Ref on SET_PAYLOAD");
                        goto abort_clean;
                    }
                    if (!vm_is_frame_active(&vm, sref->borrow_frame_id)) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired RHS borrow on SET_PAYLOAD");
                        goto abort_clean;
                    }
                    const rt_entity_t *sent = (const rt_entity_t *)vm_resolve_handle(&vm, sref->entity, HOBJ_ENTITY);
                    const rt_path_t *spath = (const rt_path_t *)vm_resolve_handle(&vm, sref->route, HOBJ_PATH);
                    if (!sent || !spath) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed RHS entity on SET_PAYLOAD");
                        goto abort_clean;
                    }
                    uint32_t seff = spath->approved_mask & sref->ceiling & sent->ceiling;
                    if ((seff & (NP_ROLE_ACCESS | NP_ROLE_READ)) != (NP_ROLE_ACCESS | NP_ROLE_READ)) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Read grant on SET_PAYLOAD RHS");
                        goto abort_clean;
                    }
                    if (sent->payload.tag == NP_TAG_NULL) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "NULL RHS payload on SET_PAYLOAD");
                        goto abort_clean;
                    }
                    new_payload = sent->payload;
                }
                ent->payload = new_payload;
                break;
            }

            case NP_OP_APPEND: {
                np_value_t rhs, rv;
                if (!vm_pop(&vm, &rhs, NULL) || !vm_pop(&vm, &rv, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on APPEND");
                    goto abort_clean;
                }
                if (rv.tag != NP_TAG_REF) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "APPEND requires target Ref");
                    goto abort_clean;
                }
                {
                    np_status berr = NP_OK;
                    mvp_proto_diag_t bproto = MVP_PROTO_NONE;
                    if (!vm_check_borrow_escape(&vm, rhs, &berr, &bproto)) {
                        vm_set_err(diag, berr, bproto, fi, pc, "Borrowed handle cannot escape into APPEND");
                        goto abort_clean;
                    }
                }
                const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, rv.bits, HOBJ_REF);
                if (!ref) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale target Ref on APPEND");
                    goto abort_clean;
                }
                if (!vm_is_frame_active(&vm, ref->borrow_frame_id)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired borrow on APPEND");
                    goto abort_clean;
                }
                rt_entity_t *ent = (rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                if (!ent || !path) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed target entity on APPEND");
                    goto abort_clean;
                }
                uint32_t eff = path->approved_mask & ref->ceiling & ent->ceiling;
                if ((eff & (NP_ROLE_ACCESS | NP_ROLE_TRANSFER)) != (NP_ROLE_ACCESS | NP_ROLE_TRANSFER)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Transfer grant on APPEND");
                    goto abort_clean;
                }
                np_value_t elem;
                np_status cerr = NP_OK;
                if (!convert_to_list_element(rhs, &elem, &cerr)) {
                    vm_set_err(diag, cerr, MVP_PROTO_NONE, fi, pc, "Invalid operand on APPEND");
                    goto abort_clean;
                }
                uint64_t ent_h = ref->entity;
                np_value_t cur = ent->payload;
                uint32_t old_len = 0u;
                np_value_t single_item = { NP_TAG_NULL, 0u, 0u, 0u, 0ULL };
                uint64_t old_vec_h = 0ULL;
                if (cur.tag == NP_TAG_NULL) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "APPEND on NULL payload");
                    goto abort_clean;
                } else if (cur.tag == NP_TAG_LIST) {
                    if (cur.bits != 0ULL) {
                        const rt_vector_t *ov = (const rt_vector_t *)vm_resolve_handle(&vm, cur.bits, HOBJ_VECTOR);
                        if (!ov) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale list on APPEND"); goto abort_clean; }
                        old_len = ov->length;
                        old_vec_h = cur.bits;
                    }
                } else if (cur.tag == NP_TAG_RESULT) {
                    if (cur.flags == 1u) {
                        old_len = 1u;
                        single_item = (np_value_t){ (uint8_t)cur.aux, 0u, 0u, 0u, cur.bits };
                    } else if (cur.bits != 0ULL) {
                        const rt_vector_t *ov = (const rt_vector_t *)vm_resolve_handle(&vm, cur.bits, HOBJ_VECTOR);
                        if (!ov) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale result on APPEND"); goto abort_clean; }
                        old_len = ov->length;
                        old_vec_h = cur.bits;
                    }
                } else {
                    old_len = 1u;
                    single_item = cur;
                }
                uint32_t new_len = 0u;
                if (!napp_checked_add_u32(old_len, 1u, &new_len)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "APPEND length overflow");
                    goto abort_clean;
                }
                uint64_t nvh = 0ULL;
                rt_vector_t *nv = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_VECTOR, sizeof(rt_vector_t), &nvh, (void **)&nv)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on APPEND");
                    goto abort_clean;
                }
                nv->length = new_len;
                nv->items = (np_value_t *)vm_arena_alloc(&vm.arena, (size_t)new_len * sizeof(np_value_t));
                if (!nv->items) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on APPEND items");
                    goto abort_clean;
                }
                if (old_vec_h != 0ULL) {
                    const rt_vector_t *ov = (const rt_vector_t *)vm_resolve_handle(&vm, old_vec_h, HOBJ_VECTOR);
                    if (old_len > 0u) memcpy(nv->items, ov->items, (size_t)old_len * sizeof(np_value_t));
                } else if (old_len == 1u) {
                    nv->items[0] = single_item;
                }
                nv->items[old_len] = elem;
                ent = (rt_entity_t *)vm_resolve_handle(&vm, ent_h, HOBJ_ENTITY);
                ent->payload = (np_value_t){ NP_TAG_LIST, 0u, 0u, 0u, nvh };
                break;
            }

            case NP_OP_MARK_SPAN:
                if (vm.sp == 0u) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on MARK_SPAN");
                    goto abort_clean;
                }
                vm.origin_stack[vm.sp - 1u] = pc;
                if (vm.op_stack[vm.sp - 1u].tag == NP_TAG_LVALUE) {
                    rt_lvalue_t *lv = (rt_lvalue_t *)vm_resolve_handle(&vm, vm.op_stack[vm.sp - 1u].bits, HOBJ_LVALUE);
                    if (lv && lv->kind == 2u) lv->role_pc = pc;
                }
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

            case NP_OP_ADD: {
                np_value_t rv, lv;
                if (!vm_pop(&vm, &rv, NULL) || !vm_pop(&vm, &lv, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on ADD");
                    goto abort_clean;
                }
                /* Unwrap singleton Results without rejecting multi-element Results */
                np_value_t ul = (lv.tag == NP_TAG_RESULT && lv.flags == 1u)
                                    ? (np_value_t){ (uint8_t)lv.aux, 0u, 0u, 0u, lv.bits }
                                    : lv;
                np_value_t ur = (rv.tag == NP_TAG_RESULT && rv.flags == 1u)
                                    ? (np_value_t){ (uint8_t)rv.aux, 0u, 0u, 0u, rv.bits }
                                    : rv;
                if (ul.tag == NP_TAG_NULL || ur.tag == NP_TAG_NULL) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "ADD operand is NULL");
                    goto abort_clean;
                }
                if (ul.tag == NP_TAG_LVALUE || ul.tag == NP_TAG_ARG ||
                    ur.tag == NP_TAG_LVALUE || ur.tag == NP_TAG_ARG) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "Invalid handle operand on ADD");
                    goto abort_clean;
                }
                bool l_is_seq = (ul.tag == NP_TAG_LIST || (ul.tag == NP_TAG_RESULT && ul.flags == 0u));
                bool r_is_seq = (ur.tag == NP_TAG_LIST || (ur.tag == NP_TAG_RESULT && ur.flags == 0u));
                if (l_is_seq) {
                    if (ul.bits == 0ULL) {
                        vm_set_err(diag, NP_E_EMPTY, MVP_PROTO_NONE, fi, pc, "Empty sequence on ADD LHS");
                        goto abort_clean;
                    }
                    const rt_vector_t *vl = (const rt_vector_t *)vm_resolve_handle(&vm, ul.bits, HOBJ_VECTOR);
                    if (!vl) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale sequence on ADD LHS"); goto abort_clean; }
                    if (vl->length == 0u) { vm_set_err(diag, NP_E_EMPTY, MVP_PROTO_NONE, fi, pc, "Empty sequence on ADD LHS"); goto abort_clean; }
                }
                if (r_is_seq) {
                    if (ur.bits == 0ULL) {
                        vm_set_err(diag, NP_E_EMPTY, MVP_PROTO_NONE, fi, pc, "Empty sequence on ADD RHS");
                        goto abort_clean;
                    }
                    const rt_vector_t *vr = (const rt_vector_t *)vm_resolve_handle(&vm, ur.bits, HOBJ_VECTOR);
                    if (!vr) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale sequence on ADD RHS"); goto abort_clean; }
                    if (vr->length == 0u) { vm_set_err(diag, NP_E_EMPTY, MVP_PROTO_NONE, fi, pc, "Empty sequence on ADD RHS"); goto abort_clean; }
                }

                np_value_t out_res;
                if (l_is_seq || r_is_seq) {
                    const rt_vector_t *vl = l_is_seq ? (const rt_vector_t *)vm_resolve_handle(&vm, ul.bits, HOBJ_VECTOR) : NULL;
                    const rt_vector_t *vr = r_is_seq ? (const rt_vector_t *)vm_resolve_handle(&vm, ur.bits, HOBJ_VECTOR) : NULL;
                    uint32_t llen = vl ? vl->length : 1u;
                    uint32_t rlen = vr ? vr->length : 1u;
                    uint32_t total = 0u;
                    if (!napp_checked_add_u32(llen, rlen, &total)) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "Sequence concat length overflow");
                        goto abort_clean;
                    }
                    uint64_t nvh = 0ULL;
                    rt_vector_t *nv = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_VECTOR, sizeof(rt_vector_t), &nvh, (void **)&nv)) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on ADD concat");
                        goto abort_clean;
                    }
                    nv->length = total;
                    nv->items = (np_value_t *)vm_arena_alloc(&vm.arena, (size_t)total * sizeof(np_value_t));
                    if (!nv->items) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on ADD concat items");
                        goto abort_clean;
                    }
                    if (l_is_seq) {
                        vl = (const rt_vector_t *)vm_resolve_handle(&vm, ul.bits, HOBJ_VECTOR);
                        memcpy(nv->items, vl->items, (size_t)llen * sizeof(np_value_t));
                    } else {
                        nv->items[0] = ul;
                    }
                    if (r_is_seq) {
                        vr = (const rt_vector_t *)vm_resolve_handle(&vm, ur.bits, HOBJ_VECTOR);
                        memcpy(nv->items + llen, vr->items, (size_t)rlen * sizeof(np_value_t));
                    } else {
                        nv->items[llen] = ur;
                    }
                    out_res = (np_value_t){ NP_TAG_RESULT, 0u, 0u, 0u, nvh };
                } else if (ul.tag == NP_TAG_TEXT && ur.tag == NP_TAG_TEXT) {
                    const rt_text_t *ta = (const rt_text_t *)vm_resolve_handle(&vm, ul.bits, HOBJ_TEXT);
                    const rt_text_t *tb = (const rt_text_t *)vm_resolve_handle(&vm, ur.bits, HOBJ_TEXT);
                    if (!ta || !tb) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale TEXT handle on ADD");
                        goto abort_clean;
                    }
                    uint64_t tlen = 0ULL;
                    if (!napp_checked_add_u64(ta->byte_len, tb->byte_len, &tlen) || tlen > NAPP_MAX_STRING_BYTES) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "TEXT concat exceeds size limit");
                        goto abort_clean;
                    }
                    uint64_t la = ta->byte_len, lb = tb->byte_len;
                    uint64_t nth = 0ULL;
                    rt_text_t *nt = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_TEXT, sizeof(rt_text_t), &nth, (void **)&nt)) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on TEXT concat");
                        goto abort_clean;
                    }
                    nt->byte_len = tlen;
                    if (tlen > 0ULL) {
                        nt->bytes = (uint8_t *)vm_arena_alloc(&vm.arena, (size_t)tlen);
                        if (!nt->bytes) {
                            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM on TEXT concat bytes");
                            goto abort_clean;
                        }
                        ta = (const rt_text_t *)vm_resolve_handle(&vm, ul.bits, HOBJ_TEXT);
                        tb = (const rt_text_t *)vm_resolve_handle(&vm, ur.bits, HOBJ_TEXT);
                        if (la > 0ULL) memcpy(nt->bytes, ta->bytes, (size_t)la);
                        if (lb > 0ULL) memcpy(nt->bytes + la, tb->bytes, (size_t)lb);
                    }
                    np_value_t inner = { NP_TAG_TEXT, 0u, 0u, 0u, nth };
                    out_res = make_singleton_result(inner);
                } else {
                    bool a_dec = false, b_dec = false;
                    int64_t ai = 0, bi = 0;
                    double ad = 0.0, bd = 0.0;
                    np_status err = NP_OK;
                    if (!value_to_num(ul, &a_dec, &ai, &ad, &err) || !value_to_num(ur, &b_dec, &bi, &bd, &err)) {
                        vm_set_err(diag, err, MVP_PROTO_NONE, fi, pc, "Invalid operand type for ADD");
                        goto abort_clean;
                    }
                    if (a_dec || b_dec) {
                        double dres = ad + bd;
                        if (!isfinite(dres)) {
                            vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "DEC ADD non-finite overflow");
                            goto abort_clean;
                        }
                        uint64_t dbits = 0ULL;
                        memcpy(&dbits, &dres, sizeof(double));
                        np_value_t inner = { NP_TAG_DEC, 0u, 0u, 0u, dbits };
                        out_res = make_singleton_result(inner);
                    } else {
                        int64_t ires = 0;
                        if (!checked_add_i64(ai, bi, &ires)) {
                            vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "Signed 64-bit ADD overflow");
                            goto abort_clean;
                        }
                        np_value_t inner = { NP_TAG_INT, 0u, 0u, 0u, (uint64_t)ires };
                        out_res = make_singleton_result(inner);
                    }
                }
                if (!vm_push(&vm, out_res, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on ADD");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_SUB:
            case NP_OP_MUL:
            case NP_OP_DIV: {
                np_value_t rv, lv;
                if (!vm_pop(&vm, &rv, NULL) || !vm_pop(&vm, &lv, NULL)) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on arithmetic");
                    goto abort_clean;
                }
                bool a_dec = false, b_dec = false;
                int64_t a = 0, b = 0;
                double ad = 0.0, bd = 0.0;
                np_status err = NP_OK;
                if (!value_to_num(lv, &a_dec, &a, &ad, &err) || !value_to_num(rv, &b_dec, &b, &bd, &err)) {
                    vm_set_err(diag, err, MVP_PROTO_NONE, fi, pc, "Invalid operand type for numeric arithmetic");
                    goto abort_clean;
                }
                np_value_t inner;
                if (a_dec || b_dec) {
                    double dres = 0.0;
                    if (ins->op == NP_OP_SUB) {
                        dres = ad - bd;
                    } else if (ins->op == NP_OP_MUL) {
                        dres = ad * bd;
                    } else {
                        if (bd == 0.0) {
                            vm_set_err(diag, NP_E_DIV_ZERO, MVP_PROTO_NONE, fi, pc, "DEC division by zero");
                            goto abort_clean;
                        }
                        dres = ad / bd;
                    }
                    if (!isfinite(dres)) {
                        vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "DEC arithmetic non-finite result");
                        goto abort_clean;
                    }
                    uint64_t dbits = 0ULL;
                    memcpy(&dbits, &dres, sizeof(double));
                    inner = (np_value_t){ NP_TAG_DEC, 0u, 0u, 0u, dbits };
                } else {
                    int64_t res = 0;
                    if (ins->op == NP_OP_SUB) {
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
                    inner = (np_value_t){ NP_TAG_INT, 0u, 0u, 0u, (uint64_t)res };
                }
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
                bool is_dec = false;
                int64_t a = 0;
                double ad = 0.0;
                np_status err = NP_OK;
                if (!value_to_num(v, &is_dec, &a, &ad, &err)) {
                    vm_set_err(diag, err, MVP_PROTO_NONE, fi, pc, "Invalid operand for NEG");
                    goto abort_clean;
                }
                np_value_t inner;
                if (is_dec) {
                    double dres = -ad;
                    if (!isfinite(dres)) {
                        vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "DEC NEG non-finite");
                        goto abort_clean;
                    }
                    uint64_t dbits = 0ULL;
                    memcpy(&dbits, &dres, sizeof(double));
                    inner = (np_value_t){ NP_TAG_DEC, 0u, 0u, 0u, dbits };
                } else {
                    if (a == INT64_MIN) {
                        vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "INT64_MIN negation overflow");
                        goto abort_clean;
                    }
                    inner = (np_value_t){ NP_TAG_INT, 0u, 0u, 0u, (uint64_t)(-a) };
                }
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
                if (u.tag == NP_TAG_NULL) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "NULL operand on NOT");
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
                if (u.tag == NP_TAG_NULL) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "NULL condition on BR_FALSE");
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

            case NP_OP_EXEC_BLOCK: {
                if (vm.frame_depth >= vm.max_frames) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "Frame depth limit exceeded on EXEC_BLOCK");
                    goto abort_clean;
                }
                if (vm.next_frame_id == UINT64_MAX || vm.next_invocation == UINT64_MAX) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "Frame/invocation counter overflow");
                    goto abort_clean;
                }
                const napp_func_t *bfn = &pkg->funcs[ins->x];
                uint64_t block_env_h = 0ULL;
                if (!vm_alloc_env(&vm, fr->current_env, bfn->local_count, &block_env_h)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Arena OOM allocating block env");
                    goto abort_clean;
                }
                fr->call_pc = pc;
                fr->return_pc = next_pc;
                rt_frame_t *bf = &vm.frames[vm.frame_depth++];
                if (vm.frame_depth > vm.peak_frames) vm.peak_frames = vm.frame_depth;
                memset(bf, 0, sizeof(*bf));
                bf->frame_id = vm.next_frame_id++;
                bf->dynamic_parent = fr->frame_id;
                bf->invocation = vm.next_invocation++;
                bf->iteration = 0ULL;
                bf->base_env = block_env_h;
                bf->current_env = block_env_h;
                bf->func_idx = ins->x;
                bf->pc = bfn->code_start;
                bf->stack_base = vm.sp;
                bf->local_count = bfn->local_count;
                bf->params = NULL;
                bf->param_count = 0u;
                continue;
            }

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
                                   ? "Borrowed Ref/Lrow cannot escape via EMIT"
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

                const rt_ref_t *cref = (const rt_ref_t *)vm_resolve_handle(&vm, callee_v.bits, HOBJ_REF);
                if (!cref) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, callee_origin, "Stale callable Ref handle");
                    goto abort_clean;
                }
                if (!vm_is_frame_active(&vm, cref->borrow_frame_id)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, callee_origin, "Expired callable borrow");
                    goto abort_clean;
                }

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

                uint32_t eff_grant = cpath->approved_mask & cref->ceiling & cent->ceiling;
                if ((eff_grant & NP_ROLE_ACCESS) == 0u || (eff_grant & NP_ROLE_CALL) == 0u) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, callee_origin,
                               "Missing live Access/Call grant on CALL_REF");
                    goto abort_clean;
                }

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
                continue;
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

                /* Invalidate exiting frame's base lexical env; frame pop also drops all borrows tied to frame_id */
                vm_invalidate_handle(&vm, fr->base_env);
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
