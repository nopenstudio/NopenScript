#include "napp_native.h"

static np_status NP_CALL answer(np_context *ctx, const np_api_v1 *api, const np_call_v1 *call) {
    if (call->explicit_count != 0u) return NP_E_ARITY;
    np_token value;
    np_status status = api->scalar(ctx, NP_TAG_INT, 42u, &value);
    return status == NP_OK ? api->emit(ctx, value) : status;
}

static const uint8_t manifest[] = {
    'N', 'P', 'M', '2', 42, 0, 0, 0, 4, 0, 0, 0, 1, 0, 0, 0,
    'e', 'c', 'h', 'o',
    6, 0, 0, 0, 'a', 'n', 's', 'w', 'e', 'r',
    0, 0, 0, 0, 0, 0, 0, 0, NP_TAG_RESULT, 0, 0, 0
};
static const np_export_v1 exports[] = { { sizeof(np_export_v1), 0u, answer } };
static const np_module_v1 module = {
    sizeof(np_module_v1), 1u, 1u, 1u, manifest, sizeof(manifest), exports
};

NP_EXPORT const np_module_v1 *NP_CALL nopen_native_v1(void) {
    return &module;
}
