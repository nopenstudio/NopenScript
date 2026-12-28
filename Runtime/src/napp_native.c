#if defined(__linux__) && !defined(_GNU_SOURCE)
#define _GNU_SOURCE
#elif !defined(_WIN32) && !defined(_POSIX_C_SOURCE)
#define _POSIX_C_SOURCE 200809L
#endif

#include "napp_native.h"

#include <errno.h>
#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#else
#include <dlfcn.h>
#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>
#ifdef __linux__
#include <sys/syscall.h>
#include <linux/memfd.h>
#include "napp_elf_policy.h"
#endif
#ifdef __ANDROID__
#include <android/dlext.h>
#endif
#endif

/* ---------------- Pure-C11 FIPS 180-4 SHA-256 ---------------- */

typedef struct {
    uint32_t state[8];
    uint64_t bitcount;
    uint8_t  buf[64];
    size_t   buflen;
} sha256_ctx_t;

static const uint32_t SHA256_K[64] = {
    0x428a2f98u, 0x71374491u, 0xb5c0fbcfu, 0xe9b5dba5u,
    0x3956c25bu, 0x59f111f1u, 0x923f82a4u, 0xab1c5ed5u,
    0xd807aa98u, 0x12835b01u, 0x243185beu, 0x550c7dc3u,
    0x72be5d74u, 0x80deb1feu, 0x9bdc06a7u, 0xc19bf174u,
    0xe49b69c1u, 0xefbe4786u, 0x0fc19dc6u, 0x240ca1ccu,
    0x2de92c6fu, 0x4a7484aau, 0x5cb0a9dcu, 0x76f988dau,
    0x983e5152u, 0xa831c66du, 0xb00327c8u, 0xbf597fc7u,
    0xc6e00bf3u, 0xd5a79147u, 0x06ca6351u, 0x14292967u,
    0x27b70a85u, 0x2e1b2138u, 0x4d2c6dfcu, 0x53380d13u,
    0x650a7354u, 0x766a0abbu, 0x81c2c92eu, 0x92722c85u,
    0xa2bfe8a1u, 0xa81a664bu, 0xc24b8b70u, 0xc76c51a3u,
    0xd192e819u, 0xd6990624u, 0xf40e3585u, 0x106aa070u,
    0x19a4c116u, 0x1e376c08u, 0x2748774cu, 0x34b0bcb5u,
    0x391c0cb3u, 0x4ed8aa4au, 0x5b9cca4fu, 0x682e6ff3u,
    0x748f82eeu, 0x78a5636fu, 0x84c87814u, 0x8cc70208u,
    0x90befffau, 0xa4506cebu, 0xbef9a3f7u, 0xc67178f2u
};

static inline uint32_t rotr32(uint32_t x, uint32_t n) {
    return (x >> n) | (x << (32u - n));
}

static void sha256_init(sha256_ctx_t *ctx) {
    ctx->state[0] = 0x6a09e667u;
    ctx->state[1] = 0xbb67ae85u;
    ctx->state[2] = 0x3c6ef372u;
    ctx->state[3] = 0xa54ff53au;
    ctx->state[4] = 0x510e527fu;
    ctx->state[5] = 0x9b05688cu;
    ctx->state[6] = 0x1f83d9abu;
    ctx->state[7] = 0x5be0cd19u;
    ctx->bitcount = 0ULL;
    ctx->buflen = 0u;
}

static void sha256_transform(sha256_ctx_t *ctx, const uint8_t block[64]) {
    uint32_t w[64];
    for (int i = 0; i < 16; i++) {
        w[i] = ((uint32_t)block[i * 4] << 24) |
               ((uint32_t)block[i * 4 + 1] << 16) |
               ((uint32_t)block[i * 4 + 2] << 8) |
               ((uint32_t)block[i * 4 + 3]);
    }
    for (int i = 16; i < 64; i++) {
        uint32_t s0 = rotr32(w[i - 15], 7u) ^ rotr32(w[i - 15], 18u) ^ (w[i - 15] >> 3);
        uint32_t s1 = rotr32(w[i - 2], 17u) ^ rotr32(w[i - 2], 19u) ^ (w[i - 2] >> 10);
        w[i] = w[i - 16] + s0 + w[i - 7] + s1;
    }
    uint32_t a = ctx->state[0], b = ctx->state[1], c = ctx->state[2], d = ctx->state[3];
    uint32_t e = ctx->state[4], f = ctx->state[5], g = ctx->state[6], h = ctx->state[7];
    for (int i = 0; i < 64; i++) {
        uint32_t S1 = rotr32(e, 6u) ^ rotr32(e, 11u) ^ rotr32(e, 25u);
        uint32_t ch = (e & f) ^ ((~e) & g);
        uint32_t temp1 = h + S1 + ch + SHA256_K[i] + w[i];
        uint32_t S0 = rotr32(a, 2u) ^ rotr32(a, 13u) ^ rotr32(a, 22u);
        uint32_t maj = (a & b) ^ (a & c) ^ (b & c);
        uint32_t temp2 = S0 + maj;
        h = g; g = f; f = e; e = d + temp1;
        d = c; c = b; b = a; a = temp1 + temp2;
    }
    ctx->state[0] += a; ctx->state[1] += b; ctx->state[2] += c; ctx->state[3] += d;
    ctx->state[4] += e; ctx->state[5] += f; ctx->state[6] += g; ctx->state[7] += h;
}

static void sha256_update(sha256_ctx_t *ctx, const uint8_t *data, size_t len) {
    if (len == 0u) return;
    ctx->bitcount += (uint64_t)len * 8ULL;
    size_t i = 0u;
    if (ctx->buflen > 0u) {
        size_t need = 64u - ctx->buflen;
        size_t take = len < need ? len : need;
        memcpy(ctx->buf + ctx->buflen, data, take);
        ctx->buflen += take;
        i += take;
        if (ctx->buflen == 64u) {
            sha256_transform(ctx, ctx->buf);
            ctx->buflen = 0u;
        }
    }
    while (i + 64u <= len) {
        sha256_transform(ctx, data + i);
        i += 64u;
    }
    if (i < len) {
        ctx->buflen = len - i;
        memcpy(ctx->buf, data + i, ctx->buflen);
    }
}

