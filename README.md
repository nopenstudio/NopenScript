# Nopen Script

Nopen Script is a compiled-language project under design. The S1 compiler can emit standalone ABI 1.1 applications for a small subset of v6 source.

## Components

- `Compiler/` — C# source analysis, binding, and S1 application emission.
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

## S1 application emission

Compile the example with the production CLI after the Release build.

```sh
dotnet run --project Compiler/Nopen.Compiler.csproj --configuration Release --no-build -- \
  compile Examples/NS-009-S1/sample.ns -o ./demo.app --module demo
cmp ./demo.app Tests/Golden/fixtures/demo.app
node Tests/emitter-s1.mjs
```

The compiler produces a little-endian ABI 1.1 `.app` from the integrated v6 Binder result. S1 supports scalar literals, plain lists, parenthesized expressions, arithmetic, equality, negation, and `tut`. The optional module identifier defaults to `main`. Bindings, declarations, calls, selectors, and control flow are outside S1. Diagnostics go to standard error and failed compilation leaves an existing output untouched.

The Runtime CLI currently supports `--version`. S1 verifies the application wire format and does not execute the generated file. The compiler's `0.0.0-foundation` version identifies the development stage.

## Project discipline

Confirmed rules are documented in [FOUNDATION.md](Specifications/FOUNDATION.md). Unresolved language behavior and the internal formats of `.app`, `.nbl`, and `.hardapp` are **not** decided by this scaffold. Feature work is proposed via reviewed pull requests, not direct development pushes to `main`.
