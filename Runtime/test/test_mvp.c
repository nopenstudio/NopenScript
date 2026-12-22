#define _POSIX_C_SOURCE 200809L

#include "napp_disasm.h"
#include "napp_loader.h"
#include "napp_native.h"
#include "napp_verifier.h"
#include "napp_vm.h"

#include <inttypes.h>
#include <math.h>
#include <pthread.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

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

static bool run_synth_expect_ok_opts(const uint8_t *buf, size_t len,
                                     const napp_vm_opts_t *vmopts,
                                     napp_vm_output_t *out, mvp_diag_t *diag) {
    napp_package_t pkg;
    napp_verified_t ver;
    napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
    memset(&pkg, 0, sizeof(pkg));
    memset(&ver, 0, sizeof(ver));
    memset(out, 0, sizeof(*out));
    memset(diag, 0, sizeof(*diag));
    bool ok = napp_load_bytes(buf, len, &pkg, diag) &&
              napp_verify_package(&pkg, &vopts, &ver, diag) &&
              napp_vm_run(&pkg, &ver, vmopts, out, diag);
    napp_verified_free(&ver);
    napp_package_free(&pkg);
    return ok;
}

static bool run_synth_expect_ok(const uint8_t *buf, size_t len,
                                napp_vm_output_t *out, mvp_diag_t *diag) {
    napp_vm_opts_t vmopts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, NULL, NULL };
    return run_synth_expect_ok_opts(buf, len, &vmopts, out, diag);
}

static bool run_synth_expect_vm_err_opts(const uint8_t *buf, size_t len,
                                         const napp_vm_opts_t *vmopts,
                                         np_status expected_abi, bool check_pc, uint32_t expected_pc,
                                         napp_vm_output_t *opt_out_copy, mvp_diag_t *diag) {
    napp_package_t pkg;
    napp_verified_t ver;
    napp_vm_output_t out;
    napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
    memset(&pkg, 0, sizeof(pkg));
    memset(&ver, 0, sizeof(ver));
    memset(&out, 0, sizeof(out));
    memset(diag, 0, sizeof(*diag));
    bool loaded = napp_load_bytes(buf, len, &pkg, diag);
    bool verified = loaded && napp_verify_package(&pkg, &vopts, &ver, diag);
    bool aborted = verified && !napp_vm_run(&pkg, &ver, vmopts, &out, diag);
    bool ok = aborted &&
              diag->abi_status == expected_abi &&
              (!check_pc || diag->pc == expected_pc) &&
              !out.completed &&
              out.root_outgoing_count == 0u &&
              out.root_incoming_count == 0u &&
              out.callee_count == 0u;
    if (opt_out_copy) {
        *opt_out_copy = out;
        memset(&out, 0, sizeof(out));
    }
    napp_vm_output_free(&out);
    napp_verified_free(&ver);
    napp_package_free(&pkg);
    return ok;
}

static bool run_synth_expect_vm_err(const uint8_t *buf, size_t len,
                                    np_status expected_abi, bool check_pc, uint32_t expected_pc,
                                    mvp_diag_t *diag) {
    napp_vm_opts_t vmopts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, NULL, NULL };
    return run_synth_expect_vm_err_opts(buf, len, &vmopts, expected_abi, check_pc, expected_pc, NULL, diag);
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

static bool load_std_native_reg(napp_native_registry_t *reg,
                                const uint64_t *live_epoch_ptr,
                                mvp_diag_t *diag) {
    napp_native_registry_init(reg);
    uint8_t digest[32];
    char hex[65];
    if (!napp_sha256_file("build/libnopen_std_native.so", digest)) {
        if (diag) {
            memset(diag, 0, sizeof(*diag));
            diag->abi_status = NP_E_LINK;
            snprintf(diag->message, sizeof(diag->message), "Failed to hash build/libnopen_std_native.so");
        }
        return false;
    }
    napp_sha256_hex_format(digest, hex);
    return napp_native_registry_load_so(reg, "demo", "build/libnopen_std_native.so", hex, live_epoch_ptr, diag);
}

/* ---------------- Positive Tests (14 Real CP27 Fixtures) ---------------- */

static void run_positive_tests(void) {
    printf("\n=== POSITIVE TESTS (14 REAL UNMODIFIED CP27 FIXTURES) ===\n");
    napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
    napp_vm_opts_t vmopts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, NULL, NULL };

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

    /* POS-10: 10_block2_unsupported_guard.app (promoted to Block 2 capturing closure positive) -> [5] */
    {
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        bool ok = napp_load_file("fixtures/10_block2_unsupported_guard.app", &pkg, &diag) &&
                  napp_verify_package(&pkg, &vopts, &ver, &diag) &&
                  napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        bool match = ok && out.completed &&
                     out.root_outgoing_count == 0u &&
                     out.root_incoming_count == 1u &&
                     out.root_incoming[0].value.tag == NP_TAG_INT &&
                     out.root_incoming[0].value.bits == 5ULL &&
                     out.callee_count == 1u &&
                     out.callees[0].outgoing_count == 1u &&
                     out.callees[0].outgoing[0].value.bits == 5ULL;
        char detail[256];
        snprintf(detail, sizeof(detail), "root_in=[%" PRId64 "] callee_out=[%" PRId64 "] steps=%" PRIu64,
                 out.root_incoming_count ? (int64_t)out.root_incoming[0].value.bits : -1,
                 (out.callee_count && out.callees[0].outgoing_count) ? (int64_t)out.callees[0].outgoing[0].value.bits : -1,
                 out.steps_executed);
        record_result("POS-10", "10_block2_unsupported_guard.app (promoted capturing closure -> [5])", match, detail);
        napp_vm_output_free(&out); napp_verified_free(&ver); napp_package_free(&pkg);
    }

    /* POS-11: 11_nbl_math.nbl + 11_nbl_caller.app -> .nbl linking + CALL_IMPORT -> [17] */
    {
        napp_package_t lib_pkg, app_pkg; napp_verified_t lib_ver, app_ver;
        napp_linked_t linked; napp_vm_output_t out; mvp_diag_t diag;
        memset(&lib_pkg, 0, sizeof(lib_pkg)); memset(&app_pkg, 0, sizeof(app_pkg));
        memset(&lib_ver, 0, sizeof(lib_ver)); memset(&app_ver, 0, sizeof(app_ver));
        memset(&linked, 0, sizeof(linked)); memset(&out, 0, sizeof(out));
        bool ok = napp_load_file("fixtures/11_nbl_math.nbl", &lib_pkg, &diag) &&
                  lib_pkg.is_library &&
                  napp_verify_package(&lib_pkg, &vopts, &lib_ver, &diag) &&
                  napp_load_file("fixtures/11_nbl_caller.app", &app_pkg, &diag) &&
                  !app_pkg.is_library &&
                  napp_verify_package(&app_pkg, &vopts, &app_ver, &diag);
        const napp_package_t *libs[1] = { &lib_pkg };
        const napp_verified_t *vers[2] = { &app_ver, &lib_ver };
        ok = ok && napp_link_modules(&app_pkg, libs, 1u, &linked, &diag) &&
             napp_vm_run_linked(&linked, vers, &vmopts, &out, &diag);
        bool match = ok && out.completed &&
                     out.root_outgoing_count == 1u &&
                     out.root_outgoing[0].value.tag == NP_TAG_INT &&
                     out.root_outgoing[0].value.bits == 17ULL &&
                     out.root_incoming_count == 1u &&
                     out.root_incoming[0].value.bits == 17ULL &&
                     out.callee_count == 1u &&
                     out.callees[0].mod_idx == 1u &&
                     out.callees[0].func_idx == 0u &&
                     out.callees[0].outgoing_count == 1u &&
                     out.callees[0].outgoing[0].value.bits == 17ULL;
        char detail[256];
        snprintf(detail, sizeof(detail), "root_out=[%" PRId64 "] mod=%u func=%u steps=%" PRIu64,
                 out.root_outgoing_count ? (int64_t)out.root_outgoing[0].value.bits : -1,
                 out.callee_count ? out.callees[0].mod_idx : 99u,
                 out.callee_count ? out.callees[0].func_idx : 99u,
                 out.steps_executed);
        record_result("POS-11", "11_nbl_math.nbl + 11_nbl_caller.app (.nbl link + CALL_IMPORT -> [17])", match, detail);
        napp_vm_output_free(&out); napp_linked_free(&linked);
        napp_verified_free(&app_ver); napp_verified_free(&lib_ver);
        napp_package_free(&app_pkg); napp_package_free(&lib_pkg);
    }

    /* POS-12: 12_gc_stress.app under tight 64 KiB cap -> GC collects repeatedly, [250], 0 leaks */
    {
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out));
        napp_vm_opts_t tight_gc = { NAPP_DEFAULT_MAX_STEPS, 65536u, 256u, NULL, 0u, NULL, NULL };
        bool ok = napp_load_file("fixtures/12_gc_stress.app", &pkg, &diag) &&
                  napp_verify_package(&pkg, &vopts, &ver, &diag) &&
                  napp_vm_run(&pkg, &ver, &tight_gc, &out, &diag);
        bool match = ok && out.completed &&
                     out.root_outgoing_count == 1u &&
                     out.root_outgoing[0].value.tag == NP_TAG_INT &&
                     out.root_outgoing[0].value.bits == 250ULL &&
                     out.gc_collections > 0ULL &&
                     out.gc_bytes_reclaimed > 0ULL &&
                     out.peak_heap_bytes <= 65536u;
        char detail[256];
        snprintf(detail, sizeof(detail), "out=[%" PRId64 "] gc_runs=%" PRIu64 " reclaimed=%" PRIu64 " peak=%zu/65536",
                 out.root_outgoing_count ? (int64_t)out.root_outgoing[0].value.bits : -1,
                 out.gc_collections, out.gc_bytes_reclaimed, out.peak_heap_bytes);
        record_result("POS-12", "12_gc_stress.app (250-iter TEXT/LIST churn under 64 KiB GC cap -> [250])", match, detail);
        napp_vm_output_free(&out); napp_verified_free(&ver); napp_package_free(&pkg);
    }

    /* POS-13: 13_block3_native_guard.app promoted to Block 3 positive via SHA-256 verified .so -> incoming [3] */
    {
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
        napp_native_registry_t reg;
        memset(&ver, 0, sizeof(ver)); memset(&out, 0, sizeof(out)); memset(&diag, 0, sizeof(diag));
        bool loaded = napp_load_file("fixtures/13_block3_native_guard.app", &pkg, &diag);
        bool verified = loaded && napp_verify_package(&pkg, &vopts, &ver, &diag);
        bool reg_ok = verified && load_std_native_reg(&reg, NULL, &diag);
        napp_vm_opts_t nopts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, &reg, NULL };
        bool ran = reg_ok && napp_vm_run(&pkg, &ver, &nopts, &out, &diag);
        bool match = ran && out.completed &&
                     out.root_outgoing_count == 0u &&
                     out.root_incoming_count == 1u &&
                     out.root_incoming[0].value.tag == NP_TAG_INT &&
                     out.root_incoming[0].value.bits == 3ULL &&
                     out.callee_count == 1u &&
                     out.callees[0].outgoing_count == 1u &&
                     out.callees[0].outgoing[0].value.bits == 3ULL;
        char detail[256];
        snprintf(detail, sizeof(detail), "ran=%d incoming=[%" PRId64 "] status=%s",
                 ran ? 1 : 0,
                 out.root_incoming_count ? (int64_t)out.root_incoming[0].value.bits : -1,
                 np_status_name(diag.abi_status));
        record_result("POS-13", "13_block3_native_guard.app (promoted Block 3 native NPM2 demo.f(1,2) -> [3])",
                      match, detail);
        napp_vm_output_free(&out); napp_native_registry_free(&reg);
        napp_verified_free(&ver); if (loaded) napp_package_free(&pkg);
    }

    /* POS-14: 14_e2e_session.app + 11_nbl_math.nbl + build/libnopen_std_native.so -> [42, 402, "LOG:oturum_42"] */
    {
        napp_package_t lib_pkg, app_pkg; napp_verified_t lib_ver, app_ver;
        napp_linked_t linked; napp_vm_output_t out; mvp_diag_t diag;
        napp_native_registry_t reg;
        memset(&lib_pkg, 0, sizeof(lib_pkg)); memset(&app_pkg, 0, sizeof(app_pkg));
        memset(&lib_ver, 0, sizeof(lib_ver)); memset(&app_ver, 0, sizeof(app_ver));
        memset(&linked, 0, sizeof(linked)); memset(&out, 0, sizeof(out)); memset(&diag, 0, sizeof(diag));
        bool ok = napp_load_file("fixtures/11_nbl_math.nbl", &lib_pkg, &diag) &&
                  napp_verify_package(&lib_pkg, &vopts, &lib_ver, &diag) &&
                  napp_load_file("fixtures/14_e2e_session.app", &app_pkg, &diag) &&
                  napp_verify_package(&app_pkg, &vopts, &app_ver, &diag);
        const napp_package_t *libs[1] = { &lib_pkg };
        const napp_verified_t *vers[2] = { &app_ver, &lib_ver };
        ok = ok && napp_link_modules(&app_pkg, libs, 1u, &linked, &diag) &&
             load_std_native_reg(&reg, NULL, &diag);
        napp_vm_opts_t e2e_opts = { 100000ULL, 1048576u, 256u, NULL, 0u, &reg, NULL };
        ok = ok && napp_vm_run_linked(&linked, vers, &e2e_opts, &out, &diag);
        bool match = ok && out.completed &&
                     out.root_outgoing_count == 3u &&
                     out.root_outgoing[0].value.tag == NP_TAG_INT && out.root_outgoing[0].value.bits == 42ULL &&
                     out.root_outgoing[1].value.tag == NP_TAG_INT && out.root_outgoing[1].value.bits == 402ULL &&
                     out.root_outgoing[2].value.tag == NP_TAG_TEXT &&
                     out.root_outgoing[2].text_len == 13u &&
                     memcmp(out.root_outgoing[2].text_bytes, "LOG:oturum_42", 13u) == 0;
        char detail[256];
        snprintf(detail, sizeof(detail), "ok=%d out_cnt=%u [0]=%" PRId64 " [1]=%" PRId64 " [2]=%.*s",
                 ok ? 1 : 0, out.root_outgoing_count,
                 out.root_outgoing_count > 0u ? (int64_t)out.root_outgoing[0].value.bits : -1,
                 out.root_outgoing_count > 1u ? (int64_t)out.root_outgoing[1].value.bits : -1,
                 (int)(out.root_outgoing_count > 2u ? out.root_outgoing[2].text_len : 0u),
                 (out.root_outgoing_count > 2u && out.root_outgoing[2].text_bytes)
                     ? (const char *)out.root_outgoing[2].text_bytes : "");
        record_result("POS-14", "14_e2e_session.app (.nbl + C native libnopen_std_native.so -> [42, 402, LOG:oturum_42])",
                      match, detail);
        napp_vm_output_free(&out); napp_native_registry_free(&reg);
        napp_linked_free(&linked); napp_verified_free(&app_ver); napp_verified_free(&lib_ver);
        napp_package_free(&app_pkg); napp_package_free(&lib_pkg);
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

    /* NEG-6 (Block 2: unknown opcode, rebound CALL_REF runtime E_NOT_CALLABLE, HOST_REF Block 3 guard, prov_cell_join escape) */
    {
        napp_package_t pkg; napp_verified_t ver_abi, ver_mvp;
        mvp_diag_t d_unk, d_mut, d_hr, d_join;
        napp_verify_opts_t abi_only = { NAPP_DEFAULT_VERIFY_BUDGET, false };

        uint8_t *m1 = (uint8_t *)malloc(len01);
        memcpy(m1, raw01, len01); m1[sec_offset(raw01, NAPP_SEC_CODE)] = 0xFEu;
        bool r_unk = !napp_load_bytes(m1, len01, &pkg, &d_unk) && d_unk.abi_status == NP_E_FORMAT;
        free(m1);

        /* Rebound slot 0 to INT -> Pass 2 must NOT falsely prove CALL_REF (pc 16), VM rejects E_NOT_CALLABLE */
        napp_insn_t bind_insns[3] = {
            { NP_OP_LOCAL, 0, 0, 0u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u },
            { NP_OP_BIND,  0, 0, 0u, 0u, 0u }
        };
        size_t mlen = 0;
        uint8_t *m_mut = splice_03_negative_input(raw03, len03, 0u, 7u, bind_insns, 3u, &mlen);
        bool l_mut = m_mut && napp_load_bytes(m_mut, mlen, &pkg, &d_mut);
        bool ver_mut_ok = l_mut && napp_verify_package(&pkg, &vopts, &ver_mvp, &d_mut);
        bool r_mut = ver_mut_ok && ver_mvp.proven_call_targets[16] == NAPP_NONE;
        if (ver_mut_ok) {
            napp_vm_output_t out_m; napp_vm_opts_t vm_m = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, NULL, NULL };
            r_mut = r_mut && !napp_vm_run(&pkg, &ver_mvp, &vm_m, &out_m, &d_mut) &&
                    d_mut.abi_status == NP_E_NOT_CALLABLE && out_m.root_outgoing_count == 0u;
            napp_vm_output_free(&out_m);
            napp_verified_free(&ver_mvp);
        }
        if (l_mut) napp_package_free(&pkg);
        free(m_mut);

        /* Block 3 HOST_REF (0x0B) guard: Pass 1 ABI OK, Pass 2 pre-exec E_UNSUPPORTED_MVP */
        static const uint8_t s_hr0[] = "fs", s_hr1[] = "m";
        synth_str_t hr_strs[2] = { { s_hr0, 2u }, { s_hr1, 1u } };
        napp_insn_t hr_code[3] = {
            { NP_OP_HOST_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_DROP,     0, 0, 0u, 0u, 0u },
            { NP_OP_END,      0, 0, 0u, 0u, 0u }
        };
        synth_func_t hr_fn = { 1u, 0u, 1u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, hr_code, 3u };
        size_t hr_base_len = 0;
        uint8_t *m_hr_base = build_synth_app(hr_strs, 2u, 1u, NULL, 0u, &hr_fn, 1u, &hr_base_len);
        /* Append 1 canonical POLICY_REQUEST (16 B) so HOST_REF 0 passes ABI Pass 1 */
        size_t hr_len = hr_base_len ? (((hr_base_len + 7u) & ~(size_t)7u) + 16u) : 0u;
        uint8_t *m_hr = hr_len ? (uint8_t *)calloc(1u, hr_len) : NULL;
        if (m_hr) {
            uint64_t poff_hr = (uint64_t)((hr_base_len + 7u) & ~(size_t)7u);
            memcpy(m_hr, m_hr_base, hr_base_len);
            put_u64_le(m_hr + 16u, (uint64_t)hr_len);
            uint32_t d13 = 48u + (NAPP_SEC_POLICY_REQUEST - 1u) * 32u;
            put_u32_le(m_hr + d13 + 4u, 1u);
            put_u64_le(m_hr + d13 + 8u, poff_hr);
            put_u64_le(m_hr + d13 + 16u, 16ULL);
            put_u32_le(m_hr + poff_hr + 0u, 0u);              /* host_root = "fs" */
            put_u32_le(m_hr + poff_hr + 4u, 1u);              /* path = "m" */
            put_u32_le(m_hr + poff_hr + 8u, NP_ROLE_READ);    /* requested_mask */
            put_u32_le(m_hr + poff_hr + 12u, 0u);             /* nominal_type_idx = TYPE[0] */
        }
        free(m_hr_base);
        bool l_hr = m_hr && napp_load_bytes(m_hr, hr_len, &pkg, &d_hr);
        bool abi_hr = l_hr && napp_verify_package(&pkg, &abi_only, &ver_abi, &d_hr);
        if (abi_hr) napp_verified_free(&ver_abi);
        bool ver_hr = abi_hr && napp_verify_package(&pkg, &vopts, &ver_mvp, &d_hr);
        napp_vm_output_t out_hr; memset(&out_hr, 0, sizeof(out_hr));
        napp_vm_opts_t vm_hr = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, NULL, NULL };
        bool r_hr = ver_hr && !napp_vm_run(&pkg, &ver_mvp, &vm_hr, &out_hr, &d_hr) &&
                    d_hr.abi_status == NP_E_PERMISSION && out_hr.steps_executed == 0ULL &&
                    out_hr.root_outgoing_count == 0u;
        napp_vm_output_free(&out_hr);
        if (ver_hr) napp_verified_free(&ver_mvp);
        if (l_hr) napp_package_free(&pkg);
        free(m_hr);

        /* prov_cell_join branch-join escape: slot 0 escaped across join -> proven_call_targets[21] == NAPP_NONE */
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
        bool ver_join_ok = l_join && napp_verify_package(&pkg, &vopts, &ver_mvp, &d_join);
        bool r_join = ver_join_ok && ver_mvp.proven_call_targets[21] == NAPP_NONE;
        if (ver_join_ok) napp_verified_free(&ver_mvp);
        if (l_join) napp_package_free(&pkg);
        free(m_join);

        char detail[260];
        snprintf(detail, sizeof(detail), "unk=%s mut=%s host_ref_deny=%s join_unproven=%s",
                 np_status_name(d_unk.abi_status), np_status_name(d_mut.abi_status),
                 np_status_name(d_hr.abi_status), r_join ? "NONE(sound)" : "FAIL");
        record_result("NEG-6", "Unknown opcode + rebound CALL_REF + HOST_REF default-DENY + join escape",
                      r_unk && r_mut && r_hr && r_join, detail);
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
        napp_vm_opts_t vm_opts = { 2000ULL, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, NULL, NULL };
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
        napp_vm_opts_t vm_opts = { 100000ULL, 65536u, 32u, NULL, 0u, NULL, NULL };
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
    napp_vm_opts_t vmopts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, NULL, NULL };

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

