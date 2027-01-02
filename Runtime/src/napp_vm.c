#ifndef _WIN32
#define _POSIX_C_SOURCE 200809L
#endif

#include "napp_vm.h"
#include "nopen_native_context.h"

#include <limits.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
typedef DWORD np_thread_id_t;
#define np_thread_self() GetCurrentThreadId()
#define np_thread_equal(a, b) ((a) == (b))
#else
#include <pthread.h>
typedef pthread_t np_thread_id_t;
#define np_thread_self() pthread_self()
#define np_thread_equal(a, b) pthread_equal((a), (b))
#endif

#if defined(_MSC_VER)
#define NP_THREAD_LOCAL __declspec(thread)
#else
#define NP_THREAD_LOCAL _Thread_local
#endif

/* Thread-local non-reentrancy guard (ABI 1.1 §6: native callback cannot re-enter VM). */
static NP_THREAD_LOCAL bool g_vm_in_native_call = false;

/* ---------------- Generation-Checked Mark/Sweep GC Handle Table ---------------- */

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
    size_t    byte_size;  /* body + handle-owned sub-allocations charged to heap_bytes_used */
    uint32_t  generation; /* non-zero; incremented on destroy/sweep */
    uint32_t  next_free;  /* intrusive freelist when alive == 0 && !retired */
    uint8_t   kind;
    uint8_t   alive;
    uint8_t   mark;
    uint8_t   retired;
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
                          NP_ROLE_CONFIGURE | NP_ROLE_ENTER | NP_ROLE_INNER | \
                          NP_ROLE_CALL | NP_ROLE_BIND | NP_ROLE_DESTROY | NP_ROLE_ROW)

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
    uint32_t   nominal_mod;
    uint32_t   ceiling;
    np_value_t payload;
    uint64_t   children_map; /* HOBJ_CHILD_MAP or 0 */
    uint64_t   closure;      /* HOBJ_CLOSURE or 0 */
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
    uint32_t cap_mod_idx;
    uint32_t cap_policy_idx; /* NAPP_NONE for non-host paths; index into policy_caps[cap_mod_idx] */
    uint64_t cap_epoch;      /* expected revocation epoch captured at handle acquisition */
    bool     is_creator_owner;
} rt_path_t;

typedef struct {
    uint64_t target;
    uint32_t kind; /* 0 = lexical Env, 1 = global Env, 2 = host Entity */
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
    uint16_t        kind; /* 0 = LOCAL, 1 = CHILD, 2 = ROW, 3 = GLOBAL */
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
    uint32_t   mode; /* NP_MODE_VALUE / REF / ROW */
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
    uint64_t            receiver_ref;    /* HOBJ_REF or 0 */
    uint64_t            destination_ref; /* HOBJ_REF or 0 */
    uint32_t            mod_idx;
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
    uint32_t       mod_idx;
    uint32_t       func_idx;
    uint64_t       invocation;
    rt_event_vec_t outgoing_snapshot;
} rt_callee_log_t;

#define VM_SHADOW_CAP 256u

typedef struct {
    uint64_t    handle;
    hobj_kind_t kind;
} vm_shadow_h_t;

typedef struct {
    uint32_t        effective_mask;
    uint64_t        expected_epoch;
    const uint64_t *live_epoch_ptr;
    uint64_t        host_ref_h; /* cached HOBJ_REF for HOST_REF, traced as GC root */
} rt_policy_cap_t;

typedef struct {
    const napp_native_provider_t *prov;
    uint32_t                      sym_idx;
} rt_native_import_t;

typedef struct {
    np_value_t val;
    uint32_t   eff_mask;
    bool       is_row;
} rt_native_tok_t;

typedef enum {
    JOP_SET_PAYLOAD = 1,
    JOP_DESTROY     = 2,
    JOP_EMIT        = 3
} rt_native_jop_t;

typedef struct {
    rt_native_jop_t op;
    uint64_t        entity_h; /* for JOP_SET_PAYLOAD / JOP_DESTROY */
    np_value_t      val;      /* for JOP_SET_PAYLOAD / JOP_EMIT */
} rt_native_jentry_t;

typedef struct vm_state_s vm_state_t;

struct np_context {
    vm_state_t         *vm;
    void               *host_data;
    np_thread_id_t      owner_thread;
    bool                active;
    uint64_t            inv_salt;
    uint64_t            borrow_frame_id;
    uint32_t            caller_mod;
    uint32_t            caller_fi;
    uint32_t            call_pc;
    np_status           latched_status;
    mvp_proto_diag_t    latched_proto;
    char                fail_msg[4096];
    rt_native_tok_t    *tokens;
    uint32_t            tok_count;
    uint32_t            tok_cap;
    rt_native_jentry_t *journal;
    uint32_t            j_count;
    uint32_t            j_cap;
};

struct vm_state_s {
    const napp_linked_t          *linked;
    const napp_verified_t *const *ver_by_mod;

    /* Managed Mark/Sweep GC heap */
    handle_slot_t                *htable;
    uint32_t                      hcount;
    uint32_t                      hcap;
    uint32_t                      free_head;
    size_t                        heap_bytes_used;
    size_t                        heap_bytes_limit;
    size_t                        peak_heap_bytes;
    size_t                        gc_threshold;
    uint64_t                      gc_collections;
    uint64_t                      gc_bytes_reclaimed;
    bool                          in_gc;

    /* Module-level global environments (HOBJ_ENV handles, length = linked->module_count) */
    uint64_t                     *module_global_envs;

    /* Block 3: Host policy capability table & resolved native imports per module */
    rt_policy_cap_t             **policy_caps;
    rt_native_import_t          **native_imports;
    struct np_context            *active_native_ctx;
    uint64_t                      next_native_salt;

    /* Shadow roots for multi-step allocations across GC safepoints */
    vm_shadow_h_t                 shadow_h[VM_SHADOW_CAP];
    uint32_t                      shadow_h_cnt;
    np_value_t                    shadow_v[VM_SHADOW_CAP];
    uint32_t                      shadow_v_cnt;

    /* Operand stack + originPc shadow + PREP_INNER child Ref sidecar */
    np_value_t                   *op_stack;
    uint32_t                     *origin_stack;
    uint64_t                     *prep_inner_stack; /* HOBJ_REF child sidecar for PREP_INNER */
    uint32_t                      sp;
    uint32_t                      op_cap;

    /* Dynamic execution frames */
    rt_frame_t                   *frames;
    uint32_t                      frame_depth;
    uint32_t                      max_frames;
    uint32_t                      peak_frames;

    uint64_t                      next_frame_id;
    uint64_t                      next_invocation;
    uint64_t                      next_event_seq;
    uint64_t                      steps_executed;
    uint64_t                      max_steps;
    atomic_bool                  *cancel_flag;

    rt_callee_log_t              *callee_logs;
    uint32_t                      callee_log_count;
    uint32_t                      callee_log_cap;
};

/* O(1) capability revocation check on any path (returns 0 if host capability epoch was revoked). */
static inline uint32_t vm_path_live_mask(const vm_state_t *vm, const rt_path_t *p) {
    if (!p) return 0u;
    if (p->cap_policy_idx != NAPP_NONE && vm->policy_caps &&
        p->cap_mod_idx < vm->linked->module_count && vm->policy_caps[p->cap_mod_idx]) {
        const rt_policy_cap_t *cap = &vm->policy_caps[p->cap_mod_idx][p->cap_policy_idx];
        if (cap->live_epoch_ptr && *cap->live_epoch_ptr != p->cap_epoch) return 0u;
    }
    return p->approved_mask;
}

static void vm_set_err(mvp_diag_t *diag, np_status abi, mvp_proto_diag_t proto,
                       uint32_t fi, uint32_t pc, const char *msg) {
    if (!diag) return;
    memset(diag, 0, sizeof(*diag));
    diag->abi_status = abi;
    diag->proto_diag = proto;
    diag->func_index = fi;
    diag->pc = pc;
    diag->has_pc = true;
    snprintf(diag->message, sizeof(diag->message), "%.255s", msg);
}

static inline bool vm_shadow_push_h(vm_state_t *vm, uint64_t h, hobj_kind_t k) {
    if (h == 0ULL) return true;
    if (vm->shadow_h_cnt >= VM_SHADOW_CAP) return false;
    vm->shadow_h[vm->shadow_h_cnt].handle = h;
    vm->shadow_h[vm->shadow_h_cnt].kind = k;
    vm->shadow_h_cnt++;
    return true;
}

static inline bool vm_shadow_push_v(vm_state_t *vm, np_value_t v) {
    if (vm->shadow_v_cnt >= VM_SHADOW_CAP) return false;
    vm->shadow_v[vm->shadow_v_cnt++] = v;
    return true;
}

/* ---------------- Mark/Sweep Garbage Collector (ABI 1.1 §2 & §8.5) ---------------- */

static void vm_free_handle_body(handle_slot_t *s) {
    if (!s->body) return;
    switch ((hobj_kind_t)s->kind) {
        case HOBJ_TEXT: {
            rt_text_t *t = (rt_text_t *)s->body;
            free(t->bytes);
            break;
        }
        case HOBJ_VECTOR: {
            rt_vector_t *v = (rt_vector_t *)s->body;
            free(v->items);
            break;
        }
        case HOBJ_CHILD_MAP: {
            rt_child_map_t *cm = (rt_child_map_t *)s->body;
            free(cm->entries);
            break;
        }
        case HOBJ_ENV: {
            rt_env_t *e = (rt_env_t *)s->body;
            free(e->bound_refs);
            free(e->init_bitmap);
            break;
        }
        case HOBJ_LVALUE: {
            rt_lvalue_t *lv = (rt_lvalue_t *)s->body;
            free(lv->coords);
            break;
        }
        default:
            break;
    }
    free(s->body);
    s->body = NULL;
}

typedef struct {
    uint32_t *slots;
    uint32_t  count;
    uint32_t  cap;
} gc_worklist_t;

static void gc_mark_handle(vm_state_t *vm, gc_worklist_t *wl, uint64_t h, hobj_kind_t expected) {
    uint32_t slot = handle_slot(h);
    uint32_t gen = handle_gen(h);
    if (slot == 0u || gen == 0u || slot >= vm->hcount) return;
    handle_slot_t *s = &vm->htable[slot];
    if (!s->alive || s->generation != gen || s->kind != (uint8_t)expected || s->mark) return;
    s->mark = 1u;
    if (wl->count < wl->cap) {
        wl->slots[wl->count++] = slot;
    }
}

static void gc_mark_value(vm_state_t *vm, gc_worklist_t *wl, np_value_t v) {
    uint8_t tag = v.tag;
    uint64_t bits = v.bits;
    if (tag == NP_TAG_RESULT && v.flags == 1u) {
        /* ABI §8.5: singleton Result aux 5/6/7/9 are handles; 0..4 are scalar */
        tag = (uint8_t)v.aux;
    }
    switch (tag) {
        case NP_TAG_TEXT:
            gc_mark_handle(vm, wl, bits, HOBJ_TEXT);
            break;
        case NP_TAG_KOMUT:
            gc_mark_handle(vm, wl, bits, HOBJ_CLOSURE);
            break;
        case NP_TAG_LIST:
        case NP_TAG_RESULT:
            if (bits != 0ULL) gc_mark_handle(vm, wl, bits, HOBJ_VECTOR);
            break;
        case NP_TAG_REF:
            gc_mark_handle(vm, wl, bits, HOBJ_REF);
            break;
        case NP_TAG_LVALUE:
            gc_mark_handle(vm, wl, bits, HOBJ_LVALUE);
            break;
        case NP_TAG_ARG:
            gc_mark_handle(vm, wl, bits, HOBJ_ARG);
            break;
        default:
            break;
    }
}

static void vm_gc_collect(vm_state_t *vm) {
    if (vm->in_gc || vm->hcount <= 1u) return;
    vm->in_gc = true;

    gc_worklist_t wl;
    wl.cap = vm->hcount;
    wl.count = 0u;
    wl.slots = (uint32_t *)malloc((size_t)wl.cap * sizeof(uint32_t));
    if (!wl.slots) {
        vm->in_gc = false;
        return;
    }

    /* 1. Mark all roots (ABI 1.1 §8.5) */
    for (uint32_t i = 0; i < vm->sp; i++) {
        gc_mark_value(vm, &wl, vm->op_stack[i]);
        if (vm->prep_inner_stack[i] != 0ULL) {
            gc_mark_handle(vm, &wl, vm->prep_inner_stack[i], HOBJ_REF);
        }
    }
    for (uint32_t fi = 0; fi < vm->frame_depth; fi++) {
        const rt_frame_t *fr = &vm->frames[fi];
        gc_mark_handle(vm, &wl, fr->base_env, HOBJ_ENV);
        gc_mark_handle(vm, &wl, fr->current_env, HOBJ_ENV);
        if (fr->receiver_ref != 0ULL) gc_mark_handle(vm, &wl, fr->receiver_ref, HOBJ_REF);
        if (fr->destination_ref != 0ULL) gc_mark_handle(vm, &wl, fr->destination_ref, HOBJ_REF);
        for (uint32_t p = 0; p < fr->param_count; p++) {
            gc_mark_value(vm, &wl, fr->params[p].value);
        }
        for (uint32_t e = 0; e < fr->outgoing.count; e++) {
            gc_mark_handle(vm, &wl, fr->outgoing.handles[e], HOBJ_TUT_EVENT);
        }
        for (uint32_t e = 0; e < fr->incoming.count; e++) {
            gc_mark_handle(vm, &wl, fr->incoming.handles[e], HOBJ_TUT_EVENT);
        }
    }
    for (uint32_t ci = 0; ci < vm->callee_log_count; ci++) {
        const rt_event_vec_t *ev = &vm->callee_logs[ci].outgoing_snapshot;
        for (uint32_t e = 0; e < ev->count; e++) {
            gc_mark_handle(vm, &wl, ev->handles[e], HOBJ_TUT_EVENT);
        }
    }
    if (vm->module_global_envs && vm->linked) {
        for (uint32_t mi = 0; mi < vm->linked->module_count; mi++) {
            if (vm->module_global_envs[mi] != 0ULL) {
                gc_mark_handle(vm, &wl, vm->module_global_envs[mi], HOBJ_ENV);
            }
        }
    }
    if (vm->policy_caps && vm->linked) {
        for (uint32_t mi = 0; mi < vm->linked->module_count; mi++) {
            if (!vm->policy_caps[mi]) continue;
            uint32_t pcnt = vm->linked->modules[mi]->policy_count;
            for (uint32_t pi = 0; pi < pcnt; pi++) {
                if (vm->policy_caps[mi][pi].host_ref_h != 0ULL) {
                    gc_mark_handle(vm, &wl, vm->policy_caps[mi][pi].host_ref_h, HOBJ_REF);
                }
            }
        }
    }
    if (vm->active_native_ctx) {
        const struct np_context *nc = vm->active_native_ctx;
        for (uint32_t ti = 0; ti < nc->tok_count; ti++) {
            gc_mark_value(vm, &wl, nc->tokens[ti].val);
        }
        for (uint32_t ji = 0; ji < nc->j_count; ji++) {
            if (nc->journal[ji].entity_h != 0ULL) {
                gc_mark_handle(vm, &wl, nc->journal[ji].entity_h, HOBJ_ENTITY);
            }
            if (nc->journal[ji].op == JOP_SET_PAYLOAD || nc->journal[ji].op == JOP_EMIT) {
                gc_mark_value(vm, &wl, nc->journal[ji].val);
            }
        }
    }
    for (uint32_t si = 0; si < vm->shadow_h_cnt; si++) {
        gc_mark_handle(vm, &wl, vm->shadow_h[si].handle, vm->shadow_h[si].kind);
    }
    for (uint32_t si = 0; si < vm->shadow_v_cnt; si++) {
        gc_mark_value(vm, &wl, vm->shadow_v[si]);
    }

    /* 2. Iterative transitive trace (no C recursion) */
    while (wl.count > 0u) {
        uint32_t slot = wl.slots[--wl.count];
        const handle_slot_t *s = &vm->htable[slot];
        if (!s->alive || !s->body) continue;
        switch ((hobj_kind_t)s->kind) {
            case HOBJ_TEXT:
                break;
            case HOBJ_VECTOR: {
                const rt_vector_t *v = (const rt_vector_t *)s->body;
                for (uint32_t i = 0; i < v->length; i++) {
                    gc_mark_value(vm, &wl, v->items[i]);
                }
                break;
            }
            case HOBJ_ENTITY: {
                const rt_entity_t *e = (const rt_entity_t *)s->body;
                gc_mark_value(vm, &wl, e->payload);
                if (e->children_map != 0ULL) gc_mark_handle(vm, &wl, e->children_map, HOBJ_CHILD_MAP);
                if (e->closure != 0ULL) gc_mark_handle(vm, &wl, e->closure, HOBJ_CLOSURE);
                break;
            }
            case HOBJ_CHILD_MAP: {
                const rt_child_map_t *cm = (const rt_child_map_t *)s->body;
                for (uint32_t i = 0; i < cm->count; i++) {
                    gc_mark_value(vm, &wl, cm->entries[i].bound_ref);
                }
                break;
            }
            case HOBJ_REF: {
                const rt_ref_t *r = (const rt_ref_t *)s->body;
                gc_mark_handle(vm, &wl, r->entity, HOBJ_ENTITY);
                gc_mark_handle(vm, &wl, r->route, HOBJ_PATH);
                break;
            }
            case HOBJ_PATH: {
                const rt_path_t *p = (const rt_path_t *)s->body;
                if (p->parent_route != 0ULL) gc_mark_handle(vm, &wl, p->parent_route, HOBJ_PATH);
                gc_mark_handle(vm, &wl, p->root_anchor, HOBJ_ROOT_ANCHOR);
                break;
            }
            case HOBJ_ROOT_ANCHOR: {
                const rt_root_anchor_t *a = (const rt_root_anchor_t *)s->body;
                if (a->kind == 0u || a->kind == 1u) {
                    gc_mark_handle(vm, &wl, a->target, HOBJ_ENV);
                } else {
                    gc_mark_handle(vm, &wl, a->target, HOBJ_ENTITY);
                }
                break;
            }
            case HOBJ_ENV: {
                const rt_env_t *e = (const rt_env_t *)s->body;
                if (e->parent_env != 0ULL) gc_mark_handle(vm, &wl, e->parent_env, HOBJ_ENV);
                for (uint32_t i = 0; i < e->slot_count; i++) {
                    if (e->init_bitmap && e->init_bitmap[i]) {
                        gc_mark_value(vm, &wl, e->bound_refs[i]);
                    }
                }
                break;
            }
            case HOBJ_CLOSURE: {
                const rt_closure_t *cl = (const rt_closure_t *)s->body;
                if (cl->lexical_env != 0ULL) gc_mark_handle(vm, &wl, cl->lexical_env, HOBJ_ENV);
                if (cl->owner_ref != 0ULL) gc_mark_handle(vm, &wl, cl->owner_ref, HOBJ_REF);
                break;
            }
            case HOBJ_LVALUE: {
                const rt_lvalue_t *lv = (const rt_lvalue_t *)s->body;
                if (lv->kind == 0u || lv->kind == 3u) {
                    gc_mark_handle(vm, &wl, lv->owner, HOBJ_ENV);
                } else {
                    gc_mark_handle(vm, &wl, lv->owner, HOBJ_REF);
                }
                if (lv->route != 0ULL) gc_mark_handle(vm, &wl, lv->route, HOBJ_PATH);
                break;
            }
            case HOBJ_ARG: {
                const rt_arg_t *a = (const rt_arg_t *)s->body;
                gc_mark_value(vm, &wl, a->operand);
                break;
            }
            case HOBJ_TUT_EVENT: {
                const rt_tut_event_t *ev = (const rt_tut_event_t *)s->body;
                gc_mark_value(vm, &wl, ev->contribution);
                break;
            }
            default:
                break;
        }
    }

    /* 3. Sweep unmarked objects and recycle handle slots with incremented generation */
    uint64_t reclaimed = 0ULL;
    for (uint32_t slot = 1u; slot < vm->hcount; slot++) {
        handle_slot_t *s = &vm->htable[slot];
        if (!s->alive) continue;
        if (s->mark) {
            s->mark = 0u;
            continue;
        }
        size_t sz = s->byte_size;
        vm_free_handle_body(s);
        if (vm->heap_bytes_used >= sz) vm->heap_bytes_used -= sz;
        else vm->heap_bytes_used = 0u;
        reclaimed += (uint64_t)sz;
        s->byte_size = 0u;
        s->alive = 0u;
        s->kind = HOBJ_NONE;
        if (s->generation == UINT32_MAX) {
            s->retired = 1u;
        } else {
            s->generation++;
            s->next_free = vm->free_head;
            vm->free_head = slot;
        }
    }

    vm->gc_collections++;
    vm->gc_bytes_reclaimed += reclaimed;

    /* Adjust next GC threshold cleanly within [min_thr, heap_bytes_limit] */
    size_t min_thr = vm->heap_bytes_limit / 4u;
    if (min_thr < 4096u) min_thr = 4096u;
    size_t next_thr = vm->heap_bytes_used * 2u;
    if (next_thr < min_thr) next_thr = min_thr;
    if (next_thr > vm->heap_bytes_limit) next_thr = vm->heap_bytes_limit;
    vm->gc_threshold = next_thr;

    free(wl.slots);
    vm->in_gc = false;
}

static void vm_gc_destroy_all(vm_state_t *vm) {
    if (vm->htable) {
        for (uint32_t i = 1u; i < vm->hcount; i++) {
            if (vm->htable[i].body) vm_free_handle_body(&vm->htable[i]);
        }
        free(vm->htable);
        vm->htable = NULL;
    }
    if (vm->frames) {
        for (uint32_t i = 0; i < vm->frame_depth; i++) {
            free(vm->frames[i].params);
            free(vm->frames[i].outgoing.handles);
            free(vm->frames[i].incoming.handles);
        }
        free(vm->frames);
        vm->frames = NULL;
    }
    if (vm->callee_logs) {
        for (uint32_t i = 0; i < vm->callee_log_count; i++) {
            free(vm->callee_logs[i].outgoing_snapshot.handles);
        }
        free(vm->callee_logs);
        vm->callee_logs = NULL;
    }
    if (vm->policy_caps && vm->linked) {
        for (uint32_t mi = 0; mi < vm->linked->module_count; mi++) {
            free(vm->policy_caps[mi]);
        }
        free(vm->policy_caps);
        vm->policy_caps = NULL;
    }
    if (vm->native_imports && vm->linked) {
        for (uint32_t mi = 0; mi < vm->linked->module_count; mi++) {
            free(vm->native_imports[mi]);
        }
        free(vm->native_imports);
        vm->native_imports = NULL;
    }
    free(vm->module_global_envs); vm->module_global_envs = NULL;
    free(vm->op_stack);           vm->op_stack = NULL;
    free(vm->origin_stack);       vm->origin_stack = NULL;
    free(vm->prep_inner_stack);   vm->prep_inner_stack = NULL;
}

static bool vm_gc_ensure_budget(vm_state_t *vm, size_t need) {
    if (need > vm->heap_bytes_limit) return false;
    if (vm->heap_bytes_used + need > vm->gc_threshold ||
        vm->heap_bytes_used + need > vm->heap_bytes_limit) {
        vm_gc_collect(vm);
    }
    if (vm->heap_bytes_used > vm->heap_bytes_limit - need) {
        return false;
    }
    return true;
}

static void *vm_gc_raw_alloc(vm_state_t *vm, size_t nbytes) {
    if (nbytes == 0u) return NULL;
    if (!vm_gc_ensure_budget(vm, nbytes)) return NULL;
    void *p = calloc(1u, nbytes);
    if (!p) return NULL;
    vm->heap_bytes_used += nbytes;
    if (vm->heap_bytes_used > vm->peak_heap_bytes) vm->peak_heap_bytes = vm->heap_bytes_used;
    return p;
}

static void vm_gc_raw_free(vm_state_t *vm, void *p, size_t nbytes) {
    if (!p) return;
    free(p);
    if (vm->heap_bytes_used >= nbytes) vm->heap_bytes_used -= nbytes;
    else vm->heap_bytes_used = 0u;
}

static bool vm_alloc_handle(vm_state_t *vm, hobj_kind_t kind, size_t body_size,
                            uint64_t *out_handle, void **out_body) {
    /* Trigger threshold GC before allocating new object */
    if (!vm_gc_ensure_budget(vm, body_size)) return false;

    uint32_t slot = 0u;
    if (vm->free_head != 0u) {
        slot = vm->free_head;
        vm->free_head = vm->htable[slot].next_free;
        vm->htable[slot].next_free = 0u;
    } else {
        if (vm->hcount >= vm->hcap) {
            /* Try collecting first to recycle dead handle slots before growing htable */
            if (vm->hcap > 0u) vm_gc_collect(vm);
            if (vm->free_head != 0u) {
                slot = vm->free_head;
                vm->free_head = vm->htable[slot].next_free;
                vm->htable[slot].next_free = 0u;
            }
        }
        if (slot == 0u) {
            if (vm->hcount >= vm->hcap) {
                uint32_t new_cap = (vm->hcap == 0u) ? 64u : vm->hcap * 2u;
                if (new_cap < vm->hcap) return false;
                size_t delta = (size_t)(new_cap - vm->hcap) * sizeof(handle_slot_t);
                if (!vm_gc_ensure_budget(vm, delta + body_size)) return false;
                /* Re-check freelist in case ensure_budget triggered GC and freed slots */
                if (vm->free_head != 0u) {
                    slot = vm->free_head;
                    vm->free_head = vm->htable[slot].next_free;
                    vm->htable[slot].next_free = 0u;
                } else {
                    handle_slot_t *nt = (handle_slot_t *)calloc(new_cap, sizeof(handle_slot_t));
                    if (!nt) return false;
                    if (vm->htable && vm->hcount > 0u) {
                        memcpy(nt, vm->htable, (size_t)vm->hcount * sizeof(handle_slot_t));
                    }
                    free(vm->htable);
                    vm->htable = nt;
                    vm->hcap = new_cap;
                    vm->heap_bytes_used += delta;
                    if (vm->heap_bytes_used > vm->peak_heap_bytes) vm->peak_heap_bytes = vm->heap_bytes_used;
                    if (vm->hcount == 0u) vm->hcount = 1u; /* slot 0 reserved */
                }
            }
            if (slot == 0u) {
                slot = vm->hcount++;
                vm->htable[slot].generation = 1u;
            }
        }
    }

    if (vm->heap_bytes_used > vm->heap_bytes_limit - body_size) {
        vm->htable[slot].next_free = vm->free_head;
        vm->free_head = slot;
        return false;
    }
    void *body = calloc(1u, body_size);
    if (!body) {
        vm->htable[slot].next_free = vm->free_head;
        vm->free_head = slot;
        return false;
    }
    if (kind == HOBJ_PATH && body_size >= sizeof(rt_path_t)) {
        ((rt_path_t *)body)->cap_policy_idx = NAPP_NONE;
    }
    vm->htable[slot].body = body;
    vm->htable[slot].byte_size = body_size;
    vm->htable[slot].kind = (uint8_t)kind;
    vm->htable[slot].alive = 1u;
    vm->htable[slot].mark = 0u;
    vm->heap_bytes_used += body_size;
    if (vm->heap_bytes_used > vm->peak_heap_bytes) vm->peak_heap_bytes = vm->heap_bytes_used;

    *out_handle = make_handle(slot, vm->htable[slot].generation);
    *out_body = body;
    return true;
}

static void *vm_handle_suballoc(vm_state_t *vm, uint64_t owner_h, size_t nbytes) {
    if (nbytes == 0u) return NULL;
    if (!vm_gc_ensure_budget(vm, nbytes)) return NULL;
    void *p = calloc(1u, nbytes);
    if (!p) return NULL;
    uint32_t slot = handle_slot(owner_h);
    vm->htable[slot].byte_size += nbytes;
    vm->heap_bytes_used += nbytes;
    if (vm->heap_bytes_used > vm->peak_heap_bytes) vm->peak_heap_bytes = vm->heap_bytes_used;
    return p;
}

static void vm_handle_subfree(vm_state_t *vm, uint64_t owner_h, void *p, size_t nbytes) {
    if (!p) return;
    free(p);
    uint32_t slot = handle_slot(owner_h);
    if (vm->htable[slot].byte_size >= nbytes) vm->htable[slot].byte_size -= nbytes;
    if (vm->heap_bytes_used >= nbytes) vm->heap_bytes_used -= nbytes;
    else vm->heap_bytes_used = 0u;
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
        size_t sz = s->byte_size;
        vm_free_handle_body(s);
        if (vm->heap_bytes_used >= sz) vm->heap_bytes_used -= sz;
        else vm->heap_bytes_used = 0u;
        s->byte_size = 0u;
        s->alive = 0u;
        s->kind = HOBJ_NONE;
        if (s->generation == UINT32_MAX) {
            s->retired = 1u;
        } else {
            s->generation++;
            s->next_free = vm->free_head;
            vm->free_head = slot;
        }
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
    size_t old_bytes = (size_t)v->cap * sizeof(uint64_t);
    size_t new_bytes = (size_t)ncap * sizeof(uint64_t);
    uint64_t *nh = (uint64_t *)vm_gc_raw_alloc(vm, new_bytes);
    if (!nh) return false;
    if (v->handles && v->count > 0u) {
        memcpy(nh, v->handles, (size_t)v->count * sizeof(uint64_t));
    }
    vm_gc_raw_free(vm, v->handles, old_bytes);
    v->handles = nh;
    v->cap = ncap;
    return true;
}

static bool vm_alloc_env(vm_state_t *vm, uint64_t parent_env, uint32_t slots, uint64_t *out_h) {
    uint32_t sh = vm->shadow_h_cnt;
    if (!vm_shadow_push_h(vm, parent_env, HOBJ_ENV)) return false;
    rt_env_t *env = NULL;
    if (!vm_alloc_handle(vm, HOBJ_ENV, sizeof(rt_env_t), out_h, (void **)&env)) {
        vm->shadow_h_cnt = sh;
        return false;
    }
    if (!vm_shadow_push_h(vm, *out_h, HOBJ_ENV)) { vm->shadow_h_cnt = sh; return false; }
    env->parent_env = parent_env;
    env->slot_count = slots;
    if (slots > 0u) {
        env->bound_refs = (np_value_t *)vm_handle_suballoc(vm, *out_h, (size_t)slots * sizeof(np_value_t));
        env = (rt_env_t *)vm_resolve_handle(vm, *out_h, HOBJ_ENV);
        if (!env || !env->bound_refs) { vm->shadow_h_cnt = sh; return false; }
        env->init_bitmap = (uint8_t *)vm_handle_suballoc(vm, *out_h, (size_t)slots * sizeof(uint8_t));
        env = (rt_env_t *)vm_resolve_handle(vm, *out_h, HOBJ_ENV);
        if (!env || !env->init_bitmap) { vm->shadow_h_cnt = sh; return false; }
    }
    vm->shadow_h_cnt = sh;
    return true;
}

