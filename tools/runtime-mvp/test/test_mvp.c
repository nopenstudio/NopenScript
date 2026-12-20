#include "napp_disasm.h"
#include "napp_loader.h"
#include "napp_verifier.h"
#include "napp_vm.h"

#include <inttypes.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static int g_pass = 0;
static int g_fail = 0;

static void record_result(const char *id, const char *desc, bool ok, const char *detail) {
    if (ok) {
        g_pass++;
        printf("[PASS] %-12s | %s | %s\n", id, desc, detail);
    } else {
        g_fail++;
        printf("[FAIL] %-12s | %s | %s\n", id, desc, detail);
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

/*
 * Helper for NEG-6 negative test cases ONLY:
 * Produces a mutated copy of 03_call_static.app with extra instructions inserted
 * into either FUNC[0] (at insert_pc) or FUNC[1] (at insert_pc), keeping NAPP
 * wire layout, FUNC ranges, JUMP/BR_FALSE targets, captureSitePc, and MAP valid
 * so that Pass 1 ABI verification SUCCEEDS and Pass 2 CALL_REF provenance prover
 * is genuinely exercised!
 */
static uint8_t *splice_03_negative_input(const uint8_t *base, size_t base_len,
                                         uint32_t target_func,
                                         uint32_t insert_gpc,
                                         const napp_insn_t *extra, uint32_t n_extra,
                                         size_t *out_len) {
    /*
     * 03_call_static.app layout:
     *   SEC 6 FUNC: off=640, len=80 (2 funcs)
     *   SEC 7 CODE: off=720, len=304 (19 insns)
     *   SEC 8 SRC:  off=1024, len=8 (1 src)
     *   SEC 9 MAP:  off=1032, len=608 (19 maps)
     *   SEC 10..13: off=1640, len=0
     */
    uint64_t func_off = sec_offset(base, NAPP_SEC_FUNC);
    uint64_t code_off = sec_offset(base, NAPP_SEC_CODE);
    uint64_t src_off  = sec_offset(base, NAPP_SEC_SOURCE);
    uint64_t map_off  = sec_offset(base, NAPP_SEC_MAP);
    uint32_t old_code_cnt = get_u32_le(base + 48u + (NAPP_SEC_CODE - 1u) * 32u + 4u);
    uint32_t new_code_cnt = old_code_cnt + n_extra;

    uint64_t new_code_len = (uint64_t)new_code_cnt * 16ULL;
    uint64_t new_src_off  = code_off + new_code_len; /* always 8-aligned */
    uint64_t new_map_off  = new_src_off + 8ULL;
    uint64_t new_map_len  = (uint64_t)new_code_cnt * 32ULL;
    uint64_t new_eof      = new_map_off + new_map_len;

    uint8_t *out = (uint8_t *)calloc(1u, (size_t)new_eof);
    if (!out) return NULL;

    /* Copy header..CODE start unchanged */
    memcpy(out, base, (size_t)code_off);

    /* Update header fileSize */
    put_u64_le(out + 16u, new_eof);

    /* Update directory entries 7..13 */
    put_u32_le(out + 48u + (NAPP_SEC_CODE - 1u) * 32u + 4u, new_code_cnt);
    put_u64_le(out + 48u + (NAPP_SEC_CODE - 1u) * 32u + 16u, new_code_len);

    put_u64_le(out + 48u + (NAPP_SEC_SOURCE - 1u) * 32u + 8u, new_src_off);

    put_u32_le(out + 48u + (NAPP_SEC_MAP - 1u) * 32u + 4u, new_code_cnt);
    put_u64_le(out + 48u + (NAPP_SEC_MAP - 1u) * 32u + 8u, new_map_off);
    put_u64_le(out + 48u + (NAPP_SEC_MAP - 1u) * 32u + 16u, new_map_len);

    for (uint32_t sid = NAPP_SEC_IMPORT; sid <= NAPP_SEC_POLICY_REQUEST; sid++) {
        put_u64_le(out + 48u + (sid - 1u) * 32u + 8u, new_eof);
    }

    /* Update FUNC[0] and FUNC[1] ranges and maxStack */
    uint32_t f0_cc = get_u32_le(base + func_off + 12u);
    uint32_t f1_cs = get_u32_le(base + func_off + 40u + 8u);
    uint32_t f1_cc = get_u32_le(base + func_off + 40u + 12u);
    uint32_t f1_cap = get_u32_le(base + func_off + 40u + 32u);
    if (target_func == 0u) {
        put_u32_le(out + func_off + 12u, f0_cc + n_extra);
        put_u32_le(out + func_off + 40u + 8u, f1_cs + n_extra);
        if (f1_cap >= insert_gpc) {
            put_u32_le(out + func_off + 40u + 32u, f1_cap + n_extra);
        }
    } else {
        put_u32_le(out + func_off + 40u + 12u, f1_cc + n_extra);
    }

    /* Write spliced CODE, relocating JUMP/BR_FALSE >= insert_gpc */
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

    /* Copy SOURCE */
    memcpy(out + new_src_off, base + src_off, 8u);

    /* Write MAP (copy span from insert_gpc for inserted instructions) */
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

/* ---------------- Positive Tests (Real CP27 Fixtures) ---------------- */

static void run_positive_tests(void) {
    printf("\n=== POSITIVE TESTS (4 REAL UNMODIFIED CP27 FIXTURES) ===\n");
    napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };
    napp_vm_opts_t vmopts = { NAPP_DEFAULT_MAX_STEPS, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u };

    /* POS-01: 01_arith_tut.app -> root outgoing [8], root incoming [] */
    {
        napp_package_t pkg;
        napp_verified_t ver;
        napp_vm_output_t out;
        mvp_diag_t diag;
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
            snprintf(detail, sizeof(detail), "root_outgoing=[%" PRId64 "] root_incoming=[] steps=%" PRIu64 " arena=%zu B",
                     out.root_outgoing_count ? (int64_t)out.root_outgoing[0].value.bits : -1,
                     out.steps_executed, out.arena_bytes_used);
        } else {
            snprintf(detail, sizeof(detail), "abi=%s proto=%s msg=%s",
                     np_status_name(diag.abi_status), mvp_proto_diag_name(diag.proto_diag), diag.message);
        }
        record_result("POS-01", "01_arith_tut.app (expected root outgoing [8])", match, detail);
        if (ok) napp_vm_output_free(&out);
        if (ver.proven_call_targets) napp_verified_free(&ver);
        napp_package_free(&pkg);
    }

    /* POS-02: 02_branch_loop.app -> root outgoing [1], root incoming [] */
    {
        napp_package_t pkg;
        napp_verified_t ver;
        napp_vm_output_t out;
        mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver));
        memset(&out, 0, sizeof(out));
        bool ok = napp_load_file("fixtures/02_branch_loop.app", &pkg, &diag) &&
                  napp_verify_package(&pkg, &vopts, &ver, &diag) &&
                  napp_vm_run(&pkg, &ver, &vmopts, &out, &diag);
        bool match = ok && out.completed &&
                     out.root_outgoing_count == 1u &&
                     out.root_outgoing[0].value.tag == NP_TAG_INT &&
                     (int64_t)out.root_outgoing[0].value.bits == 1 &&
                     out.root_incoming_count == 0u;
        char detail[384];
        if (ok) {
            snprintf(detail, sizeof(detail), "root_outgoing=[%" PRId64 "] root_incoming=[] steps=%" PRIu64 " arena=%zu B",
                     out.root_outgoing_count ? (int64_t)out.root_outgoing[0].value.bits : -1,
                     out.steps_executed, out.arena_bytes_used);
        } else {
            snprintf(detail, sizeof(detail), "abi=%s proto=%s msg=%s",
                     np_status_name(diag.abi_status), mvp_proto_diag_name(diag.proto_diag), diag.message);
        }
        record_result("POS-02", "02_branch_loop.app (expected root outgoing [1])", match, detail);
        napp_vm_output_free(&out);
        napp_verified_free(&ver);
        napp_package_free(&pkg);
    }

    /* POS-03: 03_call_static.app -> proven CALL_REF, callee outgoing [7], root incoming [7], root outgoing [] */
    {
        napp_package_t pkg;
        napp_verified_t ver;
        napp_vm_output_t out;
        mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver));
        memset(&out, 0, sizeof(out));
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
                     out.callees[0].func_idx == 1u &&
                     out.callees[0].outgoing_count == 1u &&
                     out.callees[0].outgoing[0].value.tag == NP_TAG_INT &&
                     (int64_t)out.callees[0].outgoing[0].value.bits == 7 &&
                     out.callees[0].outgoing[0].seq == out.root_incoming[0].seq;
        char detail[384];
        if (ran) {
            snprintf(detail, sizeof(detail),
                     "CALL_REF(0x42) proven FUNC[1] slot=0; callee_out=[%" PRId64 "] root_in=[%" PRId64 "] (shared seq=%" PRIu64 ") root_out=[] steps=%" PRIu64,
                     out.callees[0].outgoing[0].value.bits,
                     out.root_incoming[0].value.bits,
                     out.root_incoming[0].seq,
                     out.steps_executed);
        } else {
            snprintf(detail, sizeof(detail), "abi=%s proto=%s msg=%s",
                     np_status_name(diag.abi_status), mvp_proto_diag_name(diag.proto_diag), diag.message);
        }
        record_result("POS-03", "03_call_static.app (CALL_REF 0x42 proven; callee [7], root_in [7], root_out [])", match, detail);
        napp_vm_output_free(&out);
        napp_verified_free(&ver);
        napp_package_free(&pkg);
    }

    /* POS-04: 04_unsupported_guard.app -> ABI valid, MUST reject pre-execution with E_UNSUPPORTED_MVP */
    {
        napp_package_t pkg;
        napp_verified_t ver_abi, ver_mvp;
        mvp_diag_t diag_abi, diag_mvp;
        memset(&ver_abi, 0, sizeof(ver_abi));
        memset(&ver_mvp, 0, sizeof(ver_mvp));
        bool loaded = napp_load_file("fixtures/04_unsupported_guard.app", &pkg, &diag_abi);
        napp_verify_opts_t abi_only = { NAPP_DEFAULT_VERIFY_BUDGET, false };
        bool abi_ok = loaded && napp_verify_package(&pkg, &abi_only, &ver_abi, &diag_abi);
        bool mvp_rejected = loaded && !napp_verify_package(&pkg, &vopts, &ver_mvp, &diag_mvp);
        bool match = abi_ok && mvp_rejected &&
                     diag_mvp.proto_diag == MVP_PROTO_UNSUPPORTED_MVP &&
                     !ver_mvp.mvp_admitted;
        char detail[384];
        snprintf(detail, sizeof(detail), "abi_pass1=%s mvp_pass2=%s at pc=%u (%s)",
                 abi_ok ? "OK" : "FAIL",
                 mvp_proto_diag_name(diag_mvp.proto_diag),
                 diag_mvp.pc, diag_mvp.message);
        record_result("POS-04", "04_unsupported_guard.app (pre-execution E_UNSUPPORTED_MVP refusal, 0 steps)", match, detail);
        napp_verified_free(&ver_abi);
        napp_verified_free(&ver_mvp);
        napp_package_free(&pkg);
    }
}

