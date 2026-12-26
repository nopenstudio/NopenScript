# NopenScript

NopenScript is a compiled programming language with a C# compiler (`Compiler/`) targeting the ABI 1.1 bytecode format (`.app` / `.nbl`) and a C11 virtual machine & embeddable runtime (`Runtime/`).

All `.ns` source files compile directly with the single unified NopenScript standard (there is no legacy v6.0 mode, `--lang` flag, or `.ns7` extension split).

## Core Language Model: Nesne – Veri – Operatör

NopenScript is built around three core concepts:

1. **Veri (Pure Data)** — Plain immutable-by-value variables bound directly with `:` (e.g., `Toplam Puan: 42.`, `Devam: Doğru.`, `Kullanıcı Adı: "Ali".`). Multi-word Turkish identifiers are supported; apostrophes (`'` / `’`) are forbidden inside variable, object, or parameter names.
2. **Nesne (Live Object)** — Persistent stateful entities created with `oluştur |Ad|.` / `oluştur |Ad|: <değer>.` / `oluştur |Ad|: { ... }` and inner verbs declared with `fiil oluştur |Fiil|: ... { ... }`. Live objects are accessed through five attached apostrophe role suffixes (`'in değeri` Read, `'daki`/`'taki` Enter, `'a`/`'e` Transfer, `'ı`/`'i`/`'u`/`'ü` Configure, `'dan`/`'den` Inner) and explicitly destroyed with the single-word **`sil`** operator (`Panel'i sil.` → ABI 1.1 `DESTROY 0x15`).
3. **Operatör (Operator)** — Single-word core keywords in the lexer (`oluştur`, `fiil`, `sil`, `ise`, `tekrarla`, `tut`, `değil`, `Doğru`, `Yanlış`, plus `ile`, `bu`). Note that `fiil oluştur` is two independent operators (`fiil` + `oluştur`) working side by side so each can be aliased independently via `.nst`.

## Call Contract: Type Inference, Fiil vs Nesne, and the `>>` / `ile` Call Operator

**`oluştur` decides the kind from the right-hand side** (`[TÜR] oluştur |İSİM|: DEĞER.`):

| Source | Result |
| --- | --- |
| `oluştur \|Sayac\|: 0.` | `Tam Sayı` |
| `oluştur \|Ad\|: "Ali".` | `Yazı` |
| `oluştur \|Topla\|: Tam Sayı a, Tam Sayı b { ... }` | `Fiil` (parametered block) |
| `oluştur \|Ekran\|: { ... }` | `Nesne` (parameterless block) |
| `Fiil oluştur \|Selamla\|: { ... }` | parameterless `Fiil` (also valid nested, and inside a Nesne as an inner verb) |

- An explicit type locks the right-hand side: `Tam Sayı oluştur |X|: "abc".` → `E_TYPE`.
- A created variable rejects a bare value of another type (`Sayac: "abc".` → `E_TYPE`). Change the type explicitly with `Sayac: Yazı "abc".`, or turn a Nesne/variable into a Fiil with `Ekran: Fiil { ... }`.
- **Only a `Fiil` runs.** `Ekran.`, `>> Ekran.` and `1 >> Ekran.` are compile errors (`E_NOT_CALLABLE`: *Nesne doğrudan çalıştırılamaz; bir fiil çağırın.*).
- **`func(arg, arg1)` is forbidden** (`E_PARSE`). Parentheses only group expressions (`(a + b)`, `10, (30, 12 >> Topla) >> Topla`). Call with the operator: `30, 12 >> Topla tut.` ≡ `30, 12 ile Topla tut.` (`>>` and `ile` lower to the same call), chain left to right with `30, 12 >> Topla >> İkiKatı tut.`, and call object verbs with `"Selam" >> Ekran'daki Yazdır.`. The built-in role flow `Konsol'a "Selam" yazdır.` is unchanged.
- A parameterless `Fiil` runs when its name is written: `Selamla.`, `Ekran'daki Yenile.`.
- `ile` is a canonical operator and can be renamed in a `.nst` table (`ile with` → `30, 12 with Topla tut.`). A plain `a ile b` result grouping still works when `b` is not a Fiil.
- **`Temel Al` operator (scoped namespace / object base):** Avoid repeating `Topluyo'daki ...` or `HTTP'deki ...` by opening a module, `.nbl` library namespace, or live `Nesne` into the current lexical scope with the accusative suffix: `Topluyo'yu Temel Al.` (after which `Token Adı.`, `Token >> Oturum Aç.`, etc. resolve directly to `Topluyo'daki ...`; ambiguities across multiple bases fail fast with `E_AMBIG`).

## `.nst` — Nopen Script Table (N-Way Operator Replacement Table)

A `.nst` file is a plain-text UTF-8 table that binds additional single-word operator spellings to canonical NopenScript operators:

