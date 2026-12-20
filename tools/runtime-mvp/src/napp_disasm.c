#include "napp_disasm.h"

#include <inttypes.h>

static const char *section_name(uint16_t id) {
    switch (id) {
        case NAPP_SEC_STR:            return "STR";
        case NAPP_SEC_TYPE:           return "TYPE";
        case NAPP_SEC_CONST:          return "CONST";
        case NAPP_SEC_PARAM:          return "PARAM";
        case NAPP_SEC_SIG:            return "SIG";
        case NAPP_SEC_FUNC:           return "FUNC";
        case NAPP_SEC_CODE:           return "CODE";
        case NAPP_SEC_SOURCE:         return "SOURCE";
        case NAPP_SEC_MAP:            return "MAP";
        case NAPP_SEC_IMPORT:         return "IMPORT";
        case NAPP_SEC_EXPORT:         return "EXPORT";
        case NAPP_SEC_GLOBAL:         return "GLOBAL";
        case NAPP_SEC_POLICY_REQUEST: return "POLICY_REQUEST";
        default:                      return "UNKNOWN";
    }
}

static const char *type_kind_name(uint32_t kind) {
    switch (kind) {
        case 1: return "INT";
        case 2: return "DEC";
        case 3: return "BYTE";
        case 4: return "CHAR";
        case 5: return "TEXT";
        case 6: return "KOMUT";
        case 7: return "LIST";
        case 8: return "RESULT";
        case 9: return "NOMINAL";
        default: return "?";
    }
}

static const char *mode_name(uint32_t mode) {
    switch (mode) {
        case NP_MODE_VALUE: return "VALUE";
        case NP_MODE_REF:   return "REF";
        case NP_MODE_ROW:   return "ROW";
        default:            return "?";
    }
}

static const char *conv_name(uint32_t conv) {
    switch (conv) {
        case NP_CONV_ORDINARY: return "ordinary";
        case NP_CONV_EXTERNAL: return "external";
        case NP_CONV_INNER:    return "inner";
        default:               return "?";
    }
}

static void print_str_escaped(const napp_str_t *s, FILE *out) {
    fputc('"', out);
    for (uint32_t i = 0; i < s->length; i++) {
        uint8_t c = s->bytes[i];
        if (c == '"')       fputs("\\\"", out);
        else if (c == '\\') fputs("\\\\", out);
        else if (c == '\n') fputs("\\n", out);
        else if (c == '\r') fputs("\\r", out);
        else if (c == '\t') fputs("\\t", out);
        else if (c < 0x20u || c == 0x7Fu) fprintf(out, "\\x%02x", c);
        else fputc((int)c, out);
    }
    fputc('"', out);
}

