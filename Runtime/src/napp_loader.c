#include "napp_loader.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

static void set_fmt_err(mvp_diag_t *diag, uint64_t offset, const char *msg) {
    if (!diag) return;
    memset(diag, 0, sizeof(*diag));
    diag->abi_status = NP_E_FORMAT;
    diag->proto_diag = MVP_PROTO_NONE;
    diag->byte_offset = offset;
    diag->has_offset = true;
    snprintf(diag->message, sizeof(diag->message), "%s", msg);
}

static void set_proto_err(mvp_diag_t *diag, np_status abi, mvp_proto_diag_t proto,
                          uint64_t offset, bool has_offset, const char *msg) {
    if (!diag) return;
    memset(diag, 0, sizeof(*diag));
    diag->abi_status = abi;
    diag->proto_diag = proto;
    diag->byte_offset = offset;
    diag->has_offset = has_offset;
    snprintf(diag->message, sizeof(diag->message), "%s", msg);
}

static uint16_t read_u16_le(const uint8_t *p) {
    return (uint16_t)((uint16_t)p[0] | ((uint16_t)p[1] << 8));
}

static uint32_t read_u32_le(const uint8_t *p) {
    return (uint32_t)p[0] |
           ((uint32_t)p[1] << 8) |
           ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static uint64_t read_u64_le(const uint8_t *p) {
    return (uint64_t)read_u32_le(p) | ((uint64_t)read_u32_le(p + 4) << 32);
}

static bool validate_utf8_strict(const uint8_t *buf, uint32_t len, bool *out_has_nul) {
    bool has_nul = false;
    uint32_t i = 0;
    while (i < len) {
        uint8_t b0 = buf[i];
        if (b0 < 0x80u) {
            if (b0 == 0x00u) has_nul = true;
            i += 1;
        } else if (b0 >= 0xC2u && b0 <= 0xDFu) {
            if (i + 1 >= len) return false;
            uint8_t b1 = buf[i + 1];
            if ((b1 & 0xC0u) != 0x80u) return false;
            i += 2;
        } else if (b0 >= 0xE0u && b0 <= 0xEFu) {
            if (i + 2 >= len) return false;
            uint8_t b1 = buf[i + 1];
            uint8_t b2 = buf[i + 2];
            if ((b1 & 0xC0u) != 0x80u || (b2 & 0xC0u) != 0x80u) return false;
            if (b0 == 0xE0u && b1 < 0xA0u) return false; /* overlong */
            if (b0 == 0xEDu && b1 >= 0xA0u) return false; /* UTF-16 surrogate */
            i += 3;
        } else if (b0 >= 0xF0u && b0 <= 0xF4u) {
            if (i + 3 >= len) return false;
            uint8_t b1 = buf[i + 1];
            uint8_t b2 = buf[i + 2];
            uint8_t b3 = buf[i + 3];
            if ((b1 & 0xC0u) != 0x80u || (b2 & 0xC0u) != 0x80u || (b3 & 0xC0u) != 0x80u) return false;
            if (b0 == 0xF0u && b1 < 0x90u) return false; /* overlong */
            if (b0 == 0xF4u && b1 > 0x8Fu) return false; /* > U+10FFFF */
            i += 4;
        } else {
            return false;
        }
    }
    *out_has_nul = has_nul;
    return true;
}

static int compare_bytes_lex(const uint8_t *a, uint32_t alen, const uint8_t *b, uint32_t blen) {
    uint32_t m = alen < blen ? alen : blen;
    if (m > 0) {
        int c = memcmp(a, b, m);
        if (c != 0) return c;
    }
    if (alen < blen) return -1;
    if (alen > blen) return 1;
    return 0;
}

static bool valid_ident_str(const napp_package_t *pkg, uint32_t idx) {
    if (idx >= pkg->string_count) return false;
    if (pkg->strings[idx].length == 0 || pkg->strings[idx].has_nul) return false;
    return true;
}

static bool validate_param_abi81(const napp_package_t *pkg, const napp_param_t *p) {
    if (p->type_idx >= pkg->type_count) return false;
    if ((p->required_roles & ~NP_ROLE_ALL_MASK) != 0) return false;
    if (p->mode > NP_MODE_ROW) return false;

    uint32_t kind = pkg->types[p->type_idx].kind;
    if ((p->required_roles & NP_ROLE_DESTROY) != 0 &&
        (p->required_roles & NP_ROLE_CONFIGURE) == 0) {
        return false;
    }
    if (p->mode == NP_MODE_VALUE) {
        if (kind == 9) return false; /* Nominal VALUE forbidden */
        if ((p->required_roles & ~(NP_ROLE_READ | NP_ROLE_CONFIGURE)) != 0) return false;
    } else if (p->mode == NP_MODE_REF) {
        if (kind != 6 && kind != 9) return false; /* REF only KOMUT or nominal */
        if ((p->required_roles & NP_ROLE_ROW) != 0) return false;
    } else if (p->mode == NP_MODE_ROW) {
        if ((p->required_roles & NP_ROLE_ROW) == 0) return false;
        if ((p->required_roles & (NP_ROLE_READ | NP_ROLE_CONFIGURE)) == 0) return false;
    }
    return true;
}

static bool validate_sig_abi83(const napp_package_t *pkg, const napp_sig_t *s) {
    if (s->explicit_count > NAPP_MAX_LOCALS) return false;
    uint32_t end_p = 0;
    if (s->explicit_count == 0) {
        if (s->first_param != 0) return false;
    } else {
        if (!napp_checked_add_u32(s->first_param, s->explicit_count, &end_p)) return false;
        if (end_p > pkg->param_count) return false;
    }
    if (s->destination_param != NAPP_NONE && s->destination_param >= pkg->param_count) return false;
    if (s->receiver_param != NAPP_NONE && s->receiver_param >= pkg->param_count) return false;
    if (s->receiver_param != NAPP_NONE && s->receiver_param == s->destination_param) return false;
    if (s->explicit_count > 0) {
        if (s->receiver_param != NAPP_NONE &&
            s->receiver_param >= s->first_param && s->receiver_param < end_p) return false;
        if (s->destination_param != NAPP_NONE &&
            s->destination_param >= s->first_param && s->destination_param < end_p) return false;
    }
    if (s->result_type >= pkg->type_count || pkg->types[s->result_type].kind != NP_TAG_RESULT) return false;
    if (s->convention > NP_CONV_INNER) return false;

    if (s->convention == NP_CONV_ORDINARY) {
        if (s->receiver_param != NAPP_NONE || s->destination_param != NAPP_NONE) return false;
    } else if (s->convention == NP_CONV_EXTERNAL) {
        if (s->receiver_param == NAPP_NONE || s->destination_param != NAPP_NONE) return false;
        if (pkg->params[s->receiver_param].mode != NP_MODE_REF) return false;
    } else if (s->convention == NP_CONV_INNER) {
        if (s->receiver_param == NAPP_NONE) return false;
        if (pkg->params[s->receiver_param].mode != NP_MODE_REF) return false;
    }
    if (s->destination_param != NAPP_NONE) {
        const napp_param_t *dp = &pkg->params[s->destination_param];
        if (dp->mode != NP_MODE_REF || (dp->required_roles & NP_ROLE_TRANSFER) == 0) return false;
    }
    return true;
}

void napp_package_free(napp_package_t *pkg) {
    if (!pkg) return;
    if (pkg->consts) {
        for (uint32_t i = 0; i < pkg->const_count; i++) {
            free(pkg->consts[i].list_ids);
        }
    }
    free(pkg->raw_copy);
    free(pkg->strings);
    free(pkg->types);
    free(pkg->consts);
    free(pkg->params);
    free(pkg->sigs);
    free(pkg->funcs);
    free(pkg->code);
    free(pkg->sources);
    free(pkg->maps);
    free(pkg->imports);
    free(pkg->exports);
    free(pkg->globals);
    free(pkg->policies);
    memset(pkg, 0, sizeof(*pkg));
}

bool napp_load_bytes(const uint8_t *bytes, size_t size, napp_package_t *out_pkg, mvp_diag_t *diag) {
    static const uint32_t expected_strides[NAPP_SECTION_COUNT] = {
        0u, 16u, 0u, 16u, 24u, 40u, 16u, 8u, 32u, 24u, 8u, 12u, 16u
    };

    memset(out_pkg, 0, sizeof(*out_pkg));
    if (diag) memset(diag, 0, sizeof(*diag));

    if (!bytes) {
        set_fmt_err(diag, 0, "Null package buffer");
        return false;
    }
    if ((uint64_t)size > NAPP_MAX_FILE_BYTES) {
        set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, 0, true,
                      "File exceeds 256 MiB ABI limit");
        return false;
    }
    if (size < NAPP_FIRST_SECTION_OFFSET) {
        set_fmt_err(diag, 0, "File smaller than 48-byte header + 416-byte section directory");
        return false;
    }

    out_pkg->raw_copy = (uint8_t *)malloc(size);
    if (!out_pkg->raw_copy) {
        set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, false,
                      "Failed to allocate buffer for package bytes");
        return false;
    }
    memcpy(out_pkg->raw_copy, bytes, size);
    out_pkg->raw_size = size;
    const uint8_t *buf = out_pkg->raw_copy;

    /* 1. Header (48 bytes) */
    memcpy(out_pkg->header.magic, buf, 4);
    bool is_napp = (memcmp(buf, "NAPP", 4) == 0);
    bool is_nnbl = (memcmp(buf, "NNBL", 4) == 0);
    if (!is_napp && !is_nnbl) {
        set_fmt_err(diag, 0, "Invalid magic (expected NAPP or NNBL)");
        napp_package_free(out_pkg);
        return false;
    }
    out_pkg->is_library = is_nnbl;

    out_pkg->header.major = read_u16_le(buf + 4);
    out_pkg->header.minor = read_u16_le(buf + 6);
    bool has_templates = is_nnbl && out_pkg->header.minor == 2u;
    if (out_pkg->header.major != 1u || (out_pkg->header.minor != 1u && !has_templates)) {
        set_fmt_err(diag, 4, "Unsupported package ABI version");
        napp_package_free(out_pkg);
        return false;
    }

    out_pkg->header.header_size = read_u32_le(buf + 8);
    out_pkg->header.section_count = read_u32_le(buf + 12);
    if (out_pkg->header.header_size != NAPP_HEADER_SIZE) {
        set_fmt_err(diag, 8, "Invalid headerSize (expected 48)");
        napp_package_free(out_pkg);
        return false;
    }
    uint32_t section_count = NAPP_SECTION_COUNT + (has_templates ? 1u : 0u);
    uint64_t directory_end = NAPP_HEADER_SIZE + (uint64_t)section_count * NAPP_DIR_ENTRY_SIZE;
    if (out_pkg->header.section_count != section_count || directory_end > (uint64_t)size) {
        set_fmt_err(diag, 12, "Invalid section directory size");
        napp_package_free(out_pkg);
        return false;
    }

    out_pkg->header.file_size = read_u64_le(buf + 16);
    if (out_pkg->header.file_size != (uint64_t)size) {
        set_fmt_err(diag, 16, "Header fileSize does not match actual file byte length");
        napp_package_free(out_pkg);
        return false;
    }

    out_pkg->header.entry_func = read_u32_le(buf + 24);
    out_pkg->header.module_name_str = read_u32_le(buf + 28);
    out_pkg->header.section_dir_offset = read_u64_le(buf + 32);
    out_pkg->header.flags = read_u32_le(buf + 40);
    out_pkg->header.reserved = read_u32_le(buf + 44);

    if (out_pkg->header.section_dir_offset != NAPP_HEADER_SIZE) {
        set_fmt_err(diag, 32, "Invalid sectionDirectoryOffset (expected 48)");
        napp_package_free(out_pkg);
        return false;
    }
    if (out_pkg->header.flags != 0u) {
        set_fmt_err(diag, 40, "Nonzero header flags");
        napp_package_free(out_pkg);
        return false;
    }
    if (out_pkg->header.reserved != 0u) {
        set_fmt_err(diag, 44, "Nonzero header reserved field");
        napp_package_free(out_pkg);
        return false;
    }

    /* 2. Section directory. A v1.2 library ends with compile-time template metadata. */
    uint64_t prev_end = directory_end;
    napp_section_dir_t template_section = {0};
    for (uint32_t i = 0; i < section_count; i++) {
        uint64_t dpos = NAPP_HEADER_SIZE + (uint64_t)i * NAPP_DIR_ENTRY_SIZE;
        napp_section_dir_t *d = i == NAPP_SECTION_COUNT ? &template_section : &out_pkg->dirs[i];
        d->id = read_u16_le(buf + dpos);
        d->flags = read_u16_le(buf + dpos + 2);
        d->count = read_u32_le(buf + dpos + 4);
        d->offset = read_u64_le(buf + dpos + 8);
        d->length = read_u64_le(buf + dpos + 16);
        d->stride = read_u32_le(buf + dpos + 24);
        d->reserved = read_u32_le(buf + dpos + 28);

        if (d->id != (uint16_t)(i + 1u)) {
            set_fmt_err(diag, dpos, "Section directory ID out of canonical order");
            napp_package_free(out_pkg);
            return false;
        }
        if (d->flags != 0u) {
            set_fmt_err(diag, dpos + 2, "Nonzero section directory flags");
            napp_package_free(out_pkg);
            return false;
        }
        if (d->reserved != 0u) {
            set_fmt_err(diag, dpos + 28, "Nonzero section directory reserved field");
            napp_package_free(out_pkg);
            return false;
        }
        if (d->count > NAPP_MAX_RECORDS) {
            set_fmt_err(diag, dpos + 4, "Section record count exceeds ABI cap (16,777,216)");
            napp_package_free(out_pkg);
            return false;
        }
        uint32_t expected_stride = i == NAPP_SECTION_COUNT ? 0u : expected_strides[i];
        if (d->stride != expected_stride) {
            set_fmt_err(diag, dpos + 24, "Unexpected section stride");
            napp_package_free(out_pkg);
            return false;
        }

        uint64_t expected_off = 0;
        if (!napp_checked_align8_u64(prev_end, &expected_off)) {
            set_fmt_err(diag, dpos + 8, "Alignment arithmetic overflow");
            napp_package_free(out_pkg);
            return false;
        }
        if (d->offset != expected_off) {
            set_fmt_err(diag, dpos + 8, "Section offset violates canonical alignment/non-overlap");
            napp_package_free(out_pkg);
            return false;
        }
        if (expected_off > (uint64_t)size) {
            set_fmt_err(diag, dpos + 8, "Section offset exceeds file size");
            napp_package_free(out_pkg);
            return false;
        }
        /* All canonical padding bytes between sections must be zero */
        for (uint64_t pad = prev_end; pad < expected_off; pad++) {
            if (buf[pad] != 0u) {
                set_fmt_err(diag, pad, "Nonzero canonical alignment padding byte");
                napp_package_free(out_pkg);
                return false;
            }
        }

        if (d->stride != 0u) {
            uint64_t expected_len = 0;
            if (!napp_checked_mul_u64((uint64_t)d->count, (uint64_t)d->stride, &expected_len) ||
                expected_len != d->length) {
                set_fmt_err(diag, dpos + 16, "Fixed section count*stride != byteLength");
                napp_package_free(out_pkg);
                return false;
            }
        } else if (d->count == 0u && d->length != 0u) {
            set_fmt_err(diag, dpos + 16, "Empty variable section has nonzero byteLength");
            napp_package_free(out_pkg);
            return false;
        }

        uint64_t sec_end = 0;
        if (!napp_checked_add_u64(d->offset, d->length, &sec_end) || sec_end > (uint64_t)size) {
            set_fmt_err(diag, dpos + 16, "Section offset + byteLength overflows or exceeds EOF");
            napp_package_free(out_pkg);
            return false;
        }
        if (i == NAPP_SECTION_COUNT) {
            const uint8_t *data = buf + d->offset;
            uint32_t source_bytes = d->length >= 12u ? read_u32_le(data + 4) : 0u;
            uint32_t table_bytes = d->length >= 12u ? read_u32_le(data + 8) : 0u;
            bool ignored_nul;
            if (d->count != 1u || d->length < 13u || d->length > (4u * 1024u * 1024u) ||
                read_u32_le(data) != 1u || source_bytes == 0u ||
                12u + (uint64_t)source_bytes + table_bytes != d->length ||
                !validate_utf8_strict(data + 12, source_bytes, &ignored_nul) ||
                !validate_utf8_strict(data + 12 + source_bytes, table_bytes, &ignored_nul)) {
                set_fmt_err(diag, d->offset, "Invalid template metadata envelope");
                napp_package_free(out_pkg);
                return false;
            }
        }
        prev_end = sec_end;
    }

    if (prev_end != (uint64_t)size) {
        set_fmt_err(diag, prev_end, "Trailing bytes after section directory payloads");
        napp_package_free(out_pkg);
        return false;
    }

    /* 3. Section 1: STR (variable) */
    {
        const napp_section_dir_t *d = &out_pkg->dirs[NAPP_SEC_STR - 1];
        uint64_t min_bytes = 0;
        if (!napp_checked_mul_u64((uint64_t)d->count, 4ULL, &min_bytes) || min_bytes > d->length) {
            set_fmt_err(diag, 48ULL + (NAPP_SEC_STR - 1ULL) * 32ULL + 4ULL,
                        "STR count * 4 exceeds section byteLength");
            napp_package_free(out_pkg);
            return false;
        }
        out_pkg->string_count = d->count;
        if (d->count > 0) {
            out_pkg->strings = (napp_str_t *)calloc(d->count, sizeof(napp_str_t));
            if (!out_pkg->strings) {
                set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, d->offset, true, "OOM allocating STR");
                napp_package_free(out_pkg);
                return false;
            }
        }
        uint64_t pos = d->offset;
        uint64_t end = d->offset + d->length;
        for (uint32_t i = 0; i < d->count; i++) {
            if (end - pos < 4ULL) {
                set_fmt_err(diag, pos, "Truncated STR length prefix");
                napp_package_free(out_pkg);
                return false;
            }
            uint32_t slen = read_u32_le(buf + pos);
            pos += 4ULL;
            if (slen > NAPP_MAX_STRING_BYTES || (uint64_t)slen > end - pos) {
                set_fmt_err(diag, pos - 4ULL, "STR byteCount exceeds limit or section bounds");
                napp_package_free(out_pkg);
                return false;
            }
            bool has_nul = false;
            if (!validate_utf8_strict(buf + pos, slen, &has_nul)) {
                set_fmt_err(diag, pos, "Invalid UTF-8 in STR section");
                napp_package_free(out_pkg);
                return false;
            }
            out_pkg->strings[i].bytes = buf + pos;
            out_pkg->strings[i].length = slen;
            out_pkg->strings[i].has_nul = has_nul;
            if (i > 0) {
                if (compare_bytes_lex(out_pkg->strings[i - 1].bytes, out_pkg->strings[i - 1].length,
                                      out_pkg->strings[i].bytes, out_pkg->strings[i].length) >= 0) {
                    set_fmt_err(diag, pos, "STR section not strictly sorted and unique bytewise");
                    napp_package_free(out_pkg);
                    return false;
                }
            }
            pos += (uint64_t)slen;
        }
        if (pos != end) {
            set_fmt_err(diag, pos, "STR section contains unconsumed trailing bytes");
            napp_package_free(out_pkg);
            return false;
        }
    }

    if (!valid_ident_str(out_pkg, out_pkg->header.module_name_str)) {
        set_fmt_err(diag, 28, "Header moduleName STR index invalid or contains NUL");
        napp_package_free(out_pkg);
        return false;
    }

    /* 4. Section 2: TYPE (stride 16) */
    {
        const napp_section_dir_t *d = &out_pkg->dirs[NAPP_SEC_TYPE - 1];
        out_pkg->type_count = d->count;
        if (d->count > 0) {
            out_pkg->types = (napp_type_t *)calloc(d->count, sizeof(napp_type_t));
            if (!out_pkg->types) {
                set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, d->offset, true, "OOM allocating TYPE");
                napp_package_free(out_pkg);
                return false;
            }
        }
        for (uint32_t i = 0; i < d->count; i++) {
            uint64_t pos = d->offset + (uint64_t)i * 16ULL;
            uint32_t kind = read_u32_le(buf + pos);
            uint32_t name = read_u32_le(buf + pos + 4);
            uint32_t owner = read_u32_le(buf + pos + 8);
            uint32_t rsv = read_u32_le(buf + pos + 12);
            if (rsv != 0u) {
                set_fmt_err(diag, pos + 12, "Nonzero TYPE reserved field");
                napp_package_free(out_pkg);
                return false;
            }
            if (kind < 1u || kind > 9u) {
                set_fmt_err(diag, pos, "Invalid TYPE kind (must be 1..9)");
                napp_package_free(out_pkg);
                return false;
            }
            if (kind <= 8u) {
                if (name != NAPP_NONE || owner != NAPP_NONE) {
                    set_fmt_err(diag, pos + 4, "Built-in TYPE must have NONE name and ownerModule");
                    napp_package_free(out_pkg);
                    return false;
                }
            } else {
                if (!valid_ident_str(out_pkg, name) || !valid_ident_str(out_pkg, owner)) {
                    set_fmt_err(diag, pos + 4, "Nominal TYPE requires valid non-NUL name and ownerModule");
                    napp_package_free(out_pkg);
                    return false;
                }
            }
            out_pkg->types[i].kind = kind;
            out_pkg->types[i].name_str = name;
            out_pkg->types[i].owner_module_str = owner;
            if (i > 0) {
                const napp_type_t *prev = &out_pkg->types[i - 1];
                bool lt = (prev->kind < kind) ||
                          (prev->kind == kind && prev->owner_module_str < owner) ||
                          (prev->kind == kind && prev->owner_module_str == owner && prev->name_str < name);
                if (!lt) {
                    set_fmt_err(diag, pos, "TYPE section not strictly sorted by (kind, owner, name)");
                    napp_package_free(out_pkg);
                    return false;
                }
            }
        }
    }

    /* 5. Section 3: CONST (variable) */
    {
        const napp_section_dir_t *d = &out_pkg->dirs[NAPP_SEC_CONST - 1];
        uint64_t min_bytes = 0;
        if (!napp_checked_mul_u64((uint64_t)d->count, 8ULL, &min_bytes) || min_bytes > d->length) {
            set_fmt_err(diag, 48ULL + (NAPP_SEC_CONST - 1ULL) * 32ULL + 4ULL,
                        "CONST count * 8 exceeds section byteLength");
            napp_package_free(out_pkg);
            return false;
        }
        out_pkg->const_count = d->count;
        if (d->count > 0) {
            out_pkg->consts = (napp_const_t *)calloc(d->count, sizeof(napp_const_t));
            if (!out_pkg->consts) {
                set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, d->offset, true, "OOM allocating CONST");
                napp_package_free(out_pkg);
                return false;
            }
        }
        uint64_t pos = d->offset;
        uint64_t end = d->offset + d->length;
        for (uint32_t i = 0; i < d->count; i++) {
            if (end - pos < 8ULL) {
                set_fmt_err(diag, pos, "Truncated CONST record header");
                napp_package_free(out_pkg);
                return false;
            }
            uint8_t tag = buf[pos];
            uint8_t flg = buf[pos + 1];
            uint16_t rsv = read_u16_le(buf + pos + 2);
            uint32_t blen = read_u32_le(buf + pos + 4);
            if (flg != 0u || rsv != 0u) {
                set_fmt_err(diag, pos + 1, "Nonzero CONST flags or reserved");
                napp_package_free(out_pkg);
                return false;
            }
            pos += 8ULL;
            if ((uint64_t)blen > end - pos) {
                set_fmt_err(diag, pos - 4ULL, "CONST bodyLength exceeds section bounds");
                napp_package_free(out_pkg);
                return false;
            }
            napp_const_t *c = &out_pkg->consts[i];
            c->tag = tag;
            c->body_len = blen;
            switch (tag) {
                case NP_TAG_NULL:
                    if (blen != 0u) {
                        set_fmt_err(diag, pos - 4ULL, "NULL CONST must have bodyLength 0");
                        napp_package_free(out_pkg);
                        return false;
                    }
                    c->bits = 0;
                    break;
                case NP_TAG_INT:
                    if (blen != 8u) {
                        set_fmt_err(diag, pos - 4ULL, "INT CONST must have bodyLength 8");
                        napp_package_free(out_pkg);
                        return false;
                    }
                    c->bits = read_u64_le(buf + pos);
                    break;
                case NP_TAG_DEC: {
                    if (blen != 8u) {
                        set_fmt_err(diag, pos - 4ULL, "DEC CONST must have bodyLength 8");
                        napp_package_free(out_pkg);
                        return false;
                    }
                    uint64_t bits = read_u64_le(buf + pos);
                    if ((bits & 0x7FF0000000000000ULL) == 0x7FF0000000000000ULL) {
                        set_fmt_err(diag, pos, "DEC CONST must be finite binary64");
                        napp_package_free(out_pkg);
                        return false;
                    }
                    c->bits = bits;
                    break;
                }
                case NP_TAG_BYTE:
                    if (blen != 1u) {
                        set_fmt_err(diag, pos - 4ULL, "BYTE CONST must have bodyLength 1");
                        napp_package_free(out_pkg);
                        return false;
                    }
                    c->bits = (uint64_t)buf[pos];
                    break;
                case NP_TAG_CHAR: {
                    if (blen != 4u) {
                        set_fmt_err(diag, pos - 4ULL, "CHAR CONST must have bodyLength 4");
                        napp_package_free(out_pkg);
                        return false;
                    }
                    uint32_t cp = read_u32_le(buf + pos);
                    if (cp > 0x10FFFFu || (cp >= 0xD800u && cp <= 0xDFFFu)) {
                        set_fmt_err(diag, pos, "CHAR CONST is not a valid Unicode scalar");
                        napp_package_free(out_pkg);
                        return false;
                    }
                    c->bits = (uint64_t)cp;
                    break;
                }
                case NP_TAG_TEXT: {
                    if (blen != 4u) {
                        set_fmt_err(diag, pos - 4ULL, "TEXT CONST must have bodyLength 4");
                        napp_package_free(out_pkg);
                        return false;
                    }
                    uint32_t sidx = read_u32_le(buf + pos);
                    if (sidx >= out_pkg->string_count) {
                        set_fmt_err(diag, pos, "TEXT CONST STR index out of range");
                        napp_package_free(out_pkg);
                        return false;
                    }
                    c->bits = (uint64_t)sidx;
                    break;
                }
                case NP_TAG_LIST: {
                    if (blen < 4u) {
                        set_fmt_err(diag, pos - 4ULL, "LIST CONST bodyLength < 4");
                        napp_package_free(out_pkg);
                        return false;
                    }
                    uint32_t n = read_u32_le(buf + pos);
                    uint64_t need = 0;
                    if (!napp_checked_mul_u64((uint64_t)n, 4ULL, &need) ||
                        !napp_checked_add_u64(need, 4ULL, &need) ||
                        need != (uint64_t)blen) {
                        set_fmt_err(diag, pos, "LIST CONST length mismatch");
                        napp_package_free(out_pkg);
                        return false;
                    }
                    c->list_len = n;
                    if (n > 0) {
                        c->list_ids = (uint32_t *)malloc((size_t)n * sizeof(uint32_t));
                        if (!c->list_ids) {
                            set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, pos, true,
                                          "OOM allocating LIST CONST");
                            napp_package_free(out_pkg);
                            return false;
                        }
                        for (uint32_t k = 0; k < n; k++) {
                            uint32_t cid = read_u32_le(buf + pos + 4ULL + (uint64_t)k * 4ULL);
                            if (cid >= i) {
                                set_fmt_err(diag, pos + 4ULL + (uint64_t)k * 4ULL,
                                            "LIST CONST reference must be strictly smaller index");
                                napp_package_free(out_pkg);
                                return false;
                            }
                            c->list_ids[k] = cid;
                        }
                    }
                    break;
                }
                default:
                    set_fmt_err(diag, pos - 8ULL, "Forbidden or unknown CONST tag");
                    napp_package_free(out_pkg);
                    return false;
            }
            pos += (uint64_t)blen;
        }
        if (pos != end) {
            set_fmt_err(diag, pos, "CONST section contains unconsumed trailing bytes");
            napp_package_free(out_pkg);
            return false;
        }
    }

    /* 6. Section 4: PARAM (stride 16) */
    {
        const napp_section_dir_t *d = &out_pkg->dirs[NAPP_SEC_PARAM - 1];
        out_pkg->param_count = d->count;
        if (d->count > 0) {
            out_pkg->params = (napp_param_t *)calloc(d->count, sizeof(napp_param_t));
            if (!out_pkg->params) {
                set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, d->offset, true, "OOM allocating PARAM");
                napp_package_free(out_pkg);
                return false;
            }
        }
        for (uint32_t i = 0; i < d->count; i++) {
            uint64_t pos = d->offset + (uint64_t)i * 16ULL;
            out_pkg->params[i].type_idx = read_u32_le(buf + pos);
            out_pkg->params[i].required_roles = read_u32_le(buf + pos + 4);
            out_pkg->params[i].mode = read_u32_le(buf + pos + 8);
            uint32_t rsv = read_u32_le(buf + pos + 12);
            if (rsv != 0u) {
                set_fmt_err(diag, pos + 12, "Nonzero PARAM reserved field");
                napp_package_free(out_pkg);
                return false;
            }
            if (!validate_param_abi81(out_pkg, &out_pkg->params[i])) {
                set_fmt_err(diag, pos, "PARAM violates ABI 1.1 §8.1 type/mode/role matrix");
                napp_package_free(out_pkg);
                return false;
            }
        }
    }

    /* 7. Section 5: SIG (stride 24) */
    {
        const napp_section_dir_t *d = &out_pkg->dirs[NAPP_SEC_SIG - 1];
        out_pkg->sig_count = d->count;
        if (d->count > 0) {
            out_pkg->sigs = (napp_sig_t *)calloc(d->count, sizeof(napp_sig_t));
            if (!out_pkg->sigs) {
                set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, d->offset, true, "OOM allocating SIG");
                napp_package_free(out_pkg);
                return false;
            }
        }
        for (uint32_t i = 0; i < d->count; i++) {
            uint64_t pos = d->offset + (uint64_t)i * 24ULL;
            napp_sig_t *s = &out_pkg->sigs[i];
            s->first_param = read_u32_le(buf + pos);
            s->explicit_count = read_u32_le(buf + pos + 4);
            s->destination_param = read_u32_le(buf + pos + 8);
            s->receiver_param = read_u32_le(buf + pos + 12);
            s->result_type = read_u32_le(buf + pos + 16);
            s->convention = read_u32_le(buf + pos + 20);
            if (!validate_sig_abi83(out_pkg, s)) {
                set_fmt_err(diag, pos, "SIG violates ABI 1.1 §4/§8.3 constraints");
                napp_package_free(out_pkg);
                return false;
            }
        }
    }

    /* 8. Section 6: FUNC (stride 40) & Section 7: CODE (stride 16) */
    {
        const napp_section_dir_t *df = &out_pkg->dirs[NAPP_SEC_FUNC - 1];
        const napp_section_dir_t *dc = &out_pkg->dirs[NAPP_SEC_CODE - 1];
        if (df->count == 0u && !has_templates) {
            set_fmt_err(diag, df->offset, "FUNC section cannot be empty in NAPP");
            napp_package_free(out_pkg);
            return false;
        }
        out_pkg->func_count = df->count;
        out_pkg->code_count = dc->count;
        if (df->count > 0u)
            out_pkg->funcs = (napp_func_t *)calloc(df->count, sizeof(napp_func_t));
        if (dc->count > 0) {
            out_pkg->code = (napp_insn_t *)calloc(dc->count, sizeof(napp_insn_t));
        }
        if ((df->count > 0 && !out_pkg->funcs) || (dc->count > 0 && !out_pkg->code)) {
            set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, df->offset, true, "OOM allocating FUNC/CODE");
            napp_package_free(out_pkg);
            return false;
        }

        uint32_t running_pc = 0;
        uint32_t root_count = 0;
        for (uint32_t i = 0; i < df->count; i++) {
            uint64_t pos = df->offset + (uint64_t)i * 40ULL;
            napp_func_t *f = &out_pkg->funcs[i];
            f->name_str = read_u32_le(buf + pos);
            f->sig_idx = read_u32_le(buf + pos + 4);
            f->code_start = read_u32_le(buf + pos + 8);
            f->code_count = read_u32_le(buf + pos + 12);
            f->local_count = read_u32_le(buf + pos + 16);
            f->max_stack = read_u32_le(buf + pos + 20);
            f->flags = read_u32_le(buf + pos + 24);
            f->lexical_parent_func = read_u32_le(buf + pos + 28);
            f->capture_site_pc = read_u32_le(buf + pos + 32);
            uint32_t rsv = read_u32_le(buf + pos + 36);

            if (rsv != 0u) {
                set_fmt_err(diag, pos + 36, "Nonzero FUNC reserved field");
                napp_package_free(out_pkg);
                return false;
            }
            if (!valid_ident_str(out_pkg, f->name_str)) {
                set_fmt_err(diag, pos, "Invalid FUNC name STR index");
                napp_package_free(out_pkg);
                return false;
            }
            if (f->sig_idx >= out_pkg->sig_count) {
                set_fmt_err(diag, pos + 4, "FUNC sig index out of range");
                napp_package_free(out_pkg);
                return false;
            }
            if (f->code_count == 0u || f->code_start != running_pc) {
                set_fmt_err(diag, pos + 8, "FUNC code ranges must be non-empty, sorted, contiguous");
                napp_package_free(out_pkg);
                return false;
            }
            if (!napp_checked_add_u32(running_pc, f->code_count, &running_pc) || running_pc > dc->count) {
                set_fmt_err(diag, pos + 12, "FUNC code range exceeds CODE section count");
                napp_package_free(out_pkg);
                return false;
            }
            if (f->local_count > NAPP_MAX_LOCALS) {
                set_fmt_err(diag, pos + 16, "FUNC localCount exceeds 65,535");
                napp_package_free(out_pkg);
                return false;
            }
            if (f->max_stack > NAPP_MAX_STACK) {
                set_fmt_err(diag, pos + 20, "FUNC maxStack exceeds 1,048,576");
                napp_package_free(out_pkg);
                return false;
            }
            if (f->flags > NP_FUNC_BLOCK) {
                set_fmt_err(diag, pos + 24, "Invalid FUNC flags (must be 0, 1, or 2)");
                napp_package_free(out_pkg);
                return false;
            }
            if (f->flags == NP_FUNC_ROOT) {
                root_count++;
                if (f->lexical_parent_func != NAPP_NONE || f->capture_site_pc != NAPP_NONE) {
                    set_fmt_err(diag, pos + 28, "Root FUNC must have NONE lexicalParent and captureSitePc");
                    napp_package_free(out_pkg);
                    return false;
                }
            }
            if (f->flags != NP_FUNC_CALLABLE) {
                const napp_sig_t *fs = &out_pkg->sigs[f->sig_idx];
                if (fs->convention != NP_CONV_ORDINARY || fs->explicit_count != 0u ||
                    fs->receiver_param != NAPP_NONE || fs->destination_param != NAPP_NONE) {
                    set_fmt_err(diag, pos + 4, "Root/block FUNC must have empty ordinary signature");
                    napp_package_free(out_pkg);
                    return false;
                }
            }
            bool has_parent = (f->lexical_parent_func != NAPP_NONE);
            bool has_site = (f->capture_site_pc != NAPP_NONE);
            if (has_parent != has_site) {
                set_fmt_err(diag, pos + 28, "FUNC lexicalParent and captureSitePc must both be set or both NONE");
                napp_package_free(out_pkg);
                return false;
            }
            if (has_parent) {
                if (f->lexical_parent_func >= i) {
                    set_fmt_err(diag, pos + 28, "FUNC lexicalParent must be strictly smaller than FUNC index");
                    napp_package_free(out_pkg);
                    return false;
                }
                const napp_func_t *pf = &out_pkg->funcs[f->lexical_parent_func];
                if (f->capture_site_pc < pf->code_start ||
                    f->capture_site_pc >= pf->code_start + pf->code_count) {
                    set_fmt_err(diag, pos + 32, "FUNC captureSitePc outside lexicalParent code range");
                    napp_package_free(out_pkg);
                    return false;
                }
            }
        }
        if (running_pc != dc->count) {
            set_fmt_err(diag, dc->offset, "FUNC ranges do not cover entire CODE section");
            napp_package_free(out_pkg);
            return false;
        }
        if (out_pkg->is_library) {
            if (root_count != 0u || out_pkg->header.entry_func != NAPP_NONE) {
                set_fmt_err(diag, 24, "NNBL must have no root FUNC and header.entry == NONE");
                napp_package_free(out_pkg);
                return false;
            }
        } else {
            if (root_count != 1u || out_pkg->header.entry_func >= df->count ||
                out_pkg->funcs[out_pkg->header.entry_func].flags != NP_FUNC_ROOT) {
                set_fmt_err(diag, 24, "NAPP must have exactly one root FUNC pointed to by header.entry");
                napp_package_free(out_pkg);
                return false;
            }
        }

        for (uint32_t pc = 0; pc < dc->count; pc++) {
            uint64_t pos = dc->offset + (uint64_t)pc * 16ULL;
            napp_insn_t *ins = &out_pkg->code[pc];
            ins->op = buf[pos];
            ins->flags = buf[pos + 1];
            ins->reserved = read_u16_le(buf + pos + 2);
            ins->x = read_u32_le(buf + pos + 4);
            ins->y = read_u32_le(buf + pos + 8);
            ins->z = read_u32_le(buf + pos + 12);

            if (ins->flags != 0u) {
                set_fmt_err(diag, pos + 1, "Nonzero CODE instruction flags");
                napp_package_free(out_pkg);
                return false;
            }
            if (ins->reserved != 0u) {
                set_fmt_err(diag, pos + 2, "Nonzero CODE instruction reserved field");
                napp_package_free(out_pkg);
                return false;
            }
            if (!napp_is_known_opcode(ins->op)) {
                set_fmt_err(diag, pos, "Unknown opcode in CODE section");
                napp_package_free(out_pkg);
                return false;
            }
        }
    }

    /* 9. Section 8: SOURCE (stride 8) */
    {
        const napp_section_dir_t *d = &out_pkg->dirs[NAPP_SEC_SOURCE - 1];
        if (d->count == 0u) {
            set_fmt_err(diag, d->offset, "SOURCE section cannot be empty");
            napp_package_free(out_pkg);
            return false;
        }
        if (has_templates && read_u32_le(buf + d->offset + 4) != read_u32_le(buf + template_section.offset + 4)) {
            set_fmt_err(diag, d->offset, "Template metadata source length does not match SOURCE");
            napp_package_free(out_pkg);
            return false;
        }
        out_pkg->source_count = d->count;
        out_pkg->sources = (napp_source_t *)calloc(d->count, sizeof(napp_source_t));
        if (!out_pkg->sources) {
            set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, d->offset, true, "OOM allocating SOURCE");
            napp_package_free(out_pkg);
            return false;
        }
        for (uint32_t i = 0; i < d->count; i++) {
            uint64_t pos = d->offset + (uint64_t)i * 8ULL;
            out_pkg->sources[i].display_name_str = read_u32_le(buf + pos);
            out_pkg->sources[i].original_byte_len = read_u32_le(buf + pos + 4);
            if (!valid_ident_str(out_pkg, out_pkg->sources[i].display_name_str)) {
                set_fmt_err(diag, pos, "Invalid SOURCE displayName STR index");
                napp_package_free(out_pkg);
                return false;
            }
        }
    }

    /* 10. Section 9: MAP (stride 32) */
    {
        const napp_section_dir_t *d = &out_pkg->dirs[NAPP_SEC_MAP - 1];
        if (d->count != out_pkg->code_count) {
            set_fmt_err(diag, d->offset, "MAP count must equal CODE count (one record per PC)");
            napp_package_free(out_pkg);
            return false;
        }
        out_pkg->map_count = d->count;
        if (d->count > 0) {
            out_pkg->maps = (napp_map_t *)calloc(d->count, sizeof(napp_map_t));
            if (!out_pkg->maps) {
                set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, d->offset, true, "OOM allocating MAP");
                napp_package_free(out_pkg);
                return false;
            }
        }
        for (uint32_t i = 0; i < d->count; i++) {
            uint64_t pos = d->offset + (uint64_t)i * 32ULL;
            napp_map_t *m = &out_pkg->maps[i];
            m->pc = read_u32_le(buf + pos);
            m->source_idx = read_u32_le(buf + pos + 4);
            m->byte_start = read_u32_le(buf + pos + 8);
            m->byte_end = read_u32_le(buf + pos + 12);
            m->line_start = read_u32_le(buf + pos + 16);
            m->col_start = read_u32_le(buf + pos + 20);
            m->line_end = read_u32_le(buf + pos + 24);
            m->col_end = read_u32_le(buf + pos + 28);

            if (m->pc != i) {
                set_fmt_err(diag, pos, "MAP pc must match strictly ascending instruction PC");
                napp_package_free(out_pkg);
                return false;
            }
            if (m->source_idx >= out_pkg->source_count) {
                set_fmt_err(diag, pos + 4, "MAP source index out of range");
                napp_package_free(out_pkg);
                return false;
            }
            if (m->byte_start > m->byte_end ||
                m->byte_end > out_pkg->sources[m->source_idx].original_byte_len) {
                set_fmt_err(diag, pos + 8, "MAP byteStart/byteEnd out of source bounds");
                napp_package_free(out_pkg);
                return false;
            }
            if (m->line_start < 1u || m->col_start < 1u ||
                m->line_end < m->line_start || m->col_end < 1u ||
                (m->line_end == m->line_start && m->col_end < m->col_start)) {
                set_fmt_err(diag, pos + 16, "MAP line/column span invalid");
                napp_package_free(out_pkg);
                return false;
            }
        }
    }

    /* 11. Section 10: IMPORT (stride 24) */
    {
        const napp_section_dir_t *d = &out_pkg->dirs[NAPP_SEC_IMPORT - 1];
        out_pkg->import_count = d->count;
        if (d->count > 0) {
            out_pkg->imports = (napp_import_t *)calloc(d->count, sizeof(napp_import_t));
            if (!out_pkg->imports) {
                set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, d->offset, true, "OOM allocating IMPORT");
                napp_package_free(out_pkg);
                return false;
            }
            for (uint32_t i = 0; i < d->count; i++) {
                uint64_t pos = d->offset + (uint64_t)i * 24ULL;
                napp_import_t *im = &out_pkg->imports[i];
                im->provider_kind = read_u32_le(buf + pos);
                im->provider_name_str = read_u32_le(buf + pos + 4);
                im->symbol_str = read_u32_le(buf + pos + 8);
                im->sig_idx = read_u32_le(buf + pos + 12);
                uint32_t r0 = read_u32_le(buf + pos + 16);
                uint32_t r1 = read_u32_le(buf + pos + 20);
                if (r0 != 0u || r1 != 0u) {
                    set_fmt_err(diag, pos + 16, "Nonzero IMPORT reserved field");
                    napp_package_free(out_pkg);
                    return false;
                }
                if ((im->provider_kind != 1u && im->provider_kind != 2u) ||
                    !valid_ident_str(out_pkg, im->provider_name_str) ||
                    !valid_ident_str(out_pkg, im->symbol_str) ||
                    im->sig_idx >= out_pkg->sig_count) {
                    set_fmt_err(diag, pos, "Invalid IMPORT record");
                    napp_package_free(out_pkg);
                    return false;
                }
                if (i > 0) {
                    const napp_import_t *prev = &out_pkg->imports[i - 1];
                    bool lt = (prev->provider_kind < im->provider_kind) ||
                              (prev->provider_kind == im->provider_kind &&
                               prev->provider_name_str < im->provider_name_str) ||
                              (prev->provider_kind == im->provider_kind &&
                               prev->provider_name_str == im->provider_name_str &&
                               prev->symbol_str < im->symbol_str);
                    if (!lt) {
                        set_fmt_err(diag, pos, "Duplicate or unsorted canonical IMPORT key");
                        napp_package_free(out_pkg);
                        return false;
                    }
                }
            }
        }
    }

    /* 12. Section 11: EXPORT (stride 8) — empty for NAPP, >=1 bare callable for NNBL */
    {
        const napp_section_dir_t *d = &out_pkg->dirs[NAPP_SEC_EXPORT - 1];
        if (!out_pkg->is_library) {
            if (d->count != 0u) {
                set_fmt_err(diag, d->offset, "NAPP must have empty EXPORT section");
                napp_package_free(out_pkg);
                return false;
            }
        } else {
            if (d->count == 0u && !has_templates) {
                set_fmt_err(diag, d->offset, "NNBL must have at least one EXPORT record");
                napp_package_free(out_pkg);
                return false;
            }
            out_pkg->export_count = d->count;
            if (d->count > 0u)
                out_pkg->exports = (napp_export_t *)calloc(d->count, sizeof(napp_export_t));
            if (d->count > 0u && !out_pkg->exports) {
                set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, d->offset, true, "OOM allocating EXPORT");
                napp_package_free(out_pkg);
                return false;
            }
            for (uint32_t i = 0; i < d->count; i++) {
                uint64_t pos = d->offset + (uint64_t)i * 8ULL;
                napp_export_t *ex = &out_pkg->exports[i];
                ex->symbol_str = read_u32_le(buf + pos);
                ex->func_idx = read_u32_le(buf + pos + 4);
                if (!valid_ident_str(out_pkg, ex->symbol_str) ||
                    ex->func_idx >= out_pkg->func_count ||
                    out_pkg->funcs[ex->func_idx].flags != NP_FUNC_CALLABLE ||
                    out_pkg->funcs[ex->func_idx].lexical_parent_func != NAPP_NONE) {
                    set_fmt_err(diag, pos, "Invalid NNBL EXPORT record (must be bare capture-free callable)");
                    napp_package_free(out_pkg);
                    return false;
                }
                if (i > 0 && out_pkg->exports[i - 1].symbol_str >= ex->symbol_str) {
                    set_fmt_err(diag, pos, "Duplicate or unsorted canonical EXPORT symbol");
                    napp_package_free(out_pkg);
                    return false;
                }
            }
        }
    }

    /* 13. Section 12: GLOBAL (stride 12) */
    {
        const napp_section_dir_t *d = &out_pkg->dirs[NAPP_SEC_GLOBAL - 1];
        out_pkg->global_count = d->count;
        if (d->count > 0) {
            out_pkg->globals = (napp_global_t *)calloc(d->count, sizeof(napp_global_t));
            if (!out_pkg->globals) {
                set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, d->offset, true, "OOM allocating GLOBAL");
                napp_package_free(out_pkg);
                return false;
            }
            for (uint32_t i = 0; i < d->count; i++) {
                uint64_t pos = d->offset + (uint64_t)i * 12ULL;
                napp_global_t *g = &out_pkg->globals[i];
                g->name_str = read_u32_le(buf + pos);
                g->type_idx = read_u32_le(buf + pos + 4);
                g->initial_const = read_u32_le(buf + pos + 8);
                if (!valid_ident_str(out_pkg, g->name_str) ||
                    g->type_idx >= out_pkg->type_count ||
                    (g->initial_const != NAPP_NONE && g->initial_const >= out_pkg->const_count)) {
                    set_fmt_err(diag, pos, "Invalid GLOBAL record");
                    napp_package_free(out_pkg);
                    return false;
                }
                if (g->initial_const != NAPP_NONE) {
                    uint32_t gkind = out_pkg->types[g->type_idx].kind;
                    uint8_t ctag = out_pkg->consts[g->initial_const].tag;
                    if (gkind != 9u && (uint32_t)ctag != gkind) {
                        set_fmt_err(diag, pos + 8, "GLOBAL initialConst tag incompatible with GLOBAL type");
                        napp_package_free(out_pkg);
                        return false;
                    }
                }
                if (i > 0 && out_pkg->globals[i - 1].name_str >= g->name_str) {
                    set_fmt_err(diag, pos, "Duplicate or unsorted canonical GLOBAL name");
                    napp_package_free(out_pkg);
                    return false;
                }
            }
        }
    }

    /* 14. Section 13: POLICY_REQUEST (stride 16) */
    {
        const napp_section_dir_t *d = &out_pkg->dirs[NAPP_SEC_POLICY_REQUEST - 1];
        out_pkg->policy_count = d->count;
        if (d->count > 0) {
            out_pkg->policies = (napp_policy_req_t *)calloc(d->count, sizeof(napp_policy_req_t));
            if (!out_pkg->policies) {
                set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, d->offset, true,
                              "OOM allocating POLICY_REQUEST");
                napp_package_free(out_pkg);
                return false;
            }
            for (uint32_t i = 0; i < d->count; i++) {
                uint64_t pos = d->offset + (uint64_t)i * 16ULL;
                napp_policy_req_t *pr = &out_pkg->policies[i];
                pr->host_root_str = read_u32_le(buf + pos);
                pr->path_str = read_u32_le(buf + pos + 4);
                pr->requested_mask = read_u32_le(buf + pos + 8);
                pr->nominal_type_idx = read_u32_le(buf + pos + 12);
                if (!valid_ident_str(out_pkg, pr->host_root_str) ||
                    pr->path_str >= out_pkg->string_count || out_pkg->strings[pr->path_str].has_nul ||
                    (pr->requested_mask & ~NP_ROLE_ALL_MASK) != 0u ||
                    pr->nominal_type_idx >= out_pkg->type_count) {
                    set_fmt_err(diag, pos, "Invalid POLICY_REQUEST record");
                    napp_package_free(out_pkg);
                    return false;
                }
                if (i > 0) {
                    const napp_policy_req_t *prev = &out_pkg->policies[i - 1];
                    bool lt = (prev->host_root_str < pr->host_root_str) ||
                              (prev->host_root_str == pr->host_root_str &&
                               prev->path_str < pr->path_str);
                    if (!lt) {
                        set_fmt_err(diag, pos, "Duplicate or unsorted canonical POLICY_REQUEST key");
                        napp_package_free(out_pkg);
                        return false;
                    }
                }
            }
        }
    }

    return true;
}

