#include "napp_disasm.h"
#include "napp_loader.h"
#include "napp_verifier.h"
#include "napp_vm.h"

#include <inttypes.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static int g_pass = 0;
static int g_fail = 0;

static void record_result(const char *id, const char *desc, bool ok, const char *detail) {
    if (ok) {
        g_pass++;
        printf("[PASS] %-14s | %s | %s\n", id, desc, detail);
    } else {
        g_fail++;
        printf("[FAIL] %-14s | %s | %s\n", id, desc, detail);
    }
}

static uint8_t *read_all(const char *path, size_t *out_len) {
    FILE *fp = fopen(path, "rb");
    if (!fp) return NULL;
    if (fseek(fp, 0, SEEK_END) != 0) { fclose(fp); return NULL; }
    long sz = ftell(fp);
    if (sz < 0) { fclose(fp); return NULL; }
    rewind(fp);
    uint8_t *buf = (uint8_t *)malloc((size_t)sz > 0 ? (size_t)sz : 1u);
    if (!buf) { fclose(fp); return NULL; }
    if (sz > 0 && fread(buf, 1, (size_t)sz, fp) != (size_t)sz) {
        free(buf);
        fclose(fp);
        return NULL;
    }
    fclose(fp);
    *out_len = (size_t)sz;
    return buf;
}

static uint32_t get_u32_le(const uint8_t *p) {
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) |
           ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

static uint64_t get_u64_le(const uint8_t *p) {
    return (uint64_t)get_u32_le(p) | ((uint64_t)get_u32_le(p + 4) << 32);
}

static void put_u16_le(uint8_t *p, uint16_t v) {
    p[0] = (uint8_t)(v & 0xFFu);
    p[1] = (uint8_t)((v >> 8) & 0xFFu);
}

static void put_u32_le(uint8_t *p, uint32_t v) {
    p[0] = (uint8_t)(v & 0xFFu);
    p[1] = (uint8_t)((v >> 8) & 0xFFu);
    p[2] = (uint8_t)((v >> 16) & 0xFFu);
    p[3] = (uint8_t)((v >> 24) & 0xFFu);
}

static void put_u64_le(uint8_t *p, uint64_t v) {
    put_u32_le(p, (uint32_t)(v & 0xFFFFFFFFULL));
    put_u32_le(p + 4, (uint32_t)(v >> 32));
}

static uint64_t sec_offset(const uint8_t *buf, uint32_t sec_id_1based) {
    return get_u64_le(buf + 48u + (sec_id_1based - 1u) * 32u + 8u);
}

static uint64_t double_to_u64(double d) {
    uint64_t b = 0ULL;
    memcpy(&b, &d, sizeof(double));
    return b;
}

static double u64_to_double(uint64_t b) {
    double d = 0.0;
    memcpy(&d, &b, sizeof(double));
    return d;
}

/* ---------------- Synthetic ABI 1.1 .app Builder (for targeted unit & negative tests) ---------------- */

typedef struct {
    const uint8_t *bytes;
    uint32_t       len;
} synth_str_t;

typedef struct {
    uint8_t        tag;
    uint64_t       bits;       /* INT/DEC/BYTE/CHAR value, or STR idx for TEXT */
    const uint32_t *list_ids;  /* for LIST */
    uint32_t       list_len;
} synth_const_t;

typedef struct {
    uint32_t           name_str;
    uint32_t           local_count;
    uint32_t           max_stack;
    uint32_t           flags;               /* NP_FUNC_ROOT or NP_FUNC_BLOCK */
    uint32_t           lexical_parent_func; /* NAPP_NONE for root */
    uint32_t           capture_site_pc;     /* NAPP_NONE for root */
    const napp_insn_t *code;
    uint32_t           code_count;
} synth_func_t;

/*
 * Builds a canonical ABI 1.1 .app image with:
 *   TYPE[0] = LIST (kind 7), TYPE[1] = RESULT (kind 8)
 *   SIG[0]  = ordinary 0-param returning RESULT (TYPE[1])
 *   STR     = caller-provided strictly sorted unique strings (moduleName = str_idx_mod)
 */
static uint8_t *build_synth_app(const synth_str_t *strs, uint32_t str_count, uint32_t mod_str_idx,
                                const synth_const_t *consts, uint32_t const_count,
                                const synth_func_t *funcs, uint32_t func_count,
                                size_t *out_len) {
    uint64_t str_len = 0ULL;
    for (uint32_t i = 0; i < str_count; i++) str_len += 4ULL + strs[i].len;

    uint64_t const_len = 0ULL;
    for (uint32_t i = 0; i < const_count; i++) {
        uint32_t blen = 0u;
        if (consts[i].tag == NP_TAG_NULL) blen = 0u;
        else if (consts[i].tag == NP_TAG_INT || consts[i].tag == NP_TAG_DEC) blen = 8u;
        else if (consts[i].tag == NP_TAG_BYTE) blen = 1u;
        else if (consts[i].tag == NP_TAG_CHAR || consts[i].tag == NP_TAG_TEXT) blen = 4u;
        else if (consts[i].tag == NP_TAG_LIST) blen = 4u + 4u * consts[i].list_len;
        const_len += 8ULL + blen;
    }

    uint32_t total_code = 0u;
    for (uint32_t i = 0; i < func_count; i++) total_code += funcs[i].code_count;

    uint64_t off[14];
    uint64_t len[14];
    uint32_t cnt[14];
    uint32_t strd[14];
    memset(off, 0, sizeof(off));
    memset(len, 0, sizeof(len));
    memset(cnt, 0, sizeof(cnt));
    memset(strd, 0, sizeof(strd));

    cnt[1] = str_count;   len[1] = str_len;                    strd[1] = 0u;
    cnt[2] = 2u;          len[2] = 2ULL * 16ULL;               strd[2] = 16u;
    cnt[3] = const_count; len[3] = const_len;                  strd[3] = 0u;
    cnt[4] = 0u;          len[4] = 0ULL;                       strd[4] = 16u;
    cnt[5] = 1u;          len[5] = 24ULL;                      strd[5] = 24u;
    cnt[6] = func_count;  len[6] = (uint64_t)func_count * 40ULL; strd[6] = 40u;
    cnt[7] = total_code;  len[7] = (uint64_t)total_code * 16ULL; strd[7] = 16u;
    cnt[8] = 1u;          len[8] = 8ULL;                       strd[8] = 8u;
    cnt[9] = total_code;  len[9] = (uint64_t)total_code * 32ULL; strd[9] = 32u;
    cnt[10] = 0u; len[10] = 0ULL; strd[10] = 24u;
    cnt[11] = 0u; len[11] = 0ULL; strd[11] = 8u;
    cnt[12] = 0u; len[12] = 0ULL; strd[12] = 12u;
    cnt[13] = 0u; len[13] = 0ULL; strd[13] = 16u;

    uint64_t cursor = NAPP_FIRST_SECTION_OFFSET;
    for (uint32_t s = 1; s <= 13; s++) {
        off[s] = cursor;
        cursor += len[s];
        if (s < 13) cursor = (cursor + 7ULL) & ~7ULL;
    }
    uint64_t eof = cursor;
    uint8_t *buf = (uint8_t *)calloc(1u, (size_t)eof);
    if (!buf) return NULL;

    /* Header */
    buf[0] = 'N'; buf[1] = 'A'; buf[2] = 'P'; buf[3] = 'P';
    put_u16_le(buf + 4, 1u);
    put_u16_le(buf + 6, 1u);
    put_u32_le(buf + 8, 48u);
    put_u32_le(buf + 12, 13u);
    put_u64_le(buf + 16, eof);
    put_u32_le(buf + 24, 0u);          /* entry_func = 0 */
    put_u32_le(buf + 28, mod_str_idx); /* module_name */
    put_u64_le(buf + 32, 48ULL);

    /* Directory */
    for (uint32_t s = 1; s <= 13; s++) {
        uint8_t *d = buf + 48u + (s - 1u) * 32u;
        put_u16_le(d + 0, (uint16_t)s);
        put_u16_le(d + 2, 0u);
        put_u32_le(d + 4, cnt[s]);
        put_u64_le(d + 8, off[s]);
        put_u64_le(d + 16, len[s]);
        put_u32_le(d + 24, strd[s]);
        put_u32_le(d + 28, 0u);
    }

    /* SEC 1 STR */
    uint8_t *p = buf + off[1];
    for (uint32_t i = 0; i < str_count; i++) {
        put_u32_le(p, strs[i].len);
        p += 4;
        if (strs[i].len > 0u) {
            memcpy(p, strs[i].bytes, strs[i].len);
            p += strs[i].len;
        }
    }

    /* SEC 2 TYPE: TYPE[0]=LIST(7), TYPE[1]=RESULT(8) */
    p = buf + off[2];
    put_u32_le(p + 0, NP_TAG_LIST);   put_u32_le(p + 4, NAPP_NONE); put_u32_le(p + 8, NAPP_NONE);
    put_u32_le(p + 16, NP_TAG_RESULT); put_u32_le(p + 20, NAPP_NONE); put_u32_le(p + 24, NAPP_NONE);

    /* SEC 3 CONST */
    p = buf + off[3];
    for (uint32_t i = 0; i < const_count; i++) {
        p[0] = consts[i].tag;
        p[1] = 0u;
        put_u16_le(p + 2, 0u);
        if (consts[i].tag == NP_TAG_NULL) {
            put_u32_le(p + 4, 0u);
            p += 8;
        } else if (consts[i].tag == NP_TAG_INT || consts[i].tag == NP_TAG_DEC) {
            put_u32_le(p + 4, 8u);
            put_u64_le(p + 8, consts[i].bits);
            p += 16;
        } else if (consts[i].tag == NP_TAG_BYTE) {
            put_u32_le(p + 4, 1u);
            p[8] = (uint8_t)(consts[i].bits & 0xFFu);
            p += 9;
        } else if (consts[i].tag == NP_TAG_CHAR || consts[i].tag == NP_TAG_TEXT) {
            put_u32_le(p + 4, 4u);
            put_u32_le(p + 8, (uint32_t)consts[i].bits);
            p += 12;
        } else if (consts[i].tag == NP_TAG_LIST) {
            uint32_t bl = 4u + 4u * consts[i].list_len;
            put_u32_le(p + 4, bl);
            put_u32_le(p + 8, consts[i].list_len);
            for (uint32_t k = 0; k < consts[i].list_len; k++) {
                put_u32_le(p + 12 + k * 4u, consts[i].list_ids[k]);
            }
            p += 8 + bl;
        }
    }

    /* SEC 5 SIG[0]: ordinary, 0 params, resultType=TYPE[1] */
    p = buf + off[5];
    put_u32_le(p + 0, 0u);
    put_u32_le(p + 4, 0u);
    put_u32_le(p + 8, NAPP_NONE);
    put_u32_le(p + 12, NAPP_NONE);
    put_u32_le(p + 16, 1u);
    put_u32_le(p + 20, NP_CONV_ORDINARY);

    /* SEC 6 FUNC + SEC 7 CODE */
    uint32_t pc_cur = 0u;
    for (uint32_t fi = 0; fi < func_count; fi++) {
        uint8_t *fp = buf + off[6] + (uint64_t)fi * 40ULL;
        put_u32_le(fp + 0, funcs[fi].name_str);
        put_u32_le(fp + 4, 0u); /* sig 0 */
        put_u32_le(fp + 8, pc_cur);
        put_u32_le(fp + 12, funcs[fi].code_count);
        put_u32_le(fp + 16, funcs[fi].local_count);
        put_u32_le(fp + 20, funcs[fi].max_stack);
        put_u32_le(fp + 24, funcs[fi].flags);
        put_u32_le(fp + 28, funcs[fi].lexical_parent_func);
        put_u32_le(fp + 32, funcs[fi].capture_site_pc);
        put_u32_le(fp + 36, 0u);

        for (uint32_t k = 0; k < funcs[fi].code_count; k++) {
            uint8_t *cp = buf + off[7] + (uint64_t)(pc_cur + k) * 16ULL;
            cp[0] = funcs[fi].code[k].op;
            cp[1] = funcs[fi].code[k].flags;
            put_u16_le(cp + 2, funcs[fi].code[k].reserved);
            put_u32_le(cp + 4, funcs[fi].code[k].x);
            put_u32_le(cp + 8, funcs[fi].code[k].y);
            put_u32_le(cp + 12, funcs[fi].code[k].z);
        }
        pc_cur += funcs[fi].code_count;
    }

    /* SEC 8 SOURCE */
    p = buf + off[8];
    put_u32_le(p + 0, mod_str_idx);
    put_u32_le(p + 4, 64u);

    /* SEC 9 MAP */
    for (uint32_t pc = 0; pc < total_code; pc++) {
        uint8_t *mp = buf + off[9] + (uint64_t)pc * 32ULL;
        put_u32_le(mp + 0, pc);
        put_u32_le(mp + 4, 0u);
        put_u32_le(mp + 8, 0u);
        put_u32_le(mp + 12, 1u);
        put_u32_le(mp + 16, 1u);
        put_u32_le(mp + 20, 1u);
        put_u32_le(mp + 24, 1u);
        put_u32_le(mp + 28, 2u);
    }

    *out_len = (size_t)eof;
    return buf;
}

static bool run_synth_expect_ok(const uint8_t *buf, size_t len,
                                napp_vm_output_t *out, mvp_diag_t *diag) {
    napp_package_t pkg;
    napp_verified_t ver;
    napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
    napp_vm_opts_t vmopts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u };
    memset(&pkg, 0, sizeof(pkg));
    memset(&ver, 0, sizeof(ver));
    memset(out, 0, sizeof(*out));
    memset(diag, 0, sizeof(*diag));
    bool ok = napp_load_bytes(buf, len, &pkg, diag) &&
              napp_verify_package(&pkg, &vopts, &ver, diag) &&
              napp_vm_run(&pkg, &ver, &vmopts, out, diag);
    napp_verified_free(&ver);
    napp_package_free(&pkg);
    return ok;
}

static bool run_synth_expect_vm_err(const uint8_t *buf, size_t len,
                                    np_status expected_abi, bool check_pc, uint32_t expected_pc,
                                    mvp_diag_t *diag) {
    napp_package_t pkg;
    napp_verified_t ver;
    napp_vm_output_t out;
    napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
    napp_vm_opts_t vmopts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u };
    memset(&pkg, 0, sizeof(pkg));
    memset(&ver, 0, sizeof(ver));
    memset(&out, 0, sizeof(out));
    memset(diag, 0, sizeof(*diag));
    bool loaded = napp_load_bytes(buf, len, &pkg, diag);
    bool verified = loaded && napp_verify_package(&pkg, &vopts, &ver, diag);
    bool aborted = verified && !napp_vm_run(&pkg, &ver, &vmopts, &out, diag);
    bool ok = aborted &&
              diag->abi_status == expected_abi &&
              (!check_pc || diag->pc == expected_pc) &&
              !out.completed &&
              out.root_outgoing_count == 0u &&
              out.root_incoming_count == 0u &&
              out.callee_count == 0u;
    napp_vm_output_free(&out);
    napp_verified_free(&ver);
    napp_package_free(&pkg);
    return ok;
}

