#ifndef NAPP_COMMON_H
#define NAPP_COMMON_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/*
 * Normative NS-004 ABI 1.1 status codes (Specifications/NS-004-ABI-v1.1.md §6).
 * Prototype diagnostics (E_UNSUPPORTED_MVP, E_TIMEOUT, E_OOM, E_VERIFY_LIMIT)
 * are NEVER added to this enum.
 */
typedef int32_t np_status;

enum {
    NP_OK             = 0,
    NP_E_FORMAT       = 1,
    NP_E_VERIFY       = 2,
    NP_E_LINK         = 3,
    NP_E_TYPE         = 4,
    NP_E_ARITY        = 5,
    NP_E_PERMISSION   = 6,
    NP_E_NULL         = 7,
    NP_E_INDEX        = 8,
    NP_E_RANGE        = 9,
    NP_E_DIV_ZERO     = 10,
    NP_E_EMPTY        = 11,
    NP_E_NOT_FOUND    = 12,
    NP_E_DUPLICATE    = 13,
    NP_E_CONTEXT      = 14,
    NP_E_RESOURCE     = 15,
    NP_E_NATIVE       = 16,
    NP_E_STOP         = 17,
    NP_E_NOT_CALLABLE = 18
};

/*
 * Separate prototype-only CLI diagnostic classification.
 * Never exposed as a normative ABI 1.1 status enum value.
 */
typedef enum {
    MVP_PROTO_NONE            = 0,
    MVP_PROTO_UNSUPPORTED_MVP = 1,
    MVP_PROTO_TIMEOUT         = 2,
    MVP_PROTO_OOM             = 3,
    MVP_PROTO_VERIFY_LIMIT    = 4
} mvp_proto_diag_t;

typedef struct {
    np_status        abi_status;
    mvp_proto_diag_t proto_diag;
    uint64_t         byte_offset;
    uint32_t         func_index;
    uint32_t         pc;
    bool             has_offset;
    bool             has_pc;
    uint32_t         source_line;
    char             message[256];
} mvp_diag_t;

/* ABI 1.1 §4 constants */
#define NAPP_HEADER_SIZE          48u
#define NAPP_SECTION_COUNT        13u
#define NAPP_DIR_ENTRY_SIZE       32u
#define NAPP_FIRST_SECTION_OFFSET 464u
#define NAPP_NONE                 0xFFFFFFFFu
#define NAPP_MAX_FILE_BYTES       (256ULL * 1024ULL * 1024ULL)
#define NAPP_MAX_RECORDS          16777216u
#define NAPP_MAX_STRING_BYTES     (16u * 1024u * 1024u)
#define NAPP_MAX_LOCALS           65535u
#define NAPP_MAX_STACK            1048576u
#define NAPP_MAX_FRAMES           4096u

/* ABI 1.1 §4 section IDs (1..13) */
enum {
    NAPP_SEC_STR            = 1,
    NAPP_SEC_TYPE           = 2,
    NAPP_SEC_CONST          = 3,
    NAPP_SEC_PARAM          = 4,
    NAPP_SEC_SIG            = 5,
    NAPP_SEC_FUNC           = 6,
    NAPP_SEC_CODE           = 7,
    NAPP_SEC_SOURCE         = 8,
    NAPP_SEC_MAP            = 9,
    NAPP_SEC_IMPORT         = 10,
    NAPP_SEC_EXPORT         = 11,
    NAPP_SEC_GLOBAL         = 12,
    NAPP_SEC_POLICY_REQUEST = 13
};

/* ABI 1.1 §1 value tags */
enum {
    NP_TAG_NULL   = 0,
    NP_TAG_INT    = 1,
    NP_TAG_DEC    = 2,
    NP_TAG_BYTE   = 3,
    NP_TAG_CHAR   = 4,
    NP_TAG_TEXT   = 5,
    NP_TAG_KOMUT  = 6,
    NP_TAG_LIST   = 7,
    NP_TAG_RESULT = 8,
    NP_TAG_REF    = 9,
    NP_TAG_LVALUE = 10,
    NP_TAG_ARG    = 11
};

/* ABI 1.1 §2 permission role bits */
enum {
    NP_ROLE_ACCESS    = 1u << 0, /* 1   */
    NP_ROLE_READ      = 1u << 1, /* 2   */
    NP_ROLE_TRANSFER  = 1u << 2, /* 4   */
    NP_ROLE_CONFIGURE = 1u << 3, /* 8   */
    NP_ROLE_ENTER     = 1u << 4, /* 16  */
    NP_ROLE_INNER     = 1u << 5, /* 32  */
    NP_ROLE_CALL      = 1u << 6, /* 64  */
    NP_ROLE_BIND      = 1u << 7, /* 128 */
    NP_ROLE_DESTROY   = 1u << 8, /* 256 */
    NP_ROLE_ROW       = 1u << 9, /* 512 */
    NP_ROLE_ALL_MASK  = 0x3FFu
};