bool napp_load_file(const char *path, napp_package_t *out_pkg, mvp_diag_t *diag) {
    memset(out_pkg, 0, sizeof(*out_pkg));
    if (diag) memset(diag, 0, sizeof(*diag));

    FILE *fp = fopen(path, "rb");
    if (!fp) {
        set_fmt_err(diag, 0, "Unable to open input file");
        return false;
    }
    if (fseek(fp, 0, SEEK_END) != 0) {
        fclose(fp);
        set_fmt_err(diag, 0, "Unable to seek input file");
        return false;
    }
    long fsize = ftell(fp);
    if (fsize < 0 || (uint64_t)fsize > NAPP_MAX_FILE_BYTES) {
        fclose(fp);
        if (fsize > 0) {
            set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_NONE, 0, true,
                          "File exceeds 256 MiB ABI limit");
        } else {
            set_fmt_err(diag, 0, "Unable to determine file size");
        }
        return false;
    }
    rewind(fp);

    size_t len = (size_t)fsize;
    uint8_t *buf = (uint8_t *)malloc(len > 0 ? len : 1u);
    if (!buf) {
        fclose(fp);
        set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, false, "OOM reading file");
        return false;
    }
    if (len > 0 && fread(buf, 1, len, fp) != len) {
        free(buf);
        fclose(fp);
        set_fmt_err(diag, 0, "Short read on input file");
        return false;
    }
    fclose(fp);

    bool ok = napp_load_bytes(buf, len, out_pkg, diag);
    free(buf);
    return ok;
}