/*
 * Helper for NEG-6 / SEC negative test cases:
 * Splices instructions into 03_call_static.app preserving wire layout, FUNC ranges, jumps, and MAP.
 */
static uint8_t *splice_03_negative_input(const uint8_t *base, size_t base_len,
                                         uint32_t target_func,
                                         uint32_t insert_gpc,
                                         const napp_insn_t *extra, uint32_t n_extra,
                                         size_t *out_len) {
    uint64_t func_off = sec_offset(base, NAPP_SEC_FUNC);
    uint64_t code_off = sec_offset(base, NAPP_SEC_CODE);
    uint64_t src_off  = sec_offset(base, NAPP_SEC_SOURCE);
    uint64_t map_off  = sec_offset(base, NAPP_SEC_MAP);
    uint32_t old_code_cnt = get_u32_le(base + 48u + (NAPP_SEC_CODE - 1u) * 32u + 4u);
    uint32_t new_code_cnt = old_code_cnt + n_extra;

    uint64_t new_code_len = (uint64_t)new_code_cnt * 16ULL;
    uint64_t new_src_off  = code_off + new_code_len;
    uint64_t new_map_off  = new_src_off + 8ULL;
    uint64_t new_map_len  = (uint64_t)new_code_cnt * 32ULL;
    uint64_t new_eof      = new_map_off + new_map_len;

    uint8_t *out = (uint8_t *)calloc(1u, (size_t)new_eof);
    if (!out) return NULL;
    memcpy(out, base, (size_t)code_off);
    put_u64_le(out + 16u, new_eof);

    put_u32_le(out + 48u + (NAPP_SEC_CODE - 1u) * 32u + 4u, new_code_cnt);
    put_u64_le(out + 48u + (NAPP_SEC_CODE - 1u) * 32u + 16u, new_code_len);
    put_u64_le(out + 48u + (NAPP_SEC_SOURCE - 1u) * 32u + 8u, new_src_off);
    put_u32_le(out + 48u + (NAPP_SEC_MAP - 1u) * 32u + 4u, new_code_cnt);
    put_u64_le(out + 48u + (NAPP_SEC_MAP - 1u) * 32u + 8u, new_map_off);
    put_u64_le(out + 48u + (NAPP_SEC_MAP - 1u) * 32u + 16u, new_map_len);

    for (uint32_t sid = NAPP_SEC_IMPORT; sid <= NAPP_SEC_POLICY_REQUEST; sid++) {
        put_u64_le(out + 48u + (sid - 1u) * 32u + 8u, new_eof);
    }

    uint32_t f0_cc = get_u32_le(base + func_off + 12u);
    uint32_t f1_cs = get_u32_le(base + func_off + 40u + 8u);
    uint32_t f1_cc = get_u32_le(base + func_off + 40u + 12u);
    uint32_t f1_cap = get_u32_le(base + func_off + 40u + 32u);
    if (target_func == 0u) {
        put_u32_le(out + func_off + 12u, f0_cc + n_extra);
        put_u32_le(out + func_off + 40u + 8u, f1_cs + n_extra);
        if (f1_cap >= insert_gpc) put_u32_le(out + func_off + 40u + 32u, f1_cap + n_extra);
    } else {
        put_u32_le(out + func_off + 40u + 12u, f1_cc + n_extra);
    }

    for (uint32_t i = 0; i < insert_gpc; i++) {
        uint8_t *dst = out + code_off + (uint64_t)i * 16ULL;
        const uint8_t *src = base + code_off + (uint64_t)i * 16ULL;
        memcpy(dst, src, 16u);
        uint8_t op = src[0];
        if (op == NP_OP_JUMP || op == NP_OP_BR_FALSE) {
            uint32_t tgt = get_u32_le(src + 4u);
            if (tgt >= insert_gpc) put_u32_le(dst + 4u, tgt + n_extra);
        }
    }
    for (uint32_t k = 0; k < n_extra; k++) {
        uint8_t *dst = out + code_off + (uint64_t)(insert_gpc + k) * 16ULL;
        dst[0] = extra[k].op;
        dst[1] = extra[k].flags;
        put_u16_le(dst + 2u, extra[k].reserved);
        put_u32_le(dst + 4u, extra[k].x);
        put_u32_le(dst + 8u, extra[k].y);
        put_u32_le(dst + 12u, extra[k].z);
    }
    for (uint32_t i = insert_gpc; i < old_code_cnt; i++) {
        uint8_t *dst = out + code_off + (uint64_t)(i + n_extra) * 16ULL;
        const uint8_t *src = base + code_off + (uint64_t)i * 16ULL;
        memcpy(dst, src, 16u);
        uint8_t op = src[0];
        if (op == NP_OP_JUMP || op == NP_OP_BR_FALSE) {
            uint32_t tgt = get_u32_le(src + 4u);
            if (tgt >= insert_gpc) put_u32_le(dst + 4u, tgt + n_extra);
        }
    }

    memcpy(out + new_src_off, base + src_off, 8u);
    for (uint32_t i = 0; i < new_code_cnt; i++) {
        uint32_t src_i = (i < insert_gpc) ? i : (i < insert_gpc + n_extra ? insert_gpc : i - n_extra);
        uint8_t *dst = out + new_map_off + (uint64_t)i * 32ULL;
        memcpy(dst, base + map_off + (uint64_t)src_i * 32ULL, 32u);
        put_u32_le(dst, i);
    }

    (void)base_len;
    *out_len = (size_t)new_eof;
    return out;
}

/* ---------------- Positive & Guard Tests (10 Real CP27 Fixtures) ---------------- */

static void run_positive_tests(void) {
    printf("\n=== POSITIVE & GUARD TESTS (10 REAL UNMODIFIED CP27 FIXTURES) ===\n");
    napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
    napp_vm_opts_t vmopts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u };

    /* POS-01: 01_arith_tut.app -> root outgoing [8] */
    {
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool ok = napp_load_file("fixtures/01_arith_tut.app", &pkg, &diag) &&
                  napp_verify_package(&pkg, &vopts, &ver, &diag) &&
                  napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        bool match = ok && out.completed &&
                     out.root_outgoing_count == 1u &&
                     out.root_outgoing[0].value.tag == NP_TAG_INT &&
                     (int64_t)out.root_outgoing[0].value.bits == 8 &&
                     out.root_incoming_count == 0u;
        char detail[384];
        if (ok) {
            snprintf(detail, sizeof(detail), "root_out=[%" PRId64 "] steps=%" PRIu64,
                     out.root_outgoing_count ? (int64_t)out.root_outgoing[0].value.bits : -1,
                     out.steps_executed);
        } else {
            snprintf(detail, sizeof(detail), "abi=%s proto=%s msg=%s",
                     np_status_name(diag.abi_status), mvp_proto_diag_name(diag.proto_diag), diag.message);
        }
        record_result("POS-01", "01_arith_tut.app (expected [8])", match, detail);
        napp_vm_output_free(&out); napp_verified_free(&ver); napp_package_free(&pkg);
    }

    /* POS-02: 02_branch_loop.app -> root outgoing [1] */
    {
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool ok = napp_load_file("fixtures/02_branch_loop.app", &pkg, &diag) &&
                  napp_verify_package(&pkg, &vopts, &ver, &diag) &&
                  napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        bool match = ok && out.completed &&
                     out.root_outgoing_count == 1u &&
                     out.root_outgoing[0].value.tag == NP_TAG_INT &&
                     (int64_t)out.root_outgoing[0].value.bits == 1 &&
                     out.root_incoming_count == 0u;
        char detail[256];
        snprintf(detail, sizeof(detail), "root_out=[%" PRId64 "] steps=%" PRIu64,
                 (ok && out.root_outgoing_count) ? (int64_t)out.root_outgoing[0].value.bits : -1,
                 out.steps_executed);
        record_result("POS-02", "02_branch_loop.app (expected [1])", match, detail);
        napp_vm_output_free(&out); napp_verified_free(&ver); napp_package_free(&pkg);
    }

    /* POS-03: 03_call_static.app -> CALL_REF proven, callee [7], root_in [7] */
    {
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool loaded = napp_load_file("fixtures/03_call_static.app", &pkg, &diag);
        bool verified = loaded && napp_verify_package(&pkg, &vopts, &ver, &diag);
        bool proven = verified && pkg.code[13].op == NP_OP_CALL_REF &&
                      ver.proven_call_targets[13] == 1u && ver.proven_call_slots[13] == 0u;
        bool ran = proven && napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        bool match = ran && out.completed &&
                     out.root_outgoing_count == 0u &&
                     out.root_incoming_count == 1u &&
                     out.root_incoming[0].value.tag == NP_TAG_INT &&
                     (int64_t)out.root_incoming[0].value.bits == 7 &&
                     out.callee_count == 1u &&
                     out.callees[0].outgoing_count == 1u &&
                     out.callees[0].outgoing[0].seq == out.root_incoming[0].seq;
        char detail[256];
        snprintf(detail, sizeof(detail), "proven=FUNC[1] callee_out=[%" PRId64 "] root_in=[%" PRId64 "]",
                 (ran && out.callee_count) ? (int64_t)out.callees[0].outgoing[0].value.bits : -1,
                 (ran && out.root_incoming_count) ? (int64_t)out.root_incoming[0].value.bits : -1);
        record_result("POS-03", "03_call_static.app (CALL_REF proven; callee/root_in [7])", match, detail);
        napp_vm_output_free(&out); napp_verified_free(&ver); napp_package_free(&pkg);
    }

    /* POS-04: 04_unsupported_guard.app -> PROMOTED to Block 1 positive (nested NESNE child -> [7]) */
    {
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool ok = napp_load_file("fixtures/04_unsupported_guard.app", &pkg, &diag) &&
                  napp_verify_package(&pkg, &vopts, &ver, &diag) &&
                  napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        bool match = ok && out.completed &&
                     out.root_outgoing_count == 1u &&
                     out.root_outgoing[0].value.tag == NP_TAG_INT &&
                     (int64_t)out.root_outgoing[0].value.bits == 7;
        char detail[256];
        snprintf(detail, sizeof(detail), "promoted_block1 root_out=[%" PRId64 "] steps=%" PRIu64,
                 (ok && out.root_outgoing_count) ? (int64_t)out.root_outgoing[0].value.bits : -1,
                 out.steps_executed);
        record_result("POS-04", "04_unsupported_guard.app (promoted Block 1 NESNE child -> [7])", match, detail);
        napp_vm_output_free(&out); napp_verified_free(&ver); napp_package_free(&pkg);
    }

    /* POS-05: 05_dec_text.app -> [DEC 4.0, TEXT "merhaba", INT 1] */
    {
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool ok = napp_load_file("fixtures/05_dec_text.app", &pkg, &diag) &&
                  napp_verify_package(&pkg, &vopts, &ver, &diag) &&
                  napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        bool match = ok && out.completed &&
                     out.root_outgoing_count == 3u &&
                     out.root_outgoing[0].value.tag == NP_TAG_DEC &&
                     u64_to_double(out.root_outgoing[0].value.bits) == 4.0 &&
                     out.root_outgoing[1].value.tag == NP_TAG_TEXT &&
                     out.root_outgoing[1].text_len == 7u &&
                     memcmp(out.root_outgoing[1].text_bytes, "merhaba", 7u) == 0 &&
                     out.root_outgoing[2].value.tag == NP_TAG_INT &&
                     out.root_outgoing[2].value.bits == 1ULL;
        char detail[256];
        snprintf(detail, sizeof(detail), "out=[%.17g, \"%s\", %" PRId64 "]",
                 (ok && out.root_outgoing_count >= 1u) ? u64_to_double(out.root_outgoing[0].value.bits) : -1.0,
                 (ok && out.root_outgoing_count >= 2u && out.root_outgoing[1].text_bytes) ? (const char *)out.root_outgoing[1].text_bytes : "?",
                 (ok && out.root_outgoing_count >= 3u) ? (int64_t)out.root_outgoing[2].value.bits : -1);
        record_result("POS-05", "05_dec_text.app (DEC 1.5+2.5=4, TEXT concat+EQ)", match, detail);
        napp_vm_output_free(&out); napp_verified_free(&ver); napp_package_free(&pkg);
    }

    /* POS-06: 06_list_group.app -> [[10, 20, 30], [9, 10]] */
    {
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool ok = napp_load_file("fixtures/06_list_group.app", &pkg, &diag) &&
                  napp_verify_package(&pkg, &vopts, &ver, &diag) &&
                  napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        bool match = ok && out.completed && out.root_outgoing_count == 2u &&
                     out.root_outgoing[0].value.tag == NP_TAG_LIST &&
                     out.root_outgoing[0].list_len == 3u &&
                     out.root_outgoing[0].list_items[0].raw.bits == 10ULL &&
                     out.root_outgoing[0].list_items[1].raw.bits == 20ULL &&
                     out.root_outgoing[0].list_items[2].raw.bits == 30ULL &&
                     out.root_outgoing[1].value.tag == NP_TAG_LIST &&
                     out.root_outgoing[1].list_len == 2u &&
                     out.root_outgoing[1].list_items[0].raw.bits == 9ULL &&
                     out.root_outgoing[1].list_items[1].raw.bits == 10ULL;
        char detail[256];
        snprintf(detail, sizeof(detail), "out_cnt=%u lens=[%u, %u]",
                 out.root_outgoing_count,
                 out.root_outgoing_count >= 1u ? out.root_outgoing[0].list_len : 0u,
                 out.root_outgoing_count >= 2u ? out.root_outgoing[1].list_len : 0u);
        record_result("POS-06", "06_list_group.app (LIST, GROUP, ADD concat -> [[10,20,30],[9,10]])", match, detail);
        napp_vm_output_free(&out); napp_verified_free(&ver); napp_package_free(&pkg);
    }

    /* POS-07: 07_scope_block.app -> EXEC_BLOCK + outer LOCAL + SELECT _1_ -> [4, 4] */
    {
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool ok = napp_load_file("fixtures/07_scope_block.app", &pkg, &diag) &&
                  napp_verify_package(&pkg, &vopts, &ver, &diag) &&
                  napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        bool match = ok && out.completed &&
                     out.root_outgoing_count == 2u &&
                     out.root_outgoing[0].value.bits == 4ULL &&
                     out.root_outgoing[1].value.bits == 4ULL &&
                     out.root_incoming_count == 1u &&
                     out.root_incoming[0].value.bits == 4ULL &&
                     out.callee_count == 1u &&
                     out.callees[0].outgoing_count == 1u &&
                     out.callees[0].outgoing[0].value.bits == 4ULL;
        char detail[256];
        snprintf(detail, sizeof(detail), "root_out=[%" PRId64 ", %" PRId64 "] root_in=[%" PRId64 "]",
                 out.root_outgoing_count >= 1u ? (int64_t)out.root_outgoing[0].value.bits : -1,
                 out.root_outgoing_count >= 2u ? (int64_t)out.root_outgoing[1].value.bits : -1,
                 out.root_incoming_count >= 1u ? (int64_t)out.root_incoming[0].value.bits : -1);
        record_result("POS-07", "07_scope_block.app (EXEC_BLOCK, outer LOCAL, SELECT -> [4,4])", match, detail);
        napp_vm_output_free(&out); napp_verified_free(&ver); napp_package_free(&pkg);
    }

    /* POS-08: 08_select_child.app -> 2D SELECT on NESNE child matrix -> [30] */
    {
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool ok = napp_load_file("fixtures/08_select_child.app", &pkg, &diag) &&
                  napp_verify_package(&pkg, &vopts, &ver, &diag) &&
                  napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        bool match = ok && out.completed &&
                     out.root_outgoing_count == 1u &&
                     out.root_outgoing[0].value.tag == NP_TAG_INT &&
                     out.root_outgoing[0].value.bits == 30ULL;
        char detail[256];
        snprintf(detail, sizeof(detail), "root_out=[%" PRId64 "] steps=%" PRIu64,
                 out.root_outgoing_count >= 1u ? (int64_t)out.root_outgoing[0].value.bits : -1,
                 out.steps_executed);
        record_result("POS-08", "08_select_child.app (NESNE child + 2D SELECT -> [30])", match, detail);
        napp_vm_output_free(&out); napp_verified_free(&ver); napp_package_free(&pkg);
    }

    /* POS-09: 09_repeat_child.app -> REPEAT_MARK preserves NESNE child without reset -> [12, 13] */
    {
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool ok = napp_load_file("fixtures/09_repeat_child.app", &pkg, &diag) &&
                  napp_verify_package(&pkg, &vopts, &ver, &diag) &&
                  napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        bool match = ok && out.completed &&
                     out.root_outgoing_count == 2u &&
                     out.root_outgoing[0].value.bits == 12ULL &&
                     out.root_outgoing[1].value.bits == 13ULL;
        char detail[256];
        snprintf(detail, sizeof(detail), "root_out=[%" PRId64 ", %" PRId64 "] steps=%" PRIu64,
                 out.root_outgoing_count >= 1u ? (int64_t)out.root_outgoing[0].value.bits : -1,
                 out.root_outgoing_count >= 2u ? (int64_t)out.root_outgoing[1].value.bits : -1,
                 out.steps_executed);
        record_result("POS-09", "09_repeat_child.app (REPEAT_MARK + IS_INIT child persistence -> [12,13])", match, detail);
        napp_vm_output_free(&out); napp_verified_free(&ver); napp_package_free(&pkg);
    }

    /* POS-10: 10_block2_unsupported_guard.app -> ABI Pass 1 PASS, Pass 2 pre-exec E_UNSUPPORTED_MVP */
    {
        napp_package_t pkg; napp_verified_t ver_abi, ver_mvp; mvp_diag_t d_abi, d_mvp;
        memset(&ver_abi, 0, sizeof(ver_abi)); memset(&ver_mvp, 0, sizeof(ver_mvp));
        bool loaded = napp_load_file("fixtures/10_block2_unsupported_guard.app", &pkg, &d_abi);
        napp_verify_opts_t abi_only = { NAPP_DEFAULT_VERIFY_BUDGET, false };
        bool abi_ok = loaded && napp_verify_package(&pkg, &abi_only, &ver_abi, &d_abi);
        bool mvp_rej = loaded && !napp_verify_package(&pkg, &vopts, &ver_mvp, &d_mvp);
        bool match = abi_ok && mvp_rej && d_mvp.proto_diag == MVP_PROTO_UNSUPPORTED_MVP && !ver_mvp.mvp_admitted;
        char detail[256];
        snprintf(detail, sizeof(detail), "abi_pass1=%s pass2=%s pc=%u",
                 abi_ok ? "OK" : "FAIL", mvp_proto_diag_name(d_mvp.proto_diag), d_mvp.pc);
        record_result("POS-10", "10_block2_unsupported_guard.app (Block 2 captured closure refusal)", match, detail);
        napp_verified_free(&ver_abi); napp_verified_free(&ver_mvp); napp_package_free(&pkg);
    }
}

