#ifndef _WIN32
#define _POSIX_C_SOURCE 200809L
#endif

#include "nopen_embed.h"
#include "napp_common.h"
#include "napp_native.h"

#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#else
#include <pthread.h>
#include <sched.h>
#endif

typedef struct {
    char   stdout_buf[4096];
    size_t stdout_len;
    int    stdout_calls;

    char   tut_items[32][128];
    uint32_t tut_tags[32];
    int    tut_count;

    int    error_calls;
    int    last_err_status;
    char   last_err_msg[256];

    const char *stdin_reply;
    int    stdin_calls;

    atomic_bool *signal_on_stdout;
} embed_capture_t;

static void cb_stdout(void *ud, const uint8_t *utf8, size_t len) {
    embed_capture_t *c = (embed_capture_t *)ud;
    c->stdout_calls++;
    if (c->stdout_len + len + 2u < sizeof(c->stdout_buf)) {
        if (len > 0u) memcpy(c->stdout_buf + c->stdout_len, utf8, len);
        c->stdout_len += len;
        c->stdout_buf[c->stdout_len++] = '\n';
        c->stdout_buf[c->stdout_len] = '\0';
    }
    if (c->signal_on_stdout) {
        atomic_store_explicit(c->signal_on_stdout, true, memory_order_release);
    }
}

static void cb_tut(void *ud, uint32_t tag, const uint8_t *utf8, size_t len, uint64_t seq) {
    (void)seq;
    embed_capture_t *c = (embed_capture_t *)ud;
    if (c->tut_count < 32) {
        size_t n = len < 127u ? len : 127u;
        memcpy(c->tut_items[c->tut_count], utf8, n);
        c->tut_items[c->tut_count][n] = '\0';
        c->tut_tags[c->tut_count] = tag;
        c->tut_count++;
    }
}

static void cb_error(void *ud, int abi_status, uint32_t fi, uint32_t pc, const char *msg) {
    (void)fi;
    (void)pc;
    embed_capture_t *c = (embed_capture_t *)ud;
    c->error_calls++;
    c->last_err_status = abi_status;
    snprintf(c->last_err_msg, sizeof(c->last_err_msg), "%s", msg ? msg : "");
}

static size_t cb_stdin(void *ud, uint8_t *buf, size_t cap) {
    embed_capture_t *c = (embed_capture_t *)ud;
    c->stdin_calls++;
    if (!c->stdin_reply) return 0u;
    size_t n = strlen(c->stdin_reply);
    if (n > cap) n = cap;
    memcpy(buf, c->stdin_reply, n);
    return n;
}

static uint8_t *read_all_file(const char *path, size_t *out_len) {
    FILE *f = fopen(path, "rb");
    if (!f) return NULL;
    if (fseek(f, 0, SEEK_END) != 0) { fclose(f); return NULL; }
    long sz = ftell(f);
    if (sz <= 0) { fclose(f); return NULL; }
    if (fseek(f, 0, SEEK_SET) != 0) { fclose(f); return NULL; }
    uint8_t *buf = (uint8_t *)malloc((size_t)sz);
    if (!buf) { fclose(f); return NULL; }
    if (fread(buf, 1u, (size_t)sz, f) != (size_t)sz) {
        free(buf);
        fclose(f);
        return NULL;
    }
    fclose(f);
    *out_len = (size_t)sz;
    return buf;
}

/* Helpers to build a canonical ABI 1.1 .app exercising satir_oku + yazdır + sayı_yazdır + yazıya_çevir */
typedef struct {
    uint8_t *buf;
    size_t   len;
    size_t   cap;
} wbuf_t;