/* ---------------- Extended Synthetic ABI 1.1 .app/.nbl Builder (Block 2) ---------------- */

typedef struct {
    uint32_t kind;
    uint32_t name_str;
    uint32_t owner_str;
} synth_type_t;

typedef struct {
    uint32_t type_idx;
    uint32_t required_roles;
    uint32_t mode;
} synth_param_t;

typedef struct {
    uint32_t first_param;
    uint32_t explicit_count;
    uint32_t receiver_param;
    uint32_t destination_param;
    uint32_t result_type;
    uint32_t convention;
} synth_sig_t;

typedef struct {
    uint32_t           name_str;
    uint32_t           sig_idx;
    uint32_t           local_count;
    uint32_t           max_stack;
    uint32_t           flags;
    uint32_t           lexical_parent_func;
    uint32_t           capture_site_pc;
    const napp_insn_t *code;
    uint32_t           code_count;
} synth_func_ex_t;

typedef struct {
    uint32_t provider_kind;
    uint32_t provider_name_str;
    uint32_t symbol_str;
    uint32_t sig_idx;
} synth_import_t;

typedef struct {
    uint32_t symbol_str;
    uint32_t func_idx;
} synth_export_t;

typedef struct {
    uint32_t name_str;
    uint32_t type_idx;
    uint32_t initial_const;
} synth_global_t;

typedef struct {
    uint32_t host_root_str;
    uint32_t path_str;
    uint32_t requested_mask;
    uint32_t nominal_type_idx;
} synth_policy_t;

typedef struct {
    bool                  is_library;
    uint32_t              entry_func;
    uint32_t              mod_str_idx;
    const synth_str_t    *strs;        uint32_t str_count;
    const synth_type_t   *types;       uint32_t type_count;
    const synth_const_t  *consts;      uint32_t const_count;
    const synth_param_t  *params;      uint32_t param_count;
    const synth_sig_t    *sigs;        uint32_t sig_count;
    const synth_func_ex_t *funcs;      uint32_t func_count;
    const synth_import_t *imports;     uint32_t import_count;
    const synth_export_t *exports;     uint32_t export_count;
    const synth_global_t *globals;     uint32_t global_count;
    const synth_policy_t *policies;    uint32_t policy_count;
} synth_pkg_spec_t;

static uint8_t *build_synth_pkg_ex(const synth_pkg_spec_t *sp, size_t *out_len) {
    uint64_t str_len = 0ULL;
    for (uint32_t i = 0; i < sp->str_count; i++) str_len += 4ULL + sp->strs[i].len;

    uint64_t const_len = 0ULL;
    for (uint32_t i = 0; i < sp->const_count; i++) {
        uint32_t blen = 0u;
        uint8_t tag = sp->consts[i].tag;
        if (tag == NP_TAG_NULL) blen = 0u;
        else if (tag == NP_TAG_INT || tag == NP_TAG_DEC) blen = 8u;
        else if (tag == NP_TAG_BYTE) blen = 1u;
        else if (tag == NP_TAG_CHAR || tag == NP_TAG_TEXT) blen = 4u;
        else if (tag == NP_TAG_LIST) blen = 4u + 4u * sp->consts[i].list_len;
        const_len += 8ULL + blen;
    }

    uint32_t total_code = 0u;
    for (uint32_t i = 0; i < sp->func_count; i++) total_code += sp->funcs[i].code_count;

    uint64_t off[14], len[14];
    uint32_t cnt[14], strd[14];
    memset(off, 0, sizeof(off)); memset(len, 0, sizeof(len));
    memset(cnt, 0, sizeof(cnt)); memset(strd, 0, sizeof(strd));

    cnt[1]  = sp->str_count;    len[1]  = str_len;                               strd[1]  = 0u;
    cnt[2]  = sp->type_count;   len[2]  = (uint64_t)sp->type_count * 16ULL;      strd[2]  = 16u;
    cnt[3]  = sp->const_count;  len[3]  = const_len;                             strd[3]  = 0u;
    cnt[4]  = sp->param_count;  len[4]  = (uint64_t)sp->param_count * 16ULL;     strd[4]  = 16u;
    cnt[5]  = sp->sig_count;    len[5]  = (uint64_t)sp->sig_count * 24ULL;       strd[5]  = 24u;
    cnt[6]  = sp->func_count;   len[6]  = (uint64_t)sp->func_count * 40ULL;      strd[6]  = 40u;
    cnt[7]  = total_code;       len[7]  = (uint64_t)total_code * 16ULL;          strd[7]  = 16u;
    cnt[8]  = 1u;               len[8]  = 8ULL;                                  strd[8]  = 8u;
    cnt[9]  = total_code;       len[9]  = (uint64_t)total_code * 32ULL;          strd[9]  = 32u;
    cnt[10] = sp->import_count; len[10] = (uint64_t)sp->import_count * 24ULL;    strd[10] = 24u;
    cnt[11] = sp->export_count; len[11] = (uint64_t)sp->export_count * 8ULL;     strd[11] = 8u;
    cnt[12] = sp->global_count; len[12] = (uint64_t)sp->global_count * 12ULL;    strd[12] = 12u;
    cnt[13] = sp->policy_count; len[13] = (uint64_t)sp->policy_count * 16ULL;    strd[13] = 16u;

    uint64_t cursor = NAPP_FIRST_SECTION_OFFSET;
    for (uint32_t s = 1; s <= 13; s++) {
        off[s] = cursor;
        cursor += len[s];
        if (s < 13) cursor = (cursor + 7ULL) & ~7ULL;
    }
    uint64_t eof = cursor;
    uint8_t *buf = (uint8_t *)calloc(1u, (size_t)eof);
    if (!buf) return NULL;

    if (sp->is_library) { buf[0] = 'N'; buf[1] = 'N'; buf[2] = 'B'; buf[3] = 'L'; }
    else                { buf[0] = 'N'; buf[1] = 'A'; buf[2] = 'P'; buf[3] = 'P'; }
    put_u16_le(buf + 4, 1u);
    put_u16_le(buf + 6, 1u);
    put_u32_le(buf + 8, 48u);
    put_u32_le(buf + 12, 13u);
    put_u64_le(buf + 16, eof);
    put_u32_le(buf + 24, sp->is_library ? NAPP_NONE : sp->entry_func);
    put_u32_le(buf + 28, sp->mod_str_idx);
    put_u64_le(buf + 32, 48ULL);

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

    uint8_t *p = buf + off[1];
    for (uint32_t i = 0; i < sp->str_count; i++) {
        put_u32_le(p, sp->strs[i].len); p += 4;
        if (sp->strs[i].len > 0u) { memcpy(p, sp->strs[i].bytes, sp->strs[i].len); p += sp->strs[i].len; }
    }

    p = buf + off[2];
    for (uint32_t i = 0; i < sp->type_count; i++) {
        put_u32_le(p + 0, sp->types[i].kind);
        put_u32_le(p + 4, sp->types[i].name_str);
        put_u32_le(p + 8, sp->types[i].owner_str);
        put_u32_le(p + 12, 0u);
        p += 16;
    }

    p = buf + off[3];
    for (uint32_t i = 0; i < sp->const_count; i++) {
        uint8_t tag = sp->consts[i].tag;
        p[0] = tag; p[1] = 0u; put_u16_le(p + 2, 0u);
        if (tag == NP_TAG_NULL) { put_u32_le(p + 4, 0u); p += 8; }
        else if (tag == NP_TAG_INT || tag == NP_TAG_DEC) {
            put_u32_le(p + 4, 8u); put_u64_le(p + 8, sp->consts[i].bits); p += 16;
        } else if (tag == NP_TAG_BYTE) {
            put_u32_le(p + 4, 1u); p[8] = (uint8_t)(sp->consts[i].bits & 0xFFu); p += 9;
        } else if (tag == NP_TAG_CHAR || tag == NP_TAG_TEXT) {
            put_u32_le(p + 4, 4u); put_u32_le(p + 8, (uint32_t)sp->consts[i].bits); p += 12;
        } else if (tag == NP_TAG_LIST) {
            uint32_t bl = 4u + 4u * sp->consts[i].list_len;
            put_u32_le(p + 4, bl); put_u32_le(p + 8, sp->consts[i].list_len);
            for (uint32_t k = 0; k < sp->consts[i].list_len; k++) put_u32_le(p + 12 + k * 4u, sp->consts[i].list_ids[k]);
            p += 8 + bl;
        }
    }

    p = buf + off[4];
    for (uint32_t i = 0; i < sp->param_count; i++) {
        put_u32_le(p + 0, sp->params[i].type_idx);
        put_u32_le(p + 4, sp->params[i].required_roles);
        put_u32_le(p + 8, sp->params[i].mode);
        put_u32_le(p + 12, 0u);
        p += 16;
    }

    p = buf + off[5];
    for (uint32_t i = 0; i < sp->sig_count; i++) {
        put_u32_le(p + 0, sp->sigs[i].first_param);
        put_u32_le(p + 4, sp->sigs[i].explicit_count);
        put_u32_le(p + 8, sp->sigs[i].destination_param);
        put_u32_le(p + 12, sp->sigs[i].receiver_param);
        put_u32_le(p + 16, sp->sigs[i].result_type);
        put_u32_le(p + 20, sp->sigs[i].convention);
        p += 24;
    }

    uint32_t cs = 0u;
    p = buf + off[6];
    uint8_t *cp = buf + off[7];
    for (uint32_t i = 0; i < sp->func_count; i++) {
        const synth_func_ex_t *f = &sp->funcs[i];
        put_u32_le(p + 0, f->name_str);
        put_u32_le(p + 4, f->sig_idx);
        put_u32_le(p + 8, cs);
        put_u32_le(p + 12, f->code_count);
        put_u32_le(p + 16, f->local_count);
        put_u32_le(p + 20, f->max_stack);
        put_u32_le(p + 24, f->flags);
        put_u32_le(p + 28, f->lexical_parent_func);
        put_u32_le(p + 32, f->capture_site_pc);
        put_u32_le(p + 36, 0u);
        p += 40;
        for (uint32_t k = 0; k < f->code_count; k++) {
            cp[0] = f->code[k].op; cp[1] = f->code[k].flags; put_u16_le(cp + 2, 0u);
            put_u32_le(cp + 4, f->code[k].x);
            put_u32_le(cp + 8, f->code[k].y);
            put_u32_le(cp + 12, f->code[k].z);
            cp += 16;
        }
        cs += f->code_count;
    }

    p = buf + off[8];
    put_u32_le(p + 0, sp->mod_str_idx);
    put_u32_le(p + 4, 1u);

    p = buf + off[9];
    for (uint32_t pc = 0; pc < total_code; pc++) {
        put_u32_le(p + 0, pc); put_u32_le(p + 4, 0u);
        put_u32_le(p + 8, 0u); put_u32_le(p + 12, 1u);
        put_u32_le(p + 16, 1u); put_u32_le(p + 20, 1u);
        put_u32_le(p + 24, 1u); put_u32_le(p + 28, 2u);
        p += 32;
    }

    p = buf + off[10];
    for (uint32_t i = 0; i < sp->import_count; i++) {
        put_u32_le(p + 0, sp->imports[i].provider_kind);
        put_u32_le(p + 4, sp->imports[i].provider_name_str);
        put_u32_le(p + 8, sp->imports[i].symbol_str);
        put_u32_le(p + 12, sp->imports[i].sig_idx);
        put_u32_le(p + 16, 0u);
        put_u32_le(p + 20, 0u);
        p += 24;
    }

    p = buf + off[11];
    for (uint32_t i = 0; i < sp->export_count; i++) {
        put_u32_le(p + 0, sp->exports[i].symbol_str);
        put_u32_le(p + 4, sp->exports[i].func_idx);
        p += 8;
    }

    p = buf + off[12];
    for (uint32_t i = 0; i < sp->global_count; i++) {
        put_u32_le(p + 0, sp->globals[i].name_str);
        put_u32_le(p + 4, sp->globals[i].type_idx);
        put_u32_le(p + 8, sp->globals[i].initial_const);
        p += 12;
    }

    p = buf + off[13];
    for (uint32_t i = 0; i < sp->policy_count; i++) {
        put_u32_le(p + 0, sp->policies[i].host_root_str);
        put_u32_le(p + 4, sp->policies[i].path_str);
        put_u32_le(p + 8, sp->policies[i].requested_mask);
        put_u32_le(p + 12, sp->policies[i].nominal_type_idx);
        p += 16;
    }

    *out_len = (size_t)eof;
    return buf;
}

/* ---------------- Block 2 Targeted Synthetic Unit Tests ---------------- */

