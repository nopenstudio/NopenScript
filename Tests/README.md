# NopenScript Verification Suites

All suites target the unified `.ns` standard, ABI 1.1 bytecode, the `sil` operator, `.nst` operator replacement tables, and the C11 Runtime.

- `bash Tests/smoke-compiler.sh`: builds Release C# compiler, checks `--version`, and verifies rejection of unsupported options.
- `dotnet run --project Tests/Lexer --configuration Release`: unit and conformance tests for UTF-8/BOM/Unicode 15 scanning, literals, `sil`, and `.nst` N-way / collision / negative validation.
- `make -C Runtime CC=gcc clean all test cli-smoke`: builds and runs C11 Runtime unit tests (`test_mvp`, `test_embed`) and 14 CLI smoke fixtures under GCC ASan/UBSan.
- `bash Tests/smoke-runtime.sh`: CMake/CTest build and smoke verification of `Runtime/`.
- `node Tests/e2e-v07-runtime.mjs`: unified `.ns` E2E incl. the call contract (auto type inference, `E_TYPE` locks, `E_NOT_CALLABLE` for Nesne, forbidden `f(a, b)`, `>>`/`ile` calls and `.nst` `ile with`).
- `node Tests/e2e-compiler-runtime.mjs`: live Compiler → C11 Runtime ABI 1.1 E2E suite (ROW ops, `sil`/DESTROY, trusted primitives, INNER/SELF/DESTINATION, CALL_STATIC, GLOBAL/POLICY, `.nbl` & `.npm2` native).
- `node Tests/e2e-v07-runtime.mjs`: live unified `.ns` standard, `sil`, and `.nst` positive & negative E2E suite on the C11 Runtime.
- `node Tests/e2e-cli-project.mjs`: one-command project CLI (`new`/`build`/`run`), `nopen.project.json`, `.nst` project integration, policy gating, and `E_SECURITY` path/symlink escape tests.