static void wb_put(wbuf_t *w, const void *data, size_t n) {
    if (w->len + n > w->cap) {
        size_t nc = w->cap ? w->cap * 2u : 512u;
        while (nc < w->len + n) nc *= 2u;
        w->buf = (uint8_t *)realloc(w->buf, nc);
        w->cap = nc;
    }
    memcpy(w->buf + w->len, data, n);
    w->len += n;
}
static void wb_u16(wbuf_t *w, uint16_t v) { uint8_t b[2] = { (uint8_t)v, (uint8_t)(v >> 8) }; wb_put(w, b, 2); }
static void wb_u32(wbuf_t *w, uint32_t v) {
    uint8_t b[4] = { (uint8_t)v, (uint8_t)(v >> 8), (uint8_t)(v >> 16), (uint8_t)(v >> 24) };
    wb_put(w, b, 4);
}
static void wb_u64(wbuf_t *w, uint64_t v) { wb_u32(w, (uint32_t)v); wb_u32(w, (uint32_t)(v >> 32)); }
static void wb_align8(wbuf_t *w) { while ((w->len & 7u) != 0u) { uint8_t z = 0; wb_put(w, &z, 1); } }
static void wb_ins(wbuf_t *w, uint32_t op, uint32_t x, uint32_t y, uint32_t z) {
    wb_u32(w, op); wb_u32(w, x); wb_u32(w, y); wb_u32(w, z);
}