```text
# Each non-empty, non-comment line maps: <canonical_operator> <binder>
oluştur create
oluştur yap
fiil func
sil destroy
tut return
ise if
değil not
tekrarla repeat
Doğru true
Yanlış false
ile with
temel al use
```

Rules:
- Empty lines and `#`-comment lines are ignored.
- Every active line must have **exact 2 fields** (`<canonical_operator> <binder>`). Spaces, newlines, or apostrophes (`'` / `’`) inside names, unknown canonical operators, or lines with `< 2` or `> 2` columns are compile errors (`E_TABLE`).
- **N-way mapping:** Original Turkish canonical operators always remain valid. Any number of binders (2, 10, 200+) may map to the same canonical operator; all lower to the canonical operator token in the Lexer.
- **Collision rule:** Reusing a binder name or colliding with any existing canonical operator aborts compilation with the exact message: `İki aynı operatör adı bulunamaz`.
- **Reserved keyword rule:** Every binder defined in `.nst` is a reserved keyword in that compilation and cannot be used as a variable, object, field, or parameter name.
- **CLI & Project integration:**
  - Single-file CLI: `nopen compile <source.ns> -o <out.app|out.nbl> [--table <file.nst>]` (also supported on `validate` and `diagnostics`).
  - Project manifest (`nopen.project.json`): optional `"table": "nopen.nst"` field. `nopen new <name>` generates an empty `nopen.nst` and sets `"table": "nopen.nst"`. If the table file is empty or absent, standard Turkish is used.
  - **Security:** `nopen.project.json` enforces project-root containment, relative-path-only checks, `..` traversal rejection, and symlink-escape protection (`E_SECURITY`) on `"table"`, `"entry"`, `"libsDir"`, `"assetsDir"`, and `"outDir"`.

## Components

- `Compiler/` — C# (.NET 10) unified `.ns` Lexer/Parser/Binder, `.nst` table loader, ABI 1.1 IR verifier & `.app`/`.nbl` emitter, and project CLI (`new`, `build`, `run`, `compile`, `validate`, `diagnostics`, `inspect-library`).
- `Runtime/` — C11 ABI 1.1 bytecode verifier, VM, GC, native NPM2 plugin loader, and embeddable C API (`include/nopen_embed.h`).
- `Specifications/FOUNDATION.md` — Language contract and architectural boundaries.
- `Specifications/NS-004-ABI-v1.1.md` — ABI 1.1 binary package and opcode specification.
- `Tests/` — Lexer/`.nst` conformance suite, Compiler & Runtime smoke scripts, and live Compiler → C11 Runtime E2E suites.
- `.github/workflows/` — CI workflows for Compiler, Runtime, and live E2E gates.

## Prerequisites

- .NET **10 SDK**
- CMake **3.20+** and a C11-capable compiler (`gcc` / `clang` / MSVC)
- Node.js **22+** (for E2E suites)

## Quick Start

```sh
# Build Compiler (Release)
dotnet build Compiler/Nopen.Compiler.csproj -c Release -nologo

# Build & test C11 Runtime (ASan/UBSan + embed API + CLI smoke)
make -C Runtime CC=gcc clean all test cli-smoke

# Create, build, and run a project
dotnet run --project Compiler/Nopen.Compiler.csproj -c Release --no-build -- new merhaba
dotnet run --project Compiler/Nopen.Compiler.csproj -c Release --no-build -- build merhaba
dotnet run --project Compiler/Nopen.Compiler.csproj -c Release --no-build -- run merhaba
```

## Verification Gates

```sh
bash Tests/smoke-compiler.sh
dotnet run --project Tests/Lexer --configuration Release
make -C Runtime CC=gcc clean all test cli-smoke
bash Tests/smoke-runtime.sh
node Tests/e2e-compiler-runtime.mjs
node Tests/e2e-v07-runtime.mjs
node Tests/e2e-cli-project.mjs
```

### Native module objects

An NPM2 provider can use a qualified identity such as `os.metin`. Use
`--native-manifest os.metin.npm2 --native-import Metin.Uzunluk os.metin metinuzunluk`
to bind the export as a module verb.

```nopenscript
Ölçü: "İzmir" >> Metin'deki Uzunluk.
Ölçü tut.
```

The module object can contain nested objects and is non-callable. Its verbs use
`>>` or `ile` for arguments. A parameterless verb can use its qualified name alone.

Host applications can register a trusted descriptor and its instance state with
`nopen_embed_register_native`, or load a digest-verified module with
`nopen_embed_load_native_with_context`. During the callback,
`nopen_native_host_data` returns the registered state. Providers can require an
exact host capability using `nopen_native_policy` on a borrowed Ref argument.
Blocking adapters can poll `nopen_embed_cancel_pending`. These host functions
leave the ABI 1.1 `np_api_v1` and NPM2 wire layouts intact.
