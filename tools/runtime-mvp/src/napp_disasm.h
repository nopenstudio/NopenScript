#ifndef NAPP_DISASM_H
#define NAPP_DISASM_H

#include "napp_loader.h"
#include <stdio.h>

/*
 * Disassemble a loaded NAPP v1.1 package to stream.
 * Disassembly is strictly read-only inspection and never grants VM execution.
 */
void napp_disasm_package(const napp_package_t *pkg, FILE *out);

#endif /* NAPP_DISASM_H */
