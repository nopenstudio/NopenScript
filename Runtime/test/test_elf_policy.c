#define _GNU_SOURCE
#include "napp_native.h"

#include <fcntl.h>
#include <stdio.h>
#include <string.h>

static unsigned loads;

void *__real_dlopen(const char *, int);
void *__wrap_dlopen(const char *path, int flags)
{
    ++loads;
    return __real_dlopen(path, flags);
}

static int reject(const char *file, const char *tag)
{
    napp_native_registry_t registry;
    napp_native_registry_init(&registry);
    mvp_diag_t diagnostic = {0};
    uint8_t digest[32];
    char hex[65];
    loads = 0;
    if (!napp_sha256_file(file, digest))
        return 0;
    napp_sha256_hex_format(digest, hex);
    bool accepted = napp_native_registry_load_so(&registry, "fixture", file, hex, NULL, &diagnostic);
    int pass = !accepted && !loads && !registry.count && diagnostic.abi_status == NP_E_PERMISSION &&
        strstr(diagnostic.message, tag) != NULL;
    printf("%s %s dlopen_calls=%u diagnostic=%s\n", pass ? "RED/PASS" : "FAIL", tag,
           loads, diagnostic.message);
    napp_native_registry_free(&registry);
    return pass;
}

int main(void)
{
    int ok = reject("build/elf-init.so", "DT_INIT_ARRAY");
    ok &= reject("build/elf-needed.so", "DT_NEEDED");
    ok &= reject("build/elf-runpath.so", "DT_RUNPATH");
    napp_native_registry_t registry;
    napp_native_registry_init(&registry);
    mvp_diag_t diagnostic = {0};
    uint8_t digest[32];
    char hex[65];
    const char path[] = "build/libnopen_test_echo.so";
    if (!napp_sha256_file(path, digest))
        return 1;
    napp_sha256_hex_format(digest, hex);
    loads = 0;
    if (!napp_native_registry_load_so(&registry, "echo", path, hex, NULL, &diagnostic))
        return 1;
    int required = F_SEAL_WRITE | F_SEAL_SHRINK | F_SEAL_GROW | F_SEAL_SEAL;
    int seals = fcntl(registry.providers[0].dl_fd, F_GET_SEALS);
    ok &= seals >= 0 && (seals & required) == required && loads == 1;
    printf("%s sealed native ELF seals=%#x dlopen_calls=%u\n", ok ? "PASS" : "FAIL", seals, loads);
    napp_native_registry_free(&registry);
    return !ok;
}