bool napp_str_equal(const napp_str_t *a, const napp_str_t *b) {
    if (!a || !b) return false;
    if (a->length != b->length) return false;
    return a->length == 0u || memcmp(a->bytes, b->bytes, a->length) == 0;
}

bool napp_types_equal_cross(const napp_package_t *pa, uint32_t ta_idx,
                            const napp_package_t *pb, uint32_t tb_idx) {
    if (!pa || !pb || ta_idx >= pa->type_count || tb_idx >= pb->type_count) return false;
    const napp_type_t *ta = &pa->types[ta_idx];
    const napp_type_t *tb = &pb->types[tb_idx];
    if (ta->kind != tb->kind) return false;
    if (ta->kind == 9u) {
        if (!napp_str_equal(&pa->strings[ta->owner_module_str], &pb->strings[tb->owner_module_str])) return false;
        if (!napp_str_equal(&pa->strings[ta->name_str], &pb->strings[tb->name_str])) return false;
    }
    return true;
}

static bool params_equal_cross(const napp_package_t *pa, uint32_t pa_idx,
                               const napp_package_t *pb, uint32_t pb_idx) {
    if (pa_idx == NAPP_NONE || pb_idx == NAPP_NONE) return pa_idx == pb_idx;
    if (pa_idx >= pa->param_count || pb_idx >= pb->param_count) return false;
    const napp_param_t *a = &pa->params[pa_idx];
    const napp_param_t *b = &pb->params[pb_idx];
    if (a->mode != b->mode || a->required_roles != b->required_roles) return false;
    return napp_types_equal_cross(pa, a->type_idx, pb, b->type_idx);
}

