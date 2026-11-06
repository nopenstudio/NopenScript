#include <stdio.h>
#include <string.h>

#define NOPEN_RUNTIME_VERSION "0.0.0-foundation"

int main(int argc, char **argv)
{
    if (argc == 2 && strcmp(argv[1], "--version") == 0) {
        puts("Nopen Runtime " NOPEN_RUNTIME_VERSION);
        return 0;
    }

    fputs("Nopen Runtime foundation: only --version is supported.\n", stderr);
    return 2;
}