void napp_disasm_package(const napp_package_t *pkg, FILE *out) {
    if (!pkg || !out) return;

    fprintf(out, "=== NAPP HEADER ===\n");
    fprintf(out, "magic=%.4s version=%u.%u headerSize=%u sectionCount=%u fileSize=%" PRIu64 "\n",
            (const char *)pkg->header.magic,
            pkg->header.major, pkg->header.minor,
            pkg->header.header_size, pkg->header.section_count,
            pkg->header.file_size);
    fprintf(out, "entryFunc=%u moduleName=STR[%u]=",
            pkg->header.entry_func, pkg->header.module_name_str);
    print_str_escaped(&pkg->strings[pkg->header.module_name_str], out);
    fprintf(out, " dirOffset=%" PRIu64 " flags=%u reserved=%u\n",
            pkg->header.section_dir_offset, pkg->header.flags, pkg->header.reserved);

    fprintf(out, "\n=== SECTIONS (13) ===\n");
    for (uint32_t i = 0; i < NAPP_SECTION_COUNT; i++) {
        const napp_section_dir_t *d = &pkg->dirs[i];
        fprintf(out, "  [%2u] %-14s count=%-4u offset=%-6" PRIu64 " length=%-6" PRIu64 " stride=%u\n",
                d->id, section_name(d->id), d->count, d->offset, d->length, d->stride);
    }

    fprintf(out, "\n=== STR (%u) ===\n", pkg->string_count);
    for (uint32_t i = 0; i < pkg->string_count; i++) {
        fprintf(out, "  STR[%u] (%u B): ", i, pkg->strings[i].length);
        print_str_escaped(&pkg->strings[i], out);
        fputc('\n', out);
    }

    fprintf(out, "\n=== TYPE (%u) ===\n", pkg->type_count);
    for (uint32_t i = 0; i < pkg->type_count; i++) {
        const napp_type_t *t = &pkg->types[i];
        fprintf(out, "  TYPE[%u]: kind=%u(%s)", i, t->kind, type_kind_name(t->kind));
        if (t->kind == 9u) {
            fprintf(out, " owner=STR[%u] name=STR[%u]", t->owner_module_str, t->name_str);
        }
        fputc('\n', out);
    }

    fprintf(out, "\n=== CONST (%u) ===\n", pkg->const_count);
    for (uint32_t i = 0; i < pkg->const_count; i++) {
        const napp_const_t *c = &pkg->consts[i];
        fprintf(out, "  CONST[%u]: tag=%u ", i, c->tag);
        if (c->tag == NP_TAG_INT) {
            fprintf(out, "INT %" PRId64 "\n", (int64_t)c->bits);
        } else if (c->tag == NP_TAG_BYTE) {
            fprintf(out, "BYTE 0x%02x\n", (unsigned)(c->bits & 0xFFu));
        } else if (c->tag == NP_TAG_CHAR) {
            fprintf(out, "CHAR U+%04" PRIX64 "\n", c->bits);
        } else if (c->tag == NP_TAG_DEC) {
            fprintf(out, "DEC bits=0x%016" PRIx64 "\n", c->bits);
        } else if (c->tag == NP_TAG_TEXT) {
            fprintf(out, "TEXT STR[%" PRIu64 "]\n", c->bits);
        } else if (c->tag == NP_TAG_NULL) {
            fprintf(out, "NULL\n");
        } else if (c->tag == NP_TAG_LIST) {
            fprintf(out, "LIST len=%u\n", c->list_len);
        }
    }

    fprintf(out, "\n=== PARAM (%u) ===\n", pkg->param_count);
    for (uint32_t i = 0; i < pkg->param_count; i++) {
        const napp_param_t *p = &pkg->params[i];
        fprintf(out, "  PARAM[%u]: type=TYPE[%u](%s) roles=0x%x mode=%s\n",
                i, p->type_idx, type_kind_name(pkg->types[p->type_idx].kind),
                p->required_roles, mode_name(p->mode));
    }

    fprintf(out, "\n=== SIG (%u) ===\n", pkg->sig_count);
    for (uint32_t i = 0; i < pkg->sig_count; i++) {
        const napp_sig_t *s = &pkg->sigs[i];
        fprintf(out, "  SIG[%u]: conv=%s firstParam=%u explicit=%u recv=",
                i, conv_name(s->convention), s->first_param, s->explicit_count);
        if (s->receiver_param == NAPP_NONE) fprintf(out, "NONE");
        else fprintf(out, "PARAM[%u]", s->receiver_param);
        fprintf(out, " dest=");
        if (s->destination_param == NAPP_NONE) fprintf(out, "NONE");
        else fprintf(out, "PARAM[%u]", s->destination_param);
        fprintf(out, " result=TYPE[%u]\n", s->result_type);
    }

    fprintf(out, "\n=== SOURCE (%u) ===\n", pkg->source_count);
    for (uint32_t i = 0; i < pkg->source_count; i++) {
        fprintf(out, "  SOURCE[%u]: ", i);
        print_str_escaped(&pkg->strings[pkg->sources[i].display_name_str], out);
        fprintf(out, " (%u B)\n", pkg->sources[i].original_byte_len);
    }

    fprintf(out, "\n=== FUNC & CODE (%u funcs, %u insns) ===\n", pkg->func_count, pkg->code_count);
    for (uint32_t fi = 0; fi < pkg->func_count; fi++) {
        const napp_func_t *f = &pkg->funcs[fi];
        fprintf(out, "  FUNC[%u] ", fi);
        print_str_escaped(&pkg->strings[f->name_str], out);
        fprintf(out, " sig=SIG[%u] code=[%u,%u) locals=%u maxStack=%u flags=%u",
                f->sig_idx, f->code_start, f->code_start + f->code_count,
                f->local_count, f->max_stack, f->flags);
        if (f->lexical_parent_func == NAPP_NONE) {
            fprintf(out, " parent=NONE capPc=NONE\n");
        } else {
            fprintf(out, " parent=FUNC[%u] capPc=%u\n", f->lexical_parent_func, f->capture_site_pc);
        }
        for (uint32_t pc = f->code_start; pc < f->code_start + f->code_count; pc++) {
            const napp_insn_t *ins = &pkg->code[pc];
            const napp_map_t *m = &pkg->maps[pc];
            fprintf(out, "    %4u: %-12s (0x%02x) X=0x%08x Y=0x%08x Z=0x%08x  ; src[%u] [%u,%u) %u:%u->%u:%u\n",
                    pc, napp_opcode_name(ins->op), ins->op, ins->x, ins->y, ins->z,
                    m->source_idx, m->byte_start, m->byte_end,
                    m->line_start, m->col_start, m->line_end, m->col_end);
        }
    }
}