static uint8_t *build_io_embed_app(size_t *out_len) {
    /* Sorted STR table:
     * 0: "demo"
     * 1: "embed.ns"
     * 2: "main"
     * 3: "satir_oku"
     * 4: "sayı_yazdır"
     * 5: "yazdır"
     * 6: "yazıya_çevir"
     */
    const char *strs[7] = { "demo", "embed.ns", "main", "satıroku", "sayıyazdır", "yazdır", "yazıyaçevir" };
    wbuf_t sec[13];
    memset(sec, 0, sizeof(sec));
    uint32_t cnt[13] = {0};
    const uint32_t strides[13] = { 0, 16, 0, 16, 24, 40, 16, 8, 32, 24, 8, 12, 16 };

    /* SEC 1 STR */
    cnt[0] = 7;
    for (int i = 0; i < 7; i++) {
        uint32_t sl = (uint32_t)strlen(strs[i]);
        wb_u32(&sec[0], sl);
        wb_put(&sec[0], strs[i], sl);
    }
    /* SEC 2 TYPE: 0=INT(1), 1=TEXT(5), 2=RESULT(8) */
    cnt[1] = 3;
    wb_u32(&sec[1], 1); wb_u32(&sec[1], NAPP_NONE); wb_u32(&sec[1], NAPP_NONE); wb_u32(&sec[1], 0);
    wb_u32(&sec[1], 5); wb_u32(&sec[1], NAPP_NONE); wb_u32(&sec[1], NAPP_NONE); wb_u32(&sec[1], 0);
    wb_u32(&sec[1], 8); wb_u32(&sec[1], NAPP_NONE); wb_u32(&sec[1], NAPP_NONE); wb_u32(&sec[1], 0);

    /* SEC 3 CONST: 0=INT(1), 1=INT(42), 2=INT(77) (kind = 1 -> INT) */
    cnt[2] = 3;
    int64_t cvals[3] = { 1, 42, 77 };
    for (int i = 0; i < 3; i++) {
        wb_u32(&sec[2], 1); wb_u32(&sec[2], 8);
        wb_u64(&sec[2], (uint64_t)cvals[i]);
    }

    /* SEC 4 PARAM: 0=(INT, Read, VALUE), 1=(TEXT, Read, VALUE) */
    cnt[3] = 2;
    wb_u32(&sec[3], 0); wb_u32(&sec[3], NP_ROLE_READ); wb_u32(&sec[3], NP_MODE_VALUE); wb_u32(&sec[3], 0);
    wb_u32(&sec[3], 1); wb_u32(&sec[3], NP_ROLE_READ); wb_u32(&sec[3], NP_MODE_VALUE); wb_u32(&sec[3], 0);

    /* SEC 5 SIG: (first_param, explicit_count, destination_param, receiver_param, result_type, convention)
     * 0: () -> Result
     * 1: (INT Read) -> Result
     * 2: (TEXT Read) -> Result
     */
    cnt[4] = 3;
    wb_u32(&sec[4], 0); wb_u32(&sec[4], 0); wb_u32(&sec[4], NAPP_NONE); wb_u32(&sec[4], NAPP_NONE); wb_u32(&sec[4], 2); wb_u32(&sec[4], 0);
    wb_u32(&sec[4], 0); wb_u32(&sec[4], 1); wb_u32(&sec[4], NAPP_NONE); wb_u32(&sec[4], NAPP_NONE); wb_u32(&sec[4], 2); wb_u32(&sec[4], 0);
    wb_u32(&sec[4], 1); wb_u32(&sec[4], 1); wb_u32(&sec[4], NAPP_NONE); wb_u32(&sec[4], NAPP_NONE); wb_u32(&sec[4], 2); wb_u32(&sec[4], 0);

    /* SEC 7 CODE:
     * 0: CALL_IMPORT 0 (satir_oku), sig=0
     * 1: CONST 0 (1)
     * 2: SELECT 1              -> text from stdin callback
     * 3: MAKE_ARG Read(2)
     * 4: CALL_IMPORT 2 (yazdır), sig=2  -> calls on_stdout(stdin_reply)
     * 5: CONST 0 (1)
     * 6: SELECT 1              -> "LOG:<stdin_reply>"
     * 7: EMIT
     * 8: CONST 1 (42)
     * 9: MAKE_ARG Read(2)
     * 10: CALL_IMPORT 1 (sayı_yazdır), sig=1 -> calls on_stdout("42")
     * 11: DROP
     * 12: CONST 2 (77)
     * 13: MAKE_ARG Read(2)
     * 14: CALL_IMPORT 3 (yazıya_çevir), sig=1 -> emits "77"
     * 15: CONST 0 (1)
     * 16: SELECT 1
     * 17: EMIT
     * 18: END
     */
    cnt[6] = 19;
    wb_ins(&sec[6], NP_OP_CALL_IMPORT, 0, 0, 0);
    wb_ins(&sec[6], NP_OP_CONST, 0, 0, 0);
    wb_ins(&sec[6], NP_OP_SELECT, 1, 0, 0);
    wb_ins(&sec[6], NP_OP_MAKE_ARG, NP_ROLE_READ, 0, 0);
    wb_ins(&sec[6], NP_OP_CALL_IMPORT, 2, 2, 0);
    wb_ins(&sec[6], NP_OP_CONST, 0, 0, 0);
    wb_ins(&sec[6], NP_OP_SELECT, 1, 0, 0);
    wb_ins(&sec[6], NP_OP_EMIT, 0, 0, 0);
    wb_ins(&sec[6], NP_OP_CONST, 1, 0, 0);
    wb_ins(&sec[6], NP_OP_MAKE_ARG, NP_ROLE_READ, 0, 0);
    wb_ins(&sec[6], NP_OP_CALL_IMPORT, 1, 1, 0);
    wb_ins(&sec[6], NP_OP_DROP, 0, 0, 0);
    wb_ins(&sec[6], NP_OP_CONST, 2, 0, 0);
    wb_ins(&sec[6], NP_OP_MAKE_ARG, NP_ROLE_READ, 0, 0);
    wb_ins(&sec[6], NP_OP_CALL_IMPORT, 3, 1, 0);
    wb_ins(&sec[6], NP_OP_CONST, 0, 0, 0);
    wb_ins(&sec[6], NP_OP_SELECT, 1, 0, 0);
    wb_ins(&sec[6], NP_OP_EMIT, 0, 0, 0);
    wb_ins(&sec[6], NP_OP_END, 0, 0, 0);

    /* SEC 6 FUNC: 0 = main (exact maxStack = 2) */
    cnt[5] = 1;
    wb_u32(&sec[5], 2); wb_u32(&sec[5], 0); wb_u32(&sec[5], 0); wb_u32(&sec[5], cnt[6]);
    wb_u32(&sec[5], 0); wb_u32(&sec[5], 2); wb_u32(&sec[5], NP_FUNC_ROOT);
    wb_u32(&sec[5], NAPP_NONE); wb_u32(&sec[5], NAPP_NONE); wb_u32(&sec[5], 0);

    /* SEC 8 SOURCE: 0 = "embed.ns", len=16 */
    cnt[7] = 1;
    wb_u32(&sec[7], 1); wb_u32(&sec[7], 16);

    /* SEC 9 MAP: 1:1 per PC */
    cnt[8] = cnt[6];
    for (uint32_t pc = 0; pc < cnt[6]; pc++) {
        wb_u32(&sec[8], pc); wb_u32(&sec[8], 0);
        wb_u32(&sec[8], 0); wb_u32(&sec[8], 1);
        wb_u32(&sec[8], 1); wb_u32(&sec[8], 1);
        wb_u32(&sec[8], 1); wb_u32(&sec[8], 2);
    }

    /* SEC 10 IMPORT (sorted by (kind, provider, symbol)):
     * 0: (2, "demo", "satir_oku", sig=0)
     * 1: (2, "demo", "sayı_yazdır", sig=1)
     * 2: (2, "demo", "yazdır", sig=2)
     * 3: (2, "demo", "yazıya_çevir", sig=1)
     */
    cnt[9] = 4;
    uint32_t imp_syms[4] = { 3, 4, 5, 6 };
    uint32_t imp_sigs[4] = { 0, 1, 2, 1 };
    for (int i = 0; i < 4; i++) {
        wb_u32(&sec[9], 2); wb_u32(&sec[9], 0); wb_u32(&sec[9], imp_syms[i]);
        wb_u32(&sec[9], imp_sigs[i]); wb_u32(&sec[9], 0); wb_u32(&sec[9], 0);
    }

    uint64_t off[13];
    uint64_t cur = 48ULL + 13ULL * 32ULL; /* 464 */
    for (int i = 0; i < 13; i++) {
        off[i] = cur;
        cur += (uint64_t)sec[i].len;
        if ((cur & 7ULL) != 0ULL) cur += 8ULL - (cur & 7ULL);
    }

    wbuf_t out = { NULL, 0u, 0u };
    /* 48-byte NAPP header */
    wb_put(&out, "NAPP", 4);
    wb_u16(&out, 1); wb_u16(&out, 1);
    wb_u32(&out, 48); wb_u32(&out, 13);
    wb_u64(&out, cur);
    wb_u32(&out, 0); /* entryFunc = 0 */
    wb_u32(&out, 2); /* moduleName = "main" */
    wb_u64(&out, 48); /* sectionDirectoryOffset = 48 */
    wb_u32(&out, 0); wb_u32(&out, 0);

    for (int i = 0; i < 13; i++) {
        wb_u16(&out, (uint16_t)(i + 1));
        wb_u16(&out, 0);
        wb_u32(&out, cnt[i]);
        wb_u64(&out, off[i]);
        wb_u64(&out, (uint64_t)sec[i].len);
        wb_u32(&out, strides[i]);
        wb_u32(&out, 0);
    }
    for (int i = 0; i < 13; i++) {
        if (sec[i].len > 0u) wb_put(&out, sec[i].buf, sec[i].len);
        wb_align8(&out);
        free(sec[i].buf);
    }
    *out_len = out.len;
    return out.buf;
}

