#include "napp_native.h"

#include <inttypes.h>
#include <limits.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

/* Optional embed host I/O callbacks (stdout for yazdır/sayı_yazdır/bas, stdin for satir_oku). */
typedef void (*nopen_std_stdout_hook_t)(void *user_data, const uint8_t *utf8, size_t len);
typedef size_t (*nopen_std_stdin_hook_t)(void *user_data, uint8_t *buf, size_t cap);

static nopen_std_stdout_hook_t g_stdout_hook     = NULL;
static nopen_std_stdout_hook_t g_stdout_raw_hook = NULL;
static nopen_std_stdin_hook_t  g_stdin_hook      = NULL;
static void                   *g_io_user         = NULL;

NP_EXPORT void nopen_std_native_set_io_hooks(nopen_std_stdout_hook_t on_stdout,
                                             nopen_std_stdin_hook_t on_stdin,
                                             void *user_data) {
    g_stdout_hook     = on_stdout;
    g_stdout_raw_hook = NULL;
    g_stdin_hook      = on_stdin;
    g_io_user         = user_data;
}

NP_EXPORT void nopen_std_native_set_io_hooks_ex(nopen_std_stdout_hook_t on_stdout,
                                                nopen_std_stdout_hook_t on_stdout_raw,
                                                nopen_std_stdin_hook_t on_stdin,
                                                void *user_data) {
    g_stdout_hook     = on_stdout;
    g_stdout_raw_hook = on_stdout_raw;
    g_stdin_hook      = on_stdin;
    g_io_user         = user_data;
}

/* Deterministic console log capture buffer (bounded, no stdout race or heap leak). */
#define STD_NATIVE_LOG_CAP 4096u
static char   g_console_log[STD_NATIVE_LOG_CAP];
static size_t g_console_log_len = 0u;

NP_EXPORT const char *nopen_std_native_log_data(size_t *out_len) {
    if (out_len) *out_len = g_console_log_len;
    return g_console_log;
}

NP_EXPORT void nopen_std_native_log_reset(void) {
    g_console_log_len = 0u;
    g_console_log[0] = '\0';
}

static void append_console_log(const uint8_t *bytes, size_t len) {
    if (len < STD_NATIVE_LOG_CAP - 1u && g_console_log_len + len + 1u < STD_NATIVE_LOG_CAP) {
        if (len > 0u) memcpy(g_console_log + g_console_log_len, bytes, len);
        g_console_log_len += len;
        g_console_log[g_console_log_len++] = '\n';
        g_console_log[g_console_log_len] = '\0';
    }
    if (g_stdout_hook) {
        g_stdout_hook(g_io_user, bytes, len);
    }
}

static void append_console_raw(const uint8_t *bytes, size_t len) {
    if (len < STD_NATIVE_LOG_CAP && g_console_log_len + len < STD_NATIVE_LOG_CAP) {
        if (len > 0u) memcpy(g_console_log + g_console_log_len, bytes, len);
        g_console_log_len += len;
        g_console_log[g_console_log_len] = '\0';
    }
    if (g_stdout_raw_hook) {
        g_stdout_raw_hook(g_io_user, bytes, len);
    } else if (g_stdout_hook) {
        g_stdout_hook(g_io_user, bytes, len);
    } else {
        if (len > 0u) (void)fwrite(bytes, 1u, len, stdout);
        (void)fflush(stdout);
    }
}

static bool checked_add_i64(int64_t a, int64_t b, int64_t *out) {
    if ((b > 0 && a > INT64_MAX - b) || (b < 0 && a < INT64_MIN - b)) return false;
    *out = a + b;
    return true;
}

static bool checked_mul_i64(int64_t a, int64_t b, int64_t *out) {
    if (a == 0 || b == 0) { *out = 0; return true; }
    if (a == -1 && b == INT64_MIN) return false;
    if (b == -1 && a == INT64_MIN) return false;
    int64_t res = (int64_t)((uint64_t)a * (uint64_t)b);
    if (res / a != b) return false;
    *out = res;
    return true;
}

/* Symbol 0: "f"(INT Configure, INT Configure) -> emits (a + b) */
static np_status NP_CALL cb_f(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    if (!ctx || !api || !call || call->explicit_count != 2u || !call->explicit_args) {
        return NP_E_ARITY;
    }
    uint32_t t0 = 0u, t1 = 0u;
    uint64_t b0 = 0ULL, b1 = 0ULL;
    np_status st = api->inspect(ctx, call->explicit_args[0], &t0, &b0);
    if (st != NP_OK) return st;
    st = api->inspect(ctx, call->explicit_args[1], &t1, &b1);
    if (st != NP_OK) return st;
    if (t0 != NP_TAG_INT || t1 != NP_TAG_INT) return NP_E_TYPE;

    int64_t sum = 0;
    if (!checked_add_i64((int64_t)b0, (int64_t)b1, &sum)) return NP_E_RANGE;

    np_token out_tok = 0ULL;
    st = api->scalar(ctx, NP_TAG_INT, (uint64_t)sum, &out_tok);
    if (st != NP_OK) return st;
    return api->emit(ctx, out_tok);
}