/* ---------------- 8 Mandatory MVP Negative Tests (Preserved) ---------------- */

static void run_negative_tests(void) {
    printf("\n=== 8 MANDATORY NEGATIVE TEST CASES (MUTATED INPUTS ONLY) ===\n");
    size_t len01 = 0, len02 = 0, len03 = 0;
    uint8_t *raw01 = read_all("fixtures/01_arith_tut.app", &len01);
    uint8_t *raw02 = read_all("fixtures/02_branch_loop.app", &len02);
    uint8_t *raw03 = read_all("fixtures/03_call_static.app", &len03);
    if (!raw01 || !raw02 || !raw03) {
        record_result("NEG-SETUP", "Load fixture bytes", false, "Missing fixture file");
        free(raw01); free(raw02); free(raw03);
        return;
    }

    napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };

    /* NEG-1 */
    {
        uint8_t *m = (uint8_t *)malloc(len01);
        napp_package_t pkg; mvp_diag_t d1, d2, d3;
        memcpy(m, raw01, len01); m[0] = 'X';
        bool r1 = !napp_load_bytes(m, len01, &pkg, &d1) && d1.abi_status == NP_E_FORMAT;
        memcpy(m, raw01, len01); put_u16_le(m + 4, 2u);
        bool r2 = !napp_load_bytes(m, len01, &pkg, &d2) && d2.abi_status == NP_E_FORMAT;
        memcpy(m, raw01, len01); put_u16_le(m + 6, 0u);
        bool r3 = !napp_load_bytes(m, len01, &pkg, &d3) && d3.abi_status == NP_E_FORMAT;
        char detail[200];
        snprintf(detail, sizeof(detail), "magic=%s major2=%s minor0=%s",
                 np_status_name(d1.abi_status), np_status_name(d2.abi_status), np_status_name(d3.abi_status));
        record_result("NEG-1", "Invalid magic or ABI major/minor version", r1 && r2 && r3, detail);
        free(m);
    }

    /* NEG-2 */
    {
        uint8_t *m = (uint8_t *)malloc(len01);
        napp_package_t pkg; mvp_diag_t d1, d2, d3, d4;
        memcpy(m, raw01, len01); put_u32_le(m + 40, 1u);
        bool r1 = !napp_load_bytes(m, len01, &pkg, &d1) && d1.abi_status == NP_E_FORMAT;
        memcpy(m, raw01, len01); put_u16_le(m + 48 + 2, 1u);
        bool r2 = !napp_load_bytes(m, len01, &pkg, &d2) && d2.abi_status == NP_E_FORMAT;
        memcpy(m, raw01, len01); put_u32_le(m + 48 + 28, 1u);
        bool r3 = !napp_load_bytes(m, len01, &pkg, &d3) && d3.abi_status == NP_E_FORMAT;
        memcpy(m, raw01, len01); m[sec_offset(raw01, NAPP_SEC_CODE) + 1] = 1u;
        bool r4 = !napp_load_bytes(m, len01, &pkg, &d4) && d4.abi_status == NP_E_FORMAT;
        char detail[200];
        snprintf(detail, sizeof(detail), "hdr=%s sec_f=%s sec_r=%s op_f=%s",
                 np_status_name(d1.abi_status), np_status_name(d2.abi_status),
                 np_status_name(d3.abi_status), np_status_name(d4.abi_status));
        record_result("NEG-2", "Nonzero header/section/opcode reserved or flag fields", r1 && r2 && r3 && r4, detail);
        free(m);
    }

    /* NEG-3 */
    {
        uint8_t *m = (uint8_t *)malloc(len01);
        napp_package_t pkg; mvp_diag_t d1, d2, d3, d4;
        memcpy(m, raw01, len01); put_u64_le(m + 48 + 8, 0xFFFFFFFFFFFFFFF8ULL);
        bool r1 = !napp_load_bytes(m, len01, &pkg, &d1) && d1.abi_status == NP_E_FORMAT;
        memcpy(m, raw01, len01); put_u64_le(m + 48 + 32 + 8, 464ULL);
        bool r2 = !napp_load_bytes(m, len01, &pkg, &d2) && d2.abi_status == NP_E_FORMAT;
        memcpy(m, raw01, len01); m[498] = 0xAAu;
        bool r3 = !napp_load_bytes(m, len01, &pkg, &d3) && d3.abi_status == NP_E_FORMAT;
        memcpy(m, raw01, len01);
        bool r4 = !napp_load_bytes(m, len01 - 1u, &pkg, &d4) && d4.abi_status == NP_E_FORMAT;
        char detail[200];
        snprintf(detail, sizeof(detail), "ovf=%s ovl=%s pad=%s trunc=%s",
                 np_status_name(d1.abi_status), np_status_name(d2.abi_status),
                 np_status_name(d3.abi_status), np_status_name(d4.abi_status));
        record_result("NEG-3", "Section offset overflow, overlap, bad padding/alignment, EOF", r1 && r2 && r3 && r4, detail);
        free(m);
    }

    /* NEG-4 */
    {
        uint8_t *m = (uint8_t *)malloc(len03);
        napp_package_t pkg; napp_verified_t ver; mvp_diag_t d1, d2;
        uint64_t coff = sec_offset(raw03, NAPP_SEC_CODE);
        memcpy(m, raw03, len03); put_u32_le(m + coff + 3u * 16u + 4u, 99u);
        bool l1 = napp_load_bytes(m, len03, &pkg, &d1);
        bool r1 = l1 && !napp_verify_package(&pkg, &vopts, &ver, &d1) && d1.abi_status == NP_E_VERIFY;
        if (l1) napp_package_free(&pkg);

        memcpy(m, raw03, len03); put_u32_le(m + coff + 3u * 16u + 4u, 16u);
        bool l2 = napp_load_bytes(m, len03, &pkg, &d2);
        bool r2 = l2 && !napp_verify_package(&pkg, &vopts, &ver, &d2) && d2.abi_status == NP_E_VERIFY;
        if (l2) napp_package_free(&pkg);

        char detail[200];
        snprintf(detail, sizeof(detail), "oob_jump=%s cross_func=%s",
                 np_status_name(d1.abi_status), np_status_name(d2.abi_status));
        record_result("NEG-4", "Invalid branch target and out-of-function jump", r1 && r2, detail);
        free(m);
    }

    /* NEG-5 */
    {
        uint8_t *m1 = (uint8_t *)malloc(len01), *m2 = (uint8_t *)malloc(len02), *m3 = (uint8_t *)malloc(len03);
        napp_package_t pkg; napp_verified_t ver; mvp_diag_t d1, d2, d3, d4;
        uint64_t c01 = sec_offset(raw01, NAPP_SEC_CODE);
        memcpy(m1, raw01, len01); m1[c01] = NP_OP_DROP; put_u32_le(m1 + c01 + 4, 0u);
        bool l1 = napp_load_bytes(m1, len01, &pkg, &d1);
        bool r1 = l1 && !napp_verify_package(&pkg, &vopts, &ver, &d1) && d1.abi_status == NP_E_VERIFY;
        if (l1) napp_package_free(&pkg);

        memcpy(m1, raw01, len01); m1[c01 + 16] = NP_OP_READ; put_u32_le(m1 + c01 + 20, NP_ROLE_READ);
        bool l2 = napp_load_bytes(m1, len01, &pkg, &d2);
        bool r2 = l2 && !napp_verify_package(&pkg, &vopts, &ver, &d2) && d2.abi_status == NP_E_VERIFY;
        if (l2) napp_package_free(&pkg);

        memcpy(m3, raw03, len03);
        uint64_t c03 = sec_offset(raw03, NAPP_SEC_CODE);
        m3[c03 + 12u * 16u] = NP_OP_NOP; put_u32_le(m3 + c03 + 12u * 16u + 4u, 0u);
        bool l3 = napp_load_bytes(m3, len03, &pkg, &d3);
        bool r3 = l3 && !napp_verify_package(&pkg, &vopts, &ver, &d3) && d3.abi_status == NP_E_VERIFY;
        if (l3) napp_package_free(&pkg);

        memcpy(m2, raw02, len02);
        uint64_t c02 = sec_offset(raw02, NAPP_SEC_CODE);
        put_u32_le(m2 + c02 + 2u * 16u + 4u, 5u);
        bool l4 = napp_load_bytes(m2, len02, &pkg, &d4);
        bool r4 = l4 && !napp_verify_package(&pkg, &vopts, &ver, &d4) && d4.abi_status == NP_E_VERIFY;
        if (l4) napp_package_free(&pkg);

        char detail[200];
        snprintf(detail, sizeof(detail), "underflow=%s v_l=%s v_a=%s bad_join=%s",
                 np_status_name(d1.abi_status), np_status_name(d2.abi_status),
                 np_status_name(d3.abi_status), np_status_name(d4.abi_status));
        record_result("NEG-5", "Typed stack underflow, V/L/A mismatch, incompatible CFG join", r1 && r2 && r3 && r4, detail);
        free(m1); free(m2); free(m3);
    }

    /* NEG-6 */
    {
        napp_package_t pkg; napp_verified_t ver_abi, ver_mvp;
        mvp_diag_t d_unk, d_mut, d_cap, d_taint, d_join;
        napp_verify_opts_t abi_only = { NAPP_DEFAULT_VERIFY_BUDGET, false };

        uint8_t *m1 = (uint8_t *)malloc(len01);
        memcpy(m1, raw01, len01); m1[sec_offset(raw01, NAPP_SEC_CODE)] = 0xFEu;
        bool r_unk = !napp_load_bytes(m1, len01, &pkg, &d_unk) && d_unk.abi_status == NP_E_FORMAT;
        free(m1);

        napp_insn_t bind_insns[3] = {
            { NP_OP_LOCAL, 0, 0, 0u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u },
            { NP_OP_BIND,  0, 0, 0u, 0u, 0u }
        };
        size_t mlen = 0;
        uint8_t *m_mut = splice_03_negative_input(raw03, len03, 0u, 7u, bind_insns, 3u, &mlen);
        bool l_mut = m_mut && napp_load_bytes(m_mut, mlen, &pkg, &d_mut);
        bool abi_mut = l_mut && napp_verify_package(&pkg, &abi_only, &ver_abi, &d_mut);
        if (abi_mut) napp_verified_free(&ver_abi);
        bool r_mut = abi_mut && !napp_verify_package(&pkg, &vopts, &ver_mvp, &d_mut) &&
                     d_mut.proto_diag == MVP_PROTO_UNSUPPORTED_MVP;
        if (l_mut) napp_package_free(&pkg);
        free(m_mut);

        napp_insn_t cap_insns[3] = {
            { NP_OP_LOCAL,   0, 0, 0u, 1u, 0u },
            { NP_OP_IS_INIT, 0, 0, 0u, 0u, 0u },
            { NP_OP_DROP,    0, 0, 0u, 0u, 0u }
        };
        size_t clen = 0;
        uint8_t *m_cap = splice_03_negative_input(raw03, len03, 1u, 16u, cap_insns, 3u, &clen);
        bool l_cap = m_cap && napp_load_bytes(m_cap, clen, &pkg, &d_cap);
        bool abi_cap = l_cap && napp_verify_package(&pkg, &abi_only, &ver_abi, &d_cap);
        if (abi_cap) napp_verified_free(&ver_abi);
        bool r_cap = abi_cap && !napp_verify_package(&pkg, &vopts, &ver_mvp, &d_cap) &&
                     d_cap.proto_diag == MVP_PROTO_UNSUPPORTED_MVP;
        if (l_cap) napp_package_free(&pkg);
        free(m_cap);

        uint8_t *m_taint = (uint8_t *)malloc(len03);
        memcpy(m_taint, raw03, len03);
        m_taint[sec_offset(raw03, NAPP_SEC_CODE) + 9u * 16u] = NP_OP_REPEAT_MARK;
        bool l_taint = napp_load_bytes(m_taint, len03, &pkg, &d_taint);
        bool abi_taint = l_taint && napp_verify_package(&pkg, &abi_only, &ver_abi, &d_taint);
        if (abi_taint) napp_verified_free(&ver_abi);
        bool r_taint = abi_taint && !napp_verify_package(&pkg, &vopts, &ver_mvp, &d_taint) &&
                       d_taint.proto_diag == MVP_PROTO_UNSUPPORTED_MVP;
        if (l_taint) napp_package_free(&pkg);
        free(m_taint);

        memset(&d_join, 0, sizeof(d_join));
        napp_insn_t join_insns[8] = {
            { NP_OP_LOCAL,    0, 0, 1u, 0u, 0u },
            { NP_OP_CONST,    0, 0, 0u, 0u, 0u },
            { NP_OP_BR_FALSE, 0, 0, 13u, 0u, 0u },
            { NP_OP_LOCAL,    0, 0, 0u, 0u, 0u },
            { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_JUMP,     0, 0, 14u, 0u, 0u },
            { NP_OP_CONST,    0, 0, 0u, 0u, 0u },
            { NP_OP_BIND,     0, 0, 0u, 0u, 0u }
        };
        size_t jlen = 0;
        uint8_t *m_join = splice_03_negative_input(raw03, len03, 0u, 7u, join_insns, 8u, &jlen);
        if (m_join) put_u32_le(m_join + sec_offset(m_join, NAPP_SEC_FUNC) + 16u, 2u);
        bool l_join = m_join && napp_load_bytes(m_join, jlen, &pkg, &d_join);
        bool abi_join = l_join && napp_verify_package(&pkg, &abi_only, &ver_abi, &d_join);
        if (abi_join) napp_verified_free(&ver_abi);
        bool r_join = abi_join && !napp_verify_package(&pkg, &vopts, &ver_mvp, &d_join) &&
                      d_join.proto_diag == MVP_PROTO_UNSUPPORTED_MVP;
        if (l_join) napp_package_free(&pkg);
        free(m_join);

        char detail[260];
        snprintf(detail, sizeof(detail), "unk=%s mut=%s cap=%s taint=%s join=%s",
                 np_status_name(d_unk.abi_status), mvp_proto_diag_name(d_mut.proto_diag),
                 mvp_proto_diag_name(d_cap.proto_diag), mvp_proto_diag_name(d_taint.proto_diag),
                 mvp_proto_diag_name(d_join.proto_diag));
        record_result("NEG-6", "Unknown opcode + mutable/captured/tainted/join-escaped CALL_REF refusal",
                      r_unk && r_mut && r_cap && r_taint && r_join, detail);
    }

    /* NEG-7 */
    {
        uint8_t *m = (uint8_t *)malloc(len02);
        memcpy(m, raw02, len02);
        put_u32_le(m + sec_offset(raw02, NAPP_SEC_CODE) + 10u * 16u + 4u, 0u);
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool loaded = napp_load_bytes(m, len02, &pkg, &diag);
        bool verified = loaded && napp_verify_package(&pkg, &vopts, &ver, &diag);
        napp_vm_opts_t vm_opts = { 2000ULL, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u };
        bool aborted = verified && !napp_vm_run(&pkg, &ver, &vm_opts, &out, &diag);
        bool match = aborted && diag.abi_status == NP_E_STOP && diag.proto_diag == MVP_PROTO_TIMEOUT &&
                     !out.completed && out.root_outgoing_count == 0u && out.steps_executed == 2000ULL;
        char detail[200];
        snprintf(detail, sizeof(detail), "abi=%s proto=%s steps=%" PRIu64 " out=%u",
                 np_status_name(diag.abi_status), mvp_proto_diag_name(diag.proto_diag),
                 out.steps_executed, out.root_outgoing_count);
        record_result("NEG-7", "Infinite repeat budget exhaustion (E_STOP/E_TIMEOUT, 0 output)", match, detail);
        napp_vm_output_free(&out); napp_verified_free(&ver); if (loaded) napp_package_free(&pkg); free(m);
    }

    /* NEG-8 */
    {
        uint8_t *m = (uint8_t *)malloc(len02);
        memcpy(m, raw02, len02);
        put_u32_le(m + sec_offset(raw02, NAPP_SEC_CODE) + 10u * 16u + 4u, 0u);
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool loaded = napp_load_bytes(m, len02, &pkg, &diag);
        bool verified = loaded && napp_verify_package(&pkg, &vopts, &ver, &diag);
        napp_vm_opts_t vm_opts = { 100000ULL, 65536u, 32u };
        bool aborted = verified && !napp_vm_run(&pkg, &ver, &vm_opts, &out, &diag);
        bool match = aborted && diag.abi_status == NP_E_RESOURCE && diag.proto_diag == MVP_PROTO_OOM &&
                     !out.completed && out.root_outgoing_count == 0u;
        char detail[200];
        snprintf(detail, sizeof(detail), "abi=%s proto=%s arena=%zu/65536 out=%u",
                 np_status_name(diag.abi_status), mvp_proto_diag_name(diag.proto_diag),
                 out.arena_bytes_used, out.root_outgoing_count);
        record_result("NEG-8", "Bounded arena/heap OOM mid-run (E_RESOURCE/E_OOM, 0 output)", match, detail);
        napp_vm_output_free(&out); napp_verified_free(&ver); if (loaded) napp_package_free(&pkg); free(m);
    }

    free(raw01); free(raw02); free(raw03);
}

