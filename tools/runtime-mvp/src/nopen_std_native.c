#include "napp_native.h"

#include <limits.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

/* Deterministic console log capture buffer (bounded, no stdout race or heap leak). */
#define STD_NATIVE_LOG_CAP 4096u
static char   g_console_log[STD_NATIVE_LOG_CAP];
static size_t g_console_log_len = 0u;

const char *nopen_std_native_log_data(size_t *out_len) {
    if (out_len) *out_len = g_console_log_len;
    return g_console_log;
}

void nopen_std_native_log_reset(void) {
    g_console_log_len = 0u;
    g_console_log[0] = '\0';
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

/* Symbol 3: "writelocal"(recv: sys:ekran, dest: sys:konsol, INT, INT) -> appends (a+b) to dest & emits */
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

/* Symbol 4: "yazdır"(TEXT Read) -> deterministic console capture + emits "LOG:<text>" */
static np_status NP_CALL cb_yazdir(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    if (!ctx || !api || !call || call->explicit_count != 1u || !call->explicit_args) {
        return NP_E_ARITY;
    }
    const uint8_t *bytes = NULL;
    uint64_t len = 0ULL;
    np_status st = api->text(ctx, call->explicit_args[0], &bytes, &len);
    if (st != NP_OK) return st;

    /* Append deterministically to bounded capture buffer */
    if (len < STD_NATIVE_LOG_CAP - 1u && g_console_log_len + (size_t)len + 1u < STD_NATIVE_LOG_CAP) {
        if (len > 0u) memcpy(g_console_log + g_console_log_len, bytes, (size_t)len);
        g_console_log_len += (size_t)len;
        g_console_log[g_console_log_len++] = '\n';
        g_console_log[g_console_log_len] = '\0';
    }

    /* Emit formatted "LOG:<text>" back into VM Result stream */
    if (len > 4096ULL) return NP_E_RESOURCE;
    uint8_t formatted[4104];
    formatted[0] = 'L'; formatted[1] = 'O'; formatted[2] = 'G'; formatted[3] = ':';
    if (len > 0u) memcpy(formatted + 4u, bytes, (size_t)len);

    np_token out_tok = 0ULL;
    st = api->make_text(ctx, formatted, len + 4ULL, &out_tok);
    if (st != NP_OK) return st;
    return api->emit(ctx, out_tok);
}

/* Canonical 305-byte NPM2 manifest (byte-for-byte match with fixtures/std_native.npm2) */
static const uint8_t STD_NATIVE_MANIFEST[305] = {
    0x4Eu, 0x50u, 0x4Du, 0x32u, 0x31u, 0x01u, 0x00u, 0x00u, 0x04u, 0x00u, 0x00u, 0x00u,
    0x05u, 0x00u, 0x00u, 0x00u, 0x64u, 0x65u, 0x6Du, 0x6Fu, 0x01u, 0x00u, 0x00u, 0x00u,
    0x66u, 0x02u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u,
    0x00u, 0x01u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x05u, 0x00u, 0x00u,
    0x00u, 0x68u, 0x65u, 0x73u, 0x61u, 0x70u, 0x02u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u, 0x00u, 0x00u, 0x02u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u,
    0x00u, 0x00u, 0x02u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x03u, 0x00u, 0x00u, 0x00u, 0x72u, 0x6Fu, 0x77u, 0x01u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u, 0x00u,
    0x00u, 0x08u, 0x02u, 0x00u, 0x00u, 0x02u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x0Au, 0x00u, 0x00u, 0x00u, 0x77u, 0x72u, 0x69u, 0x74u, 0x65u, 0x6Cu, 0x6Fu,
    0x63u, 0x61u, 0x6Cu, 0x02u, 0x00u, 0x00u, 0x00u, 0x0Bu, 0x00u, 0x00u, 0x00u, 0x08u,
    0x00u, 0x00u, 0x00u, 0x09u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u, 0x00u, 0x00u, 0x01u,
    0x00u, 0x00u, 0x00u, 0x09u, 0x00u, 0x00u, 0x00u, 0x73u, 0x79u, 0x73u, 0x3Au, 0x65u,
    0x6Bu, 0x72u, 0x61u, 0x6Eu, 0x09u, 0x00u, 0x00u, 0x00u, 0x04u, 0x00u, 0x00u, 0x00u,
    0x01u, 0x00u, 0x00u, 0x00u, 0x0Au, 0x00u, 0x00u, 0x00u, 0x73u, 0x79u, 0x73u, 0x3Au,
    0x6Bu, 0x6Fu, 0x6Eu, 0x73u, 0x6Fu, 0x6Cu, 0x01u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x01u, 0x00u,
    0x00u, 0x00u, 0x08u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x07u, 0x00u, 0x00u, 0x00u, 0x79u, 0x61u, 0x7Au, 0x64u, 0xC4u, 0xB1u,
    0x72u, 0x01u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x08u, 0x00u, 0x00u,
    0x00u, 0x05u, 0x00u, 0x00u, 0x00u, 0x02u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u, 0x00u,
    0x00u, 0x00u, 0x00u, 0x00u, 0x00u
};

static const np_export_v1 STD_NATIVE_EXPORTS[5] = {
    { (uint32_t)sizeof(np_export_v1), 0u, cb_f          },
    { (uint32_t)sizeof(np_export_v1), 1u, cb_hesap      },
    { (uint32_t)sizeof(np_export_v1), 2u, cb_row        },
    { (uint32_t)sizeof(np_export_v1), 3u, cb_writelocal },
    { (uint32_t)sizeof(np_export_v1), 4u, cb_yazdir     }
};

static const np_module_v1 STD_NATIVE_MODULE = {
    (uint32_t)sizeof(np_module_v1),
    1u,
    1u,
    5u,
    STD_NATIVE_MANIFEST,
    (uint64_t)sizeof(STD_NATIVE_MANIFEST),
    STD_NATIVE_EXPORTS
};

const np_module_v1 *NP_CALL nopen_native_v1(void) {
    return &STD_NATIVE_MODULE;
}