/* Symbol 1: "hesap"(INT Read, INT Read) -> pure computation bridge: emits (a * 100 + b) */
static np_status NP_CALL cb_hesap(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    if (!ctx || !api || !call || call->explicit_count != 2u || !call->explicit_args) {
        return NP_E_ARITY;
    }
    uint32_t t0 = 0u, t1 = 0u;
    uint64_t b0 = 0ULL, b1 = 0ULL;
    np_status st = api->inspect(ctx, call->explicit_args[0], &t0, &b0);
    if (st != NP_OK) return st;
    st = api->inspect(ctx, call->explicit_args[1], &t1, &b1);
    if (st != NP_OK) return st;
    if (t0 != NP_TAG_INT || t1 != NP_TAG_INT) return NP_E_TYPE;

    int64_t prod = 0, res = 0;
    if (!checked_mul_i64((int64_t)b0, 100, &prod) || !checked_add_i64(prod, (int64_t)b1, &res)) {
        return NP_E_RANGE;
    }

    np_token out_tok = 0ULL;
    st = api->scalar(ctx, NP_TAG_INT, (uint64_t)res, &out_tok);
    if (st != NP_OK) return st;
    return api->emit(ctx, out_tok);
}

/* Symbol 2: "row"(INT Row|Configure ROW) -> doubles row in-place and emits new value */
static np_status NP_CALL cb_row(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    if (!ctx || !api || !call || call->explicit_count != 1u || !call->explicit_args) {
        return NP_E_ARITY;
    }
    np_token val_tok = 0ULL;
    np_status st = api->row_read(ctx, call->explicit_args[0], NP_ROLE_CONFIGURE, &val_tok);
    if (st != NP_OK) return st;

    uint32_t tag = 0u;
    uint64_t bits = 0ULL;
    st = api->inspect(ctx, val_tok, &tag, &bits);
    if (st != NP_OK) return st;
    if (tag != NP_TAG_INT) return NP_E_TYPE;

    int64_t doubled = 0;
    if (!checked_mul_i64((int64_t)bits, 2, &doubled)) return NP_E_RANGE;

    np_token new_tok = 0ULL;
    st = api->scalar(ctx, NP_TAG_INT, (uint64_t)doubled, &new_tok);
    if (st != NP_OK) return st;
    st = api->row_replace(ctx, call->explicit_args[0], new_tok);
    if (st != NP_OK) return st;
    return api->emit(ctx, new_tok);
}

/* Symbol 3: "satir_oku"() -> reads UTF-8 line from embed stdin callback (or empty if unbound) */
static np_status NP_CALL cb_satir_oku(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    if (!ctx || !api || !call || call->explicit_count != 0u) {
        return NP_E_ARITY;
    }
    uint8_t buf[1024];
    size_t len = 0u;
    if (g_stdin_hook) {
        len = g_stdin_hook(g_io_user, buf, sizeof(buf));
        if (len > sizeof(buf)) len = sizeof(buf);
    }
    np_token out_tok = 0ULL;
    np_status st = api->make_text(ctx, buf, (uint64_t)len, &out_tok);
    if (st != NP_OK) return st;
    return api->emit(ctx, out_tok);
}

/* Symbol 4: "sayı_yazdır"(INT Read) -> formats integer, forwards to stdout hook/log, emits "LOG:<int>" */
static np_status NP_CALL cb_sayi_yazdir(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    if (!ctx || !api || !call || call->explicit_count != 1u || !call->explicit_args) {
        return NP_E_ARITY;
    }
    uint32_t tag = 0u;
    uint64_t bits = 0ULL;
    np_status st = api->inspect(ctx, call->explicit_args[0], &tag, &bits);
    if (st != NP_OK) return st;
    if (tag != NP_TAG_INT) return NP_E_TYPE;

    char num_buf[32];
    int n = snprintf(num_buf, sizeof(num_buf), "%" PRId64, (int64_t)bits);
    if (n <= 0 || (size_t)n >= sizeof(num_buf)) return NP_E_RANGE;

    append_console_log((const uint8_t *)num_buf, (size_t)n);

    uint8_t formatted[40];
    formatted[0] = 'L'; formatted[1] = 'O'; formatted[2] = 'G'; formatted[3] = ':';
    memcpy(formatted + 4u, num_buf, (size_t)n);

    np_token out_tok = 0ULL;
    st = api->make_text(ctx, formatted, (uint64_t)n + 4ULL, &out_tok);
    if (st != NP_OK) return st;
    return api->emit(ctx, out_tok);
}