/* ---------------- SEC006 Pre-Review Finding Closure Tests (Preserved) ---------------- */

static uint8_t *append_tail_section(const uint8_t *base, size_t base_len,
                                    uint32_t sec_id_1based, uint32_t count,
                                    const uint8_t *payload, uint64_t payload_len,
                                    size_t *out_len) {
    uint64_t sec_off = (uint64_t)base_len;
    uint64_t end_raw = sec_off + payload_len;
    uint64_t new_eof = (end_raw + 7ULL) & ~7ULL;
    uint8_t *out = (uint8_t *)calloc(1u, (size_t)new_eof);
    if (!out) return NULL;
    memcpy(out, base, base_len);
    memcpy(out + sec_off, payload, (size_t)payload_len);
    put_u64_le(out + 16u, new_eof);
    uint32_t dpos = 48u + (sec_id_1based - 1u) * 32u;
    put_u32_le(out + dpos + 4u, count);
    put_u64_le(out + dpos + 8u, sec_off);
    put_u64_le(out + dpos + 16u, payload_len);
    for (uint32_t sid = sec_id_1based + 1u; sid <= NAPP_SECTION_COUNT; sid++) {
        put_u64_le(out + 48u + (sid - 1u) * 32u + 8u, new_eof);
    }
    *out_len = (size_t)new_eof;
    return out;
}

