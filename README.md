# Nopen Script

Nopen Script is a **compiled-language project under design**. This repository contains the initial buildable foundation, **not** a usable language implementation.

## Components

- `Compiler/` — C# compiler **skeleton**. Source analysis and compilation will belong here; it must not become a source interpreter.
- `Runtime/` — C runtime **skeleton**. Future compiled operations will be executed here, not Turkish source syntax.
- `Specifications/FOUNDATION.md` — confirmed architectural rules and deliberately unresolved questions.
- `Tests/` — build and smoke checks.
- `.github/workflows/` — CI for both components.

## Prerequisites

- .NET **10 SDK**
- CMake **3.20+** and a C11-capable C compiler (GCC/Clang/MSVC)
- Bash for the convenience smoke scripts

## Build and run

```sh
dotnet build Compiler/Nopen.Compiler.csproj --configuration Release
dotnet run --project Compiler/Nopen.Compiler.csproj --configuration Release --no-build -- --version

cmake -S Runtime -B build/runtime -DCMAKE_BUILD_TYPE=Release
cmake --build build/runtime --config Release
ctest --test-dir build/runtime --output-on-failure
./build/runtime/nopen-runtime --version
```

On Windows, the CMake executable path depends on the chosen generator and configuration.

Or run the independently usable smoke checks:

```sh
bash Tests/smoke-compiler.sh
bash Tests/smoke-runtime.sh
```

Both executables currently accept **only** `--version` and reject other arguments. Neither compiles, interprets, or runs Nopen Script code. The CLI version `0.0.0-foundation` marks this placeholder stage, not a specification/version guarantee.

## Project discipline

Confirmed rules are documented in [FOUNDATION.md](Specifications/FOUNDATION.md). Unresolved language behavior and the internal formats of `.app`, `.nbl`, and `.hardapp` are **not** decided by this scaffold. Feature work is proposed via reviewed pull requests, not direct development pushes to `main`.