static bool vm_alloc_text(vm_state_t *vm, const uint8_t *bytes, uint64_t byte_len, uint64_t *out_h) {
    if (byte_len > NAPP_MAX_STRING_BYTES) return false;
    uint32_t sh = vm->shadow_h_cnt;
    rt_text_t *txt = NULL;
    if (!vm_alloc_handle(vm, HOBJ_TEXT, sizeof(rt_text_t), out_h, (void **)&txt)) return false;
    if (!vm_shadow_push_h(vm, *out_h, HOBJ_TEXT)) { vm->shadow_h_cnt = sh; return false; }
    txt->byte_len = byte_len;
    if (byte_len > 0ULL) {
        uint8_t *buf = (uint8_t *)vm_handle_suballoc(vm, *out_h, (size_t)byte_len);
        txt = (rt_text_t *)vm_resolve_handle(vm, *out_h, HOBJ_TEXT);
        if (!txt || !buf) { vm->shadow_h_cnt = sh; return false; }
        memcpy(buf, bytes, (size_t)byte_len);
        txt->bytes = buf;
    } else {
        txt->bytes = NULL;
    }
    vm->shadow_h_cnt = sh;
    return true;
}

static bool vm_create_env_binding(vm_state_t *vm, uint64_t env_h, uint32_t anchor_kind,
                                  uint32_t slot, uint32_t nominal_mod, uint32_t nominal_type,
                                  np_value_t payload, uint64_t closure_h, uint64_t *out_ref_h) {
    uint32_t sh = vm->shadow_h_cnt;
    uint32_t sv = vm->shadow_v_cnt;
    if (!vm_shadow_push_h(vm, env_h, HOBJ_ENV) ||
        !vm_shadow_push_h(vm, closure_h, HOBJ_CLOSURE) ||
        !vm_shadow_push_v(vm, payload)) {
        vm->shadow_h_cnt = sh; vm->shadow_v_cnt = sv;
        return false;
    }

    uint64_t ent_h = 0, anchor_h = 0, path_h = 0, ref_h = 0;
    rt_entity_t *ent = NULL;
    rt_root_anchor_t *anc = NULL;
    rt_path_t *path = NULL;
    rt_ref_t *ref = NULL;

    if (!vm_alloc_handle(vm, HOBJ_ENTITY, sizeof(rt_entity_t), &ent_h, (void **)&ent) ||
        !vm_shadow_push_h(vm, ent_h, HOBJ_ENTITY)) goto fail;
    ent->nominal_type = nominal_type;
    ent->nominal_mod = nominal_mod;
    ent->ceiling = LOCAL_OWNER_MASK;
    ent->payload = payload;
    ent->children_map = 0ULL;
    ent->closure = closure_h;

    if (!vm_alloc_handle(vm, HOBJ_ROOT_ANCHOR, sizeof(rt_root_anchor_t), &anchor_h, (void **)&anc) ||
        !vm_shadow_push_h(vm, anchor_h, HOBJ_ROOT_ANCHOR)) goto fail;
    anc->target = env_h;
    anc->kind = anchor_kind; /* 0 = lexical Env, 1 = global Env */
    anc->policy_index = NAPP_NONE;

    if (!vm_alloc_handle(vm, HOBJ_PATH, sizeof(rt_path_t), &path_h, (void **)&path) ||
        !vm_shadow_push_h(vm, path_h, HOBJ_PATH)) goto fail;
    path->parent_route = 0ULL;
    path->root_anchor = anchor_h;
    path->symbol = slot;
    path->approved_mask = LOCAL_OWNER_MASK;
    path->is_creator_owner = true;

    if (!vm_alloc_handle(vm, HOBJ_REF, sizeof(rt_ref_t), &ref_h, (void **)&ref)) goto fail;
    ref->entity = ent_h;
    ref->route = path_h;
    ref->borrow_frame_id = 0ULL;
    ref->ceiling = LOCAL_OWNER_MASK;
    ref->policy_id = 0u;

    rt_env_t *env = (rt_env_t *)vm_resolve_handle(vm, env_h, HOBJ_ENV);
    if (!env || slot >= env->slot_count) goto fail;
    env->bound_refs[slot] = (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, ref_h };
    env->init_bitmap[slot] = 1u;
    *out_ref_h = ref_h;
    vm->shadow_h_cnt = sh;
    vm->shadow_v_cnt = sv;
    return true;

fail:
    vm->shadow_h_cnt = sh;
    vm->shadow_v_cnt = sv;
    return false;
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
    uint32_t sh = vm->shadow_h_cnt;
    uint32_t sv = vm->shadow_v_cnt;
    if (!vm_shadow_push_h(vm, parent_ent_h, HOBJ_ENTITY) ||
        !vm_shadow_push_v(vm, child_ref_val)) {
        vm->shadow_h_cnt = sh; vm->shadow_v_cnt = sv;
        return false;
    }
    rt_entity_t *pent = (rt_entity_t *)vm_resolve_handle(vm, parent_ent_h, HOBJ_ENTITY);
    if (!pent) { vm->shadow_h_cnt = sh; vm->shadow_v_cnt = sv; return false; }
    uint64_t cm_h = pent->children_map;
    rt_child_map_t *cm = NULL;
    if (cm_h == 0ULL) {
        if (!vm_alloc_handle(vm, HOBJ_CHILD_MAP, sizeof(rt_child_map_t), &cm_h, (void **)&cm)) {
            vm->shadow_h_cnt = sh; vm->shadow_v_cnt = sv;
            return false;
        }
        pent = (rt_entity_t *)vm_resolve_handle(vm, parent_ent_h, HOBJ_ENTITY);
        pent->children_map = cm_h;
    } else {
        cm = (rt_child_map_t *)vm_resolve_handle(vm, cm_h, HOBJ_CHILD_MAP);
        if (!cm) { vm->shadow_h_cnt = sh; vm->shadow_v_cnt = sv; return false; }
    }
    if (!vm_shadow_push_h(vm, cm_h, HOBJ_CHILD_MAP)) {
        vm->shadow_h_cnt = sh; vm->shadow_v_cnt = sv;
        return false;
    }
    if (cm->count >= cm->cap) {
        uint32_t old_cap = cm->cap;
        uint32_t ncap = (old_cap == 0u) ? 4u : old_cap * 2u;
        if (ncap < old_cap) { vm->shadow_h_cnt = sh; vm->shadow_v_cnt = sv; return false; }
        rt_child_entry_t *ne = (rt_child_entry_t *)vm_handle_suballoc(
            vm, cm_h, (size_t)ncap * sizeof(rt_child_entry_t));
        if (!ne) { vm->shadow_h_cnt = sh; vm->shadow_v_cnt = sv; return false; }
        cm = (rt_child_map_t *)vm_resolve_handle(vm, cm_h, HOBJ_CHILD_MAP);
        if (cm->entries && cm->count > 0u) {
            memcpy(ne, cm->entries, (size_t)cm->count * sizeof(rt_child_entry_t));
        }
        vm_handle_subfree(vm, cm_h, cm->entries, (size_t)old_cap * sizeof(rt_child_entry_t));
        cm->entries = ne;
        cm->cap = ncap;
    }
    cm->entries[cm->count].sym_str = sym_str;
    cm->entries[cm->count].bound_ref = child_ref_val;
    cm->count++;
    vm->shadow_h_cnt = sh;
    vm->shadow_v_cnt = sv;
    return true;
}

/* ---------------- Value Conversion & Arithmetic Helpers ---------------- */

static np_value_t make_singleton_result(np_value_t inner) {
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
    if (u.tag == NP_TAG_INT) iv = (int64_t)u.bits;
    else if (u.tag == NP_TAG_BYTE) iv = (int64_t)(u.bits & 0xFFULL);
    else { *err = NP_E_TYPE; return false; }
    if (iv <= 0) { *err = NP_E_INDEX; return false; }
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
    if ((a == -1 && b == INT64_MIN) || (b == -1 && a == INT64_MIN)) return false;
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

static bool vm_push_full(vm_state_t *vm, np_value_t val, uint32_t origin_pc, uint64_t prep_child_ref) {
    if (vm->sp >= vm->op_cap) return false;
    vm->op_stack[vm->sp] = val;
    vm->origin_stack[vm->sp] = origin_pc;
    vm->prep_inner_stack[vm->sp] = prep_child_ref;
    vm->sp++;
    return true;
}

static inline bool vm_push(vm_state_t *vm, np_value_t val, uint32_t origin_pc) {
    return vm_push_full(vm, val, origin_pc, 0ULL);
}

static bool vm_pop_full(vm_state_t *vm, np_value_t *val, uint32_t *origin_pc, uint64_t *prep_child_ref) {
    if (vm->sp == 0u) return false;
    vm->sp--;
    if (val) *val = vm->op_stack[vm->sp];
    if (origin_pc) *origin_pc = vm->origin_stack[vm->sp];
    if (prep_child_ref) *prep_child_ref = vm->prep_inner_stack[vm->sp];
    vm->prep_inner_stack[vm->sp] = 0ULL;
    return true;
}

static inline bool vm_pop(vm_state_t *vm, np_value_t *val, uint32_t *origin_pc) {
    return vm_pop_full(vm, val, origin_pc, NULL);
}

static bool vm_record_callee_log(vm_state_t *vm, const rt_frame_t *callee) {
    if (vm->callee_log_count >= vm->callee_log_cap) {
        uint32_t old_cap = vm->callee_log_cap;
        uint32_t ncap = (old_cap == 0u) ? 8u : old_cap * 2u;
        if (ncap < old_cap) return false;
        rt_callee_log_t *nl = (rt_callee_log_t *)calloc(ncap, sizeof(rt_callee_log_t));
        if (!nl) return false;
        if (vm->callee_logs && vm->callee_log_count > 0u) {
            memcpy(nl, vm->callee_logs, (size_t)vm->callee_log_count * sizeof(rt_callee_log_t));
        }
        free(vm->callee_logs);
        vm->callee_logs = nl;
        vm->callee_log_cap = ncap;
    }
    rt_callee_log_t *entry = &vm->callee_logs[vm->callee_log_count];
    memset(entry, 0, sizeof(*entry));
    entry->mod_idx = callee->mod_idx;
    entry->func_idx = callee->func_idx;
    entry->invocation = callee->invocation;
    entry->outgoing_snapshot.count = callee->outgoing.count;
    entry->outgoing_snapshot.cap = callee->outgoing.count;
    if (callee->outgoing.count > 0u) {
        entry->outgoing_snapshot.handles = (uint64_t *)calloc(callee->outgoing.count, sizeof(uint64_t));
        if (!entry->outgoing_snapshot.handles) return false;
        memcpy(entry->outgoing_snapshot.handles, callee->outgoing.handles,
               (size_t)callee->outgoing.count * sizeof(uint64_t));
    }
    vm->callee_log_count++;
    return true;
}

/* ---------------- Cycle-Safe Graph Scanners (BIND, EMIT, EQ, Closure Capture) ---------------- */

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

static void vm_hmap_free(vm_hmap_t *m) {
    free(m->entries);
    m->entries = NULL;
    m->count = 0u;
    m->cap = 0u;
}

static bool vm_hmap_lookup(const vm_hmap_t *m, uint64_t old_h, uint64_t *out_new) {
    for (uint32_t i = 0; i < m->count; i++) {
        if (m->entries[i].old_h == old_h) {
            if (out_new) *out_new = m->entries[i].new_h;
            return true;
        }
    }
    return false;
}

static bool vm_hmap_insert(vm_hmap_t *m, uint64_t old_h, uint64_t new_h) {
    if (m->count >= VM_GRAPH_MAX_VISITED) return false;
    if (m->count >= m->cap) {
        uint32_t ncap = (m->cap == 0u) ? 16u : m->cap * 2u;
        if (ncap > VM_GRAPH_MAX_VISITED) ncap = VM_GRAPH_MAX_VISITED;
        vm_hmap_entry_t *ne = (vm_hmap_entry_t *)realloc(m->entries, (size_t)ncap * sizeof(vm_hmap_entry_t));
        if (!ne) return false;
        m->entries = ne;
        m->cap = ncap;
    }
    m->entries[m->count].old_h = old_h;
    m->entries[m->count].new_h = new_h;
    m->count++;
    return true;
}

/* Materialize a CONST table entry from a specific module */
static bool vm_materialize_const_rec(vm_state_t *vm, const napp_package_t *mod,
                                     uint32_t const_idx, uint32_t depth,
                                     np_value_t *out_val, np_status *err, mvp_proto_diag_t *proto_err) {
    if (depth > VM_GRAPH_MAX_DEPTH) { *err = NP_E_RESOURCE; return false; }
    const napp_const_t *c = &mod->consts[const_idx];
    switch (c->tag) {
        case NP_TAG_NULL:
        case NP_TAG_INT:
        case NP_TAG_DEC:
        case NP_TAG_BYTE:
        case NP_TAG_CHAR:
            *out_val = (np_value_t){ c->tag, 0u, 0u, 0u, c->bits };
            return true;
        case NP_TAG_TEXT: {
            const napp_str_t *s = &mod->strings[(uint32_t)c->bits];
            uint64_t th = 0ULL;
            if (!vm_alloc_text(vm, s->bytes, (uint64_t)s->length, &th)) {
                *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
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
            uint32_t sh = vm->shadow_h_cnt;
            uint64_t vh = 0ULL;
            rt_vector_t *vec = NULL;
            if (!vm_alloc_handle(vm, HOBJ_VECTOR, sizeof(rt_vector_t), &vh, (void **)&vec) ||
                !vm_shadow_push_h(vm, vh, HOBJ_VECTOR)) {
                vm->shadow_h_cnt = sh;
                *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
                return false;
            }
            np_value_t *items = (np_value_t *)vm_handle_suballoc(vm, vh, (size_t)c->list_len * sizeof(np_value_t));
            if (!items) {
                vm->shadow_h_cnt = sh;
                *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
                return false;
            }
            vec = (rt_vector_t *)vm_resolve_handle(vm, vh, HOBJ_VECTOR);
            vec->items = items;
            vec->length = 0u; /* only mark initialized elements during recursive materialization */
            for (uint32_t i = 0; i < c->list_len; i++) {
                np_value_t elem;
                if (!vm_materialize_const_rec(vm, mod, c->list_ids[i], depth + 1u, &elem, err, proto_err)) {
                    vm->shadow_h_cnt = sh;
                    return false;
                }
                vec = (rt_vector_t *)vm_resolve_handle(vm, vh, HOBJ_VECTOR);
                vec->items[i] = elem;
                vec->length = i + 1u;
            }
            vm->shadow_h_cnt = sh;
            *out_val = (np_value_t){ NP_TAG_LIST, 0u, 0u, 0u, vh };
            return true;
        }
        default:
            *err = NP_E_VERIFY;
            return false;
    }
}

/* Iterative cycle-safe borrow escape check across Values, Lists, Refs, Closures, and captured Envs (ABI §8.4) */
static bool vm_check_borrow_escape(const vm_state_t *vm, np_value_t root_val,
                                   np_status *err, mvp_proto_diag_t *proto_err) {
    *err = NP_OK;
    *proto_err = MVP_PROTO_NONE;

    uint32_t wcap = 32u, wcnt = 0u;
    np_value_t *work = (np_value_t *)malloc((size_t)wcap * sizeof(np_value_t));
    if (!work) { *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM; return false; }

    vm_hmap_t visited = { NULL, 0u, 0u };
    work[wcnt++] = root_val;

#define PUSH_WORK(val) do { \
    if (wcnt >= wcap) { \
        if (wcap >= VM_GRAPH_MAX_VISITED) { *err = NP_E_RESOURCE; goto fail; } \
        uint32_t _nc = wcap * 2u; \
        if (_nc > VM_GRAPH_MAX_VISITED) _nc = VM_GRAPH_MAX_VISITED; \
        np_value_t *_nw = (np_value_t *)realloc(work, (size_t)_nc * sizeof(np_value_t)); \
        if (!_nw) { *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM; goto fail; } \
        work = _nw; wcap = _nc; \
    } \
    work[wcnt++] = (val); \
} while (0)

    while (wcnt > 0u) {
        np_value_t v = work[--wcnt];
        if (v.tag == NP_TAG_LVALUE || v.tag == NP_TAG_ARG) {
            *err = NP_E_PERMISSION;
            goto fail;
        }
        if (v.tag == NP_TAG_RESULT && v.flags == 1u) {
            np_value_t inner = { (uint8_t)v.aux, 0u, 0u, 0u, v.bits };
            PUSH_WORK(inner);
            continue;
        }
        if (v.tag == NP_TAG_TEXT) {
            if (!vm_resolve_handle(vm, v.bits, HOBJ_TEXT)) { *err = NP_E_NULL; goto fail; }
            continue;
        }
        if (v.tag == NP_TAG_REF) {
            if (vm_hmap_lookup(&visited, v.bits, NULL)) continue;
            if (!vm_hmap_insert(&visited, v.bits, v.bits)) { *err = NP_E_RESOURCE; goto fail; }
            const rt_ref_t *r = (const rt_ref_t *)vm_resolve_handle(vm, v.bits, HOBJ_REF);
            if (!r) { *err = NP_E_NULL; goto fail; }
            if (r->borrow_frame_id != 0ULL) { *err = NP_E_PERMISSION; goto fail; }
            const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(vm, r->entity, HOBJ_ENTITY);
            const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(vm, r->route, HOBJ_PATH);
            if (!ent || !path) { *err = NP_E_NULL; goto fail; }
            if (ent->closure != 0ULL) {
                PUSH_WORK(((np_value_t){ NP_TAG_KOMUT, 0u, 0u, 0u, ent->closure }));
            }
        } else if ((v.tag == NP_TAG_LIST || v.tag == NP_TAG_RESULT) && v.bits != 0ULL) {
            if (vm_hmap_lookup(&visited, v.bits, NULL)) continue;
            if (!vm_hmap_insert(&visited, v.bits, v.bits)) { *err = NP_E_RESOURCE; goto fail; }
            const rt_vector_t *vec = (const rt_vector_t *)vm_resolve_handle(vm, v.bits, HOBJ_VECTOR);
            if (!vec) { *err = NP_E_NULL; goto fail; }
            for (uint32_t i = 0; i < vec->length; i++) {
                PUSH_WORK(vec->items[i]);
            }
        } else if (v.tag == NP_TAG_KOMUT) {
            if (vm_hmap_lookup(&visited, v.bits, NULL)) continue;
            if (!vm_hmap_insert(&visited, v.bits, v.bits)) { *err = NP_E_RESOURCE; goto fail; }
            const rt_closure_t *cl = (const rt_closure_t *)vm_resolve_handle(vm, v.bits, HOBJ_CLOSURE);
            if (!cl) { *err = NP_E_NULL; goto fail; }
            if (cl->owner_ref != 0ULL) {
                PUSH_WORK(((np_value_t){ NP_TAG_REF, 0u, 0u, 0u, cl->owner_ref }));
            }
            /* Scan captured lexical env chain for any escaped borrowed Ref */
            uint64_t eh = cl->lexical_env;
            uint32_t env_hops = 0u;
            while (eh != 0ULL) {
                if (++env_hops > VM_GRAPH_MAX_DEPTH) { *err = NP_E_RESOURCE; goto fail; }
                if (vm_hmap_lookup(&visited, eh, NULL)) break;
                if (!vm_hmap_insert(&visited, eh, eh)) { *err = NP_E_RESOURCE; goto fail; }
                const rt_env_t *e = (const rt_env_t *)vm_resolve_handle(vm, eh, HOBJ_ENV);
                if (!e) { *err = NP_E_NULL; goto fail; }
                for (uint32_t i = 0; i < e->slot_count; i++) {
                    if (e->init_bitmap && e->init_bitmap[i]) {
                        PUSH_WORK(e->bound_refs[i]);
                    }
                }
                eh = e->parent_env;
            }
        }
    }
#undef PUSH_WORK

    vm_hmap_free(&visited);
    free(work);
    return true;

fail:
    vm_hmap_free(&visited);
    free(work);
    return false;
}

/* Check captured lexical_env chain for any borrowed Refs at closure creation */
static bool vm_check_env_no_borrows(const vm_state_t *vm, uint64_t env_h,
                                    np_status *err, mvp_proto_diag_t *proto_err) {
    uint32_t hops = 0u;
    while (env_h != 0ULL) {
        if (++hops > VM_GRAPH_MAX_DEPTH) { *err = NP_E_RESOURCE; return false; }
        const rt_env_t *e = (const rt_env_t *)vm_resolve_handle(vm, env_h, HOBJ_ENV);
        if (!e) { *err = NP_E_NULL; return false; }
        for (uint32_t i = 0; i < e->slot_count; i++) {
            if (e->init_bitmap && e->init_bitmap[i]) {
                if (!vm_check_borrow_escape(vm, e->bound_refs[i], err, proto_err)) return false;
            }
        }
        env_h = e->parent_env;
    }
    return true;
}

/* Cycle-safe EMIT projection: rejects borrowed Refs/Lvalues/captured borrows, attenuates permanent Refs to ACCESS|READ */
static bool vm_project_emit_rec(vm_state_t *vm, np_value_t v, vm_hmap_t *map, uint32_t depth,
                                np_value_t *out_v, np_status *err, mvp_proto_diag_t *proto_err) {
    if (depth > VM_GRAPH_MAX_DEPTH) { *err = NP_E_RESOURCE; return false; }
    if (v.tag == NP_TAG_LVALUE || v.tag == NP_TAG_ARG) { *err = NP_E_PERMISSION; return false; }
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
        if (ent->closure != 0ULL) {
            const rt_closure_t *cl = (const rt_closure_t *)vm_resolve_handle(vm, ent->closure, HOBJ_CLOSURE);
            if (!cl) { *err = NP_E_NULL; return false; }
            if (!vm_check_env_no_borrows(vm, cl->lexical_env, err, proto_err)) return false;
        }

        uint32_t eff = vm_path_live_mask(vm, path) & r->ceiling & ent->ceiling;
        uint32_t att = eff & (NP_ROLE_ACCESS | NP_ROLE_READ);

        uint32_t sh = vm->shadow_h_cnt;
        if (!vm_shadow_push_h(vm, v.bits, HOBJ_REF)) { *err = NP_E_RESOURCE; return false; }

        uint64_t new_path_h = 0ULL, new_ref_h = 0ULL;
        rt_path_t *npath = NULL;
        rt_ref_t *nref = NULL;
        if (!vm_alloc_handle(vm, HOBJ_PATH, sizeof(rt_path_t), &new_path_h, (void **)&npath) ||
            !vm_shadow_push_h(vm, new_path_h, HOBJ_PATH) ||
            !vm_alloc_handle(vm, HOBJ_REF, sizeof(rt_ref_t), &new_ref_h, (void **)&nref)) {
            vm->shadow_h_cnt = sh;
            *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
            return false;
        }
        r = (const rt_ref_t *)vm_resolve_handle(vm, v.bits, HOBJ_REF);
        path = (const rt_path_t *)vm_resolve_handle(vm, r->route, HOBJ_PATH);
        npath->parent_route = path->parent_route;
        npath->root_anchor = path->root_anchor;
        npath->symbol = path->symbol;
        npath->approved_mask = att;
        npath->cap_mod_idx = path->cap_mod_idx;
        npath->cap_policy_idx = path->cap_policy_idx;
        npath->cap_epoch = path->cap_epoch;
        npath->is_creator_owner = false;
        nref->entity = r->entity;
        nref->route = new_path_h;
        nref->borrow_frame_id = 0ULL;
        nref->ceiling = att;
        nref->policy_id = r->policy_id;
        vm->shadow_h_cnt = sh;

        if (!vm_hmap_insert(map, v.bits, new_ref_h)) {
            *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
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

        uint32_t sh = vm->shadow_h_cnt;
        if (!vm_shadow_push_h(vm, v.bits, HOBJ_VECTOR)) { *err = NP_E_RESOURCE; return false; }

        uint64_t new_vec_h = 0ULL;
        rt_vector_t *dst = NULL;
        if (!vm_alloc_handle(vm, HOBJ_VECTOR, sizeof(rt_vector_t), &new_vec_h, (void **)&dst) ||
            !vm_shadow_push_h(vm, new_vec_h, HOBJ_VECTOR)) {
            vm->shadow_h_cnt = sh;
            *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
            return false;
        }
        dst->length = 0u;
        if (len > 0u) {
            np_value_t *items = (np_value_t *)vm_handle_suballoc(vm, new_vec_h, (size_t)len * sizeof(np_value_t));
            if (!items) {
                vm->shadow_h_cnt = sh;
                *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
                return false;
            }
            dst = (rt_vector_t *)vm_resolve_handle(vm, new_vec_h, HOBJ_VECTOR);
            dst->items = items;
        }
        if (!vm_hmap_insert(map, v.bits, new_vec_h)) {
            vm->shadow_h_cnt = sh;
            *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
            return false;
        }
        for (uint32_t i = 0; i < len; i++) {
            src = (const rt_vector_t *)vm_resolve_handle(vm, v.bits, HOBJ_VECTOR);
            np_value_t elem_proj;
            if (!vm_project_emit_rec(vm, src->items[i], map, depth + 1u, &elem_proj, err, proto_err)) {
                vm->shadow_h_cnt = sh;
                return false;
            }
            dst = (rt_vector_t *)vm_resolve_handle(vm, new_vec_h, HOBJ_VECTOR);
            dst->items[i] = elem_proj;
            dst->length = i + 1u;
        }
        vm->shadow_h_cnt = sh;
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
        if (!vm_check_env_no_borrows(vm, cl->lexical_env, err, proto_err)) return false;
        if (cl->owner_ref != 0ULL) {
            uint32_t sh = vm->shadow_h_cnt;
            if (!vm_shadow_push_h(vm, v.bits, HOBJ_CLOSURE)) { *err = NP_E_RESOURCE; return false; }
            np_value_t oref_in = { NP_TAG_REF, 0u, 0u, 0u, cl->owner_ref };
            np_value_t oref_out;
            if (!vm_project_emit_rec(vm, oref_in, map, depth + 1u, &oref_out, err, proto_err)) {
                vm->shadow_h_cnt = sh;
                return false;
            }
            if (!vm_shadow_push_h(vm, oref_out.bits, HOBJ_REF)) { vm->shadow_h_cnt = sh; *err = NP_E_RESOURCE; return false; }
            uint64_t ncl_h = 0ULL;
            rt_closure_t *ncl = NULL;
            if (!vm_alloc_handle(vm, HOBJ_CLOSURE, sizeof(rt_closure_t), &ncl_h, (void **)&ncl)) {
                vm->shadow_h_cnt = sh;
                *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
                return false;
            }
            cl = (const rt_closure_t *)vm_resolve_handle(vm, v.bits, HOBJ_CLOSURE);
            *ncl = *cl;
            ncl->owner_ref = oref_out.bits;
            vm->shadow_h_cnt = sh;
            if (!vm_hmap_insert(map, v.bits, ncl_h)) {
                *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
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
    np_value_t top = v;
    if (v.tag == NP_TAG_RESULT) {
        if (v.flags == 1u) {
            top = (np_value_t){ (uint8_t)v.aux, 0u, 0u, 0u, v.bits };
        } else {
            top = (np_value_t){ NP_TAG_LIST, 0u, 0u, 0u, v.bits };
        }
    }
    uint32_t sv = vm->shadow_v_cnt;
    if (!vm_shadow_push_v(vm, top)) { *err = NP_E_RESOURCE; return false; }
    vm_hmap_t map = { NULL, 0u, 0u };
    bool ok = vm_project_emit_rec(vm, top, &map, 0u, out_contrib, err, proto_err);
    vm_hmap_free(&map);
    vm->shadow_v_cnt = sv;
    return ok;
}

/* ---------------- Structural Recursive Equality (ABI §3) ---------------- */

static np_value_t normalize_result_for_eq(np_value_t v) {
    if (v.tag == NP_TAG_RESULT) {
        if (v.flags == 1u) return (np_value_t){ (uint8_t)v.aux, 0u, 0u, 0u, v.bits };
        return (np_value_t){ NP_TAG_LIST, 0u, 0u, 0u, v.bits };
    }
    return v;
}

static bool vm_values_equal_rec(const vm_state_t *vm, np_value_t a, np_value_t b,
                                bool in_list, uint32_t depth,
                                bool *out_eq, np_status *err) {
    if (depth > VM_GRAPH_MAX_DEPTH) { *err = NP_E_RESOURCE; return false; }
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
    if (a.tag != b.tag) { *out_eq = false; return true; }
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
            *out_eq = (da == db);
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
                if (!vm_values_equal_rec(vm, va->items[i], vb->items[i], true, depth + 1u, &elem_eq, err)) return false;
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
        if (idx == 0ULL) { *err = NP_E_INDEX; *out_err_pc = cpc; return false; }
        if (container.tag == NP_TAG_NULL) { *err = NP_E_NULL; *out_err_pc = cpc; return false; }
        if (container.tag == NP_TAG_LIST) {
            if (container.bits == 0ULL) { *err = NP_E_INDEX; *out_err_pc = cpc; return false; }
            const rt_vector_t *vec = (const rt_vector_t *)vm_resolve_handle(vm, container.bits, HOBJ_VECTOR);
            if (!vec) { *err = NP_E_NULL; *out_err_pc = cpc; return false; }
            if (idx > (uint64_t)vec->length) { *err = NP_E_INDEX; *out_err_pc = cpc; return false; }
            container = vec->items[idx - 1ULL];
        } else if (container.tag == NP_TAG_RESULT) {
            if (container.flags == 1u) {
                if (idx != 1ULL) { *err = NP_E_INDEX; *out_err_pc = cpc; return false; }
                container = (np_value_t){ (uint8_t)container.aux, 0u, 0u, 0u, container.bits };
            } else if (container.bits == 0ULL) {
                *err = NP_E_INDEX; *out_err_pc = cpc; return false;
            } else {
                const rt_vector_t *vec = (const rt_vector_t *)vm_resolve_handle(vm, container.bits, HOBJ_VECTOR);
                if (!vec) { *err = NP_E_NULL; *out_err_pc = cpc; return false; }
                if (idx > (uint64_t)vec->length) { *err = NP_E_INDEX; *out_err_pc = cpc; return false; }
                container = vec->items[idx - 1ULL];
            }
        } else {
            *err = NP_E_TYPE; *out_err_pc = cpc; return false;
        }
    }
    *out_elem = container;
    return true;
}

static bool vm_resolve_row_lvalue(const vm_state_t *vm, np_value_t lval, uint32_t required_roles,
                                  uint32_t fallback_pc,
                                  const rt_lvalue_t **out_lv, const rt_ref_t **out_ref,
                                  rt_entity_t **out_ent, uint32_t *out_eff, np_value_t *out_elem,
                                  uint32_t *out_err_pc, np_status *err) {
    *out_err_pc = fallback_pc;
    if (lval.tag != NP_TAG_LVALUE) { *err = NP_E_TYPE; return false; }
    const rt_lvalue_t *lv = (const rt_lvalue_t *)vm_resolve_handle(vm, lval.bits, HOBJ_LVALUE);
    if (!lv) { *err = NP_E_NULL; return false; }
    if (lv->kind != 2u || lv->depth == 0u || !lv->coords) { *err = NP_E_TYPE; return false; }

    *out_err_pc = lv->role_pc;
    if (!vm_is_frame_active(vm, lv->borrow_frame_id)) { *err = NP_E_PERMISSION; return false; }
    if (lv->borrow_env_h != 0ULL && !vm_resolve_handle(vm, lv->borrow_env_h, HOBJ_ENV)) {
        *err = NP_E_PERMISSION;
        return false;
    }
    const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(vm, lv->owner, HOBJ_REF);
    if (!ref) { *err = NP_E_NULL; return false; }
    if (!vm_is_frame_active(vm, ref->borrow_frame_id)) { *err = NP_E_PERMISSION; return false; }
    if (ref->route != lv->route) { *err = NP_E_NULL; return false; }
    rt_entity_t *ent = (rt_entity_t *)vm_resolve_handle(vm, ref->entity, HOBJ_ENTITY);
    const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(vm, lv->route, HOBJ_PATH);
    if (!ent || !path) { *err = NP_E_NULL; return false; }

    uint32_t eff = vm_path_live_mask(vm, path) & ref->ceiling & ent->ceiling;
    uint32_t need = NP_ROLE_ACCESS | NP_ROLE_ROW | required_roles;
    if ((eff & need) != need) { *err = NP_E_PERMISSION; return false; }

    np_value_t elem;
    if (!vm_traverse_coords(vm, ent->payload, lv->coords, lv->depth, &elem, out_err_pc, err)) {
        return false;
    }
    *out_lv = lv;
    *out_ref = ref;
    *out_ent = ent;
    if (out_eff) *out_eff = eff;
    *out_elem = elem;
    return true;
}

static bool vm_cow_set_coord(vm_state_t *vm, np_value_t container,
                             const rt_row_coord_t *coords, uint32_t idx_pos, uint32_t depth,
                             np_value_t new_leaf, np_value_t *out_new,
                             np_status *err, mvp_proto_diag_t *proto_err) {
    if (idx_pos >= depth) { *out_new = new_leaf; return true; }
    if (idx_pos >= VM_GRAPH_MAX_DEPTH) { *err = NP_E_RESOURCE; return false; }

    uint64_t one_based = coords[idx_pos].one_based;
    if (container.tag == NP_TAG_RESULT && container.flags == 1u) {
        np_value_t cur_child = { (uint8_t)container.aux, 0u, 0u, 0u, container.bits };
        np_value_t updated_child;
        if (!vm_cow_set_coord(vm, cur_child, coords, idx_pos + 1u, depth, new_leaf,
                              &updated_child, err, proto_err)) return false;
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

    uint32_t sh = vm->shadow_h_cnt;
    uint32_t sv = vm->shadow_v_cnt;
    if (!vm_shadow_push_h(vm, container.bits, HOBJ_VECTOR) ||
        !vm_shadow_push_v(vm, new_leaf)) {
        vm->shadow_h_cnt = sh; vm->shadow_v_cnt = sv;
        *err = NP_E_RESOURCE; return false;
    }

    np_value_t updated_child;
    if (!vm_cow_set_coord(vm, cur_child, coords, idx_pos + 1u, depth, new_leaf,
                          &updated_child, err, proto_err)) {
        vm->shadow_h_cnt = sh; vm->shadow_v_cnt = sv;
        return false;
    }
    if (!vm_shadow_push_v(vm, updated_child)) {
        vm->shadow_h_cnt = sh; vm->shadow_v_cnt = sv;
        *err = NP_E_RESOURCE; return false;
    }

    uint64_t new_vh = 0ULL;
    rt_vector_t *new_vec = NULL;
    if (!vm_alloc_handle(vm, HOBJ_VECTOR, sizeof(rt_vector_t), &new_vh, (void **)&new_vec) ||
        !vm_shadow_push_h(vm, new_vh, HOBJ_VECTOR)) {
        vm->shadow_h_cnt = sh; vm->shadow_v_cnt = sv;
        *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
        return false;
    }
    np_value_t *items = (np_value_t *)vm_handle_suballoc(vm, new_vh, (size_t)len * sizeof(np_value_t));
    if (!items) {
        vm->shadow_h_cnt = sh; vm->shadow_v_cnt = sv;
        *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
        return false;
    }
    old_vec = (const rt_vector_t *)vm_resolve_handle(vm, container.bits, HOBJ_VECTOR);
    new_vec = (rt_vector_t *)vm_resolve_handle(vm, new_vh, HOBJ_VECTOR);
    memcpy(items, old_vec->items, (size_t)len * sizeof(np_value_t));
    items[pos] = updated_child;
    new_vec->items = items;
    new_vec->length = len;
    vm->shadow_h_cnt = sh;
    vm->shadow_v_cnt = sv;
    *out_new = (np_value_t){ container.tag, 0u, 0u, 0u, new_vh };
    return true;
}

/* ---------------- Unified Call Parameter Binding (ABI §8.1, §8.3, §8.4) ---------------- */

static bool vm_bind_call_arg(vm_state_t *vm, const napp_package_t *callee_mod,
                             uint32_t param_idx, np_value_t arg_val, uint32_t arg_origin,
                             uint64_t callee_frame_id, uint64_t callee_env_h,
                             uint32_t caller_mod_idx,
                             rt_param_sidecar_t *out_sidecar,
                             uint32_t *out_err_pc, np_status *err, mvp_proto_diag_t *proto_err) {
    *out_err_pc = arg_origin;
    *err = NP_OK;
    *proto_err = MVP_PROTO_NONE;

    if (arg_val.tag != NP_TAG_ARG) { *err = NP_E_TYPE; return false; }
    const rt_arg_t *arg = (const rt_arg_t *)vm_resolve_handle(vm, arg_val.bits, HOBJ_ARG);
    if (!arg) { *err = NP_E_NULL; return false; }

    *out_err_pc = arg->origin_pc;
    np_value_t operand = arg->operand;
    uint32_t req_mask = arg->requested_mask;
    uint32_t orig_pc = arg->origin_pc;

    const napp_param_t *p = &callee_mod->params[param_idx];
    const napp_type_t *pt = &callee_mod->types[p->type_idx];

    if (p->mode == NP_MODE_VALUE) {
        if (operand.tag != (uint8_t)pt->kind) { *err = NP_E_TYPE; return false; }
        uint32_t eff_b = req_mask & (NP_ROLE_READ | NP_ROLE_CONFIGURE);
        if ((eff_b & p->required_roles) != p->required_roles) { *err = NP_E_PERMISSION; return false; }
        out_sidecar->value = operand;
        out_sidecar->effective_mask = eff_b;
        out_sidecar->param_idx = param_idx;
        out_sidecar->mode = NP_MODE_VALUE;
        out_sidecar->origin_module = caller_mod_idx;
        out_sidecar->origin_pc = orig_pc;
        return true;
    }

    if (p->mode == NP_MODE_REF) {
        if (operand.tag != NP_TAG_REF) { *err = NP_E_TYPE; return false; }
        const rt_ref_t *sref = (const rt_ref_t *)vm_resolve_handle(vm, operand.bits, HOBJ_REF);
        if (!sref) { *err = NP_E_NULL; return false; }
        if (!vm_is_frame_active(vm, sref->borrow_frame_id)) { *err = NP_E_PERMISSION; return false; }
        const rt_entity_t *sent = (const rt_entity_t *)vm_resolve_handle(vm, sref->entity, HOBJ_ENTITY);
        const rt_path_t *spath = (const rt_path_t *)vm_resolve_handle(vm, sref->route, HOBJ_PATH);
        if (!sent || !spath) { *err = NP_E_NULL; return false; }

        if (pt->kind == NP_TAG_KOMUT) {
            if (sent->closure == 0ULL) { *err = NP_E_TYPE; return false; }
        } else if (pt->kind == 9u) {
            const napp_package_t *ent_mod = vm->linked->modules[sent->nominal_mod];
            if (!napp_types_equal_cross(callee_mod, p->type_idx, ent_mod, sent->nominal_type)) {
                *err = NP_E_TYPE;
                return false;
            }
        } else {
            *err = NP_E_TYPE;
            return false;
        }

        uint32_t live_eff = vm_path_live_mask(vm, spath) & sref->ceiling & sent->ceiling;
        uint32_t eff_b = req_mask & live_eff;
        if ((live_eff & NP_ROLE_ACCESS) == 0u || (eff_b & p->required_roles) != p->required_roles) {
            *err = NP_E_PERMISSION;
            return false;
        }
        /* Create frame-scoped borrowed Ref copy */
        uint64_t ent_h = sref->entity;
        uint64_t route_h = sref->route;
        uint32_t pol_id = sref->policy_id;
        uint32_t sh = vm->shadow_h_cnt;
        if (!vm_shadow_push_h(vm, operand.bits, HOBJ_REF)) { *err = NP_E_RESOURCE; return false; }
        uint64_t bref_h = 0ULL;
        rt_ref_t *bref = NULL;
        if (!vm_alloc_handle(vm, HOBJ_REF, sizeof(rt_ref_t), &bref_h, (void **)&bref)) {
            vm->shadow_h_cnt = sh;
            *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
            return false;
        }
        bref->entity = ent_h;
        bref->route = route_h;
        bref->borrow_frame_id = callee_frame_id;
        bref->ceiling = eff_b | NP_ROLE_ACCESS;
        bref->policy_id = pol_id;
        vm->shadow_h_cnt = sh;

        out_sidecar->value = (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, bref_h };
        out_sidecar->effective_mask = eff_b;
        out_sidecar->param_idx = param_idx;
        out_sidecar->mode = NP_MODE_REF;
        out_sidecar->origin_module = caller_mod_idx;
        out_sidecar->origin_pc = orig_pc;
        return true;
    }

    if (p->mode == NP_MODE_ROW) {
        const rt_lvalue_t *slv = NULL;
        const rt_ref_t *sref = NULL;
        rt_entity_t *sent = NULL;
        uint32_t owner_eff = 0u;
        np_value_t elem;
        if (!vm_resolve_row_lvalue(vm, operand, 0u, orig_pc, &slv, &sref, &sent, &owner_eff,
                                   &elem, out_err_pc, err)) {
            return false;
        }
        uint32_t eff_b = req_mask & owner_eff;
        if ((eff_b & p->required_roles) != p->required_roles) {
            *out_err_pc = slv->role_pc;
            *err = NP_E_PERMISSION;
            return false;
        }
        /* Check selected element shape/type per ABI §8.1 */
        if (elem.tag == NP_TAG_NULL) {
            *out_err_pc = slv->coords[slv->depth - 1u].source_pc;
            *err = NP_E_NULL;
            return false;
        }
        if (pt->kind == 9u) {
            if (elem.tag != NP_TAG_REF) { *out_err_pc = slv->coords[slv->depth - 1u].source_pc; *err = NP_E_TYPE; return false; }
            const rt_ref_t *er = (const rt_ref_t *)vm_resolve_handle(vm, elem.bits, HOBJ_REF);
            const rt_entity_t *ee = er ? (const rt_entity_t *)vm_resolve_handle(vm, er->entity, HOBJ_ENTITY) : NULL;
            if (!er || !ee) { *err = NP_E_NULL; return false; }
            if (!napp_types_equal_cross(callee_mod, p->type_idx, vm->linked->modules[ee->nominal_mod], ee->nominal_type)) {
                *out_err_pc = slv->coords[slv->depth - 1u].source_pc;
                *err = NP_E_TYPE;
                return false;
            }
        } else if (elem.tag != (uint8_t)pt->kind) {
            *out_err_pc = slv->coords[slv->depth - 1u].source_pc;
            *err = NP_E_TYPE;
            return false;
        }

        /* Allocate borrowed Lrow copy with callee borrow lifetime & narrowed owner Ref */
        uint32_t sh = vm->shadow_h_cnt;
        if (!vm_shadow_push_h(vm, operand.bits, HOBJ_LVALUE)) { *err = NP_E_RESOURCE; return false; }

        uint64_t owner_ent_h = sref->entity;
        uint64_t owner_route_h = sref->route;
        uint32_t owner_pol = sref->policy_id;
        uint16_t depth = slv->depth;
        uint32_t src_mod = slv->source_module;
        uint32_t role_pc = slv->role_pc;

        uint64_t bref_h = 0ULL, blv_h = 0ULL;
        rt_ref_t *bref = NULL;
        rt_lvalue_t *blv = NULL;
        if (!vm_alloc_handle(vm, HOBJ_REF, sizeof(rt_ref_t), &bref_h, (void **)&bref) ||
            !vm_shadow_push_h(vm, bref_h, HOBJ_REF) ||
            !vm_alloc_handle(vm, HOBJ_LVALUE, sizeof(rt_lvalue_t), &blv_h, (void **)&blv) ||
            !vm_shadow_push_h(vm, blv_h, HOBJ_LVALUE)) {
            vm->shadow_h_cnt = sh;
            *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
            return false;
        }
        bref->entity = owner_ent_h;
        bref->route = owner_route_h;
        bref->borrow_frame_id = callee_frame_id;
        bref->ceiling = eff_b | NP_ROLE_ACCESS;
        bref->policy_id = owner_pol;

        rt_row_coord_t *ncoords = (rt_row_coord_t *)vm_handle_suballoc(
            vm, blv_h, (size_t)depth * sizeof(rt_row_coord_t));
        if (!ncoords) {
            vm->shadow_h_cnt = sh;
            *err = NP_E_RESOURCE; *proto_err = MVP_PROTO_OOM;
            return false;
        }
        slv = (const rt_lvalue_t *)vm_resolve_handle(vm, operand.bits, HOBJ_LVALUE);
        blv = (rt_lvalue_t *)vm_resolve_handle(vm, blv_h, HOBJ_LVALUE);
        memcpy(ncoords, slv->coords, (size_t)depth * sizeof(rt_row_coord_t));
        blv->owner = bref_h;
        blv->route = owner_route_h;
        blv->index = 0u;
        blv->kind = 2u;
        blv->depth = depth;
        blv->source_module = src_mod;
        blv->role_pc = role_pc;
        blv->borrow_frame_id = callee_frame_id;
        blv->borrow_env_h = callee_env_h;
        blv->coords = ncoords;
        vm->shadow_h_cnt = sh;

        out_sidecar->value = (np_value_t){ NP_TAG_LVALUE, 0u, 0u, 0u, blv_h };
        out_sidecar->effective_mask = eff_b;
        out_sidecar->param_idx = param_idx;
        out_sidecar->mode = NP_MODE_ROW;
        out_sidecar->origin_module = caller_mod_idx;
        out_sidecar->origin_pc = orig_pc;
        return true;
    }

    *err = NP_E_TYPE;
    return false;
}

/* ---------------- Host Policy Capabilities & Native NPM2 Resolver (Default DENY) ---------------- */

static bool vm_str_matches_cstr(const napp_str_t *s, const char *cstr) {
    if (!cstr) return false;
    size_t clen = strlen(cstr);
    if ((size_t)s->length != clen) return false;
    return clen == 0u || memcmp(s->bytes, cstr, clen) == 0;
}

static bool vm_init_host_policies_and_natives(vm_state_t *vm, const napp_vm_opts_t *opts, mvp_diag_t *diag) {
    const napp_linked_t *linked = vm->linked;
    const napp_host_policy_grant_t *grants = opts ? opts->policy_grants : NULL;
    uint32_t grant_count = opts ? opts->policy_grant_count : 0u;
    const napp_native_registry_t *nreg = opts ? opts->native_registry : NULL;

    vm->policy_caps = (rt_policy_cap_t **)calloc(linked->module_count, sizeof(rt_policy_cap_t *));
    vm->native_imports = (rt_native_import_t **)calloc(linked->module_count, sizeof(rt_native_import_t *));
    if (!vm->policy_caps || !vm->native_imports) {
        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0u, 0u, "Host OOM allocating capability/native tables");
        return false;
    }

    for (uint32_t mi = 0; mi < linked->module_count; mi++) {
        const napp_package_t *m = linked->modules[mi];

        /* 1. Validate & capture capability epoch for every POLICY_REQUEST (default DENY) */
        if (m->policy_count > 0u) {
            vm->policy_caps[mi] = (rt_policy_cap_t *)calloc(m->policy_count, sizeof(rt_policy_cap_t));
            if (!vm->policy_caps[mi]) {
                vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0u, 0u, "Host OOM allocating policy_caps");
                return false;
            }
            for (uint32_t pi = 0; pi < m->policy_count; pi++) {
                const napp_policy_req_t *pr = &m->policies[pi];
                const napp_str_t *root_s = &m->strings[pr->host_root_str];
                const napp_str_t *path_s = &m->strings[pr->path_str];
                bool allowed = false;
                uint32_t eff_mask = 0u;
                const uint64_t *ep_ptr = NULL;
                for (uint32_t gi = 0; gi < grant_count; gi++) {
                    bool path_match = grants[gi].path &&
                                      (strcmp(grants[gi].path, "*") == 0 || vm_str_matches_cstr(path_s, grants[gi].path));
                    if (vm_str_matches_cstr(root_s, grants[gi].host_root) && path_match) {
                        if ((grants[gi].granted_mask & pr->requested_mask) == pr->requested_mask) {
                            allowed = true;
                            eff_mask = grants[gi].granted_mask & pr->requested_mask;
                            ep_ptr = grants[gi].live_epoch_ptr;
                            break;
                        }
                    }
                }
                if (!allowed) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, 0u, 0u,
                               "POLICY_REQUEST denied by default-DENY host policy gate");
                    return false;
                }
                vm->policy_caps[mi][pi].effective_mask = eff_mask;
                vm->policy_caps[mi][pi].live_epoch_ptr = ep_ptr;
                vm->policy_caps[mi][pi].expected_epoch = ep_ptr ? *ep_ptr : 0ULL;
                vm->policy_caps[mi][pi].host_ref_h = 0ULL;
            }
        }

        /* 2. Validate & bind every native NPM2 IMPORT (provider_kind == 2, default DENY) */
        if (m->import_count > 0u) {
            vm->native_imports[mi] = (rt_native_import_t *)calloc(m->import_count, sizeof(rt_native_import_t));
            if (!vm->native_imports[mi]) {
                vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0u, 0u, "Host OOM allocating native_imports");
                return false;
            }
            for (uint32_t ii = 0; ii < m->import_count; ii++) {
                const napp_import_t *im = &m->imports[ii];
                if (im->provider_kind != 2u) continue;
                const napp_str_t *pstr = &m->strings[im->provider_name_str];
                const napp_str_t *sstr = &m->strings[im->symbol_str];
                const napp_native_provider_t *prov = nreg ? napp_native_registry_find(nreg, pstr->bytes, pstr->length) : NULL;
                if (!prov) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, 0u, 0u,
                               "Native NPM2 provider not in host allowlist (default DENY)");
                    return false;
                }
                if (prov->live_epoch_ptr && *prov->live_epoch_ptr != prov->expected_epoch) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, 0u, 0u,
                               "Native provider capability epoch revoked");
                    return false;
                }
                uint32_t sym_idx = 0u;
                if (!napp_native_provider_find_symbol(prov, sstr->bytes, sstr->length, &sym_idx)) {
                    vm_set_err(diag, NP_E_LINK, MVP_PROTO_NONE, 0u, 0u,
                               "Native NPM2 symbol not exported by allowlisted provider");
                    return false;
                }
                if (!napp_sig_matches_npm2(m, im->sig_idx, &prov->manifest.symbols[sym_idx])) {
                    vm_set_err(diag, NP_E_LINK, MVP_PROTO_NONE, 0u, 0u,
                               "Native NPM2 structural signature/nominal type mismatch");
                    return false;
                }
                vm->native_imports[mi][ii].prov = prov;
                vm->native_imports[mi][ii].sym_idx = sym_idx;
            }
        }
    }
    return true;
}

