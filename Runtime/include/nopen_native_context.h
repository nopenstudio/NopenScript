#ifndef NOPEN_NATIVE_CONTEXT_H
#define NOPEN_NATIVE_CONTEXT_H

#include "nopen_embed.h"

#ifdef __cplusplus
extern "C" {
#endif

struct np_context;

/* Call only from a live native callback on its owner thread. */
NOPEN_EMBED_API void *nopen_native_host_data(struct np_context *ctx);
/* Require a root POLICY_REQUEST capability from this exact host path. */
NOPEN_EMBED_API bool nopen_native_policy(struct np_context *ctx, uint64_t token,
                                        const char *root, const char *path, uint32_t roles);

#ifdef __cplusplus
}
#endif
#endif