static void run_block2_unit_tests(void) {
    printf("\n=== BLOCK 2 TARGETED SYNTHETIC UNIT TESTS (CP27-UNEMITTED & ABI 1.1) ===\n");

    /* BLK2-CLOS-STC: Capturing closure mutation + CALL_STATIC + GLOBAL section/opcode */
    {
        static const uint8_t s0[] = "f", s1[] = "g0", s2[] = "g1", s3[] = "m", s4[] = "s";
        synth_str_t strs[5] = { { s0, 1u }, { s1, 2u }, { s2, 2u }, { s3, 1u }, { s4, 1u } };
        synth_type_t types[3] = {
            { NP_TAG_INT,    NAPP_NONE, NAPP_NONE },
            { NP_TAG_LIST,   NAPP_NONE, NAPP_NONE },
            { NP_TAG_RESULT, NAPP_NONE, NAPP_NONE }
        };
        synth_const_t consts[5] = {
            { NP_TAG_INT, 10ULL,  NULL, 0u }, /* 0 */
            { NP_TAG_INT, 5ULL,   NULL, 0u }, /* 1 */
            { NP_TAG_INT, 100ULL, NULL, 0u }, /* 2 */
            { NP_TAG_INT, 7ULL,   NULL, 0u }, /* 3 */
            { NP_TAG_INT, 1ULL,   NULL, 0u }  /* 4 */
        };
        synth_param_t params[1] = { { 0u, NP_ROLE_READ, NP_MODE_VALUE } };
        synth_sig_t sigs[2] = {
            { 0u, 0u, NAPP_NONE, NAPP_NONE, 2u, NP_CONV_ORDINARY },
            { 0u, 1u, NAPP_NONE, NAPP_NONE, 2u, NP_CONV_ORDINARY }
        };
        synth_global_t globals[2] = {
            { 1u, 0u, 2u        }, /* g0 = 100 */
            { 2u, 0u, NAPP_NONE }  /* g1 uninit */
        };
        napp_insn_t c_root[32] = {
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u }, /* 0 */
            { NP_OP_CONST,       0, 0, 0u, 0u, 0u }, /* 1: 10 */
            { NP_OP_BIND,        0, 0, 0u, 0u, 0u }, /* 2: slot0 = 10 */
            { NP_OP_LOCAL,       0, 0, 1u, 0u, 0u }, /* 3 */
            { NP_OP_NEW,         0, 0, 1u, 1u, 0u }, /* 4: closure FUNC[1] capPc=4 */
            { NP_OP_DROP,        0, 0, 0u, 0u, 0u }, /* 5 */
            { NP_OP_LOCAL,       0, 0, 2u, 0u, 0u }, /* 6 */
            { NP_OP_NEW,         0, 0, 1u, 2u, 0u }, /* 7: capture-free FUNC[2] */
            { NP_OP_DROP,        0, 0, 0u, 0u, 0u }, /* 8 */
            { NP_OP_LOCAL,       0, 0, 1u, 0u, 0u }, /* 9 */
            { NP_OP_SLOT_REF,    0, 0, 0u, 0u, 0u }, /* 10 */
            { NP_OP_CALL_REF,    0, 0, 0u, 0u, 0u }, /* 11 -> [15] */
            { NP_OP_CONST,       0, 0, 4u, 0u, 0u }, /* 12: 1 */
            { NP_OP_SELECT,      0, 0, 1u, 0u, 0u }, /* 13: 15 */
            { NP_OP_EMIT,        0, 0, 0u, 0u, 0u }, /* 14: emit 15 */
            { NP_OP_LOCAL,       0, 0, 2u, 0u, 0u }, /* 15 */
            { NP_OP_SLOT_REF,    0, 0, 0u, 0u, 0u }, /* 16: live callable Ref for FUNC[2] */
            { NP_OP_CONST,       0, 0, 3u, 0u, 0u }, /* 17: 7 */
            { NP_OP_MAKE_ARG,    0, 0, NP_ROLE_READ, 0u, 0u }, /* 18 */
            { NP_OP_CALL_STATIC, 0, 0, 2u, 1u, 0u }, /* 19: CALL_STATIC FUNC[2] SIG[1] -> [107] */
            { NP_OP_CONST,       0, 0, 4u, 0u, 0u }, /* 20: 1 */
            { NP_OP_SELECT,      0, 0, 1u, 0u, 0u }, /* 21: 107 */
            { NP_OP_EMIT,        0, 0, 0u, 0u, 0u }, /* 22: emit 107 */
            { NP_OP_GLOBAL,      0, 0, 1u, 0u, 0u }, /* 23 */
            { NP_OP_SLOT_REF,    0, 0, 0u, 0u, 0u }, /* 24 */
            { NP_OP_READ,        0, 0, NP_ROLE_READ, 0u, 0u }, /* 25: g1 == 107 */
            { NP_OP_EMIT,        0, 0, 0u, 0u, 0u }, /* 26 */
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u }, /* 27 */
            { NP_OP_SLOT_REF,    0, 0, 0u, 0u, 0u }, /* 28 */
            { NP_OP_READ,        0, 0, NP_ROLE_READ, 0u, 0u }, /* 29: mutated outer slot0 == 15 */
            { NP_OP_EMIT,        0, 0, 0u, 0u, 0u }, /* 30 */
            { NP_OP_END,         0, 0, 0u, 0u, 0u }  /* 31 */
        };
        napp_insn_t c_clos[12] = {
            { NP_OP_LOCAL,    0, 0, 0u, 1u, 0u },
            { NP_OP_LOCAL,    0, 0, 0u, 1u, 0u },
            { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_READ,     0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_CONST,    0, 0, 1u, 0u, 0u },
            { NP_OP_ADD,      0, 0, 0u, 0u, 0u },
            { NP_OP_BIND,     0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL,    0, 0, 0u, 1u, 0u },
            { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_READ,     0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_EMIT,     0, 0, 0u, 0u, 0u },
            { NP_OP_END,      0, 0, 0u, 0u, 0u }
        };
        napp_insn_t c_stc[12] = {
            { NP_OP_GLOBAL,   0, 0, 1u, 0u, 0u },
            { NP_OP_GLOBAL,   0, 0, 0u, 0u, 0u },
            { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_READ,     0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_PARAM,    0, 0, 1u, NP_ROLE_READ, 0u },
            { NP_OP_ADD,      0, 0, 0u, 0u, 0u },
            { NP_OP_BIND,     0, 0, 0u, 0u, 0u },
            { NP_OP_GLOBAL,   0, 0, 1u, 0u, 0u },
            { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_READ,     0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_EMIT,     0, 0, 0u, 0u, 0u },
            { NP_OP_END,      0, 0, 0u, 0u, 0u }
        };
        synth_func_ex_t funcs[3] = {
            { 3u, 0u, 3u, 2u, NP_FUNC_ROOT,     NAPP_NONE, NAPP_NONE, c_root, 32u },
            { 0u, 0u, 0u, 3u, NP_FUNC_CALLABLE, 0u,        4u,        c_clos, 12u },
            { 4u, 1u, 0u, 3u, NP_FUNC_CALLABLE, NAPP_NONE, NAPP_NONE, c_stc,  12u }
        };
        synth_pkg_spec_t sp = {
            false, 0u, 3u, strs, 5u, types, 3u, consts, 5u, params, 1u, sigs, 2u,
            funcs, 3u, NULL, 0u, NULL, 0u, globals, 2u, NULL, 0u
        };
        size_t len = 0; uint8_t *buf = build_synth_pkg_ex(&sp, &len);
        napp_vm_output_t out; mvp_diag_t diag;
        bool ok = buf && run_synth_expect_ok(buf, len, &out, &diag);
        bool match = ok && out.root_outgoing_count == 4u &&
                     out.root_outgoing[0].value.bits == 15ULL &&
                     out.root_outgoing[1].value.bits == 107ULL &&
                     out.root_outgoing[2].value.bits == 107ULL &&
                     out.root_outgoing[3].value.bits == 15ULL;
        char detail[512];
        snprintf(detail, sizeof(detail), "ok=%s out=[%" PRId64 ",%" PRId64 ",%" PRId64 ",%" PRId64 "] err=%s",
                 ok ? "true" : "false",
                 out.root_outgoing_count > 0 ? (int64_t)out.root_outgoing[0].value.bits : -1,
                 out.root_outgoing_count > 1 ? (int64_t)out.root_outgoing[1].value.bits : -1,
                 out.root_outgoing_count > 2 ? (int64_t)out.root_outgoing[2].value.bits : -1,
                 out.root_outgoing_count > 3 ? (int64_t)out.root_outgoing[3].value.bits : -1,
                 diag.message);
        record_result("BLK2-CLOS-STC", "Capturing closure mutation + CALL_STATIC + GLOBAL init/read/bind", match, detail);
        napp_vm_output_free(&out); free(buf);
    }

    /* BLK2-INNER-PARAM: PREP_INNER + CALL_INNER + SELF + DESTINATION + PARAM_REF + PARAM_ROW + MAKE_ROW_ARG */
    {
        static const uint8_t s0[] = "Box", s1[] = "c", s2[] = "m";
        synth_str_t strs[3] = { { s0, 3u }, { s1, 1u }, { s2, 1u } };
        synth_type_t types[5] = {
            { NP_TAG_INT,    NAPP_NONE, NAPP_NONE }, /* 0 */
            { NP_TAG_KOMUT,  NAPP_NONE, NAPP_NONE }, /* 1 */
            { NP_TAG_LIST,   NAPP_NONE, NAPP_NONE }, /* 2 */
            { NP_TAG_RESULT, NAPP_NONE, NAPP_NONE }, /* 3 */
            { 9u,            0u,        2u        }  /* 4: Nominal("m", "Box") */
        };
        uint32_t l_o[2] = { 0u, 1u }; /* [10, 20] */
        uint32_t l_d[1] = { 2u };     /* [1] */
        synth_const_t consts[9] = {
            { NP_TAG_INT,  10ULL, NULL, 0u }, /* 0 */
            { NP_TAG_INT,  20ULL, NULL, 0u }, /* 1 */
            { NP_TAG_INT,  1ULL,  NULL, 0u }, /* 2 */
            { NP_TAG_INT,  2ULL,  NULL, 0u }, /* 3 */
            { NP_TAG_INT,  5ULL,  NULL, 0u }, /* 4 */
            { NP_TAG_INT,  55ULL, NULL, 0u }, /* 5 */
            { NP_TAG_INT,  99ULL, NULL, 0u }, /* 6 */
            { NP_TAG_LIST, 0ULL,  l_o,  2u }, /* 7: [10, 20] */
            { NP_TAG_LIST, 0ULL,  l_d,  1u }  /* 8: [1] */
        };
        synth_param_t params[4] = {
            { 4u, NP_ROLE_ACCESS | NP_ROLE_READ,                         NP_MODE_REF }, /* 0: recv SELF (Box) */
            { 4u, NP_ROLE_ACCESS | NP_ROLE_TRANSFER | NP_ROLE_CONFIGURE, NP_MODE_REF }, /* 1: dest DESTINATION (Box) */
            { 4u, NP_ROLE_ACCESS | NP_ROLE_READ,                         NP_MODE_REF }, /* 2: explicit 1 PARAM_REF (Box) */
            { 0u, NP_ROLE_ROW | NP_ROLE_CONFIGURE,                       NP_MODE_ROW }  /* 3: explicit 2 PARAM_ROW (INT) */
        };
        synth_sig_t sigs[2] = {
            { 0u, 0u, NAPP_NONE, NAPP_NONE, 3u, NP_CONV_ORDINARY },
            { 2u, 2u, 0u,        1u,        3u, NP_CONV_INNER    }
        };
        napp_insn_t c_root[44] = {
            /* slot 0: owner Box o = [10, 20] with inner child "c" = FUNC[1] */
            { NP_OP_LOCAL,        0, 0, 0u, 0u, 0u }, /* 0 */
            { NP_OP_NEW,          0, 0, 4u, NAPP_NONE, 0u }, /* 1: owner Box Ref */
            { NP_OP_DUP,          0, 0, 0u, 0u, 0u }, /* 2 */
            { NP_OP_CONST,        0, 0, 7u, 0u, 0u }, /* 3: [10, 20] */
            { NP_OP_SET_PAYLOAD,  0, 0, 0u, 0u, 0u }, /* 4 */
            { NP_OP_NEW_CHILD,    0, 0, 1u, 1u, 1u }, /* 5: child "c" = KOMUT FUNC[1], capPc=5 */
            { NP_OP_DROP,         0, 0, 0u, 0u, 0u }, /* 6 */
            /* slot 1: dest Box d = [1] */
            { NP_OP_LOCAL,        0, 0, 1u, 0u, 0u }, /* 7 */
            { NP_OP_NEW,          0, 0, 4u, NAPP_NONE, 0u }, /* 8: dest Box Ref */
            { NP_OP_CONST,        0, 0, 8u, 0u, 0u }, /* 9: [1] */
            { NP_OP_SET_PAYLOAD,  0, 0, 0u, 0u, 0u }, /* 10 */
            /* slot 2: arg Box a = 5 */
            { NP_OP_LOCAL,        0, 0, 2u, 0u, 0u }, /* 11 */
            { NP_OP_NEW,          0, 0, 4u, NAPP_NONE, 0u }, /* 12: arg Box Ref */
            { NP_OP_CONST,        0, 0, 4u, 0u, 0u }, /* 13: 5 */
            { NP_OP_SET_PAYLOAD,  0, 0, 0u, 0u, 0u }, /* 14 */
            /* PREP_INNER o."c" SIG[1] */
            { NP_OP_LOCAL,        0, 0, 0u, 0u, 0u }, /* 15 */
            { NP_OP_SLOT_REF,     0, 0, 0u, 0u, 0u }, /* 16 */
            { NP_OP_PREP_INNER,   0, 0, 1u, 1u, 0u }, /* 17: stack=[prepared_o] */
            /* dest arg: d */
            { NP_OP_LOCAL,        0, 0, 1u, 0u, 0u }, /* 18 */
            { NP_OP_SLOT_REF,     0, 0, 0u, 0u, 0u }, /* 19 */
            { NP_OP_MAKE_ARG,     0, 0, NP_ROLE_ACCESS | NP_ROLE_TRANSFER | NP_ROLE_CONFIGURE, 0u, 0u }, /* 20 */
            /* explicit arg 1 (REF): a */
            { NP_OP_LOCAL,        0, 0, 2u, 0u, 0u }, /* 21 */
            { NP_OP_SLOT_REF,     0, 0, 0u, 0u, 0u }, /* 22 */
            { NP_OP_MAKE_ARG,     0, 0, NP_ROLE_ACCESS | NP_ROLE_READ, 0u, 0u }, /* 23 */
            /* explicit arg 2 (ROW): o[2] */
            { NP_OP_LOCAL,        0, 0, 0u, 0u, 0u }, /* 24 */
            { NP_OP_SLOT_REF,     0, 0, 0u, 0u, 0u }, /* 25 */
            { NP_OP_CONST,        0, 0, 3u, 0u, 0u }, /* 26: index 2 */
            { NP_OP_ROW_TARGET,   0, 0, 1u, 0u, 0u }, /* 27 */
            { NP_OP_MAKE_ROW_ARG, 0, 0, NP_ROLE_ROW | NP_ROLE_CONFIGURE, 0u, 0u }, /* 28 */
            { NP_OP_CALL_INNER,   0, 0, 1u, 1u, 0u }, /* 29 -> [15] */
            { NP_OP_CONST,        0, 0, 2u, 0u, 0u }, /* 30: 1 */
            { NP_OP_SELECT,       0, 0, 1u, 0u, 0u }, /* 31: 15 */
            { NP_OP_EMIT,         0, 0, 0u, 0u, 0u }, /* 32: emit 15 */
            /* emit updated o ([10, 55]) and updated d ([1, 99]) */
            { NP_OP_LOCAL,        0, 0, 0u, 0u, 0u }, /* 33 */
            { NP_OP_SLOT_REF,     0, 0, 0u, 0u, 0u }, /* 34 */
            { NP_OP_READ,         0, 0, NP_ROLE_READ, 0u, 0u }, /* 35 */
            { NP_OP_EMIT,         0, 0, 0u, 0u, 0u }, /* 36 */
            { NP_OP_LOCAL,        0, 0, 1u, 0u, 0u }, /* 37 */
            { NP_OP_SLOT_REF,     0, 0, 0u, 0u, 0u }, /* 38 */
            { NP_OP_READ,         0, 0, NP_ROLE_READ, 0u, 0u }, /* 39 */
            { NP_OP_EMIT,         0, 0, 0u, 0u, 0u }, /* 40 */
            { NP_OP_END,          0, 0, 0u, 0u, 0u }  /* 41 */
        };

        napp_insn_t c_inner[15] = {
            /* DESTINATION.APPEND(99) */
            { NP_OP_DESTINATION, 0, 0, 0u, 0u, 0u }, /* 0 */
            { NP_OP_CONST,       0, 0, 6u, 0u, 0u }, /* 1: 99 */
            { NP_OP_APPEND,      0, 0, 0u, 0u, 0u }, /* 2 */
            /* PARAM_ROW(3).REPLACE(55) (ABI §8.3: ordinal 1=destination, 2=explicit1, 3=explicit2) */
            { NP_OP_PARAM_ROW,   0, 0, 3u, 0u, 0u }, /* 3 */
            { NP_OP_CONST,       0, 0, 5u, 0u, 0u }, /* 4: 55 */
            { NP_OP_REPLACE,     0, 0, 0u, 0u, 0u }, /* 5 */
            /* EMIT (READ(SELF)[1] + READ(PARAM_REF(2))) -> 10 + 5 = 15 */
            { NP_OP_SELF,        0, 0, 0u, 0u, 0u }, /* 6 */
            { NP_OP_READ,        0, 0, NP_ROLE_READ, 0u, 0u }, /* 7: [10, 55] */
            { NP_OP_CONST,       0, 0, 2u, 0u, 0u }, /* 8: 1 */
            { NP_OP_SELECT,      0, 0, 1u, 0u, 0u }, /* 9: 10 */
            { NP_OP_PARAM_REF,   0, 0, 2u, 0u, 0u }, /* 10 */
            { NP_OP_READ,        0, 0, NP_ROLE_READ, 0u, 0u }, /* 11: 5 */
            { NP_OP_ADD,         0, 0, 0u, 0u, 0u }, /* 12: 15 */
            { NP_OP_EMIT,        0, 0, 0u, 0u, 0u }, /* 13 */
            { NP_OP_END,         0, 0, 0u, 0u, 0u }  /* 14 */
        };
        synth_func_ex_t funcs[2] = {
            { 2u, 0u, 3u, 5u, NP_FUNC_ROOT,     NAPP_NONE, NAPP_NONE, c_root,  42u },
            { 1u, 1u, 0u, 2u, NP_FUNC_CALLABLE, 0u,        5u,        c_inner, 15u }
        };
        synth_pkg_spec_t sp = {
            false, 0u, 2u, strs, 3u, types, 5u, consts, 9u, params, 4u, sigs, 2u,
            funcs, 2u, NULL, 0u, NULL, 0u, NULL, 0u, NULL, 0u
        };
        size_t len = 0; uint8_t *buf = build_synth_pkg_ex(&sp, &len);
        napp_vm_output_t out; mvp_diag_t diag;
        bool ok = buf && run_synth_expect_ok(buf, len, &out, &diag);
        bool match = ok && out.root_outgoing_count == 3u &&
                     out.root_outgoing[0].value.bits == 15ULL &&
                     out.root_outgoing[1].value.tag == NP_TAG_LIST && out.root_outgoing[1].list_len == 2u &&
                     out.root_outgoing[1].list_items[0].raw.bits == 10ULL &&
                     out.root_outgoing[1].list_items[1].raw.bits == 55ULL &&
                     out.root_outgoing[2].value.tag == NP_TAG_LIST && out.root_outgoing[2].list_len == 2u &&
                     out.root_outgoing[2].list_items[0].raw.bits == 1ULL &&
                     out.root_outgoing[2].list_items[1].raw.bits == 99ULL;
        char detail[512];
        snprintf(detail, sizeof(detail), "ok=%s ret=%" PRId64 " o[2]=%" PRId64 " d[2]=%" PRId64 " err=%s",
                 ok ? "true" : "false",
                 out.root_outgoing_count > 0 ? (int64_t)out.root_outgoing[0].value.bits : -1,
                 (out.root_outgoing_count > 1 && out.root_outgoing[1].list_len >= 2u) ? (int64_t)out.root_outgoing[1].list_items[1].raw.bits : -1,
                 (out.root_outgoing_count > 2 && out.root_outgoing[2].list_len >= 2u) ? (int64_t)out.root_outgoing[2].list_items[1].raw.bits : -1,
                 diag.message);
        record_result("BLK2-INNER", "PREP_INNER/CALL_INNER + SELF/DESTINATION + PARAM_REF/PARAM_ROW/MAKE_ROW_ARG", match, detail);
        napp_vm_output_free(&out); free(buf);
    }

    /* BLK2-POLICY-OK: Explicit host policy grant allows POLICY_REQUEST package to run */
    {
        static const uint8_t s0[] = "data/in", s1[] = "fs", s2[] = "m";
        synth_str_t strs[3] = { { s0, 7u }, { s1, 2u }, { s2, 1u } };
        synth_type_t types[2] = {
            { NP_TAG_LIST,   NAPP_NONE, NAPP_NONE },
            { NP_TAG_RESULT, NAPP_NONE, NAPP_NONE }
        };
        synth_const_t consts[1] = { { NP_TAG_INT, 42ULL, NULL, 0u } };
        synth_sig_t sigs[1] = { { 0u, 0u, NAPP_NONE, NAPP_NONE, 1u, NP_CONV_ORDINARY } };
        napp_insn_t code[3] = {
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u },
            { NP_OP_EMIT,  0, 0, 0u, 0u, 0u },
            { NP_OP_END,   0, 0, 0u, 0u, 0u }
        };
        synth_func_ex_t fn = { 2u, 0u, 0u, 1u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code, 3u };
        synth_policy_t pols[1] = { { 1u, 0u, NP_ROLE_ACCESS | NP_ROLE_READ, 0u } };
        synth_pkg_spec_t sp = {
            false, 0u, 2u, strs, 3u, types, 2u, consts, 1u, NULL, 0u, sigs, 1u,
            &fn, 1u, NULL, 0u, NULL, 0u, NULL, 0u, pols, 1u
        };
        size_t len = 0; uint8_t *buf = build_synth_pkg_ex(&sp, &len);
        napp_host_policy_grant_t grants[1] = { { "fs", "data/in", NP_ROLE_ACCESS | NP_ROLE_READ | NP_ROLE_ENTER, NULL } };
        napp_vm_opts_t vm_ok = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, grants, 1u, NULL, NULL };
        napp_vm_output_t out; mvp_diag_t diag;
        bool ok = buf && run_synth_expect_ok_opts(buf, len, &vm_ok, &out, &diag);
        bool match = ok && out.root_outgoing_count == 1u && out.root_outgoing[0].value.bits == 42ULL;
        char detail[512];
        snprintf(detail, sizeof(detail), "ok=%s out=[%" PRId64 "] err=%s",
                 ok ? "true" : "false",
                 out.root_outgoing_count ? (int64_t)out.root_outgoing[0].value.bits : -1, diag.message);
        record_result("BLK2-POLICY-OK", "POLICY_REQUEST succeeds when explicitly granted by host config", match, detail);
        napp_vm_output_free(&out); free(buf);
    }
}