/* Build canonical ABI 1.1 .app: signals stdout once via demo.sayıyazdır(1), then loops until cancelled. */
static uint8_t *build_cancel_loop_app(size_t *out_len) {
    /* Sorted STR table:
     * 0: "cancel.ns"
     * 1: "demo"
     * 2: "main"
     * 3: "sayıyazdır"
     */
    const char *strs[4] = { "cancel.ns", "demo", "main", "sayıyazdır" };
    wbuf_t sec[13];
    memset(sec, 0, sizeof(sec));
    uint32_t cnt[13] = {0};
    const uint32_t strides[13] = { 0, 16, 0, 16, 24, 40, 16, 8, 32, 24, 8, 12, 16 };

    /* SEC 1 STR */
    cnt[0] = 4;
    for (int i = 0; i < 4; i++) {
        uint32_t sl = (uint32_t)strlen(strs[i]);
        wb_u32(&sec[0], sl);
        wb_put(&sec[0], strs[i], sl);
    }
    /* SEC 2 TYPE: 0=INT(1), 1=RESULT(8) */
    cnt[1] = 2;
    wb_u32(&sec[1], 1); wb_u32(&sec[1], NAPP_NONE); wb_u32(&sec[1], NAPP_NONE); wb_u32(&sec[1], 0);
    wb_u32(&sec[1], 8); wb_u32(&sec[1], NAPP_NONE); wb_u32(&sec[1], NAPP_NONE); wb_u32(&sec[1], 0);

    /* SEC 3 CONST: 0=INT(1) */
    cnt[2] = 1;
    wb_u32(&sec[2], 1); wb_u32(&sec[2], 8);
    wb_u64(&sec[2], 1ULL);

    /* SEC 4 PARAM: 0=(INT, Read, VALUE) */
    cnt[3] = 1;
    wb_u32(&sec[3], 0); wb_u32(&sec[3], NP_ROLE_READ); wb_u32(&sec[3], NP_MODE_VALUE); wb_u32(&sec[3], 0);

    /* SEC 5 SIG: 0=() -> Result, 1=(INT Read) -> Result */
    cnt[4] = 2;
    wb_u32(&sec[4], 0); wb_u32(&sec[4], 0); wb_u32(&sec[4], NAPP_NONE); wb_u32(&sec[4], NAPP_NONE); wb_u32(&sec[4], 1); wb_u32(&sec[4], 0);
    wb_u32(&sec[4], 0); wb_u32(&sec[4], 1); wb_u32(&sec[4], NAPP_NONE); wb_u32(&sec[4], NAPP_NONE); wb_u32(&sec[4], 1); wb_u32(&sec[4], 0);

    /* SEC 7 CODE (exact maxStack = 1):
     * 0: CONST 0 (1)
     * 1: MAKE_ARG Read
     * 2: CALL_IMPORT 0 (sayıyazdır), sig=1 -> signals host thread that VM entered execution
     * 3: DROP
     * 4: CONST 0 (1)
     * 5: BR_FALSE 7
     * 6: JUMP 4
     * 7: END
     */
    cnt[6] = 8;
    wb_ins(&sec[6], NP_OP_CONST, 0, 0, 0);
    wb_ins(&sec[6], NP_OP_MAKE_ARG, NP_ROLE_READ, 0, 0);
    wb_ins(&sec[6], NP_OP_CALL_IMPORT, 0, 1, 0);
    wb_ins(&sec[6], NP_OP_DROP, 0, 0, 0);
    wb_ins(&sec[6], NP_OP_CONST, 0, 0, 0);
    wb_ins(&sec[6], NP_OP_BR_FALSE, 7, 0, 0);
    wb_ins(&sec[6], NP_OP_JUMP, 4, 0, 0);
    wb_ins(&sec[6], NP_OP_END, 0, 0, 0);

    /* SEC 6 FUNC: 0 = main (maxStack = 1) */
    cnt[5] = 1;
    wb_u32(&sec[5], 2); wb_u32(&sec[5], 0); wb_u32(&sec[5], 0); wb_u32(&sec[5], cnt[6]);
    wb_u32(&sec[5], 0); wb_u32(&sec[5], 1); wb_u32(&sec[5], NP_FUNC_ROOT);
    wb_u32(&sec[5], NAPP_NONE); wb_u32(&sec[5], NAPP_NONE); wb_u32(&sec[5], 0);

    /* SEC 8 SOURCE: 0 = "cancel.ns", len=16 */
    cnt[7] = 1;
    wb_u32(&sec[7], 0); wb_u32(&sec[7], 16);

    /* SEC 9 MAP: 1:1 per PC */
    cnt[8] = cnt[6];
    for (uint32_t pc = 0; pc < cnt[6]; pc++) {
        wb_u32(&sec[8], pc); wb_u32(&sec[8], 0);
        wb_u32(&sec[8], 0); wb_u32(&sec[8], 1);
        wb_u32(&sec[8], 1); wb_u32(&sec[8], 1);
        wb_u32(&sec[8], 1); wb_u32(&sec[8], 2);
    }

    /* SEC 10 IMPORT: 0 = (2, "demo", "sayıyazdır", sig=1) */
    cnt[9] = 1;
    wb_u32(&sec[9], 2); wb_u32(&sec[9], 1); wb_u32(&sec[9], 3);
    wb_u32(&sec[9], 1); wb_u32(&sec[9], 0); wb_u32(&sec[9], 0);

    uint64_t off[13];
    uint64_t cur = 48ULL + 13ULL * 32ULL;
    for (int i = 0; i < 13; i++) {
        off[i] = cur;
        cur += (uint64_t)sec[i].len;
        if ((cur & 7ULL) != 0ULL) cur += 8ULL - (cur & 7ULL);
    }

    wbuf_t out = { NULL, 0u, 0u };
    wb_put(&out, "NAPP", 4);
    wb_u16(&out, 1); wb_u16(&out, 1);
    wb_u32(&out, 48); wb_u32(&out, 13);
    wb_u64(&out, cur);
    wb_u32(&out, 0); /* entryFunc = 0 */
    wb_u32(&out, 2); /* moduleName = "main" */
    wb_u64(&out, 48);
    wb_u32(&out, 0); wb_u32(&out, 0);

    for (int i = 0; i < 13; i++) {
        wb_u16(&out, (uint16_t)(i + 1));
        wb_u16(&out, 0);
        wb_u32(&out, cnt[i]);
        wb_u64(&out, off[i]);
        wb_u64(&out, (uint64_t)sec[i].len);
        wb_u32(&out, strides[i]);
        wb_u32(&out, 0);
    }
    for (int i = 0; i < 13; i++) {
        if (sec[i].len > 0u) wb_put(&out, sec[i].buf, sec[i].len);
        wb_align8(&out);
        free(sec[i].buf);
    }
    *out_len = out.len;
    return out.buf;
}