static void sha256_final(sha256_ctx_t *ctx, uint8_t out[32]) {
    ctx->buf[ctx->buflen++] = 0x80u;
    if (ctx->buflen > 56u) {
        memset(ctx->buf + ctx->buflen, 0, 64u - ctx->buflen);
        sha256_transform(ctx, ctx->buf);
        ctx->buflen = 0u;
    }
    memset(ctx->buf + ctx->buflen, 0, 56u - ctx->buflen);
    for (int i = 0; i < 8; i++) {
        ctx->buf[56 + i] = (uint8_t)((ctx->bitcount >> (56 - i * 8)) & 0xFFULL);
    }
    sha256_transform(ctx, ctx->buf);
    for (int i = 0; i < 8; i++) {
        out[i * 4 + 0] = (uint8_t)((ctx->state[i] >> 24) & 0xFFu);
        out[i * 4 + 1] = (uint8_t)((ctx->state[i] >> 16) & 0xFFu);
        out[i * 4 + 2] = (uint8_t)((ctx->state[i] >> 8) & 0xFFu);
        out[i * 4 + 3] = (uint8_t)(ctx->state[i] & 0xFFu);
    }
}

void napp_sha256_bytes(const uint8_t *data, size_t len, uint8_t out_digest[32]) {
    sha256_ctx_t ctx;
    sha256_init(&ctx);
    if (data && len > 0u) sha256_update(&ctx, data, len);
    sha256_final(&ctx, out_digest);
}