/* ABI 1.1 §4 PARAM modes */
enum {
    NP_MODE_VALUE = 0,
    NP_MODE_REF   = 1,
    NP_MODE_ROW   = 2
};

/* ABI 1.1 §4 SIG conventions */
enum {
    NP_CONV_ORDINARY = 0,
    NP_CONV_EXTERNAL = 1,
    NP_CONV_INNER    = 2
};

/* ABI 1.1 §4 FUNC flags */
enum {
    NP_FUNC_CALLABLE = 0,
    NP_FUNC_ROOT     = 1,
    NP_FUNC_BLOCK    = 2
};

/* ABI 1.1 §5 opcodes */
enum {
    NP_OP_NOP          = 0x00,
    NP_OP_CONST        = 0x01,
    NP_OP_DROP         = 0x02,
    NP_OP_DUP          = 0x03,
    NP_OP_LOCAL        = 0x04,
    NP_OP_GLOBAL       = 0x05,
    NP_OP_SLOT_REF     = 0x06,
    NP_OP_NEW          = 0x07,
    NP_OP_BIND         = 0x08,
    NP_OP_CHILD        = 0x09,
    NP_OP_NEW_CHILD    = 0x0A,
    NP_OP_HOST_REF     = 0x0B,
    NP_OP_READ         = 0x0C,
    NP_OP_SELF         = 0x0D,
    NP_OP_PARAM        = 0x0E,
    NP_OP_DESTINATION  = 0x0F,
    NP_OP_LIST         = 0x10,
    NP_OP_GROUP        = 0x11,
    NP_OP_SELECT       = 0x12,
    NP_OP_ROW_TARGET   = 0x13,
    NP_OP_REPLACE      = 0x14,
    NP_OP_DESTROY      = 0x15,
    NP_OP_CLEAR_ROW    = 0x16,
    NP_OP_MAKE_ARG     = 0x17,
    NP_OP_ENV_ENTER    = 0x18,
    NP_OP_ENV_EXIT     = 0x19,
    NP_OP_EXEC_BLOCK   = 0x1A,
    NP_OP_IS_INIT      = 0x1B,
    NP_OP_HAS_CHILD    = 0x1C,
    NP_OP_APPEND       = 0x1D,
    NP_OP_SET_PAYLOAD  = 0x1E,
    NP_OP_MARK_SPAN    = 0x1F,
    NP_OP_ADD          = 0x20,
    NP_OP_SUB          = 0x21,
    NP_OP_MUL          = 0x22,
    NP_OP_DIV          = 0x23,
    NP_OP_NEG          = 0x24,
    NP_OP_EQ           = 0x25,
    NP_OP_NOT          = 0x26,
    NP_OP_MAKE_ROW_ARG = 0x27,
    NP_OP_PARAM_REF    = 0x28,
    NP_OP_PARAM_ROW    = 0x29,
    NP_OP_READ_ROW     = 0x2A,
    NP_OP_PREP_INNER   = 0x2B,
    NP_OP_JUMP         = 0x30,
    NP_OP_BR_FALSE     = 0x31,
    NP_OP_REPEAT_MARK  = 0x32,
    NP_OP_EMIT         = 0x33,
    NP_OP_END          = 0x34,
    NP_OP_CALL_STATIC  = 0x40,
    NP_OP_CALL_IMPORT  = 0x41,
    NP_OP_CALL_REF     = 0x42,
    NP_OP_CALL_INNER   = 0x43
};

static inline bool napp_checked_add_u64(uint64_t a, uint64_t b, uint64_t *out) {
    if (UINT64_MAX - a < b) return false;
    *out = a + b;
    return true;
}

static inline bool napp_checked_mul_u64(uint64_t a, uint64_t b, uint64_t *out) {
    if (a != 0 && UINT64_MAX / a < b) return false;
    *out = a * b;
    return true;
}

static inline bool napp_checked_align8_u64(uint64_t a, uint64_t *out) {
    uint64_t rem = a & 7ULL;
    if (rem == 0) {
        *out = a;
        return true;
    }
    return napp_checked_add_u64(a, 8ULL - rem, out);
}

static inline bool napp_checked_add_u32(uint32_t a, uint32_t b, uint32_t *out) {
    if (UINT32_MAX - a < b) return false;
    *out = a + b;
    return true;
}

static inline const char *np_status_name(np_status s) {
    switch (s) {
        case NP_OK:             return "NP_OK";
        case NP_E_FORMAT:       return "E_FORMAT";
        case NP_E_VERIFY:       return "E_VERIFY";
        case NP_E_LINK:         return "E_LINK";
        case NP_E_TYPE:         return "E_TYPE";
        case NP_E_ARITY:        return "E_ARITY";
        case NP_E_PERMISSION:   return "E_PERMISSION";
        case NP_E_NULL:         return "E_NULL";
        case NP_E_INDEX:        return "E_INDEX";
        case NP_E_RANGE:        return "E_RANGE";
        case NP_E_DIV_ZERO:     return "E_DIV_ZERO";
        case NP_E_EMPTY:        return "E_EMPTY";
        case NP_E_NOT_FOUND:    return "E_NOT_FOUND";
        case NP_E_DUPLICATE:    return "E_DUPLICATE";
        case NP_E_CONTEXT:      return "E_CONTEXT";
        case NP_E_RESOURCE:     return "E_RESOURCE";
        case NP_E_NATIVE:       return "E_NATIVE";
        case NP_E_STOP:         return "E_STOP";
        case NP_E_NOT_CALLABLE: return "E_NOT_CALLABLE";
        default:                return "E_UNKNOWN";
    }
}