/* ---------------- ABI 1.1 §6 Transactional Native API (np_api_v1) ---------------- */

static bool native_valid_utf8_allow_empty(const uint8_t *s, uint64_t len) {
    uint64_t i = 0ULL;
    while (i < len) {
        uint8_t c = s[i];
        if (c <= 0x7Fu) {
            i++;
        } else if ((c & 0xE0u) == 0xC0u) {
            if (i + 1ULL >= len || (s[i + 1ULL] & 0xC0u) != 0x80u) return false;
            uint32_t cp = ((uint32_t)(c & 0x1Fu) << 6) | (uint32_t)(s[i + 1ULL] & 0x3Fu);
            if (cp < 0x80u) return false;
            i += 2ULL;
        } else if ((c & 0xF0u) == 0xE0u) {
            if (i + 2ULL >= len || (s[i + 1ULL] & 0xC0u) != 0x80u || (s[i + 2ULL] & 0xC0u) != 0x80u) return false;
            uint32_t cp = ((uint32_t)(c & 0x0Fu) << 12) | ((uint32_t)(s[i + 1ULL] & 0x3Fu) << 6) | (uint32_t)(s[i + 2ULL] & 0x3Fu);
            if (cp < 0x800u || (cp >= 0xD800u && cp <= 0xDFFFu)) return false;
            i += 3ULL;
        } else if ((c & 0xF8u) == 0xF0u) {
            if (i + 3ULL >= len || (s[i + 1ULL] & 0xC0u) != 0x80u || (s[i + 2ULL] & 0xC0u) != 0x80u || (s[i + 3ULL] & 0xC0u) != 0x80u) return false;
            uint32_t cp = ((uint32_t)(c & 0x07u) << 18) | ((uint32_t)(s[i + 1ULL] & 0x3Fu) << 12) |
                          ((uint32_t)(s[i + 2ULL] & 0x3Fu) << 6) | (uint32_t)(s[i + 3ULL] & 0x3Fu);
            if (cp < 0x10000u || cp > 0x10FFFFu) return false;
            i += 4ULL;
        } else {
            return false;
        }
    }
    return true;
}

static np_status native_latch_err(struct np_context *ctx, np_status st, mvp_proto_diag_t proto, const char *msg) {
    if (st == NP_OK) st = NP_E_NATIVE;
    if (ctx && ctx->latched_status == NP_OK) {
        ctx->latched_status = st;
        ctx->latched_proto = proto;
        if (msg) snprintf(ctx->fail_msg, sizeof(ctx->fail_msg), "%s", msg);
    }
    return ctx ? ctx->latched_status : st;
}

static np_status native_guard(struct np_context *ctx) {
    if (!ctx || !ctx->active || !ctx->vm) return NP_E_PERMISSION;
    if (!np_thread_equal(np_thread_self(), ctx->owner_thread)) {
        return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE,
                                "Cross-thread native API callback use denied");
    }
    if (ctx->latched_status != NP_OK) return ctx->latched_status;
    return NP_OK;
}

static bool native_push_token(struct np_context *ctx, np_value_t val, uint32_t eff_mask, bool is_row, np_token *out_tok) {
    if (ctx->tok_count >= ctx->tok_cap) {
        uint32_t ncap = (ctx->tok_cap == 0u) ? 16u : ctx->tok_cap * 2u;
        if (ncap < ctx->tok_cap || ncap > 65536u) return false;
        rt_native_tok_t *nt = (rt_native_tok_t *)calloc(ncap, sizeof(rt_native_tok_t));
        if (!nt) return false;
        if (ctx->tokens && ctx->tok_count > 0u) {
            memcpy(nt, ctx->tokens, (size_t)ctx->tok_count * sizeof(rt_native_tok_t));
        }
        free(ctx->tokens);
        ctx->tokens = nt;
        ctx->tok_cap = ncap;
    }
    uint32_t idx = ctx->tok_count++;
    ctx->tokens[idx].val = val;
    ctx->tokens[idx].eff_mask = eff_mask;
    ctx->tokens[idx].is_row = is_row;
    *out_tok = (ctx->inv_salt << 32) | (uint64_t)(idx + 1u);
    return true;
}

static const rt_native_tok_t *native_lookup_token(struct np_context *ctx, np_token tok) {
    if (tok == 0ULL) return NULL;
    if ((tok >> 32) != ctx->inv_salt) return NULL;
    uint32_t id1 = (uint32_t)(tok & 0xFFFFFFFFULL);
    if (id1 == 0u || id1 > ctx->tok_count) return NULL;
    return &ctx->tokens[id1 - 1u];
}

static bool native_journal_push(struct np_context *ctx, rt_native_jop_t op, uint64_t ent_h, np_value_t val) {
    if (ctx->j_count >= ctx->j_cap) {
        uint32_t ncap = (ctx->j_cap == 0u) ? 16u : ctx->j_cap * 2u;
        if (ncap < ctx->j_cap || ncap > 65536u) return false;
        rt_native_jentry_t *nj = (rt_native_jentry_t *)calloc(ncap, sizeof(rt_native_jentry_t));
        if (!nj) return false;
        if (ctx->journal && ctx->j_count > 0u) {
            memcpy(nj, ctx->journal, (size_t)ctx->j_count * sizeof(rt_native_jentry_t));
        }
        free(ctx->journal);
        ctx->journal = nj;
        ctx->j_cap = ncap;
    }
    ctx->journal[ctx->j_count].op = op;
    ctx->journal[ctx->j_count].entity_h = ent_h;
    ctx->journal[ctx->j_count].val = val;
    ctx->j_count++;
    return true;
}

/* Read-your-writes overlay for staged native mutations */
static bool native_overlay_read_entity(const struct np_context *ctx, uint64_t ent_h, np_value_t *out_payload) {
    for (uint32_t i = ctx->j_count; i > 0u; i--) {
        const rt_native_jentry_t *je = &ctx->journal[i - 1u];
        if (je->entity_h == ent_h) {
            if (je->op == JOP_DESTROY) return false;
            if (je->op == JOP_SET_PAYLOAD) {
                *out_payload = je->val;
                return true;
            }
        }
    }
    const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(ctx->vm, ent_h, HOBJ_ENTITY);
    if (!ent) return false;
    *out_payload = ent->payload;
    return true;
}

static np_status native_resolve_ref_cap(struct np_context *ctx, np_token ref_tok, uint32_t need_roles,
                                        uint64_t *out_ent_h, uint32_t *out_eff) {
    const rt_native_tok_t *t = native_lookup_token(ctx, ref_tok);
    if (!t) return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Invalid or stale native token");
    if (t->is_row || t->val.tag != NP_TAG_REF) {
        return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "Native API expected Ref token");
    }
    const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(ctx->vm, t->val.bits, HOBJ_REF);
    if (!ref) return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Stale Ref handle in native API");
    if (!vm_is_frame_active(ctx->vm, ref->borrow_frame_id)) {
        return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Expired Ref borrow in native API");
    }
    const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(ctx->vm, ref->entity, HOBJ_ENTITY);
    const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(ctx->vm, ref->route, HOBJ_PATH);
    if (!ent || !path) return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Destroyed entity in native API");

    /* O(1) capability revocation check */
    uint32_t live = vm_path_live_mask(ctx->vm, path) & ref->ceiling & ent->ceiling & t->eff_mask;
    uint32_t req = NP_ROLE_ACCESS | need_roles;
    if ((live & req) != req) {
        return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE,
                                "Capability revoked or insufficient role in native API");
    }
    np_value_t dummy;
    if (!native_overlay_read_entity(ctx, ref->entity, &dummy)) {
        return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Entity destroyed in native journal");
    }
    *out_ent_h = ref->entity;
    if (out_eff) *out_eff = live;
    return NP_OK;
}

NOPEN_EMBED_API void *nopen_native_host_data(np_context *ctx) {
    return native_guard(ctx) == NP_OK ? ctx->host_data : NULL;
}

NOPEN_EMBED_API bool nopen_native_policy(np_context *ctx, uint64_t token,
                                        const char *root, const char *name, uint32_t roles) {
    uint64_t entity;
    if (native_guard(ctx) != NP_OK ||
        native_resolve_ref_cap(ctx, token, roles, &entity, NULL) != NP_OK)
        return false;

    const rt_native_tok_t *t = native_lookup_token(ctx, token);
    const rt_ref_t *ref = vm_resolve_handle(ctx->vm, t->val.bits, HOBJ_REF);
    const rt_path_t *route = vm_resolve_handle(ctx->vm, ref->route, HOBJ_PATH);
    const rt_root_anchor_t *anchor = vm_resolve_handle(ctx->vm, route->root_anchor, HOBJ_ROOT_ANCHOR);
    if (!anchor || anchor->kind != 2u || anchor->target != entity || route->parent_route ||
        route->cap_mod_idx >= ctx->vm->linked->module_count)
        return false;
    const napp_package_t *pkg = ctx->vm->linked->modules[route->cap_mod_idx];
    if (route->cap_policy_idx >= pkg->policy_count)
        return false;
    const napp_policy_req_t *request = &pkg->policies[route->cap_policy_idx];
    return vm_str_matches_cstr(&pkg->strings[request->host_root_str], root) &&
           vm_str_matches_cstr(&pkg->strings[request->path_str], name);
}

static np_status NP_CALL napi_inspect(np_context *ctx, np_token tok, uint32_t *tag, uint64_t *scalar_bits) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    if (!tag || !scalar_bits) return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "NULL out pointer in inspect");
    const rt_native_tok_t *t = native_lookup_token(ctx, tok);
    if (!t) return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Invalid native token in inspect");
    if (t->is_row) return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "Cannot inspect ROW token directly");
    *tag = (uint32_t)t->val.tag;
    if (t->val.tag >= NP_TAG_INT && t->val.tag <= NP_TAG_CHAR) {
        *scalar_bits = t->val.bits;
    } else {
        *scalar_bits = 0ULL; /* ABI §6: never expose heap handle or pointer bits */
    }
    return NP_OK;
}

static np_status NP_CALL napi_text(np_context *ctx, np_token tok, const uint8_t **out_bytes, uint64_t *out_len) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    if (!out_bytes || !out_len) return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "NULL out pointer in text");
    const rt_native_tok_t *t = native_lookup_token(ctx, tok);
    if (!t) return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Invalid native token in text");
    if (t->is_row || t->val.tag != NP_TAG_TEXT) {
        return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "text() requires TEXT token");
    }
    const rt_text_t *txt = (const rt_text_t *)vm_resolve_handle(ctx->vm, t->val.bits, HOBJ_TEXT);
    if (!txt) return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Stale TEXT handle in native text()");
    *out_bytes = txt->bytes;
    *out_len = txt->byte_len;
    return NP_OK;
}