/* ---------------- 5 Mandatory Block 2 Negative Security Tests ---------------- */

static void run_block2_negative_tests(void) {
    printf("\n=== 5 MANDATORY BLOCK 2 NEGATIVE SECURITY TESTS (EXACT ABI CODE + 0 SIDE EFFECTS) ===\n");
    static const uint8_t sm[] = "m";

    /* B2NEG-GC-OOM: (a) Tight 16 KiB GC stress PASS + (b) Unreclaimable live list growth -> GC retry then E_RESOURCE/E_OOM (0 output) */
    {
        napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out_s, out_oom; mvp_diag_t d_s, d_oom;
        memset(&ver, 0, sizeof(ver)); memset(&out_s, 0, sizeof(out_s)); memset(&out_oom, 0, sizeof(out_oom));
        napp_vm_opts_t cap16k = { NAPP_DEFAULT_MAX_STEPS, 16384u, 256u, NULL, 0u, NULL, NULL };
        bool r_stress = napp_load_file("fixtures/12_gc_stress.app", &pkg, &d_s) &&
                        napp_verify_package(&pkg, &vopts, &ver, &d_s) &&
                        napp_vm_run(&pkg, &ver, &cap16k, &out_s, &d_s) &&
                        out_s.root_outgoing_count == 1u && out_s.root_outgoing[0].value.bits == 250ULL &&
                        out_s.gc_collections > 0ULL && out_s.peak_heap_bytes <= 16384u;
        napp_verified_free(&ver); napp_package_free(&pkg);

        /* Live list doubles every iteration via ADD(L, L) after EMIT 777 -> triggers GC then true E_OOM with 0 output */
        synth_str_t strs[1] = { { sm, 1u } };
        uint32_t ids1[1] = { 0u };
        synth_const_t consts[2] = {
            { NP_TAG_INT,  777ULL, NULL, 0u },
            { NP_TAG_LIST, 0ULL,   ids1, 1u }
        };
        napp_insn_t c_oom[16] = {
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u }, /* 0 */
            { NP_OP_IS_INIT,     0, 0, 0u, 0u, 0u }, /* 1 */
            { NP_OP_BR_FALSE,    0, 0, 4u, 0u, 0u }, /* 2 */
            { NP_OP_JUMP,        0, 0, 9u, 0u, 0u }, /* 3 */
            { NP_OP_CONST,       0, 0, 0u, 0u, 0u }, /* 4: 777 */
            { NP_OP_EMIT,        0, 0, 0u, 0u, 0u }, /* 5: must be rolled back on OOM */
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u }, /* 6 */
            { NP_OP_CONST,       0, 0, 1u, 0u, 0u }, /* 7: [777] */
            { NP_OP_BIND,        0, 0, 0u, 0u, 0u }, /* 8 */
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u }, /* 9 */
            { NP_OP_SLOT_REF,    0, 0, 0u, 0u, 0u }, /* 10 */
            { NP_OP_DUP,         0, 0, 0u, 0u, 0u }, /* 11 */
            { NP_OP_READ,        0, 0, NP_ROLE_READ, 0u, 0u }, /* 12 */
            { NP_OP_APPEND,      0, 0, 0u, 0u, 0u }, /* 13: appends whole list into slot0 (live growth) */
            { NP_OP_REPEAT_MARK, 0, 0, 0u, 0u, 0u }, /* 14 */
            { NP_OP_END,         0, 0, 0u, 0u, 0u }  /* 15 */
        };
        synth_func_t fn_oom = { 0u, 1u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, c_oom, 16u };
        size_t len = 0; uint8_t *buf = build_synth_app(strs, 1u, 0u, consts, 2u, &fn_oom, 1u, &len);
        napp_vm_opts_t cap32k = { 200000ULL, 32768u, 64u, NULL, 0u, NULL, NULL };
        bool r_oom = buf && run_synth_expect_vm_err_opts(buf, len, &cap32k, NP_E_RESOURCE, false, 0u, &out_oom, &d_oom) &&
                     d_oom.proto_diag == MVP_PROTO_OOM && out_oom.gc_collections > 0ULL && out_oom.root_outgoing_count == 0u;
        char detail[240];
        snprintf(detail, sizeof(detail), "stress16k=%s(gc=%" PRIu64 ") true_oom=%s/%s(gc=%" PRIu64 ",out=%u)",
                 r_stress ? "PASS" : "FAIL", out_s.gc_collections,
                 np_status_name(d_oom.abi_status), mvp_proto_diag_name(d_oom.proto_diag),
                 out_oom.gc_collections, out_oom.root_outgoing_count);
        record_result("B2NEG-GC-OOM", "Tight 16 KiB GC stress PASS + unreclaimable OOM after GC retry (0 output)",
                      r_stress && r_oom, detail);
        napp_vm_output_free(&out_s); napp_vm_output_free(&out_oom); free(buf);
    }

    /* B2NEG-CAP-ESC: Borrowed PARAM_REF / PARAM_ROW escape via BIND, EMIT, NEW_CHILD closure, or LIST */
    {
        static const uint8_t s0[] = "Box", s1[] = "c", s2[] = "f", s3[] = "m";
        synth_str_t strs[4] = { { s0, 3u }, { s1, 1u }, { s2, 1u }, { s3, 1u } };
        synth_type_t types[5] = {
            { NP_TAG_INT,    NAPP_NONE, NAPP_NONE }, /* 0 */
            { NP_TAG_KOMUT,  NAPP_NONE, NAPP_NONE }, /* 1 */
            { NP_TAG_LIST,   NAPP_NONE, NAPP_NONE }, /* 2 */
            { NP_TAG_RESULT, NAPP_NONE, NAPP_NONE }, /* 3 */
            { 9u,            0u,        3u        }  /* 4: Nominal("m", "Box") */
        };
        uint32_t ids1[1] = { 0u };
        synth_const_t consts[3] = {
            { NP_TAG_INT,  777ULL, NULL, 0u },
            { NP_TAG_INT,  1ULL,   NULL, 0u },
            { NP_TAG_LIST, 0ULL,   ids1, 1u }
        };
        synth_param_t params[2] = {
            { 4u, NP_ROLE_ACCESS | NP_ROLE_READ | NP_ROLE_ENTER, NP_MODE_REF }, /* 0: borrowed Box REF */
            { 0u, NP_ROLE_ROW | NP_ROLE_READ,                    NP_MODE_ROW }  /* 1: borrowed INT ROW */
        };
        synth_sig_t sigs[3] = {
            { 0u, 0u, NAPP_NONE, NAPP_NONE, 3u, NP_CONV_ORDINARY }, /* 0: root */
            { 0u, 1u, NAPP_NONE, NAPP_NONE, 3u, NP_CONV_ORDINARY }, /* 1: (REF Box) */
            { 1u, 1u, NAPP_NONE, NAPP_NONE, 3u, NP_CONV_ORDINARY }  /* 2: (ROW INT) */
        };
        /* Shared root: EMIT 777; slot0=NEW Box [777]; slot1=NEW KOMUT FUNC[1]; CALL_REF slot1(MAKE_ARG slot0); DROP; END */
        napp_insn_t root_ref[17] = {
            { NP_OP_CONST,       0, 0, 0u, 0u, 0u }, /* 0 */
            { NP_OP_EMIT,        0, 0, 0u, 0u, 0u }, /* 1: must not leak */
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u }, /* 2 */
            { NP_OP_NEW,         0, 0, 4u, NAPP_NONE, 0u }, /* 3: Box Ref */
            { NP_OP_CONST,       0, 0, 2u, 0u, 0u }, /* 4: [777] */
            { NP_OP_SET_PAYLOAD, 0, 0, 0u, 0u, 0u }, /* 5 */
            { NP_OP_LOCAL,       0, 0, 1u, 0u, 0u }, /* 6 */
            { NP_OP_NEW,         0, 0, 1u, 1u, 0u }, /* 7: KOMUT FUNC[1], capPc=7 */
            { NP_OP_DROP,        0, 0, 0u, 0u, 0u }, /* 8 */
            { NP_OP_LOCAL,       0, 0, 1u, 0u, 0u }, /* 9 */
            { NP_OP_SLOT_REF,    0, 0, 0u, 0u, 0u }, /* 10 */
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u }, /* 11 */
            { NP_OP_SLOT_REF,    0, 0, 0u, 0u, 0u }, /* 12 */
            { NP_OP_MAKE_ARG,    0, 0, NP_ROLE_ACCESS | NP_ROLE_READ | NP_ROLE_ENTER, 0u, 0u }, /* 13 */
            { NP_OP_CALL_REF,    0, 0, 1u, 0u, 0u }, /* 14 */
            { NP_OP_DROP,        0, 0, 0u, 0u, 0u }, /* 15 */
            { NP_OP_END,         0, 0, 0u, 0u, 0u }  /* 16 */
        };

        size_t len = 0; mvp_diag_t d_bind, d_emit, d_nch, d_row;

        /* (a) Capturing closure binds borrowed PARAM_REF into persistent outer slot -> NP_E_PERMISSION */
        napp_insn_t f_bind[4] = {
            { NP_OP_LOCAL,     0, 0, 0u, 1u, 0u }, /* outer slot 0 */
            { NP_OP_PARAM_REF, 0, 0, 1u, 0u, 0u }, /* borrowed REF */
            { NP_OP_BIND,      0, 0, 0u, 0u, 0u }, /* escape -> NP_E_PERMISSION */
            { NP_OP_END,       0, 0, 0u, 0u, 0u }
        };
        synth_func_ex_t fns_a[2] = {
            { 3u, 0u, 2u, 2u, NP_FUNC_ROOT,     NAPP_NONE, NAPP_NONE, root_ref, 17u },
            { 2u, 1u, 0u, 2u, NP_FUNC_CALLABLE, 0u,        7u,        f_bind,   4u  }
        };
        synth_pkg_spec_t sp = { false, 0u, 3u, strs, 4u, types, 5u, consts, 3u, params, 2u, sigs, 3u,
                                fns_a, 2u, NULL, 0u, NULL, 0u, NULL, 0u, NULL, 0u };
        uint8_t *b = build_synth_pkg_ex(&sp, &len);
        bool r_bind = b && run_synth_expect_vm_err(b, len, NP_E_PERMISSION, false, 0u, &d_bind); free(b);

        /* (b) Capturing closure emits borrowed PARAM_REF -> NP_E_PERMISSION */
        napp_insn_t f_emit[3] = {
            { NP_OP_PARAM_REF, 0, 0, 1u, 0u, 0u },
            { NP_OP_EMIT,      0, 0, 0u, 0u, 0u },
            { NP_OP_END,       0, 0, 0u, 0u, 0u }
        };
        fns_a[1].code = f_emit; fns_a[1].code_count = 3u; fns_a[1].max_stack = 1u;
        b = build_synth_pkg_ex(&sp, &len);
        bool r_emit = b && run_synth_expect_vm_err(b, len, NP_E_PERMISSION, false, 0u, &d_emit); free(b);

        /* (c) NEW_CHILD closure attached to borrowed PARAM_REF owner -> NP_E_PERMISSION (cannot capture borrowed owner) */
        napp_insn_t f_nch[4] = {
            { NP_OP_PARAM_REF, 0, 0, 1u, 0u, 0u },
            { NP_OP_NEW_CHILD, 0, 0, 1u, 1u, 2u }, /* child "c" KOMUT FUNC[2], capPc = 17 + 1 = 18 */
            { NP_OP_DROP,      0, 0, 0u, 0u, 0u },
            { NP_OP_END,       0, 0, 0u, 0u, 0u }
        };
        napp_insn_t f_child_noop[1] = { { NP_OP_END, 0, 0, 0u, 0u, 0u } };
        synth_func_ex_t fns_c[3] = {
            { 3u, 0u, 2u, 2u, NP_FUNC_ROOT,     NAPP_NONE, NAPP_NONE, root_ref,     17u },
            { 2u, 1u, 0u, 1u, NP_FUNC_CALLABLE, 0u,        7u,        f_nch,        4u  },
            { 1u, 0u, 0u, 0u, NP_FUNC_CALLABLE, 1u,        18u,       f_child_noop, 1u  }
        };
        sp.funcs = fns_c; sp.func_count = 3u;
        b = build_synth_pkg_ex(&sp, &len);
        bool r_nch = b && run_synth_expect_vm_err(b, len, NP_E_PERMISSION, false, 0u, &d_nch); free(b);

        /* (d) Borrowed PARAM_ROW escape into BIND inside closure -> pre-exec NP_E_VERIFY */
        napp_insn_t f_row[4] = {
            { NP_OP_LOCAL,     0, 0, 0u, 1u, 0u },
            { NP_OP_PARAM_ROW, 0, 0, 1u, 0u, 0u },
            { NP_OP_BIND,      0, 0, 0u, 0u, 0u },
            { NP_OP_END,       0, 0, 0u, 0u, 0u }
        };
        napp_insn_t root_row[4] = {
            { NP_OP_LOCAL, 0, 0, 1u, 0u, 0u },
            { NP_OP_NEW,   0, 0, 1u, 1u, 0u }, /* capPc=1 */
            { NP_OP_DROP,  0, 0, 0u, 0u, 0u },
            { NP_OP_END,   0, 0, 0u, 0u, 0u }
        };
        synth_func_ex_t fns_d[2] = {
            { 3u, 0u, 2u, 1u, NP_FUNC_ROOT,     NAPP_NONE, NAPP_NONE, root_row, 4u },
            { 2u, 2u, 0u, 2u, NP_FUNC_CALLABLE, 0u,        1u,        f_row,    4u }
        };
        sp.funcs = fns_d; sp.func_count = 2u;
        b = build_synth_pkg_ex(&sp, &len);
        napp_package_t pkg; napp_verified_t ver; napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
        bool r_row = b && napp_load_bytes(b, len, &pkg, &d_row) &&
                     !napp_verify_package(&pkg, &vopts, &ver, &d_row) && d_row.abi_status == NP_E_VERIFY;
        napp_package_free(&pkg); free(b);

        char detail[240];
        snprintf(detail, sizeof(detail), "bind=%s emit=%s new_child=%s row_bind=%s (0 out)",
                 np_status_name(d_bind.abi_status), np_status_name(d_emit.abi_status),
                 np_status_name(d_nch.abi_status), np_status_name(d_row.abi_status));
        record_result("B2NEG-CAP-ESC", "Borrowed REF/ROW closure escape (BIND/EMIT/NEW_CHILD/ROW -> denied, 0 out)",
                      r_bind && r_emit && r_nch && r_row, detail);
    }

    /* B2NEG-INNER: Unauthorized CALL_INNER (missing INNER role, non-callable child, wrong owner) */
    {
        static const uint8_t s0[] = "Box", s1[] = "b", s2[] = "c", s3[] = "m";
        synth_str_t strs[4] = { { s0, 3u }, { s1, 1u }, { s2, 1u }, { s3, 1u } };
        synth_type_t types[4] = {
            { NP_TAG_KOMUT,  NAPP_NONE, NAPP_NONE }, /* 0 */
            { NP_TAG_LIST,   NAPP_NONE, NAPP_NONE }, /* 1 */
            { NP_TAG_RESULT, NAPP_NONE, NAPP_NONE }, /* 2 */
            { 9u,            0u,        3u        }  /* 3: Nominal("m", "Box") */
        };
        synth_const_t consts[2] = {
            { NP_TAG_INT, 777ULL, NULL, 0u },
            { NP_TAG_INT, 1ULL,   NULL, 0u }
        };
        synth_param_t params[1] = { { 3u, NP_ROLE_ACCESS, NP_MODE_REF } };
        synth_sig_t sigs[2] = {
            { 0u, 0u, NAPP_NONE, NAPP_NONE, 2u, NP_CONV_ORDINARY },
            { 0u, 0u, 0u,        NAPP_NONE, 2u, NP_CONV_INNER    }
        };
        napp_insn_t blk_emit_s0[4] = {
            { NP_OP_LOCAL,    0, 0, 0u, 1u, 0u },
            { NP_OP_SLOT_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_EMIT,     0, 0, 0u, 0u, 0u },
            { NP_OP_END,      0, 0, 0u, 0u, 0u }
        };
        napp_insn_t inner_noop[1] = { { NP_OP_END, 0, 0, 0u, 0u, 0u } };
        size_t len = 0; mvp_diag_t d_role, d_noncall, d_owner;

        /* (a) Attenuated owner Ref (ACCESS|READ only, missing INNER) -> PREP_INNER -> NP_E_PERMISSION */
        napp_insn_t r_role_code[13] = {
            { NP_OP_CONST,      0, 0, 0u, 0u, 0u }, /* 0 */
            { NP_OP_EMIT,       0, 0, 0u, 0u, 0u }, /* 1 */
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u }, /* 2 */
            { NP_OP_NEW,        0, 0, 3u, NAPP_NONE, 0u }, /* 3: Box */
            { NP_OP_NEW_CHILD,  0, 0, 2u, 0u, 2u }, /* 4: child "c" = KOMUT FUNC[2], capPc=4 */
            { NP_OP_DROP,       0, 0, 0u, 0u, 0u }, /* 5 */
            { NP_OP_EXEC_BLOCK, 0, 0, 1u, 0u, 0u }, /* 6: capPc=6 -> returns attenuated Ref(slot0) */
            { NP_OP_CONST,      0, 0, 1u, 0u, 0u }, /* 7 */
            { NP_OP_SELECT,     0, 0, 1u, 0u, 0u }, /* 8: attenuated Ref (no INNER) */
            { NP_OP_PREP_INNER, 0, 0, 2u, 1u, 0u }, /* 9 -> NP_E_PERMISSION */
            { NP_OP_CALL_INNER, 0, 0, 2u, 1u, 0u }, /* 10 */
            { NP_OP_DROP,       0, 0, 0u, 0u, 0u }, /* 11 */
            { NP_OP_END,        0, 0, 0u, 0u, 0u }  /* 12 */
        };
        synth_func_ex_t fns_a[3] = {
            { 3u, 0u, 1u, 2u, NP_FUNC_ROOT,     NAPP_NONE, NAPP_NONE, r_role_code, 13u },
            { 1u, 0u, 0u, 1u, NP_FUNC_BLOCK,    0u,        6u,        blk_emit_s0, 4u  },
            { 2u, 1u, 0u, 0u, NP_FUNC_CALLABLE, 0u,        4u,        inner_noop,  1u  }
        };
        synth_pkg_spec_t sp = { false, 0u, 3u, strs, 4u, types, 4u, consts, 2u, params, 1u, sigs, 2u,
                                fns_a, 3u, NULL, 0u, NULL, 0u, NULL, 0u, NULL, 0u };
        uint8_t *b = build_synth_pkg_ex(&sp, &len);
        bool r_role = b && run_synth_expect_vm_err(b, len, NP_E_PERMISSION, false, 0u, &d_role); free(b);

        /* (b) Plain non-callable child "c" -> PREP_INNER -> NP_E_NOT_CALLABLE */
        napp_insn_t r_nc_code[12] = {
            { NP_OP_CONST,      0, 0, 0u, 0u, 0u },
            { NP_OP_EMIT,       0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u },
            { NP_OP_NEW,        0, 0, 3u, NAPP_NONE, 0u }, /* Box */
            { NP_OP_NEW_CHILD,  0, 0, 2u, 1u, NAPP_NONE }, /* plain LIST non-callable child */
            { NP_OP_DROP,       0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u },
            { NP_OP_SLOT_REF,   0, 0, 0u, 0u, 0u },
            { NP_OP_PREP_INNER, 0, 0, 2u, 1u, 0u }, /* -> NP_E_NOT_CALLABLE */
            { NP_OP_CALL_INNER, 0, 0, 2u, 1u, 0u },
            { NP_OP_DROP,       0, 0, 0u, 0u, 0u },
            { NP_OP_END,        0, 0, 0u, 0u, 0u }
        };
        synth_func_ex_t fns_b[1] = { { 3u, 0u, 1u, 1u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, r_nc_code, 12u } };
        sp.funcs = fns_b; sp.func_count = 1u;
        b = build_synth_pkg_ex(&sp, &len);
        bool r_nc = b && run_synth_expect_vm_err(b, len, NP_E_NOT_CALLABLE, false, 0u, &d_noncall); free(b);

        /* (c) Owner mismatch: closure owned by o1, bound into o2."c", then CALL_INNER on o2 -> NP_E_PERMISSION */
        napp_insn_t r_own24[24] = {
            { NP_OP_CONST,      0, 0, 0u, 0u, 0u }, /* 0 */
            { NP_OP_EMIT,       0, 0, 0u, 0u, 0u }, /* 1 */
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u }, /* 2: o1 */
            { NP_OP_NEW,        0, 0, 3u, NAPP_NONE, 0u }, /* 3: Box */
            { NP_OP_NEW_CHILD,  0, 0, 2u, 0u, 1u }, /* 4: o1."c" = KOMUT FUNC[1] (owned by o1), capPc=4 */
            { NP_OP_DROP,       0, 0, 0u, 0u, 0u }, /* 5 */
            { NP_OP_LOCAL,      0, 0, 1u, 0u, 0u }, /* 6: o2 */
            { NP_OP_NEW,        0, 0, 3u, NAPP_NONE, 0u }, /* 7: Box */
            { NP_OP_NEW_CHILD,  0, 0, 2u, 1u, NAPP_NONE }, /* 8: o2."c" placeholder */
            { NP_OP_DROP,       0, 0, 0u, 0u, 0u }, /* 9 */
            /* Rebind o2."c" = o1."c" (closure owned by o1, NOT o2!) */
            { NP_OP_LOCAL,      0, 0, 1u, 0u, 0u }, /* 10 */
            { NP_OP_SLOT_REF,   0, 0, 0u, 0u, 0u }, /* 11 */
            { NP_OP_CHILD,      0, 0, 2u, 0u, 0u }, /* 12: Lvalue o2."c" */
            { NP_OP_LOCAL,      0, 0, 0u, 0u, 0u }, /* 13 */
            { NP_OP_SLOT_REF,   0, 0, 0u, 0u, 0u }, /* 14 */
            { NP_OP_CHILD,      0, 0, 2u, 0u, 0u }, /* 15 */
            { NP_OP_SLOT_REF,   0, 0, 0u, 0u, 0u }, /* 16: Ref o1."c" */
            { NP_OP_BIND,       0, 0, 0u, 0u, 0u }, /* 17: o2."c" = Ref o1."c" */
            { NP_OP_LOCAL,      0, 0, 1u, 0u, 0u }, /* 18 */
            { NP_OP_SLOT_REF,   0, 0, 0u, 0u, 0u }, /* 19 */
            { NP_OP_PREP_INNER, 0, 0, 2u, 1u, 0u }, /* 20 */
            { NP_OP_CALL_INNER, 0, 0, 2u, 1u, 0u }, /* 21 -> owner mismatch NP_E_PERMISSION */
            { NP_OP_DROP,       0, 0, 0u, 0u, 0u }, /* 22 */
            { NP_OP_END,        0, 0, 0u, 0u, 0u }  /* 23 */
        };
        synth_func_ex_t fns_c[2] = {
            { 3u, 0u, 2u, 2u, NP_FUNC_ROOT,     NAPP_NONE, NAPP_NONE, r_own24,    24u },
            { 2u, 1u, 0u, 0u, NP_FUNC_CALLABLE, 0u,        4u,        inner_noop, 1u  }
        };
        sp.funcs = fns_c; sp.func_count = 2u;
        b = build_synth_pkg_ex(&sp, &len);
        bool r_own = b && run_synth_expect_vm_err(b, len, NP_E_PERMISSION, false, 0u, &d_owner); free(b);

        char detail[240];
        snprintf(detail, sizeof(detail), "no_inner_role=%s non_callable=%s owner_mismatch=%s (0 out)",
                 np_status_name(d_role.abi_status), np_status_name(d_noncall.abi_status),
                 np_status_name(d_owner.abi_status));
        record_result("B2NEG-INNER", "Unauthorized/non-callable/wrong-owner CALL_INNER rejected (0 side effects)",
                      r_role && r_nc && r_own, detail);
    }

    /* B2NEG-NBL-LINK: Missing provider, missing symbol, SIG mismatch, nominal type mismatch, cyclic .nbl -> E_LINK */
    {
        napp_package_t app_real, p_app, p_lib, p_a, p_b;
        napp_linked_t linked;
        mvp_diag_t d_prov, d_sym, d_sig, d_nom, d_cyc;
        memset(&linked, 0, sizeof(linked));

        /* (a) Missing provider: 11_nbl_caller.app with 0 libs -> NP_E_LINK */
        bool r_prov = napp_load_file("fixtures/11_nbl_caller.app", &app_real, &d_prov) &&
                      !napp_link_modules(&app_real, NULL, 0u, &linked, &d_prov) &&
                      d_prov.abi_status == NP_E_LINK;
        napp_package_free(&app_real);

        /* Shared strings for (b)-(e): sorted "Box"(0), "f"(1), "g"(2), "libA"(3), "libB"(4), "m"(5) */
        static const uint8_t u0[]="Box", u1[]="f", u2[]="g", u3[]="libA", u4[]="libB", u5[]="m";
        synth_str_t strs[6] = { {u0,3}, {u1,1}, {u2,1}, {u3,4}, {u4,4}, {u5,1} };
        synth_type_t types_all[5] = {
            { NP_TAG_INT,    NAPP_NONE, NAPP_NONE }, /* 0: INT */
            { NP_TAG_DEC,    NAPP_NONE, NAPP_NONE }, /* 1: DEC */
            { NP_TAG_RESULT, NAPP_NONE, NAPP_NONE }, /* 2: RESULT */
            { 9u,            0u,        3u        }, /* 3: Nominal("libA", "Box") */
            { 9u,            0u,        4u        }  /* 4: Nominal("libB", "Box") */
        };
        synth_param_t params_all[4] = {
            { 0u, NP_ROLE_READ, NP_MODE_VALUE }, /* 0: INT */
            { 1u, NP_ROLE_READ, NP_MODE_VALUE }, /* 1: DEC */
            { 3u, NP_ROLE_ACCESS, NP_MODE_REF }, /* 2: Nominal("libA","Box") */
            { 4u, NP_ROLE_ACCESS, NP_MODE_REF }  /* 3: Nominal("libB","Box") */
        };
        synth_sig_t sigs_all[5] = {
            { 0u, 0u, NAPP_NONE, NAPP_NONE, 2u, NP_CONV_ORDINARY }, /* 0: () */
            { 0u, 1u, NAPP_NONE, NAPP_NONE, 2u, NP_CONV_ORDINARY }, /* 1: (INT) */
            { 1u, 1u, NAPP_NONE, NAPP_NONE, 2u, NP_CONV_ORDINARY }, /* 2: (DEC) */
            { 2u, 1u, NAPP_NONE, NAPP_NONE, 2u, NP_CONV_ORDINARY }, /* 3: (Nominal libA.Box) */
            { 3u, 1u, NAPP_NONE, NAPP_NONE, 2u, NP_CONV_ORDINARY }  /* 4: (Nominal libB.Box) */
        };
        napp_insn_t c_end[1] = { { NP_OP_END, 0, 0, 0u, 0u, 0u } };
        synth_func_ex_t f_root = { 5u, 0u, 0u, 0u, NP_FUNC_ROOT,     NAPP_NONE, NAPP_NONE, c_end, 1u };
        synth_func_ex_t f_exp  = { 1u, 1u, 0u, 0u, NP_FUNC_CALLABLE, NAPP_NONE, NAPP_NONE, c_end, 1u };

        /* (b) Missing symbol: libA exports "g", app imports libA."f" */
        synth_export_t exp_g[1] = { { 2u, 0u } };
        synth_import_t imp_f[1] = { { 1u, 3u, 1u, 1u } };
        synth_pkg_spec_t sp_lib = { true, NAPP_NONE, 3u, strs, 6u, types_all, 5u, NULL, 0u, params_all, 4u, sigs_all, 5u,
                                    &f_exp, 1u, NULL, 0u, exp_g, 1u, NULL, 0u, NULL, 0u };
        synth_pkg_spec_t sp_app = { false, 0u, 5u, strs, 6u, types_all, 5u, NULL, 0u, params_all, 4u, sigs_all, 5u,
                                    &f_root, 1u, imp_f, 1u, NULL, 0u, NULL, 0u, NULL, 0u };
        size_t ll = 0, la = 0;
        uint8_t *bl = build_synth_pkg_ex(&sp_lib, &ll), *ba = build_synth_pkg_ex(&sp_app, &la);
        const napp_package_t *lptrs[2];
        bool r_sym = bl && ba && napp_load_bytes(bl, ll, &p_lib, &d_sym) && napp_load_bytes(ba, la, &p_app, &d_sym);
        if (r_sym) { lptrs[0] = &p_lib; r_sym = !napp_link_modules(&p_app, lptrs, 1u, &linked, &d_sym) && d_sym.abi_status == NP_E_LINK; }
        napp_package_free(&p_lib); napp_package_free(&p_app); free(bl); free(ba);

        /* (c) Structural SIG mismatch: libA exports "f"(INT), app imports libA."f"(DEC) */
        synth_export_t exp_f[1] = { { 1u, 0u } };
        synth_import_t imp_f_dec[1] = { { 1u, 3u, 1u, 2u } };
        sp_lib.exports = exp_f; sp_app.imports = imp_f_dec;
        bl = build_synth_pkg_ex(&sp_lib, &ll); ba = build_synth_pkg_ex(&sp_app, &la);
        bool r_sig = bl && ba && napp_load_bytes(bl, ll, &p_lib, &d_sig) && napp_load_bytes(ba, la, &p_app, &d_sig);
        if (r_sig) { lptrs[0] = &p_lib; r_sig = !napp_link_modules(&p_app, lptrs, 1u, &linked, &d_sig) && d_sig.abi_status == NP_E_LINK; }
        napp_package_free(&p_lib); napp_package_free(&p_app); free(bl); free(ba);

        /* (d) Nominal type mismatch: libA exports "f"(Nominal libA.Box), app imports libA."f"(Nominal libB.Box) */
        f_exp.sig_idx = 3u;
        synth_import_t imp_f_nomB[1] = { { 1u, 3u, 1u, 4u } };
        sp_app.imports = imp_f_nomB;
        bl = build_synth_pkg_ex(&sp_lib, &ll); ba = build_synth_pkg_ex(&sp_app, &la);
        bool r_nom = bl && ba && napp_load_bytes(bl, ll, &p_lib, &d_nom) && napp_load_bytes(ba, la, &p_app, &d_nom);
        if (r_nom) { lptrs[0] = &p_lib; r_nom = !napp_link_modules(&p_app, lptrs, 1u, &linked, &d_nom) && d_nom.abi_status == NP_E_LINK; }
        napp_package_free(&p_lib); napp_package_free(&p_app); free(bl); free(ba);

        /* (e) Cyclic .nbl imports: libA imports libB."f", libB imports libA."f" -> NP_E_LINK */
        f_exp.sig_idx = 1u;
        synth_import_t imp_b[1] = { { 1u, 4u, 1u, 1u } };
        synth_import_t imp_a[1] = { { 1u, 3u, 1u, 1u } };
        synth_pkg_spec_t sp_a = { true, NAPP_NONE, 3u, strs, 6u, types_all, 5u, NULL, 0u, params_all, 4u, sigs_all, 5u,
                                  &f_exp, 1u, imp_b, 1u, exp_f, 1u, NULL, 0u, NULL, 0u };
        synth_pkg_spec_t sp_b = { true, NAPP_NONE, 4u, strs, 6u, types_all, 5u, NULL, 0u, params_all, 4u, sigs_all, 5u,
                                  &f_exp, 1u, imp_a, 1u, exp_f, 1u, NULL, 0u, NULL, 0u };
        sp_app.imports = imp_a;
        size_t l_a = 0, l_b = 0;
        uint8_t *ba_lib = build_synth_pkg_ex(&sp_a, &l_a), *bb_lib = build_synth_pkg_ex(&sp_b, &l_b);
        ba = build_synth_pkg_ex(&sp_app, &la);
        bool r_cyc = ba_lib && bb_lib && ba &&
                     napp_load_bytes(ba_lib, l_a, &p_a, &d_cyc) &&
                     napp_load_bytes(bb_lib, l_b, &p_b, &d_cyc) &&
                     napp_load_bytes(ba, la, &p_app, &d_cyc);
        if (r_cyc) {
            lptrs[0] = &p_a; lptrs[1] = &p_b;
            r_cyc = !napp_link_modules(&p_app, lptrs, 2u, &linked, &d_cyc) && d_cyc.abi_status == NP_E_LINK;
        }
        napp_package_free(&p_a); napp_package_free(&p_b); napp_package_free(&p_app);
        free(ba_lib); free(bb_lib); free(ba);

        char detail[240];
        snprintf(detail, sizeof(detail), "prov=%s sym=%s sig=%s nom=%s cycle=%s",
                 np_status_name(d_prov.abi_status), np_status_name(d_sym.abi_status),
                 np_status_name(d_sig.abi_status), np_status_name(d_nom.abi_status),
                 np_status_name(d_cyc.abi_status));
        record_result("B2NEG-NBL-LINK", ".nbl missing provider/symbol, SIG/nominal mismatch, and import cycle -> E_LINK",
                      r_prov && r_sym && r_sig && r_nom && r_cyc, detail);
    }

    /* B2NEG-POLICY: Unauthorized POLICY_REQUEST under default-DENY & insufficient host mask (0 steps, 0 output) */
    {
        static const uint8_t s0[] = "data/secret", s1[] = "fs", s2[] = "m";
        synth_str_t strs[3] = { { s0, 11u }, { s1, 2u }, { s2, 1u } };
        synth_type_t types[2] = {
            { NP_TAG_LIST,   NAPP_NONE, NAPP_NONE },
            { NP_TAG_RESULT, NAPP_NONE, NAPP_NONE }
        };
        synth_const_t consts[1] = { { NP_TAG_INT, 777ULL, NULL, 0u } };
        synth_sig_t sigs[1] = { { 0u, 0u, NAPP_NONE, NAPP_NONE, 1u, NP_CONV_ORDINARY } };
        napp_insn_t code[3] = {
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u },
            { NP_OP_EMIT,  0, 0, 0u, 0u, 0u },
            { NP_OP_END,   0, 0, 0u, 0u, 0u }
        };
        synth_func_ex_t fn = { 2u, 0u, 0u, 1u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code, 3u };
        synth_policy_t pols[1] = { { 1u, 0u, NP_ROLE_ACCESS | NP_ROLE_READ | NP_ROLE_CONFIGURE, 0u } };
        synth_pkg_spec_t sp = {
            false, 0u, 2u, strs, 3u, types, 2u, consts, 1u, NULL, 0u, sigs, 1u,
            &fn, 1u, NULL, 0u, NULL, 0u, NULL, 0u, pols, 1u
        };
        size_t len = 0; uint8_t *buf = build_synth_pkg_ex(&sp, &len);
        napp_vm_output_t out_def, out_ins; mvp_diag_t d_def, d_ins;
        memset(&out_def, 0, sizeof(out_def)); memset(&out_ins, 0, sizeof(out_ins));

        /* (a) Default-DENY (policy_grants = NULL) -> NP_E_PERMISSION, 0 steps, 0 output */
        napp_vm_opts_t vm_def = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, NULL, NULL };
        bool r_def = buf && run_synth_expect_vm_err_opts(buf, len, &vm_def, NP_E_PERMISSION, false, 0u, &out_def, &d_def) &&
                     out_def.steps_executed == 0ULL && out_def.root_outgoing_count == 0u;

        /* (b) Insufficient host mask (ACCESS|READ vs requested ACCESS|READ|CONFIGURE) -> NP_E_PERMISSION, 0 steps, 0 output */
        napp_host_policy_grant_t partial[1] = { { "fs", "data/secret", NP_ROLE_ACCESS | NP_ROLE_READ, NULL } };
        napp_vm_opts_t vm_ins = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, partial, 1u, NULL, NULL };
        bool r_ins = buf && run_synth_expect_vm_err_opts(buf, len, &vm_ins, NP_E_PERMISSION, false, 0u, &out_ins, &d_ins) &&
                     out_ins.steps_executed == 0ULL && out_ins.root_outgoing_count == 0u;

        char detail[220];
        snprintf(detail, sizeof(detail), "default_deny=%s(steps=%" PRIu64 ") partial_mask=%s(steps=%" PRIu64 ",out=0)",
                 np_status_name(d_def.abi_status), out_def.steps_executed,
                 np_status_name(d_ins.abi_status), out_ins.steps_executed);
        record_result("B2NEG-POLICY", "Unauthorized POLICY_REQUEST (default-DENY & partial mask -> E_PERMISSION, 0 steps)",
                      r_def && r_ins, detail);
        napp_vm_output_free(&out_def); napp_vm_output_free(&out_ins); free(buf);
    }
}