typedef struct {
    nopen_runtime_t *rt;
    atomic_bool      vm_started;
} cancel_worker_ctx_t;

#ifdef _WIN32
static DWORD WINAPI cancel_worker_thread(LPVOID arg) {
    cancel_worker_ctx_t *ctx = (cancel_worker_ctx_t *)arg;
    while (!atomic_load_explicit(&ctx->vm_started, memory_order_acquire)) {
        Sleep(1);
    }
    nopen_embed_request_cancel(ctx->rt);
    return 0;
}
#else
static void *cancel_worker_thread(void *arg) {
    cancel_worker_ctx_t *ctx = (cancel_worker_ctx_t *)arg;
    while (!atomic_load_explicit(&ctx->vm_started, memory_order_acquire)) {
        sched_yield();
    }
    nopen_embed_request_cancel(ctx->rt);
    return NULL;
}
#endif

static int g_pass = 0;
static int g_fail = 0;

static void check(const char *name, bool cond, const char *detail) {
    if (cond) {
        g_pass++;
        printf("[PASS] %-18s | %s\n", name, detail);
    } else {
        g_fail++;
        fprintf(stderr, "[FAIL] %-18s | %s\n", name, detail);
    }
}

int main(void) {
    printf("NOPEN EMBEDDABLE C API TEST SUITE (nopen_embed.h)\n");
    printf("=================================================\n");

    /* EMBED-01: Verify .npm2 manifest + run .app + .nbl with builtin std_native via callbacks */
    {
        embed_capture_t cap;
        memset(&cap, 0, sizeof(cap));
        nopen_embed_callbacks_t cbs = { cb_stdout, cb_tut, cb_error, cb_stdin, &cap };
        nopen_runtime_t *rt = nopen_embed_create(&cbs);

        size_t npm2_len = 0u;
        uint8_t *npm2_bytes = read_all_file("fixtures/std_native.npm2", &npm2_len);
        bool npm2_ok = npm2_bytes != NULL && nopen_embed_verify_npm2_bytes(rt, npm2_bytes, npm2_len);
        free(npm2_bytes);

        bool loaded = npm2_ok &&
                      nopen_embed_add_lib_file(rt, "fixtures/11_nbl_math.nbl") &&
                      nopen_embed_load_app_file(rt, "fixtures/14_e2e_session.app") &&
                      nopen_embed_register_builtin_std_native(rt);
        nopen_embed_stats_t stats;
        memset(&stats, 0, sizeof(stats));
        bool ran = loaded && nopen_embed_run(rt, &stats);
        bool ok = ran &&
                  cap.error_calls == 0 &&
                  cap.stdout_calls == 1 &&
                  strcmp(cap.stdout_buf, "oturum_42\n") == 0 &&
                  cap.tut_count == 3 &&
                  strcmp(cap.tut_items[0], "42") == 0 &&
                  strcmp(cap.tut_items[1], "402") == 0 &&
                  strcmp(cap.tut_items[2], "LOG:oturum_42") == 0;
        check("EMBED-01-SESSION", ok, "In-process .app + .nbl + .npm2 + on_stdout + on_tut");
        nopen_embed_destroy(rt);
    }

    /* EMBED-02: Live stdin (satir_oku) + stdout (yazdır & sayı_yazdır) + yazıya_çevir callbacks */
    {
        embed_capture_t cap;
        memset(&cap, 0, sizeof(cap));
        cap.stdin_reply = "merhaba_android";
        nopen_embed_callbacks_t cbs = { cb_stdout, cb_tut, cb_error, cb_stdin, &cap };
        nopen_runtime_t *rt = nopen_embed_create(&cbs);

        size_t app_len = 0u;
        uint8_t *app_bytes = build_io_embed_app(&app_len);
        bool loaded = app_bytes != NULL &&
                      nopen_embed_load_app_bytes(rt, app_bytes, app_len) &&
                      nopen_embed_register_builtin_std_native(rt);
        free(app_bytes);

        nopen_embed_stats_t stats;
        bool ran = loaded && nopen_embed_run(rt, &stats);
        bool ok = ran &&
                  cap.stdin_calls == 1 &&
                  cap.stdout_calls == 2 &&
                  strcmp(cap.stdout_buf, "merhaba_android\n42\n") == 0 &&
                  cap.tut_count == 2 &&
                  strcmp(cap.tut_items[0], "LOG:merhaba_android") == 0 &&
                  strcmp(cap.tut_items[1], "77") == 0;
        if (!ok) {
            fprintf(stderr, "  EMBED-02 debug: loaded=%d ran=%d err=%s stdin=%d stdout=%d('%s') tut=%d\n",
                    loaded, ran, nopen_embed_last_error(rt), cap.stdin_calls, cap.stdout_calls, cap.stdout_buf, cap.tut_count);
        }
        check("EMBED-02-IO-HOOKS", ok, "on_stdin_line(satir_oku) + on_stdout(yazdır, sayı_yazdır) + yazıya_çevir");
        nopen_embed_destroy(rt);
    }

    /* EMBED-03: Default DENY native provider -> on_error fires with E_PERMISSION and 0 tut/stdout */
    {
        embed_capture_t cap;
        memset(&cap, 0, sizeof(cap));
        nopen_embed_callbacks_t cbs = { cb_stdout, cb_tut, cb_error, cb_stdin, &cap };
        nopen_runtime_t *rt = nopen_embed_create(&cbs);
        bool loaded = nopen_embed_load_app_file(rt, "fixtures/13_block3_native_guard.app");
        bool ran = loaded && nopen_embed_run(rt, NULL);
        bool ok = loaded && !ran &&
                  cap.error_calls == 1 &&
                  cap.last_err_status == (int)NP_E_PERMISSION &&
                  nopen_embed_last_status(rt) == (int)NP_E_PERMISSION &&
                  strlen(nopen_embed_last_error(rt)) > 0u &&
                  cap.tut_count == 0 &&
                  cap.stdout_calls == 0;
        check("EMBED-03-DENY-ERR", ok, "Default DENY reports E_PERMISSION via on_error with 0 side effects");
        nopen_embed_destroy(rt);
    }

    /* EMBED-04: External .so allowlist loading via nopen_embed_load_native_so */
    {
        embed_capture_t cap;
        memset(&cap, 0, sizeof(cap));
        nopen_embed_callbacks_t cbs = { cb_stdout, cb_tut, cb_error, cb_stdin, &cap };
        nopen_runtime_t *rt = nopen_embed_create(&cbs);
        uint8_t digest[32];
        char hex[65];
        const char *so_path = "build/libnopen_std_native.so";
        bool hashed = napp_sha256_file(so_path, digest);
        if (hashed) napp_sha256_hex_format(digest, hex);
        bool ok = hashed &&
                  nopen_embed_load_app_file(rt, "fixtures/13_block3_native_guard.app") &&
                  nopen_embed_load_native_so(rt, "demo", so_path, hex) &&
                  nopen_embed_run(rt, NULL) &&
                  cap.error_calls == 0;
        check("EMBED-04-LOAD-SO", ok, "External libnopen_std_native.so loaded with SHA-256 verification");
        nopen_embed_destroy(rt);
    }

    /* EMBED-05: Thread-safe atomic cancellation from another thread + auto-reset on next run */
    {
        embed_capture_t cap;
        memset(&cap, 0, sizeof(cap));
        nopen_embed_callbacks_t cbs = { cb_stdout, cb_tut, cb_error, cb_stdin, &cap };
        nopen_runtime_t *rt = nopen_embed_create(&cbs);

        cancel_worker_ctx_t wctx;
        wctx.rt = rt;
        atomic_init(&wctx.vm_started, false);
        cap.signal_on_stdout = &wctx.vm_started;

        const uint64_t budget = 50000000ULL;
        nopen_embed_set_limits(rt, budget, 0u, 0u);

        size_t app_len = 0u;
        uint8_t *app_bytes = build_cancel_loop_app(&app_len);
        bool loaded = app_bytes != NULL &&
                      nopen_embed_load_app_bytes(rt, app_bytes, app_len) &&
                      nopen_embed_register_builtin_std_native(rt);
        free(app_bytes);

        bool thread_ok = false;
#ifdef _WIN32
        HANDLE th = loaded ? CreateThread(NULL, 0, cancel_worker_thread, &wctx, 0, NULL) : NULL;
        thread_ok = th != NULL;
#else
        pthread_t th;
        thread_ok = loaded && (pthread_create(&th, NULL, cancel_worker_thread, &wctx) == 0);
#endif

        nopen_embed_stats_t stats;
        memset(&stats, 0, sizeof(stats));
        bool ran = thread_ok && nopen_embed_run(rt, &stats);

        if (thread_ok) {
#ifdef _WIN32
            WaitForSingleObject(th, INFINITE);
            CloseHandle(th);
#else
            pthread_join(th, NULL);
#endif
        }

        bool cancelled_ok = loaded && thread_ok && !ran &&
                            cap.error_calls == 1 &&
                            cap.last_err_status == (int)NP_E_STOP &&
                            nopen_embed_last_status(rt) == (int)NP_E_STOP &&
                            strstr(nopen_embed_last_error(rt), "cancelled") != NULL &&
                            stats.steps_executed > 0ULL &&
                            stats.steps_executed < budget &&
                            cap.tut_count == 0;

        /* Verify nopen_embed_run resets the cancel flag automatically on subsequent run */
        memset(&cap, 0, sizeof(cap));
        nopen_embed_stats_t stats2;
        memset(&stats2, 0, sizeof(stats2));
        bool reloaded = nopen_embed_load_app_file(rt, "fixtures/01_arith_tut.app");
        bool ran2 = reloaded && nopen_embed_run(rt, &stats2);
        bool reset_ok = reloaded && ran2 &&
                        cap.error_calls == 0 &&
                        cap.tut_count == 1 &&
                        strcmp(cap.tut_items[0], "8") == 0;

        if (!cancelled_ok || !reset_ok) {
            fprintf(stderr, "  EMBED-05 debug: loaded=%d ran=%d status=%d err='%s' steps=%llu reset=%d\n",
                    loaded, ran, nopen_embed_last_status(rt), nopen_embed_last_error(rt),
                    (unsigned long long)stats.steps_executed, reset_ok);
        }
        check("EMBED-05-CANCEL", cancelled_ok && reset_ok,
              "Cross-thread nopen_embed_request_cancel stops loop with NP_E_STOP and resets on next run");
        nopen_embed_destroy(rt);
    }

    {
        nopen_runtime_t *rt = nopen_embed_create(NULL);
        nopen_embed_stats_t stats = {0};
        nopen_embed_set_limits(rt, 1u, 0u, 0u);
        bool loaded = nopen_embed_load_app_file(rt, "fixtures/01_arith_tut.app");
        bool bounded = loaded && !nopen_embed_run(rt, &stats) && stats.steps_executed == 1u &&
                       nopen_embed_last_code(rt) == NOPEN_EMBED_ERROR_STEP_LIMIT;
        char module[64];
        bool named = nopen_embed_app_module(rt, module, sizeof(module)) > 0 && module[0] != 0;
        nopen_embed_set_limits(rt, 1000u, 0u, 0u);
        check("EMBED-06-STEP-LIMIT", bounded && named && nopen_embed_run(rt, &stats) &&
              nopen_embed_last_code(rt) == NOPEN_EMBED_ERROR_NONE,
              "Budget code, stats and module survive a failed run; next run resets the code");
        nopen_embed_destroy(rt);
    }

    printf("EMBED_SUMMARY: PASS=%d FAIL=%d TOTAL=%d\n", g_pass, g_fail, g_pass + g_fail);
    return g_fail == 0 ? 0 : 1;
}