static void run_sec006_tests(void) {
    printf("\n=== SEC006 PRE-REVIEW SECURITY GUARD TESTS ===\n");
    size_t len01 = 0, len02 = 0, len03 = 0;
    uint8_t *raw01 = read_all("fixtures/01_arith_tut.app", &len01);
    uint8_t *raw02 = read_all("fixtures/02_branch_loop.app", &len02);
    uint8_t *raw03 = read_all("fixtures/03_call_static.app", &len03);
    if (!raw01 || !raw02 || !raw03) {
        record_result("SEC-SETUP", "Load fixtures for SEC006", false, "Missing fixture");
        free(raw01); free(raw02); free(raw03);
        return;
    }
    napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
    napp_verify_opts_t abi_only = { NAPP_DEFAULT_VERIFY_BUDGET, false };
    napp_vm_opts_t vmopts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u };

    /* SEC-1 */
    {
        uint8_t *m_ref = (uint8_t *)malloc(len02);
        memcpy(m_ref, raw02, len02);
        uint64_t c02 = sec_offset(raw02, NAPP_SEC_CODE);
        m_ref[c02 + 15u * 16u] = NP_OP_NOP; put_u32_le(m_ref + c02 + 15u * 16u + 4u, 0u);
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool ok1a = napp_load_bytes(m_ref, len02, &pkg, &diag) &&
                    napp_verify_package(&pkg, &vopts, &ver, &diag) &&
                    napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        uint32_t eff_mask = (ok1a && out.root_outgoing_count == 1u) ? out.root_outgoing[0].ref_effective_mask : 0u;
        bool r1a = ok1a && out.root_outgoing_count == 1u &&
                   out.root_outgoing[0].value.tag == NP_TAG_REF &&
                   eff_mask == (NP_ROLE_ACCESS | NP_ROLE_READ);
        napp_vm_output_free(&out); napp_verified_free(&ver); napp_package_free(&pkg); free(m_ref);

        napp_insn_t extra_emit[2] = {
            { NP_OP_PARAM, 0, 0, 1u, NP_ROLE_READ, 0u },
            { NP_OP_EMIT,  0, 0, 0u, 0u, 0u }
        };
        size_t mlen = 0;
        uint8_t *m_res = splice_03_negative_input(raw03, len03, 1u, 18u, extra_emit, 2u, &mlen);
        if (m_res) m_res[sec_offset(m_res, NAPP_SEC_CODE) + 14u * 16u] = NP_OP_EMIT;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool ok1b = m_res && napp_load_bytes(m_res, mlen, &pkg, &diag) &&
                    napp_verify_package(&pkg, &vopts, &ver, &diag) &&
                    napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        bool r1b = ok1b && out.root_outgoing_count == 1u &&
                   out.root_outgoing[0].value.tag == NP_TAG_LIST &&
                   out.root_outgoing[0].list_len == 2u;
        napp_vm_output_free(&out); napp_verified_free(&ver); napp_package_free(&pkg); free(m_res);

        char detail[200];
        snprintf(detail, sizeof(detail), "emit_ref_mask=0x%x multi_result_list=%s", eff_mask, r1b ? "OK" : "FAIL");
        record_result("SEC-1", "EMIT Ref attenuation (ACCESS|READ) + multi-element Result->LIST", r1a && r1b, detail);
    }

    /* SEC-3 */
    {
        uint8_t *m = (uint8_t *)malloc(len01);
        napp_package_t pkg; napp_verified_t ver; mvp_diag_t d_ms, d_str, d_cst, d_bgt;
        memcpy(m, raw01, len01); put_u32_le(m + sec_offset(raw01, NAPP_SEC_FUNC) + 20u, 1048576u);
        bool l_ms = napp_load_bytes(m, len01, &pkg, &d_ms);
        bool r_ms = l_ms && !napp_verify_package(&pkg, &vopts, &ver, &d_ms) && d_ms.abi_status == NP_E_VERIFY;
        if (l_ms) napp_package_free(&pkg);

        memcpy(m, raw01, len01); put_u32_le(m + 48u + (NAPP_SEC_STR - 1u) * 32u + 4u, 1000000u);
        bool r_str = !napp_load_bytes(m, len01, &pkg, &d_str) && d_str.abi_status == NP_E_FORMAT;

        memcpy(m, raw01, len01); put_u32_le(m + 48u + (NAPP_SEC_CONST - 1u) * 32u + 4u, 1000000u);
        bool r_cst = !napp_load_bytes(m, len01, &pkg, &d_cst) && d_cst.abi_status == NP_E_FORMAT;

        bool l_bgt = napp_load_bytes(raw01, len01, &pkg, &d_bgt);
        napp_verify_opts_t tight = { 5ULL, true };
        bool r_bgt = l_bgt && !napp_verify_package(&pkg, &tight, &ver, &d_bgt) &&
                     d_bgt.abi_status == NP_E_RESOURCE && d_bgt.proto_diag == MVP_PROTO_VERIFY_LIMIT;
        if (l_bgt) napp_package_free(&pkg);

        char detail[200];
        snprintf(detail, sizeof(detail), "maxStack=%s str=%s const=%s budget=%s",
                 np_status_name(d_ms.abi_status), np_status_name(d_str.abi_status),
                 np_status_name(d_cst.abi_status), mvp_proto_diag_name(d_bgt.proto_diag));
        record_result("SEC-3", "Pre-execution DoS guards (exact maxStack, STR/CONST bounds, budget)",
                      r_ms && r_str && r_cst && r_bgt, detail);
        free(m);
    }

    /* SEC-4 (updated for Block 1: DEC -0.0 == +0.0 + empty Result EQ + Komut Ref EQ) */
    {
        /* 4a: DEC -0.0 == +0.0 -> INT 1 */
        synth_str_t strs[1] = { { (const uint8_t *)"m", 1u } };
        synth_const_t consts[2] = {
            { NP_TAG_DEC, double_to_u64(-0.0), NULL, 0u },
            { NP_TAG_DEC, double_to_u64(+0.0), NULL, 0u }
        };
        napp_insn_t code[5] = {
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 1u, 0u, 0u },
            { NP_OP_EQ,    0, 0, 0u, 0u, 0u },
            { NP_OP_EMIT,  0, 0, 0u, 0u, 0u },
            { NP_OP_END,   0, 0, 0u, 0u, 0u }
        };
        synth_func_t fn = { 0u, 0u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code, 5u };
        size_t slen = 0;
        uint8_t *sbuf = build_synth_app(strs, 1u, 0u, consts, 2u, &fn, 1u, &slen);
        napp_vm_output_t out; mvp_diag_t d_dec;
        bool ok_dec = sbuf && run_synth_expect_ok(sbuf, slen, &out, &d_dec);
        bool r_dec = ok_dec && out.root_outgoing_count == 1u &&
                     out.root_outgoing[0].value.tag == NP_TAG_INT &&
                     out.root_outgoing[0].value.bits == 1ULL;
        napp_vm_output_free(&out); free(sbuf);

        /* 4b: Empty Result == Empty Result -> INT 1 */
        napp_insn_t eq_insns[2] = { { NP_OP_DUP, 0, 0, 0u, 0u, 0u }, { NP_OP_EQ, 0, 0, 0u, 0u, 0u } };
        size_t elen = 0;
        uint8_t *m_eq = splice_03_negative_input(raw03, len03, 0u, 14u, eq_insns, 2u, &elen);
        if (m_eq) {
            uint64_t coff = sec_offset(m_eq, NAPP_SEC_CODE);
            m_eq[coff + 16u * 16u] = NP_OP_EMIT;
            m_eq[coff + 18u * 16u] = NP_OP_NOP; put_u32_le(m_eq + coff + 18u * 16u + 4u, 0u); put_u32_le(m_eq + coff + 18u * 16u + 8u, 0u);
            m_eq[coff + 19u * 16u] = NP_OP_NOP; put_u32_le(m_eq + coff + 19u * 16u + 4u, 0u);
            put_u32_le(m_eq + sec_offset(m_eq, NAPP_SEC_FUNC) + 40u + 20u, 0u);
        }
        mvp_diag_t d_eq;
        bool ok_eq = m_eq && run_synth_expect_ok(m_eq, elen, &out, &d_eq);
        bool r_eq = ok_eq && out.root_outgoing_count == 1u && out.root_outgoing[0].value.bits == 1ULL;
        napp_vm_output_free(&out); free(m_eq);

        /* 4c: Komut Ref EQ -> E_TYPE */
        uint8_t *m_keq = (uint8_t *)malloc(len03);
        memcpy(m_keq, raw03, len03);
        uint64_t coff = sec_offset(m_keq, NAPP_SEC_CODE);
        m_keq[coff + 9u * 16u]  = NP_OP_DUP;
        m_keq[coff + 10u * 16u] = NP_OP_EQ;   put_u32_le(m_keq + coff + 10u * 16u + 4u, 0u);
        m_keq[coff + 11u * 16u] = NP_OP_DROP;
        m_keq[coff + 12u * 16u] = NP_OP_NOP;  put_u32_le(m_keq + coff + 12u * 16u + 4u, 0u);
        m_keq[coff + 13u * 16u] = NP_OP_NOP;  put_u32_le(m_keq + coff + 13u * 16u + 4u, 0u);
        m_keq[coff + 14u * 16u] = NP_OP_NOP;
        mvp_diag_t d_keq;
        bool r_keq = run_synth_expect_vm_err(m_keq, len03, NP_E_TYPE, false, 0u, &d_keq);
        free(m_keq);

        char detail[200];
        snprintf(detail, sizeof(detail), "neg0_eq_pos0=%s empty_res_eq=%s komut_eq=%s",
                 r_dec ? "INT(1)" : "FAIL", r_eq ? "INT(1)" : "FAIL", np_status_name(d_keq.abi_status));
        record_result("SEC-4", "DEC (-0.0==+0.0) + structural EQ on empty Result & Komut Ref",
                      r_dec && r_eq && r_keq, detail);
    }

    /* SEC-5 */
    {
        uint8_t *m_arg = (uint8_t *)malloc(len03);
        memcpy(m_arg, raw03, len03);
        uint64_t cst03 = sec_offset(raw03, NAPP_SEC_CONST);
        m_arg[cst03] = NP_TAG_CHAR;
        put_u32_le(m_arg + cst03 + 4u, 4u);
        put_u32_le(m_arg + cst03 + 8u, 0x41u);
        put_u32_le(m_arg + cst03 + 12u, 0u);
        put_u64_le(m_arg + 48u + (NAPP_SEC_CONST - 1u) * 32u + 16u, 12ULL);
        mvp_diag_t d_arg;
        bool r5a = run_synth_expect_vm_err(m_arg, len03, NP_E_TYPE, true, 11u, &d_arg);
        free(m_arg);

        napp_insn_t outer_call_pre[2] = { { NP_OP_LOCAL, 0, 0, 0u, 0u, 0u }, { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u } };
        size_t len5b1 = 0, len5b2 = 0;
        uint8_t *tmp5b = splice_03_negative_input(raw03, len03, 0u, 7u, outer_call_pre, 2u, &len5b1);
        napp_insn_t outer_call_post[2] = { { NP_OP_MAKE_ARG, 0, 0, NP_ROLE_READ, 0u, 0u }, { NP_OP_CALL_REF, 0, 0, 1u, 0u, 0u } };
        uint8_t *m_ret = tmp5b ? splice_03_negative_input(tmp5b, len5b1, 0u, 16u, outer_call_post, 2u, &len5b2) : NULL;
        free(tmp5b);
        if (m_ret) {
            put_u32_le(m_ret + sec_offset(m_ret, NAPP_SEC_CODE) + 3u * 16u + 4u, 7u);
            put_u32_le(m_ret + sec_offset(m_ret, NAPP_SEC_FUNC) + 20u, 3u);
        }
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t d_ret;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool ok5b = m_ret && napp_load_bytes(m_ret, len5b2, &pkg, &d_ret) &&
                    napp_verify_package(&pkg, &abi_only, &ver, &d_ret);
        bool r5b = false;
        if (ok5b) {
            ver.mvp_admitted = true;
            ver.proven_call_targets[15] = 1u; ver.proven_call_slots[15] = 0u;
            ver.proven_call_targets[17] = 1u; ver.proven_call_slots[17] = 0u;
            r5b = !napp_vm_run(&pkg, &ver, &vmopts, &out, &d_ret) &&
                  d_ret.abi_status == NP_E_TYPE && d_ret.pc == 15u;
        }
        napp_vm_output_free(&out); napp_verified_free(&ver); if (m_ret) napp_package_free(&pkg); free(m_ret);

        uint8_t *m_sig = (uint8_t *)malloc(len03);
        mvp_diag_t d_s1, d_s2;
        uint64_t poff = sec_offset(raw03, NAPP_SEC_PARAM), soff = sec_offset(raw03, NAPP_SEC_SIG);
        memcpy(m_sig, raw03, len03);
        put_u32_le(m_sig + poff, 1u); put_u32_le(m_sig + poff + 4u, NP_ROLE_ACCESS | NP_ROLE_TRANSFER);
        put_u32_le(m_sig + poff + 8u, NP_MODE_REF);
        put_u32_le(m_sig + soff + 36u, 0u); put_u32_le(m_sig + soff + 44u, NP_CONV_EXTERNAL);
        bool r5c1 = !napp_load_bytes(m_sig, len03, &pkg, &d_s1) && d_s1.abi_status == NP_E_FORMAT;

        memcpy(m_sig, raw03, len03);
        put_u32_le(m_sig + poff, 1u); put_u32_le(m_sig + poff + 4u, NP_ROLE_ACCESS | NP_ROLE_TRANSFER);
        put_u32_le(m_sig + poff + 8u, NP_MODE_REF);
        put_u32_le(m_sig + soff + 28u, 0u); put_u32_le(m_sig + soff + 32u, 0u);
        put_u32_le(m_sig + soff + 36u, 0u); put_u32_le(m_sig + soff + 44u, NP_CONV_INNER);
        bool r5c2 = !napp_load_bytes(m_sig, len03, &pkg, &d_s2) && d_s2.abi_status == NP_E_FORMAT;
        free(m_sig);

        uint8_t dup_imp[48]; memset(dup_imp, 0, sizeof(dup_imp));
        for (int k = 0; k < 2; k++) {
            put_u32_le(dup_imp + k * 24, 1u); put_u32_le(dup_imp + k * 24 + 4, 2u); put_u32_le(dup_imp + k * 24 + 8, 1u);
        }
        size_t ilen = 0; uint8_t *m_imp = append_tail_section(raw01, len01, NAPP_SEC_IMPORT, 2u, dup_imp, sizeof(dup_imp), &ilen);
        mvp_diag_t d_imp; bool r5d1 = m_imp && !napp_load_bytes(m_imp, ilen, &pkg, &d_imp) && d_imp.abi_status == NP_E_FORMAT; free(m_imp);

        uint8_t dup_glb[24]; memset(dup_glb, 0, sizeof(dup_glb));
        for (int k = 0; k < 2; k++) { put_u32_le(dup_glb + k * 12, 1u); put_u32_le(dup_glb + k * 12 + 8, NAPP_NONE); }
        size_t glen = 0; uint8_t *m_glb = append_tail_section(raw01, len01, NAPP_SEC_GLOBAL, 2u, dup_glb, sizeof(dup_glb), &glen);
        mvp_diag_t d_glb; bool r5d2 = m_glb && !napp_load_bytes(m_glb, glen, &pkg, &d_glb) && d_glb.abi_status == NP_E_FORMAT; free(m_glb);

        uint8_t dup_pol[32]; memset(dup_pol, 0, sizeof(dup_pol));
        for (int k = 0; k < 2; k++) { put_u32_le(dup_pol + k * 16, 2u); put_u32_le(dup_pol + k * 16 + 4, 1u); put_u32_le(dup_pol + k * 16 + 8, NP_ROLE_READ); }
        size_t plen = 0; uint8_t *m_pol = append_tail_section(raw01, len01, NAPP_SEC_POLICY_REQUEST, 2u, dup_pol, sizeof(dup_pol), &plen);
        mvp_diag_t d_pol; bool r5d3 = m_pol && !napp_load_bytes(m_pol, plen, &pkg, &d_pol) && d_pol.abi_status == NP_E_FORMAT; free(m_pol);

        char detail[240];
        snprintf(detail, sizeof(detail), "arg_pc=%u ret_pc=%u sig=%s/%s dup=%s/%s/%s",
                 d_arg.pc, d_ret.pc, np_status_name(d_s1.abi_status), np_status_name(d_s2.abi_status),
                 np_status_name(d_imp.abi_status), np_status_name(d_glb.abi_status), np_status_name(d_pol.abi_status));
        record_result("SEC-5", "originPc (CALL_REF arg & END return) + SIG overlap + dup keys",
                      r5a && r5b && r5c1 && r5c2 && r5d1 && r5d2 && r5d3, detail);
    }

    free(raw01); free(raw02); free(raw03);
}

/* ---------------- Block 1 Targeted Synthetic Unit Tests ---------------- */