/* ---------------- Block 3 Helpers & Static Test Native Providers ---------------- */

typedef struct {
    uint8_t *data;
    size_t   len;
    size_t   cap;
} npm2_builder_t;

static void npm2b_grow(npm2_builder_t *b, size_t add) {
    if (b->len + add <= b->cap) return;
    size_t nc = b->cap ? b->cap * 2u : 256u;
    while (nc < b->len + add) nc *= 2u;
    b->data = (uint8_t *)realloc(b->data, nc);
    b->cap = nc;
}

static void npm2b_u32(npm2_builder_t *b, uint32_t v) {
    npm2b_grow(b, 4u);
    put_u32_le(b->data + b->len, v);
    b->len += 4u;
}

static void npm2b_str(npm2_builder_t *b, const char *s) {
    uint32_t n = (uint32_t)strlen(s);
    npm2b_u32(b, n);
    npm2b_grow(b, n);
    memcpy(b->data + b->len, s, n);
    b->len += n;
}

static void npm2b_slot(npm2_builder_t *b, uint32_t kind, uint32_t roles, uint32_t mode, const char *nom) {
    npm2b_u32(b, kind);
    npm2b_u32(b, roles);
    npm2b_u32(b, mode);
    if (kind == 9u && nom) {
        npm2b_str(b, nom);
    } else {
        npm2b_u32(b, 0u);
    }
}