static np_status NP_CALL napi_length(np_context *ctx, np_token tok, uint32_t *out_len) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    if (!out_len) return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "NULL out pointer in length");
    const rt_native_tok_t *t = native_lookup_token(ctx, tok);
    if (!t) return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Invalid native token in length");
    if (t->is_row) return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "length() does not accept ROW token");
    if (t->val.tag == NP_TAG_LIST) {
        if (t->val.bits == 0ULL) { *out_len = 0u; return NP_OK; }
        const rt_vector_t *v = (const rt_vector_t *)vm_resolve_handle(ctx->vm, t->val.bits, HOBJ_VECTOR);
        if (!v) return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Stale LIST handle in length");
        *out_len = v->length;
        return NP_OK;
    }
    if (t->val.tag == NP_TAG_RESULT) {
        if (t->val.flags == 1u) { *out_len = 1u; return NP_OK; }
        if (t->val.bits == 0ULL) { *out_len = 0u; return NP_OK; }
        const rt_vector_t *v = (const rt_vector_t *)vm_resolve_handle(ctx->vm, t->val.bits, HOBJ_VECTOR);
        if (!v) return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Stale RESULT handle in length");
        *out_len = v->length;
        return NP_OK;
    }
    return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "length() requires LIST or RESULT token");
}

static np_status NP_CALL napi_at(np_context *ctx, np_token tok, uint32_t one_based, np_token *out_tok) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    if (!out_tok) return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "NULL out pointer in at");
    if (one_based == 0u) return native_latch_err(ctx, NP_E_INDEX, MVP_PROTO_NONE, "at() index is 1-based");
    const rt_native_tok_t *t = native_lookup_token(ctx, tok);
    if (!t) return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Invalid native token in at");
    if (t->is_row) return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "at() does not accept ROW token");
    np_value_t elem;
    if (t->val.tag == NP_TAG_RESULT && t->val.flags == 1u) {
        if (one_based != 1u) return native_latch_err(ctx, NP_E_INDEX, MVP_PROTO_NONE, "at() index out of bounds");
        elem = (np_value_t){ (uint8_t)t->val.aux, 0u, 0u, 0u, t->val.bits };
    } else if (t->val.tag == NP_TAG_LIST || t->val.tag == NP_TAG_RESULT) {
        if (t->val.bits == 0ULL) return native_latch_err(ctx, NP_E_INDEX, MVP_PROTO_NONE, "at() on empty list");
        const rt_vector_t *v = (const rt_vector_t *)vm_resolve_handle(ctx->vm, t->val.bits, HOBJ_VECTOR);
        if (!v) return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Stale vector in at()");
        if (one_based > v->length) return native_latch_err(ctx, NP_E_INDEX, MVP_PROTO_NONE, "at() index out of bounds");
        elem = v->items[one_based - 1u];
    } else {
        return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "at() requires LIST or RESULT token");
    }
    if (elem.tag == NP_TAG_NULL) return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "at() hit cleared NULL cell");
    uint32_t emask = (elem.tag == NP_TAG_REF) ? (NP_ROLE_ACCESS | NP_ROLE_READ) : 0u;
    if (!native_push_token(ctx, elem, emask, false, out_tok)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native token table exhausted");
    }
    return NP_OK;
}

static np_status NP_CALL napi_scalar(np_context *ctx, uint32_t tag, uint64_t bits, np_token *out_tok) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    if (!out_tok) return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "NULL out pointer in scalar");
    if (tag < NP_TAG_INT || tag > NP_TAG_CHAR) {
        return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "Invalid scalar tag (must be 1..4)");
    }
    if (tag == NP_TAG_DEC) {
        double d = 0.0;
        memcpy(&d, &bits, sizeof(double));
        if (!isfinite(d)) {
            return native_latch_err(ctx, NP_E_RANGE, MVP_PROTO_NONE, "Non-finite DEC (NaN/Inf) rejected in native scalar()");
        }
    } else if (tag == NP_TAG_BYTE) {
        if (bits > 0xFFULL) return native_latch_err(ctx, NP_E_RANGE, MVP_PROTO_NONE, "BYTE out of 0..255 range");
    } else if (tag == NP_TAG_CHAR) {
        if (bits > 0x10FFFFULL || (bits >= 0xD800ULL && bits <= 0xDFFFULL)) {
            return native_latch_err(ctx, NP_E_RANGE, MVP_PROTO_NONE, "Invalid Unicode scalar in CHAR");
        }
    }
    np_value_t v = { (uint8_t)tag, 0u, 0u, 0u, bits };
    if (!native_push_token(ctx, v, 0u, false, out_tok)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native token table exhausted");
    }
    return NP_OK;
}

static np_status NP_CALL napi_make_text(np_context *ctx, const uint8_t *bytes, uint64_t len, np_token *out_tok) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    if (!out_tok || (len > 0ULL && !bytes)) {
        return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "Invalid buffer/out pointer in make_text");
    }
    if (len > NAPP_MAX_STRING_BYTES) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_NONE, "make_text exceeds max string size");
    }
    if (len > 0ULL && !native_valid_utf8_allow_empty(bytes, len)) {
        return native_latch_err(ctx, NP_E_FORMAT, MVP_PROTO_NONE, "Invalid UTF-8 in native make_text()");
    }
    uint64_t th = 0ULL;
    if (!vm_alloc_text(ctx->vm, bytes, len, &th)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Heap OOM allocating native TEXT");
    }
    np_value_t v = { NP_TAG_TEXT, 0u, 0u, 0u, th };
    if (!native_push_token(ctx, v, 0u, false, out_tok)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native token table exhausted");
    }
    return NP_OK;
}

static np_status NP_CALL napi_make_list(np_context *ctx, const np_token *items, uint32_t count, np_token *out_tok) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    if (!out_tok || (count > 0u && !items)) {
        return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "Invalid items/out pointer in make_list");
    }
    if (count == 0u) {
        np_value_t empty = { NP_TAG_LIST, 0u, 0u, 0u, 0ULL };
        if (!native_push_token(ctx, empty, 0u, false, out_tok)) {
            return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native token table exhausted");
        }
        return NP_OK;
    }
    for (uint32_t i = 0; i < count; i++) {
        const rt_native_tok_t *it = native_lookup_token(ctx, items[i]);
        if (!it) return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Invalid item token in make_list");
        if (it->is_row || it->val.tag == NP_TAG_LVALUE || it->val.tag == NP_TAG_ARG) {
            return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "Internal/ROW token forbidden in make_list");
        }
    }
    uint64_t vh = 0ULL;
    rt_vector_t *vec = NULL;
    if (!vm_alloc_handle(ctx->vm, HOBJ_VECTOR, sizeof(rt_vector_t), &vh, (void **)&vec)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Heap OOM allocating native LIST");
    }
    uint32_t sh = ctx->vm->shadow_h_cnt;
    if (!vm_shadow_push_h(ctx->vm, vh, HOBJ_VECTOR)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Shadow root overflow in make_list");
    }
    np_value_t *arr = (np_value_t *)vm_handle_suballoc(ctx->vm, vh, (size_t)count * sizeof(np_value_t));
    ctx->vm->shadow_h_cnt = sh;
    if (!arr) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Heap OOM allocating native LIST items");
    }
    vec = (rt_vector_t *)vm_resolve_handle(ctx->vm, vh, HOBJ_VECTOR);
    vec->length = count;
    vec->items = arr;
    for (uint32_t i = 0; i < count; i++) {
        const rt_native_tok_t *it = native_lookup_token(ctx, items[i]);
        arr[i] = it->val;
    }
    np_value_t lv = { NP_TAG_LIST, 0u, 0u, 0u, vh };
    if (!native_push_token(ctx, lv, 0u, false, out_tok)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native token table exhausted");
    }
    return NP_OK;
}

static np_status NP_CALL napi_read(np_context *ctx, np_token ref_tok, uint32_t role, np_token *out_tok) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    if (!out_tok) return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "NULL out pointer in read");
    if (role != NP_ROLE_READ && role != NP_ROLE_CONFIGURE) {
        return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "read() role must be Read(2) or Configure(8)");
    }
    uint64_t ent_h = 0ULL;
    np_status rs = native_resolve_ref_cap(ctx, ref_tok, role, &ent_h, NULL);
    if (rs != NP_OK) return rs;
    np_value_t payload;
    if (!native_overlay_read_entity(ctx, ent_h, &payload)) {
        return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Entity destroyed in native read");
    }
    uint32_t emask = (payload.tag == NP_TAG_REF) ? (NP_ROLE_ACCESS | NP_ROLE_READ) : 0u;
    if (!native_push_token(ctx, payload, emask, false, out_tok)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native token table exhausted");
    }
    return NP_OK;
}

static np_status NP_CALL napi_append(np_context *ctx, np_token ref_tok, np_token val_tok) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    uint64_t ent_h = 0ULL;
    np_status rs = native_resolve_ref_cap(ctx, ref_tok, NP_ROLE_TRANSFER, &ent_h, NULL);
    if (rs != NP_OK) return rs;
    const rt_native_tok_t *vt = native_lookup_token(ctx, val_tok);
    if (!vt) return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Invalid value token in append");
    if (vt->is_row || vt->val.tag == NP_TAG_LVALUE || vt->val.tag == NP_TAG_ARG) {
        return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "Invalid token kind in append");
    }
    np_status berr = NP_OK;
    mvp_proto_diag_t bproto = MVP_PROTO_NONE;
    if (!vm_check_borrow_escape(ctx->vm, vt->val, &berr, &bproto)) {
        return native_latch_err(ctx, berr, bproto, "Borrow escape denied in native append()");
    }
    np_value_t cur;
    if (!native_overlay_read_entity(ctx, ent_h, &cur)) {
        return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Entity destroyed in native append");
    }
    if (cur.tag == NP_TAG_NULL) {
        return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "native append() on NULL payload");
    }
    uint32_t old_len = 0u;
    bool cur_is_list = (cur.tag == NP_TAG_LIST);
    if (cur_is_list) {
        if (cur.bits != 0ULL) {
            const rt_vector_t *ov = (const rt_vector_t *)vm_resolve_handle(ctx->vm, cur.bits, HOBJ_VECTOR);
            if (!ov) return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Stale LIST in native append");
            old_len = ov->length;
        }
    } else {
        old_len = 1u;
    }
    np_value_t item_v = vt->val;
    uint32_t sv = ctx->vm->shadow_v_cnt, sh = ctx->vm->shadow_h_cnt;
    if (!vm_shadow_push_v(ctx->vm, cur) || !vm_shadow_push_v(ctx->vm, item_v)) {
        ctx->vm->shadow_v_cnt = sv;
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Shadow overflow in native append");
    }
    uint64_t nvh = 0ULL;
    rt_vector_t *nv = NULL;
    if (!vm_alloc_handle(ctx->vm, HOBJ_VECTOR, sizeof(rt_vector_t), &nvh, (void **)&nv) ||
        !vm_shadow_push_h(ctx->vm, nvh, HOBJ_VECTOR)) {
        ctx->vm->shadow_v_cnt = sv; ctx->vm->shadow_h_cnt = sh;
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Heap OOM in native append");
    }
    np_value_t *narr = (np_value_t *)vm_handle_suballoc(ctx->vm, nvh, (size_t)(old_len + 1u) * sizeof(np_value_t));
    if (!narr) {
        ctx->vm->shadow_v_cnt = sv; ctx->vm->shadow_h_cnt = sh;
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Heap OOM allocating native append items");
    }
    if (cur_is_list) {
        if (old_len > 0u) {
            const rt_vector_t *ov = (const rt_vector_t *)vm_resolve_handle(ctx->vm, cur.bits, HOBJ_VECTOR);
            memcpy(narr, ov->items, (size_t)old_len * sizeof(np_value_t));
        }
    } else {
        narr[0] = cur;
    }
    narr[old_len] = item_v;
    nv = (rt_vector_t *)vm_resolve_handle(ctx->vm, nvh, HOBJ_VECTOR);
    nv->length = old_len + 1u;
    nv->items = narr;
    ctx->vm->shadow_v_cnt = sv; ctx->vm->shadow_h_cnt = sh;

    np_value_t new_list = { NP_TAG_LIST, 0u, 0u, 0u, nvh };
    if (!native_journal_push(ctx, JOP_SET_PAYLOAD, ent_h, new_list)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native journal exhausted");
    }
    return NP_OK;
}

static np_status NP_CALL napi_replace(np_context *ctx, np_token ref_tok, np_token val_tok) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    uint64_t ent_h = 0ULL;
    np_status rs = native_resolve_ref_cap(ctx, ref_tok, NP_ROLE_CONFIGURE, &ent_h, NULL);
    if (rs != NP_OK) return rs;
    const rt_native_tok_t *vt = native_lookup_token(ctx, val_tok);
    if (!vt) return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Invalid value token in replace");
    if (vt->is_row || vt->val.tag == NP_TAG_LVALUE || vt->val.tag == NP_TAG_ARG) {
        return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "Invalid token kind in replace");
    }
    np_status berr = NP_OK;
    mvp_proto_diag_t bproto = MVP_PROTO_NONE;
    if (!vm_check_borrow_escape(ctx->vm, vt->val, &berr, &bproto)) {
        return native_latch_err(ctx, berr, bproto, "Borrow escape denied in native replace()");
    }
    if (!native_journal_push(ctx, JOP_SET_PAYLOAD, ent_h, vt->val)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native journal exhausted");
    }
    return NP_OK;
}

static np_status NP_CALL napi_destroy(np_context *ctx, np_token ref_tok) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    uint64_t ent_h = 0ULL;
    np_status rs = native_resolve_ref_cap(ctx, ref_tok, NP_ROLE_CONFIGURE | NP_ROLE_DESTROY, &ent_h, NULL);
    if (rs != NP_OK) return rs;
    np_value_t dummy = { NP_TAG_NULL, 0u, 0u, 0u, 0ULL };
    if (!native_journal_push(ctx, JOP_DESTROY, ent_h, dummy)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native journal exhausted");
    }
    return NP_OK;
}

static np_status NP_CALL napi_clear_row(np_context *ctx, np_token ref_tok, const uint64_t *coords, uint32_t dims) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    if (!coords || dims == 0u || dims > VM_GRAPH_MAX_DEPTH) {
        return native_latch_err(ctx, NP_E_INDEX, MVP_PROTO_NONE, "Invalid coordinates in clear_row");
    }
    uint64_t ent_h = 0ULL;
    np_status rs = native_resolve_ref_cap(ctx, ref_tok, NP_ROLE_CONFIGURE | NP_ROLE_ROW | NP_ROLE_DESTROY, &ent_h, NULL);
    if (rs != NP_OK) return rs;
    np_value_t cur;
    if (!native_overlay_read_entity(ctx, ent_h, &cur)) {
        return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Entity destroyed in native clear_row");
    }
    rt_row_coord_t rcoords[VM_GRAPH_MAX_DEPTH];
    for (uint32_t i = 0; i < dims; i++) {
        rcoords[i].one_based = coords[i];
        rcoords[i].source_pc = ctx->call_pc;
        rcoords[i].reserved = 0u;
    }
    np_value_t elem;
    uint32_t err_pc = ctx->call_pc;
    np_status err = NP_OK;
    mvp_proto_diag_t proto = MVP_PROTO_NONE;
    if (!vm_traverse_coords(ctx->vm, cur, rcoords, dims, &elem, &err_pc, &err)) {
        return native_latch_err(ctx, err, MVP_PROTO_NONE, "clear_row coordinate out of bounds");
    }
    np_value_t null_v = { NP_TAG_NULL, 0u, 0u, 0u, 0ULL };
    np_value_t updated;
    if (!vm_cow_set_coord(ctx->vm, cur, rcoords, 0u, dims, null_v, &updated, &err, &proto)) {
        return native_latch_err(ctx, err, proto, "CoW update failed in native clear_row");
    }
    if (!native_journal_push(ctx, JOP_SET_PAYLOAD, ent_h, updated)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native journal exhausted");
    }
    return NP_OK;
}

static np_status NP_CALL napi_emit(np_context *ctx, np_token val_tok) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    const rt_native_tok_t *vt = native_lookup_token(ctx, val_tok);
    if (!vt) return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Invalid value token in emit");
    if (vt->is_row || vt->val.tag == NP_TAG_LVALUE || vt->val.tag == NP_TAG_ARG) {
        return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "Internal/ROW token forbidden in emit");
    }
    np_value_t contrib;
    np_status err = NP_OK;
    mvp_proto_diag_t proto = MVP_PROTO_NONE;
    if (!vm_project_for_emit(ctx->vm, vt->val, &contrib, &err, &proto)) {
        return native_latch_err(ctx, err, proto, "Native emit() borrow/attenuation check failed");
    }
    if (!native_journal_push(ctx, JOP_EMIT, 0ULL, contrib)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native journal exhausted on emit");
    }
    return NP_OK;
}

static np_status NP_CALL napi_fail(np_context *ctx, np_status st, const uint8_t *msg, uint64_t len) {
    if (!ctx || !ctx->active || !ctx->vm) return NP_E_PERMISSION;
    if (!np_thread_equal(np_thread_self(), ctx->owner_thread)) {
        return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE,
                                "Cross-thread native fail() call denied");
    }
    if (ctx->latched_status != NP_OK) return ctx->latched_status;
    np_status norm = (st >= 1 && st <= 18) ? st : NP_E_NATIVE;
    ctx->latched_status = norm;
    ctx->latched_proto = MVP_PROTO_NONE;
    if (msg && len > 0ULL && len <= 4096ULL && native_valid_utf8_allow_empty(msg, len)) {
        size_t clen = (size_t)len;
        if (clen >= sizeof(ctx->fail_msg)) clen = sizeof(ctx->fail_msg) - 1u;
        memcpy(ctx->fail_msg, msg, clen);
        ctx->fail_msg[clen] = '\0';
    } else {
        snprintf(ctx->fail_msg, sizeof(ctx->fail_msg), "Native callback failed");
    }
    return ctx->latched_status;
}

static np_status native_resolve_row_tok(struct np_context *ctx, np_token row_tok, uint32_t need_roles,
                                        uint64_t *out_ent_h, const rt_lvalue_t **out_lv, np_value_t *out_cur_payload) {
    const rt_native_tok_t *t = native_lookup_token(ctx, row_tok);
    if (!t) return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Invalid or stale native ROW token");
    if (!t->is_row || t->val.tag != NP_TAG_LVALUE) {
        return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "Native row API expected ROW token");
    }
    const rt_lvalue_t *lv = (const rt_lvalue_t *)vm_resolve_handle(ctx->vm, t->val.bits, HOBJ_LVALUE);
    if (!lv || lv->kind != 2u || lv->depth == 0u || !lv->coords) {
        return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Stale Lrow handle in native row API");
    }
    if (!vm_is_frame_active(ctx->vm, lv->borrow_frame_id)) {
        return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Expired Lrow borrow in native row API");
    }
    const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(ctx->vm, lv->owner, HOBJ_REF);
    if (!ref) return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Stale row owner Ref");
    const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(ctx->vm, ref->entity, HOBJ_ENTITY);
    const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(ctx->vm, lv->route, HOBJ_PATH);
    if (!ent || !path) return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Destroyed row owner entity");

    uint32_t live = vm_path_live_mask(ctx->vm, path) & ref->ceiling & ent->ceiling & t->eff_mask;
    uint32_t req = NP_ROLE_ROW | need_roles;
    if ((live & req) != req) {
        return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Insufficient row role or capability revoked");
    }
    if (!native_overlay_read_entity(ctx, ref->entity, out_cur_payload)) {
        return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "Row owner destroyed in native journal");
    }
    *out_ent_h = ref->entity;
    *out_lv = lv;
    return NP_OK;
}

static np_status NP_CALL napi_row_read(np_context *ctx, np_token row_tok, uint32_t role, np_token *out_tok) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    if (!out_tok) return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "NULL out pointer in row_read");
    if (role != NP_ROLE_READ && role != NP_ROLE_CONFIGURE) {
        return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "row_read role must be Read(2) or Configure(8)");
    }
    uint64_t ent_h = 0ULL;
    const rt_lvalue_t *lv = NULL;
    np_value_t cur;
    np_status rs = native_resolve_row_tok(ctx, row_tok, role, &ent_h, &lv, &cur);
    if (rs != NP_OK) return rs;
    np_value_t elem;
    uint32_t err_pc = ctx->call_pc;
    np_status err = NP_OK;
    if (!vm_traverse_coords(ctx->vm, cur, lv->coords, lv->depth, &elem, &err_pc, &err)) {
        return native_latch_err(ctx, err, MVP_PROTO_NONE, "row_read coordinate out of bounds");
    }
    if (elem.tag == NP_TAG_NULL) return native_latch_err(ctx, NP_E_NULL, MVP_PROTO_NONE, "row_read hit NULL cell");
    uint32_t emask = (elem.tag == NP_TAG_REF) ? (NP_ROLE_ACCESS | NP_ROLE_READ) : 0u;
    if (!native_push_token(ctx, elem, emask, false, out_tok)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native token table exhausted");
    }
    return NP_OK;
}

static np_status NP_CALL napi_row_replace(np_context *ctx, np_token row_tok, np_token val_tok) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    const rt_native_tok_t *vt = native_lookup_token(ctx, val_tok);
    if (!vt) return native_latch_err(ctx, NP_E_PERMISSION, MVP_PROTO_NONE, "Invalid value token in row_replace");
    if (vt->is_row || vt->val.tag == NP_TAG_LVALUE || vt->val.tag == NP_TAG_ARG) {
        return native_latch_err(ctx, NP_E_TYPE, MVP_PROTO_NONE, "Invalid token kind in row_replace");
    }
    np_status berr = NP_OK;
    mvp_proto_diag_t bproto = MVP_PROTO_NONE;
    if (!vm_check_borrow_escape(ctx->vm, vt->val, &berr, &bproto)) {
        return native_latch_err(ctx, berr, bproto, "Borrow escape denied in native row_replace()");
    }
    uint64_t ent_h = 0ULL;
    const rt_lvalue_t *lv = NULL;
    np_value_t cur;
    np_status rs = native_resolve_row_tok(ctx, row_tok, NP_ROLE_CONFIGURE, &ent_h, &lv, &cur);
    if (rs != NP_OK) return rs;
    np_value_t elem;
    uint32_t err_pc = ctx->call_pc;
    np_status err = NP_OK;
    mvp_proto_diag_t proto = MVP_PROTO_NONE;
    if (!vm_traverse_coords(ctx->vm, cur, lv->coords, lv->depth, &elem, &err_pc, &err)) {
        return native_latch_err(ctx, err, MVP_PROTO_NONE, "row_replace coordinate out of bounds");
    }
    np_value_t updated;
    if (!vm_cow_set_coord(ctx->vm, cur, lv->coords, 0u, lv->depth, vt->val, &updated, &err, &proto)) {
        return native_latch_err(ctx, err, proto, "CoW update failed in native row_replace");
    }
    if (!native_journal_push(ctx, JOP_SET_PAYLOAD, ent_h, updated)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native journal exhausted");
    }
    return NP_OK;
}

static np_status NP_CALL napi_row_clear(np_context *ctx, np_token row_tok) {
    np_status g = native_guard(ctx);
    if (g != NP_OK) return g;
    uint64_t ent_h = 0ULL;
    const rt_lvalue_t *lv = NULL;
    np_value_t cur;
    np_status rs = native_resolve_row_tok(ctx, row_tok, NP_ROLE_CONFIGURE | NP_ROLE_DESTROY, &ent_h, &lv, &cur);
    if (rs != NP_OK) return rs;
    np_value_t elem;
    uint32_t err_pc = ctx->call_pc;
    np_status err = NP_OK;
    mvp_proto_diag_t proto = MVP_PROTO_NONE;
    if (!vm_traverse_coords(ctx->vm, cur, lv->coords, lv->depth, &elem, &err_pc, &err)) {
        return native_latch_err(ctx, err, MVP_PROTO_NONE, "row_clear coordinate out of bounds");
    }
    np_value_t null_v = { NP_TAG_NULL, 0u, 0u, 0u, 0ULL };
    np_value_t updated;
    if (!vm_cow_set_coord(ctx->vm, cur, lv->coords, 0u, lv->depth, null_v, &updated, &err, &proto)) {
        return native_latch_err(ctx, err, proto, "CoW update failed in native row_clear");
    }
    if (!native_journal_push(ctx, JOP_SET_PAYLOAD, ent_h, updated)) {
        return native_latch_err(ctx, NP_E_RESOURCE, MVP_PROTO_OOM, "Native journal exhausted");
    }
    return NP_OK;
}

static const np_api_v1 NOPEN_NATIVE_API_V1 = {
    (uint32_t)sizeof(np_api_v1),
    1u,
    1u,
    0u,
    napi_inspect,
    napi_text,
    napi_length,
    napi_at,
    napi_scalar,
    napi_make_text,
    napi_make_list,
    napi_read,
    napi_append,
    napi_replace,
    napi_destroy,
    napi_clear_row,
    napi_emit,
    napi_fail,
    napi_row_read,
    napi_row_replace,
    napi_row_clear
};

static const char *vm_tag_name(uint32_t tag) {
    switch (tag) {
        case NP_TAG_NULL:   return "NULL";
        case NP_TAG_INT:    return "Tam Sayi";
        case NP_TAG_DEC:    return "Ondalik";
        case NP_TAG_BYTE:   return "Bayt";
        case NP_TAG_CHAR:   return "Karakter";
        case NP_TAG_TEXT:   return "Yazi";
        case NP_TAG_KOMUT:  return "Komut";
        case NP_TAG_LIST:   return "Liste";
        case NP_TAG_RESULT: return "Sonuc";
        case NP_TAG_REF:    return "Ref";
        case NP_TAG_LVALUE: return "LValue";
        case NP_TAG_ARG:    return "Arg";
        default:            return "?";
    }
}

static const char *vm_status_name(np_status st) {
    switch (st) {
        case NP_OK:             return "NP_OK";
        case NP_E_FORMAT:       return "NP_E_FORMAT";
        case NP_E_VERIFY:       return "NP_E_VERIFY";
        case NP_E_LINK:         return "NP_E_LINK";
        case NP_E_TYPE:         return "NP_E_TYPE";
        case NP_E_ARITY:        return "NP_E_ARITY";
        case NP_E_PERMISSION:   return "NP_E_PERMISSION";
        case NP_E_NULL:         return "NP_E_NULL";
        case NP_E_INDEX:        return "NP_E_INDEX";
        case NP_E_RANGE:        return "NP_E_RANGE";
        case NP_E_DIV_ZERO:     return "NP_E_DIV_ZERO";
        case NP_E_EMPTY:        return "NP_E_EMPTY";
        case NP_E_NOT_FOUND:    return "NP_E_NOT_FOUND";
        case NP_E_DUPLICATE:    return "NP_E_DUPLICATE";
        case NP_E_CONTEXT:      return "NP_E_CONTEXT";
        case NP_E_RESOURCE:     return "NP_E_RESOURCE";
        case NP_E_NATIVE:       return "NP_E_NATIVE";
        case NP_E_STOP:         return "NP_E_STOP";
        case NP_E_NOT_CALLABLE: return "NP_E_NOT_CALLABLE";
        default:                return "NP_E_UNKNOWN";
    }
}