/* ---------------- 8 Mandatory Negative Test Cases (Section F) ---------------- */

static void run_negative_tests(void) {
    printf("\n=== 8 MANDATORY NEGATIVE TEST CASES (MUTATED INPUTS ONLY) ===\n");
    size_t len01 = 0, len02 = 0, len03 = 0;
    uint8_t *raw01 = read_all("fixtures/01_arith_tut.app", &len01);
    uint8_t *raw02 = read_all("fixtures/02_branch_loop.app", &len02);
    uint8_t *raw03 = read_all("fixtures/03_call_static.app", &len03);
    if (!raw01 || !raw02 || !raw03) {
        record_result("NEG-SETUP", "Load fixture bytes for negative mutations", false, "Missing fixture file");
        free(raw01); free(raw02); free(raw03);
        return;
    }

    napp_verify_opts_t vopts = { NAPP_DEFAULT_VERIFY_BUDGET, true };

    /* NEG-1: Invalid magic or ABI major/minor version */
    {
        uint8_t *m = (uint8_t *)malloc(len01);
        napp_package_t pkg;
        mvp_diag_t d1, d2, d3;

        memcpy(m, raw01, len01);
        m[0] = 'X'; /* bad magic */
        bool r1 = !napp_load_bytes(m, len01, &pkg, &d1) && d1.abi_status == NP_E_FORMAT;

        memcpy(m, raw01, len01);
        put_u16_le(m + 4, 2u); /* major=2 */
        bool r2 = !napp_load_bytes(m, len01, &pkg, &d2) && d2.abi_status == NP_E_FORMAT;

        memcpy(m, raw01, len01);
        put_u16_le(m + 6, 0u); /* minor=0 */
        bool r3 = !napp_load_bytes(m, len01, &pkg, &d3) && d3.abi_status == NP_E_FORMAT;

        char detail[200];
        snprintf(detail, sizeof(detail), "magic=%s major2=%s minor0=%s",
                 np_status_name(d1.abi_status), np_status_name(d2.abi_status), np_status_name(d3.abi_status));
        record_result("NEG-1", "Invalid magic or ABI major/minor version", r1 && r2 && r3, detail);
        free(m);
    }

    /* NEG-2: Nonzero header, section, or opcode reserved/flag fields */
    {
        uint8_t *m = (uint8_t *)malloc(len01);
        napp_package_t pkg;
        mvp_diag_t d1, d2, d3, d4;

        memcpy(m, raw01, len01);
        put_u32_le(m + 40, 1u); /* header flags */
        bool r1 = !napp_load_bytes(m, len01, &pkg, &d1) && d1.abi_status == NP_E_FORMAT;

        memcpy(m, raw01, len01);
        put_u16_le(m + 48 + 2, 1u); /* section 1 flags */
        bool r2 = !napp_load_bytes(m, len01, &pkg, &d2) && d2.abi_status == NP_E_FORMAT;

        memcpy(m, raw01, len01);
        put_u32_le(m + 48 + 28, 1u); /* section 1 reserved */
        bool r3 = !napp_load_bytes(m, len01, &pkg, &d3) && d3.abi_status == NP_E_FORMAT;

        memcpy(m, raw01, len01);
        uint64_t coff = sec_offset(raw01, NAPP_SEC_CODE);
        m[coff + 1] = 1u; /* CODE[0] flags = 1 */
        bool r4 = !napp_load_bytes(m, len01, &pkg, &d4) && d4.abi_status == NP_E_FORMAT;

        char detail[200];
        snprintf(detail, sizeof(detail), "hdr_flg=%s sec_flg=%s sec_rsv=%s op_flg=%s",
                 np_status_name(d1.abi_status), np_status_name(d2.abi_status),
                 np_status_name(d3.abi_status), np_status_name(d4.abi_status));
        record_result("NEG-2", "Nonzero header/section/opcode reserved or flag fields", r1 && r2 && r3 && r4, detail);
        free(m);
    }

    /* NEG-3: Section offset/length overflow, overlap, bad canonical padding/alignment */
    {
        uint8_t *m = (uint8_t *)malloc(len01);
        napp_package_t pkg;
        mvp_diag_t d1, d2, d3, d4;

        /* 3a: u64 overflow in section 1 offset */
        memcpy(m, raw01, len01);
        put_u64_le(m + 48 + 8, 0xFFFFFFFFFFFFFFF8ULL);
        bool r1 = !napp_load_bytes(m, len01, &pkg, &d1) && d1.abi_status == NP_E_FORMAT;

        /* 3b: section 2 overlaps section 1 */
        memcpy(m, raw01, len01);
        put_u64_le(m + 48 + 32 + 8, 464ULL);
        bool r2 = !napp_load_bytes(m, len01, &pkg, &d2) && d2.abi_status == NP_E_FORMAT;

        /* 3c: nonzero canonical padding byte between STR (end=498) and TYPE (start=504) */
        memcpy(m, raw01, len01);
        m[498] = 0xAAu;
        bool r3 = !napp_load_bytes(m, len01, &pkg, &d3) && d3.abi_status == NP_E_FORMAT;

        /* 3d: truncated file (fileSize != EOF) */
        memcpy(m, raw01, len01);
        bool r4 = !napp_load_bytes(m, len01 - 1u, &pkg, &d4) && d4.abi_status == NP_E_FORMAT;

        char detail[200];
        snprintf(detail, sizeof(detail), "overflow=%s overlap=%s bad_pad=%s trunc=%s",
                 np_status_name(d1.abi_status), np_status_name(d2.abi_status),
                 np_status_name(d3.abi_status), np_status_name(d4.abi_status));
        record_result("NEG-3", "Section offset overflow, overlap, bad padding/alignment, EOF", r1 && r2 && r3 && r4, detail);
        free(m);
    }

    /* NEG-4: Invalid branch/CFG target or out-of-function jump */
    {
        uint8_t *m = (uint8_t *)malloc(len03);
        napp_package_t pkg;
        napp_verified_t ver;
        mvp_diag_t d1, d2;

        /* 4a: JUMP outside CODE bounds (target PC 99) */
        memcpy(m, raw03, len03);
        uint64_t coff = sec_offset(raw03, NAPP_SEC_CODE);
        put_u32_le(m + coff + 3u * 16u + 4u, 99u);
        bool l1 = napp_load_bytes(m, len03, &pkg, &d1);
        bool r1 = l1 && !napp_verify_package(&pkg, &vopts, &ver, &d1) && d1.abi_status == NP_E_VERIFY;
        if (l1) napp_package_free(&pkg);

        /* 4b: Cross-function JUMP from FUNC[0] PC 3 into FUNC[1] PC 16 */
        memcpy(m, raw03, len03);
        put_u32_le(m + coff + 3u * 16u + 4u, 16u);
        bool l2 = napp_load_bytes(m, len03, &pkg, &d2);
        bool r2 = l2 && !napp_verify_package(&pkg, &vopts, &ver, &d2) && d2.abi_status == NP_E_VERIFY;
        if (l2) napp_package_free(&pkg);

        char detail[200];
        snprintf(detail, sizeof(detail), "oob_jump=%s cross_func_jump=%s",
                 np_status_name(d1.abi_status), np_status_name(d2.abi_status));
        record_result("NEG-4", "Invalid branch target and out-of-function jump", r1 && r2, detail);
        free(m);
    }

    /* NEG-5: Typed stack underflow, V/L/A mismatch, and incompatible control-flow join */
    {
        uint8_t *m1 = (uint8_t *)malloc(len01);
        uint8_t *m2 = (uint8_t *)malloc(len02);
        uint8_t *m3 = (uint8_t *)malloc(len03);
        napp_package_t pkg;
        napp_verified_t ver;
        mvp_diag_t d1, d2, d3, d4;

        /* 5a: Stack underflow (DROP at PC 0) */
        memcpy(m1, raw01, len01);
        uint64_t c01 = sec_offset(raw01, NAPP_SEC_CODE);
        m1[c01 + 0] = NP_OP_DROP;
        put_u32_le(m1 + c01 + 4, 0u);
        bool l1 = napp_load_bytes(m1, len01, &pkg, &d1);
        bool r1 = l1 && !napp_verify_package(&pkg, &vopts, &ver, &d1) && d1.abi_status == NP_E_VERIFY;
        if (l1) napp_package_free(&pkg);

        /* 5b: V/L mismatch (READ X=2 at PC 1 receiving L from LOCAL at PC 0) */
        memcpy(m1, raw01, len01);
        m1[c01 + 16] = NP_OP_READ;
        put_u32_le(m1 + c01 + 16 + 4, NP_ROLE_READ);
        bool l2 = napp_load_bytes(m1, len01, &pkg, &d2);
        bool r2 = l2 && !napp_verify_package(&pkg, &vopts, &ver, &d2) && d2.abi_status == NP_E_VERIFY;
        if (l2) napp_package_free(&pkg);

        /* 5c: V/A mismatch (replace MAKE_ARG at PC 12 in 03 with NOP so CALL_REF sees V instead of A) */
        memcpy(m3, raw03, len03);
        uint64_t c03 = sec_offset(raw03, NAPP_SEC_CODE);
        m3[c03 + 12u * 16u] = NP_OP_NOP;
        put_u32_le(m3 + c03 + 12u * 16u + 4u, 0u);
        bool l3 = napp_load_bytes(m3, len03, &pkg, &d3);
        bool r3 = l3 && !napp_verify_package(&pkg, &vopts, &ver, &d3) && d3.abi_status == NP_E_VERIFY;
        if (l3) napp_package_free(&pkg);

        /* 5d: Incompatible CFG join (BR_FALSE at PC 2 in 02 targets PC 5 expecting [L] with []) */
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

    /* NEG-6: Unknown opcode, unsupported opcode, and captured/mutable/side-effect CALL_REF */
    {
        napp_package_t pkg;
        napp_verified_t ver_abi, ver_mvp;
        mvp_diag_t d_unk, d_mut, d_cap, d_taint;

        /* 6a: Unknown opcode 0xFE -> E_FORMAT */
        uint8_t *m1 = (uint8_t *)malloc(len01);
        memcpy(m1, raw01, len01);
        m1[sec_offset(raw01, NAPP_SEC_CODE)] = 0xFEu;
        bool r_unk = !napp_load_bytes(m1, len01, &pkg, &d_unk) && d_unk.abi_status == NP_E_FORMAT;
        free(m1);

        /* 6b: Mutable CALL_REF (insert LOCAL 0; CONST 0; BIND before SLOT_REF at PC 7 in 03) */
        napp_insn_t bind_insns[3] = {
            { NP_OP_LOCAL, 0, 0, 0u, 0u, 0u },
            { NP_OP_CONST, 0, 0, 0u, 0u, 0u },
            { NP_OP_BIND,  0, 0, 0u, 0u, 0u }
        };
        size_t mlen = 0;
        uint8_t *m_mut = splice_03_negative_input(raw03, len03, 0u, 7u, bind_insns, 3u, &mlen);
        bool l_mut = m_mut && napp_load_bytes(m_mut, mlen, &pkg, &d_mut);
        napp_verify_opts_t abi_only = { NAPP_DEFAULT_VERIFY_BUDGET, false };
        bool abi_mut = l_mut && napp_verify_package(&pkg, &abi_only, &ver_abi, &d_mut);
        if (abi_mut) napp_verified_free(&ver_abi);
        bool r_mut = abi_mut && !napp_verify_package(&pkg, &vopts, &ver_mvp, &d_mut) &&
                     d_mut.proto_diag == MVP_PROTO_UNSUPPORTED_MVP;
        if (l_mut) napp_package_free(&pkg);
        free(m_mut);

        /* 6c: Captured CALL_REF (insert LOCAL 0, depth=1; IS_INIT; DROP into FUNC[1] at PC 16) */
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

        /* 6d: Side-effect between SLOT_REF and CALL_REF (replace PC 9 MARK_SPAN with REPEAT_MARK) */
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

        char detail[220];
        snprintf(detail, sizeof(detail), "unk0xFE=%s mutable_call=%s captured_call=%s tainted_call=%s",
                 np_status_name(d_unk.abi_status),
                 mvp_proto_diag_name(d_mut.proto_diag),
                 mvp_proto_diag_name(d_cap.proto_diag),
                 mvp_proto_diag_name(d_taint.proto_diag));
        record_result("NEG-6", "Unknown opcode + mutable/captured/tainted CALL_REF pre-exec refusal",
                      r_unk && r_mut && r_cap && r_taint, detail);
    }

    /* NEG-7: Infinite repeating loop -> instruction budget exhaustion with ZERO visible output */
    {
        uint8_t *m = (uint8_t *)malloc(len02);
        memcpy(m, raw02, len02);
        /* Mutate 02_branch_loop.app PC 10: CONST 1 (val 0) -> CONST 0 (val 1), forcing infinite REPEAT+EMIT */
        uint64_t c02 = sec_offset(raw02, NAPP_SEC_CODE);
        put_u32_le(m + c02 + 10u * 16u + 4u, 0u);

        napp_package_t pkg;
        napp_verified_t ver;
        napp_vm_output_t out;
        mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver));
        memset(&out, 0, sizeof(out));

        bool loaded = napp_load_bytes(m, len02, &pkg, &diag);
        bool verified = loaded && napp_verify_package(&pkg, &vopts, &ver, &diag);
        napp_vm_opts_t vm_opts = { 2000ULL, NAPP_DEFAULT_MAX_ARENA_BYTES, 256u };
        bool aborted = verified && !napp_vm_run(&pkg, &ver, &vm_opts, &out, &diag);
        bool match = aborted &&
                     diag.abi_status == NP_E_STOP &&
                     diag.proto_diag == MVP_PROTO_TIMEOUT &&
                     !out.completed &&
                     out.root_outgoing_count == 0u &&
                     out.root_incoming_count == 0u &&
                     out.steps_executed == 2000ULL;
        char detail[220];
        snprintf(detail, sizeof(detail), "abi=%s proto=%s steps=%" PRIu64 " visible_out=%u",
                 np_status_name(diag.abi_status), mvp_proto_diag_name(diag.proto_diag),
                 out.steps_executed, out.root_outgoing_count);
        record_result("NEG-7", "Infinite repeat budget exhaustion (E_STOP/E_TIMEOUT, 0 visible output)", match, detail);
        napp_vm_output_free(&out);
        napp_verified_free(&ver);
        if (loaded) napp_package_free(&pkg);
        free(m);
    }

    /* NEG-8: Bounded arena/heap exhaustion with ZERO visible output */
    {
        uint8_t *m = (uint8_t *)malloc(len02);
        memcpy(m, raw02, len02);
        /* Infinite repeat+EMIT under tight 64 KiB arena and large step limit -> deterministic arena OOM */
        uint64_t c02 = sec_offset(raw02, NAPP_SEC_CODE);
        put_u32_le(m + c02 + 10u * 16u + 4u, 0u);

        napp_package_t pkg;
        napp_verified_t ver;
        napp_vm_output_t out;
        mvp_diag_t diag;
        memset(&ver, 0, sizeof(ver));
        memset(&out, 0, sizeof(out));

        bool loaded = napp_load_bytes(m, len02, &pkg, &diag);
        bool verified = loaded && napp_verify_package(&pkg, &vopts, &ver, &diag);
        napp_vm_opts_t vm_opts = { 100000ULL, 65536u, 32u };
        bool aborted = verified && !napp_vm_run(&pkg, &ver, &vm_opts, &out, &diag);
        bool match = aborted &&
                     diag.abi_status == NP_E_RESOURCE &&
                     diag.proto_diag == MVP_PROTO_OOM &&
                     !out.completed &&
                     out.root_outgoing_count == 0u &&
                     out.root_incoming_count == 0u &&
                     out.steps_executed > 0ULL &&
                     out.steps_executed < 100000ULL;
        char detail[220];
        snprintf(detail, sizeof(detail), "abi=%s proto=%s steps=%" PRIu64 " arena=%zu/65536 B visible_out=%u",
                 np_status_name(diag.abi_status), mvp_proto_diag_name(diag.proto_diag),
                 out.steps_executed, out.arena_bytes_used, out.root_outgoing_count);
        record_result("NEG-8", "Bounded arena/heap OOM mid-run (E_RESOURCE/E_OOM, 0 visible output)", match, detail);
        napp_vm_output_free(&out);
        napp_verified_free(&ver);
        if (loaded) napp_package_free(&pkg);
        free(m);
    }

    free(raw01);
    free(raw02);
    free(raw03);
}

int main(void) {
    printf("NS-RUNTIME-MVP-001 C11 STANDALONE TEST SUITE\n");
    printf("============================================\n");
    run_positive_tests();
    run_negative_tests();
    printf("\nSUMMARY: PASS=%d FAIL=%d BLOCKED=0 NOT_RUN=0 TOTAL=%d\n",
           g_pass, g_fail, g_pass + g_fail);
    return (g_fail == 0) ? 0 : 1;
}
