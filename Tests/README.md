# Foundation smoke checks

The checks are **build-only and CLI-only**. No source-language interpretation, bytecode execution, or GPU/kernel-related tests exist here.

- `bash Tests/smoke-compiler.sh`: builds a Release C# executable; verifies the exact `--version` response and rejects an unsupported option.
- `bash Tests/smoke-runtime.sh`: CMake-configures and builds the C executable; CTest checks `--version` text and rejection of an unsupported option.

The scripts can be run independently. CI runs them as separate jobs so a missing local .NET installation does not block C runtime tests.