static bool vm_exec_native_import(vm_state_t *vm, uint32_t caller_mod, uint32_t caller_fi, uint32_t call_pc,
                                  uint32_t imp_idx, uint32_t sig_idx,
                                  bool has_ext_recv, np_value_t aux_arg_v, uint32_t aux_arg_orig,
                                  const np_value_t *exp_vals, const uint32_t *exp_origs, uint32_t nexp,
                                  np_value_t *out_result, mvp_diag_t *diag) {
    const rt_native_import_t *ni = (vm->native_imports && vm->native_imports[caller_mod])
                                       ? &vm->native_imports[caller_mod][imp_idx]
                                       : NULL;
    if (!ni || !ni->prov || !ni->prov->module_desc) {
        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, caller_fi, call_pc,
                   "Native import provider not allowlisted");
        return false;
    }
    /* O(1) capability revocation check at call site */
    if (ni->prov->live_epoch_ptr && *ni->prov->live_epoch_ptr != ni->prov->expected_epoch) {
        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, caller_fi, call_pc,
                   "Native provider capability epoch revoked at call site");
        return false;
    }
    if (vm->frame_depth >= vm->max_frames) {
        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, caller_fi, call_pc, "Call frame depth limit reached");
        return false;
    }

    const napp_package_t *cmod = vm->linked->modules[caller_mod];
    const napp_sig_t *csig = &cmod->sigs[sig_idx];
    const char *prov_name = ni->prov->provider_name ? ni->prov->provider_name : "?";
    const char *sym_name = (ni->sym_idx < ni->prov->manifest.symbol_count &&
                            ni->prov->manifest.symbols[ni->sym_idx].name)
                               ? ni->prov->manifest.symbols[ni->sym_idx].name
                               : "?";

    /* Push synthetic borrow frame so borrowed REF/ROW args are active ONLY during callback */
    rt_frame_t *caller_fr = &vm->frames[vm->frame_depth - 1u];
    uint64_t native_frame_id = vm->next_frame_id++;
    uint64_t native_inv = vm->next_invocation++;
    rt_frame_t *nfr = &vm->frames[vm->frame_depth++];
    if (vm->frame_depth > vm->peak_frames) vm->peak_frames = vm->frame_depth;
    memset(nfr, 0, sizeof(*nfr));
    nfr->frame_id = native_frame_id;
    nfr->dynamic_parent = caller_fr->frame_id;
    nfr->invocation = native_inv;
    nfr->mod_idx = caller_mod;
    nfr->func_idx = 0x80000000u | imp_idx;

    struct np_context ctx;
    memset(&ctx, 0, sizeof(ctx));
    ctx.vm = vm;
    ctx.host_data = ni->prov->host_data;
    ctx.owner_thread = np_thread_self();
    ctx.active = true;
    ctx.inv_salt = ++vm->next_native_salt;
    if (ctx.inv_salt == 0ULL) ctx.inv_salt = ++vm->next_native_salt;
    ctx.borrow_frame_id = native_frame_id;
    ctx.caller_mod = caller_mod;
    ctx.caller_fi = caller_fi;
    ctx.call_pc = call_pc;
    vm->active_native_ctx = &ctx;

    np_token recv_tok = 0ULL;
    np_token *exp_toks = NULL;
    bool ok = false;

    if (has_ext_recv) {
        rt_param_sidecar_t sc;
        memset(&sc, 0, sizeof(sc));
        uint32_t err_pc = aux_arg_orig;
        np_status berr = NP_OK;
        mvp_proto_diag_t bproto = MVP_PROTO_NONE;
        if (!vm_bind_call_arg(vm, cmod, csig->receiver_param, aux_arg_v, aux_arg_orig,
                              native_frame_id, 0ULL, caller_mod, &sc, &err_pc, &berr, &bproto)) {
            char detail[256];
            snprintf(detail, sizeof(detail), "Native receiver argument check failed (%s::%s: %s)",
                     prov_name, sym_name, vm_status_name(berr));
            vm_set_err(diag, berr, bproto, caller_fi, err_pc, detail);
            goto native_cleanup;
        }
        if (!native_push_token(&ctx, sc.value, sc.effective_mask, false, &recv_tok)) {
            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, caller_fi, call_pc, "OOM creating native receiver token");
            goto native_cleanup;
        }
    }

    if (nexp > 0u) {
        exp_toks = (np_token *)calloc(nexp, sizeof(np_token));
        if (!exp_toks) {
            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, caller_fi, call_pc, "Host OOM allocating native arg tokens");
            goto native_cleanup;
        }
        for (uint32_t a = 0; a < nexp; a++) {
            rt_param_sidecar_t sc;
            memset(&sc, 0, sizeof(sc));
            uint32_t err_pc = exp_origs[a];
            np_status berr = NP_OK;
            mvp_proto_diag_t bproto = MVP_PROTO_NONE;
            if (!vm_bind_call_arg(vm, cmod, csig->first_param + a, exp_vals[a], exp_origs[a],
                                  native_frame_id, 0ULL, caller_mod, &sc, &err_pc, &berr, &bproto)) {
                const napp_param_t *ep = &cmod->params[csig->first_param + a];
                const napp_type_t *et = &cmod->types[ep->type_idx];
                uint32_t got_tag = exp_vals[a].tag;
                if (got_tag == NP_TAG_ARG) {
                    const rt_arg_t *ra = (const rt_arg_t *)vm_resolve_handle(vm, exp_vals[a].bits, HOBJ_ARG);
                    if (ra) got_tag = ra->operand.tag;
                }
                char detail[256];
                snprintf(detail, sizeof(detail),
                         "Native explicit argument type/mode/role check failed (%s::%s arg %u: expected %s, got %s, %s)",
                         prov_name, sym_name, a + 1u, vm_tag_name(et->kind), vm_tag_name(got_tag),
                         vm_status_name(berr));
                vm_set_err(diag, berr, bproto, caller_fi, err_pc, detail);
                goto native_cleanup;
            }
            if (!native_push_token(&ctx, sc.value, sc.effective_mask, sc.mode == NP_MODE_ROW, &exp_toks[a])) {
                vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, caller_fi, call_pc, "OOM creating native arg token");
                goto native_cleanup;
            }
        }
    }

    np_call_v1 call_desc;
    memset(&call_desc, 0, sizeof(call_desc));
    call_desc.byte_size = (uint32_t)sizeof(np_call_v1);
    call_desc.explicit_count = nexp;
    call_desc.explicit_args = exp_toks;
    call_desc.receiver = recv_tok;
    call_desc.destination = 0ULL;
    call_desc.invocation = native_inv;
    call_desc.iteration = caller_fr->iteration;

    np_callback_v1 cb = ni->prov->module_desc->exports[ni->sym_idx].callback;

    /* Invoke native callback under non-reentrancy lock */
    g_vm_in_native_call = true;
    np_status cb_ret = cb(&ctx, &NOPEN_NATIVE_API_V1, &call_desc);
    ctx.active = false;
    g_vm_in_native_call = false;

    np_status final_st = NP_OK;
    mvp_proto_diag_t final_proto = MVP_PROTO_NONE;
    if (ctx.latched_status != NP_OK) {
        final_st = ctx.latched_status;
        final_proto = ctx.latched_proto;
    } else if (cb_ret != NP_OK) {
        final_st = (cb_ret >= 1 && cb_ret <= 18) ? cb_ret : NP_E_NATIVE;
    }
    if (final_st != NP_OK) {
        /* Transactional discard: journal mutations and staged emits are NOT applied! */
        char detail[256];
        const char *msg = ctx.fail_msg[0] ? ctx.fail_msg : NULL;
        if (!msg) {
            snprintf(detail, sizeof(detail), "Native callback returned error (%s::%s: %s)",
                     prov_name, sym_name, vm_status_name(final_st));
            msg = detail;
        }
        vm_set_err(diag, final_st, final_proto, caller_fi, call_pc, msg);
        goto native_cleanup;
    }

    /* Commit phase: count staged emits, pre-allocate TutEvents, then commit journal atomically */
    uint32_t emit_count = 0u;
    for (uint32_t ji = 0; ji < ctx.j_count; ji++) {
        if (ctx.journal[ji].op == JOP_EMIT) emit_count++;
    }
    if (emit_count > 0u) {
        if (!vm_event_vec_reserve(vm, &nfr->outgoing, emit_count) ||
            !vm_event_vec_reserve(vm, &caller_fr->incoming, emit_count)) {
            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, caller_fi, call_pc, "OOM reserving native Tut events");
            goto native_cleanup;
        }
    }

    uint64_t *new_ev_handles = NULL;
    if (emit_count > 0u) {
        new_ev_handles = (uint64_t *)calloc(emit_count, sizeof(uint64_t));
        if (!new_ev_handles) {
            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, caller_fi, call_pc, "Host OOM staging native events");
            goto native_cleanup;
        }
        uint32_t sh = vm->shadow_h_cnt;
        uint32_t ei = 0u;
        for (uint32_t ji = 0; ji < ctx.j_count; ji++) {
            if (ctx.journal[ji].op != JOP_EMIT) continue;
            uint64_t ev_h = 0ULL;
            rt_tut_event_t *ev = NULL;
            if (!vm_alloc_handle(vm, HOBJ_TUT_EVENT, sizeof(rt_tut_event_t), &ev_h, (void **)&ev) ||
                !vm_shadow_push_h(vm, ev_h, HOBJ_TUT_EVENT)) {
                vm->shadow_h_cnt = sh;
                free(new_ev_handles);
                vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, caller_fi, call_pc, "Heap OOM allocating native TutEvent");
                goto native_cleanup;
            }
            ev->invocation = native_inv;
            ev->iteration = 0ULL;
            ev->seq = vm->next_event_seq++;
            ev->contribution = ctx.journal[ji].val;
            new_ev_handles[ei++] = ev_h;
        }
        vm->shadow_h_cnt = sh;
    }

    /* Construct Result value before applying state mutations so OOM cannot half-commit */
    np_value_t res_val = { NP_TAG_RESULT, 0u, 0u, 0u, 0ULL };
    if (emit_count == 1u) {
        const rt_tut_event_t *ev = (const rt_tut_event_t *)vm_resolve_handle(vm, new_ev_handles[0], HOBJ_TUT_EVENT);
        res_val = make_singleton_result(ev->contribution);
    } else if (emit_count > 1u) {
        uint32_t sh = vm->shadow_h_cnt;
        uint64_t vh = 0ULL;
        rt_vector_t *vec = NULL;
        if (!vm_alloc_handle(vm, HOBJ_VECTOR, sizeof(rt_vector_t), &vh, (void **)&vec) ||
            !vm_shadow_push_h(vm, vh, HOBJ_VECTOR)) {
            vm->shadow_h_cnt = sh;
            free(new_ev_handles);
            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, caller_fi, call_pc, "Heap OOM allocating native Result vector");
            goto native_cleanup;
        }
        np_value_t *arr = (np_value_t *)vm_handle_suballoc(vm, vh, (size_t)emit_count * sizeof(np_value_t));
        vm->shadow_h_cnt = sh;
        if (!arr) {
            free(new_ev_handles);
            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, caller_fi, call_pc, "Heap OOM allocating native Result items");
            goto native_cleanup;
        }
        vec = (rt_vector_t *)vm_resolve_handle(vm, vh, HOBJ_VECTOR);
        vec->length = emit_count;
        vec->items = arr;
        for (uint32_t ei = 0; ei < emit_count; ei++) {
            const rt_tut_event_t *ev = (const rt_tut_event_t *)vm_resolve_handle(vm, new_ev_handles[ei], HOBJ_TUT_EVENT);
            arr[ei] = ev->contribution;
        }
        res_val = (np_value_t){ NP_TAG_RESULT, 0u, 0u, 0u, vh };
    }

    /* Point of no return: commit staged mutations and events atomically */
    for (uint32_t ji = 0; ji < ctx.j_count; ji++) {
        const rt_native_jentry_t *je = &ctx.journal[ji];
        if (je->op == JOP_SET_PAYLOAD) {
            rt_entity_t *ent = (rt_entity_t *)vm_resolve_handle(vm, je->entity_h, HOBJ_ENTITY);
            if (ent) ent->payload = je->val;
        } else if (je->op == JOP_DESTROY) {
            vm_invalidate_handle(vm, je->entity_h);
        }
    }
    for (uint32_t ei = 0; ei < emit_count; ei++) {
        nfr->outgoing.handles[nfr->outgoing.count++] = new_ev_handles[ei];
        caller_fr->incoming.handles[caller_fr->incoming.count++] = new_ev_handles[ei];
    }
    free(new_ev_handles);

    if (emit_count > 0u) {
        if (!vm_record_callee_log(vm, nfr)) {
            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, caller_fi, call_pc, "Host OOM recording native callee trace");
            goto native_cleanup;
        }
    }
    *out_result = res_val;
    ok = true;

native_cleanup:
    ctx.active = false;
    g_vm_in_native_call = false;
    vm->active_native_ctx = NULL;
    free(exp_toks);
    free(ctx.tokens);
    free(ctx.journal);
    free(nfr->outgoing.handles);
    free(nfr->incoming.handles);
    free(nfr->params);
    memset(nfr, 0, sizeof(*nfr));
    vm->frame_depth--;
    return ok;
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
        if (r && e && p) out_view->ref_effective_mask = vm_path_live_mask(vm, p) & r->ceiling & e->ceiling;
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
        if (!ev) { free_tut_records(arr, i); return false; }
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

/* ---------------- Main Linked VM Dispatch Loop ---------------- */