static inline const char *mvp_proto_diag_name(mvp_proto_diag_t d) {
    switch (d) {
        case MVP_PROTO_NONE:            return "NONE";
        case MVP_PROTO_UNSUPPORTED_MVP: return "E_UNSUPPORTED_MVP";
        case MVP_PROTO_TIMEOUT:         return "E_TIMEOUT";
        case MVP_PROTO_OOM:             return "E_OOM";
        case MVP_PROTO_VERIFY_LIMIT:    return "E_VERIFY_LIMIT";
        default:                        return "E_PROTO_UNKNOWN";
    }
}

static inline bool napp_is_known_opcode(uint8_t op) {
    if (op <= 0x1F) return true;
    if (op >= 0x20 && op <= 0x2B) return true;
    if (op >= 0x30 && op <= 0x34) return true;
    if (op >= 0x40 && op <= 0x43) return true;
    return false;
}

static inline const char *napp_opcode_name(uint8_t op) {
    switch (op) {
        case NP_OP_NOP:          return "NOP";
        case NP_OP_CONST:        return "CONST";
        case NP_OP_DROP:         return "DROP";
        case NP_OP_DUP:          return "DUP";
        case NP_OP_LOCAL:        return "LOCAL";
        case NP_OP_GLOBAL:       return "GLOBAL";
        case NP_OP_SLOT_REF:     return "SLOT_REF";
        case NP_OP_NEW:          return "NEW";
        case NP_OP_BIND:         return "BIND";
        case NP_OP_CHILD:        return "CHILD";
        case NP_OP_NEW_CHILD:    return "NEW_CHILD";
        case NP_OP_HOST_REF:     return "HOST_REF";
        case NP_OP_READ:         return "READ";
        case NP_OP_SELF:         return "SELF";
        case NP_OP_PARAM:        return "PARAM";
        case NP_OP_DESTINATION:  return "DESTINATION";
        case NP_OP_LIST:         return "LIST";
        case NP_OP_GROUP:        return "GROUP";
        case NP_OP_SELECT:       return "SELECT";
        case NP_OP_ROW_TARGET:   return "ROW_TARGET";
        case NP_OP_REPLACE:      return "REPLACE";
        case NP_OP_DESTROY:      return "DESTROY";
        case NP_OP_CLEAR_ROW:    return "CLEAR_ROW";
        case NP_OP_MAKE_ARG:     return "MAKE_ARG";
        case NP_OP_ENV_ENTER:    return "ENV_ENTER";
        case NP_OP_ENV_EXIT:     return "ENV_EXIT";
        case NP_OP_EXEC_BLOCK:   return "EXEC_BLOCK";
        case NP_OP_IS_INIT:      return "IS_INIT";
        case NP_OP_HAS_CHILD:    return "HAS_CHILD";
        case NP_OP_APPEND:       return "APPEND";
        case NP_OP_SET_PAYLOAD:  return "SET_PAYLOAD";
        case NP_OP_MARK_SPAN:    return "MARK_SPAN";
        case NP_OP_ADD:          return "ADD";
        case NP_OP_SUB:          return "SUB";
        case NP_OP_MUL:          return "MUL";
        case NP_OP_DIV:          return "DIV";
        case NP_OP_NEG:          return "NEG";
        case NP_OP_EQ:           return "EQ";
        case NP_OP_NOT:          return "NOT";
        case NP_OP_MAKE_ROW_ARG: return "MAKE_ROW_ARG";
        case NP_OP_PARAM_REF:    return "PARAM_REF";
        case NP_OP_PARAM_ROW:    return "PARAM_ROW";
        case NP_OP_READ_ROW:     return "READ_ROW";
        case NP_OP_PREP_INNER:   return "PREP_INNER";
        case NP_OP_JUMP:         return "JUMP";
        case NP_OP_BR_FALSE:     return "BR_FALSE";
        case NP_OP_REPEAT_MARK:  return "REPEAT_MARK";
        case NP_OP_EMIT:         return "EMIT";
        case NP_OP_END:          return "END";
        case NP_OP_CALL_STATIC:  return "CALL_STATIC";
        case NP_OP_CALL_IMPORT:  return "CALL_IMPORT";
        case NP_OP_CALL_REF:     return "CALL_REF";
        case NP_OP_CALL_INNER:   return "CALL_INNER";
        default:                 return "UNKNOWN";
    }
}

#endif /* NAPP_COMMON_H */