/* Symbol 5: "writelocal"(recv: sys:ekran, dest: sys:konsol, INT, INT) -> appends (a+b) to dest & emits */
static np_status NP_CALL cb_writelocal(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    if (!ctx || !api || !call || call->explicit_count != 2u || !call->explicit_args ||
        call->receiver == 0ULL || call->destination == 0ULL) {
        return NP_E_ARITY;
    }
    uint32_t t0 = 0u, t1 = 0u;
    uint64_t b0 = 0ULL, b1 = 0ULL;
    np_status st = api->inspect(ctx, call->explicit_args[0], &t0, &b0);
    if (st != NP_OK) return st;
    st = api->inspect(ctx, call->explicit_args[1], &t1, &b1);
    if (st != NP_OK) return st;
    if (t0 != NP_TAG_INT || t1 != NP_TAG_INT) return NP_E_TYPE;

    int64_t sum = 0;
    if (!checked_add_i64((int64_t)b0, (int64_t)b1, &sum)) return NP_E_RANGE;

    np_token out_tok = 0ULL;
    st = api->scalar(ctx, NP_TAG_INT, (uint64_t)sum, &out_tok);
    if (st != NP_OK) return st;
    st = api->append(ctx, call->destination, out_tok);
    if (st != NP_OK) return st;
    return api->emit(ctx, out_tok);
}

/* Symbol 6: "yazdır"(TEXT Read) -> deterministic console capture + stdout hook + emits "LOG:<text>" */
static np_status NP_CALL cb_yazdir(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    if (!ctx || !api || !call || call->explicit_count != 1u || !call->explicit_args) {
        return NP_E_ARITY;
    }
    const uint8_t *bytes = NULL;
    uint64_t len = 0ULL;
    np_status st = api->text(ctx, call->explicit_args[0], &bytes, &len);
    if (st != NP_OK) return st;

    append_console_log(bytes, (size_t)len);

    if (len > 4096ULL) return NP_E_RESOURCE;
    uint8_t formatted[4104];
    formatted[0] = 'L'; formatted[1] = 'O'; formatted[2] = 'G'; formatted[3] = ':';
    if (len > 0u) memcpy(formatted + 4u, bytes, (size_t)len);

    np_token out_tok = 0ULL;
    st = api->make_text(ctx, formatted, len + 4ULL, &out_tok);
    if (st != NP_OK) return st;
    return api->emit(ctx, out_tok);
}

/* Symbol 7: "yazıya_çevir"(INT Read) -> converts INT to decimal TEXT and emits it */
static np_status NP_CALL cb_yaziya_cevir(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    if (!ctx || !api || !call || call->explicit_count != 1u || !call->explicit_args) {
        return NP_E_ARITY;
    }
    uint32_t tag = 0u;
    uint64_t bits = 0ULL;
    np_status st = api->inspect(ctx, call->explicit_args[0], &tag, &bits);
    if (st != NP_OK) return st;
    if (tag != NP_TAG_INT) return NP_E_TYPE;

    char num_buf[32];
    int n = snprintf(num_buf, sizeof(num_buf), "%" PRId64, (int64_t)bits);
    if (n <= 0 || (size_t)n >= sizeof(num_buf)) return NP_E_RANGE;

    np_token out_tok = 0ULL;
    st = api->make_text(ctx, (const uint8_t *)num_buf, (uint64_t)n, &out_tok);
    if (st != NP_OK) return st;
    return api->emit(ctx, out_tok);
}

/* Symbol 0: "bas"(TEXT Read) -> writes UTF-8 text immediately without appending a newline */
static np_status NP_CALL cb_bas(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    if (!ctx || !api || !call || call->explicit_count != 1u || !call->explicit_args) {
        return NP_E_ARITY;
    }
    const uint8_t *bytes = NULL;
    uint64_t len = 0ULL;
    np_status st = api->text(ctx, call->explicit_args[0], &bytes, &len);
    if (st != NP_OK) return st;

    append_console_raw(bytes, (size_t)len);

    np_token out_tok = 0ULL;
    st = api->make_text(ctx, bytes, len, &out_tok);
    if (st != NP_OK) return st;
    return api->emit(ctx, out_tok);
}