bool napp_vm_run_linked(const napp_linked_t *linked,
                        const napp_verified_t *const *ver_by_mod,
                        const napp_vm_opts_t *opts,
                        napp_vm_output_t *out,
                        mvp_diag_t *diag) {
    memset(out, 0, sizeof(*out));
    if (diag) memset(diag, 0, sizeof(*diag));

    /* ABI 1.1 §6: Non-reentrant VM invocation wall (default DENY from inside native callbacks) */
    if (g_vm_in_native_call) {
        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, 0u, 0u,
                   "Reentrant VM invocation from inside native callback denied");
        return false;
    }

    if (!linked || linked->module_count == 0u || !ver_by_mod) {
        vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_UNSUPPORTED_MVP, 0, 0,
                   "Missing linked modules or verification proofs");
        return false;
    }
    for (uint32_t mi = 0; mi < linked->module_count; mi++) {
        if (!linked->modules[mi] || !ver_by_mod[mi] || !ver_by_mod[mi]->mvp_admitted) {
            vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_UNSUPPORTED_MVP, 0, 0,
                       "Refusing to execute unverified or non-admitted module");
            return false;
        }
    }

    vm_state_t vm;
    memset(&vm, 0, sizeof(vm));
    vm.linked = linked;
    vm.ver_by_mod = ver_by_mod;
    vm.max_steps = (opts && opts->max_steps > 0ULL) ? opts->max_steps : NAPP_DEFAULT_MAX_STEPS;
    vm.cancel_flag = opts ? opts->cancel_flag : NULL;
    vm.max_frames = (opts && opts->max_frames > 0u) ? opts->max_frames : 256u;
    if (vm.max_frames > NAPP_MAX_FRAMES) vm.max_frames = NAPP_MAX_FRAMES;
    vm.heap_bytes_limit = (opts && opts->max_arena_bytes > 0u)
                              ? opts->max_arena_bytes
                              : NAPP_DEFAULT_MAX_ARENA_BYTES;
    vm.gc_threshold = vm.heap_bytes_limit / 2u;
    if (vm.gc_threshold < 4096u) vm.gc_threshold = 4096u;
    if (vm.gc_threshold > vm.heap_bytes_limit) vm.gc_threshold = vm.heap_bytes_limit;

    /* Enforce host POLICY_REQUEST & native NPM2 allowlist BEFORE executing instruction 0 (default DENY) */
    if (!vm_init_host_policies_and_natives(&vm, opts, diag)) {
        vm_gc_destroy_all(&vm);
        return false;
    }

    /* Compute bounded operand stack capacity */
    uint32_t max_fn_stack = 16u;
    for (uint32_t mi = 0; mi < linked->module_count; mi++) {
        const napp_package_t *m = linked->modules[mi];
        for (uint32_t i = 0; i < m->func_count; i++) {
            if (m->funcs[i].max_stack > max_fn_stack) max_fn_stack = m->funcs[i].max_stack;
        }
    }
    uint32_t op_cap = max_fn_stack * 16u;
    if (op_cap < 64u) op_cap = 64u;
    if (op_cap > 65536u) op_cap = 65536u;
    vm.op_cap = op_cap;

    vm.op_stack = (np_value_t *)calloc(op_cap, sizeof(np_value_t));
    vm.origin_stack = (uint32_t *)calloc(op_cap, sizeof(uint32_t));
    vm.prep_inner_stack = (uint64_t *)calloc(op_cap, sizeof(uint64_t));
    vm.frames = (rt_frame_t *)calloc(vm.max_frames, sizeof(rt_frame_t));
    vm.module_global_envs = (uint64_t *)calloc(linked->module_count, sizeof(uint64_t));
    if (!vm.op_stack || !vm.origin_stack || !vm.prep_inner_stack || !vm.frames || !vm.module_global_envs) {
        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, 0, "Host OOM initializing VM tables");
        vm_gc_destroy_all(&vm);
        return false;
    }

    /* Initialize per-module GLOBAL environments */
    for (uint32_t mi = 0; mi < linked->module_count; mi++) {
        const napp_package_t *m = linked->modules[mi];
        if (m->global_count == 0u) continue;
        uint64_t genv_h = 0ULL;
        if (!vm_alloc_env(&vm, 0ULL, m->global_count, &genv_h)) {
            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, 0, "Heap OOM allocating GLOBAL env");
            goto abort_clean;
        }
        vm.module_global_envs[mi] = genv_h;
        for (uint32_t gi = 0; gi < m->global_count; gi++) {
            const napp_global_t *g = &m->globals[gi];
            np_value_t init_val = { NP_TAG_LIST, 0u, 0u, 0u, 0ULL };
            if (g->initial_const != NAPP_NONE) {
                np_status cerr = NP_OK;
                mvp_proto_diag_t cproto = MVP_PROTO_NONE;
                if (!vm_materialize_const_rec(&vm, m, g->initial_const, 0u, &init_val, &cerr, &cproto)) {
                    vm_set_err(diag, cerr, cproto, 0, 0, "Failed materializing GLOBAL initialConst");
                    goto abort_clean;
                }
            }
            uint64_t gref_h = 0ULL;
            if (!vm_create_env_binding(&vm, genv_h, 1u /* global Env */, gi, mi, g->type_idx,
                                       init_val, 0ULL, &gref_h)) {
                vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, 0, "Heap OOM initializing GLOBAL binding");
                goto abort_clean;
            }
        }
    }

    const napp_package_t *entry_pkg = linked->modules[0];
    uint32_t entry_fi = entry_pkg->header.entry_func;
    const napp_func_t *entry_fn = &entry_pkg->funcs[entry_fi];
    uint64_t root_env_h = 0ULL;
    if (!vm_alloc_env(&vm, 0ULL, entry_fn->local_count, &root_env_h)) {
        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, entry_fi, entry_fn->code_start,
                   "Heap OOM allocating root lexical env");
        goto abort_clean;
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
    rf->mod_idx = 0u;
    rf->func_idx = entry_fi;
    rf->pc = entry_fn->code_start;
    rf->stack_base = 0u;
    rf->local_count = entry_fn->local_count;

    bool finished = false;
    while (!finished) {
        rt_frame_t *fr = &vm.frames[vm.frame_depth - 1u];
        uint32_t mi = fr->mod_idx;
        uint32_t fi = fr->func_idx;
        uint32_t pc = fr->pc;
        const napp_package_t *pkg = linked->modules[mi];
        const napp_verified_t *ver = ver_by_mod[mi];

        if (vm.cancel_flag && atomic_load_explicit(vm.cancel_flag, memory_order_acquire)) {
            vm_set_err(diag, NP_E_STOP, MVP_PROTO_NONE, fi, pc,
                       "Execution cancelled by host request");
            goto abort_clean;
        }

        if (vm.steps_executed >= vm.max_steps) {
            vm_set_err(diag, NP_E_STOP, MVP_PROTO_TIMEOUT, fi, pc,
                       "Instruction execution budget exhausted (prototype E_TIMEOUT)");
            if (diag) {
                const napp_func_t *function = &pkg->funcs[fi];
                uint32_t closest = function->code_start;
                for (uint32_t i = 0; i < pkg->map_count; i++) {
                    const napp_map_t *map = &pkg->maps[i];
                    if (map->pc >= closest && map->pc <= pc) {
                        closest = map->pc;
                        diag->source_line = map->line_start;
                    }
                }
            }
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
                if (!vm_materialize_const_rec(&vm, pkg, ins->x, 0u, &v, &cerr, &cproto)) {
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
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on ENV_ENTER");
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
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on LOCAL");
                    goto abort_clean;
                }
                lv->owner = env_h;
                lv->route = 0ULL;
                lv->index = ins->x;
                lv->kind = 0u; /* LOCAL */
                lv->depth = (uint16_t)ins->y;
                lv->source_module = mi;
                lv->role_pc = pc;
                lv->borrow_frame_id = 0ULL;
                lv->borrow_env_h = env_h;
                lv->coords = NULL;
                if (!vm_push(&vm, (np_value_t){ NP_TAG_LVALUE, 0u, 0u, 0u, lv_h }, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Operand stack overflow on LOCAL");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_GLOBAL: {
                uint64_t genv_h = vm.module_global_envs[mi];
                const rt_env_t *genv = (const rt_env_t *)vm_resolve_handle(&vm, genv_h, HOBJ_ENV);
                if (!genv || ins->x >= genv->slot_count) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Invalid GLOBAL index");
                    goto abort_clean;
                }
                uint64_t lv_h = 0ULL;
                rt_lvalue_t *lv = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_LVALUE, sizeof(rt_lvalue_t), &lv_h, (void **)&lv)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on GLOBAL");
                    goto abort_clean;
                }
                lv->owner = genv_h;
                lv->route = 0ULL;
                lv->index = ins->x;
                lv->kind = 3u; /* GLOBAL */
                lv->depth = 0u;
                lv->source_module = mi;
                lv->role_pc = pc;
                lv->borrow_frame_id = 0ULL;
                lv->borrow_env_h = genv_h;
                lv->coords = NULL;
                if (!vm_push(&vm, (np_value_t){ NP_TAG_LVALUE, 0u, 0u, 0u, lv_h }, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Operand stack overflow on GLOBAL");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_HOST_REF: {
                if (!vm.policy_caps || !vm.policy_caps[mi] || ins->x >= pkg->policy_count) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc,
                               "HOST_REF policy request not granted");
                    goto abort_clean;
                }
                rt_policy_cap_t *cap = &vm.policy_caps[mi][ins->x];
                if ((cap->effective_mask & NP_ROLE_ACCESS) == 0u ||
                    (cap->live_epoch_ptr && *cap->live_epoch_ptr != cap->expected_epoch)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc,
                               "HOST_REF capability revoked or missing Access grant");
                    goto abort_clean;
                }
                if (cap->host_ref_h == 0ULL) {
                    uint32_t eff_mask = cap->effective_mask;
                    uint64_t exp_epoch = cap->expected_epoch;
                    uint32_t nom_idx = pkg->policies[ins->x].nominal_type_idx;
                    uint32_t sh = vm.shadow_h_cnt;
                    uint64_t ent_h = 0ULL, anc_h = 0ULL, path_h = 0ULL, ref_h = 0ULL;
                    rt_entity_t *ent = NULL;
                    rt_root_anchor_t *anc = NULL;
                    rt_path_t *path = NULL;
                    rt_ref_t *ref = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_ENTITY, sizeof(rt_entity_t), &ent_h, (void **)&ent) ||
                        !vm_shadow_push_h(&vm, ent_h, HOBJ_ENTITY) ||
                        !vm_alloc_handle(&vm, HOBJ_ROOT_ANCHOR, sizeof(rt_root_anchor_t), &anc_h, (void **)&anc) ||
                        !vm_shadow_push_h(&vm, anc_h, HOBJ_ROOT_ANCHOR) ||
                        !vm_alloc_handle(&vm, HOBJ_PATH, sizeof(rt_path_t), &path_h, (void **)&path) ||
                        !vm_shadow_push_h(&vm, path_h, HOBJ_PATH) ||
                        !vm_alloc_handle(&vm, HOBJ_REF, sizeof(rt_ref_t), &ref_h, (void **)&ref)) {
                        vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on HOST_REF");
                        goto abort_clean;
                    }
                    ent = (rt_entity_t *)vm_resolve_handle(&vm, ent_h, HOBJ_ENTITY);
                    anc = (rt_root_anchor_t *)vm_resolve_handle(&vm, anc_h, HOBJ_ROOT_ANCHOR);
                    path = (rt_path_t *)vm_resolve_handle(&vm, path_h, HOBJ_PATH);
                    ref = (rt_ref_t *)vm_resolve_handle(&vm, ref_h, HOBJ_REF);

                    ent->nominal_type = nom_idx;
                    ent->nominal_mod = mi;
                    ent->ceiling = eff_mask;
                    ent->payload = (np_value_t){ NP_TAG_LIST, 0u, 0u, 0u, 0ULL };
                    ent->children_map = 0ULL;
                    ent->closure = 0ULL;

                    anc->target = ent_h;
                    anc->kind = 2u; /* host Entity */
                    anc->policy_index = ins->x;

                    path->parent_route = 0ULL;
                    path->root_anchor = anc_h;
                    path->symbol = 0u;
                    path->approved_mask = eff_mask;
                    path->cap_mod_idx = mi;
                    path->cap_policy_idx = ins->x;
                    path->cap_epoch = exp_epoch;
                    path->is_creator_owner = false;

                    ref->entity = ent_h;
                    ref->route = path_h;
                    ref->borrow_frame_id = 0ULL;
                    ref->ceiling = eff_mask;
                    ref->policy_id = ins->x;

                    vm.shadow_h_cnt = sh;
                    cap->host_ref_h = ref_h;
                }
                if (!vm_push(&vm, (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, cap->host_ref_h }, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Operand stack overflow on HOST_REF");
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
                if (lv->kind == 0u || lv->kind == 3u) {
                    const rt_env_t *env = (const rt_env_t *)vm_resolve_handle(&vm, lv->owner, HOBJ_ENV);
                    if (!env || lv->index >= env->slot_count) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Invalid/exited env on IS_INIT");
                        goto abort_clean;
                    }
                    is_init = env->init_bitmap[lv->index] ? 1ULL : 0ULL;
                } else if (lv->kind == 1u) {
                    const rt_ref_t *pref = (const rt_ref_t *)vm_resolve_handle(&vm, lv->owner, HOBJ_REF);
                    if (!pref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale parent Ref on child IS_INIT"); goto abort_clean; }
                    if (!vm_is_frame_active(&vm, pref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired borrow on child IS_INIT"); goto abort_clean; }
                    const rt_entity_t *pent = (const rt_entity_t *)vm_resolve_handle(&vm, pref->entity, HOBJ_ENTITY);
                    const rt_path_t *ppath = (const rt_path_t *)vm_resolve_handle(&vm, pref->route, HOBJ_PATH);
                    if (!pent || !ppath) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed parent on child IS_INIT"); goto abort_clean; }
                    uint32_t peff = vm_path_live_mask(&vm, ppath) & pref->ceiling & pent->ceiling;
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
                if (!vm_push(&vm, (np_value_t){ NP_TAG_INT, 0u, 0u, 0u, is_init }, pc)) {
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
                if (!lv || (lv->kind != 0u && lv->kind != 3u)) {
                    vm_set_err(diag, lv ? NP_E_TYPE : NP_E_NULL, MVP_PROTO_NONE, fi, pc,
                               "Stale or non-env Lvalue on NEW");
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
                uint32_t anchor_kind = (lv->kind == 3u) ? 1u : 0u;

                uint32_t sh = vm.shadow_h_cnt;
                vm_shadow_push_h(&vm, target_env_h, HOBJ_ENV);

                uint64_t closure_h = 0ULL;
                if (ins->y != NAPP_NONE) {
                    uint64_t cap_env = (pkg->funcs[ins->y].lexical_parent_func != NAPP_NONE) ? fr->current_env : 0ULL;
                    if (cap_env != 0ULL) {
                        np_status berr = NP_OK;
                        mvp_proto_diag_t bproto = MVP_PROTO_NONE;
                        if (!vm_check_env_no_borrows(&vm, cap_env, &berr, &bproto)) {
                            vm.shadow_h_cnt = sh;
                            vm_set_err(diag, berr, bproto, fi, pc,
                                       "Closure capture cannot retain borrowed Ref/Lrow");
                            goto abort_clean;
                        }
                    }
                    rt_closure_t *cl = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_CLOSURE, sizeof(rt_closure_t), &closure_h, (void **)&cl)) {
                        vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM allocating Closure");
                        goto abort_clean;
                    }
                    cl->module = mi;
                    cl->function = ins->y;
                    cl->lexical_env = cap_env;
                    cl->owner_ref = 0ULL;
                }
                np_value_t empty_list = { NP_TAG_LIST, 0u, 0u, 0u, 0ULL };
                uint64_t ref_h = 0ULL;
                if (!vm_create_env_binding(&vm, target_env_h, anchor_kind, target_slot, mi, ins->x,
                                           empty_list, closure_h, &ref_h)) {
                    vm.shadow_h_cnt = sh;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on NEW binding");
                    goto abort_clean;
                }
                vm.shadow_h_cnt = sh;
                if (!vm_push(&vm, (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, ref_h }, pc)) {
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
                if (pv.tag != NP_TAG_REF) { vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, porig, "CHILD requires parent Ref"); goto abort_clean; }
                const rt_ref_t *pref = (const rt_ref_t *)vm_resolve_handle(&vm, pv.bits, HOBJ_REF);
                if (!pref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, porig, "Stale parent Ref on CHILD"); goto abort_clean; }
                if (!vm_is_frame_active(&vm, pref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, porig, "Expired borrow on CHILD"); goto abort_clean; }
                const rt_entity_t *pent = (const rt_entity_t *)vm_resolve_handle(&vm, pref->entity, HOBJ_ENTITY);
                const rt_path_t *ppath = (const rt_path_t *)vm_resolve_handle(&vm, pref->route, HOBJ_PATH);
                if (!pent || !ppath) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, porig, "Destroyed parent on CHILD"); goto abort_clean; }
                uint32_t peff = vm_path_live_mask(&vm, ppath) & pref->ceiling & pent->ceiling;
                if ((peff & (NP_ROLE_ACCESS | NP_ROLE_ENTER)) != (NP_ROLE_ACCESS | NP_ROLE_ENTER)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Access/Enter grant on CHILD");
                    goto abort_clean;
                }
                const rt_child_entry_t *ce = vm_find_child(&vm, pent, ins->x);
                if (!ce) { vm_set_err(diag, NP_E_NOT_FOUND, MVP_PROTO_NONE, fi, pc, "Child symbol not found on CHILD"); goto abort_clean; }
                const rt_ref_t *cref = (const rt_ref_t *)vm_resolve_handle(&vm, ce->bound_ref.bits, HOBJ_REF);
                if (!cref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale child Ref on CHILD"); goto abort_clean; }
                uint64_t child_route = cref->route;
                uint64_t pborrow = pref->borrow_frame_id;
                uint32_t sh = vm.shadow_h_cnt;
                vm_shadow_push_h(&vm, pv.bits, HOBJ_REF);
                vm_shadow_push_h(&vm, child_route, HOBJ_PATH);
                uint64_t lv_h = 0ULL;
                rt_lvalue_t *lv = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_LVALUE, sizeof(rt_lvalue_t), &lv_h, (void **)&lv)) {
                    vm.shadow_h_cnt = sh;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on CHILD");
                    goto abort_clean;
                }
                lv->owner = pv.bits;
                lv->route = child_route;
                lv->index = ins->x;
                lv->kind = 1u; /* CHILD */
                lv->depth = 0u;
                lv->source_module = mi;
                lv->role_pc = pc;
                lv->borrow_frame_id = pborrow;
                lv->borrow_env_h = 0ULL;
                lv->coords = NULL;
                vm.shadow_h_cnt = sh;
                if (!vm_push(&vm, (np_value_t){ NP_TAG_LVALUE, 0u, 0u, 0u, lv_h }, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on CHILD");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_NEW_CHILD: {
                np_value_t pv;
                uint32_t porig = pc;
                if (!vm_pop(&vm, &pv, &porig)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on NEW_CHILD"); goto abort_clean; }
                if (pv.tag != NP_TAG_REF) { vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, porig, "NEW_CHILD requires owner Ref"); goto abort_clean; }
                const rt_ref_t *pref = (const rt_ref_t *)vm_resolve_handle(&vm, pv.bits, HOBJ_REF);
                if (!pref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, porig, "Stale owner Ref on NEW_CHILD"); goto abort_clean; }
                if (!vm_is_frame_active(&vm, pref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, porig, "Expired borrow on NEW_CHILD"); goto abort_clean; }
                const rt_entity_t *pent = (const rt_entity_t *)vm_resolve_handle(&vm, pref->entity, HOBJ_ENTITY);
                const rt_path_t *ppath = (const rt_path_t *)vm_resolve_handle(&vm, pref->route, HOBJ_PATH);
                if (!pent || !ppath) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, porig, "Destroyed owner on NEW_CHILD"); goto abort_clean; }
                uint32_t peff = vm_path_live_mask(&vm, ppath) & pref->ceiling & pent->ceiling;
                if ((peff & (NP_ROLE_ACCESS | NP_ROLE_ENTER)) != (NP_ROLE_ACCESS | NP_ROLE_ENTER) ||
                    !ppath->is_creator_owner) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing creator/Enter grant on NEW_CHILD");
                    goto abort_clean;
                }
                if (vm_find_child(&vm, pent, ins->x) != NULL) {
                    vm_set_err(diag, NP_E_DUPLICATE, MVP_PROTO_NONE, fi, pc, "Duplicate child on NEW_CHILD");
                    goto abort_clean;
                }
                if (ins->z != NAPP_NONE && pref->borrow_frame_id != 0ULL) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc,
                               "Child closure cannot capture borrowed owner Ref");
                    goto abort_clean;
                }

                uint64_t parent_ent_h = pref->entity;
                uint64_t parent_route_h = pref->route;
                uint64_t parent_anchor_h = ppath->root_anchor;
                uint32_t parent_cap_mod = ppath->cap_mod_idx;
                uint32_t parent_cap_pol = ppath->cap_policy_idx;
                uint64_t parent_cap_epoch = ppath->cap_epoch;
                uint32_t sh = vm.shadow_h_cnt;
                vm_shadow_push_h(&vm, pv.bits, HOBJ_REF);
                vm_shadow_push_h(&vm, parent_ent_h, HOBJ_ENTITY);

                uint64_t cclosure_h = 0ULL;
                if (ins->z != NAPP_NONE) {
                    uint64_t cap_env = (pkg->funcs[ins->z].lexical_parent_func != NAPP_NONE) ? fr->current_env : 0ULL;
                    if (cap_env != 0ULL) {
                        np_status berr = NP_OK;
                        mvp_proto_diag_t bproto = MVP_PROTO_NONE;
                        if (!vm_check_env_no_borrows(&vm, cap_env, &berr, &bproto)) {
                            vm.shadow_h_cnt = sh;
                            vm_set_err(diag, berr, bproto, fi, pc, "Child closure capture cannot retain borrow");
                            goto abort_clean;
                        }
                    }
                    rt_closure_t *cl = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_CLOSURE, sizeof(rt_closure_t), &cclosure_h, (void **)&cl) ||
                        !vm_shadow_push_h(&vm, cclosure_h, HOBJ_CLOSURE)) {
                        vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM allocating child Closure");
                        goto abort_clean;
                    }
                    cl->module = mi;
                    cl->function = ins->z;
                    cl->lexical_env = cap_env;
                    cl->owner_ref = pv.bits;
                }

                uint64_t cent_h = 0ULL, cpath_h = 0ULL, cref_h = 0ULL;
                rt_entity_t *cent = NULL;
                rt_path_t *cpath = NULL;
                rt_ref_t *cref = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_ENTITY, sizeof(rt_entity_t), &cent_h, (void **)&cent) ||
                    !vm_shadow_push_h(&vm, cent_h, HOBJ_ENTITY) ||
                    !vm_alloc_handle(&vm, HOBJ_PATH, sizeof(rt_path_t), &cpath_h, (void **)&cpath) ||
                    !vm_shadow_push_h(&vm, cpath_h, HOBJ_PATH) ||
                    !vm_alloc_handle(&vm, HOBJ_REF, sizeof(rt_ref_t), &cref_h, (void **)&cref) ||
                    !vm_shadow_push_h(&vm, cref_h, HOBJ_REF)) {
                    vm.shadow_h_cnt = sh;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on NEW_CHILD");
                    goto abort_clean;
                }
                cent->nominal_type = ins->y;
                cent->nominal_mod = mi;
                cent->ceiling = LOCAL_OWNER_MASK;
                cent->payload = (np_value_t){ NP_TAG_LIST, 0u, 0u, 0u, 0ULL };
                cent->children_map = 0ULL;
                cent->closure = cclosure_h;

                cpath->parent_route = parent_route_h;
                cpath->root_anchor = parent_anchor_h;
                cpath->symbol = ins->x;
                cpath->approved_mask = LOCAL_OWNER_MASK;
                cpath->cap_mod_idx = parent_cap_mod;
                cpath->cap_policy_idx = parent_cap_pol;
                cpath->cap_epoch = parent_cap_epoch;
                cpath->is_creator_owner = true;

                cref->entity = cent_h;
                cref->route = cpath_h;
                cref->borrow_frame_id = 0ULL;
                cref->ceiling = LOCAL_OWNER_MASK;
                cref->policy_id = 0u;

                np_value_t child_ref_val = { NP_TAG_REF, 0u, 0u, 0u, cref_h };
                if (!vm_add_child_entry(&vm, parent_ent_h, ins->x, child_ref_val)) {
                    vm.shadow_h_cnt = sh;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM updating child map");
                    goto abort_clean;
                }
                vm.shadow_h_cnt = sh;
                if (!vm_push(&vm, child_ref_val, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on NEW_CHILD");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_HAS_CHILD: {
                np_value_t pv;
                uint32_t porig = pc;
                if (!vm_pop(&vm, &pv, &porig)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on HAS_CHILD"); goto abort_clean; }
                if (pv.tag != NP_TAG_REF) { vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, porig, "HAS_CHILD requires owner Ref"); goto abort_clean; }
                const rt_ref_t *pref = (const rt_ref_t *)vm_resolve_handle(&vm, pv.bits, HOBJ_REF);
                if (!pref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, porig, "Stale owner Ref on HAS_CHILD"); goto abort_clean; }
                if (!vm_is_frame_active(&vm, pref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, porig, "Expired borrow on HAS_CHILD"); goto abort_clean; }
                const rt_entity_t *pent = (const rt_entity_t *)vm_resolve_handle(&vm, pref->entity, HOBJ_ENTITY);
                const rt_path_t *ppath = (const rt_path_t *)vm_resolve_handle(&vm, pref->route, HOBJ_PATH);
                if (!pent || !ppath) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, porig, "Destroyed owner on HAS_CHILD"); goto abort_clean; }
                uint32_t peff = vm_path_live_mask(&vm, ppath) & pref->ceiling & pent->ceiling;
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
                    if (cref && cent && cpath && ((vm_path_live_mask(&vm, cpath) & cref->ceiling & cent->ceiling) & NP_ROLE_ACCESS) != 0u) {
                        found = 1ULL;
                    }
                }
                if (!vm_push(&vm, (np_value_t){ NP_TAG_INT, 0u, 0u, 0u, found }, pc)) {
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
                if (!lv) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale Lvalue on BIND"); goto abort_clean; }
                {
                    np_status berr = NP_OK;
                    mvp_proto_diag_t bproto = MVP_PROTO_NONE;
                    if (!vm_check_borrow_escape(&vm, rhs, &berr, &bproto)) {
                        vm_set_err(diag, berr, bproto, fi, pc,
                                   berr == NP_E_PERMISSION
                                       ? "Borrowed Ref/Lrow/closure cannot escape into permanent BIND"
                                       : "Invalid or resource-exceeded RHS graph on BIND");
                        goto abort_clean;
                    }
                }

                uint32_t sh = vm.shadow_h_cnt;
                uint32_t sv = vm.shadow_v_cnt;
                vm_shadow_push_h(&vm, lval.bits, HOBJ_LVALUE);
                vm_shadow_push_v(&vm, rhs);

                if (lv->kind == 0u || lv->kind == 3u) {
                    uint64_t target_env_h = lv->owner;
                    uint32_t target_slot = lv->index;
                    uint32_t anchor_kind = (lv->kind == 3u) ? 1u : 0u;
                    if (!vm_resolve_handle(&vm, target_env_h, HOBJ_ENV)) {
                        vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv;
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Exited lexical env on BIND");
                        goto abort_clean;
                    }
                    if (rhs.tag == NP_TAG_REF) {
                        const rt_ref_t *sref = (const rt_ref_t *)vm_resolve_handle(&vm, rhs.bits, HOBJ_REF);
                        const rt_entity_t *sent = sref ? (const rt_entity_t *)vm_resolve_handle(&vm, sref->entity, HOBJ_ENTITY) : NULL;
                        const rt_path_t *spath = sref ? (const rt_path_t *)vm_resolve_handle(&vm, sref->route, HOBJ_PATH) : NULL;
                        if (!sref || !sent || !spath) {
                            vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv;
                            vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale entity/route on alias BIND");
                            goto abort_clean;
                        }
                        if (sref->borrow_frame_id != 0ULL) {
                            vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv;
                            vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Borrowed Ref cannot escape into BIND");
                            goto abort_clean;
                        }
                        uint32_t eff_ceil = vm_path_live_mask(&vm, spath) & sref->ceiling & sent->ceiling & LOCAL_OWNER_MASK;
                        uint32_t scap_mod = spath->cap_mod_idx;
                        uint32_t scap_pol = spath->cap_policy_idx;
                        uint64_t scap_epoch = spath->cap_epoch;
                        uint64_t sent_h = sref->entity;
                        uint64_t anchor_h = 0, path_h = 0, ref_h = 0;
                        rt_root_anchor_t *anc = NULL;
                        rt_path_t *npath = NULL;
                        rt_ref_t *nref = NULL;
                        if (!vm_alloc_handle(&vm, HOBJ_ROOT_ANCHOR, sizeof(rt_root_anchor_t), &anchor_h, (void **)&anc) ||
                            !vm_shadow_push_h(&vm, anchor_h, HOBJ_ROOT_ANCHOR) ||
                            !vm_alloc_handle(&vm, HOBJ_PATH, sizeof(rt_path_t), &path_h, (void **)&npath) ||
                            !vm_shadow_push_h(&vm, path_h, HOBJ_PATH) ||
                            !vm_alloc_handle(&vm, HOBJ_REF, sizeof(rt_ref_t), &ref_h, (void **)&nref)) {
                            vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv;
                            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on alias BIND");
                            goto abort_clean;
                        }
                        anc->target = target_env_h;
                        anc->kind = anchor_kind;
                        anc->policy_index = NAPP_NONE;
                        npath->parent_route = 0ULL;
                        npath->root_anchor = anchor_h;
                        npath->symbol = target_slot;
                        npath->approved_mask = eff_ceil;
                        npath->cap_mod_idx = scap_mod;
                        npath->cap_policy_idx = scap_pol;
                        npath->cap_epoch = scap_epoch;
                        npath->is_creator_owner = false;
                        nref->entity = sent_h;
                        nref->route = path_h;
                        nref->borrow_frame_id = 0ULL;
                        nref->ceiling = eff_ceil;
                        nref->policy_id = 0u;
                        rt_env_t *env = (rt_env_t *)vm_resolve_handle(&vm, target_env_h, HOBJ_ENV);
                        env->bound_refs[target_slot] = (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, ref_h };
                        env->init_bitmap[target_slot] = 1u;
                    } else {
                        uint64_t ref_h = 0;
                        if (!vm_create_env_binding(&vm, target_env_h, anchor_kind, target_slot, mi, 0u, rhs, 0ULL, &ref_h)) {
                            vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv;
                            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on value BIND");
                            goto abort_clean;
                        }
                    }
                } else if (lv->kind == 1u) {
                    uint64_t parent_ref_h = lv->owner;
                    uint32_t sym_str = lv->index;
                    const rt_ref_t *pref = (const rt_ref_t *)vm_resolve_handle(&vm, parent_ref_h, HOBJ_REF);
                    if (!pref) { vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv; vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale parent Ref on child BIND"); goto abort_clean; }
                    if (!vm_is_frame_active(&vm, pref->borrow_frame_id)) { vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv; vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired borrow on child BIND"); goto abort_clean; }
                    const rt_entity_t *pent = (const rt_entity_t *)vm_resolve_handle(&vm, pref->entity, HOBJ_ENTITY);
                    const rt_path_t *ppath = (const rt_path_t *)vm_resolve_handle(&vm, pref->route, HOBJ_PATH);
                    if (!pent || !ppath) { vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv; vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed parent on child BIND"); goto abort_clean; }
                    uint32_t peff = vm_path_live_mask(&vm, ppath) & pref->ceiling & pent->ceiling;
                    if ((peff & (NP_ROLE_ACCESS | NP_ROLE_ENTER)) != (NP_ROLE_ACCESS | NP_ROLE_ENTER)) {
                        vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv;
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Enter grant on child BIND");
                        goto abort_clean;
                    }
                    rt_child_entry_t *ce = vm_find_child(&vm, pent, sym_str);
                    if (!ce) { vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv; vm_set_err(diag, NP_E_NOT_FOUND, MVP_PROTO_NONE, fi, pc, "Child missing on child BIND"); goto abort_clean; }
                    const rt_ref_t *old_cref = (const rt_ref_t *)vm_resolve_handle(&vm, ce->bound_ref.bits, HOBJ_REF);
                    const rt_entity_t *old_cent = old_cref ? (const rt_entity_t *)vm_resolve_handle(&vm, old_cref->entity, HOBJ_ENTITY) : NULL;
                    const rt_path_t *old_cpath = old_cref ? (const rt_path_t *)vm_resolve_handle(&vm, old_cref->route, HOBJ_PATH) : NULL;
                    if (old_cref && old_cent && old_cpath &&
                        ((vm_path_live_mask(&vm, old_cpath) & old_cref->ceiling & old_cent->ceiling) & NP_ROLE_BIND) == 0u) {
                        vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv;
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Bind grant on child BIND");
                        goto abort_clean;
                    }
                    uint64_t parent_ent_h = pref->entity;
                    uint64_t parent_route_h = pref->route;
                    uint64_t parent_anchor_h = ppath->root_anchor;
                    uint32_t parent_cap_mod = ppath->cap_mod_idx;
                    uint32_t parent_cap_pol = ppath->cap_policy_idx;
                    uint64_t parent_cap_epoch = ppath->cap_epoch;
                    uint64_t new_ref_h = 0ULL;
                    if (rhs.tag == NP_TAG_REF) {
                        const rt_ref_t *sref = (const rt_ref_t *)vm_resolve_handle(&vm, rhs.bits, HOBJ_REF);
                        const rt_entity_t *sent = sref ? (const rt_entity_t *)vm_resolve_handle(&vm, sref->entity, HOBJ_ENTITY) : NULL;
                        const rt_path_t *spath = sref ? (const rt_path_t *)vm_resolve_handle(&vm, sref->route, HOBJ_PATH) : NULL;
                        if (!sref || !sent || !spath) { vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv; vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale Ref RHS on child alias BIND"); goto abort_clean; }
                        if (sref->borrow_frame_id != 0ULL) { vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv; vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Borrowed Ref cannot escape into child BIND"); goto abort_clean; }
                        uint32_t eff_ceil = vm_path_live_mask(&vm, spath) & sref->ceiling & sent->ceiling & LOCAL_OWNER_MASK;
                        uint32_t scap_mod = spath->cap_mod_idx;
                        uint32_t scap_pol = spath->cap_policy_idx;
                        uint64_t scap_epoch = spath->cap_epoch;
                        uint64_t sent_h = sref->entity;
                        uint64_t path_h = 0ULL;
                        rt_path_t *npath = NULL;
                        rt_ref_t *nref = NULL;
                        if (!vm_alloc_handle(&vm, HOBJ_PATH, sizeof(rt_path_t), &path_h, (void **)&npath) ||
                            !vm_shadow_push_h(&vm, path_h, HOBJ_PATH) ||
                            !vm_alloc_handle(&vm, HOBJ_REF, sizeof(rt_ref_t), &new_ref_h, (void **)&nref)) {
                            vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv;
                            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on child alias BIND");
                            goto abort_clean;
                        }
                        npath->parent_route = parent_route_h;
                        npath->root_anchor = parent_anchor_h;
                        npath->symbol = sym_str;
                        npath->approved_mask = eff_ceil;
                        npath->cap_mod_idx = (scap_pol != NAPP_NONE) ? scap_mod : parent_cap_mod;
                        npath->cap_policy_idx = (scap_pol != NAPP_NONE) ? scap_pol : parent_cap_pol;
                        npath->cap_epoch = (scap_pol != NAPP_NONE) ? scap_epoch : parent_cap_epoch;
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
                            !vm_shadow_push_h(&vm, ent_h, HOBJ_ENTITY) ||
                            !vm_alloc_handle(&vm, HOBJ_PATH, sizeof(rt_path_t), &path_h, (void **)&npath) ||
                            !vm_shadow_push_h(&vm, path_h, HOBJ_PATH) ||
                            !vm_alloc_handle(&vm, HOBJ_REF, sizeof(rt_ref_t), &new_ref_h, (void **)&nref)) {
                            vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv;
                            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on child value BIND");
                            goto abort_clean;
                        }
                        nent->nominal_type = 0u;
                        nent->nominal_mod = mi;
                        nent->ceiling = LOCAL_OWNER_MASK;
                        nent->payload = rhs;
                        nent->children_map = 0ULL;
                        nent->closure = 0ULL;
                        npath->parent_route = parent_route_h;
                        npath->root_anchor = parent_anchor_h;
                        npath->symbol = sym_str;
                        npath->approved_mask = LOCAL_OWNER_MASK;
                        npath->cap_mod_idx = parent_cap_mod;
                        npath->cap_policy_idx = parent_cap_pol;
                        npath->cap_epoch = parent_cap_epoch;
                        npath->is_creator_owner = true;
                        nref->entity = ent_h;
                        nref->route = path_h;
                        nref->borrow_frame_id = 0ULL;
                        nref->ceiling = LOCAL_OWNER_MASK;
                        nref->policy_id = 0u;
                    }
                    pent = (const rt_entity_t *)vm_resolve_handle(&vm, parent_ent_h, HOBJ_ENTITY);
                    ce = vm_find_child(&vm, pent, sym_str);
                    if (!ce) { vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv; vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Child map vanished during BIND"); goto abort_clean; }
                    ce->bound_ref = (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, new_ref_h };
                } else {
                    vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv;
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "BIND target cannot be ROW Lvalue");
                    goto abort_clean;
                }
                vm.shadow_h_cnt = sh;
                vm.shadow_v_cnt = sv;
                break;
            }

            case NP_OP_SLOT_REF: {
                np_value_t lval;
                if (!vm_pop(&vm, &lval, NULL) || lval.tag != NP_TAG_LVALUE) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "SLOT_REF expects Lvalue");
                    goto abort_clean;
                }
                const rt_lvalue_t *lv = (const rt_lvalue_t *)vm_resolve_handle(&vm, lval.bits, HOBJ_LVALUE);
                if (!lv) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale Lvalue on SLOT_REF"); goto abort_clean; }
                np_value_t bound = { NP_TAG_NULL, 0u, 0u, 0u, 0ULL };
                if (lv->kind == 0u || lv->kind == 3u) {
                    const rt_env_t *env = (const rt_env_t *)vm_resolve_handle(&vm, lv->owner, HOBJ_ENV);
                    if (!env || lv->index >= env->slot_count || !env->init_bitmap[lv->index]) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "SLOT_REF on uninitialized/exited slot");
                        goto abort_clean;
                    }
                    bound = env->bound_refs[lv->index];
                } else if (lv->kind == 1u) {
                    const rt_ref_t *pref = (const rt_ref_t *)vm_resolve_handle(&vm, lv->owner, HOBJ_REF);
                    if (!pref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale parent Ref on child SLOT_REF"); goto abort_clean; }
                    if (!vm_is_frame_active(&vm, pref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired borrow on child SLOT_REF"); goto abort_clean; }
                    const rt_entity_t *pent = (const rt_entity_t *)vm_resolve_handle(&vm, pref->entity, HOBJ_ENTITY);
                    const rt_path_t *ppath = (const rt_path_t *)vm_resolve_handle(&vm, pref->route, HOBJ_PATH);
                    if (!pent || !ppath) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed parent on child SLOT_REF"); goto abort_clean; }
                    uint32_t peff = vm_path_live_mask(&vm, ppath) & pref->ceiling & pent->ceiling;
                    if ((peff & (NP_ROLE_ACCESS | NP_ROLE_ENTER)) != (NP_ROLE_ACCESS | NP_ROLE_ENTER)) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Enter grant on child SLOT_REF");
                        goto abort_clean;
                    }
                    const rt_child_entry_t *ce = vm_find_child(&vm, pent, lv->index);
                    if (!ce) { vm_set_err(diag, NP_E_NOT_FOUND, MVP_PROTO_NONE, fi, pc, "Child missing on SLOT_REF"); goto abort_clean; }
                    bound = ce->bound_ref;
                } else {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "SLOT_REF invalid Lvalue kind");
                    goto abort_clean;
                }
                if (bound.tag != NP_TAG_REF) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Slot does not hold Ref"); goto abort_clean; }
                const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, bound.bits, HOBJ_REF);
                const rt_entity_t *ent = ref ? (const rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY) : NULL;
                const rt_path_t *path = ref ? (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH) : NULL;
                if (!ref || !ent || !path) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed Entity/Path on SLOT_REF"); goto abort_clean; }
                uint32_t eff = vm_path_live_mask(&vm, path) & ref->ceiling & ent->ceiling;
                if ((eff & NP_ROLE_ACCESS) == 0u) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Access grant on SLOT_REF"); goto abort_clean; }
                if (!vm_push(&vm, bound, pc)) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on SLOT_REF"); goto abort_clean; }
                break;
            }

            case NP_OP_READ: {
                np_value_t rv;
                if (!vm_pop(&vm, &rv, NULL)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on READ"); goto abort_clean; }
                if (rv.tag != NP_TAG_REF) { vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "READ requires Ref tag 9"); goto abort_clean; }
                const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, rv.bits, HOBJ_REF);
                if (!ref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale Ref on READ"); goto abort_clean; }
                if (!vm_is_frame_active(&vm, ref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired borrow on READ"); goto abort_clean; }
                const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                if (!ent || !path) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed entity on READ"); goto abort_clean; }
                uint32_t eff = vm_path_live_mask(&vm, path) & ref->ceiling & ent->ceiling;
                if ((eff & NP_ROLE_ACCESS) == 0u || (eff & ins->x) != ins->x) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Read/Configure grant on READ");
                    goto abort_clean;
                }
                if (ent->payload.tag == NP_TAG_NULL) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "READ selected NULL payload"); goto abort_clean; }
                if (!vm_push(&vm, ent->payload, pc)) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on READ"); goto abort_clean; }
                break;
            }

            case NP_OP_SELF: {
                if (fr->receiver_ref == 0ULL) {
                    vm_set_err(diag, NP_E_CONTEXT, MVP_PROTO_NONE, fi, pc, "SELF without active receiver Ref");
                    goto abort_clean;
                }
                if (!vm_push(&vm, (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, fr->receiver_ref }, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on SELF");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_DESTINATION: {
                if (fr->destination_ref == 0ULL) {
                    vm_set_err(diag, NP_E_CONTEXT, MVP_PROTO_NONE, fi, pc, "DESTINATION without active destination Ref");
                    goto abort_clean;
                }
                if (!vm_push(&vm, (np_value_t){ NP_TAG_REF, 0u, 0u, 0u, fr->destination_ref }, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on DESTINATION");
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
                np_value_t res_v;
                if (ps->mode == NP_MODE_VALUE) {
                    res_v = ps->value;
                } else if (ps->mode == NP_MODE_REF) {
                    const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, ps->value.bits, HOBJ_REF);
                    if (!ref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale REF param on PARAM"); goto abort_clean; }
                    if (!vm_is_frame_active(&vm, ref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired REF borrow on PARAM"); goto abort_clean; }
                    const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                    const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                    if (!ent || !path) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed REF param on PARAM"); goto abort_clean; }
                    uint32_t eff = vm_path_live_mask(&vm, path) & ref->ceiling & ent->ceiling;
                    if ((eff & NP_ROLE_ACCESS) == 0u || (eff & ins->y) != ins->y) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing grant reading REF param");
                        goto abort_clean;
                    }
                    if (ent->payload.tag == NP_TAG_NULL) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "NULL REF param payload"); goto abort_clean; }
                    res_v = ent->payload;
                } else if (ps->mode == NP_MODE_ROW) {
                    const rt_lvalue_t *lv = NULL;
                    const rt_ref_t *ref = NULL;
                    rt_entity_t *ent = NULL;
                    uint32_t err_pc = pc;
                    np_status rerr = NP_OK;
                    if (!vm_resolve_row_lvalue(&vm, ps->value, ins->y, pc, &lv, &ref, &ent, NULL, &res_v, &err_pc, &rerr)) {
                        vm_set_err(diag, rerr, MVP_PROTO_NONE, fi, err_pc, "ROW param validation failed on PARAM");
                        goto abort_clean;
                    }
                    if (res_v.tag == NP_TAG_NULL) {
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, lv->coords[lv->depth - 1u].source_pc,
                                   "PARAM consumed NULL ROW slot");
                        goto abort_clean;
                    }
                } else {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "Unknown param mode");
                    goto abort_clean;
                }
                if (!vm_push(&vm, res_v, pc)) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on PARAM"); goto abort_clean; }
                break;
            }

            case NP_OP_PARAM_REF: {
                if (ins->x == 0u || ins->x > fr->param_count) {
                    vm_set_err(diag, NP_E_INDEX, MVP_PROTO_NONE, fi, pc, "PARAM_REF ordinal out of range");
                    goto abort_clean;
                }
                const rt_param_sidecar_t *ps = &fr->params[ins->x - 1u];
                if (ps->mode != NP_MODE_REF) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "PARAM_REF on non-REF ordinal");
                    goto abort_clean;
                }
                if (!vm_push(&vm, ps->value, pc)) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on PARAM_REF"); goto abort_clean; }
                break;
            }

            case NP_OP_PARAM_ROW: {
                if (ins->x == 0u || ins->x > fr->param_count) {
                    vm_set_err(diag, NP_E_INDEX, MVP_PROTO_NONE, fi, pc, "PARAM_ROW ordinal out of range");
                    goto abort_clean;
                }
                const rt_param_sidecar_t *ps = &fr->params[ins->x - 1u];
                if (ps->mode != NP_MODE_ROW) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "PARAM_ROW on non-ROW ordinal");
                    goto abort_clean;
                }
                if (!vm_push(&vm, ps->value, pc)) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on PARAM_ROW"); goto abort_clean; }
                break;
            }

            case NP_OP_LIST:
            case NP_OP_GROUP: {
                uint32_t n = ins->x;
                if (vm.sp < n) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on LIST/GROUP"); goto abort_clean; }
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
                    /* Keep all n items rooted on op_stack until after vector allocation! */
                    uint32_t sh = vm.shadow_h_cnt;
                    uint64_t vh = 0ULL;
                    rt_vector_t *vec = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_VECTOR, sizeof(rt_vector_t), &vh, (void **)&vec) ||
                        !vm_shadow_push_h(&vm, vh, HOBJ_VECTOR)) {
                        vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on LIST/GROUP");
                        goto abort_clean;
                    }
                    np_value_t *items = (np_value_t *)vm_handle_suballoc(&vm, vh, (size_t)n * sizeof(np_value_t));
                    if (!items) {
                        vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on LIST/GROUP items");
                        goto abort_clean;
                    }
                    vec = (rt_vector_t *)vm_resolve_handle(&vm, vh, HOBJ_VECTOR);
                    vec->items = items;
                    for (uint32_t k = n; k > 0u; k--) {
                        np_value_t raw, elem;
                        vm_pop(&vm, &raw, NULL);
                        np_status cerr = NP_OK;
                        if (!convert_to_list_element(raw, &elem, &cerr)) {
                            vm.shadow_h_cnt = sh;
                            vm_set_err(diag, cerr, MVP_PROTO_NONE, fi, pc, "Invalid element in LIST/GROUP");
                            goto abort_clean;
                        }
                        items[k - 1u] = elem;
                    }
                    vec->length = n;
                    vm.shadow_h_cnt = sh;
                    out_v = (np_value_t){ ins->op == NP_OP_LIST ? NP_TAG_LIST : NP_TAG_RESULT, 0u, 0u, 0u, vh };
                }
                if (!vm_push(&vm, out_v, pc)) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on LIST/GROUP"); goto abort_clean; }
                break;
            }

            case NP_OP_SELECT: {
                uint32_t dims = ins->x;
                if (dims == 0u || dims > VM_GRAPH_MAX_DEPTH || vm.sp < dims + 1u) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Invalid dims or underflow on SELECT");
                    goto abort_clean;
                }
                np_value_t raw_coords[VM_GRAPH_MAX_DEPTH];
                rt_row_coord_t coords[VM_GRAPH_MAX_DEPTH];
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
                    if (!ref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, base_pc, "Stale base Ref on SELECT"); goto abort_clean; }
                    if (!vm_is_frame_active(&vm, ref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, base_pc, "Expired borrow on SELECT"); goto abort_clean; }
                    const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                    const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                    if (!ent || !path) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, base_pc, "Destroyed base entity on SELECT"); goto abort_clean; }
                    uint32_t eff = vm_path_live_mask(&vm, path) & ref->ceiling & ent->ceiling;
                    if ((eff & (NP_ROLE_ACCESS | NP_ROLE_READ)) != (NP_ROLE_ACCESS | NP_ROLE_READ)) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Access/Read grant on SELECT");
                        goto abort_clean;
                    }
                    container = ent->payload;
                }
                if (container.tag == NP_TAG_NULL) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, base_pc, "SELECT on NULL container"); goto abort_clean; }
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
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, coords[dims - 1u].source_pc, "SELECT consumed NULL slot");
                    goto abort_clean;
                }
                if (!vm_push(&vm, elem, pc)) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on SELECT"); goto abort_clean; }
                break;
            }

            case NP_OP_ROW_TARGET: {
                uint32_t dims = ins->x;
                if (dims == 0u || dims > VM_GRAPH_MAX_DEPTH || vm.sp < dims + 1u) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Invalid dims or underflow on ROW_TARGET");
                    goto abort_clean;
                }
                np_value_t raw_coords[VM_GRAPH_MAX_DEPTH];
                rt_row_coord_t coords[VM_GRAPH_MAX_DEPTH];
                for (uint32_t k = dims; k > 0u; k--) {
                    uint32_t cpc = pc;
                    vm_pop(&vm, &raw_coords[k - 1u], &cpc);
                    coords[k - 1u].source_pc = cpc;
                    coords[k - 1u].reserved = 0u;
                }
                np_value_t base_v;
                uint32_t base_pc = pc;
                vm_pop(&vm, &base_v, &base_pc);

                if (base_v.tag != NP_TAG_REF) { vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, base_pc, "ROW_TARGET requires live Ref base"); goto abort_clean; }
                const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, base_v.bits, HOBJ_REF);
                if (!ref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, base_pc, "Stale owner Ref on ROW_TARGET"); goto abort_clean; }
                if (!vm_is_frame_active(&vm, ref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, base_pc, "Expired borrow on ROW_TARGET"); goto abort_clean; }
                const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                if (!ent || !path) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, base_pc, "Destroyed entity/route on ROW_TARGET"); goto abort_clean; }
                uint32_t eff = vm_path_live_mask(&vm, path) & ref->ceiling & ent->ceiling;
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
                uint32_t sh = vm.shadow_h_cnt;
                vm_shadow_push_h(&vm, base_v.bits, HOBJ_REF);
                vm_shadow_push_h(&vm, route_h, HOBJ_PATH);

                uint64_t lv_h = 0ULL;
                rt_lvalue_t *lv = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_LVALUE, sizeof(rt_lvalue_t), &lv_h, (void **)&lv) ||
                    !vm_shadow_push_h(&vm, lv_h, HOBJ_LVALUE)) {
                    vm.shadow_h_cnt = sh;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on ROW_TARGET");
                    goto abort_clean;
                }
                rt_row_coord_t *heap_coords = (rt_row_coord_t *)vm_handle_suballoc(
                    &vm, lv_h, (size_t)dims * sizeof(rt_row_coord_t));
                if (!heap_coords) {
                    vm.shadow_h_cnt = sh;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on ROW_TARGET coords");
                    goto abort_clean;
                }
                memcpy(heap_coords, coords, (size_t)dims * sizeof(rt_row_coord_t));
                lv = (rt_lvalue_t *)vm_resolve_handle(&vm, lv_h, HOBJ_LVALUE);
                lv->owner = base_v.bits;
                lv->route = route_h;
                lv->index = 0u;
                lv->kind = 2u; /* ROW */
                lv->depth = (uint16_t)dims;
                lv->source_module = mi;
                lv->role_pc = pc;
                lv->borrow_frame_id = fr->frame_id;
                lv->borrow_env_h = fr->current_env;
                lv->coords = heap_coords;
                vm.shadow_h_cnt = sh;
                if (!vm_push(&vm, (np_value_t){ NP_TAG_LVALUE, 0u, 0u, 0u, lv_h }, pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on ROW_TARGET");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_READ_ROW: {
                np_value_t lval;
                if (!vm_pop(&vm, &lval, NULL)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on READ_ROW"); goto abort_clean; }
                const rt_lvalue_t *lv = NULL;
                const rt_ref_t *ref = NULL;
                rt_entity_t *ent = NULL;
                np_value_t elem;
                uint32_t err_pc = pc;
                np_status rerr = NP_OK;
                if (!vm_resolve_row_lvalue(&vm, lval, ins->x, pc, &lv, &ref, &ent, NULL, &elem, &err_pc, &rerr)) {
                    vm_set_err(diag, rerr, MVP_PROTO_NONE, fi, err_pc, "READ_ROW validation failed");
                    goto abort_clean;
                }
                if (elem.tag == NP_TAG_NULL) {
                    vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, lv->coords[lv->depth - 1u].source_pc, "READ_ROW consumed NULL slot");
                    goto abort_clean;
                }
                if (!vm_push(&vm, elem, pc)) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on READ_ROW"); goto abort_clean; }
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
                                           &lv, &ref, &ent, NULL, &old_elem, &err_pc, &rerr)) {
                    vm_set_err(diag, rerr, MVP_PROTO_NONE, fi, err_pc, "REPLACE target/grant/bounds check failed");
                    goto abort_clean;
                }
                uint64_t ent_h = ref->entity;
                np_value_t old_payload = ent->payload;
                rt_row_coord_t coords_copy[VM_GRAPH_MAX_DEPTH];
                uint32_t depth = lv->depth;
                memcpy(coords_copy, lv->coords, (size_t)depth * sizeof(rt_row_coord_t));

                uint32_t sh = vm.shadow_h_cnt;
                vm_shadow_push_h(&vm, ent_h, HOBJ_ENTITY);
                np_value_t new_payload;
                mvp_proto_diag_t cproto = MVP_PROTO_NONE;
                if (!vm_cow_set_coord(&vm, old_payload, coords_copy, 0u, depth, elem_val,
                                      &new_payload, &rerr, &cproto)) {
                    vm.shadow_h_cnt = sh;
                    vm_set_err(diag, rerr, cproto, fi, pc, "REPLACE copy-on-write failed");
                    goto abort_clean;
                }
                ent = (rt_entity_t *)vm_resolve_handle(&vm, ent_h, HOBJ_ENTITY);
                ent->payload = new_payload;
                vm.shadow_h_cnt = sh;
                break;
            }

            case NP_OP_CLEAR_ROW: {
                np_value_t lval;
                if (!vm_pop(&vm, &lval, NULL)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on CLEAR_ROW"); goto abort_clean; }
                const rt_lvalue_t *lv = NULL;
                const rt_ref_t *ref = NULL;
                rt_entity_t *ent = NULL;
                np_value_t old_elem;
                uint32_t err_pc = pc;
                np_status rerr = NP_OK;
                if (!vm_resolve_row_lvalue(&vm, lval, NP_ROLE_CONFIGURE | NP_ROLE_DESTROY, pc,
                                           &lv, &ref, &ent, NULL, &old_elem, &err_pc, &rerr)) {
                    vm_set_err(diag, rerr, MVP_PROTO_NONE, fi, err_pc, "CLEAR_ROW target/grant/bounds check failed");
                    goto abort_clean;
                }
                uint64_t ent_h = ref->entity;
                np_value_t old_payload = ent->payload;
                rt_row_coord_t coords_copy[VM_GRAPH_MAX_DEPTH];
                uint32_t depth = lv->depth;
                memcpy(coords_copy, lv->coords, (size_t)depth * sizeof(rt_row_coord_t));

                uint32_t sh = vm.shadow_h_cnt;
                uint32_t sv = vm.shadow_v_cnt;
                vm_shadow_push_h(&vm, ent_h, HOBJ_ENTITY);
                vm_shadow_push_v(&vm, old_elem);

                np_value_t null_val = { NP_TAG_NULL, 0u, 0u, 0u, 0ULL };
                np_value_t new_payload;
                mvp_proto_diag_t cproto = MVP_PROTO_NONE;
                if (!vm_cow_set_coord(&vm, old_payload, coords_copy, 0u, depth, null_val,
                                      &new_payload, &rerr, &cproto)) {
                    vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv;
                    vm_set_err(diag, rerr, cproto, fi, pc, "CLEAR_ROW copy-on-write failed");
                    goto abort_clean;
                }
                ent = (rt_entity_t *)vm_resolve_handle(&vm, ent_h, HOBJ_ENTITY);
                ent->payload = new_payload;
                if (old_elem.tag == NP_TAG_REF) {
                    const rt_ref_t *oref = (const rt_ref_t *)vm_resolve_handle(&vm, old_elem.bits, HOBJ_REF);
                    if (oref) vm_invalidate_handle(&vm, oref->entity);
                }
                vm.shadow_h_cnt = sh;
                vm.shadow_v_cnt = sv;
                break;
            }

            case NP_OP_DESTROY: {
                np_value_t rv;
                uint32_t rorig = pc;
                if (!vm_pop(&vm, &rv, &rorig)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on DESTROY"); goto abort_clean; }
                if (rv.tag != NP_TAG_REF) { vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, rorig, "DESTROY requires live Ref"); goto abort_clean; }
                const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, rv.bits, HOBJ_REF);
                if (!ref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, rorig, "Stale Ref on DESTROY"); goto abort_clean; }
                if (!vm_is_frame_active(&vm, ref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, rorig, "Expired borrow on DESTROY"); goto abort_clean; }
                const rt_entity_t *ent = (const rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                if (!ent || !path) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, rorig, "Already destroyed Entity on DESTROY"); goto abort_clean; }
                uint32_t eff = vm_path_live_mask(&vm, path) & ref->ceiling & ent->ceiling;
                uint32_t need = NP_ROLE_ACCESS | NP_ROLE_CONFIGURE | NP_ROLE_DESTROY;
                if ((eff & need) != need) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Configure/Destroy grant on DESTROY");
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
                if (rv.tag != NP_TAG_REF) { vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "SET_PAYLOAD requires target Ref"); goto abort_clean; }
                {
                    np_status berr = NP_OK;
                    mvp_proto_diag_t bproto = MVP_PROTO_NONE;
                    if (!vm_check_borrow_escape(&vm, rhs, &berr, &bproto)) {
                        vm_set_err(diag, berr, bproto, fi, pc, "Borrowed handle cannot escape into SET_PAYLOAD");
                        goto abort_clean;
                    }
                }
                const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, rv.bits, HOBJ_REF);
                if (!ref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale target Ref on SET_PAYLOAD"); goto abort_clean; }
                if (!vm_is_frame_active(&vm, ref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired borrow on SET_PAYLOAD"); goto abort_clean; }
                rt_entity_t *ent = (rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                if (!ent || !path) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed target entity on SET_PAYLOAD"); goto abort_clean; }
                uint32_t eff = vm_path_live_mask(&vm, path) & ref->ceiling & ent->ceiling;
                if ((eff & (NP_ROLE_ACCESS | NP_ROLE_CONFIGURE)) != (NP_ROLE_ACCESS | NP_ROLE_CONFIGURE)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Configure grant on SET_PAYLOAD");
                    goto abort_clean;
                }
                np_value_t new_payload = rhs;
                if (rhs.tag == NP_TAG_REF) {
                    const rt_ref_t *sref = (const rt_ref_t *)vm_resolve_handle(&vm, rhs.bits, HOBJ_REF);
                    if (!sref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale RHS Ref on SET_PAYLOAD"); goto abort_clean; }
                    if (!vm_is_frame_active(&vm, sref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired RHS borrow on SET_PAYLOAD"); goto abort_clean; }
                    const rt_entity_t *sent = (const rt_entity_t *)vm_resolve_handle(&vm, sref->entity, HOBJ_ENTITY);
                    const rt_path_t *spath = (const rt_path_t *)vm_resolve_handle(&vm, sref->route, HOBJ_PATH);
                    if (!sent || !spath) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed RHS entity on SET_PAYLOAD"); goto abort_clean; }
                    uint32_t seff = vm_path_live_mask(&vm, spath) & sref->ceiling & sent->ceiling;
                    if ((seff & (NP_ROLE_ACCESS | NP_ROLE_READ)) != (NP_ROLE_ACCESS | NP_ROLE_READ)) {
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Read grant on SET_PAYLOAD RHS");
                        goto abort_clean;
                    }
                    if (sent->payload.tag == NP_TAG_NULL) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "NULL RHS payload on SET_PAYLOAD"); goto abort_clean; }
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
                if (rv.tag != NP_TAG_REF) { vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "APPEND requires target Ref"); goto abort_clean; }
                {
                    np_status berr = NP_OK;
                    mvp_proto_diag_t bproto = MVP_PROTO_NONE;
                    if (!vm_check_borrow_escape(&vm, rhs, &berr, &bproto)) {
                        vm_set_err(diag, berr, bproto, fi, pc, "Borrowed handle cannot escape into APPEND");
                        goto abort_clean;
                    }
                }
                const rt_ref_t *ref = (const rt_ref_t *)vm_resolve_handle(&vm, rv.bits, HOBJ_REF);
                if (!ref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale target Ref on APPEND"); goto abort_clean; }
                if (!vm_is_frame_active(&vm, ref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Expired borrow on APPEND"); goto abort_clean; }
                rt_entity_t *ent = (rt_entity_t *)vm_resolve_handle(&vm, ref->entity, HOBJ_ENTITY);
                const rt_path_t *path = (const rt_path_t *)vm_resolve_handle(&vm, ref->route, HOBJ_PATH);
                if (!ent || !path) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed target entity on APPEND"); goto abort_clean; }
                uint32_t eff = vm_path_live_mask(&vm, path) & ref->ceiling & ent->ceiling;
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
                if (cur.tag == NP_TAG_NULL) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "APPEND on NULL payload"); goto abort_clean; }
                else if (cur.tag == NP_TAG_LIST) {
                    if (cur.bits != 0ULL) {
                        const rt_vector_t *ov = (const rt_vector_t *)vm_resolve_handle(&vm, cur.bits, HOBJ_VECTOR);
                        if (!ov) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale list on APPEND"); goto abort_clean; }
                        old_len = ov->length; old_vec_h = cur.bits;
                    }
                } else if (cur.tag == NP_TAG_RESULT) {
                    if (cur.flags == 1u) {
                        old_len = 1u;
                        single_item = (np_value_t){ (uint8_t)cur.aux, 0u, 0u, 0u, cur.bits };
                    } else if (cur.bits != 0ULL) {
                        const rt_vector_t *ov = (const rt_vector_t *)vm_resolve_handle(&vm, cur.bits, HOBJ_VECTOR);
                        if (!ov) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale result on APPEND"); goto abort_clean; }
                        old_len = ov->length; old_vec_h = cur.bits;
                    }
                } else {
                    old_len = 1u; single_item = cur;
                }
                uint32_t new_len = 0u;
                if (!napp_checked_add_u32(old_len, 1u, &new_len)) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "APPEND length overflow"); goto abort_clean; }

                uint32_t sh = vm.shadow_h_cnt;
                uint32_t sv = vm.shadow_v_cnt;
                vm_shadow_push_h(&vm, ent_h, HOBJ_ENTITY);
                vm_shadow_push_v(&vm, elem);
                vm_shadow_push_v(&vm, single_item);
                if (old_vec_h != 0ULL) vm_shadow_push_h(&vm, old_vec_h, HOBJ_VECTOR);

                uint64_t nvh = 0ULL;
                rt_vector_t *nv = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_VECTOR, sizeof(rt_vector_t), &nvh, (void **)&nv) ||
                    !vm_shadow_push_h(&vm, nvh, HOBJ_VECTOR)) {
                    vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on APPEND");
                    goto abort_clean;
                }
                np_value_t *items = (np_value_t *)vm_handle_suballoc(&vm, nvh, (size_t)new_len * sizeof(np_value_t));
                if (!items) {
                    vm.shadow_h_cnt = sh; vm.shadow_v_cnt = sv;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on APPEND items");
                    goto abort_clean;
                }
                if (old_vec_h != 0ULL) {
                    const rt_vector_t *ov = (const rt_vector_t *)vm_resolve_handle(&vm, old_vec_h, HOBJ_VECTOR);
                    if (old_len > 0u) memcpy(items, ov->items, (size_t)old_len * sizeof(np_value_t));
                } else if (old_len == 1u) {
                    items[0] = single_item;
                }
                items[old_len] = elem;
                nv = (rt_vector_t *)vm_resolve_handle(&vm, nvh, HOBJ_VECTOR);
                nv->items = items;
                nv->length = new_len;
                ent = (rt_entity_t *)vm_resolve_handle(&vm, ent_h, HOBJ_ENTITY);
                ent->payload = (np_value_t){ NP_TAG_LIST, 0u, 0u, 0u, nvh };
                vm.shadow_h_cnt = sh;
                vm.shadow_v_cnt = sv;
                break;
            }

            case NP_OP_MARK_SPAN:
                if (vm.sp == 0u) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on MARK_SPAN"); goto abort_clean; }
                vm.origin_stack[vm.sp - 1u] = pc;
                if (vm.op_stack[vm.sp - 1u].tag == NP_TAG_LVALUE) {
                    rt_lvalue_t *lv = (rt_lvalue_t *)vm_resolve_handle(&vm, vm.op_stack[vm.sp - 1u].bits, HOBJ_LVALUE);
                    if (lv && lv->kind == 2u) lv->role_pc = pc;
                }
                break;

            case NP_OP_MAKE_ARG: {
                np_value_t v;
                uint32_t opc = 0;
                if (!vm_pop(&vm, &v, &opc)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on MAKE_ARG"); goto abort_clean; }
                uint32_t sv = vm.shadow_v_cnt;
                vm_shadow_push_v(&vm, v);
                uint64_t arg_h = 0;
                rt_arg_t *arg = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_ARG, sizeof(rt_arg_t), &arg_h, (void **)&arg)) {
                    vm.shadow_v_cnt = sv;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on MAKE_ARG");
                    goto abort_clean;
                }
                arg->operand = v;
                arg->requested_mask = ins->x;
                arg->origin_pc = opc;
                vm.shadow_v_cnt = sv;
                if (!vm_push(&vm, (np_value_t){ NP_TAG_ARG, 0u, 0u, 0u, arg_h }, opc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on MAKE_ARG");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_MAKE_ROW_ARG: {
                np_value_t lval;
                uint32_t opc = pc;
                if (!vm_pop(&vm, &lval, &opc)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on MAKE_ROW_ARG"); goto abort_clean; }
                if (lval.tag != NP_TAG_LVALUE) { vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, opc, "MAKE_ROW_ARG requires Lrow"); goto abort_clean; }
                const rt_lvalue_t *lv = (const rt_lvalue_t *)vm_resolve_handle(&vm, lval.bits, HOBJ_LVALUE);
                if (!lv || lv->kind != 2u) { vm_set_err(diag, lv ? NP_E_TYPE : NP_E_NULL, MVP_PROTO_NONE, fi, opc, "Invalid Lrow on MAKE_ROW_ARG"); goto abort_clean; }
                uint32_t role_pc = lv->role_pc;
                uint32_t sv = vm.shadow_v_cnt;
                vm_shadow_push_v(&vm, lval);
                uint64_t arg_h = 0ULL;
                rt_arg_t *arg = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_ARG, sizeof(rt_arg_t), &arg_h, (void **)&arg)) {
                    vm.shadow_v_cnt = sv;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on MAKE_ROW_ARG");
                    goto abort_clean;
                }
                arg->operand = lval;
                arg->requested_mask = ins->x;
                arg->origin_pc = role_pc;
                vm.shadow_v_cnt = sv;
                if (!vm_push(&vm, (np_value_t){ NP_TAG_ARG, 0u, 0u, 0u, arg_h }, role_pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on MAKE_ROW_ARG");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_PREP_INNER: {
                np_value_t ov;
                uint32_t oorig = pc;
                if (!vm_pop(&vm, &ov, &oorig)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on PREP_INNER"); goto abort_clean; }
                if (ov.tag != NP_TAG_REF) { vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, oorig, "PREP_INNER requires owner Ref"); goto abort_clean; }
                const rt_ref_t *oref = (const rt_ref_t *)vm_resolve_handle(&vm, ov.bits, HOBJ_REF);
                if (!oref) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, oorig, "Stale owner Ref on PREP_INNER"); goto abort_clean; }
                if (!vm_is_frame_active(&vm, oref->borrow_frame_id)) { vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, oorig, "Expired owner borrow on PREP_INNER"); goto abort_clean; }
                const rt_entity_t *oent = (const rt_entity_t *)vm_resolve_handle(&vm, oref->entity, HOBJ_ENTITY);
                const rt_path_t *opath = (const rt_path_t *)vm_resolve_handle(&vm, oref->route, HOBJ_PATH);
                if (!oent || !opath) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, oorig, "Destroyed owner on PREP_INNER"); goto abort_clean; }
                uint32_t oeff = vm_path_live_mask(&vm, opath) & oref->ceiling & oent->ceiling;
                if ((oeff & (NP_ROLE_ACCESS | NP_ROLE_INNER)) != (NP_ROLE_ACCESS | NP_ROLE_INNER)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Access/Inner grant on PREP_INNER");
                    goto abort_clean;
                }
                const rt_child_entry_t *ce = vm_find_child(&vm, oent, ins->x);
                if (!ce) { vm_set_err(diag, NP_E_NOT_FOUND, MVP_PROTO_NONE, fi, pc, "Inner child callable not found on PREP_INNER"); goto abort_clean; }
                const rt_ref_t *cref = (const rt_ref_t *)vm_resolve_handle(&vm, ce->bound_ref.bits, HOBJ_REF);
                const rt_entity_t *cent = cref ? (const rt_entity_t *)vm_resolve_handle(&vm, cref->entity, HOBJ_ENTITY) : NULL;
                const rt_path_t *cpath = cref ? (const rt_path_t *)vm_resolve_handle(&vm, cref->route, HOBJ_PATH) : NULL;
                if (!cref || !cent || !cpath) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed inner child on PREP_INNER"); goto abort_clean; }
                uint32_t ceff = vm_path_live_mask(&vm, cpath) & cref->ceiling & cent->ceiling;
                if ((ceff & (NP_ROLE_ACCESS | NP_ROLE_CALL)) != (NP_ROLE_ACCESS | NP_ROLE_CALL)) {
                    vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing child Access/Call grant on PREP_INNER");
                    goto abort_clean;
                }
                if (cent->closure == 0ULL) {
                    vm_set_err(diag, NP_E_NOT_CALLABLE, MVP_PROTO_NONE, fi, pc, "Prepared inner child has no closure");
                    goto abort_clean;
                }
                if (!vm_push_full(&vm, ov, oorig, ce->bound_ref.bits)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on PREP_INNER");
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
                np_value_t ul = (lv.tag == NP_TAG_RESULT && lv.flags == 1u)
                                    ? (np_value_t){ (uint8_t)lv.aux, 0u, 0u, 0u, lv.bits } : lv;
                np_value_t ur = (rv.tag == NP_TAG_RESULT && rv.flags == 1u)
                                    ? (np_value_t){ (uint8_t)rv.aux, 0u, 0u, 0u, rv.bits } : rv;
                if (ul.tag == NP_TAG_NULL || ur.tag == NP_TAG_NULL) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "ADD operand is NULL"); goto abort_clean; }
                if (ul.tag == NP_TAG_LVALUE || ul.tag == NP_TAG_ARG || ur.tag == NP_TAG_LVALUE || ur.tag == NP_TAG_ARG) {
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "Invalid handle operand on ADD");
                    goto abort_clean;
                }
                bool l_is_seq = (ul.tag == NP_TAG_LIST || (ul.tag == NP_TAG_RESULT && ul.flags == 0u));
                bool r_is_seq = (ur.tag == NP_TAG_LIST || (ur.tag == NP_TAG_RESULT && ur.flags == 0u));
                if (l_is_seq) {
                    if (ul.bits == 0ULL) { vm_set_err(diag, NP_E_EMPTY, MVP_PROTO_NONE, fi, pc, "Empty sequence on ADD LHS"); goto abort_clean; }
                    const rt_vector_t *vl = (const rt_vector_t *)vm_resolve_handle(&vm, ul.bits, HOBJ_VECTOR);
                    if (!vl) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale sequence on ADD LHS"); goto abort_clean; }
                    if (vl->length == 0u) { vm_set_err(diag, NP_E_EMPTY, MVP_PROTO_NONE, fi, pc, "Empty sequence on ADD LHS"); goto abort_clean; }
                }
                if (r_is_seq) {
                    if (ur.bits == 0ULL) { vm_set_err(diag, NP_E_EMPTY, MVP_PROTO_NONE, fi, pc, "Empty sequence on ADD RHS"); goto abort_clean; }
                    const rt_vector_t *vr = (const rt_vector_t *)vm_resolve_handle(&vm, ur.bits, HOBJ_VECTOR);
                    if (!vr) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale sequence on ADD RHS"); goto abort_clean; }
                    if (vr->length == 0u) { vm_set_err(diag, NP_E_EMPTY, MVP_PROTO_NONE, fi, pc, "Empty sequence on ADD RHS"); goto abort_clean; }
                }

                np_value_t out_res;
                uint32_t sv = vm.shadow_v_cnt;
                uint32_t sh = vm.shadow_h_cnt;
                vm_shadow_push_v(&vm, ul);
                vm_shadow_push_v(&vm, ur);

                if (l_is_seq || r_is_seq) {
                    const rt_vector_t *vl = l_is_seq ? (const rt_vector_t *)vm_resolve_handle(&vm, ul.bits, HOBJ_VECTOR) : NULL;
                    const rt_vector_t *vr = r_is_seq ? (const rt_vector_t *)vm_resolve_handle(&vm, ur.bits, HOBJ_VECTOR) : NULL;
                    uint32_t llen = vl ? vl->length : 1u;
                    uint32_t rlen = vr ? vr->length : 1u;
                    uint32_t total = 0u;
                    if (!napp_checked_add_u32(llen, rlen, &total)) { vm.shadow_v_cnt = sv; vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "Sequence concat overflow"); goto abort_clean; }
                    uint64_t nvh = 0ULL;
                    rt_vector_t *nv = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_VECTOR, sizeof(rt_vector_t), &nvh, (void **)&nv) ||
                        !vm_shadow_push_h(&vm, nvh, HOBJ_VECTOR)) {
                        vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on ADD concat");
                        goto abort_clean;
                    }
                    np_value_t *items = (np_value_t *)vm_handle_suballoc(&vm, nvh, (size_t)total * sizeof(np_value_t));
                    if (!items) {
                        vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on ADD concat items");
                        goto abort_clean;
                    }
                    if (l_is_seq) {
                        vl = (const rt_vector_t *)vm_resolve_handle(&vm, ul.bits, HOBJ_VECTOR);
                        memcpy(items, vl->items, (size_t)llen * sizeof(np_value_t));
                    } else items[0] = ul;
                    if (r_is_seq) {
                        vr = (const rt_vector_t *)vm_resolve_handle(&vm, ur.bits, HOBJ_VECTOR);
                        memcpy(items + llen, vr->items, (size_t)rlen * sizeof(np_value_t));
                    } else items[llen] = ur;
                    nv = (rt_vector_t *)vm_resolve_handle(&vm, nvh, HOBJ_VECTOR);
                    nv->items = items;
                    nv->length = total;
                    out_res = (np_value_t){ NP_TAG_RESULT, 0u, 0u, 0u, nvh };
                } else if (ul.tag == NP_TAG_TEXT && ur.tag == NP_TAG_TEXT) {
                    const rt_text_t *ta = (const rt_text_t *)vm_resolve_handle(&vm, ul.bits, HOBJ_TEXT);
                    const rt_text_t *tb = (const rt_text_t *)vm_resolve_handle(&vm, ur.bits, HOBJ_TEXT);
                    if (!ta || !tb) { vm.shadow_v_cnt = sv; vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale TEXT on ADD"); goto abort_clean; }
                    uint64_t la = ta->byte_len, lb = tb->byte_len, tlen = 0ULL;
                    if (!napp_checked_add_u64(la, lb, &tlen) || tlen > NAPP_MAX_STRING_BYTES) {
                        vm.shadow_v_cnt = sv;
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "TEXT concat exceeds limit");
                        goto abort_clean;
                    }
                    uint64_t nth = 0ULL;
                    rt_text_t *nt = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_TEXT, sizeof(rt_text_t), &nth, (void **)&nt) ||
                        !vm_shadow_push_h(&vm, nth, HOBJ_TEXT)) {
                        vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on TEXT concat");
                        goto abort_clean;
                    }
                    if (tlen > 0ULL) {
                        uint8_t *buf = (uint8_t *)vm_handle_suballoc(&vm, nth, (size_t)tlen);
                        if (!buf) {
                            vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on TEXT concat bytes");
                            goto abort_clean;
                        }
                        ta = (const rt_text_t *)vm_resolve_handle(&vm, ul.bits, HOBJ_TEXT);
                        tb = (const rt_text_t *)vm_resolve_handle(&vm, ur.bits, HOBJ_TEXT);
                        if (la > 0ULL) memcpy(buf, ta->bytes, (size_t)la);
                        if (lb > 0ULL) memcpy(buf + la, tb->bytes, (size_t)lb);
                        nt = (rt_text_t *)vm_resolve_handle(&vm, nth, HOBJ_TEXT);
                        nt->bytes = buf;
                    }
                    nt->byte_len = tlen;
                    out_res = make_singleton_result((np_value_t){ NP_TAG_TEXT, 0u, 0u, 0u, nth });
                } else {
                    bool a_dec = false, b_dec = false;
                    int64_t ai = 0, bi = 0;
                    double ad = 0.0, bd = 0.0;
                    np_status err = NP_OK;
                    if (!value_to_num(ul, &a_dec, &ai, &ad, &err) || !value_to_num(ur, &b_dec, &bi, &bd, &err)) {
                        vm.shadow_v_cnt = sv;
                        vm_set_err(diag, err, MVP_PROTO_NONE, fi, pc, "Invalid operand type for ADD");
                        goto abort_clean;
                    }
                    if (a_dec || b_dec) {
                        double dres = ad + bd;
                        if (!isfinite(dres)) { vm.shadow_v_cnt = sv; vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "DEC ADD overflow"); goto abort_clean; }
                        uint64_t dbits = 0ULL; memcpy(&dbits, &dres, sizeof(double));
                        out_res = make_singleton_result((np_value_t){ NP_TAG_DEC, 0u, 0u, 0u, dbits });
                    } else {
                        int64_t ires = 0;
                        if (!checked_add_i64(ai, bi, &ires)) { vm.shadow_v_cnt = sv; vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "INT64 ADD overflow"); goto abort_clean; }
                        out_res = make_singleton_result((np_value_t){ NP_TAG_INT, 0u, 0u, 0u, (uint64_t)ires });
                    }
                }
                vm.shadow_v_cnt = sv;
                vm.shadow_h_cnt = sh;
                if (!vm_push(&vm, out_res, pc)) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on ADD"); goto abort_clean; }
                break;
            }

            case NP_OP_SUB:
            case NP_OP_MUL:
            case NP_OP_DIV: {
                np_value_t rv, lv;
                if (!vm_pop(&vm, &rv, NULL) || !vm_pop(&vm, &lv, NULL)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on arithmetic"); goto abort_clean; }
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
                    if (ins->op == NP_OP_SUB) dres = ad - bd;
                    else if (ins->op == NP_OP_MUL) dres = ad * bd;
                    else {
                        if (bd == 0.0) { vm_set_err(diag, NP_E_DIV_ZERO, MVP_PROTO_NONE, fi, pc, "DEC division by zero"); goto abort_clean; }
                        dres = ad / bd;
                    }
                    if (!isfinite(dres)) { vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "DEC arithmetic non-finite"); goto abort_clean; }
                    uint64_t dbits = 0ULL; memcpy(&dbits, &dres, sizeof(double));
                    inner = (np_value_t){ NP_TAG_DEC, 0u, 0u, 0u, dbits };
                } else {
                    int64_t res = 0;
                    if (ins->op == NP_OP_SUB) {
                        if (!checked_sub_i64(a, b, &res)) { vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "INT64 SUB overflow"); goto abort_clean; }
                    } else if (ins->op == NP_OP_MUL) {
                        if (!checked_mul_i64(a, b, &res)) { vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "INT64 MUL overflow"); goto abort_clean; }
                    } else {
                        if (b == 0) { vm_set_err(diag, NP_E_DIV_ZERO, MVP_PROTO_NONE, fi, pc, "Integer division by zero"); goto abort_clean; }
                        if (a == INT64_MIN && b == -1) { vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "INT64_MIN / -1 overflow"); goto abort_clean; }
                        res = a / b;
                    }
                    inner = (np_value_t){ NP_TAG_INT, 0u, 0u, 0u, (uint64_t)res };
                }
                if (!vm_push(&vm, make_singleton_result(inner), pc)) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on arithmetic"); goto abort_clean; }
                break;
            }

            case NP_OP_NEG: {
                np_value_t v;
                if (!vm_pop(&vm, &v, NULL)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on NEG"); goto abort_clean; }
                bool is_dec = false; int64_t a = 0; double ad = 0.0; np_status err = NP_OK;
                if (!value_to_num(v, &is_dec, &a, &ad, &err)) { vm_set_err(diag, err, MVP_PROTO_NONE, fi, pc, "Invalid operand for NEG"); goto abort_clean; }
                np_value_t inner;
                if (is_dec) {
                    double dres = -ad;
                    if (!isfinite(dres)) { vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "DEC NEG non-finite"); goto abort_clean; }
                    uint64_t dbits = 0ULL; memcpy(&dbits, &dres, sizeof(double));
                    inner = (np_value_t){ NP_TAG_DEC, 0u, 0u, 0u, dbits };
                } else {
                    if (a == INT64_MIN) { vm_set_err(diag, NP_E_RANGE, MVP_PROTO_NONE, fi, pc, "INT64_MIN NEG overflow"); goto abort_clean; }
                    inner = (np_value_t){ NP_TAG_INT, 0u, 0u, 0u, (uint64_t)(-a) };
                }
                if (!vm_push(&vm, make_singleton_result(inner), pc)) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on NEG"); goto abort_clean; }
                break;
            }

            case NP_OP_EQ: {
                np_value_t rv, lv;
                if (!vm_pop(&vm, &rv, NULL) || !vm_pop(&vm, &lv, NULL)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on EQ"); goto abort_clean; }
                bool eq = false; np_status err = NP_OK;
                if (!vm_values_equal_rec(&vm, lv, rv, false, 0u, &eq, &err)) { vm_set_err(diag, err, MVP_PROTO_NONE, fi, pc, "Invalid operand on EQ"); goto abort_clean; }
                if (!vm_push(&vm, make_singleton_result((np_value_t){ NP_TAG_INT, 0u, 0u, 0u, eq ? 1ULL : 0ULL }), pc)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Stack overflow on EQ");
                    goto abort_clean;
                }
                break;
            }

            case NP_OP_NOT: {
                np_value_t v, u;
                if (!vm_pop(&vm, &v, NULL)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on NOT"); goto abort_clean; }
                np_status err = NP_OK;
                if (!unwrap_singleton_for_op(v, &u, &err)) { vm_set_err(diag, err, MVP_PROTO_NONE, fi, pc, "Invalid operand on NOT"); goto abort_clean; }
                if (u.tag == NP_TAG_NULL) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "NULL on NOT"); goto abort_clean; }
                if (u.tag != NP_TAG_INT || (u.bits != 0ULL && u.bits != 1ULL)) { vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "NOT requires INT 0/1"); goto abort_clean; }
                if (!vm_push(&vm, make_singleton_result((np_value_t){ NP_TAG_INT, 0u, 0u, 0u, 1ULL - u.bits }), pc)) {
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
                if (!vm_pop(&vm, &v, NULL)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on BR_FALSE"); goto abort_clean; }
                np_status err = NP_OK;
                if (!unwrap_singleton_for_op(v, &u, &err)) { vm_set_err(diag, err, MVP_PROTO_NONE, fi, pc, "Invalid condition on BR_FALSE"); goto abort_clean; }
                if (u.tag == NP_TAG_NULL) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "NULL on BR_FALSE"); goto abort_clean; }
                if (u.tag != NP_TAG_INT || (u.bits != 0ULL && u.bits != 1ULL)) { vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "BR_FALSE requires INT 0/1"); goto abort_clean; }
                if (u.bits == 0ULL) next_pc = ins->x;
                break;
            }

            case NP_OP_REPEAT_MARK:
                fr->repeat_flag = true;
                break;

            case NP_OP_EXEC_BLOCK: {
                if (vm.frame_depth >= vm.max_frames) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "Frame depth limit exceeded"); goto abort_clean; }
                if (vm.next_frame_id == UINT64_MAX || vm.next_invocation == UINT64_MAX) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "Counter overflow"); goto abort_clean; }
                const napp_func_t *bfn = &pkg->funcs[ins->x];
                uint64_t block_env_h = 0ULL;
                if (!vm_alloc_env(&vm, fr->current_env, bfn->local_count, &block_env_h)) {
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM allocating block env");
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
                bf->mod_idx = mi;
                bf->func_idx = ins->x;
                bf->pc = bfn->code_start;
                bf->stack_base = vm.sp;
                bf->local_count = bfn->local_count;
                continue;
            }

            case NP_OP_EMIT: {
                np_value_t v;
                if (!vm_pop(&vm, &v, NULL)) { vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on EMIT"); goto abort_clean; }
                np_value_t contrib;
                np_status eerr = NP_OK;
                mvp_proto_diag_t eproto = MVP_PROTO_NONE;
                if (!vm_project_for_emit(&vm, v, &contrib, &eerr, &eproto)) {
                    vm_set_err(diag, eerr, eproto, fi, pc,
                               eerr == NP_E_PERMISSION
                                   ? "Borrowed Ref/Lrow/closure cannot escape via EMIT"
                                   : "EMIT projection/attenuation failed");
                    goto abort_clean;
                }
                if (vm.next_event_seq == UINT64_MAX) { vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "Tut seq overflow"); goto abort_clean; }
                uint32_t sv = vm.shadow_v_cnt;
                vm_shadow_push_v(&vm, contrib);
                rt_frame_t *parent_fr = (vm.frame_depth > 1u) ? &vm.frames[vm.frame_depth - 2u] : NULL;
                if (!vm_event_vec_reserve(&vm, &fr->outgoing, 1u)) {
                    vm.shadow_v_cnt = sv;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM reserving outgoing Tut");
                    goto abort_clean;
                }
                if (parent_fr && !vm_event_vec_reserve(&vm, &parent_fr->incoming, 1u)) {
                    vm.shadow_v_cnt = sv;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM reserving parent incoming Tut");
                    goto abort_clean;
                }
                uint64_t ev_h = 0;
                rt_tut_event_t *ev = NULL;
                if (!vm_alloc_handle(&vm, HOBJ_TUT_EVENT, sizeof(rt_tut_event_t), &ev_h, (void **)&ev)) {
                    vm.shadow_v_cnt = sv;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM allocating TutEvent");
                    goto abort_clean;
                }
                ev->invocation = fr->invocation;
                ev->iteration = fr->iteration;
                ev->seq = vm.next_event_seq++;
                ev->contribution = contrib;
                vm.shadow_v_cnt = sv;

                fr->outgoing.handles[fr->outgoing.count++] = ev_h;
                if (parent_fr) {
                    parent_fr->incoming.handles[parent_fr->incoming.count++] = ev_h;
                }
                break;
            }

            case NP_OP_CALL_REF:
            case NP_OP_CALL_STATIC:
            case NP_OP_CALL_IMPORT:
            case NP_OP_CALL_INNER: {
                uint32_t sig_idx = (ins->op == NP_OP_CALL_REF) ? ins->x : ins->y;
                const napp_sig_t *csig = &pkg->sigs[sig_idx];
                uint32_t nexp = csig->explicit_count;
                bool has_ext_recv = (ins->op != NP_OP_CALL_INNER && csig->receiver_param != NAPP_NONE);
                bool has_dest = (ins->op == NP_OP_CALL_INNER && csig->destination_param != NAPP_NONE);
                uint32_t pop_need = nexp + (has_ext_recv ? 1u : 0u) + (has_dest ? 1u : 0u) +
                                    (ins->op != NP_OP_CALL_IMPORT ? 1u : 0u);
                if (vm.sp < pop_need) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Stack underflow on CALL");
                    goto abort_clean;
                }

                /* Pop explicit args, optional dest/receiver arg, and target/owner */
                uint32_t sv = vm.shadow_v_cnt;
                uint32_t sh = vm.shadow_h_cnt;

                np_value_t *exp_vals = NULL;
                uint32_t *exp_origs = NULL;
                if (nexp > 0u) {
                    exp_vals = (np_value_t *)malloc((size_t)nexp * sizeof(np_value_t));
                    exp_origs = (uint32_t *)malloc((size_t)nexp * sizeof(uint32_t));
                    if (!exp_vals || !exp_origs) {
                        free(exp_vals); free(exp_origs);
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Host OOM popping CALL args");
                        goto abort_clean;
                    }
                    for (uint32_t k = nexp; k > 0u; k--) {
                        vm_pop(&vm, &exp_vals[k - 1u], &exp_origs[k - 1u]);
                        vm_shadow_push_v(&vm, exp_vals[k - 1u]);
                    }
                }
                np_value_t aux_arg_v = { NP_TAG_NULL, 0u, 0u, 0u, 0ULL };
                uint32_t aux_arg_orig = pc;
                if (has_ext_recv || has_dest) {
                    vm_pop(&vm, &aux_arg_v, &aux_arg_orig);
                    vm_shadow_push_v(&vm, aux_arg_v);
                }

                uint32_t target_mod_idx = mi;
                uint32_t target_func_idx = NAPP_NONE;
                uint64_t callee_lex_parent_env = 0ULL;
                uint64_t inner_owner_ref_h = 0ULL;

                if (ins->op == NP_OP_CALL_IMPORT) {
                    const napp_resolved_import_t *ri = &linked->imports_by_mod[mi][ins->x];
                    if (ri->is_native) {
                        if (has_dest) {
                            free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                            vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc,
                                       "Native CALL_IMPORT does not allow destination parameter");
                            goto abort_clean;
                        }
                        np_value_t nat_res = { NP_TAG_RESULT, 0u, 0u, 0u, 0ULL };
                        bool nat_ok = vm_exec_native_import(&vm, mi, fi, pc, ins->x, sig_idx,
                                                            has_ext_recv, aux_arg_v, aux_arg_orig,
                                                            exp_vals, exp_origs, nexp, &nat_res, diag);
                        free(exp_vals);
                        free(exp_origs);
                        vm.shadow_v_cnt = sv;
                        vm.shadow_h_cnt = sh;
                        if (!nat_ok) goto abort_clean;
                        if (!vm_push(&vm, nat_res, pc)) {
                            vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc,
                                       "Stack overflow pushing native CALL_IMPORT Result");
                            goto abort_clean;
                        }
                        break;
                    }
                    if (ri->target_module == NAPP_NONE) {
                        free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_LINK, MVP_PROTO_NONE, fi, pc,
                                   "Unresolved bytecode CALL_IMPORT target");
                        goto abort_clean;
                    }
                    target_mod_idx = ri->target_module;
                    target_func_idx = ri->target_func;
                    callee_lex_parent_env = 0ULL;
                } else if (ins->op == NP_OP_CALL_INNER) {
                    np_value_t owner_v;
                    uint32_t owner_orig = pc;
                    uint64_t prep_child_ref_h = 0ULL;
                    vm_pop_full(&vm, &owner_v, &owner_orig, &prep_child_ref_h);
                    vm_shadow_push_v(&vm, owner_v);
                    vm_shadow_push_h(&vm, prep_child_ref_h, HOBJ_REF);

                    if (owner_v.tag != NP_TAG_REF || prep_child_ref_h == 0ULL) {
                        free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_CONTEXT, MVP_PROTO_NONE, fi, owner_orig, "CALL_INNER missing prepared owner");
                        goto abort_clean;
                    }
                    const rt_ref_t *oref = (const rt_ref_t *)vm_resolve_handle(&vm, owner_v.bits, HOBJ_REF);
                    if (!oref) { free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh; vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, owner_orig, "Stale owner Ref on CALL_INNER"); goto abort_clean; }
                    if (!vm_is_frame_active(&vm, oref->borrow_frame_id)) { free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh; vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, owner_orig, "Expired owner borrow on CALL_INNER"); goto abort_clean; }
                    const rt_entity_t *oent = (const rt_entity_t *)vm_resolve_handle(&vm, oref->entity, HOBJ_ENTITY);
                    const rt_path_t *opath = (const rt_path_t *)vm_resolve_handle(&vm, oref->route, HOBJ_PATH);
                    if (!oent || !opath) { free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh; vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, owner_orig, "Destroyed owner on CALL_INNER"); goto abort_clean; }
                    uint32_t oeff = vm_path_live_mask(&vm, opath) & oref->ceiling & oent->ceiling;
                    if ((oeff & (NP_ROLE_ACCESS | NP_ROLE_INNER)) != (NP_ROLE_ACCESS | NP_ROLE_INNER)) {
                        free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing Access/Inner grant on CALL_INNER");
                        goto abort_clean;
                    }
                    const rt_child_entry_t *ce = vm_find_child(&vm, oent, ins->x);
                    const rt_ref_t *prep_cref = (const rt_ref_t *)vm_resolve_handle(&vm, prep_child_ref_h, HOBJ_REF);
                    const rt_ref_t *live_cref = ce ? (const rt_ref_t *)vm_resolve_handle(&vm, ce->bound_ref.bits, HOBJ_REF) : NULL;
                    if (!prep_cref || !live_cref || live_cref->entity != prep_cref->entity) {
                        free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_NOT_CALLABLE, MVP_PROTO_NONE, fi, pc, "Inner child rebound or missing before CALL_INNER");
                        goto abort_clean;
                    }
                    const rt_entity_t *cent = (const rt_entity_t *)vm_resolve_handle(&vm, live_cref->entity, HOBJ_ENTITY);
                    const rt_path_t *cpath = (const rt_path_t *)vm_resolve_handle(&vm, live_cref->route, HOBJ_PATH);
                    if (!cent || !cpath) { free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh; vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Destroyed inner child on CALL_INNER"); goto abort_clean; }
                    uint32_t ceff = vm_path_live_mask(&vm, cpath) & live_cref->ceiling & cent->ceiling;
                    if ((ceff & (NP_ROLE_ACCESS | NP_ROLE_CALL)) != (NP_ROLE_ACCESS | NP_ROLE_CALL)) {
                        free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "Missing child Call grant on CALL_INNER");
                        goto abort_clean;
                    }
                    if (cent->closure == 0ULL) {
                        free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_NOT_CALLABLE, MVP_PROTO_NONE, fi, pc, "Inner child has no closure");
                        goto abort_clean;
                    }
                    const rt_closure_t *cl = (const rt_closure_t *)vm_resolve_handle(&vm, cent->closure, HOBJ_CLOSURE);
                    if (!cl) { free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh; vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale inner closure"); goto abort_clean; }
                    /* Verify owner identity matches closure owner_ref (ABI §8.4) */
                    if (cl->owner_ref == 0ULL) {
                        free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_CONTEXT, MVP_PROTO_NONE, fi, pc, "Inner closure lacks owner identity");
                        goto abort_clean;
                    }
                    const rt_ref_t *cl_oref = (const rt_ref_t *)vm_resolve_handle(&vm, cl->owner_ref, HOBJ_REF);
                    if (!cl_oref || cl_oref->entity != oref->entity) {
                        free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "CALL_INNER owner mismatch");
                        goto abort_clean;
                    }
                    target_mod_idx = cl->module;
                    target_func_idx = cl->function;
                    callee_lex_parent_env = cl->lexical_env;
                    inner_owner_ref_h = owner_v.bits;
                } else {
                    /* NP_OP_CALL_REF or NP_OP_CALL_STATIC */
                    np_value_t callee_v;
                    uint32_t callee_orig = pc;
                    vm_pop(&vm, &callee_v, &callee_orig);
                    vm_shadow_push_v(&vm, callee_v);

                    if (callee_v.tag != NP_TAG_REF) {
                        free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_NOT_CALLABLE, MVP_PROTO_NONE, fi, callee_orig, "Callable operand is not a live Ref");
                        goto abort_clean;
                    }
                    const rt_ref_t *cref = (const rt_ref_t *)vm_resolve_handle(&vm, callee_v.bits, HOBJ_REF);
                    if (!cref) { free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh; vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, callee_orig, "Stale callable Ref"); goto abort_clean; }
                    if (!vm_is_frame_active(&vm, cref->borrow_frame_id)) { free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh; vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, callee_orig, "Expired callable borrow"); goto abort_clean; }
                    const rt_entity_t *cent = (const rt_entity_t *)vm_resolve_handle(&vm, cref->entity, HOBJ_ENTITY);
                    const rt_path_t *cpath = (const rt_path_t *)vm_resolve_handle(&vm, cref->route, HOBJ_PATH);
                    if (!cent || !cpath) { free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh; vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, callee_orig, "Destroyed callable Entity/Path"); goto abort_clean; }
                    const rt_root_anchor_t *canc = (const rt_root_anchor_t *)vm_resolve_handle(&vm, cpath->root_anchor, HOBJ_ROOT_ANCHOR);
                    if (!canc || (canc->kind != 0u && canc->kind != 1u)) {
                        free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, callee_orig, "Callable root anchor invalid");
                        goto abort_clean;
                    }
                    if (cpath->parent_route == 0ULL) {
                        const rt_env_t *cenv = (const rt_env_t *)vm_resolve_handle(&vm, canc->target, HOBJ_ENV);
                        if (!cenv || cpath->symbol >= cenv->slot_count || !cenv->init_bitmap[cpath->symbol]) {
                            free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                            vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, callee_orig, "Callable binding no longer live");
                            goto abort_clean;
                        }
                        const rt_ref_t *live_slot_ref = (const rt_ref_t *)vm_resolve_handle(&vm, cenv->bound_refs[cpath->symbol].bits, HOBJ_REF);
                        if (!live_slot_ref || live_slot_ref->entity != cref->entity) {
                            free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                            vm_set_err(diag, NP_E_NOT_CALLABLE, MVP_PROTO_NONE, fi, callee_orig, "Callable slot rebound after selection");
                            goto abort_clean;
                        }
                    }
                    uint32_t eff_grant = vm_path_live_mask(&vm, cpath) & cref->ceiling & cent->ceiling;
                    if ((eff_grant & (NP_ROLE_ACCESS | NP_ROLE_CALL)) != (NP_ROLE_ACCESS | NP_ROLE_CALL)) {
                        free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, callee_orig, "Missing Access/Call grant");
                        goto abort_clean;
                    }
                    if (cent->closure == 0ULL) {
                        free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_NOT_CALLABLE, MVP_PROTO_NONE, fi, callee_orig, "Entity has no callable closure");
                        goto abort_clean;
                    }
                    const rt_closure_t *cl = (const rt_closure_t *)vm_resolve_handle(&vm, cent->closure, HOBJ_CLOSURE);
                    if (!cl) { free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh; vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, callee_orig, "Stale closure"); goto abort_clean; }

                    if (ins->op == NP_OP_CALL_STATIC) {
                        if (cl->module != mi || cl->function != ins->x || cl->lexical_env != 0ULL) {
                            free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                            vm_set_err(diag, NP_E_NOT_CALLABLE, MVP_PROTO_NONE, fi, callee_orig,
                                       "CALL_STATIC live closure does not match capture-free target FUNC");
                            goto abort_clean;
                        }
                    } else if (ver->proven_call_targets[pc] != NAPP_NONE) {
                        if (cl->module != mi || cl->function != ver->proven_call_targets[pc] ||
                            cpath->symbol != ver->proven_call_slots[pc]) {
                            free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                            vm_set_err(diag, NP_E_NOT_CALLABLE, MVP_PROTO_NONE, fi, callee_orig,
                                       "Live callable disagrees with static proof");
                            goto abort_clean;
                        }
                    }
                    target_mod_idx = cl->module;
                    target_func_idx = cl->function;
                    callee_lex_parent_env = cl->lexical_env;
                }

                /* Validate structural SIG cross-module */
                const napp_package_t *tmod = linked->modules[target_mod_idx];
                const napp_func_t *tfn = &tmod->funcs[target_func_idx];
                if (!napp_sigs_equal_cross(pkg, sig_idx, tmod, tfn->sig_idx)) {
                    free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                    vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "Structural SIG mismatch at live CALL gate");
                    goto abort_clean;
                }
                const napp_sig_t *tsig = &tmod->sigs[tfn->sig_idx];

                /* Check frame/counter limits & pre-allocate callee env */
                if (vm.frame_depth >= vm.max_frames) {
                    free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "Frame depth limit exceeded");
                    goto abort_clean;
                }
                if (vm.next_frame_id == UINT64_MAX || vm.next_invocation == UINT64_MAX) {
                    free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, fi, pc, "Frame/invocation counter overflow");
                    goto abort_clean;
                }
                uint64_t new_frame_id = vm.next_frame_id;
                uint64_t callee_env_h = 0ULL;
                if (!vm_alloc_env(&vm, callee_lex_parent_env, tfn->local_count, &callee_env_h) ||
                    !vm_shadow_push_h(&vm, callee_env_h, HOBJ_ENV)) {
                    free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                    vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM allocating callee env");
                    goto abort_clean;
                }

                /* Build parameter sidecar in ABI §8.3 logical ordinal order */
                uint32_t total_params = nexp + (has_ext_recv ? 1u : 0u) + (has_dest ? 1u : 0u);
                rt_param_sidecar_t *sidecar = NULL;
                if (total_params > 0u) {
                    sidecar = (rt_param_sidecar_t *)calloc(total_params, sizeof(rt_param_sidecar_t));
                    if (!sidecar) {
                        free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Host OOM allocating param sidecar");
                        goto abort_clean;
                    }
                }

                uint64_t callee_receiver_ref = 0ULL;
                uint64_t callee_dest_ref = 0ULL;
                uint32_t out_ord = 0u;

                /* Inner receiver (outside ordinals, stored in callee_receiver_ref for SELF) */
                if (ins->op == NP_OP_CALL_INNER) {
                    const napp_param_t *rp = &tmod->params[tsig->receiver_param];
                    const rt_ref_t *oref = (const rt_ref_t *)vm_resolve_handle(&vm, inner_owner_ref_h, HOBJ_REF);
                    const rt_entity_t *oent = oref ? (const rt_entity_t *)vm_resolve_handle(&vm, oref->entity, HOBJ_ENTITY) : NULL;
                    const rt_path_t *opath = oref ? (const rt_path_t *)vm_resolve_handle(&vm, oref->route, HOBJ_PATH) : NULL;
                    if (!oref || !oent || !opath) {
                        free(sidecar); free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Owner vanished binding CALL_INNER receiver");
                        goto abort_clean;
                    }
                    const napp_type_t *rpt = &tmod->types[rp->type_idx];
                    if (rpt->kind == 9u &&
                        !napp_types_equal_cross(tmod, rp->type_idx, linked->modules[oent->nominal_mod], oent->nominal_type)) {
                        free(sidecar); free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_TYPE, MVP_PROTO_NONE, fi, pc, "CALL_INNER owner nominal type mismatch");
                        goto abort_clean;
                    }
                    uint32_t oeff = vm_path_live_mask(&vm, opath) & oref->ceiling & oent->ceiling;
                    if ((oeff & rp->required_roles) != rp->required_roles) {
                        free(sidecar); free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_PERMISSION, MVP_PROTO_NONE, fi, pc, "CALL_INNER owner lacks receiver roles");
                        goto abort_clean;
                    }
                    uint64_t oent_h = oref->entity, oroute_h = oref->route;
                    uint32_t opol = oref->policy_id;
                    rt_ref_t *brecv = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_REF, sizeof(rt_ref_t), &callee_receiver_ref, (void **)&brecv) ||
                        !vm_shadow_push_h(&vm, callee_receiver_ref, HOBJ_REF)) {
                        free(sidecar); free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM creating inner receiver borrow");
                        goto abort_clean;
                    }
                    brecv->entity = oent_h;
                    brecv->route = oroute_h;
                    brecv->borrow_frame_id = new_frame_id;
                    brecv->ceiling = oeff;
                    brecv->policy_id = opol;
                }

                /* External receiver (ordinal 1 AND SELF) or Inner destination (ordinal 1 AND DESTINATION) */
                if (has_ext_recv || has_dest) {
                    uint32_t pidx = has_ext_recv ? tsig->receiver_param : tsig->destination_param;
                    uint32_t err_pc = aux_arg_orig;
                    np_status berr = NP_OK;
                    mvp_proto_diag_t bproto = MVP_PROTO_NONE;
                    if (!vm_bind_call_arg(&vm, tmod, pidx, aux_arg_v, aux_arg_orig,
                                          new_frame_id, callee_env_h, mi,
                                          &sidecar[out_ord], &err_pc, &berr, &bproto)) {
                        free(sidecar); free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, berr, bproto, fi, err_pc, "CALL receiver/destination argument check failed");
                        goto abort_clean;
                    }
                    vm_shadow_push_v(&vm, sidecar[out_ord].value);
                    if (has_ext_recv) callee_receiver_ref = sidecar[out_ord].value.bits;
                    else callee_dest_ref = sidecar[out_ord].value.bits;
                    out_ord++;
                }

                /* Explicit parameters */
                for (uint32_t a = 0; a < nexp; a++) {
                    uint32_t err_pc = exp_origs[a];
                    np_status berr = NP_OK;
                    mvp_proto_diag_t bproto = MVP_PROTO_NONE;
                    if (!vm_bind_call_arg(&vm, tmod, tsig->first_param + a, exp_vals[a], exp_origs[a],
                                          new_frame_id, callee_env_h, mi,
                                          &sidecar[out_ord], &err_pc, &berr, &bproto)) {
                        free(sidecar); free(exp_vals); free(exp_origs); vm.shadow_v_cnt = sv; vm.shadow_h_cnt = sh;
                        vm_set_err(diag, berr, bproto, fi, err_pc, "CALL explicit argument type/mode/role check failed");
                        goto abort_clean;
                    }
                    vm_shadow_push_v(&vm, sidecar[out_ord].value);
                    out_ord++;
                }

                free(exp_vals);
                free(exp_origs);
                vm.shadow_v_cnt = sv;
                vm.shadow_h_cnt = sh;

                /* Push callee frame */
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
                cf->receiver_ref = callee_receiver_ref;
                cf->destination_ref = callee_dest_ref;
                cf->mod_idx = target_mod_idx;
                cf->func_idx = target_func_idx;
                cf->pc = tfn->code_start;
                cf->stack_base = vm.sp;
                cf->local_count = tfn->local_count;
                cf->params = sidecar;
                cf->param_count = total_params;
                continue;
            }

            case NP_OP_END: {
                if (vm.sp != fr->stack_base || fr->current_env != fr->base_env) {
                    vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_NONE, fi, pc, "Unbalanced stack or lexical env at END");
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
                if ((fn->flags & NP_FUNC_BLOCK) == 0u || fr->outgoing.count > 0u) {
                    if (!vm_record_callee_log(&vm, fr)) {
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Host OOM recording callee trace");
                        goto abort_clean;
                    }
                }
                np_value_t ret_val = { NP_TAG_RESULT, 0u, 0u, 0u, 0ULL };
                if (fr->outgoing.count == 1u) {
                    const rt_tut_event_t *ev = (const rt_tut_event_t *)vm_resolve_handle(&vm, fr->outgoing.handles[0], HOBJ_TUT_EVENT);
                    if (!ev) { vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale outgoing TutEvent"); goto abort_clean; }
                    ret_val = make_singleton_result(ev->contribution);
                } else if (fr->outgoing.count > 1u) {
                    uint32_t sh = vm.shadow_h_cnt;
                    uint64_t vec_h = 0ULL;
                    rt_vector_t *vec = NULL;
                    if (!vm_alloc_handle(&vm, HOBJ_VECTOR, sizeof(rt_vector_t), &vec_h, (void **)&vec) ||
                        !vm_shadow_push_h(&vm, vec_h, HOBJ_VECTOR)) {
                        vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on Result vector");
                        goto abort_clean;
                    }
                    np_value_t *items = (np_value_t *)vm_handle_suballoc(
                        &vm, vec_h, (size_t)fr->outgoing.count * sizeof(np_value_t));
                    if (!items) {
                        vm.shadow_h_cnt = sh;
                        vm_set_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, fi, pc, "Heap OOM on Result items");
                        goto abort_clean;
                    }
                    for (uint32_t k = 0; k < fr->outgoing.count; k++) {
                        const rt_tut_event_t *ev = (const rt_tut_event_t *)vm_resolve_handle(&vm, fr->outgoing.handles[k], HOBJ_TUT_EVENT);
                        if (!ev) { vm.shadow_h_cnt = sh; vm_set_err(diag, NP_E_NULL, MVP_PROTO_NONE, fi, pc, "Stale TutEvent"); goto abort_clean; }
                        items[k] = ev->contribution;
                    }
                    vec = (rt_vector_t *)vm_resolve_handle(&vm, vec_h, HOBJ_VECTOR);
                    vec->items = items;
                    vec->length = fr->outgoing.count;
                    vm.shadow_h_cnt = sh;
                    ret_val = (np_value_t){ NP_TAG_RESULT, 0u, 0u, 0u, vec_h };
                }

                /* Release exiting frame sidecars & event vectors; GC reclaims uncaptured base_env */
                free(fr->params);
                fr->params = NULL;
                fr->param_count = 0u;
                vm_gc_raw_free(&vm, fr->outgoing.handles, (size_t)fr->outgoing.cap * sizeof(uint64_t));
                fr->outgoing.handles = NULL; fr->outgoing.count = 0u; fr->outgoing.cap = 0u;
                vm_gc_raw_free(&vm, fr->incoming.handles, (size_t)fr->incoming.cap * sizeof(uint64_t));
                fr->incoming.handles = NULL; fr->incoming.count = 0u; fr->incoming.cap = 0u;

                /* Frame pop automatically invalidates all borrows tied to fr->frame_id */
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
                out->callees[i].mod_idx = vm.callee_logs[i].mod_idx;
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
        out->arena_bytes_used = vm.heap_bytes_used;
        out->peak_heap_bytes = vm.peak_heap_bytes;
        out->gc_collections = vm.gc_collections;
        out->gc_bytes_reclaimed = vm.gc_bytes_reclaimed;
        out->peak_frames = vm.peak_frames;
    }

    vm_gc_destroy_all(&vm);
    return true;