static void run_block1_unit_tests(void) {
    printf("\n=== BLOCK 1 TARGETED SYNTHETIC UNIT TESTS (INCL. CP27-UNEMITTED OPCODES) ===\n");

    /* BLK1-DEC-TEXT: DEC SUB/MUL/DIV/NEG + NUL-embedded TEXT concat & structural EQ */
    {
        static const uint8_t s0[] = { 'a', 0x00, 'b' }; /* "a\0b" */
        static const uint8_t s1[] = { 'a', 0x00, 'b', 'c' }; /* "a\0bc" */
        static const uint8_t s2[] = { 'a', 0x00, 'c' }; /* "a\0c" */
        static const uint8_t s3[] = { 'c' };
        static const uint8_t s4[] = { 'm' };
        synth_str_t strs[5] = { { s0, 3u }, { s1, 4u }, { s2, 3u }, { s3, 1u }, { s4, 1u } };
        synth_const_t consts[7] = {
            { NP_TAG_DEC,  double_to_u64(9.0), NULL, 0u },
            { NP_TAG_DEC,  double_to_u64(2.0), NULL, 0u },
            { NP_TAG_INT,  3ULL,               NULL, 0u },
            { NP_TAG_TEXT, 0u,                 NULL, 0u }, /* "a\0b" */
            { NP_TAG_TEXT, 3u,                 NULL, 0u }, /* "c" */
            { NP_TAG_TEXT, 1u,                 NULL, 0u }, /* "a\0bc" */
            { NP_TAG_TEXT, 2u,                 NULL, 0u }  /* "a\0c" */
        };
        napp_insn_t code[19] = {
            /* (-(9.0 - 3)) / 2.0 = -3.0 */
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 2u, 0u, 0u },
            { NP_OP_SUB,   0, 0, 0u, 0u, 0u },
            { NP_OP_NEG,   0, 0, 0u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 1u, 0u, 0u },
            { NP_OP_DIV,   0, 0, 0u, 0u, 0u },
            { NP_OP_EMIT,  0, 0, 0u, 0u, 0u },
            /* "a\0b" + "c" -> "a\0bc" (len 4) */
            { NP_OP_CONST, 0, 0, 3u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 4u, 0u, 0u },
            { NP_OP_ADD,   0, 0, 0u, 0u, 0u },
            { NP_OP_DUP,   0, 0, 0u, 0u, 0u },
            { NP_OP_EMIT,  0, 0, 0u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 5u, 0u, 0u },
            { NP_OP_EQ,    0, 0, 0u, 0u, 0u }, /* 1 */
            { NP_OP_EMIT,  0, 0, 0u, 0u, 0u },
            /* "a\0b" == "a\0c" -> 0 (must not stop at NUL!) */
            { NP_OP_CONST, 0, 0, 3u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 6u, 0u, 0u },
            { NP_OP_EQ,    0, 0, 0u, 0u, 0u }, /* 0 */
            { NP_OP_EMIT,  0, 0, 0u, 0u, 0u }
        };
        /* Append END */
        napp_insn_t code20[20];
        memcpy(code20, code, sizeof(code));
        code20[19] = (napp_insn_t){ NP_OP_END, 0, 0, 0u, 0u, 0u };
        synth_func_t fn = { 4u, 0u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code20, 20u };
        size_t len = 0;
        uint8_t *buf = build_synth_app(strs, 5u, 4u, consts, 7u, &fn, 1u, &len);
        napp_vm_output_t out; mvp_diag_t diag;
        bool ok = buf && run_synth_expect_ok(buf, len, &out, &diag);
        bool match = ok && out.root_outgoing_count == 4u &&
                     out.root_outgoing[0].value.tag == NP_TAG_DEC &&
                     u64_to_double(out.root_outgoing[0].value.bits) == -3.0 &&
                     out.root_outgoing[1].value.tag == NP_TAG_TEXT &&
                     out.root_outgoing[1].text_len == 4u &&
                     memcmp(out.root_outgoing[1].text_bytes, s1, 4u) == 0 &&
                     out.root_outgoing[2].value.bits == 1ULL &&
                     out.root_outgoing[3].value.bits == 0ULL;
        char detail[384];
        if (ok) {
            snprintf(detail, sizeof(detail), "dec=%.17g nul_text_len=%u eq1=%" PRIu64 " eq2=%" PRIu64,
                     u64_to_double(out.root_outgoing[0].value.bits),
                     out.root_outgoing[1].text_len,
                     out.root_outgoing[2].value.bits,
                     out.root_outgoing[3].value.bits);
        } else {
            snprintf(detail, sizeof(detail), "abi=%s msg=%s", np_status_name(diag.abi_status), diag.message);
        }
        record_result("BLK1-DEC-TXT", "DEC SUB/NEG/DIV + NUL-safe TEXT concat and structural EQ", match, detail);
        napp_vm_output_free(&out); free(buf);
    }

    /* BLK1-ROW-COW: ROW_TARGET + READ_ROW + REPLACE (copy-on-write snapshot) + CLEAR_ROW + NULL list EQ */
    {
        static const uint8_t sm[] = { 'm' };
        synth_str_t strs[1] = { { sm, 1u } };
        uint32_t null_list_ids[2] = { 5u, 4u }; /* [NULL, 99] */
        synth_const_t consts[7] = {
            { NP_TAG_INT,  10ULL, NULL, 0u }, /* 0 */
            { NP_TAG_INT,  20ULL, NULL, 0u }, /* 1 */
            { NP_TAG_INT,  1ULL,  NULL, 0u }, /* 2 */
            { NP_TAG_INT,  2ULL,  NULL, 0u }, /* 3 */
            { NP_TAG_INT,  99ULL, NULL, 0u }, /* 4 */
            { NP_TAG_NULL, 0ULL,  NULL, 0u }, /* 5 */
            { NP_TAG_LIST, 0ULL,  null_list_ids, 2u } /* 6: [NULL, 99] */
        };
        napp_insn_t code[37] = {
            /* slot 0: [10, 20] */
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u },
            { NP_OP_CONST,      0, 0, 0u, 0u, 0u },
            { NP_OP_CONST,      0, 0, 1u, 0u, 0u },
            { NP_OP_LIST,       0, 0, 2u, 0u, 0u },
            { NP_OP_BIND,       0, 0, 0u, 0u, 0u },
            /* slot 1: snapshot of [10, 20] BEFORE REPLACE */
            { NP_OP_LOCAL,      0, 0, 1u, 0u, 0u },
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u },
            { NP_OP_SLOT_REF,   0, 0, 0u, 0u, 0u },
            { NP_OP_READ,       0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_BIND,       0, 0, 0u, 0u, 0u },
            /* READ_ROW on index 2 -> 20 */
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u },
            { NP_OP_SLOT_REF,   0, 0, 0u, 0u, 0u },
            { NP_OP_CONST,      0, 0, 3u, 0u, 0u },
            { NP_OP_ROW_TARGET, 0, 0, 1u, 0u, 0u },
            { NP_OP_READ_ROW,   0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_EMIT,       0, 0, 0u, 0u, 0u },
            /* REPLACE index 2 with 99 -> slot 0 becomes [10, 99], slot 1 stays [10, 20] */
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u },
            { NP_OP_SLOT_REF,   0, 0, 0u, 0u, 0u },
            { NP_OP_CONST,      0, 0, 3u, 0u, 0u },
            { NP_OP_ROW_TARGET, 0, 0, 1u, 0u, 0u },
            { NP_OP_CONST,      0, 0, 4u, 0u, 0u },
            { NP_OP_REPLACE,    0, 0, 0u, 0u, 0u },
            /* emit old snapshot [10, 20] */
            { NP_OP_LOCAL,      0, 0, 1u, 0u, 0u },
            { NP_OP_SLOT_REF,   0, 0, 0u, 0u, 0u },
            { NP_OP_READ,       0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_EMIT,       0, 0, 0u, 0u, 0u },
            /* CLEAR_ROW index 1 -> [NULL, 99] */
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u },
            { NP_OP_SLOT_REF,   0, 0, 0u, 0u, 0u },
            { NP_OP_CONST,      0, 0, 2u, 0u, 0u },
            { NP_OP_ROW_TARGET, 0, 0, 1u, 0u, 0u },
            { NP_OP_CLEAR_ROW,  0, 0, 0u, 0u, 0u },
            /* compare slot 0 == [NULL, 99] -> INT 1 */
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u },
            { NP_OP_SLOT_REF,   0, 0, 0u, 0u, 0u },
            { NP_OP_READ,       0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_CONST,      0, 0, 6u, 0u, 0u },
            { NP_OP_EQ,         0, 0, 0u, 0u, 0u },
            { NP_OP_EMIT,       0, 0, 0u, 0u, 0u }
        };
        napp_insn_t code38[38];
        memcpy(code38, code, sizeof(code));
        code38[37] = (napp_insn_t){ NP_OP_END, 0, 0, 0u, 0u, 0u };
        synth_func_t fn = { 0u, 2u, 3u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code38, 38u };
        size_t len = 0;
        uint8_t *buf = build_synth_app(strs, 1u, 0u, consts, 7u, &fn, 1u, &len);
        napp_vm_output_t out; mvp_diag_t diag;
        bool ok = buf && run_synth_expect_ok(buf, len, &out, &diag);
        bool match = ok && out.root_outgoing_count == 3u &&
                     out.root_outgoing[0].value.bits == 20ULL &&
                     out.root_outgoing[1].value.tag == NP_TAG_LIST &&
                     out.root_outgoing[1].list_len == 2u &&
                     out.root_outgoing[1].list_items[1].raw.bits == 20ULL &&
                     out.root_outgoing[2].value.bits == 1ULL;
        char detail[384];
        if (ok) {
            snprintf(detail, sizeof(detail), "read_row=%" PRIu64 " cow_snap=[%" PRIu64 ",%" PRIu64 "] null_eq=%" PRIu64,
                     out.root_outgoing[0].value.bits,
                     out.root_outgoing[1].list_len == 2u ? out.root_outgoing[1].list_items[0].raw.bits : (uint64_t)0,
                     out.root_outgoing[1].list_len == 2u ? out.root_outgoing[1].list_items[1].raw.bits : (uint64_t)0,
                     out.root_outgoing[2].value.bits);
        } else {
            snprintf(detail, sizeof(detail), "abi=%s msg=%s", np_status_name(diag.abi_status), diag.message);
        }
        record_result("BLK1-ROW-COW", "Synthetic ROW_TARGET + READ_ROW + REPLACE(CoW) + CLEAR_ROW(NULL)", match, detail);
        napp_vm_output_free(&out); free(buf);
    }

    /* BLK1-APP-SET: SET_PAYLOAD + APPEND (scalar, explicit list, empty Result) + DESTROY invalidates alias */
    {
        static const uint8_t sm[] = { 'm' };
        synth_str_t strs[1] = { { sm, 1u } };
        synth_const_t consts[3] = {
            { NP_TAG_INT, 10ULL, NULL, 0u },
            { NP_TAG_INT, 20ULL, NULL, 0u },
            { NP_TAG_INT, 30ULL, NULL, 0u }
        };
        /* Part A: SET_PAYLOAD 10 -> APPEND 20 -> APPEND [30] -> APPEND (GROUP 0) -> [10, 20, [30], []] */
        napp_insn_t code[24] = {
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u },
            { NP_OP_NEW,         0, 0, 0u, NAPP_NONE, 0u },
            { NP_OP_DUP,         0, 0, 0u, 0u, 0u },
            { NP_OP_CONST,       0, 0, 0u, 0u, 0u },
            { NP_OP_SET_PAYLOAD, 0, 0, 0u, 0u, 0u },
            { NP_OP_DUP,         0, 0, 0u, 0u, 0u },
            { NP_OP_CONST,       0, 0, 1u, 0u, 0u },
            { NP_OP_APPEND,      0, 0, 0u, 0u, 0u },
            { NP_OP_DUP,         0, 0, 0u, 0u, 0u },
            { NP_OP_CONST,       0, 0, 2u, 0u, 0u },
            { NP_OP_LIST,        0, 0, 1u, 0u, 0u },
            { NP_OP_APPEND,      0, 0, 0u, 0u, 0u },
            { NP_OP_DUP,         0, 0, 0u, 0u, 0u },
            { NP_OP_GROUP,       0, 0, 0u, 0u, 0u },
            { NP_OP_APPEND,      0, 0, 0u, 0u, 0u },
            { NP_OP_READ,        0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_EMIT,        0, 0, 0u, 0u, 0u },
            /* Alias slot 1 to slot 0, then DESTROY slot 0 */
            { NP_OP_LOCAL,       0, 0, 1u, 0u, 0u },
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u },
            { NP_OP_SLOT_REF,    0, 0, 0u, 0u, 0u },
            { NP_OP_BIND,        0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u },
            { NP_OP_SLOT_REF,    0, 0, 0u, 0u, 0u },
            { NP_OP_DESTROY,     0, 0, 0u, 0u, 0u }
        };
        napp_insn_t codeA[25];
        memcpy(codeA, code, sizeof(code));
        codeA[24] = (napp_insn_t){ NP_OP_END, 0, 0, 0u, 0u, 0u };
        synth_func_t fnA = { 0u, 2u, 3u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, codeA, 25u };
        size_t lenA = 0;
        uint8_t *bufA = build_synth_app(strs, 1u, 0u, consts, 3u, &fnA, 1u, &lenA);
        napp_vm_output_t out; mvp_diag_t diag;
        bool okA = bufA && run_synth_expect_ok(bufA, lenA, &out, &diag);
        bool rA = okA && out.root_outgoing_count == 1u &&
                  out.root_outgoing[0].value.tag == NP_TAG_LIST &&
                  out.root_outgoing[0].list_len == 4u &&
                  out.root_outgoing[0].list_items[0].raw.bits == 10ULL &&
                  out.root_outgoing[0].list_items[1].raw.bits == 20ULL &&
                  out.root_outgoing[0].list_items[2].raw.tag == NP_TAG_LIST &&
                  out.root_outgoing[0].list_items[2].list_len == 1u &&
                  out.root_outgoing[0].list_items[2].list_items[0].raw.bits == 30ULL &&
                  out.root_outgoing[0].list_items[3].raw.tag == NP_TAG_LIST &&
                  out.root_outgoing[0].list_items[3].list_len == 0u;
        napp_vm_output_free(&out); free(bufA);

        /* Part B: Reading alias slot 1 after DESTROY on slot 0 -> NP_E_NULL + 0 output */
        napp_insn_t codeB[29];
        memcpy(codeB, code, sizeof(code));
        codeB[24] = (napp_insn_t){ NP_OP_LOCAL,    0, 0, 1u, 0u, 0u };
        codeB[25] = (napp_insn_t){ NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u };
        codeB[26] = (napp_insn_t){ NP_OP_READ,     0, 0, NP_ROLE_READ, 0u, 0u };
        codeB[27] = (napp_insn_t){ NP_OP_DROP,     0, 0, 0u, 0u, 0u };
        codeB[28] = (napp_insn_t){ NP_OP_END,      0, 0, 0u, 0u, 0u };
        synth_func_t fnB = { 0u, 2u, 3u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, codeB, 29u };
        size_t lenB = 0;
        uint8_t *bufB = build_synth_app(strs, 1u, 0u, consts, 3u, &fnB, 1u, &lenB);
        mvp_diag_t diagB;
        bool rB = bufB && run_synth_expect_vm_err(bufB, lenB, NP_E_NULL, false, 0u, &diagB);
        free(bufB);

        char detail[200];
        snprintf(detail, sizeof(detail), "append_set=%s destroy_alias=%s",
                 rA ? "[10,20,[30],[]]" : "FAIL", np_status_name(diagB.abi_status));
        record_result("BLK1-APP-SET", "Synthetic SET_PAYLOAD + APPEND + DESTROY alias invalidation", rA && rB, detail);
    }

    /* BLK1-RES-LIST: ABI §1/§3 Result-in-LIST rules (singleton unwraps, empty/multi -> inner list, explicit list stays 1) */
    {
        static const uint8_t sm[] = { 'm' };
        synth_str_t strs[1] = { { sm, 1u } };
        synth_const_t consts[3] = {
            { NP_TAG_INT, 1ULL, NULL, 0u },
            { NP_TAG_INT, 2ULL, NULL, 0u },
            { NP_TAG_INT, 3ULL, NULL, 0u }
        };
        napp_insn_t code[12] = {
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u },
            { NP_OP_GROUP, 0, 0, 1u, 0u, 0u }, /* singleton Result(1) -> unwraps to 1 */
            { NP_OP_GROUP, 0, 0, 0u, 0u, 0u }, /* empty Result -> inner [] */
            { NP_OP_CONST, 0, 0, 1u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 2u, 0u, 0u },
            { NP_OP_GROUP, 0, 0, 2u, 0u, 0u }, /* multi Result -> inner [2, 3] */
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u },
            { NP_OP_LIST,  0, 0, 1u, 0u, 0u }, /* explicit [1] -> stays [1] */
            { NP_OP_LIST,  0, 0, 4u, 0u, 0u }, /* [1, [], [2, 3], [1]] */
            { NP_OP_EMIT,  0, 0, 0u, 0u, 0u },
            { NP_OP_END,   0, 0, 0u, 0u, 0u }
        };
        synth_func_t fn = { 0u, 0u, 4u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code, 11u };
        size_t len = 0;
        uint8_t *buf = build_synth_app(strs, 1u, 0u, consts, 3u, &fn, 1u, &len);
        napp_vm_output_t out; mvp_diag_t diag;
        bool ok = buf && run_synth_expect_ok(buf, len, &out, &diag);
        bool match = ok && out.root_outgoing_count == 1u &&
                     out.root_outgoing[0].list_len == 4u &&
                     out.root_outgoing[0].list_items[0].raw.tag == NP_TAG_INT &&
                     out.root_outgoing[0].list_items[0].raw.bits == 1ULL &&
                     out.root_outgoing[0].list_items[1].raw.tag == NP_TAG_LIST &&
                     out.root_outgoing[0].list_items[1].list_len == 0u &&
                     out.root_outgoing[0].list_items[2].raw.tag == NP_TAG_LIST &&
                     out.root_outgoing[0].list_items[2].list_len == 2u &&
                     out.root_outgoing[0].list_items[3].raw.tag == NP_TAG_LIST &&
                     out.root_outgoing[0].list_items[3].list_len == 1u;
        char detail[384];
        if (ok) {
            snprintf(detail, sizeof(detail), "shape=[INT(1), [], [2,3], [1]]");
        } else {
            snprintf(detail, sizeof(detail), "abi=%s msg=%s", np_status_name(diag.abi_status), diag.message);
        }
        record_result("BLK1-RES-LST", "ABI §1/§3 Result-in-LIST rules (singleton/empty/multi/explicit)", match, detail);
        napp_vm_output_free(&out); free(buf);
    }
}

/* ---------------- Block 1 Negative Security Tests (Exact Error + 0 Side Effects) ---------------- */