#ifdef _WIN32
static bool napp_sha256_win_handle(HANDLE h, uint8_t out_digest[32]) {
    if (h == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER zero;
    zero.QuadPart = 0;
    if (!SetFilePointerEx(h, zero, NULL, FILE_BEGIN)) return false;
    sha256_ctx_t ctx;
    sha256_init(&ctx);
    uint8_t buf[8192];
    for (;;) {
        DWORD got = 0u;
        if (!ReadFile(h, buf, (DWORD)sizeof(buf), &got, NULL)) return false;
        if (got == 0u) break;
        sha256_update(&ctx, buf, (size_t)got);
    }
    if (!SetFilePointerEx(h, zero, NULL, FILE_BEGIN)) return false;
    sha256_final(&ctx, out_digest);
    return true;
}

bool napp_sha256_fd(int fd, uint8_t out_digest[32]) {
    (void)fd;
    (void)out_digest;
    return false;
}

bool napp_sha256_file(const char *path, uint8_t out_digest[32]) {
    if (!path) return false;
    HANDLE h = CreateFileA(path, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING,
                           FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OPEN_REPARSE_POINT, NULL);
    if (h == INVALID_HANDLE_VALUE) return false;
    BY_HANDLE_FILE_INFORMATION info;
    if (!GetFileInformationByHandle(h, &info) ||
        (info.dwFileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) != 0u) {
        CloseHandle(h);
        return false;
    }
    bool ok = napp_sha256_win_handle(h, out_digest);
    CloseHandle(h);
    return ok;
}
#else
bool napp_sha256_fd(int fd, uint8_t out_digest[32]) {
    if (fd < 0) return false;
    if (lseek(fd, 0, SEEK_SET) != 0) return false;
    sha256_ctx_t ctx;
    sha256_init(&ctx);
    uint8_t buf[8192];
    for (;;) {
        ssize_t r = read(fd, buf, sizeof(buf));
        if (r < 0) {
            if (errno == EINTR) continue;
            return false;
        }
        if (r == 0) break;
        sha256_update(&ctx, buf, (size_t)r);
    }
    if (lseek(fd, 0, SEEK_SET) != 0) return false;
    sha256_final(&ctx, out_digest);
    return true;
}

bool napp_sha256_file(const char *path, uint8_t out_digest[32]) {
    if (!path) return false;
    int fd = open(path, O_RDONLY | O_NOFOLLOW | O_CLOEXEC);
    if (fd < 0) return false;
    struct stat st;
    if (fstat(fd, &st) != 0 || !S_ISREG(st.st_mode)) {
        close(fd);
        return false;
    }
    bool ok = napp_sha256_fd(fd, out_digest);
    close(fd);
    return ok;
}
#endif

static int hex_nibble(char c) {
    if (c >= '0' && c <= '9') return (int)(c - '0');
    if (c >= 'a' && c <= 'f') return 10 + (int)(c - 'a');
    if (c >= 'A' && c <= 'F') return 10 + (int)(c - 'A');
    return -1;
}

bool napp_sha256_hex_parse(const char *hex64, uint8_t out_digest[32]) {
    if (!hex64 || strlen(hex64) != 64u) return false;
    for (size_t i = 0; i < 32u; i++) {
        int hi = hex_nibble(hex64[i * 2u]);
        int lo = hex_nibble(hex64[i * 2u + 1u]);
        if (hi < 0 || lo < 0) return false;
        out_digest[i] = (uint8_t)((hi << 4) | lo);
    }
    return true;
}

void napp_sha256_hex_format(const uint8_t digest[32], char out_hex65[65]) {
    static const char HEX[] = "0123456789abcdef";
    for (size_t i = 0; i < 32u; i++) {
        out_hex65[i * 2u] = HEX[(digest[i] >> 4) & 0xFu];
        out_hex65[i * 2u + 1u] = HEX[digest[i] & 0xFu];
    }
    out_hex65[64] = '\0';
}

bool napp_sha256_consttime_eq(const uint8_t a[32], const uint8_t b[32]) {
    uint8_t diff = 0u;
    for (size_t i = 0; i < 32u; i++) diff |= (uint8_t)(a[i] ^ b[i]);
    return diff == 0u;
}

/* ---------------- NPM2 Manifest Parser & Validator (ABI 1.1 §6 & §8.1/§8.3) ---------------- */

static void set_native_err(mvp_diag_t *diag, np_status st, uint64_t off, bool has_off, const char *msg) {
    if (!diag) return;
    memset(diag, 0, sizeof(*diag));
    diag->abi_status = st;
    diag->proto_diag = MVP_PROTO_NONE;
    diag->has_offset = has_off;
    diag->byte_offset = off;
    snprintf(diag->message, sizeof(diag->message), "%s", msg);
}

static bool npm2_valid_utf8_nonempty_nonul(const uint8_t *s, uint32_t len) {
    if (len == 0u) return false;
    uint32_t i = 0u;
    while (i < len) {
        uint8_t c = s[i];
        if (c == 0u) return false;
        if (c <= 0x7Fu) {
            i++;
        } else if ((c & 0xE0u) == 0xC0u) {
            if (i + 1u >= len) return false;
            uint8_t c1 = s[i + 1u];
            if ((c1 & 0xC0u) != 0x80u) return false;
            uint32_t cp = ((uint32_t)(c & 0x1Fu) << 6) | (uint32_t)(c1 & 0x3Fu);
            if (cp < 0x80u) return false;
            i += 2u;
        } else if ((c & 0xF0u) == 0xE0u) {
            if (i + 2u >= len) return false;
            uint8_t c1 = s[i + 1u], c2 = s[i + 2u];
            if ((c1 & 0xC0u) != 0x80u || (c2 & 0xC0u) != 0x80u) return false;
            uint32_t cp = ((uint32_t)(c & 0x0Fu) << 12) | ((uint32_t)(c1 & 0x3Fu) << 6) | (uint32_t)(c2 & 0x3Fu);
            if (cp < 0x800u || (cp >= 0xD800u && cp <= 0xDFFFu)) return false;
            i += 3u;
        } else if ((c & 0xF8u) == 0xF0u) {
            if (i + 3u >= len) return false;
            uint8_t c1 = s[i + 1u], c2 = s[i + 2u], c3 = s[i + 3u];
            if ((c1 & 0xC0u) != 0x80u || (c2 & 0xC0u) != 0x80u || (c3 & 0xC0u) != 0x80u) return false;
            uint32_t cp = ((uint32_t)(c & 0x07u) << 18) | ((uint32_t)(c1 & 0x3Fu) << 12) |
                          ((uint32_t)(c2 & 0x3Fu) << 6) | (uint32_t)(c3 & 0x3Fu);
            if (cp < 0x10000u || cp > 0x10FFFFu) return false;
            i += 4u;
        } else {
            return false;
        }
    }
    return true;
}

static bool npm2_read_u32(const uint8_t *bytes, size_t size, size_t *at, uint32_t *out) {
    if (*at + 4u > size) return false;
    const uint8_t *p = bytes + *at;
    *out = (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
    *at += 4u;
    return true;
}

static bool npm2_validate_slot_abi81(const napp_npm2_slot_t *sl) {
    if (sl->kind < 1u || sl->kind > 9u) return false;
    if ((sl->required_roles & ~NP_ROLE_ALL_MASK) != 0u) return false;
    if (sl->mode > NP_MODE_ROW) return false;
    if ((sl->required_roles & NP_ROLE_DESTROY) != 0u &&
        (sl->required_roles & NP_ROLE_CONFIGURE) == 0u) return false;
    if (sl->mode == NP_MODE_VALUE) {
        if (sl->kind == 9u) return false;
        if ((sl->required_roles & ~(NP_ROLE_READ | NP_ROLE_CONFIGURE)) != 0u) return false;
    } else if (sl->mode == NP_MODE_REF) {
        if (sl->kind != 6u && sl->kind != 9u) return false;
        if ((sl->required_roles & NP_ROLE_ROW) != 0u) return false;
    } else if (sl->mode == NP_MODE_ROW) {
        if ((sl->required_roles & NP_ROLE_ROW) == 0u) return false;
        if ((sl->required_roles & (NP_ROLE_READ | NP_ROLE_CONFIGURE)) == 0u) return false;
    }
    return true;
}

static void npm2_slot_free(napp_npm2_slot_t *sl) {
    if (!sl) return;
    free(sl->nominal_owner);
    free(sl->nominal_name);
    memset(sl, 0, sizeof(*sl));
}

static bool npm2_parse_slot(const uint8_t *bytes, size_t size, size_t *at,
                            napp_npm2_slot_t *out, mvp_diag_t *diag) {
    memset(out, 0, sizeof(*out));
    uint32_t kind = 0u, roles = 0u, mode = 0u, nlen = 0u;
    if (!npm2_read_u32(bytes, size, at, &kind) ||
        !npm2_read_u32(bytes, size, at, &roles) ||
        !npm2_read_u32(bytes, size, at, &mode) ||
        !npm2_read_u32(bytes, size, at, &nlen)) {
        set_native_err(diag, NP_E_LINK, *at, true, "Truncated NPM2 slot descriptor");
        return false;
    }
    out->kind = kind;
    out->required_roles = roles;
    out->mode = mode;
    if (kind == 9u) {
        if (nlen == 0u || nlen > NAPP_MAX_STRING_BYTES || *at + (size_t)nlen > size) {
            set_native_err(diag, NP_E_LINK, *at, true, "Invalid NPM2 nominal string length");
            return false;
        }
        const uint8_t *raw = bytes + *at;
        *at += (size_t)nlen;
        if (!npm2_valid_utf8_nonempty_nonul(raw, nlen)) {
            set_native_err(diag, NP_E_LINK, *at, true, "Invalid UTF-8 in NPM2 nominal name");
            return false;
        }
        const uint8_t *colon = (const uint8_t *)memchr(raw, ':', nlen);
        if (!colon || colon == raw || colon == raw + nlen - 1u) {
            set_native_err(diag, NP_E_LINK, *at, true, "NPM2 nominal identity must be module:name");
            return false;
        }
        /* Reject extra colons */
        size_t owner_len = (size_t)(colon - raw);
        size_t name_len = (size_t)nlen - owner_len - 1u;
        if (memchr(colon + 1, ':', name_len) != NULL) {
            set_native_err(diag, NP_E_LINK, *at, true, "NPM2 nominal identity contains multiple colons");
            return false;
        }
        out->nominal_owner = (char *)malloc(owner_len + 1u);
        out->nominal_name = (char *)malloc(name_len + 1u);
        if (!out->nominal_owner || !out->nominal_name) {
            npm2_slot_free(out);
            set_native_err(diag, NP_E_RESOURCE, *at, true, "OOM allocating NPM2 nominal identity");
            return false;
        }
        memcpy(out->nominal_owner, raw, owner_len);
        out->nominal_owner[owner_len] = '\0';
        memcpy(out->nominal_name, colon + 1, name_len);
        out->nominal_name[name_len] = '\0';
    } else {
        if (nlen != 0u) {
            set_native_err(diag, NP_E_LINK, *at, true, "Builtin NPM2 slot must have nominalNameLength == 0");
            return false;
        }
    }
    if (!npm2_validate_slot_abi81(out)) {
        npm2_slot_free(out);
        set_native_err(diag, NP_E_LINK, *at, true, "NPM2 slot violates ABI 1.1 §8.1 matrix");
        return false;
    }
    return true;
}

void napp_npm2_free(napp_npm2_manifest_t *manifest) {
    if (!manifest) return;
    free(manifest->module_name);
    if (manifest->symbols) {
        for (uint32_t i = 0; i < manifest->symbol_count; i++) {
            free(manifest->symbols[i].name);
            npm2_slot_free(&manifest->symbols[i].receiver);
            npm2_slot_free(&manifest->symbols[i].destination);
            if (manifest->symbols[i].explicit_slots) {
                for (uint32_t j = 0; j < manifest->symbols[i].explicit_count; j++) {
                    npm2_slot_free(&manifest->symbols[i].explicit_slots[j]);
                }
                free(manifest->symbols[i].explicit_slots);
            }
        }
        free(manifest->symbols);
    }
    memset(manifest, 0, sizeof(*manifest));
}

bool napp_npm2_parse(const uint8_t *bytes, size_t size,
                     napp_npm2_manifest_t *out_manifest, mvp_diag_t *diag) {
    memset(out_manifest, 0, sizeof(*out_manifest));
    if (!bytes || size < 16u || size > NAPP_MAX_FILE_BYTES) {
        set_native_err(diag, NP_E_LINK, 0u, true, "Invalid or truncated NPM2 manifest header");
        return false;
    }
    size_t at = 0u;
    uint32_t magic = 0u, total_bytes = 0u, mod_len = 0u, sym_count = 0u;
    if (!npm2_read_u32(bytes, size, &at, &magic) ||
        !npm2_read_u32(bytes, size, &at, &total_bytes) ||
        !npm2_read_u32(bytes, size, &at, &mod_len) ||
        !npm2_read_u32(bytes, size, &at, &sym_count)) {
        set_native_err(diag, NP_E_LINK, at, true, "Truncated NPM2 header");
        return false;
    }
    if (magic != NAPP_NPM2_MAGIC) {
        set_native_err(diag, NP_E_LINK, 0u, true, "Invalid NPM2 magic (expected 0x324D504E; NPM1 rejected)");
        return false;
    }
    if ((size_t)total_bytes != size) {
        set_native_err(diag, NP_E_LINK, 4u, true, "NPM2 totalBytes mismatch");
        return false;
    }
    if (sym_count > NAPP_MAX_RECORDS || (uint64_t)sym_count * 16ULL > (uint64_t)size) {
        set_native_err(diag, NP_E_LINK, 12u, true, "NPM2 symbolCount exceeds manifest size");
        return false;
    }
    if (mod_len == 0u || mod_len > NAPP_MAX_STRING_BYTES || at + (size_t)mod_len > size) {
        set_native_err(diag, NP_E_LINK, at, true, "Invalid NPM2 moduleNameLength");
        return false;
    }
    if (!npm2_valid_utf8_nonempty_nonul(bytes + at, mod_len)) {
        set_native_err(diag, NP_E_LINK, at, true, "Invalid UTF-8 in NPM2 module name");
        return false;
    }
    out_manifest->module_name = (char *)malloc((size_t)mod_len + 1u);
    if (!out_manifest->module_name) {
        set_native_err(diag, NP_E_RESOURCE, at, true, "OOM allocating NPM2 module name");
        return false;
    }
    memcpy(out_manifest->module_name, bytes + at, mod_len);
    out_manifest->module_name[mod_len] = '\0';
    out_manifest->module_name_len = mod_len;
    at += (size_t)mod_len;

    if (sym_count > 0u) {
        out_manifest->symbols = (napp_npm2_symbol_t *)calloc(sym_count, sizeof(napp_npm2_symbol_t));
        if (!out_manifest->symbols) {
            napp_npm2_free(out_manifest);
            set_native_err(diag, NP_E_RESOURCE, at, true, "OOM allocating NPM2 symbols");
            return false;
        }
    }
    out_manifest->symbol_count = sym_count;

    for (uint32_t i = 0; i < sym_count; i++) {
        napp_npm2_symbol_t *sym = &out_manifest->symbols[i];
        uint32_t slen = 0u, arity = 0u, flags = 0u, res_kind = 0u;
        if (!npm2_read_u32(bytes, size, &at, &slen)) {
            napp_npm2_free(out_manifest);
            set_native_err(diag, NP_E_LINK, at, true, "Truncated NPM2 symbol name length");
            return false;
        }
        if (slen == 0u || slen > NAPP_MAX_STRING_BYTES || at + (size_t)slen > size ||
            !npm2_valid_utf8_nonempty_nonul(bytes + at, slen)) {
            napp_npm2_free(out_manifest);
            set_native_err(diag, NP_E_LINK, at, true, "Invalid NPM2 symbol name");
            return false;
        }
        sym->name = (char *)malloc((size_t)slen + 1u);
        if (!sym->name) {
            napp_npm2_free(out_manifest);
            set_native_err(diag, NP_E_RESOURCE, at, true, "OOM allocating NPM2 symbol name");
            return false;
        }
        memcpy(sym->name, bytes + at, slen);
        sym->name[slen] = '\0';
        sym->name_len = slen;
        at += (size_t)slen;

        if (i > 0u) {
            const napp_npm2_symbol_t *prev = &out_manifest->symbols[i - 1u];
            uint32_t m = prev->name_len < sym->name_len ? prev->name_len : sym->name_len;
            int cmp = (m > 0u) ? memcmp(prev->name, sym->name, m) : 0;
            if (cmp == 0) cmp = (prev->name_len < sym->name_len) ? -1 : (prev->name_len > sym->name_len ? 1 : 0);
            if (cmp >= 0) {
                napp_npm2_free(out_manifest);
                set_native_err(diag, NP_E_LINK, at, true, "NPM2 symbols must be strictly bytewise sorted and unique");
                return false;
            }
        }

        if (!npm2_read_u32(bytes, size, &at, &arity) ||
            !npm2_read_u32(bytes, size, &at, &flags) ||
            !npm2_read_u32(bytes, size, &at, &res_kind)) {
            napp_npm2_free(out_manifest);
            set_native_err(diag, NP_E_LINK, at, true, "Truncated NPM2 symbol signature");
            return false;
        }
        if (arity > NAPP_MAX_LOCALS || res_kind != NP_TAG_RESULT ||
            (flags != 0u && flags != 6u && flags != 10u && flags != 11u) ||
            (uint64_t)arity * 16ULL > (uint64_t)(size - at)) {
            napp_npm2_free(out_manifest);
            set_native_err(diag, NP_E_LINK, at, true, "Invalid NPM2 signature arity, flags, or resultKind");
            return false;
        }
        sym->flags = flags;
        sym->convention = (flags == 0u) ? NP_CONV_ORDINARY :
                          (flags == 6u) ? NP_CONV_EXTERNAL : NP_CONV_INNER;
        if (flags != 0u) {
            sym->has_receiver = true;
            if (!npm2_parse_slot(bytes, size, &at, &sym->receiver, diag)) {
                napp_npm2_free(out_manifest);
                return false;
            }
            if (sym->receiver.mode != NP_MODE_REF) {
                napp_npm2_free(out_manifest);
                set_native_err(diag, NP_E_LINK, at, true, "NPM2 receiver slot must use REF mode");
                return false;
            }
        }
        if (flags == 11u) {
            sym->has_destination = true;
            if (!npm2_parse_slot(bytes, size, &at, &sym->destination, diag)) {
                napp_npm2_free(out_manifest);
                return false;
            }
            if (sym->destination.mode != NP_MODE_REF ||
                (sym->destination.required_roles & NP_ROLE_TRANSFER) == 0u) {
                napp_npm2_free(out_manifest);
                set_native_err(diag, NP_E_LINK, at, true, "NPM2 destination slot must use REF + Transfer");
                return false;
            }
        }
        sym->explicit_count = arity;
        if (arity > 0u) {
            sym->explicit_slots = (napp_npm2_slot_t *)calloc(arity, sizeof(napp_npm2_slot_t));
            if (!sym->explicit_slots) {
                napp_npm2_free(out_manifest);
                set_native_err(diag, NP_E_RESOURCE, at, true, "OOM allocating NPM2 explicit slots");
                return false;
            }
            for (uint32_t j = 0; j < arity; j++) {
                if (!npm2_parse_slot(bytes, size, &at, &sym->explicit_slots[j], diag)) {
                    napp_npm2_free(out_manifest);
                    return false;
                }
            }
        }
    }

    if (at != size) {
        napp_npm2_free(out_manifest);
        set_native_err(diag, NP_E_LINK, at, true, "NPM2 manifest contains trailing bytes");
        return false;
    }
    return true;
}

static bool param_matches_npm2_slot(const napp_package_t *pkg, const napp_param_t *p, const napp_npm2_slot_t *sl) {
    if (p->mode != sl->mode || p->required_roles != sl->required_roles) return false;
    if (p->type_idx >= pkg->type_count) return false;
    const napp_type_t *t = &pkg->types[p->type_idx];
    if (t->kind != sl->kind) return false;
    if (t->kind == 9u) {
        if (!sl->nominal_owner || !sl->nominal_name) return false;
        if (t->owner_module_str >= pkg->string_count || t->name_str >= pkg->string_count) return false;
        const napp_str_t *ow = &pkg->strings[t->owner_module_str];
        const napp_str_t *nm = &pkg->strings[t->name_str];
        size_t sl_ow_len = strlen(sl->nominal_owner);
        size_t sl_nm_len = strlen(sl->nominal_name);
        if (ow->length != sl_ow_len || nm->length != sl_nm_len) return false;
        if (memcmp(ow->bytes, sl->nominal_owner, sl_ow_len) != 0) return false;
        if (memcmp(nm->bytes, sl->nominal_name, sl_nm_len) != 0) return false;
    }
    return true;
}

bool napp_sig_matches_npm2(const napp_package_t *pkg, uint32_t sig_idx,
                           const napp_npm2_symbol_t *sym) {
    if (!pkg || !sym || sig_idx >= pkg->sig_count) return false;
    const napp_sig_t *s = &pkg->sigs[sig_idx];
    if (s->convention != sym->convention) return false;
    if (s->explicit_count != sym->explicit_count) return false;
    if ((s->receiver_param != NAPP_NONE) != sym->has_receiver) return false;
    if ((s->destination_param != NAPP_NONE) != sym->has_destination) return false;
    if (s->result_type >= pkg->type_count || pkg->types[s->result_type].kind != NP_TAG_RESULT) return false;

    if (sym->has_receiver) {
        if (!param_matches_npm2_slot(pkg, &pkg->params[s->receiver_param], &sym->receiver)) return false;
    }
    if (sym->has_destination) {
        if (!param_matches_npm2_slot(pkg, &pkg->params[s->destination_param], &sym->destination)) return false;
    }
    for (uint32_t i = 0; i < s->explicit_count; i++) {
        if (!param_matches_npm2_slot(pkg, &pkg->params[s->first_param + i], &sym->explicit_slots[i])) return false;
    }
    return true;
}

/* ---------------- Native Provider Registry & TOCTOU-Safe .so Loader ---------------- */

void napp_native_registry_init(napp_native_registry_t *reg) {
    if (!reg) return;
    memset(reg, 0, sizeof(*reg));
}

void napp_native_registry_free(napp_native_registry_t *reg) {
    if (!reg) return;
    if (reg->providers) {
        for (uint32_t i = 0; i < reg->count; i++) {
            free(reg->providers[i].provider_name);
            free(reg->providers[i].so_path);
            napp_npm2_free(&reg->providers[i].manifest);
            if (reg->providers[i].dl_handle) {
#ifdef _WIN32
                FreeLibrary((HMODULE)reg->providers[i].dl_handle);
#else
                dlclose(reg->providers[i].dl_handle);
                close(reg->providers[i].dl_fd);
#endif
            }
        }
        free(reg->providers);
    }
    memset(reg, 0, sizeof(*reg));
}

static bool validate_and_insert_provider(napp_native_registry_t *reg,
                                         const char *expected_provider_name,
                                         const char *so_path,
                                         const uint8_t sha256[32],
                                         void *dl_handle,
                                         const np_module_v1 *mod_desc,
                                         const uint64_t *live_epoch_ptr,
                                         mvp_diag_t *diag) {
    if (!mod_desc) {
        set_native_err(diag, NP_E_LINK, 0u, false, "nopen_native_v1 returned NULL");
        return false;
    }
    if (mod_desc->byte_size != (uint32_t)sizeof(np_module_v1)) {
        set_native_err(diag, NP_E_LINK, 0u, false, "np_module_v1 byte_size mismatch");
        return false;
    }
    if (mod_desc->abi_major != 1u || mod_desc->abi_minor != 1u) {
        set_native_err(diag, NP_E_LINK, 0u, false, "Incompatible native ABI version (expected 1.1)");
        return false;
    }
    if (!mod_desc->manifest || mod_desc->manifest_size < 16ULL ||
        mod_desc->manifest_size > NAPP_MAX_FILE_BYTES) {
        set_native_err(diag, NP_E_LINK, 0u, false, "Missing or oversized NPM2 manifest in np_module_v1");
        return false;
    }
    if (mod_desc->export_count > 0u && !mod_desc->exports) {
        set_native_err(diag, NP_E_LINK, 0u, false, "NULL exports table in np_module_v1");
        return false;
    }

    napp_npm2_manifest_t manifest;
    if (!napp_npm2_parse(mod_desc->manifest, (size_t)mod_desc->manifest_size, &manifest, diag)) {
        return false;
    }
    if (manifest.symbol_count != mod_desc->export_count) {
        napp_npm2_free(&manifest);
        set_native_err(diag, NP_E_LINK, 0u, false, "NPM2 symbolCount != np_module_v1.export_count");
        return false;
    }
    for (uint32_t i = 0; i < mod_desc->export_count; i++) {
        const np_export_v1 *ex = &mod_desc->exports[i];
        if (ex->byte_size != (uint32_t)sizeof(np_export_v1) ||
            ex->symbol_index != i ||
            !ex->callback) {
            napp_npm2_free(&manifest);
            set_native_err(diag, NP_E_LINK, 0u, false, "Invalid np_export_v1 record (size, index, or NULL callback)");
            return false;
        }
    }

    const char *pname = expected_provider_name ? expected_provider_name : manifest.module_name;
    size_t plen = strlen(pname);
    if (expected_provider_name &&
        (plen != manifest.module_name_len || memcmp(pname, manifest.module_name, plen) != 0)) {
        napp_npm2_free(&manifest);
        set_native_err(diag, NP_E_LINK, 0u, false, "Allowlist provider name does not match NPM2 moduleName");
        return false;
    }
    if (napp_native_registry_find(reg, (const uint8_t *)pname, (uint32_t)plen) != NULL) {
        napp_npm2_free(&manifest);
        set_native_err(diag, NP_E_LINK, 0u, false, "Duplicate native provider name in registry");
        return false;
    }

    if (reg->count >= reg->cap) {
        uint32_t ncap = (reg->cap == 0u) ? 4u : reg->cap * 2u;
        napp_native_provider_t *np = (napp_native_provider_t *)calloc(ncap, sizeof(napp_native_provider_t));
        if (!np) {
            napp_npm2_free(&manifest);
            set_native_err(diag, NP_E_RESOURCE, 0u, false, "OOM growing native provider registry");
            return false;
        }
        if (reg->providers && reg->count > 0u) {
            memcpy(np, reg->providers, (size_t)reg->count * sizeof(napp_native_provider_t));
        }
        free(reg->providers);
        reg->providers = np;
        reg->cap = ncap;
    }

    char *name_dup = (char *)malloc(plen + 1u);
    char *path_dup = NULL;
    if (so_path) {
        size_t slen = strlen(so_path);
        path_dup = (char *)malloc(slen + 1u);
        if (path_dup) memcpy(path_dup, so_path, slen + 1u);
    }
    if (!name_dup || (so_path && !path_dup)) {
        free(name_dup);
        free(path_dup);
        napp_npm2_free(&manifest);
        set_native_err(diag, NP_E_RESOURCE, 0u, false, "OOM duplicating native provider strings");
        return false;
    }
    memcpy(name_dup, pname, plen + 1u);

    napp_native_provider_t *slot = &reg->providers[reg->count++];
    memset(slot, 0, sizeof(*slot));
    slot->provider_name = name_dup;
    slot->so_path = path_dup;
    if (sha256) memcpy(slot->sha256, sha256, 32u);
    slot->dl_handle = dl_handle;
#ifndef _WIN32
    slot->dl_fd = -1;
#endif
    slot->module_desc = mod_desc;
    slot->manifest = manifest;
    slot->live_epoch_ptr = live_epoch_ptr;
    slot->expected_epoch = live_epoch_ptr ? *live_epoch_ptr : 0ULL;
    slot->host_data = NULL;
    return true;
}

#ifndef _WIN32
#ifdef __linux__
/* Copy the bytes into a private snapshot. Hash and inspect only that snapshot. */
static int sealed_library(int source, size_t size)
{
    int fd = (int)syscall(SYS_memfd_create, "napp-native", MFD_CLOEXEC | MFD_ALLOW_SEALING);
    if (fd < 0)
        return -1;
    uint8_t buffer[8192];
    size_t remaining = size;
    while (remaining) {
        size_t chunk = remaining < sizeof(buffer) ? remaining : sizeof(buffer);
        ssize_t bytes;
        do bytes = read(source, buffer, chunk); while (bytes < 0 && errno == EINTR);
        if (bytes <= 0)
            goto failed;
        for (ssize_t done = 0; done < bytes;) {
            ssize_t written = write(fd, buffer + done, (size_t)(bytes - done));
            if (written < 0 && errno == EINTR)
                continue;
            if (written <= 0)
                goto failed;
            done += written;
        }
        remaining -= (size_t)bytes;
    }
    if (fcntl(fd, F_ADD_SEALS, F_SEAL_WRITE | F_SEAL_SHRINK | F_SEAL_GROW | F_SEAL_SEAL) == 0)
        return fd;
failed:
    close(fd);
    return -1;
}

static void *load_verified_so(int fd) {
    /* glibc remembers aliases even after one dlclose if another user still holds
       the object. Give each load a distinct spelling of its procfs fd path. */
    static _Atomic uint64_t serial;
    uint64_t id = atomic_load_explicit(&serial, memory_order_relaxed);
    do {
        if (id == UINT64_MAX) return NULL;
    } while (!atomic_compare_exchange_weak_explicit(&serial, &id, id + 1u,
                                                      memory_order_relaxed, memory_order_relaxed));
    char path[sizeof("/proc/self/fd/") + 64u * 2u + 16u];
    char *suffix = path;
    static const char prefix[] = "/proc/self/fd/";
    memcpy(suffix, prefix, sizeof(prefix) - 1u);
    suffix += sizeof(prefix) - 1u;
    for (unsigned bit = 0; bit < 64u; ++bit) {
        *suffix++ = (id & (UINT64_C(1) << bit)) ? '.' : '/';
        *suffix++ = '/';
    }
    snprintf(suffix, sizeof(path) - (size_t)(suffix - path), "%d", fd);
#ifdef __ANDROID__
    const android_dlextinfo info = { .flags = ANDROID_DLEXT_USE_LIBRARY_FD, .library_fd = fd };
    return android_dlopen_ext(path, RTLD_NOW | RTLD_LOCAL, &info);
#else
    return dlopen(path, RTLD_NOW | RTLD_LOCAL);
#endif
}
#endif /* __linux__ */
#endif

bool napp_native_registry_load_so(napp_native_registry_t *reg,
                                  const char *expected_provider_name,
                                  const char *so_path,
                                  const char *expected_sha256_hex,
                                  const uint64_t *live_epoch_ptr,
                                  mvp_diag_t *diag) {
    if (!reg || !so_path || !so_path[0]) {
        set_native_err(diag, NP_E_PERMISSION, 0u, false, "Missing native .so path (default DENY)");
        return false;
    }
    if (!expected_sha256_hex) {
        set_native_err(diag, NP_E_PERMISSION, 0u, false, "Missing allowlist SHA-256 digest (default DENY)");
        return false;
    }
    uint8_t expected_digest[32];
    if (!napp_sha256_hex_parse(expected_sha256_hex, expected_digest)) {
        set_native_err(diag, NP_E_PERMISSION, 0u, false, "Invalid 64-hex SHA-256 allowlist digest");
        return false;
    }

#ifdef _WIN32
    /* Step 1: Open with FILE_FLAG_OPEN_REPARSE_POINT to reject symlinks/junctions */
    HANDLE fh = CreateFileA(so_path, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING,
                            FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OPEN_REPARSE_POINT, NULL);
    if (fh == INVALID_HANDLE_VALUE) {
        set_native_err(diag, NP_E_LINK, 0u, false, "Failed to open native .dll file");
        return false;
    }
    BY_HANDLE_FILE_INFORMATION finfo;
    if (!GetFileInformationByHandle(fh, &finfo)) {
        CloseHandle(fh);
        set_native_err(diag, NP_E_PERMISSION, 0u, false, "Failed inspecting native .dll file attributes");
        return false;
    }
    if ((finfo.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0u) {
        CloseHandle(fh);
        set_native_err(diag, NP_E_PERMISSION, 0u, false, "Symlink/reparse point rejected (TOCTOU guard)");
        return false;
    }
    uint64_t fsize = ((uint64_t)finfo.nFileSizeHigh << 32) | (uint64_t)finfo.nFileSizeLow;
    if ((finfo.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0u ||
        fsize == 0ULL || fsize > NAPP_MAX_FILE_BYTES) {
        CloseHandle(fh);
        set_native_err(diag, NP_E_PERMISSION, 0u, false, "Native .dll is not a valid regular file");
        return false;
    }
    uint8_t actual_digest[32];
    if (!napp_sha256_win_handle(fh, actual_digest)) {
        CloseHandle(fh);
        set_native_err(diag, NP_E_LINK, 0u, false, "Failed reading native .dll for SHA-256 verification");
        return false;
    }
    if (!napp_sha256_consttime_eq(actual_digest, expected_digest)) {
        CloseHandle(fh);
        set_native_err(diag, NP_E_PERMISSION, 0u, false, "Native .dll SHA-256 allowlist mismatch (DENY)");
        return false;
    }
    /* Keep handle open with FILE_SHARE_READ (no write/delete sharing) during LoadLibraryA */
    HMODULE hmod = LoadLibraryA(so_path);
    CloseHandle(fh);
    if (!hmod) {
        set_native_err(diag, NP_E_LINK, 0u, false, "LoadLibraryA failed for verified native .dll");
        return false;
    }
    FARPROC proc = GetProcAddress(hmod, "nopen_native_v1");
    if (!proc) {
        FreeLibrary(hmod);
        set_native_err(diag, NP_E_LINK, 0u, false, "Missing nopen_native_v1 entry symbol in native .dll");
        return false;
    }
    nopen_native_v1_fn entry_fn = NULL;
    memcpy(&entry_fn, &proc, sizeof(entry_fn));
    const np_module_v1 *mod_desc = entry_fn();
    void *handle = (void *)hmod;
    if (!validate_and_insert_provider(reg, expected_provider_name, so_path, actual_digest,
                                      handle, mod_desc, live_epoch_ptr, diag)) {
        FreeLibrary(hmod);
        return false;
    }
    return true;
#elif defined(__linux__)
    /* Step 1: Open strictly with O_NOFOLLOW to reject symlinks immediately */
    int fd = open(so_path, O_RDONLY | O_NOFOLLOW | O_CLOEXEC | O_NONBLOCK);
    if (fd < 0) {
        if (errno == ELOOP) {
            set_native_err(diag, NP_E_PERMISSION, 0u, false, "Symlink rejected by O_NOFOLLOW (TOCTOU guard)");
        } else {
            set_native_err(diag, NP_E_LINK, 0u, false, "Failed to open native .so file");
        }
        return false;
    }

    /* Step 2: Verify fstat(fd) is a regular file within size limits */
    struct stat st;
    if (fstat(fd, &st) != 0 || !S_ISREG(st.st_mode) ||
        st.st_size <= 0 || (uint64_t)st.st_size > NAPP_MAX_FILE_BYTES) {
        close(fd);
        set_native_err(diag, NP_E_PERMISSION, 0u, false, "Native .so is not a valid regular file");
        return false;
    }

    size_t size = (size_t)st.st_size;
    int sealed = sealed_library(fd, size);
    close(fd);
    if (sealed < 0) {
        set_native_err(diag, NP_E_PERMISSION, 0u, false, "SIPAHI-001: could not seal native ELF snapshot");
        return false;
    }
    fd = sealed;
    uint8_t actual_digest[32];
    if (!napp_sha256_fd(fd, actual_digest) || !napp_sha256_consttime_eq(actual_digest, expected_digest)) {
        close(fd);
        set_native_err(diag, NP_E_PERMISSION, 0u, false, "Native .so SHA-256 allowlist mismatch (DENY)");
        return false;
    }
    const uint8_t *image = mmap(NULL, size, PROT_READ, MAP_PRIVATE, fd, 0);
    if (image == MAP_FAILED) {
        close(fd);
        set_native_err(diag, NP_E_LINK, 0u, false, "Failed mapping sealed native ELF snapshot");
        return false;
    }
    const char *reason = native_elf_precheck(image, size);
    munmap((void *)image, size);
    if (reason) {
        close(fd);
        set_native_err(diag, NP_E_PERMISSION, 0u, false, reason);
        return false;
    }

    dlerror();
    void *handle = load_verified_so(fd);
    if (!handle) {
        close(fd);
        set_native_err(diag, NP_E_LINK, 0u, false, "dlopen(/proc/self/fd) failed for verified native .so");
        return false;
    }

    /* Step 5: Resolve normative ABI 1.1 entry symbol nopen_native_v1 */
    dlerror();
    void *sym = dlsym(handle, "nopen_native_v1");
    if (!sym) {
        dlclose(handle);
        close(fd);
        set_native_err(diag, NP_E_LINK, 0u, false, "Missing nopen_native_v1 entry symbol in native .so");
        return false;
    }
    nopen_native_v1_fn entry_fn = NULL;
    memcpy(&entry_fn, &sym, sizeof(entry_fn));
    const np_module_v1 *mod_desc = entry_fn();

    if (!validate_and_insert_provider(reg, expected_provider_name, so_path, actual_digest,
                                      handle, mod_desc, live_epoch_ptr, diag)) {
        dlclose(handle);
        close(fd);
        return false;
    }
    reg->providers[reg->count - 1u].dl_fd = fd;
    return true;
#else
    (void)expected_provider_name;
    (void)live_epoch_ptr;
    set_native_err(diag, NP_E_PERMISSION, 0u, false, "Sealed native ELF loading is unavailable");
    return false;
#endif
}

bool napp_native_registry_register_static(napp_native_registry_t *reg,
                                          const char *expected_provider_name,
                                          const np_module_v1 *mod_desc,
                                          const uint64_t *live_epoch_ptr,
                                          mvp_diag_t *diag) {
    if (!reg || !mod_desc) {
        set_native_err(diag, NP_E_LINK, 0u, false, "NULL native registry or module descriptor");
        return false;
    }
    uint8_t zero_hash[32];
    memset(zero_hash, 0, sizeof(zero_hash));
    return validate_and_insert_provider(reg, expected_provider_name, NULL, zero_hash,
                                        NULL, mod_desc, live_epoch_ptr, diag);
}

const napp_native_provider_t *napp_native_registry_find(const napp_native_registry_t *reg,
                                                        const uint8_t *provider_name,
                                                        uint32_t provider_len) {
    if (!reg || !provider_name) return NULL;
    for (uint32_t i = 0; i < reg->count; i++) {
        const napp_native_provider_t *p = &reg->providers[i];
        size_t plen = strlen(p->provider_name);
        if (plen == (size_t)provider_len && memcmp(p->provider_name, provider_name, plen) == 0) {
            return p;
        }
    }
    return NULL;
}

bool napp_native_provider_find_symbol(const napp_native_provider_t *prov,
                                      const uint8_t *symbol_name,
                                      uint32_t symbol_len,
                                      uint32_t *out_sym_idx) {
    if (!prov || !symbol_name) return false;
    for (uint32_t i = 0; i < prov->manifest.symbol_count; i++) {
        const napp_npm2_symbol_t *s = &prov->manifest.symbols[i];
        if (s->name_len == symbol_len && memcmp(s->name, symbol_name, symbol_len) == 0) {
            if (out_sym_idx) *out_sym_idx = i;
            return true;
        }
    }
    return false;
}