static void npm2b_header(npm2_builder_t *b, const char *mod_name, uint32_t sym_count) {
    memset(b, 0, sizeof(*b));
    npm2b_u32(b, NAPP_NPM2_MAGIC);
    npm2b_u32(b, 0u); /* patched in finalize */
    uint32_t mlen = (uint32_t)strlen(mod_name);
    npm2b_u32(b, mlen);
    npm2b_u32(b, sym_count);
    npm2b_grow(b, mlen);
    memcpy(b->data + b->len, mod_name, mlen);
    b->len += mlen;
}

static void npm2b_finalize(npm2_builder_t *b) {
    put_u32_le(b->data + 4u, (uint32_t)b->len);
}

/* Callback for BLK3-HOST-REF: mutates HOST_REF via replace + append, verifies read-your-own-writes, emits [100, "ok"] */
static np_status NP_CALL cb_test_ext_probe(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    if (!ctx || !api || !call || call->receiver == 0ULL || call->explicit_count != 1u) return NP_E_ARITY;
    np_token t100 = 0ULL;
    np_status st = api->scalar(ctx, NP_TAG_INT, 100ULL, &t100);
    if (st != NP_OK) return st;
    st = api->replace(ctx, call->receiver, t100);
    if (st != NP_OK) return st;
    st = api->append(ctx, call->receiver, call->explicit_args[0]);
    if (st != NP_OK) return st;

    /* Read-your-own-writes through transactional journal overlay */
    np_token rd = 0ULL;
    st = api->read(ctx, call->receiver, NP_ROLE_READ, &rd);
    if (st != NP_OK) return st;
    uint32_t llen = 0u;
    st = api->length(ctx, rd, &llen);
    if (st != NP_OK || llen != 2u) return NP_E_NATIVE;
    np_token elem1 = 0ULL;
    st = api->at(ctx, rd, 2u, &elem1);
    if (st != NP_OK) return st;
    uint32_t tag1 = 0u; uint64_t bits1 = 0ULL;
    st = api->inspect(ctx, elem1, &tag1, &bits1);
    if (st != NP_OK || tag1 != NP_TAG_INT || bits1 != 7ULL) return NP_E_NATIVE;

    np_token ok_txt = 0ULL;
    st = api->make_text(ctx, (const uint8_t *)"ok", 2ULL, &ok_txt);
    if (st != NP_OK) return st;
    np_token pair[2] = { t100, ok_txt };
    np_token out_list = 0ULL;
    st = api->make_list(ctx, pair, 2u, &out_list);
    if (st != NP_OK) return st;
    return api->emit(ctx, out_list);
}

/* Callbacks for B3NEG-REVOKED */
static uint64_t g_test_pol_epoch = 1ULL;
static uint64_t g_test_nat_epoch = 1ULL;

static np_status NP_CALL cb_test_revoke_pol(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    (void)ctx; (void)api; (void)call;
    g_test_pol_epoch++;
    return NP_OK;
}

static np_status NP_CALL cb_test_bump_nat(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    (void)call;
    np_token t = 0ULL;
    np_status st = api->scalar(ctx, NP_TAG_INT, 42ULL, &t);
    if (st != NP_OK) return st;
    st = api->emit(ctx, t);
    if (st != NP_OK) return st;
    g_test_nat_epoch++;
    return NP_OK;
}

/* Callbacks for B3NEG-REENTER (VM reentrancy + cross-thread callback denial) */
static np_status g_reenter_inner_status = NP_OK;

static np_status NP_CALL cb_test_reenter(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    (void)ctx; (void)api; (void)call;
    napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out; mvp_diag_t diag;
    memset(&pkg, 0, sizeof(pkg)); memset(&ver, 0, sizeof(ver));
    memset(&out, 0, sizeof(out)); memset(&diag, 0, sizeof(diag));
    napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
    napp_vm_opts_t vmopts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, NULL, NULL };
    if (napp_load_file("fixtures/01_arith_tut.app", &pkg, &diag) &&
        napp_verify_package(&pkg, &vopts, &ver, &diag)) {
        bool ok = napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        g_reenter_inner_status = ok ? NP_OK : diag.abi_status;
    } else {
        g_reenter_inner_status = NP_E_NATIVE;
    }
    napp_vm_output_free(&out);
    napp_verified_free(&ver);
    napp_package_free(&pkg);
    return g_reenter_inner_status;
}

typedef struct {
    np_context      *ctx;
    const np_api_v1 *api;
    np_status        worker_status;
} xthread_arg_t;

static void *xthread_worker(void *p) {
    xthread_arg_t *a = (xthread_arg_t *)p;
    np_token tok = 0ULL;
    a->worker_status = a->api->scalar(a->ctx, NP_TAG_INT, 1ULL, &tok);
    return NULL;
}

static np_status g_xthread_worker_status = NP_OK;

static np_status NP_CALL cb_test_xthread(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    (void)call;
    xthread_arg_t a = { ctx, api, NP_OK };
    pthread_t th;
    if (pthread_create(&th, NULL, xthread_worker, &a) != 0) return NP_E_RESOURCE;
    pthread_join(th, NULL);
    g_xthread_worker_status = a.worker_status;
    return a.worker_status;
}

/* Callbacks for B3NEG-BAD-RET (NaN, invalid tag, out-of-range status + staged journal discard + 0 leaks) */
static np_status NP_CALL cb_test_bad_nan(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    (void)call;
    np_token ok_t = 0ULL;
    np_status st = api->scalar(ctx, NP_TAG_INT, 123ULL, &ok_t);
    if (st != NP_OK) return st;
    st = api->emit(ctx, ok_t);
    if (st != NP_OK) return st;
    np_token bad_t = 0ULL;
    return api->scalar(ctx, NP_TAG_DEC, 0x7FF8000000000000ULL, &bad_t);
}

static np_status NP_CALL cb_test_bad_tag(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    (void)call;
    np_token ok_t = 0ULL;
    np_status st = api->scalar(ctx, NP_TAG_INT, 123ULL, &ok_t);
    if (st != NP_OK) return st;
    st = api->emit(ctx, ok_t);
    if (st != NP_OK) return st;
    np_token bad_t = 0ULL;
    return api->scalar(ctx, 99u, 0ULL, &bad_t);
}

static np_status NP_CALL cb_test_bad_code(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    (void)call;
    np_token txt = 0ULL, lst = 0ULL;
    np_status st = api->make_text(ctx, (const uint8_t *)"leak_check_payload", 18ULL, &txt);
    if (st != NP_OK) return st;
    np_token items[2] = { txt, txt };
    st = api->make_list(ctx, items, 2ULL, &lst);
    if (st != NP_OK) return st;
    st = api->emit(ctx, lst);
    if (st != NP_OK) return st;
    return (np_status)999;
}

/* ---------------- Block 3 Positive Synthetic Unit Tests ---------------- */

static void run_separate_native_test(void) {
    static const char path[] = "build/libnopen_test_echo.so";
    napp_native_registry_t reg;
    mvp_diag_t diag = {0};
    uint8_t digest[32];
    char expected[65], wrong[65];
    bool first = load_std_native_reg(&reg, NULL, &diag);
    bool hashed = napp_sha256_file(path, digest);
    if (hashed) {
        napp_sha256_hex_format(digest, expected);
        memcpy(wrong, expected, sizeof(wrong));
        wrong[0] = (wrong[0] == '0') ? '1' : '0';
    }
    bool rejected = first && hashed &&
        !napp_native_registry_load_so(&reg, "echo", path, wrong, NULL, &diag) &&
        diag.abi_status == NP_E_PERMISSION && reg.count == 1u;
    memset(&diag, 0, sizeof(diag));
    bool both = rejected && napp_native_registry_load_so(&reg, "echo", path, expected, NULL, &diag);

    static const synth_str_t strs[] = {
        { (const uint8_t *)"answer", 6u }, { (const uint8_t *)"demo", 4u },
        { (const uint8_t *)"echo", 4u }, { (const uint8_t *)"f", 1u }, { (const uint8_t *)"m", 1u }
    };
    static const synth_type_t types[] = { { 1u, NAPP_NONE, NAPP_NONE }, { 8u, NAPP_NONE, NAPP_NONE } };
    static const synth_const_t consts[] = { { NP_TAG_INT, 1u, NULL, 0u }, { NP_TAG_INT, 2u, NULL, 0u } };
    static const synth_param_t params[] = {
        { 0u, NP_ROLE_CONFIGURE, NP_MODE_VALUE }, { 0u, NP_ROLE_CONFIGURE, NP_MODE_VALUE }
    };
    static const synth_sig_t sigs[] = {
        { 0u, 0u, NAPP_NONE, NAPP_NONE, 1u, NP_CONV_ORDINARY },
        { 0u, 2u, NAPP_NONE, NAPP_NONE, 1u, NP_CONV_ORDINARY }
    };
    static const synth_import_t imports[] = { { 2u, 1u, 3u, 1u }, { 2u, 2u, 0u, 0u } };
    static const napp_insn_t code[] = {
        { NP_OP_CONST,       0, 0, 0u, 0u, 0u },
        { NP_OP_MAKE_ARG,    0, 0, NP_ROLE_CONFIGURE, 0u, 0u },
        { NP_OP_CONST,       0, 0, 1u, 0u, 0u },
        { NP_OP_MAKE_ARG,    0, 0, NP_ROLE_CONFIGURE, 0u, 0u },
        { NP_OP_CALL_IMPORT, 0, 0, 0u, 1u, 0u },
        { NP_OP_DROP,        0, 0, 0u, 0u, 0u },
        { NP_OP_CALL_IMPORT, 0, 0, 1u, 0u, 0u },
        { NP_OP_DROP,        0, 0, 0u, 0u, 0u },
        { NP_OP_END,         0, 0, 0u, 0u, 0u }
    };
    static const synth_func_ex_t fn = { 4u, 0u, 0u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code, 9u };
    static const synth_pkg_spec_t spec = {
        false, 0u, 4u, strs, 5u, types, 2u, consts, 2u, params, 2u, sigs, 2u,
        &fn, 1u, imports, 2u, NULL, 0u, NULL, 0u, NULL, 0u
    };
    size_t size;
    uint8_t *bytes = build_synth_pkg_ex(&spec, &size);
    napp_vm_opts_t opts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, &reg, NULL };
    napp_vm_output_t out = {0};
    bool ok = both && bytes && run_synth_expect_ok_opts(bytes, size, &opts, &out, &diag) &&
              out.root_incoming_count == 2u &&
              out.root_incoming[0].value.tag == NP_TAG_INT && out.root_incoming[0].value.bits == 3u &&
              out.root_incoming[1].value.tag == NP_TAG_INT && out.root_incoming[1].value.bits == 42u;
    record_result("NPM2_SEPARATE_SO_LOAD", "two verified providers, outputs [3,42], second digest mismatch rejected",
                  ok, diag.message);
    napp_vm_output_free(&out);
    napp_native_registry_free(&reg);
    free(bytes);
}