bool napp_sigs_equal_cross(const napp_package_t *pa, uint32_t sig_a,
                           const napp_package_t *pb, uint32_t sig_b) {
    if (!pa || !pb || sig_a >= pa->sig_count || sig_b >= pb->sig_count) return false;
    const napp_sig_t *a = &pa->sigs[sig_a];
    const napp_sig_t *b = &pb->sigs[sig_b];
    if (a->convention != b->convention) return false;
    if (a->explicit_count != b->explicit_count) return false;
    if (!napp_types_equal_cross(pa, a->result_type, pb, b->result_type)) return false;
    if (!params_equal_cross(pa, a->receiver_param, pb, b->receiver_param)) return false;
    if (!params_equal_cross(pa, a->destination_param, pb, b->destination_param)) return false;
    for (uint32_t i = 0; i < a->explicit_count; i++) {
        if (!params_equal_cross(pa, a->first_param + i, pb, b->first_param + i)) return false;
    }
    return true;
}

bool napp_sigs_structurally_equal(const napp_package_t *pkg, uint32_t sig_a, uint32_t sig_b) {
    return napp_sigs_equal_cross(pkg, sig_a, pkg, sig_b);
}

void napp_linked_free(napp_linked_t *linked) {
    if (!linked) return;
    if (linked->imports_by_mod) {
        for (uint32_t i = 0; i < linked->module_count; i++) {
            free(linked->imports_by_mod[i]);
        }
        free(linked->imports_by_mod);
    }
    free(linked->modules);
    memset(linked, 0, sizeof(*linked));
}