abort_clean:
    napp_vm_output_free(out);
    out->completed = false;
    out->steps_executed = vm.steps_executed;
    out->arena_bytes_used = vm.heap_bytes_used;
    out->peak_heap_bytes = vm.peak_heap_bytes;
    out->gc_collections = vm.gc_collections;
    out->gc_bytes_reclaimed = vm.gc_bytes_reclaimed;
    out->peak_frames = vm.peak_frames;
    vm_gc_destroy_all(&vm);
    return false;
}

bool napp_vm_run(const napp_package_t *pkg,
                 const napp_verified_t *ver,
                 const napp_vm_opts_t *opts,
                 napp_vm_output_t *out,
                 mvp_diag_t *diag) {
    if (!pkg || !ver || !ver->mvp_admitted) {
        memset(out, 0, sizeof(*out));
        vm_set_err(diag, NP_E_VERIFY, MVP_PROTO_UNSUPPORTED_MVP, 0, 0,
                   "Refusing to execute unverified or non-MVP-admitted package");
        return false;
    }
    napp_linked_t linked;
    if (!napp_link_modules(pkg, NULL, 0u, &linked, diag)) {
        memset(out, 0, sizeof(*out));
        return false;
    }
    const napp_verified_t *vers[1] = { ver };
    bool ok = napp_vm_run_linked(&linked, vers, opts, out, diag);
    napp_linked_free(&linked);
    return ok;
}