static void run_block3_unit_tests(void) {
    printf("\n=== BLOCK 3 POSITIVE UNIT TESTS (HOST_REF + NPM2 API + ROW NATIVE) ===\n");

    /* BLK3-HOST-REF: HOST_REF (0x0B) + external native probe (replace/append/read/make_text/make_list/emit) + real .so demo.row */
    {
        npm2_builder_t mb;
        npm2b_header(&mb, "extmod", 1u);
        npm2b_str(&mb, "probe");
        npm2b_u32(&mb, 1u); /* explicit arity = 1 */
        npm2b_u32(&mb, 6u); /* external receiver */
        npm2b_u32(&mb, NP_TAG_RESULT);
        npm2b_slot(&mb, 9u, NP_ROLE_ACCESS | NP_ROLE_READ | NP_ROLE_TRANSFER | NP_ROLE_CONFIGURE,
                   NP_MODE_REF, "sys:konsol");
        npm2b_slot(&mb, 1u, NP_ROLE_READ, NP_MODE_VALUE, NULL);
        npm2b_finalize(&mb);

        np_export_v1 exps[1] = { { (uint32_t)sizeof(np_export_v1), 0u, cb_test_ext_probe } };
        np_module_v1 mod_desc = {
            (uint32_t)sizeof(np_module_v1), 1u, 1u, 1u, mb.data, (uint64_t)mb.len, exps
        };

        napp_native_registry_t reg;
        mvp_diag_t diag; memset(&diag, 0, sizeof(diag));
        bool reg_ok = load_std_native_reg(&reg, NULL, &diag) &&
                      napp_native_registry_register_static(&reg, "extmod", &mod_desc, NULL, &diag);

        static const uint8_t s0[] = "demo", s1[] = "extmod", s2[] = "konsol", s3[] = "m",
                             s4[] = "probe", s5[] = "row", s6[] = "sys";
        synth_str_t strs[7] = {
            { s0, 4u }, { s1, 6u }, { s2, 6u }, { s3, 1u },
            { s4, 5u }, { s5, 3u }, { s6, 3u }
        };
        synth_type_t types[3] = {
            { 1u, NAPP_NONE, NAPP_NONE }, /* 0: INT */
            { 8u, NAPP_NONE, NAPP_NONE }, /* 1: RESULT */
            { 9u, 2u, 6u }                /* 2: Nominal("sys", "konsol") */
        };
        synth_const_t consts[2] = {
            { NP_TAG_INT, 7ULL, NULL, 0u },
            { NP_TAG_INT, 2ULL, NULL, 0u }
        };
        synth_param_t params[3] = {
            /* 0: recv sys:konsol */
            { 2u, NP_ROLE_ACCESS | NP_ROLE_READ | NP_ROLE_TRANSFER | NP_ROLE_CONFIGURE, NP_MODE_REF },
            /* 1: INT Read VALUE */
            { 0u, NP_ROLE_READ, NP_MODE_VALUE },
            /* 2: INT Row|Configure ROW (matches demo.row) */
            { 0u, NP_ROLE_ROW | NP_ROLE_CONFIGURE, NP_MODE_ROW }
        };
        synth_sig_t sigs[3] = {
            { 0u, 0u, NAPP_NONE, NAPP_NONE, 1u, NP_CONV_ORDINARY }, /* 0: root */
            { 1u, 1u, 0u,        NAPP_NONE, 1u, NP_CONV_EXTERNAL }, /* 1: extmod.probe */
            { 2u, 1u, NAPP_NONE, NAPP_NONE, 1u, NP_CONV_ORDINARY }  /* 2: demo.row */
        };
        synth_import_t imps[2] = {
            { 2u, 0u, 5u, 2u }, /* 0: native demo.row (.so) */
            { 2u, 1u, 4u, 1u }  /* 1: native extmod.probe */
        };
        synth_policy_t pols[1] = {
            { 6u, 2u, NP_ROLE_ACCESS | NP_ROLE_READ | NP_ROLE_TRANSFER | NP_ROLE_CONFIGURE | NP_ROLE_ROW, 2u }
        };
        napp_insn_t code[19] = {
            /* Call extmod.probe(HOST_REF 0, 7) -> mutates host entity to [100, 7] and emits [100, "ok"] */
            { NP_OP_HOST_REF,     0, 0, 0u, 0u, 0u },
            { NP_OP_MAKE_ARG,     0, 0, NP_ROLE_ACCESS | NP_ROLE_READ | NP_ROLE_TRANSFER | NP_ROLE_CONFIGURE, 0u, 0u },
            { NP_OP_CONST,        0, 0, 0u, 0u, 0u }, /* 7 */
            { NP_OP_MAKE_ARG,     0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_CALL_IMPORT,  0, 0, 1u, 1u, 0u },
            { NP_OP_DROP,         0, 0, 0u, 0u, 0u },
            /* Emit READ(HOST_REF 0) -> [100, 7] */
            { NP_OP_HOST_REF,     0, 0, 0u, 0u, 0u },
            { NP_OP_READ,         0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_EMIT,         0, 0, 0u, 0u, 0u },
            /* Call demo.row(HOST_REF[2]) -> doubles 7 to 14 in-place */
            { NP_OP_HOST_REF,     0, 0, 0u, 0u, 0u },
            { NP_OP_CONST,        0, 0, 1u, 0u, 0u }, /* 2 (1-based) */
            { NP_OP_ROW_TARGET,   0, 0, 1u, 0u, 0u },
            { NP_OP_MAKE_ROW_ARG, 0, 0, NP_ROLE_ROW | NP_ROLE_CONFIGURE, 0u, 0u },
            { NP_OP_CALL_IMPORT,  0, 0, 0u, 2u, 0u },
            { NP_OP_DROP,         0, 0, 0u, 0u, 0u },
            /* Emit READ(HOST_REF 0) -> [100, 14] */
            { NP_OP_HOST_REF,     0, 0, 0u, 0u, 0u },
            { NP_OP_READ,         0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_EMIT,         0, 0, 0u, 0u, 0u },
            { NP_OP_END,          0, 0, 0u, 0u, 0u }
        };
        synth_func_ex_t fn = { 3u, 0u, 0u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code, 19u };
        synth_pkg_spec_t sp = {
            false, 0u, 3u, strs, 7u, types, 3u, consts, 2u, params, 3u, sigs, 3u,
            &fn, 1u, imps, 2u, NULL, 0u, NULL, 0u, pols, 1u
        };
        size_t len = 0; uint8_t *buf = build_synth_pkg_ex(&sp, &len);
        napp_host_policy_grant_t grants[1] = {
            { "sys", "konsol", NP_ROLE_ACCESS | NP_ROLE_READ | NP_ROLE_TRANSFER | NP_ROLE_CONFIGURE | NP_ROLE_ROW, NULL }
        };
        napp_vm_opts_t vm_ok = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, grants, 1u, &reg, NULL };
        napp_vm_output_t out; memset(&out, 0, sizeof(out));
        bool ok = reg_ok && buf && run_synth_expect_ok_opts(buf, len, &vm_ok, &out, &diag);
        bool match = ok &&
                     out.root_outgoing_count == 2u &&
                     out.root_outgoing[0].value.tag == NP_TAG_LIST && out.root_outgoing[0].list_len == 2u &&
                     out.root_outgoing[0].list_items[0].raw.bits == 100ULL &&
                     out.root_outgoing[0].list_items[1].raw.bits == 7ULL &&
                     out.root_outgoing[1].value.tag == NP_TAG_LIST && out.root_outgoing[1].list_len == 2u &&
                     out.root_outgoing[1].list_items[0].raw.bits == 100ULL &&
                     out.root_outgoing[1].list_items[1].raw.bits == 14ULL &&
                     out.root_incoming_count == 2u &&
                     out.root_incoming[0].value.tag == NP_TAG_LIST && out.root_incoming[0].list_len == 2u &&
                     out.root_incoming[0].list_items[1].text_len == 2u &&
                     memcmp(out.root_incoming[0].list_items[1].text_bytes, "ok", 2u) == 0 &&
                     out.root_incoming[1].value.tag == NP_TAG_INT && out.root_incoming[1].value.bits == 14ULL;
        char detail[512];
        snprintf(detail, sizeof(detail), "ok=%d out_cnt=%u in_cnt=%u err=%s",
                 ok ? 1 : 0, out.root_outgoing_count, out.root_incoming_count, diag.message);
        record_result("BLK3-HOST-REF", "HOST_REF(0x0B) + NPM2 external/journal API + .so demo.row -> [[100,7],[100,14]]",
                      match, detail);
        napp_vm_output_free(&out); napp_native_registry_free(&reg); free(buf); free(mb.data);
    }
}

/* ---------------- 6 Mandatory Block 3 Negative Security Tests ---------------- */