static bool dfs_check_import_cycles(const napp_linked_t *L, uint32_t mi, uint8_t *color) {
    color[mi] = 1u; /* gray */
    const napp_package_t *m = L->modules[mi];
    for (uint32_t ii = 0; ii < m->import_count; ii++) {
        const napp_resolved_import_t *ri = &L->imports_by_mod[mi][ii];
        if (ri->is_native) continue;
        uint32_t nxt = ri->target_module;
        if (color[nxt] == 1u) return false; /* cycle! */
        if (color[nxt] == 0u && !dfs_check_import_cycles(L, nxt, color)) return false;
    }
    color[mi] = 2u; /* black */
    return true;
}

bool napp_link_modules(const napp_package_t *entry_app,
                       const napp_package_t *const *libs,
                       uint32_t lib_count,
                       napp_linked_t *out_linked,
                       mvp_diag_t *diag) {
    memset(out_linked, 0, sizeof(*out_linked));
    if (diag) memset(diag, 0, sizeof(*diag));

    if (!entry_app || entry_app->is_library) {
        set_proto_err(diag, NP_E_LINK, MVP_PROTO_NONE, 0, false, "Entry package must be a NAPP executable");
        return false;
    }
    uint32_t total = 1u + lib_count;
    out_linked->modules = (const napp_package_t **)calloc(total, sizeof(const napp_package_t *));
    out_linked->imports_by_mod = (napp_resolved_import_t **)calloc(total, sizeof(napp_resolved_import_t *));
    if (!out_linked->modules || !out_linked->imports_by_mod) {
        napp_linked_free(out_linked);
        set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, false, "OOM allocating linker tables");
        return false;
    }
    out_linked->module_count = total;
    out_linked->modules[0] = entry_app;

    for (uint32_t i = 0; i < lib_count; i++) {
        if (!libs || !libs[i] || !libs[i]->is_library) {
            napp_linked_free(out_linked);
            set_proto_err(diag, NP_E_LINK, MVP_PROTO_NONE, 0, false, "Linked provider must be a valid NNBL library");
            return false;
        }
        const napp_str_t *mname = &libs[i]->strings[libs[i]->header.module_name_str];
        for (uint32_t j = 0; j < i; j++) {
            const napp_str_t *pname = &libs[j]->strings[libs[j]->header.module_name_str];
            if (napp_str_equal(mname, pname)) {
                napp_linked_free(out_linked);
                set_proto_err(diag, NP_E_LINK, MVP_PROTO_NONE, 0, false, "Duplicate NNBL provider module name");
                return false;
            }
        }
        out_linked->modules[1u + i] = libs[i];
    }

    for (uint32_t mi = 0; mi < total; mi++) {
        const napp_package_t *m = out_linked->modules[mi];
        if (m->import_count == 0u) continue;
        out_linked->imports_by_mod[mi] = (napp_resolved_import_t *)calloc(
            m->import_count, sizeof(napp_resolved_import_t));
        if (!out_linked->imports_by_mod[mi]) {
            napp_linked_free(out_linked);
            set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, false, "OOM allocating import table");
            return false;
        }
        for (uint32_t ii = 0; ii < m->import_count; ii++) {
            const napp_import_t *im = &m->imports[ii];
            napp_resolved_import_t *ri = &out_linked->imports_by_mod[mi][ii];
            if (im->provider_kind == 2u) {
                ri->target_module = NAPP_NONE;
                ri->target_func = NAPP_NONE;
                ri->is_native = true;
                continue;
            }
            const napp_str_t *prov_name = &m->strings[im->provider_name_str];
            const napp_str_t *sym_name = &m->strings[im->symbol_str];
            uint32_t found_mod = NAPP_NONE;
            for (uint32_t li = 1u; li < total; li++) {
                const napp_package_t *lib = out_linked->modules[li];
                if (napp_str_equal(prov_name, &lib->strings[lib->header.module_name_str])) {
                    found_mod = li;
                    break;
                }
            }
            if (found_mod == NAPP_NONE) {
                napp_linked_free(out_linked);
                set_proto_err(diag, NP_E_LINK, MVP_PROTO_NONE, 0, false, "Unresolved NNBL import provider");
                return false;
            }
            const napp_package_t *tlib = out_linked->modules[found_mod];
            uint32_t found_func = NAPP_NONE;
            for (uint32_t ei = 0; ei < tlib->export_count; ei++) {
                if (napp_str_equal(sym_name, &tlib->strings[tlib->exports[ei].symbol_str])) {
                    found_func = tlib->exports[ei].func_idx;
                    break;
                }
            }
            if (found_func == NAPP_NONE) {
                napp_linked_free(out_linked);
                set_proto_err(diag, NP_E_LINK, MVP_PROTO_NONE, 0, false, "Missing exported symbol in NNBL provider");
                return false;
            }
            if (!napp_sigs_equal_cross(m, im->sig_idx, tlib, tlib->funcs[found_func].sig_idx)) {
                napp_linked_free(out_linked);
                set_proto_err(diag, NP_E_LINK, MVP_PROTO_NONE, 0, false,
                              "Cross-module IMPORT/EXPORT signature or nominal type mismatch");
                return false;
            }
            ri->target_module = found_mod;
            ri->target_func = found_func;
            ri->is_native = false;
        }
    }

    uint8_t *color = (uint8_t *)calloc(total, sizeof(uint8_t));
    if (!color) {
        napp_linked_free(out_linked);
        set_proto_err(diag, NP_E_RESOURCE, MVP_PROTO_OOM, 0, false, "OOM allocating cycle check");
        return false;
    }
    bool acyclic = true;
    for (uint32_t mi = 0; mi < total; mi++) {
        if (color[mi] == 0u && !dfs_check_import_cycles(out_linked, mi, color)) {
            acyclic = false;
            break;
        }
    }
    free(color);
    if (!acyclic) {
        napp_linked_free(out_linked);
        set_proto_err(diag, NP_E_LINK, MVP_PROTO_NONE, 0, false, "Cyclic NNBL import dependency graph");
        return false;
    }

    return true;
}
