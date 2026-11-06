# NS-002 | Legacy Compiler evidence-based audit

**Role / task:** ACTIVE_WORKER, Issue [#4](https://github.com/nopenstudio/NopenScript/issues/4), G1 only.  
**Control:** [#20](https://github.com/nopenstudio/NopenScript/issues/20).  
**Historical reference:** `archive/legacy-v0.6.0` **pinned** at `5cc687c0bc95c0519e6e9381057875f96c0f9e8b`.  
**Work branch:** `audit/ns-002-legacy` from exact `main` **`ff41218bb92d1b7538e906e2ee07baa1e7b8c37e`**.  
**Status:** historical audit, **NOT a working compiler**. No archive source copied into production.

References of the form `Legacy/v0.6.0/Name.cs:Lx-Ly` refer to the above exact commit, not the moving archive branch; [pinned source tree](https://github.com/nopenstudio/NopenScript/tree/5cc687c0bc95c0519e6e9381057875f96c0f9e8b/Legacy/v0.6.0). The original archive README documents owner-supplied provenance and line-ending normalization. This audit did not establish byte identity to the original user-uploaded files; it verified **all nine pinned Git blobs** using `git hash-object`.

## 1. Scope, method and trust boundary

- Inspected **all nine** archived C# source files, individually, with file and line evidence below. Source text was not rewritten, and archive was not moved, merged or force-pushed.
- CI: checkout the audit branch, fetch `archive/legacy-v0.6.0`, **assert its head equals the pinned commit**, `git show` nine pinned files into a disposable temporary directory and compare all Git blob hashes.
- Compile **all nine unchanged files** using the audit-only `FullAttempt.csproj` plus one empty entry point. This is a compilation attempt, *not* a real project build. The archive contains no standalone original project configuration, entry point or dependency manifest.
- Independently compile six unchanged historical files under an audit-only `Probe.csproj`. The parser requires an **explicit minimal `NopenCompilerConfig` stub** in that probe. This is an algorithm probe, never evidence of an end-to-end compiler.
- Re-run exactly **12 assertions**; record expected successful behavior, reproduced defects and architecture mismatch separately. Full source build failure remains visible even when diagnostic CI is green.
- No `Assembly.LoadFrom`, reflective call, legacy interpreter execution or Nopen source program was run. Third-party assemblies and legacy packages were **not** invented or installed.

## 2. Source inventory (9/9)

| Historical source | Role and dependencies (file:line) | Health, concrete defect or risk (file:line) | Testability / current-architecture fit |
| --- | --- | --- | --- |
| `ConfigInfo.cs` | Static version holder `ConfigInfo.versiyon` (L7-L12); only framework imports | Public mutable `string` rather than build metadata (L9-L11) | **CONFIRMED**: P01 reads `0.6.0`. Not a compiler component; archive or replace with build-time version |
| `DataInterface.cs` | Minimal quote-stripping `Denetle` (L9-L15); no custom dependency | Indexing `VERİ[0]` without empty guard (L11-L13), blindly strips last character without checking closing quote (L13) | **CONFIRMED**: P02; **DEFECTS** N01/N02. Does not implement robust literal parsing; discard method |
| `Etken.cs` | Mutable legacy `Etken` name/ID, command/data buffers (L10-L24); imports old config namespace | Unvalidated public string/buffer state (L12-L18); no modern eight-type object or ownership rules | **CONFIRMED**: P03 constructor. Name/ID concept may inspire symbols, but direct type reuse incompatible |
| `NopenCompilerConfig.cs` | Historic `.ns` + `.ncc` path/file loader (L275-L329), macro registration `Oluşturucu` (L230-L267), `LOAD`/reflection (L69-L138), `Yorumlayıcı` dispatch (L360-L381); depends on lexer and old `Etken` | `using System.Net.Configuration` (L7) breaks .NET 10 compile (**CS0234**); `Assembly.LoadFrom` + `Activator.CreateInstance` from discovered DLLs (L93-L106) is code execution if used; blanket `catch` around config read (L299-L314) silently hides errors; old `.ncc`/DLL schema incompatible | **FAILED** full-source build at L7; loader not executed for safety. **ARCHIVE** behavioral loader, not a modern `.nt`/XML implementation |
| `NopenInterpreter.cs` | Old action-dictionary interpreter (L14-L35), stateful `Çalıştır` (L109-L138); directly uses config `Kitaplar` | Swallows any `Ekleyici` exception (L37-L72); unrestricted public-instance-method name search and `Invoke` over loaded objects (L90-L105); returns after the first command (L119-L134) | **UNTESTED** execution by design (unsafe/incompatible); **DISCARD** as production component. Modern Compiler must contain **no source interpreter** |
| `NopenCompiler.cs` | Old `Nodes` encoder (L39-L106), `Factors` string-command encoder (L108-L175) and old numeric opcode table (L21-L32); depends on config, AST and `Etken` | Constructor unconditionally writes `factors.nbf` + `nodes.nbn` to CWD (L17-L36); `BitConverter` host-endian encoding without version/ABI contract (L44-L78); ad-hoc name-prefix parsing (L119-L169), no explicit final pending-factor flush (L170-L173) | **BLOCKED** full compile by config dependency; serialization not executed or accepted as current ABI. **ADAPT** concepts only after ABI freeze |
| `NopenLexer.cs` | Stateful `Pointer` token scanner (L27-L296), old delimiter table `$…;`, `#…\n`, quotes and pipes (L11-L14); depends on `Etken` and `NopenNode` numeric tags | Terminal integer never flushed and throws (L43-L76, L262-L295); source/operator resolution depends on `Etkenler` dictionary and prefix state (L97-L194); no contemporary operator table/location diagnostics | **CONFIRMED** P05, **DEFECT** N04, **GAP** C01. Candidate scanner ideas require rewrite for modern tokens/Unicode/diagnostics |
| `NopenNode.cs` | Mutable tagged value/AST union (L10-L35), typed storage fields, `Etken` link and nested arrays/lists (L13-L24) | `VERİ[0]` for character (L30), culture-sensitive `float.Parse` (L29), boolean parsed as `evet` (L33) although parser sends `doğru` (parser L162-L165); no Byte or Macro Name tags, `int`/float representation assumed | **CONFIRMED** P04, **DEFECT** N03; **ADAPT** AST concept only, not modern runtime value model |
| `NopenParser.cs` | `Parser` creates `PST` (L102-L175) and `Builder` assembles statement/list/paren groups (L23-L100); depends on config, `NopenNode` and `Etken` | `BEKLE += Point` appends `Tuple.ToString()` (L116-L144, L161), breaking numeric parsing; parser discards any pipe-prefixed token (L112-L115); `Liste` passed by reference into `NopenNode` then cleared (L73-L79; node L34-L35); only one nesting boolean (L29, L81-L93) | **DEFECTS** N05/N06 in isolated parser-stub probe. **ADAPT** grouping concepts, replace algorithm before production |

**Dependency graph:** `ConfigInfo` independent; `DataInterface` independent; `Etken` is a mutable shared record; `NopenNode` depends on `Etken`; `NopenLexer` depends on `Etken`/`NopenNode`; `NopenParser` depends on `NopenCompilerConfig`/`NopenNode`; `NopenCompilerConfig` depends on lexer and reflective dynamic assemblies; `NopenCompiler` and `NopenInterpreter` depend on config and historical nodes/commands. This coupling prevents treating the archive as a drop-in module.

## 3. Reproducible build evidence

**Reproduction (Ubuntu GitHub Actions + .NET 10):**

```sh
git checkout audit/ns-002-legacy
bash Audit/NS-002/tests/run.sh
```

The script *fails closed* if the archive branch tip changes or any pinned Git blob disagrees with its source path. It executes two builds against **unchanged** sources written to `mktemp`; no historic source file is edited. Manual equivalents once extracted into `<temp>/legacy`:

```sh
dotnet build Audit/NS-002/tests/FullAttempt/FullAttempt.csproj -c Release -p:LegacySources="<temp>/legacy" --nologo
dotnet build Audit/NS-002/tests/Probe/Probe.csproj -c Release -p:LegacySources="<temp>/legacy" --nologo
```

**Captured command outcome** on initial diagnostic run [42246366286](https://github.com/nopenstudio/NopenScript/actions/runs/42246366286), job `127989515175`:

| Execution | Exit | stdout (exact significant lines) | stderr |
| --- | ---: | --- | --- |
| Full source `dotnet build` | **1** | `NopenCompilerConfig.cs(7,18): error CS0234: The type or namespace name 'Configuration' does not exist in the namespace 'System.Net' (are you missing an assembly reference?)`; `Build FAILED.`; `0 Warning(s)`; `1 Error(s)` | Empty |
| Six-source probe `dotnet build` | **0** | `Build succeeded.`; `0 Warning(s)`; `0 Error(s)` | Empty |
| `dotnet <temporary probe-out>/Probe.dll` | **0** | `PROBE_ASSERTIONS=12 FAILURES=0`, detailed cases below | Empty |
| `bash Audit/NS-002/tests/run.sh` | **0** | `FULL_SOURCE_BUILD_STATUS=FAILED`; `ISOLATED_PROBE_STATUS=PASS` | Empty in captured diagnostic segment |

**Important:** CI workflow success means **the pinned-source extraction and diagnostic assertions passed**, NOT that the full old compiler built or worked. The full historical build is **FAILED on .NET 10** and remains **BLOCKED** for functional/end-to-end legacy compiler evaluation. No original `.csproj`, exact original target framework or dependency lockfile exists in this snapshot; no old-target build was attempted.

### F1 rework: exact historical error gate (new)

The prior run recorded a real `CS0234` failure but **incorrectly treated any failing full build as acceptable**, allowing unrelated errors to produce green audit CI. This is **fixed in the audit harness only**: `tests/classify_full_build.py` inspects **both** captured stdout/stderr, requires full-build nonzero exit, `Build FAILED.`, exactly `1 Error(s)`, and the exact `NopenCompilerConfig.cs(7,18): error CS0234` with the known namespace message. Identical lines repeated by dotnet in the summary remain a **single** reported error; any unrelated error, build-success exit or unexpected tool failure aborts `run.sh` before the selected subset probe. The positive/negative CLI fixture tests are in `tests/test_classify_full_build.py` and run inside the existing CI job. See [test instructions](tests/README.md). **This is validation of an expected historical failure, not a fix to the legacy compiler.**

## 4. Targeted regressions: measured evidence

Each result below is captured from actual code execution by the diagnostic probe; see `tests/Probe/Program.cs` for precise inputs. Expected defect reproduction is not a fix.

| Test | File:line under test | Input and observed effect | Classification |
| --- | --- | --- | --- |
| P01 | `ConfigInfo.cs:L9-L12` | version yields `0.6.0` | **CONFIRMED** |
| P02 | `DataInterface.cs:L11-L15` | `Denetle("\"abc\"")` yields `abc` | **CONFIRMED** |
| P03 | `Etken.cs:L12-L24` | `new Etken("X",9)` keeps name/ID and starts with empty commands | **CONFIRMED** |
| P04 | `NopenNode.cs:L24-L29` | integer node `"42"` stores `42` | **CONFIRMED** |
| P05 | `NopenLexer.cs:L43-L76` | input `"12 "` yields one integer token `"12"` | **CONFIRMED** |
| N01 | `DataInterface.cs:L11-L13` | empty input throws `IndexOutOfRangeException` | **DEFECT REPRODUCED** |
| N02 | `DataInterface.cs:L11-L14` | input `"\"abc"` (no close quote) silently becomes `"ab"` | **DEFECT REPRODUCED** |
| N03 | `NopenNode.cs:L33`; `NopenParser.cs:L162-L165` | boolean `"doğru"` stores `false` | **DEFECT REPRODUCED** |
| N04 | `NopenLexer.cs:L262-L295` | input `"12"` at EOF throws `ArgumentException` | **DEFECT REPRODUCED** |
| C01 | `NopenLexer.cs:L11-L14,L83-L89` | `"|Cam|"` produces old `YAZI` token, **not** `Macro Name` kind | **COMPATIBILITY GAP CONFIRMED** |
| N05 | `NopenParser.cs:L116-L144,L161` | numeric tuples `(SAYI,"12"),(SAYI,"3")` throw `FormatException` | **DEFECT REPRODUCED** |
| N06 | `NopenParser.cs:L51-L79`; `NopenNode.cs:L34-L35` | one-element list built through `{ hello ; }` ends with **zero** items | **DEFECT REPRODUCED** |

**12/12 assertions matched their documented expected observations.** This includes **5 positive checks**, **6 negative defect reproductions**, and **1 compatibility-gap demonstration**. These are selected algorithm checks, not a valid-language or full compiler test suite. `NopenCompilerConfig`, `NopenCompiler`, and `NopenInterpreter` were not runtime-executed.

## 5. Current language compatibility (approved vs prototype)

Authoritative direction: [roadmap #3](https://github.com/nopenstudio/NopenScript/issues/3) for architecture and approved decisions; [draft PR #2](https://github.com/nopenstudio/NopenScript/pull/2) contains **provisional examples, not normative executable grammar**. The old NS-001 foundation prose is superseded wherever later owner decisions differ.

| Current direction | Legacy observation (pinned source) | Result |
| --- | --- | --- |
| Eight kinds: Ondalıklı Sayı, Tam Sayı, Byte, Yazı, Karakter, Komut, Liste, Macro Name | `NopenNode.cs:L12-L22` tags SAYI/ONDALIK/KARAKTER/YAZI/ETKEN/ÖNERME/CÜMLE/LİSTE and terminators, no Byte/Macro Name; old nodes not modern list-backed variables | **INCOMPATIBLE**; old tags cannot be treated as current ABI |
| Literal `\|Macro Name\|` after `Oluştur` | `NopenLexer.cs:L11-L14,L83-L89` returns pipe literal as `YAZI`; `NopenParser.cs:L112-L115` drops pipe-leading lexemes | **INCOMPATIBLE**, observed C01; do not infer full owner-approved grammar |
| `Oluştur`, `Tut`, `Al` | `NopenCompilerConfig.cs:L277-L283` supports old config `LOAD/SET/CREATE/---`; no equivalent modern operator syntax in scanner/parser | **NOT IMPLEMENTED**; `Al`/`Tut` operand semantics still open |
| Hybrid `+ - * /`, `=`, `:`, braces | Old lexer delimiters only `NopenLexer.cs:L11-L14`; `NopenParser.cs:L64-L94` groups braces and parentheses in old way | **INCOMPATIBLE**; brace grouping idea only, semantics/precedence unapproved |
| `.nt` aliases; named XML project convention | `NopenCompilerConfig.cs:L289-L314` reads `<name>.ns` and `<name>.ncc` directly; no `.nt` or XML parser | **INCOMPATIBLE**; draft PR #2 example XML schema is not yet approved |
| C# compile-only, C Runtime executes compiled numeric operations | `NopenInterpreter.cs:L14-L35,L109-L138` is a C# action interpreter; `NopenCompiler.cs:L21-L36` emits `.nbf/.nbn` with historical code numbers | **FORBIDDEN TO IMPORT** interpreter; old opcodes not authorized as current ABI |
| List-object defaults, temporary stack and cleanup | Old `Etken.cs:L12-L18` stores strings and commands; `NopenNode.cs:L20-L35` stores a mixed union | **NOT DEMONSTRATED**; no current ownership/error semantics proven |

## 6. Security, provenance and production boundaries

1. **High severity if executed on untrusted inputs:** `NopenCompilerConfig.cs:L93-L106` loads arbitrary DLLs from discovered paths and instantiates a chosen type; `NopenInterpreter.cs:L90-L105` discovers public methods and invokes them. Do not run legacy loaders/interpreter in CI or transplant them into the modern compiler.
2. **Diagnostics/evidence loss:** `NopenInterpreter.cs:L37-L72` swallows exceptions; `NopenCompilerConfig.cs:L299-L314` also swallows config errors. Both invalidate success claims that depend solely on an exit code.
3. **Unsafe output practices:** `NopenCompiler.cs:L17-L36` writes relative output filenames with no output root validation or opt-in; byte encoding is unversioned and platform-dependent (`L44-L78`). No bytecode compatibility or security guarantee exists.
4. **Input robustness:** `DataInterface.cs:L11-L14`, `NopenNode.cs:L24-L35`, `NopenParser.cs:L112-L169` contain unchecked indexing/conversions, while parser/lexer do not propagate source spans. Audit probes are run only with fixed local test inputs.
5. **Dependencies:** archived snapshot provides nine C# sources but no original standalone solution, project, target framework declaration, dependency lockfile or licenses. No nonstandard third-party package was assumed. `System.Net.Configuration` failure is an **observed .NET 10 compatibility error**, not proof of an unavailable external package.
6. **Provenance:** archive README states nine user-provided inputs were text-normalized (BOM/CRLF). Audit verifies pinned Git blobs, **not** original raw SHA-256 uploads. The source archive does not supply a separate third-party licensing assessment; determine reuse permissions and provenance before shipping any adapted code.

## 7. Traceable coverage / limits

| Component/claim | Read-only source audit | Compiled in isolated subset | Executed assertions | Remaining unknown |
| --- | ---: | ---: | --- | --- |
| Metadata / simple string helper / factor record | 3/3 files | 3/3 | P01-P03, N01-N02 | production utility value |
| Old tagged node model | 1/1 | 1/1 | P04, N03 | eight-kind/lifecycle conformity |
| Old scanner | 1/1 | 1/1 | P05, N04, C01 | Unicode, full operator set, diagnostics |
| Old parser and grouping | 1/1 | 1/1 **with config stub** | N05, N06 | actual config integration, full grammar |
| Legacy configuration + library loader | 1/1 | 0/1 standalone subset | **NOT EXECUTED** | target framework, security, `.nt`/XML replacement |
| Legacy byte encoder | 1/1 | 0/1 standalone subset | **NOT EXECUTED** | deterministic ABI, round-trip compatibility |
| Legacy interpreter | 1/1 | 0/1 standalone subset | **NOT EXECUTED** deliberately | irrelevant to production compiler |
| **Total file coverage** | **9/9 reviewed** | **6/9 only in selected diagnostic build** | **12 assertions across selected components** | **Full build failed** |

There is **no measured percentage of a working modern compiler**. The numbers above quantify only inspected files, subset compilation and executed checks. Actual G1 grammar conformance, G2 compilation and C Runtime execution, ABI round-trip, fuzz/security behavior and eight-kind semantics were **not tested**. The old claim of “70% complete” is neither verified nor adopted.

**Conclusion:** Preserve archived inputs. Selectively redesign and test tokenization, AST and serialization *concepts* **after** the relevant language/ABI approval gates. Do not import legacy source interpreter, project loader, opcode numbers or file formats. See [REUSE-MATRIX.md](REUSE-MATRIX.md) for individually prioritized dispositions.