/* Canonical 454-byte NPM2 manifest (byte-for-byte match with Runtime/fixtures/std_native.npm2) */
static const uint8_t STD_NATIVE_MANIFEST[454] = {
    0x4Eu, 0x50u, 0x4Du, 0x32u, 0xC6u, 0x01u, 0x00u, 0x00u, 0x04u, 0x00u, 0x00u, 0x00u, 0x09u, 0x00u, 0x00u, 0x00u,
    0x64u, 0x65u, 0x6Du, 0x6Fu, 0x03u, 0x00u, 0x00u, 0x00u, 0x62u, 0x61u, 0x73u, 0x01u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x05u, 0x00u, 0x00u, 0x00u, 0x02u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u, 0x00u, 0x00u, 0x66u, 0x02u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x05u, 0x00u, 0x00u, 0x00u, 0x68u, 0x65u, 0x73u, 0x61u,
    0x70u, 0x02u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u, 0x00u,
    0x00u, 0x02u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u, 0x00u,
    0x00u, 0x02u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x03u, 0x00u, 0x00u,
    0x00u, 0x72u, 0x6Fu, 0x77u, 0x01u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u,
    0x01u, 0x00u, 0x00u, 0x00u, 0x08u, 0x02u, 0x00u, 0x00u, 0x02u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x09u, 0x00u, 0x00u, 0x00u, 0x73u, 0x61u, 0x74u, 0xC4u, 0xB1u, 0x72u, 0x6Fu, 0x6Bu, 0x75u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x0Cu, 0x00u, 0x00u, 0x00u, 0x73u, 0x61u, 0x79u,
    0xC4u, 0xB1u, 0x79u, 0x61u, 0x7Au, 0x64u, 0xC4u, 0xB1u, 0x72u, 0x01u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u, 0x00u, 0x00u, 0x02u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x0Au, 0x00u, 0x00u, 0x00u, 0x77u, 0x72u, 0x69u, 0x74u, 0x65u, 0x6Cu, 0x6Fu,
    0x63u, 0x61u, 0x6Cu, 0x02u, 0x00u, 0x00u, 0x00u, 0x0Bu, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x09u,
    0x00u, 0x00u, 0x00u, 0x01u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u, 0x00u, 0x00u, 0x09u, 0x00u, 0x00u, 0x00u, 0x73u,
    0x79u, 0x73u, 0x3Au, 0x65u, 0x6Bu, 0x72u, 0x61u, 0x6Eu, 0x09u, 0x00u, 0x00u, 0x00u, 0x04u, 0x00u, 0x00u, 0x00u,
    0x01u, 0x00u, 0x00u, 0x00u, 0x0Au, 0x00u, 0x00u, 0x00u, 0x73u, 0x79u, 0x73u, 0x3Au, 0x6Bu, 0x6Fu, 0x6Eu, 0x73u,
    0x6Fu, 0x6Cu, 0x01u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x01u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x07u, 0x00u, 0x00u, 0x00u, 0x79u, 0x61u, 0x7Au, 0x64u, 0xC4u, 0xB1u, 0x72u, 0x01u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x05u, 0x00u, 0x00u, 0x00u, 0x02u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x0Du, 0x00u, 0x00u, 0x00u, 0x79u, 0x61u, 0x7Au,
    0xC4u, 0xB1u, 0x79u, 0x61u, 0xC3u, 0xA7u, 0x65u, 0x76u, 0x69u, 0x72u, 0x01u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u, 0x00u, 0x00u, 0x02u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u
};

static const np_export_v1 STD_NATIVE_EXPORTS[9] = {
    { (uint32_t)sizeof(np_export_v1), 0u, cb_bas          },
    { (uint32_t)sizeof(np_export_v1), 1u, cb_f            },
    { (uint32_t)sizeof(np_export_v1), 2u, cb_hesap        },
    { (uint32_t)sizeof(np_export_v1), 3u, cb_row          },
    { (uint32_t)sizeof(np_export_v1), 4u, cb_satir_oku    },
    { (uint32_t)sizeof(np_export_v1), 5u, cb_sayi_yazdir  },
    { (uint32_t)sizeof(np_export_v1), 6u, cb_writelocal   },
    { (uint32_t)sizeof(np_export_v1), 7u, cb_yazdir       },
    { (uint32_t)sizeof(np_export_v1), 8u, cb_yaziya_cevir }
};

static const np_module_v1 STD_NATIVE_MODULE = {
    (uint32_t)sizeof(np_module_v1),
    1u,
    1u,
    9u,
    STD_NATIVE_MANIFEST,
    (uint64_t)sizeof(STD_NATIVE_MANIFEST),
    STD_NATIVE_EXPORTS
};

NP_EXPORT const np_module_v1 *NP_CALL nopen_native_v1(void) {
    return &STD_NATIVE_MODULE;
}