static void run_block1_negative_tests(void) {
    printf("\n=== BLOCK 1 NEGATIVE SECURITY TESTS (EXACT ABI ERRORS + 0 SIDE EFFECTS) ===\n");
    static const uint8_t sm[] = { 'm' };
    static const uint8_t sb[] = { 'b' };
    static const uint8_t sc[] = { 'c' };

    /* B1NEG-DEC: DEC overflow to +Inf -> E_RANGE; DEC / ±0.0 -> E_DIV_ZERO; wire NaN -> E_FORMAT */
    {
        synth_str_t strs[1] = { { sm, 1u } };
        synth_const_t c_ovf[3] = {
            { NP_TAG_INT, 777ULL, NULL, 0u },
            { NP_TAG_DEC, double_to_u64(1e308), NULL, 0u },
            { NP_TAG_DEC, double_to_u64(10.0),  NULL, 0u }
        };
        napp_insn_t code_ovf[7] = {
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u },
            { NP_OP_EMIT,  0, 0, 0u, 0u, 0u }, /* must NOT publish on abort */
            { NP_OP_CONST, 0, 0, 1u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 2u, 0u, 0u },
            { NP_OP_MUL,   0, 0, 0u, 0u, 0u }, /* +Inf -> E_RANGE */
            { NP_OP_DROP,  0, 0, 0u, 0u, 0u },
            { NP_OP_END,   0, 0, 0u, 0u, 0u }
        };
        synth_func_t fn = { 0u, 0u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code_ovf, 7u };
        size_t len = 0; mvp_diag_t d_inf, d_div0, d_nan;
        uint8_t *b1 = build_synth_app(strs, 1u, 0u, c_ovf, 3u, &fn, 1u, &len);
        bool r1 = b1 && run_synth_expect_vm_err(b1, len, NP_E_RANGE, false, 0u, &d_inf);
        free(b1);

        synth_const_t c_div[3] = {
            { NP_TAG_INT, 777ULL, NULL, 0u },
            { NP_TAG_DEC, double_to_u64(1.0),  NULL, 0u },
            { NP_TAG_DEC, double_to_u64(-0.0), NULL, 0u }
        };
        code_ovf[4].op = NP_OP_DIV;
        uint8_t *b2 = build_synth_app(strs, 1u, 0u, c_div, 3u, &fn, 1u, &len);
        bool r2 = b2 && run_synth_expect_vm_err(b2, len, NP_E_DIV_ZERO, false, 0u, &d_div0);
        free(b2);

        synth_const_t c_nan[1] = { { NP_TAG_DEC, 0x7FF8000000000000ULL, NULL, 0u } };
        napp_insn_t code_nan[3] = { { NP_OP_CONST, 0, 0, 0u, 0u, 0u }, { NP_OP_DROP, 0, 0, 0u, 0u, 0u }, { NP_OP_END, 0, 0, 0u, 0u, 0u } };
        synth_func_t fn_nan = { 0u, 0u, 1u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code_nan, 3u };
        uint8_t *b3 = build_synth_app(strs, 1u, 0u, c_nan, 1u, &fn_nan, 1u, &len);
        napp_package_t pkg;
        bool r3 = b3 && !napp_load_bytes(b3, len, &pkg, &d_nan) && d_nan.abi_status == NP_E_FORMAT;
        free(b3);

        char detail[200];
        snprintf(detail, sizeof(detail), "inf=%s div_neg0=%s wire_nan=%s (0 output)",
                 np_status_name(d_inf.abi_status), np_status_name(d_div0.abi_status), np_status_name(d_nan.abi_status));
        record_result("B1NEG-DEC", "DEC Inf->E_RANGE, /-0.0->E_DIV_ZERO, wire NaN->E_FORMAT (0 side effects)",
                      r1 && r2 && r3, detail);
    }

    /* B1NEG-NULL: SELECT NULL slot, READ_ROW NULL slot, top-level EQ NULL -> E_NULL + 0 output */
    {
        synth_str_t strs[1] = { { sm, 1u } };
        uint32_t ids[1] = { 1u };
        synth_const_t consts[4] = {
            { NP_TAG_INT,  777ULL, NULL, 0u }, /* 0 */
            { NP_TAG_NULL, 0ULL,   NULL, 0u }, /* 1 */
            { NP_TAG_LIST, 0ULL,   ids,  1u }, /* 2: [NULL] */
            { NP_TAG_INT,  1ULL,   NULL, 0u }  /* 3 */
        };
        napp_insn_t c_sel[7] = {
            { NP_OP_CONST,  0, 0, 0u, 0u, 0u }, { NP_OP_EMIT, 0, 0, 0u, 0u, 0u },
            { NP_OP_CONST,  0, 0, 2u, 0u, 0u }, { NP_OP_CONST, 0, 0, 3u, 0u, 0u },
            { NP_OP_SELECT, 0, 0, 1u, 0u, 0u }, { NP_OP_DROP, 0, 0, 0u, 0u, 0u },
            { NP_OP_END,    0, 0, 0u, 0u, 0u }
        };
        synth_func_t f1 = { 0u, 0u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_sel, 7u };
        size_t len = 0; mvp_diag_t d1, d2, d3;
        uint8_t *b1 = build_synth_app(strs, 1u, 0u, consts, 4u, &f1, 1u, &len);
        bool r1 = b1 && run_synth_expect_vm_err(b1, len, NP_E_NULL, false, 0u, &d1);
        free(b1);

        napp_insn_t c_rrow[12] = {
            { NP_OP_CONST,      0, 0, 0u, 0u, 0u }, { NP_OP_EMIT, 0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u }, { NP_OP_CONST, 0, 0, 2u, 0u, 0u }, { NP_OP_BIND, 0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u }, { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_CONST,      0, 0, 3u, 0u, 0u }, { NP_OP_ROW_TARGET, 0, 0, 1u, 0u, 0u },
            { NP_OP_READ_ROW,   0, 0, NP_ROLE_READ, 0u, 0u }, { NP_OP_DROP, 0, 0, 0u, 0u, 0u },
            { NP_OP_END,        0, 0, 0u, 0u, 0u }
        };
        synth_func_t f2 = { 0u, 1u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_rrow, 12u };
        uint8_t *b2 = build_synth_app(strs, 1u, 0u, consts, 4u, &f2, 1u, &len);
        bool r2 = b2 && run_synth_expect_vm_err(b2, len, NP_E_NULL, false, 0u, &d2);
        free(b2);

        napp_insn_t c_eq[7] = {
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u }, { NP_OP_EMIT, 0, 0, 0u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 1u, 0u, 0u }, { NP_OP_CONST, 0, 0, 1u, 0u, 0u },
            { NP_OP_EQ,    0, 0, 0u, 0u, 0u }, { NP_OP_DROP, 0, 0, 0u, 0u, 0u },
            { NP_OP_END,   0, 0, 0u, 0u, 0u }
        };
        synth_func_t f3 = { 0u, 0u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_eq, 7u };
        uint8_t *b3 = build_synth_app(strs, 1u, 0u, consts, 4u, &f3, 1u, &len);
        bool r3 = b3 && run_synth_expect_vm_err(b3, len, NP_E_NULL, false, 0u, &d3);
        free(b3);

        char detail[200];
        snprintf(detail, sizeof(detail), "sel_null=%s read_row_null=%s top_eq_null=%s (0 output)",
                 np_status_name(d1.abi_status), np_status_name(d2.abi_status), np_status_name(d3.abi_status));
        record_result("B1NEG-NULL", "NULL consumption via SELECT / READ_ROW / top-level EQ -> E_NULL",
                      r1 && r2 && r3, detail);
    }

    /* B1NEG-PERM: Unauthorized ENTER, ROW, CONFIGURE, DESTROY via EMIT-attenuated Ref + NOT_FOUND/DUPLICATE */
    {
        /* Sorted strings: "b"(0), "c"(1), "m"(2) */
        synth_str_t strs[3] = { { sb, 1u }, { sc, 1u }, { sm, 1u } };
        uint32_t l_ids[1] = { 1u };
        synth_const_t consts[3] = {
            { NP_TAG_INT,  777ULL, NULL, 0u }, /* 0 */
            { NP_TAG_INT,  1ULL,   NULL, 0u }, /* 1 */
            { NP_TAG_LIST, 0ULL,   l_ids, 1u } /* 2: [1] */
        };
        /* Block FUNC[1] emits outer slot 0 Ref -> attenuated to ACCESS|READ only! */
        napp_insn_t blk[4] = {
            { NP_OP_LOCAL,    0, 0, 0u, 1u, 0u },
            { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_EMIT,     0, 0, 0u, 0u, 0u },
            { NP_OP_END,      0, 0, 0u, 0u, 0u }
        };
        /* Helper root prefix: EMIT 777; slot0=[1]; EXEC_BLOCK 1; SELECT 1 -> attenuated Ref on stack (PC 0..7) */
        napp_insn_t prefix[8] = {
            { NP_OP_CONST,      0, 0, 0u, 0u, 0u }, /* 0 */
            { NP_OP_EMIT,       0, 0, 0u, 0u, 0u }, /* 1 */
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u }, /* 2 */
            { NP_OP_CONST,      0, 0, 2u, 0u, 0u }, /* 3 */
            { NP_OP_BIND,       0, 0, 0u, 0u, 0u }, /* 4 */
            { NP_OP_EXEC_BLOCK, 0, 0, 1u, 0u, 0u }, /* 5 -> capture_site_pc */
            { NP_OP_CONST,      0, 0, 1u, 0u, 0u }, /* 6 */
            { NP_OP_SELECT,     0, 0, 1u, 0u, 0u }  /* 7: attenuated Ref (ACCESS|READ) */
        };
        size_t len = 0; mvp_diag_t d_ent, d_row, d_cfg, d_dst, d_nf, d_dup;

        /* 1. Unauthorized ENTER (HAS_CHILD on attenuated Ref) */
        napp_insn_t c_ent[11]; memcpy(c_ent, prefix, sizeof(prefix));
        c_ent[8]  = (napp_insn_t){ NP_OP_HAS_CHILD, 0, 0, 1u, 0u, 0u };
        c_ent[9]  = (napp_insn_t){ NP_OP_DROP,      0, 0, 0u, 0u, 0u };
        c_ent[10] = (napp_insn_t){ NP_OP_END,       0, 0, 0u, 0u, 0u };
        synth_func_t fs_ent[2] = { { 2u, 1u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_ent, 11u },
                                   { 0u, 0u, 1u, NP_FUNC_BLOCK, 0u, 5u, blk, 4u } };
        uint8_t *b = build_synth_app(strs, 3u, 2u, consts, 3u, fs_ent, 2u, &len);
        bool r_ent = b && run_synth_expect_vm_err(b, len, NP_E_PERMISSION, false, 0u, &d_ent); free(b);

        /* 2. Unauthorized ROW (ROW_TARGET on attenuated Ref) */
        napp_insn_t c_row[12]; memcpy(c_row, prefix, sizeof(prefix));
        c_row[8]  = (napp_insn_t){ NP_OP_CONST,      0, 0, 1u, 0u, 0u };
        c_row[9]  = (napp_insn_t){ NP_OP_ROW_TARGET, 0, 0, 1u, 0u, 0u };
        c_row[10] = (napp_insn_t){ NP_OP_CLEAR_ROW,  0, 0, 0u, 0u, 0u };
        c_row[11] = (napp_insn_t){ NP_OP_END,        0, 0, 0u, 0u, 0u };
        synth_func_t fs_row[2] = { { 2u, 1u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_row, 12u },
                                   { 0u, 0u, 1u, NP_FUNC_BLOCK, 0u, 5u, blk, 4u } };
        b = build_synth_app(strs, 3u, 2u, consts, 3u, fs_row, 2u, &len);
        bool r_row = b && run_synth_expect_vm_err(b, len, NP_E_PERMISSION, false, 0u, &d_row); free(b);

        /* 3. Unauthorized CONFIGURE (READ 8 on attenuated Ref) */
        napp_insn_t c_cfg[11]; memcpy(c_cfg, prefix, sizeof(prefix));
        c_cfg[8]  = (napp_insn_t){ NP_OP_READ, 0, 0, NP_ROLE_CONFIGURE, 0u, 0u };
        c_cfg[9]  = (napp_insn_t){ NP_OP_DROP, 0, 0, 0u, 0u, 0u };
        c_cfg[10] = (napp_insn_t){ NP_OP_END,  0, 0, 0u, 0u, 0u };
        synth_func_t fs_cfg[2] = { { 2u, 1u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_cfg, 11u },
                                   { 0u, 0u, 1u, NP_FUNC_BLOCK, 0u, 5u, blk, 4u } };
        b = build_synth_app(strs, 3u, 2u, consts, 3u, fs_cfg, 2u, &len);
        bool r_cfg = b && run_synth_expect_vm_err(b, len, NP_E_PERMISSION, false, 0u, &d_cfg); free(b);

        /* 4. Unauthorized DESTROY (DESTROY on attenuated Ref) */
        napp_insn_t c_dst[10]; memcpy(c_dst, prefix, sizeof(prefix));
        c_dst[8] = (napp_insn_t){ NP_OP_DESTROY, 0, 0, 0u, 0u, 0u };
        c_dst[9] = (napp_insn_t){ NP_OP_END,     0, 0, 0u, 0u, 0u };
        synth_func_t fs_dst[2] = { { 2u, 1u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_dst, 10u },
                                   { 0u, 0u, 1u, NP_FUNC_BLOCK, 0u, 5u, blk, 4u } };
        b = build_synth_app(strs, 3u, 2u, consts, 3u, fs_dst, 2u, &len);
        bool r_dst = b && run_synth_expect_vm_err(b, len, NP_E_PERMISSION, false, 0u, &d_dst); free(b);

        /* 5. Missing child -> E_NOT_FOUND; 6. Duplicate NEW_CHILD -> E_DUPLICATE */
        napp_insn_t c_nf[8] = {
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u }, { NP_OP_EMIT, 0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL, 0, 0, 0u, 0u, 0u }, { NP_OP_NEW,  0, 0, 0u, NAPP_NONE, 0u },
            { NP_OP_CHILD, 0, 0, 1u, 0u, 0u }, { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_DROP,  0, 0, 0u, 0u, 0u }, { NP_OP_END,  0, 0, 0u, 0u, 0u }
        };
        synth_func_t fn_nf = { 2u, 1u, 1u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_nf, 8u };
        b = build_synth_app(strs, 3u, 2u, consts, 3u, &fn_nf, 1u, &len);
        bool r_nf = b && run_synth_expect_vm_err(b, len, NP_E_NOT_FOUND, false, 0u, &d_nf); free(b);

        napp_insn_t c_dup[10] = {
            { NP_OP_CONST,     0, 0, 0u, 0u, 0u }, { NP_OP_EMIT, 0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL,     0, 0, 0u, 0u, 0u }, { NP_OP_NEW,  0, 0, 0u, NAPP_NONE, 0u },
            { NP_OP_DUP,       0, 0, 0u, 0u, 0u },
            { NP_OP_NEW_CHILD, 0, 0, 1u, 0u, NAPP_NONE }, { NP_OP_DROP, 0, 0, 0u, 0u, 0u },
            { NP_OP_NEW_CHILD, 0, 0, 1u, 0u, NAPP_NONE }, { NP_OP_DROP, 0, 0, 0u, 0u, 0u },
            { NP_OP_END,       0, 0, 0u, 0u, 0u }
        };
        synth_func_t fn_dup = { 2u, 1u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_dup, 10u };
        b = build_synth_app(strs, 3u, 2u, consts, 3u, &fn_dup, 1u, &len);
        bool r_dup = b && run_synth_expect_vm_err(b, len, NP_E_DUPLICATE, false, 0u, &d_dup); free(b);

        char detail[240];
        snprintf(detail, sizeof(detail), "enter=%s row=%s cfg=%s dst=%s nf=%s dup=%s",
                 np_status_name(d_ent.abi_status), np_status_name(d_row.abi_status),
                 np_status_name(d_cfg.abi_status), np_status_name(d_dst.abi_status),
                 np_status_name(d_nf.abi_status), np_status_name(d_dup.abi_status));
        record_result("B1NEG-PERM", "Unauthorized ENTER/ROW/CONFIGURE/DESTROY + NOT_FOUND + DUPLICATE (0 out)",
                      r_ent && r_row && r_cfg && r_dst && r_nf && r_dup, detail);
    }

    /* B1NEG-SELECT: OOB SELECT (0 and >len) + ROW_TARGET bounds re-check after shrink -> E_INDEX at coord originPc */
    {
        synth_str_t strs[1] = { { sm, 1u } };
        uint32_t ids2[2] = { 1u, 2u };
        uint32_t ids1[1] = { 1u };
        synth_const_t consts[6] = {
            { NP_TAG_INT,  777ULL, NULL, 0u }, /* 0 */
            { NP_TAG_INT,  10ULL,  NULL, 0u }, /* 1 */
            { NP_TAG_INT,  20ULL,  NULL, 0u }, /* 2 */
            { NP_TAG_INT,  0ULL,   NULL, 0u }, /* 3: invalid 0 */
            { NP_TAG_INT,  2ULL,   NULL, 0u }, /* 4 */
            { NP_TAG_LIST, 0ULL,   ids2, 2u }  /* 5: [10, 20] */
        };
        /* SELECT index 0 with MARK_SPAN at PC 4 -> E_INDEX at pc=4 */
        napp_insn_t c_oob[8] = {
            { NP_OP_CONST,     0, 0, 0u, 0u, 0u }, /* 0 */
            { NP_OP_EMIT,      0, 0, 0u, 0u, 0u }, /* 1 */
            { NP_OP_CONST,     0, 0, 5u, 0u, 0u }, /* 2 */
            { NP_OP_CONST,     0, 0, 3u, 0u, 0u }, /* 3 */
            { NP_OP_MARK_SPAN, 0, 0, 0u, 0u, 0u }, /* 4: coord originPc */
            { NP_OP_SELECT,    0, 0, 1u, 0u, 0u }, /* 5 */
            { NP_OP_DROP,      0, 0, 0u, 0u, 0u }, /* 6 */
            { NP_OP_END,       0, 0, 0u, 0u, 0u }  /* 7 */
        };
        synth_func_t f_oob = { 0u, 0u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_oob, 8u };
        size_t len = 0; mvp_diag_t d_oob, d_shrink;
        uint8_t *b = build_synth_app(strs, 1u, 0u, consts, 6u, &f_oob, 1u, &len);
        bool r_oob = b && run_synth_expect_vm_err(b, len, NP_E_INDEX, true, 4u, &d_oob); free(b);

        /* ABI §8.2 shrink test: ROW_TARGET(index 2, MARK_SPAN at PC 8), then SET_PAYLOAD [10], then REPLACE -> E_INDEX at pc=8 */
        synth_const_t consts2[7] = {
            { NP_TAG_INT,  777ULL, NULL, 0u }, /* 0 */
            { NP_TAG_INT,  10ULL,  NULL, 0u }, /* 1 */
            { NP_TAG_INT,  20ULL,  NULL, 0u }, /* 2 */
            { NP_TAG_INT,  2ULL,   NULL, 0u }, /* 3 */
            { NP_TAG_LIST, 0ULL,   ids2, 2u }, /* 4: [10, 20] */
            { NP_TAG_LIST, 0ULL,   ids1, 1u }, /* 5: [10] */
            { NP_TAG_INT,  99ULL,  NULL, 0u }  /* 6 */
        };
        napp_insn_t c_shr[17] = {
            { NP_OP_CONST,       0, 0, 0u, 0u, 0u }, /* 0 */
            { NP_OP_EMIT,        0, 0, 0u, 0u, 0u }, /* 1 */
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u }, /* 2 */
            { NP_OP_CONST,       0, 0, 4u, 0u, 0u }, /* 3: [10, 20] */
            { NP_OP_BIND,        0, 0, 0u, 0u, 0u }, /* 4 */
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u }, /* 5 */
            { NP_OP_SLOT_REF,    0, 0, 0u, 0u, 0u }, /* 6 */
            { NP_OP_CONST,       0, 0, 3u, 0u, 0u }, /* 7: index 2 */
            { NP_OP_MARK_SPAN,   0, 0, 0u, 0u, 0u }, /* 8: coord originPc */
            { NP_OP_ROW_TARGET,  0, 0, 1u, 0u, 0u }, /* 9: Lrow on stack */
            /* Shrink owner payload to [10] before REPLACE! */
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u }, /* 10 */
            { NP_OP_SLOT_REF,    0, 0, 0u, 0u, 0u }, /* 11 */
            { NP_OP_CONST,       0, 0, 5u, 0u, 0u }, /* 12: [10] */
            { NP_OP_SET_PAYLOAD, 0, 0, 0u, 0u, 0u }, /* 13 */
            { NP_OP_CONST,       0, 0, 6u, 0u, 0u }, /* 14: 99 */
            { NP_OP_REPLACE,     0, 0, 0u, 0u, 0u }, /* 15: must re-check bounds -> E_INDEX at pc=8 */
            { NP_OP_END,         0, 0, 0u, 0u, 0u }  /* 16 */
        };
        synth_func_t f_shr = { 0u, 1u, 3u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_shr, 17u };
        b = build_synth_app(strs, 1u, 0u, consts2, 7u, &f_shr, 1u, &len);
        bool r_shr = b && run_synth_expect_vm_err(b, len, NP_E_INDEX, true, 8u, &d_shrink); free(b);

        char detail[220];
        snprintf(detail, sizeof(detail), "oob_sel=%s@pc%u shrink_rep=%s@pc%u (0 output)",
                 np_status_name(d_oob.abi_status), d_oob.pc, np_status_name(d_shrink.abi_status), d_shrink.pc);
        record_result("B1NEG-SELECT", "OOB SELECT + ROW_TARGET shrink re-validation -> E_INDEX at coord originPc",
                      r_oob && r_shr, detail);
    }

    /* B1NEG-BORROW: Dangling LOCAL Lvalue after ENV_EXIT + Dangling Lrow borrow after ENV_EXIT */
    {
        synth_str_t strs[1] = { { sm, 1u } };
        uint32_t ids1[1] = { 1u };
        synth_const_t consts[3] = {
            { NP_TAG_INT,  777ULL, NULL, 0u }, /* 0 */
            { NP_TAG_INT,  1ULL,   NULL, 0u }, /* 1 */
            { NP_TAG_LIST, 0ULL,   ids1, 1u }  /* 2: [1] */
        };
        /* 1. LOCAL inside ENV_ENTER, then ENV_EXIT, then NEW -> NP_E_NULL (exited env) */
        napp_insn_t c_loc[8] = {
            { NP_OP_CONST,     0, 0, 0u, 0u, 0u }, { NP_OP_EMIT, 0, 0, 0u, 0u, 0u },
            { NP_OP_ENV_ENTER, 0, 0, 1u, 0u, 0u },
            { NP_OP_LOCAL,     0, 0, 0u, 0u, 0u },
            { NP_OP_ENV_EXIT,  0, 0, 0u, 0u, 0u },
            { NP_OP_NEW,       0, 0, 0u, NAPP_NONE, 0u },
            { NP_OP_DROP,      0, 0, 0u, 0u, 0u },
            { NP_OP_END,       0, 0, 0u, 0u, 0u }
        };
        synth_func_t f_loc = { 0u, 0u, 1u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_loc, 8u };
        size_t len = 0; mvp_diag_t d_loc, d_lrow;
        uint8_t *b = build_synth_app(strs, 1u, 0u, consts, 3u, &f_loc, 1u, &len);
        bool r_loc = b && run_synth_expect_vm_err(b, len, NP_E_NULL, false, 0u, &d_loc); free(b);

        /* 2. ROW_TARGET inside ENV_ENTER, then ENV_EXIT, then READ_ROW -> NP_E_PERMISSION (expired borrow) */
        napp_insn_t c_row[14] = {
            { NP_OP_CONST,      0, 0, 0u, 0u, 0u }, { NP_OP_EMIT, 0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u }, { NP_OP_CONST, 0, 0, 2u, 0u, 0u }, { NP_OP_BIND, 0, 0, 0u, 0u, 0u },
            { NP_OP_ENV_ENTER,  0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL,      0, 0, 0u, 1u, 0u }, { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_CONST,      0, 0, 1u, 0u, 0u }, { NP_OP_ROW_TARGET, 0, 0, 1u, 0u, 0u },
            { NP_OP_ENV_EXIT,   0, 0, 0u, 0u, 0u },
            { NP_OP_READ_ROW,   0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_DROP,       0, 0, 0u, 0u, 0u },
            { NP_OP_END,        0, 0, 0u, 0u, 0u }
        };
        synth_func_t f_row = { 0u, 1u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_row, 14u };
        b = build_synth_app(strs, 1u, 0u, consts, 3u, &f_row, 1u, &len);
        bool r_row = b && run_synth_expect_vm_err(b, len, NP_E_PERMISSION, false, 0u, &d_lrow); free(b);

        char detail[200];
        snprintf(detail, sizeof(detail), "post_exit_local=%s post_exit_lrow=%s (0 output)",
                 np_status_name(d_loc.abi_status), np_status_name(d_lrow.abi_status));
        record_result("B1NEG-BORROW", "Dangling LOCAL & Lrow borrows after ENV_EXIT rejected (0 side effects)",
                      r_loc && r_row, detail);
    }

    /* B1NEG-ROW-ESC: Lrow escape into BIND, LIST, or EMIT blocked pre-execution (E_VERIFY) */
    {
        synth_str_t strs[1] = { { sm, 1u } };
        uint32_t ids1[1] = { 1u };
        synth_const_t consts[3] = {
            { NP_TAG_INT,  1ULL, NULL, 0u },
            { NP_TAG_INT,  10ULL, NULL, 0u },
            { NP_TAG_LIST, 0ULL, ids1, 1u }
        };
        napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
        size_t len = 0; mvp_diag_t d_bind, d_list, d_emit;
        napp_package_t pkg; napp_verified_t ver;

        /* 1. Lrow -> BIND */
        napp_insn_t c_bind[10] = {
            { NP_OP_LOCAL, 0, 0, 0u, 0u, 0u }, { NP_OP_CONST, 0, 0, 2u, 0u, 0u }, { NP_OP_BIND, 0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL, 0, 0, 1u, 0u, 0u },
            { NP_OP_LOCAL, 0, 0, 0u, 0u, 0u }, { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u }, { NP_OP_ROW_TARGET, 0, 0, 1u, 0u, 0u },
            { NP_OP_BIND,  0, 0, 0u, 0u, 0u }, { NP_OP_END, 0, 0, 0u, 0u, 0u }
        };
        synth_func_t f_bind = { 0u, 2u, 3u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_bind, 10u };
        uint8_t *b = build_synth_app(strs, 1u, 0u, consts, 3u, &f_bind, 1u, &len);
        bool r_bind = b && napp_load_bytes(b, len, &pkg, &d_bind) &&
                      !napp_verify_package(&pkg, &vopts, &ver, &d_bind) && d_bind.abi_status == NP_E_VERIFY;
        napp_package_free(&pkg); free(b);

        /* 2. Lrow -> LIST 1 */
        napp_insn_t c_list[10] = {
            { NP_OP_LOCAL, 0, 0, 0u, 0u, 0u }, { NP_OP_CONST, 0, 0, 2u, 0u, 0u }, { NP_OP_BIND, 0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL, 0, 0, 0u, 0u, 0u }, { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u }, { NP_OP_ROW_TARGET, 0, 0, 1u, 0u, 0u },
            { NP_OP_LIST,  0, 0, 1u, 0u, 0u }, { NP_OP_DROP, 0, 0, 0u, 0u, 0u }, { NP_OP_END, 0, 0, 0u, 0u, 0u }
        };
        synth_func_t f_list = { 0u, 1u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_list, 10u };
        b = build_synth_app(strs, 1u, 0u, consts, 3u, &f_list, 1u, &len);
        bool r_list = b && napp_load_bytes(b, len, &pkg, &d_list) &&
                      !napp_verify_package(&pkg, &vopts, &ver, &d_list) && d_list.abi_status == NP_E_VERIFY;
        napp_package_free(&pkg); free(b);

        /* 3. Lrow -> EMIT */
        napp_insn_t c_emit[9] = {
            { NP_OP_LOCAL, 0, 0, 0u, 0u, 0u }, { NP_OP_CONST, 0, 0, 2u, 0u, 0u }, { NP_OP_BIND, 0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL, 0, 0, 0u, 0u, 0u }, { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u }, { NP_OP_ROW_TARGET, 0, 0, 1u, 0u, 0u },
            { NP_OP_EMIT,  0, 0, 0u, 0u, 0u }, { NP_OP_END, 0, 0, 0u, 0u, 0u }
        };
        synth_func_t f_emit = { 0u, 1u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_emit, 9u };
        b = build_synth_app(strs, 1u, 0u, consts, 3u, &f_emit, 1u, &len);
        bool r_emit = b && napp_load_bytes(b, len, &pkg, &d_emit) &&
                      !napp_verify_package(&pkg, &vopts, &ver, &d_emit) && d_emit.abi_status == NP_E_VERIFY;
        napp_package_free(&pkg); free(b);

        char detail[200];
        snprintf(detail, sizeof(detail), "bind=%s list=%s emit=%s (pre-exec)",
                 np_status_name(d_bind.abi_status), np_status_name(d_list.abi_status), np_status_name(d_emit.abi_status));
        record_result("B1NEG-ROW-ESC", "Lrow escape into BIND / LIST / EMIT blocked pre-execution (E_VERIFY)",
                      r_bind && r_list && r_emit, detail);
    }
}

int main(void) {
    printf("NS-RUNTIME-MVP-001 BLOK 1 C11 STANDALONE TEST SUITE\n");
    printf("===================================================\n");
    run_positive_tests();
    run_negative_tests();
    run_sec006_tests();
    run_block1_unit_tests();
    run_block1_negative_tests();
    printf("\nSUMMARY: PASS=%d FAIL=%d BLOCKED=0 NOT_RUN=0 TOTAL=%d\n",
           g_pass, g_fail, g_pass + g_fail);
    return (g_fail == 0) ? 0 : 1;
}