static void run_block3_negative_tests(void) {
    printf("\n=== 6 MANDATORY BLOCK 3 NEGATIVE SECURITY TESTS (EXACT ABI CODE + 0 SIDE EFFECTS) ===\n");

    /* (a) B3NEG-SHA256: SHA-256 mismatch rejects .so loading with NP_E_PERMISSION */
    {
        uint8_t digest[32];
        char bad_hex[65];
        bool hashed = napp_sha256_file("build/libnopen_std_native.so", digest);
        if (hashed) {
            napp_sha256_hex_format(digest, bad_hex);
            bad_hex[63] = (bad_hex[63] == '0') ? '1' : '0';
        }
        napp_native_registry_t reg;
        napp_native_registry_init(&reg);
        mvp_diag_t diag; memset(&diag, 0, sizeof(diag));
        bool rej = hashed && !napp_native_registry_load_so(&reg, "demo", "build/libnopen_std_native.so", bad_hex, NULL, &diag) &&
                   diag.abi_status == NP_E_PERMISSION && reg.count == 0u;
        char detail[512];
        snprintf(detail, sizeof(detail), "abi=%s reg_count=%u msg=%s",
                 np_status_name(diag.abi_status), reg.count, diag.message);
        record_result("B3NEG-SHA256", "SHA-256 mismatch rejects .so native plugin (E_PERMISSION)", rej, detail);
        napp_native_registry_free(&reg);
    }

    /* (b) B3NEG-SYMLINK: Symlink (TOCTOU / O_NOFOLLOW) rejects .so loading with NP_E_PERMISSION */
    {
        const char *sym_path = "build/test_symlink_native.so";
        unlink(sym_path);
        bool linked = (symlink("libnopen_std_native.so", sym_path) == 0);
        uint8_t digest[32]; char real_hex[65];
        bool hashed = napp_sha256_file("build/libnopen_std_native.so", digest);
        if (hashed) napp_sha256_hex_format(digest, real_hex);

        napp_native_registry_t reg;
        napp_native_registry_init(&reg);
        mvp_diag_t diag; memset(&diag, 0, sizeof(diag));
        bool rej = linked && hashed &&
                   !napp_native_registry_load_so(&reg, "demo", sym_path, real_hex, NULL, &diag) &&
                   diag.abi_status == NP_E_PERMISSION && reg.count == 0u;
        unlink(sym_path);
        char detail[512];
        snprintf(detail, sizeof(detail), "abi=%s reg_count=%u msg=%s",
                 np_status_name(diag.abi_status), reg.count, diag.message);
        record_result("B3NEG-SYMLINK", "Symlink .so rejected by O_NOFOLLOW TOCTOU guard (E_PERMISSION)", rej, detail);
        napp_native_registry_free(&reg);
    }

    /* (c) B3NEG-POLICY: Unallowlisted native provider + missing POLICY_REQUEST for HOST_REF -> NP_E_PERMISSION, 0 steps, 0 output */
    {
        napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
        napp_package_t pkg; napp_verified_t ver; napp_vm_output_t out_nat, out_pol; mvp_diag_t d_nat, d_pol;
        memset(&ver, 0, sizeof(ver)); memset(&out_nat, 0, sizeof(out_nat)); memset(&out_pol, 0, sizeof(out_pol));
        memset(&d_nat, 0, sizeof(d_nat)); memset(&d_pol, 0, sizeof(d_pol));
        napp_vm_opts_t deny_opts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, NULL, NULL };
        bool r_nat = napp_load_file("fixtures/13_block3_native_guard.app", &pkg, &d_nat) &&
                     napp_verify_package(&pkg, &vopts, &ver, &d_nat) &&
                     !napp_vm_run(&pkg, &ver, &deny_opts, &out_nat, &d_nat) &&
                     d_nat.abi_status == NP_E_PERMISSION &&
                     out_nat.steps_executed == 0ULL && out_nat.root_outgoing_count == 0u;
        napp_vm_output_free(&out_nat); napp_verified_free(&ver); napp_package_free(&pkg);

        static const uint8_t s0[] = "konsol", s1[] = "m", s2[] = "sys";
        synth_str_t strs[3] = { { s0, 6u }, { s1, 1u }, { s2, 3u } };
        synth_type_t types[2] = { { 8u, NAPP_NONE, NAPP_NONE }, { 9u, 0u, 2u } };
        synth_sig_t sigs[1] = { { 0u, 0u, NAPP_NONE, NAPP_NONE, 0u, NP_CONV_ORDINARY } };
        synth_policy_t pols[1] = { { 2u, 0u, NP_ROLE_ACCESS | NP_ROLE_READ, 1u } };
        napp_insn_t code[4] = {
            { NP_OP_HOST_REF, 0, 0, 0u, 0u, 0u },
            { NP_OP_READ,     0, 0, NP_ROLE_READ, 0u, 0u },
            { NP_OP_EMIT,     0, 0, 0u, 0u, 0u },
            { NP_OP_END,      0, 0, 0u, 0u, 0u }
        };
        synth_func_ex_t fn = { 1u, 0u, 0u, 1u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code, 4u };
        synth_pkg_spec_t sp = {
            false, 0u, 1u, strs, 3u, types, 2u, NULL, 0u, NULL, 0u, sigs, 1u,
            &fn, 1u, NULL, 0u, NULL, 0u, NULL, 0u, pols, 1u
        };
        size_t len = 0; uint8_t *buf = build_synth_pkg_ex(&sp, &len);
        bool r_pol = buf && run_synth_expect_vm_err_opts(buf, len, &deny_opts, NP_E_PERMISSION, false, 0u, &out_pol, &d_pol) &&
                     out_pol.steps_executed == 0ULL && out_pol.root_outgoing_count == 0u;
        char detail[220];
        snprintf(detail, sizeof(detail), "unallowlisted_native=%s(steps=%" PRIu64 ") missing_policy=%s(steps=%" PRIu64 ")",
                 np_status_name(d_nat.abi_status), out_nat.steps_executed,
                 np_status_name(d_pol.abi_status), out_pol.steps_executed);
        record_result("B3NEG-POLICY", "Missing allowlist or POLICY_REQUEST denied before PC 0 (E_PERMISSION, 0 side effects)",
                      r_nat && r_pol, detail);
        napp_vm_output_free(&out_pol); free(buf);
    }

    /* (d) B3NEG-REVOKED: O(1) capability revocation epoch invalidates HOST_REF and native provider mid-run (0 output) */
    {
        npm2_builder_t mb;
        npm2b_header(&mb, "revmod", 2u);
        /* sorted: "bump_nat" < "revoke_pol" */
        npm2b_str(&mb, "bump_nat");
        npm2b_u32(&mb, 0u); npm2b_u32(&mb, 0u); npm2b_u32(&mb, NP_TAG_RESULT);
        npm2b_str(&mb, "revoke_pol");
        npm2b_u32(&mb, 0u); npm2b_u32(&mb, 0u); npm2b_u32(&mb, NP_TAG_RESULT);
        npm2b_finalize(&mb);

        np_export_v1 exps[2] = {
            { (uint32_t)sizeof(np_export_v1), 0u, cb_test_bump_nat   },
            { (uint32_t)sizeof(np_export_v1), 1u, cb_test_revoke_pol }
        };
        np_module_v1 mod_desc = {
            (uint32_t)sizeof(np_module_v1), 1u, 1u, 2u, mb.data, (uint64_t)mb.len, exps
        };

        /* Subtest (1): Revoke HOST_REF policy epoch mid-run, then READ already-acquired handle -> NP_E_PERMISSION */
        g_test_pol_epoch = 10ULL;
        g_test_nat_epoch = 20ULL;
        napp_native_registry_t reg1; napp_native_registry_init(&reg1);
        mvp_diag_t d1; memset(&d1, 0, sizeof(d1));
        bool reg1_ok = napp_native_registry_register_static(&reg1, "revmod", &mod_desc, NULL, &d1);

        static const uint8_t s0[] = "bump_nat", s1[] = "konsol", s2[] = "m",
                             s3[] = "revmod", s4[] = "revoke_pol", s5[] = "sys";
        synth_str_t strs[6] = {
            { s0, 8u }, { s1, 6u }, { s2, 1u }, { s3, 6u }, { s4, 10u }, { s5, 3u }
        };
        synth_type_t types[2] = { { 8u, NAPP_NONE, NAPP_NONE }, { 9u, 1u, 5u } };
        synth_const_t consts[1] = { { NP_TAG_INT, 99ULL, NULL, 0u } };
        synth_sig_t sigs[1] = { { 0u, 0u, NAPP_NONE, NAPP_NONE, 0u, NP_CONV_ORDINARY } };
        synth_import_t imp_pol[1] = { { 2u, 3u, 4u, 0u } }; /* revmod.revoke_pol */
        synth_policy_t pols[1] = { { 5u, 1u, NP_ROLE_ACCESS | NP_ROLE_READ, 1u } };
        napp_insn_t code_pol[12] = {
            { NP_OP_CONST,       0, 0, 0u, 0u, 0u }, /* 99 */
            { NP_OP_EMIT,        0, 0, 0u, 0u, 0u }, /* staged emit must be discarded! */
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u },
            { NP_OP_HOST_REF,    0, 0, 0u, 0u, 0u }, /* acquires handle at epoch 10 */
            { NP_OP_BIND,        0, 0, 0u, 0u, 0u },
            { NP_OP_CALL_IMPORT, 0, 0, 0u, 0u, 0u }, /* bumps g_test_pol_epoch to 11 */
            { NP_OP_DROP,        0, 0, 0u, 0u, 0u },
            { NP_OP_LOCAL,       0, 0, 0u, 0u, 0u },
            { NP_OP_SLOT_REF,    0, 0, 0u, 0u, 0u },
            { NP_OP_READ,        0, 0, NP_ROLE_READ, 0u, 0u }, /* MUST fail O(1) epoch check! */
            { NP_OP_DROP,        0, 0, 0u, 0u, 0u },
            { NP_OP_END,         0, 0, 0u, 0u, 0u }
        };
        synth_func_ex_t fn_pol = { 2u, 0u, 1u, 2u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code_pol, 12u };
        synth_pkg_spec_t sp_pol = {
            false, 0u, 2u, strs, 6u, types, 2u, consts, 1u, NULL, 0u, sigs, 1u,
            &fn_pol, 1u, imp_pol, 1u, NULL, 0u, NULL, 0u, pols, 1u
        };
        size_t len_pol = 0; uint8_t *buf_pol = build_synth_pkg_ex(&sp_pol, &len_pol);
        napp_host_policy_grant_t grants[1] = { { "sys", "konsol", NP_ROLE_ACCESS | NP_ROLE_READ, &g_test_pol_epoch } };
        napp_vm_opts_t vm1 = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, grants, 1u, &reg1, NULL };
        napp_vm_output_t out1; memset(&out1, 0, sizeof(out1));
        bool r_pol_rev = reg1_ok && buf_pol &&
                         run_synth_expect_vm_err_opts(buf_pol, len_pol, &vm1, NP_E_PERMISSION, false, 0u, &out1, &d1) &&
                         out1.root_outgoing_count == 0u;

        /* Subtest (2): Revoke native provider epoch mid-run before second CALL_IMPORT -> NP_E_PERMISSION, 0 output */
        napp_native_registry_t reg2; napp_native_registry_init(&reg2);
        mvp_diag_t d2; memset(&d2, 0, sizeof(d2));
        bool reg2_ok = napp_native_registry_register_static(&reg2, "revmod", &mod_desc, &g_test_nat_epoch, &d2);
        synth_import_t imp_nat[1] = { { 2u, 3u, 0u, 0u } }; /* revmod.bump_nat */
        napp_insn_t code_nat[5] = {
            { NP_OP_CALL_IMPORT, 0, 0, 0u, 0u, 0u }, /* succeeds, emits 42, bumps g_test_nat_epoch to 21 */
            { NP_OP_DROP,         0, 0, 0u, 0u, 0u },
            { NP_OP_CALL_IMPORT, 0, 0, 0u, 0u, 0u }, /* MUST fail O(1) provider epoch check! */
            { NP_OP_DROP,         0, 0, 0u, 0u, 0u },
            { NP_OP_END,         0, 0, 0u, 0u, 0u }
        };
        synth_func_ex_t fn_nat = { 2u, 0u, 0u, 1u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code_nat, 5u };
        synth_pkg_spec_t sp_nat = {
            false, 0u, 2u, strs, 6u, types, 1u, NULL, 0u, NULL, 0u, sigs, 1u,
            &fn_nat, 1u, imp_nat, 1u, NULL, 0u, NULL, 0u, NULL, 0u
        };
        size_t len_nat = 0; uint8_t *buf_nat = build_synth_pkg_ex(&sp_nat, &len_nat);
        napp_vm_opts_t vm2 = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, &reg2, NULL };
        napp_vm_output_t out2; memset(&out2, 0, sizeof(out2));
        bool r_nat_rev = reg2_ok && buf_nat &&
                         run_synth_expect_vm_err_opts(buf_nat, len_nat, &vm2, NP_E_PERMISSION, false, 0u, &out2, &d2) &&
                         out2.root_outgoing_count == 0u && out2.root_incoming_count == 0u;

        char detail[240];
        snprintf(detail, sizeof(detail), "host_ref_revoked=%s(out=%u) provider_revoked=%s(in=%u)",
                 np_status_name(d1.abi_status), out1.root_outgoing_count,
                 np_status_name(d2.abi_status), out2.root_incoming_count);
        record_result("B3NEG-REVOKED", "Revoked capability epoch rejects HOST_REF & native call in O(1) (0 side effects)",
                      r_pol_rev && r_nat_rev, detail);
        napp_vm_output_free(&out1); napp_vm_output_free(&out2);
        napp_native_registry_free(&reg1); napp_native_registry_free(&reg2);
        free(buf_pol); free(buf_nat); free(mb.data);
    }

    /* (e) B3NEG-REENTER: Native VM reentrancy + cross-thread callback API denied (NP_E_PERMISSION, 0 output) */
    {
        npm2_builder_t mb;
        npm2b_header(&mb, "reent", 2u);
        npm2b_str(&mb, "reenter");
        npm2b_u32(&mb, 0u); npm2b_u32(&mb, 0u); npm2b_u32(&mb, NP_TAG_RESULT);
        npm2b_str(&mb, "xthread");
        npm2b_u32(&mb, 0u); npm2b_u32(&mb, 0u); npm2b_u32(&mb, NP_TAG_RESULT);
        npm2b_finalize(&mb);

        np_export_v1 exps[2] = {
            { (uint32_t)sizeof(np_export_v1), 0u, cb_test_reenter },
            { (uint32_t)sizeof(np_export_v1), 1u, cb_test_xthread }
        };
        np_module_v1 mod_desc = {
            (uint32_t)sizeof(np_module_v1), 1u, 1u, 2u, mb.data, (uint64_t)mb.len, exps
        };
        napp_native_registry_t reg; napp_native_registry_init(&reg);
        mvp_diag_t d_re, d_xt; memset(&d_re, 0, sizeof(d_re)); memset(&d_xt, 0, sizeof(d_xt));
        bool reg_ok = napp_native_registry_register_static(&reg, "reent", &mod_desc, NULL, &d_re);

        static const uint8_t s0[] = "m", s1[] = "reent", s2[] = "reenter", s3[] = "xthread";
        synth_str_t strs[4] = { { s0, 1u }, { s1, 5u }, { s2, 7u }, { s3, 7u } };
        synth_type_t types[1] = { { 8u, NAPP_NONE, NAPP_NONE } };
        synth_const_t consts[1] = { { NP_TAG_INT, 55ULL, NULL, 0u } };
        synth_sig_t sigs[1] = { { 0u, 0u, NAPP_NONE, NAPP_NONE, 0u, NP_CONV_ORDINARY } };
        napp_insn_t code[5] = {
            { NP_OP_CONST,       0, 0, 0u, 0u, 0u },
            { NP_OP_EMIT,        0, 0, 0u, 0u, 0u },
            { NP_OP_CALL_IMPORT, 0, 0, 0u, 0u, 0u },
            { NP_OP_DROP,         0, 0, 0u, 0u, 0u },
            { NP_OP_END,         0, 0, 0u, 0u, 0u }
        };
        synth_func_ex_t fn = { 0u, 0u, 0u, 1u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code, 5u };
        napp_vm_opts_t vm_opts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, &reg, NULL };

        synth_import_t imp_re[1] = { { 2u, 1u, 2u, 0u } };
        synth_pkg_spec_t sp_re = {
            false, 0u, 0u, strs, 4u, types, 1u, consts, 1u, NULL, 0u, sigs, 1u,
            &fn, 1u, imp_re, 1u, NULL, 0u, NULL, 0u, NULL, 0u
        };
        size_t len_re = 0; uint8_t *buf_re = build_synth_pkg_ex(&sp_re, &len_re);
        napp_vm_output_t out_re; memset(&out_re, 0, sizeof(out_re));
        g_reenter_inner_status = NP_OK;
        bool r_re = reg_ok && buf_re &&
                    run_synth_expect_vm_err_opts(buf_re, len_re, &vm_opts, NP_E_PERMISSION, false, 0u, &out_re, &d_re) &&
                    g_reenter_inner_status == NP_E_PERMISSION && out_re.root_outgoing_count == 0u;

        synth_import_t imp_xt[1] = { { 2u, 1u, 3u, 0u } };
        synth_pkg_spec_t sp_xt = {
            false, 0u, 0u, strs, 4u, types, 1u, consts, 1u, NULL, 0u, sigs, 1u,
            &fn, 1u, imp_xt, 1u, NULL, 0u, NULL, 0u, NULL, 0u
        };
        size_t len_xt = 0; uint8_t *buf_xt = build_synth_pkg_ex(&sp_xt, &len_xt);
        napp_vm_output_t out_xt; memset(&out_xt, 0, sizeof(out_xt));
        g_xthread_worker_status = NP_OK;
        bool r_xt = reg_ok && buf_xt &&
                    run_synth_expect_vm_err_opts(buf_xt, len_xt, &vm_opts, NP_E_PERMISSION, false, 0u, &out_xt, &d_xt) &&
                    g_xthread_worker_status == NP_E_PERMISSION && out_xt.root_outgoing_count == 0u;

        char detail[240];
        snprintf(detail, sizeof(detail), "reenter=%s(inner=%s,out=%u) xthread=%s(worker=%s,out=%u)",
                 np_status_name(d_re.abi_status), np_status_name(g_reenter_inner_status), out_re.root_outgoing_count,
                 np_status_name(d_xt.abi_status), np_status_name(g_xthread_worker_status), out_xt.root_outgoing_count);
        record_result("B3NEG-REENTER", "Native VM reentrancy & cross-thread API call denied (E_PERMISSION, 0 side effects)",
                      r_re && r_xt, detail);
        napp_vm_output_free(&out_re); napp_vm_output_free(&out_xt);
        napp_native_registry_free(&reg); free(buf_re); free(buf_xt); free(mb.data);
    }

    /* (f) B3NEG-BAD-RET: Native NaN / invalid tag / invalid status -> controlled abort, journal discarded, 0 side effects, 0 leaks */
    {
        npm2_builder_t mb;
        npm2b_header(&mb, "badmod", 3u);
        npm2b_str(&mb, "bad_code");
        npm2b_u32(&mb, 0u); npm2b_u32(&mb, 0u); npm2b_u32(&mb, NP_TAG_RESULT);
        npm2b_str(&mb, "bad_nan");
        npm2b_u32(&mb, 0u); npm2b_u32(&mb, 0u); npm2b_u32(&mb, NP_TAG_RESULT);
        npm2b_str(&mb, "bad_tag");
        npm2b_u32(&mb, 0u); npm2b_u32(&mb, 0u); npm2b_u32(&mb, NP_TAG_RESULT);
        npm2b_finalize(&mb);

        np_export_v1 exps[3] = {
            { (uint32_t)sizeof(np_export_v1), 0u, cb_test_bad_code },
            { (uint32_t)sizeof(np_export_v1), 1u, cb_test_bad_nan  },
            { (uint32_t)sizeof(np_export_v1), 2u, cb_test_bad_tag  }
        };
        np_module_v1 mod_desc = {
            (uint32_t)sizeof(np_module_v1), 1u, 1u, 3u, mb.data, (uint64_t)mb.len, exps
        };
        napp_native_registry_t reg; napp_native_registry_init(&reg);
        mvp_diag_t d_nan, d_tag, d_cod;
        memset(&d_nan, 0, sizeof(d_nan)); memset(&d_tag, 0, sizeof(d_tag)); memset(&d_cod, 0, sizeof(d_cod));
        bool reg_ok = napp_native_registry_register_static(&reg, "badmod", &mod_desc, NULL, &d_nan);

        static const uint8_t s0[] = "bad_code", s1[] = "bad_nan", s2[] = "bad_tag", s3[] = "badmod", s4[] = "m";
        synth_str_t strs[5] = { { s0, 8u }, { s1, 7u }, { s2, 7u }, { s3, 6u }, { s4, 1u } };
        synth_type_t types[1] = { { 8u, NAPP_NONE, NAPP_NONE } };
        synth_const_t consts[1] = { { NP_TAG_INT, 77ULL, NULL, 0u } };
        synth_sig_t sigs[1] = { { 0u, 0u, NAPP_NONE, NAPP_NONE, 0u, NP_CONV_ORDINARY } };
        napp_insn_t code[5] = {
            { NP_OP_CONST,       0, 0, 0u, 0u, 0u },
            { NP_OP_EMIT,        0, 0, 0u, 0u, 0u },
            { NP_OP_CALL_IMPORT, 0, 0, 0u, 0u, 0u },
            { NP_OP_DROP,         0, 0, 0u, 0u, 0u },
            { NP_OP_END,         0, 0, 0u, 0u, 0u }
        };
        synth_func_ex_t fn = { 4u, 0u, 0u, 1u, NP_FUNC_ROOT, NAPP_NONE, NAPP_NONE, code, 5u };
        napp_vm_opts_t vm_opts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u, NULL, 0u, &reg, NULL };

        synth_import_t imp_nan[1] = { { 2u, 3u, 1u, 0u } };
        synth_pkg_spec_t sp_nan = {
            false, 0u, 4u, strs, 5u, types, 1u, consts, 1u, NULL, 0u, sigs, 1u,
            &fn, 1u, imp_nan, 1u, NULL, 0u, NULL, 0u, NULL, 0u
        };
        size_t l_nan = 0; uint8_t *b_nan = build_synth_pkg_ex(&sp_nan, &l_nan);
        napp_vm_output_t o_nan; memset(&o_nan, 0, sizeof(o_nan));
        bool r_nan = reg_ok && b_nan &&
                     run_synth_expect_vm_err_opts(b_nan, l_nan, &vm_opts, NP_E_RANGE, false, 0u, &o_nan, &d_nan) &&
                     o_nan.root_outgoing_count == 0u && o_nan.root_incoming_count == 0u;

        synth_import_t imp_tag[1] = { { 2u, 3u, 2u, 0u } };
        synth_pkg_spec_t sp_tag = {
            false, 0u, 4u, strs, 5u, types, 1u, consts, 1u, NULL, 0u, sigs, 1u,
            &fn, 1u, imp_tag, 1u, NULL, 0u, NULL, 0u, NULL, 0u
        };
        size_t l_tag = 0; uint8_t *b_tag = build_synth_pkg_ex(&sp_tag, &l_tag);
        napp_vm_output_t o_tag; memset(&o_tag, 0, sizeof(o_tag));
        bool r_tag = reg_ok && b_tag &&
                     run_synth_expect_vm_err_opts(b_tag, l_tag, &vm_opts, NP_E_TYPE, false, 0u, &o_tag, &d_tag) &&
                     o_tag.root_outgoing_count == 0u && o_tag.root_incoming_count == 0u;

        synth_import_t imp_cod[1] = { { 2u, 3u, 0u, 0u } };
        synth_pkg_spec_t sp_cod = {
            false, 0u, 4u, strs, 5u, types, 1u, consts, 1u, NULL, 0u, sigs, 1u,
            &fn, 1u, imp_cod, 1u, NULL, 0u, NULL, 0u, NULL, 0u
        };
        size_t l_cod = 0; uint8_t *b_cod = build_synth_pkg_ex(&sp_cod, &l_cod);
        napp_vm_output_t o_cod; memset(&o_cod, 0, sizeof(o_cod));
        bool r_cod = reg_ok && b_cod &&
                     run_synth_expect_vm_err_opts(b_cod, l_cod, &vm_opts, NP_E_NATIVE, false, 0u, &o_cod, &d_cod) &&
                     o_cod.root_outgoing_count == 0u && o_cod.root_incoming_count == 0u;

        char detail[240];
        snprintf(detail, sizeof(detail), "nan=%s(out=0) bad_tag=%s(out=0) bad_code=%s(out=0)",
                 np_status_name(d_nan.abi_status), np_status_name(d_tag.abi_status), np_status_name(d_cod.abi_status));
        record_result("B3NEG-BAD-RET", "Native NaN/bad-tag/error discards journal with 0 side effects & 0 leaks",
                      r_nan && r_tag && r_cod, detail);
        napp_vm_output_free(&o_nan); napp_vm_output_free(&o_tag); napp_vm_output_free(&o_cod);
        napp_native_registry_free(&reg); free(b_nan); free(b_tag); free(b_cod); free(mb.data);
    }
}

int main(void) {
    printf("NS-RUNTIME-MVP-001 BLOK 3 C11 STANDALONE TEST SUITE\n");
    printf("===================================================\n");
    run_positive_tests();
    run_negative_tests();
    run_sec006_tests();
    run_block1_unit_tests();
    run_block1_negative_tests();
    run_block2_unit_tests();
    run_block2_negative_tests();
    run_block3_unit_tests();
    run_separate_native_test();
    run_block3_negative_tests();
    printf("\nSUMMARY: PASS=%d FAIL=%d BLOCKED=0 NOT_RUN=0 TOTAL=%d\n",
           g_pass, g_fail, g_pass + g_fail);
    return (g_fail == 0) ? 0 : 1;
}
