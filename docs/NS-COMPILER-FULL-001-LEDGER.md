# NS-COMPILER-FULL-001 — production coverage ledger

Authority: [Issue #39](https://github.com/nopenstudio/NopenScript/issues/39) · [CONTROL #20](https://github.com/nopenstudio/NopenScript/issues/20) · [roadmap #3](https://github.com/nopenstudio/NopenScript/issues/3).
Normative sources: [v6.0 incl. SELF erratum](https://github.com/nopenstudio/NopenScript/blob/2f0eca7d0703b944c502b67f646602a0e02e3d2a/Specifications/v6.0/NS-003-SOZ-DIZIMI-v6.0.md), [grammar](https://github.com/nopenstudio/NopenScript/blob/2f0eca7d0703b944c502b67f646602a0e02e3d2a/Specifications/v6.0/grammar.ebnf), [operators](https://github.com/nopenstudio/NopenScript/blob/2f0eca7d0703b944c502b67f646602a0e02e3d2a/Specifications/v6.0/operators.json), [tooling](https://github.com/nopenstudio/NopenScript/blob/2f0eca7d0703b944c502b67f646602a0e02e3d2a/Specifications/v6.0/tooling.json), [ABI 1.1 R2](https://github.com/nopenstudio/NopenScript/blob/2f0eca7d0703b944c502b67f646602a0e02e3d2a/Specifications/NS-004-ABI-v1.1.md).
Performance: [#28](https://github.com/nopenstudio/NopenScript/issues/28). Application exams: [#23](https://github.com/nopenstudio/NopenScript/issues/23).
No Runtime, VM, Engine, OS or .hardapp work, no merge or release.

## CP00 — historical inventory, not a tested checkpoint

- Authorized base / S1: `2f0eca7d0703b944c502b67f646602a0e02e3d2a`. Tree: `136b71d0fb22622ef9d130f9f664af887877fd20`.
- Binder ancestor: `61f1f011298c4eeb9f8a939253cacdfe089049f0`; main: `14db51edf787a446a0cf19d57f5aa351fcf101c5`; draft PR #38: `e2386cf39675adbfd2a049e4275fa43a380f969b`. Checked remote refs and open PRs before opening `work/ns-compiler-full-001`. No other active Compiler writer evidenced in those refs or current CONTROL records. External-session state cannot be independently observed; Owner's Runtime HOLD is recorded in #39 and #20, not an assertion that an external session was stopped by this worker. Existing refs and PRs remain untouched.
- CP00 ledger records source inventory only. Exact checkpoint SHA is the containing Git commit; use `git rev-parse HEAD` on the production branch and verify the parent before continuing. A commit cannot embed its own SHA without changing it.
- **BLOCKED_TEST_ENV:** local `dotnet build Compiler/Nopen.Compiler.csproj -c Release --disable-build-servers -m:1` and `dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -m:1` both returned shell exit 127 (dotnet: command not found). `git ls-remote https://github.com/nopenstudio/NopenScript.git HEAD` returned 128 (Could not resolve host: github.com). Node v22.16.0 available. GitHub connector can read/write authorized source objects but is not a build runner. No fresh Release DLL, no production test execution, no compiled project output; no CI change.
- Owner-reported ordinary Binder 122 PASS + 3 ROOT_RESOLVED, Android capacity 24/24 and ~472 MiB peak RSS are **historical evidence on the ancestor**, not a test result for this branch. Independent Binder/SEC006 acceptance, target hardware acceptance, CI and review remain open.
- S1 observed in exact source: AppLowering accepts only root Emit/Evaluate and pure value expression operations; rejects Place/Permission/Selection, Bind, declarations, calls, control flow. AppEmitter writes one root function and one source. Program accepts one source and .app output. No project manifest reader or general linker in this base.
- The S1 test has two historical unsupported-boundary assertions for Bind/Conditional. When these become supported, preserve the original test as historical and report the new behavior/successor evidence explicitly; do not silently change its expected outcome. The S1 demo byte-identical requirement and other tests remain mandatory.

Status: PRESENT = source exists at base (not independently verified); PARTIAL = incomplete implementation; TODO = no required implementation observed; BLOCKED_SCHEMA = a canonical input contract is not yet located; PENDING = no current execution; IMPLEMENTED_UNVERIFIED = new code exists, tests not executed. A verified PASS requires exact SHA, command and actual exit/result. No row marked PASS below.

## CP01 — pure value lowering extension (IMPLEMENTED_UNVERIFIED)

- Parent / CP00 inventory commit: `86d48d4b56442406864eb519c59f3e393646517e`.
- Production branch: `work/ns-compiler-full-001`; [draft PR #40](https://github.com/nopenstudio/NopenScript/pull/40), base work/ns-009-emitter-001 at `2f0eca7d0703b944c502b67f646602a0e02e3d2a`.
- `Compiler/Emission/AppIr.cs`: lower the existing flat `GroupedResult` operation into ABI GROUP (0x11), retaining nested group evaluation order. Lower a value-only Selection into SELECT (0x12) using the exact semantic BaseId/AxisIds; do not flatten adjacent selector operations or substitute constant folds for operand evaluation. Emit MARK_SPAN (0x1F) after evaluation of each coordinate, including transparent parentheses/compound expressions, with the full coordinate source span. Validate base/axis mapping and account for exact stack effects (GROUP n→1, SELECT n+1→1, MARK_SPAN 1→1). Preserve the existing successful-integrated-Binder gate and reject operations needing Place/Permission/Required or live-reference selection metadata; reference/ROW/call/identity lowering remains incomplete.
- `Compiler/Emission/AppEmitter.cs`: encode the three existing ABI instructions, using X for GROUP count / SELECT dimension count, zero reserved operands. No opcode or ABI changes, no Runtime edits. Existing S1 opcode mapping, section layout and source mappings are retained in source, not yet byte-verified.
- `Tests/emitter-values.mjs`: new compiler-side checks of flat/nested groups, tuple/chained selectors, computed and Unicode-subscript coordinates, grouped-result selection, exact coordinate MAP, canonical sections, stack height, deterministic recompilation, S1 demo equality, negative index/type diagnostics and atomic failure, still-unsupported Bind. This does not execute generated bytecode and does not claim runtime semantics have passed.
- Test artifact Git blob `3d86b8f89dba136fc67d7feb9a81b0f265cc00b7` matches local `git hash-object` of the exact JS file. Node v22.16.0 `node --check` exit 0 (syntax only). Attempt to launch the test, exit 1: `AssertionError [ERR_ASSERTION]: ifError got unwanted exception: spawnSync dotnet ENOENT` at compile(), first demo case. No behavioral assertion reached. Local Release commands exit 127, as recorded at CP00; local checkout blocked by DNS. CP00 GitHub checks count 0; no remote build evidence. No test oracle weakened.
- **Disposition: PARTIAL / BLOCKED_TEST_ENV.** CP01 is a saved source checkpoint, NOT a tested/accepted checkpoint. Latest exact SHA is the Git commit containing this section; use git rev-parse HEAD. Last inherited baseline is S1, whose prior owner reports do not establish independent full acceptance. Resume at a real .NET 10 SDK checkout: build Compiler and adapter, run `node Tests/emitter-s1.mjs` and `node Tests/emitter-values.mjs`, then all prior ordinary Compiler regressions below. Fix actual failures before broadening the unverified delta. Next implementation gates: typed multi-function IR / lexical and control-flow model, object/role/call lowering, general ABI sections/verifier, project schema and linking, CLI, genuine project corpus, measured optimization, final repeated clean test rounds. Do not launch another concurrent Compiler writer. No merge, Runtime work or release.

## CP02 — typed multi-function IR and lexical lowering (IMPLEMENTED_UNVERIFIED)

Authority: [Owner source-first order](https://github.com/nopenstudio/NopenScript/pull/40#issuecomment-7680119602). Parent CP01 `525e7552eca2fb3b82b4c8ad59c18402ee173a0d`. The SDK/clone environment is no longer a stop condition for source production; Termux is the actual build/test executor. All new behavior is NOT RUN.

- Exact B1 declaration inventory retained in integrated Binder result; internal standalone entry point has no imports, hosts or external grant data. Unresolved lexical permissions remain Runtime obligations (not grants); public Binder permission policy is unchanged. Explicit SELF marker carried from the selected Binder node.
- `AppIr.cs`, `AppLowering.cs`, `IrVerifier.cs`: typed ABI opcodes, structural type/signature descriptions, multiple functions, lexical slot allocation by symbol ID, local depth, capture-site and scope descriptors; Bind, slot references, Read, declarations, object child creation/initialization, values, blocks, conditional, repeat, ordinary callable declaration/invocation, parameters, role markers and single-family row locator path when representable. Initializers use IS_INIT/HAS_CHILD and creator/child instructions. Calls evaluate selected target first; CALL_REF retains live binding and structural signature gate. Unrepresentable role/ROW cases reject rather than omit checks. SELF rebind remains rejected.
- Compiler IR check verifies typed stack, local depth/slot, environment joins, capture sites, argument kinds, ordinal/signature, branch targets and reachability; exact peak stack is written to FUNC. Not an independent Runtime verifier.
- Canonical writer emits STR, TYPE, CONST, PARAM, SIG, FUNC, CODE, SOURCE, MAP, with IMPORT/EXPORT relocation infrastructure. GLOBAL/POLICY_REQUEST remain empty. S1 code/section order intended preserved, not verified.
- Tests: `Tests/emitter-ir.mjs` checks actual emitted .app records. `Tests/emitter-s1-successor.mjs` and `Tests/emitter-values-successor.mjs` retain applicable previous assertions; replace only the historical unsupported Bind/Conditional boundaries with positive deterministic successor assertions. The original two files and frozen oracles remain unchanged. All tests NOT RUN.
- Open: qualified selectors with explicit prefix, complex ROW chains, inner/external convention/nominal receiver provenance, callable ordinals in independent block frames, project/alias file schemas, import/export/library publication, native descriptors, package validation/link, full CLI, realistic scale and optimization evidence. Continue independent source work.

## CP03 — explicit module compilation, package catalogs, CLI (IMPLEMENTED_UNVERIFIED)

Parent CP02 `905a21445d3527d4f68bf3b85c65f29a490dd910`. New production code is saved without claiming execution.

- Rootless NNBL compilation with explicit export selection, canonical import/export relocation, independent library catalog reader with ABI 1.1 header/record/code checks, structural signature matching, explicit transitive library references and dependency cycle checks. Native NPM2 descriptors can be read as compiler metadata without loading or running native code.
- Explicit CLI module/provider/import/export and one-word terminal alias arguments, validate/diagnostics/symbols/signatures/grant-requests/format/inspect-library. Atomic temp-file output retained. Formatter deliberately leaves unsupported or non-equivalent complex rewrites unchanged.
- Alias metadata is passed through the existing declaration collision gate, and grammar scanning retains original source spans. No role alias or ambient provider discovery. Alias bracket depth participates in parser nesting checks.
- XML and .nt on-disk schemas remain BLOCKED_SCHEMA: Foundation states schema unspecified, v6 §6.3 specifies project behavior but not a file grammar, #15 requests implementation but does not establish fields. Explicit CLI is a worker-selected engineering interface, not a claimed approved manifest schema. Separate source modules can link through .nbl, but general multi-file single-module compilation is not complete.
- `Tests/compiler-project.mjs` exercises actual library/app compilation, malformed-format rejection, explicit provider linking, NPM2 metadata, aliases, spans, CLI and deterministic atomic output. NOT RUN. No native execution, Runtime or .hardapp changes.
- Outstanding: complete nominal receiver/inner lowering, complex row and nested lexical capture variants, full source/project schemas and source-map support across multiple files in one module, general global/policy emission, measured optimization, Termux build/test and independent acceptance.

## CP04 — Termux qualification runner and multi-module workloads (NOT RUN)

Parent CP03 `d76e9ab16004cf83623050745aacb9f358c3e815`.

- `Tests/compiler-full-termux.sh`: two clean Release rounds by default, exact HEAD / tracked-worktree checks, per-command exit codes and timings, environment information, separate logs, no stale DLL execution on build failure. Runs grammar, golden corpus, lexer/parser, declaration, Binder regressions/probes, ordinary resource measurements, emitter successors, typed IR, project and scale tests. Command EXIT_0 is intentionally not a per-vector PASS assertion; examine recorded BLOCKED/PENDING/ROOT_RESOLVED. Original superseded emitter tests and independent SEC006/Runtime gates explicitly NOT_RUN. Existing test files remain unchanged.
- `Examples/NS-COMPILER-FULL-001`: checked-in nine-module inventory workflow and app, using actual language bodies for arithmetic, lexical alias, object child, condition and result selection. `Tests/compiler-scale.mjs` compiles that project twice and a deterministic 108-module inventory workload plus app twice in separate output directories, comparing complete packages and logging hashes, sizes and timings. These are separate modules, not same-module source merge, and not independent #23 application acceptance.
- No runtime or native code is executed; source-only handoff. All new test assertions and builds remain NOT RUN until Termux. This checkpoint does not establish that all sample sources compile or that any throughput threshold is met.

Owner invocation after fetching the exact checkpoint:

```sh
bash Tests/compiler-full-termux.sh --expected-head "$(git rev-parse HEAD)"
```

Use the log path printed by the script to return the actual result, including `environment.txt`, `summary.tsv`, per-suite logs. For a quick first compile gate use `--rounds 1`; qualification requires both rounds and independent review.

## CP05 — lowering review, conservative optimization, exact-owner limits (IMPLEMENTED_UNVERIFIED)

Parent CP04 `e64177670cb1c12938d57cee154a64c27c7a0e58`. Source-only production continues; no SDK execution claimed.

- Pure arithmetic and aggregate lowering now uses an iterative work stack, preserving source operand order. Complex recursive expression paths have a bounded depth. Qualified single-family selection lowers the selected owner prefix from its semantic inputs, rather than silently reconstructing a canonical owner.
- Typed inner PREP_INNER/CALL_INNER path is implemented for a pre-existing ABI-representable receiver signature and exact owner relation. The Binder's source-only ExactOwnerSymbolId without a nominal ABI identity is still rejected. No nominal identity is invented. General source inner/external convention establishment and full ROW-chain lowering remain open.
- Object initializer review found that looking up an owner after potentially rebinding it could select a different entity. Until an exact lexical owner carrier is implemented, the emitter refuses owner-changing initializer bodies and captured implicit owner access rather than generating incorrect code. This is a real remaining lowering gap, not acceptance; explicit qualified paths retain their evaluated owner.
- Optional `--optimize` removes only fresh base-local declaration guards before any effectful initializer, and only when the entire bound program has no Repeat marker. No child/permission checks removed, default unoptimized code retained for original fixtures. No arithmetic carrier substitution. Actual optimized/unoptimized CODE, MAP and size checks, repeat and object non-elision controls, qualified selection and arithmetic-chain checks are in `Tests/emitter-lowering.mjs`. These tests are NOT RUN; equivalence and measurements await Termux and reviewer.
- Termux runner now includes this suite. No existing test oracle or frozen specification modified.

### Source handoff

**PARTIAL_SOURCE / IMPLEMENTED_UNVERIFIED.** CP02–CP05 source delivered for Termux. It is not accurate to label this the full Nopen Compiler.

Remaining concrete scope:
1. Build and execute all ordinary suites on the exact delivered SHA; fix actual C# compiler errors and test failures, repeat two clean rounds. All new tests/builds NOT RUN.
2. Full general inner/external source conventions, exact nominal and captured object owners, nested parameter captures and chained ROW/location lowering. General source mutation and host-policy/global emission not complete. No substitute grants or synthetic identity.
3. Normative XML/.nt on-disk schema and full single-module multi-source declaration/source-map assembly remain incomplete. Explicit independent module compilation and libraries are implemented but unverified.
4. Full formatter coverage, complete application exams #23, independent ABI/SEC006 acceptance, measured performance/optimization beyond the bounded source pass. No Runtime/.hardapp implementation or execution.

## CP06 — ordinary build recovery (IMPLEMENTED_UNVERIFIED)

Parent CP05 `33d58f69a27ad7a1a23ab2867662856ae34c4914`. Authority: [ROOT consolidated repair order](https://github.com/nopenstudio/NopenScript/pull/40#issuecomment-7741122756).

- Owner evidence as reported by ROOT (archive `compiler-cp05.tar.gz`, SHA-256 `572431e83b13059a7af09b1ded25862752734e9c9733635cf32007fb4febed4d`): Android aarch64 / SDK 10.0.115 / MSBuild 18.0.37 / Node 26.13.1. Five clean commands exit 0, five build commands exit 1, grammar and corpus four commands exit 0. All five build logs report one distinct error, CS9124 in PackageCatalog.cs(10,37), zero warnings; production suites BLOCKED. Six corpus fixture integrity records, 231 pending, zero conformance. Worker read the exact ROOT comment, not the original archive; these are historical Owner results on CP05, not CP06 results.
- Fix: `PackageException.Stage` reads existing `Code` twice instead of capturing the primary constructor parameter `code`. This removes the duplicate-state diagnostic while preserving the exact link/verify/format classification. No ABI, package validation, permission, diagnostic mapping or test changes.
- Source review: enumerated all 17 C# paths changed by CP02–CP05, checked primary-constructor initialization/capture patterns and relevant Binder/parser/IR/Emitter/CLI/formatter call signatures against exact base. No additional definite ordinary compilation defect identified. This is a source inspection, not a compiler proof.
- Local environment: `command -v dotnet`, `command -v csc`, `command -v mono` returned no path; `dotnet --info` exit 127 (command not found). No current clean, build, behavioral regression, measurement or independent acceptance executed. Do not count CP05 command exits as CP06 PASS.
- Existing PR #40 was already merged under the preceding Owner instruction (merge commit `a12b37055a3715eb08ef86a56ad22becca549366`); its current closed/merged state was verified before this repair. CP06 is on the explicitly authorized production branch only. No new merge, release, force push, Runtime/.hardapp change or new large feature delta.
- **Outstanding C1–C4:** C1 rebuild and ordinary Binder/front-end regressions; independent defensive acceptance remains open. C2 complete nominal/inner/external calls, captured owners, nested parameters, ROW chains, mutation and global/policy emission. C3 approved XML/.nt disk schema and same-module multi-source assembly; explicit module/package support remains unverified. C4 full formatter, application exams, optimization evidence and two clean qualification rounds. See CP05 and feature inventory; this repair does not change coverage.

Owner next: fetch the branch, verify the exact CP06 commit reported at handoff, and execute `bash Tests/compiler-full-termux.sh --expected-head "$(git rev-parse HEAD)" --rounds 1`. Return `environment.txt`, `summary.tsv` and failing suite logs. Final qualification still requires two clean rounds. **PARTIAL_SOURCE / BUILD_REPAIR_UNVERIFIED; stop for Owner run.**

## CP07 — same-module declaration parts and original source maps (IMPLEMENTED_UNVERIFIED)

Parent CP06 `4e4b0868c8c6dcc6712e03f6d761f7bac57f8065`. [ROOT receipt and order](https://github.com/nopenstudio/NopenScript/pull/40#issuecomment-7760290404): Owner round 1 on CP06, 50 commands EXIT_0, five Release builds zero warnings/errors, four NOT_RUN, TEST_EXIT=0. 109 products matched recorded module/size/hash across two build directories. These are Owner/ROOT-reported historical evidence only; no local SDK and no CP07 build/test result.

- Explicit repeatable CLI `--part <declarations.ns>` accepts independently parsed, declaration-only files before the entry source. One combined integrated Binder invocation resolves shared declarations and detects duplicate/collision errors; no change to Binder grants or validation. No new XML/.nt disk schema. Multiple executable file roots remain blocked: v6 defines each file's own root loop but does not specify same-module multi-root initialization/order/repeat semantics. No arbitrary root merging.
- Original file names, byte lengths, BOM/CRLF and scalar positions preserved in relocated SOURCE/MAP. Primary and related source diagnostics mapped back to original files; cross-file aggregate spans have no fabricated interval. Existing single-source CLI remains unchanged. Full multi-source symbols/signatures/grant-request and formatter output is deliberately not enabled until all nested source-bearing metadata can be projected (including permission details).
- `Tests/compiler-multisource.mjs`: positive cross-part calls, deterministic bytes, original maps, duplicates with related source, exact arithmetic diagnostic, rejection of executable parts/duplicates/incomplete parts, atomic output. Added to Termux runner; NOT RUN.
- Worker-selected explicit part ordering and unique display-name restriction are engineering input conventions, not claimed normative manifest decisions. Existing fixtures/oracles, ABI and Runtime unchanged.

## CP08 — ordinary scalar VALUE parameter capture in executing blocks (IMPLEMENTED_UNVERIFIED)

Parent CP07 `72e091f6c0a87730fd48440e92314975f7c6de26`. ABI §8.3 defines VALUE as a snapshot; independent blocks use their own empty parameter sidecar. Lowering now plans compiler-private scalar storage in the enclosing callable's local environment for READ uses of immutable VALUE builtins 1–5 within executing blocks. The ordinary PARAM READ instruction runs before the outermost EXEC_BLOCK, using the already required call signature role; BIND stores the scalar and the nested block reads the captured lexical slot with LOCAL/SLOT_REF/READ. Descendant executing blocks reuse that lexical storage, while nested callable declarations use their own ordinal plans. No change to Binder, signature permissions, verifier policy, REF/ROW, borrowed carriers, or call gates. Existing direct ordinal code is unchanged. Configure/REF/ROW/aggregate captures are not enabled. Extra compiler-private scalar materialization is not a proven optimization; exact runtime resource/diagnostic behavior remains subject to independent acceptance. `Tests/emitter-scalar-capture.mjs` checks direct, single-level, nested and two-ordinal structural cases, deterministic bytes and lexical depths. New suite in runner. NOT RUN.

## CP09 — original multi-source tooling and explicit alias mode (IMPLEMENTED_UNVERIFIED)

Parent CP08 `776003deb9e11467c1a11b1b70baf865d8373e3e`. Read-only projections for multi-source symbols, signatures, grant requests and nested permission diagnostic locations now include original source IDs and UTF-8 spans rather than virtual assembly offsets. This is report generation, not a grant or validation change; single-source JSON contracts are unchanged. Explicit `--nt-mode` selects existing alias mode with or without registered root aliases; existing explicit `--alias` remains compatible. No XML/.nt disk grammar or new role is introduced. Formatter extends the existing reparse/rebind equivalence gate to ordinary empty object declarations only; complex AST/capture/selection formatting and multi-source rewrite remain open. `Tests/compiler-module-tooling.mjs` covers original metadata positions, deterministic reports, aliases and formatter behavior. NOT RUN.

## CP10 — compile-only application slices and resource instrumentation (IMPLEMENTED_UNVERIFIED)

Parent CP09 `f92e4a5257ef1f46c3b6a84dd89019684372fe1c`. `--measure` is opt-in compile-only JSON on stdout; input/link, assembly, integrated Binder, lower/relocate, emit and publish wall-time and allocation deltas, compiler work, source/token/IR counts, output size, platform/runtime and peak process working set (null if unavailable). Does not select optimizations or alter emitted bytes; Binder phase is aggregate, not claimed as separately measured parser/declaration times. No Runtime metrics. `Tests/compiler-exams-measurements.mjs` builds three #23 compile-only source slices (guess comparison, snake coordinate step and bot routing) as two-source modules in independent directories, compares complete bytes, records hashes/size, and compares three independent-process plain/optimized runs on the same input. All new evidence NOT RUN. No full #23 functionality, host I/O, timing, JSON/native bridge or runtime transcripts claimed.

### Remaining gates after CP10

- CP06 Owner round 1 is the verified inherited baseline only. CP07–CP10 require an exact fresh build and all ordinary regression suites, followed by repairs if needed and two final clean rounds. Local SDK absent; no fresh behavior or performance PASS.
- C1: no defensive acceptance change; ordinary Compiler gate for new SHA pending. C2: scalar VALUE READ nested-block capture now implemented in source; general captured object owner, source inner/external nominal convention, REF/ROW and Configure capture, chained ROW, mutation and general global/policy emission remain open. Exact owner handling requires correct ABI route/capture representation; no authority approximation or grant change. C3: declaration-only multi-source assembly and original metadata supported in source; multiple independent executable roots require explicit ordering/entry/repeat contract. XML and .nt disk field/version/whitelist schema and scoped alias application are unresolved. Provider catalog and transitive dependency checks inherited from CP06; no version-field fabrication. C4: new measurement/report path, ordinary empty-declaration formatting and compile-only application slices; full complex/multi-file formatter rewrite, warm in-process and stage-specific measurement, complete #23 application exams and corpus conformance remain open.
- Final disposition remains PARTIAL_SOURCE / IMPLEMENTED_UNVERIFIED until new exact candidate is actually built and tested; no independent acceptance, Runtime/.hardapp, merge or release.

## Historical feature inventory (C1–C4), superseded by CP14 and CP15

| Gate | Requirement | Status | Source / contract | Test / remaining evidence |
| --- | --- | --- | --- | --- |
| C1 | Source decoding, BOM, line endings, UTF-8/scalar spans | PRESENT | Compiler/Syntax/SourceText.cs; Lexer.cs | SRC/LEX historical; FrontendChecks |
| C1 | Unicode 15 NFC/Turkish spelling, whitespace, token categories, comments | PRESENT | Compiler/Syntax/Unicode15.cs; V60/SourceCategories.cs | LexerAdapter; v6-frontend |
| C1 | INT, DEC, BYTE, CHAR, TEXT, MACRO; literal ranges and syntax | PRESENT | Compiler/Syntax/Lexer.cs; Binding/V6StaticValues.cs; V6Arithmetic.cs | Lexer/Parser/Binder; emitter-s1 (value literals) |
| C1 | Packed grammar, precedence, four named role spellings, postfix non-name roles, SELF erratum | PRESENT | Compiler/Syntax/V60; Specifications/v6.0/grammar.ebnf | v6-frontend; ECTX-001; self-bind |
| C1 | Scope, shadowing, declaration identity, role collision, imports and alias metadata | PRESENT | Compiler/Declarations; Binding/V6StaticRoutes.cs | v6-declaration; DeclarationChecks; MetadataChecks |
| C1 | Diagnostics, exact producing stage, first/related span, atomic failure and resource bounds | PRESENT | V6Binder.cs; V6BindingWork.cs; SourceText.cs | v6-binder.mjs --ledger; BinderChecks; resource probes |
| C1 | Ordinary overloads, typed signatures, external/inner roles, callable priority and alias flow | PRESENT | V6StaticCalls.cs; V6SourceSignatures.cs; V6SignatureCompatibility.cs; V6CaptureFlow.cs | v6-binder-callable*.mjs; review/core/continuation/thinking-r2 |
| C1 | Permission/lifetime, storage identities, evaluated binding alternatives, capture/persistence and borrow checks | PRESENT; INDEPENDENT GATE OPEN | V6SemanticProgram.cs; V6CaptureFlow.cs; V6PermissionGate.cs | ordinary existing regressions; independent SEC006 acceptance not performed here |
| C1 | Integrated Binder -> explicit typed production IR, function/capture/symbol/type/permission/diagnostic contract | PARTIAL — CP02 typed IR + CFG | Compiler/Emission/AppIr.cs only root stack of values; V6SemanticProgram.cs | emitter-s1; new per-feature IR/bytecode tests needed |
| C2 | Scalar constants, explicit lists, parentheses, unary minus, NOT, + - * / =, expression drop, root Tut | PRESENT (S1) | AppIr.cs; AppEmitter.cs | Tests/emitter-s1.mjs; EMIT.APP |
| C2 | Flat ile vs explicit nested group, GROUP Result | IMPLEMENTED_UNVERIFIED (pure values only) | AppIr.cs; AppEmitter.cs; ABI 5 GROUP 0x11 | Tests/emitter-values.mjs; production execution blocked |
| C2 | Literal/aggregate selectors, multi-axis/chained/subscript, original coordinate spans | IMPLEMENTED_UNVERIFIED (pure values only) | AppIr.cs; AppEmitter.cs; V6SelectionCheck; ABI SELECT 0x12 and MARK_SPAN 0x1F | Tests/emitter-values.mjs; production execution blocked |
| C2 | NESNE/local slots, declaration initialization, alias/value Bind, source/host/global bindings | PARTIAL — CP02 lexical slots | ABI LOCAL/GLOBAL/SLOT_REF/NEW/BIND/HOST_REF; evaluated binding alternatives | new local/alias/global emit tests |
| C2 | Child declaration/init, lexical owner and access, Enter chain, exact child slots | PARTIAL — CP02 child initialization | ABI CHILD/NEW_CHILD/ENV_ENTER/ENV_EXIT | new child and lexical scope tests |
| C2 | Read/Configure/Transfer and source-bound SELF/SELF Bind; selected owner and payload | PARTIAL — CP02 value/reference read | ABI READ/SELF/SELECT; grant requests distinct from grants | new role placement and source map tests |
| C2 | ROW locator, Read/Configure, row replacement, destroy/clear, live revalidation | PARTIAL — CP02 single-family | ABI ROW_TARGET/REPLACE/DESTROY/CLEAR_ROW/READ_ROW | new typed stack and role/source map tests; Runtime enforcement separate |
| C2 | Ordinals, PARAM, PARAM_REF, PARAM_ROW, DESTINATION; typed VALUE/REF/ROW slots | PARTIAL — CP08 scalar VALUE READ block capture | ABI 8.1-8.3; V6ManifestParameter | new signature and ordinal lowering tests |
| C2 | Ordinary/external/inner/combined/grouped/indexed/bare/explicit and pipeline calls | PARTIAL — CP02/03 ordinary + import | ABI MAKE_ARG/MAKE_ROW_ARG/PREP_INNER/CALL_STATIC/CALL_IMPORT/CALL_REF/CALL_INNER | new call order, signature, argument and capture tests |
| C2 | Source callable bodies, typed FUNC/SIG/PARAM, lexical capture sites and parent | PARTIAL — CP02/08 lexical functions + scalar capture | ABI FUNC, NEW, NEW_CHILD; V6CallableSummary | new closure and function layout tests |
| C2 | Independent executing blocks, if, repeat, END/Result/Tut channels | IMPLEMENTED_UNVERIFIED — CP02 | ABI EXEC_BLOCK/BR_FALSE/JUMP/REPEAT_MARK/END/IS_INIT/HAS_CHILD | new CFG/stack/env verifier tests |
| C2 | All normatively allowed wire fields, .app root/function coverage and independent structural validation | PARTIAL | AppEmitter.cs; ABI 4-5, section inventory below | emitter-s1; independent format/verify tests needed |
| C3 | Approved XML manifest schema and explicit project/language mode | BLOCKED_SCHEMA | v6 6.3: historical Foundation Project.xml; FOUNDATION.md says schemas unspecified; issue #15 scope only | need canonical versioned schema or exact approved artifact; do not invent fields |
| C3 | .nt versioned whitelist aliases (including collision and no role aliases) | PARTIAL / BLOCKED_FILE_SCHEMA — explicit root alias mode CP09 | V6DeclarationInput.NtMode and V6ProjectAlias metadata; operators.json; v6 6.3 | existing alias metadata cases; no approved on-disk schema found in base |
| C3 | Multi-source collection, project-scope collisions, module order, per-file maps | PARTIAL — CP07 same-module declaration parts; multi-root semantics open | v6 3/6, ABI SOURCE/MAP; no project loader in Program.cs | two-file, medium, 100+ meaningful file project tests |
| C3 | NNBL library export, canonical provider/symbol, structural signature matching, version and dependency graph | PARTIAL — CP03 explicit exports/link | ABI 4/5/8; .nbl fixture; issue #15 | new compiler import/export/link tests; Runtime loader separate |
| C3 | Native NPM2 configured descriptor consumption, provider manifest validation | IMPLEMENTED_UNVERIFIED — CP03 metadata | ABI 7/8; demo.npm2 fixture | new compiler-side manifest validation; native execution separate |
| C3 | Offline deterministic clean build and failed-build output preservation | PARTIAL | Program.cs single-source temp+move; no project cache/loader | emitter-s1; two clean multi-file builds and exact SHA/size |
| C3 | Real applications: console number guessing; snake core; local API/bot source | PARTIAL — CP10 compile-only #23 slices | issue #23; dependencies and host contracts must be explicit | actual .ns projects, compiler outputs/hashes only; Runtime transcript PENDING_RUNTIME |
| C4 | Optimization: equivalence, source maps, metadata, effects, no check removal without proof | PARTIAL — CP05 guard elision + CP10 measurement, NOT RUN | v6 9; #28; existing Binder performance reports | before/after matched Release, build time/RSS/size, correctness, two clean final rounds |
| C4 | Production CLI compile, validate, format, diagnostics, symbols, signatures, grant-requests | PARTIAL — CP07/09/10 source/metadata/alias/metrics | Program.cs supports --version and compile <source.ns> -o ... --module; tooling.json | new CLI and project tests; no invented command semantics |
| C4 | Platform/scale, documentation, full mandatory corpus, exact artifacts, independent acceptance | TODO | issue #39; Tests/Golden; README; #23/#28 | Release + full affected tests + real projects + two clean deterministic rounds |

## ABI field inventory

| Section | Normative fields / checks | Current emitter status |
| --- | --- | --- |
| Header/directory | NAPP, ABI 1.1, 48 B, 13 aligned records, entry/module/flags/size | NAPP and NNBL with entry NONE in libraries, compiler-project |
| 1 STR | strict UTF-8; bytewise sorted unique; NUL restrictions on names | AppEmitter full string inventory including provider paths |
| 2 TYPE | built-in 1..8 and nominal 9 with owner/name; canonical tuple | AppEmitter built-ins and nominal types when representable |
| 3 CONST | NULL, integer, finite decimal, byte, char, text, child-first list; first-use interning | Scalar CONST, aggregate construction via CODE |
| 4 PARAM | type, requested/required roles, mode, reserved | AppEmitter typed parameters, compiler-composite |
| 5 SIG | explicit range, destination/receiver, Result, convention; structural interning | Structural keys and signature ranges, compiler-project |
| 6 FUNC | name/signature/code range/local count/max stack/flags/lexical parent/capture site | Root, blocks, lexical functions and library exports, compiler-composite |
| 7 CODE | 16 B instruction records; operands/index/stack/env/control-flow; existing opcodes only | AppLowering and IrVerifier, see CP14 scope |
| 8 SOURCE | one record per source display name and byte length | ModuleAssembly.Originals, compiler-multisource |
| 9 MAP | PC per instruction, source index, UTF-8 extent, scalar positions, operand origin MARK_SPAN | ModuleAssembly.Relocate, compiler-multisource |
| 10 IMPORT | configured provider kind/name/symbol/signature, unique sorted keys | CompilationProviders explicit link, compiler-plan |
| 11 EXPORT | only NNBL non-root/non-block bare function, sorted symbol | Rootless callable exports, compiler-project |
| 12 GLOBAL | name/type/initial CONST or NONE; canonical keys | Empty by design for current lexical input, no global provider contract |
| 13 POLICY_REQUEST | host root/path/request/nominal, sorted key; not grants | No inferred host policies, separate approval required |
| ABI 7/8 NPM2 | length/version, symbol/slot descriptors, type/role/mode/nominal, canonical keys | NativeCatalog explicit descriptors, compiler-project |
| ABI 5 verifier | record validation; operand ranges; stack V/L/Lrow/A; CFG join/env/capture checks; maxStack | IrVerifier typed CFG, independent acceptance still open |

## Corpus register — original IDs retained

Base contains 231 historical records, 231 migration records, 84 candidate vectors, 6 binary fixtures and the existing three-case ROOT overlay. Counts are records, not executed tests. Original format/verify/link tests target the loader/verifier/linker; compiler-side compatibility tests must be added without claiming the Runtime originals have passed. The three superseded historical dispositions are not silently counted as passes.

| Historical ID | Target stage | Producing stage | Existing disposition | Current verification | Original gate |
| --- | --- | --- | --- | --- | --- |
| SRC.UTF8-PRECEDENCE | source | source | retained | PENDING_COMPILER | NS-006-A |
| SRC.UTF8-BEFORE-TAG | source | source | retained | PENDING_COMPILER | NS-006-A |
| LEX.BYTE-SUFFIX | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.TURKISH-NFC | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.MACRO | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.NUL-SUPPLEMENTARY | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.EXPLICIT | token | token | superseded | PENDING_COMPILER | NS-006-A |
| LEX.BOM-SUBSCRIPT | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.BYTE-LONG | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.BYTE-THIRD | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.BYTE-SHORT | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.NUL | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.NUL-COMMENT | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.BOM-MACRO | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.BOM-CRLF | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.BOM-COMMENT | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.BAD-ESCAPE | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.CHAR-COMBINING | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.SEMICOLON | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.MACRO-NBSP | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.APOSTROPHE | token | token | superseded | PENDING_COMPILER | NS-006-A |
| LEX.MALFORMED-MACRO | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.DOT-ORDINAL | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.DECIMAL-SPANS | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.QUALIFIED-BOUNDARY | token | token | retained | PENDING_COMPILER | NS-006-A |
| LEX.DECODE-PRECEDENCE | token | source | retained | PENDING_COMPILER | NS-006-A |
| PAR.EMPTY | parser | parser | retained | PENDING_COMPILER | NS-007-parser |
| PAR.PRECEDENCE | parser | parser | retained | PENDING_COMPILER | NS-007-parser |
| PAR.ORDINAL | parser | parser | retained | PENDING_COMPILER | NS-007-parser |
| PAR.INDEX-NESTED | parser | parser | retained | PENDING_COMPILER | NS-007-parser |
| PAR.INDEX-UNICODE | parser | parser | retained | PENDING_COMPILER | NS-007-parser |
| PAR.ZERO-VS-OBJECT | parser | parser | retained | PENDING_COMPILER | NS-007-parser |
| PAR.PIPELINES | parser | parser | retained | PENDING_COMPILER | NS-007-parser |
| PAR.EMPTY-GROUP | parser | parser | retained | PENDING_COMPILER | NS-007-parser |
| PAR.PAREN | parser | parser | retained | PENDING_COMPILER | NS-007-parser |
| PAR.BRACKET | parser | parser | retained | PENDING_COMPILER | NS-007-parser |
| PAR.UNTERMINATED | parser | parser | retained | PENDING_COMPILER | NS-007-parser |
| PAR.OLD-BLOCK | token | token | superseded | PENDING_COMPILER | NS-006-A |
| PAR.OLD-BLOCK-BALANCED | parser | parser | migrated | PENDING_COMPILER | NS-007-parser |
| BIND.PARSE-BEFORE-TYPE | parser | parser | retained | PENDING_COMPILER | NS-007-parser |
| PAR.FIVE-SUFFIX-NO-COMMA | parser | parser | migrated | PENDING_COMPILER | NS-007-parser |
| PAR.QUALIFIED-BOUNDARY | parser | parser | retained | PENDING_COMPILER | NS-007-parser |
| BIND.LEGACY-NAMES | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.CHILD | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.CHILD-ALIAS | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.CHILD-ARG | binder | binder | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.SELF-CHILD | binder | binder | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.CHAIN | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.NO-ENTER | binder | permission | retained | PENDING_COMPILER | NS-007-binder |
| BIND.SECOND-ENTER | binder | permission | retained | PENDING_COMPILER | NS-007-binder |
| BIND.SELF-ESCAPE | binder | permission | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.READS | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.GROUP-LIST | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.GROUP-SLOTS | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.ARITY | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.TYPE | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.GROUP-AMBIG | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.GROUP-TRANSFER | binder | permission | retained | PENDING_COMPILER | NS-007-binder |
| BIND.DEST-TRANSFER | binder | permission | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.PANEL-CONFIGURE | binder | permission | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.ORDINAL | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.ROOT-SELF | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.NOT-CALLABLE | binder | binder | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.DUPLICATE | declaration | declaration | retained | PENDING_COMPILER | NS-007-binder |
| BIND.BUILTIN-REDECLARE | declaration | declaration | retained | PENDING_COMPILER | NS-007-binder |
| BIND.SIGNED-MIN-POSTFIX | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.INNER-10 | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.INNER-11 | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.INNER-DEST | binder | binder | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.INNER-ROWLESS | binder | binder | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.EXTERNAL | binder | binder | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.COMBINED | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.TYPED-BODY | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.TYPED-BODY-INT | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.READ-PARAM | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.SIBLINGS | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.SHADOW | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.ORDINARY | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.OPERAND-CALLABLE | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.DIV-ZERO | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.MIN-DIV | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.OVERFLOW | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.DEC-OVERFLOW | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.EMPTY | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.MIX | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.BAD-SUB | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.BAD-MUL | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.BAD-DIV | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.BAD-NEG | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.BAD-NOT | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.BAD-BRANCH | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.KOMUT-EQ | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.INDEX-ZERO | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.INDEX-NEGATIVE | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.INDEX-TYPE | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.EXAMPLE-TRANSFER | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.EXAMPLE-CONFIGURE | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.EXAMPLE-INNER-DEST | binder | binder | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.OPERATOR-SECOND-SPAN | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.NFC-DUP | declaration | declaration | retained | PENDING_COMPILER | NS-007-binder |
| BIND.UNSIGNED-OVERFLOW | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.BYTE-SIGNATURE | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.CHAR-SIGNATURE | binder | binder | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.BYTE-CONDITION | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.STRING-CONDITION | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.COMBINED-GRANT | binder | permission | retained | PENDING_COMPILER | NS-007-binder |
| BIND.TYPE-BEFORE-PERMISSION | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.INNER-CALL-GRANT | binder | permission | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.INNER-OWNER-GRANT | binder | permission | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.INNER-NO-DEST | binder | binder | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.MULTIWORD | binder | binder | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.QUALIFIED-OLD-ALIAS | declaration | declaration | retained | PENDING_COMPILER | NS-007-binder |
| BIND.INDEX-COMPUTED | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.TURKISH-KEYS | binder | binder | retained | PENDING_COMPILER | NS-007-binder |
| BIND.INNER-BORROW-BIND | binder | permission | retained | PENDING_COMPILER | NS-007-binder |
| BIND.READ-ARG | binder | binder | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.FIVE-SUFFIX | binder | binder | migrated | PENDING_COMPILER | NS-007-binder |
| BIND.MULTIWORD-AMBIG | binder | binder | migrated | PENDING_COMPILER | NS-007-binder |
| EMIT.APP | emit | emit | retained | PENDING_COMPILER | NS-009-emitter |
| WIRE.APP | format | format | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-loader |
| WIRE.NBL | format | format | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-loader |
| WIRE.MAJOR | format | format | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-loader |
| WIRE.MINOR | format | format | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-loader |
| WIRE.DIR | format | format | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-loader |
| WIRE.UTF8 | format | format | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-loader |
| WIRE.CONST | format | format | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-loader |
| WIRE.OPCODE | format | format | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-loader |
| WIRE.NBL-ENTRY | format | format | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-loader |
| WIRE.PARAM-MODE | format | format | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-loader |
| WIRE.PARAM-NOMINAL | format | format | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-loader |
| WIRE.SIG-DEST | format | format | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-loader |
| WIRE.TRUNCATE | format | format | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-loader |
| WIRE.UNDERFLOW | verify | verify | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-verifier |
| WIRE.CONST-INDEX | verify | verify | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-verifier |
| WIRE.ROW-STACK | verify | verify | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-verifier |
| WIRE.ORDINAL | verify | verify | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-verifier |
| WIRE.NBL-LINK | link | link | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-linker |
| WIRE.NPM-MAGIC | link | link | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-linker |
| WIRE.PROVIDER | link | link | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-linker |
| WIRE.UNTRUSTED | link | link | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-linker |
| WIRE.NPM-ROW-MODE | link | link | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-linker |
| NAT.DESCRIPTORS | link | link | retained | PENDING_COMPILER_COMPAT / PENDING_RUNTIME_ORIGINAL | NS-010-linker |
| RUN.ADD | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.SUB | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.MUL | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.DIV | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.DIV-DEC | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.BYTE-PROMOTION | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.SIGNED-MIN | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.STRING | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.EQ-STRICT | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.EQ-SHAPE | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.NOT | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.GROUP-SINGLE | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.GROUP-LIST | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.GROUP-NESTED | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.GROUP-EXPLICIT | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.GROUP-CONCAT | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.LIST-CONCAT | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.EMPTY-LIST | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.EMPTY-RESULT | runtime | runtime | migrated | PENDING_RUNTIME | NS-011-execution |
| RUN.EXPLICIT | runtime | runtime | migrated | PENDING_RUNTIME | NS-011-execution |
| RUN.DYNAMIC-INDEX | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.DYNAMIC-ZERO | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.DYNAMIC-NULL | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.PARAM-RESULT | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.GROUP-SUM | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.NULL-SHAPE | runtime | runtime | migrated | PENDING_RUNTIME | NS-011-execution |
| RUN.ROOT | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.BLOCK-READ | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.BLOCK-READ-SAME | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.BRANCH | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.REBIND | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.DESTROY | runtime | runtime | migrated | PENDING_RUNTIME | NS-011-execution |
| RUN.CLEAR-ROW | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.SHAPE-PAYLOAD | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.CHILD-ALIAS-ENTER | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.CHILD-ALIAS-DENIED | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| WIRE.APP-EXEC | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| WIRE.NBL-CALL | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.SIG3 | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.SIG3-TYPE | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.ORDINARY-SELF | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.IMPORT-CALL | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.ROW | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.ROW-GRANT | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.ROW-STALE | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.ROW-REBOUND | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.ROW-RHS | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.STATIC-DESTROY | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.STATIC-REBIND | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.STATIC-ALIAS | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.STATIC-NO-CALL | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.LIST-DUPLICATES | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.CHAR-EQUALITY | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.SEQUENCE-ORDER | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.ROOT-CONTINUES | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.ALIAS-ROW | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.ALIAS-ROW-DENIED | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.CLOSURE-LEXICAL | runtime | runtime | migrated | PENDING_RUNTIME | NS-011-execution |
| RUN.INNER-SELF | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.GROUP-CHAIN | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.DESTROY-ALIAS | runtime | runtime | migrated | PENDING_RUNTIME | NS-011-execution |
| RUN.ALIAS-CONFIGURE | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.NT-EXPLICIT-ALIAS | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.EQ-NESTING-UNEQUAL | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.GROUP-EMPTY-LIST | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.READ-ARITHMETIC | runtime | runtime | migrated | PENDING_RUNTIME | NS-011-execution |
| RUN.CHILD-SCOPED-IDENTITY | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.INDEX-COMPUTED | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.INDEX-MULTI | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.INDEX-THREE | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.INDEX-NESTED | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| RUN.ROW-CLEAR-THEN-SELECT | runtime | runtime | retained | PENDING_RUNTIME | NS-011-execution |
| NAT.ROW | native | native | retained | PENDING_RUNTIME | NS-010-native-hook |
| NAT.TOKEN-EXPIRED | native | native | retained | PENDING_RUNTIME | NS-010-native-hook |
| NAT.TOKEN-THREAD | native | native | retained | PENDING_RUNTIME | NS-010-native-hook |
| LIFE.BORROW-READ-CEILING | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |
| LIFE.BORROW-REBORROW | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |
| LIFE.BORROW-AGGREGATE | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |
| LIFE.BORROW-CLOSURE | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |
| LIFE.BORROW-TUT | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |
| LIFE.TUT-ATTENUATE | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |
| LIFE.ARG | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |
| LIFE.RESULT | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |
| LIFE.ROW | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |
| LIFE.JOURNAL | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |
| LIFE.OOM | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |
| LIFE.CYCLE | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |
| LIFE.DYNAMIC-TUT | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |
| LIFE.REPEAT | lifecycle | runtime | retained | PENDING_RUNTIME | NS-008-ownership/NS-010-integration |

| v6 candidate ID | Target stage | Producing stage | Current verification |
| --- | --- | --- | --- |
| OP.READ.postfixJoined | binder | binder | PENDING_COMPILER |
| OP.READ.postfixSeparated | binder | binder | PENDING_COMPILER |
| OP.READ.prefixJoined | binder | binder | PENDING_COMPILER |
| OP.READ.prefixSeparated | binder | binder | PENDING_COMPILER |
| OP.TRANSFER.postfixJoined | binder | binder | PENDING_COMPILER |
| OP.TRANSFER.postfixSeparated | binder | binder | PENDING_COMPILER |
| OP.TRANSFER.prefixJoined | binder | binder | PENDING_COMPILER |
| OP.TRANSFER.prefixSeparated | binder | binder | PENDING_COMPILER |
| OP.CONFIGURE.postfixJoined | binder | binder | PENDING_COMPILER |
| OP.CONFIGURE.postfixSeparated | binder | binder | PENDING_COMPILER |
| OP.CONFIGURE.prefixJoined | binder | binder | PENDING_COMPILER |
| OP.CONFIGURE.prefixSeparated | binder | binder | PENDING_COMPILER |
| OP.INNER.postfixJoined | binder | binder | PENDING_COMPILER |
| OP.INNER.postfixSeparated | binder | binder | PENDING_COMPILER |
| OP.INNER.prefixJoined | binder | binder | PENDING_COMPILER |
| OP.INNER.prefixSeparated | binder | binder | PENDING_COMPILER |
| OP.ENTER.postfixJoined | binder | binder | PENDING_COMPILER |
| OP.ENTER.postfixSeparated | binder | binder | PENDING_COMPILER |
| OP.ENTER.prefixJoined | binder | binder | PENDING_COMPILER |
| OP.ENTER.prefixSeparated | binder | binder | PENDING_COMPILER |
| OP.EXPLICIT.postfixJoined | binder | binder | PENDING_COMPILER |
| OP.EXPLICIT.postfixSeparated | binder | binder | PENDING_COMPILER |
| OP.EXPLICIT.prefixJoined | binder | binder | PENDING_COMPILER |
| OP.EXPLICIT.prefixSeparated | binder | binder | PENDING_COMPILER |
| DECL.POSTFIX.ORDER-A | declaration | declaration | PENDING_COMPILER |
| DECL.POSTFIX.ORDER-B | declaration | declaration | PENDING_COMPILER |
| DECL.PREFIX | declaration | declaration | PENDING_COMPILER |
| DECL.POSTFIX.READ | declaration | declaration | PENDING_COMPILER |
| DECL.NFC | declaration | declaration | PENDING_COMPILER |
| DECL.TURKISH | declaration | declaration | PENDING_COMPILER |
| DECL.ORDINARY | binder | binder | PENDING_COMPILER |
| DECL.CHILD | declaration | declaration | PENDING_COMPILER |
| DECL.SIBLINGS | declaration | declaration | PENDING_COMPILER |
| DECL.SHADOW | declaration | declaration | PENDING_COMPILER |
| DECL.IMPORT | declaration | declaration | PENDING_COMPILER |
| DECL.ALIAS | declaration | declaration | PENDING_COMPILER |
| DECL.SEPARATED | declaration | declaration | PENDING_COMPILER |
| DECL.DISTINCT-OWNER | declaration | declaration | PENDING_COMPILER |
| RESOLVE.AMBIG | binder | binder | PENDING_COMPILER |
| RESOLVE.DENIED | permission | permission | PENDING_COMPILER |
| LEX.CHAR | token | token | PENDING_COMPILER |
| LEX.BYTE | token | token | PENDING_COMPILER |
| LEX.TEXT | token | token | PENDING_COMPILER |
| LEX.OLD-APOSTROPHE | token | token | PENDING_COMPILER |
| LEX.RIGHT-APOSTROPHE | token | token | PENDING_COMPILER |
| CALL.FIRST | binder | binder | PENDING_COMPILER |
| CALL.LATER | binder | binder | PENDING_COMPILER |
| CALL.MISSING-VERB | parser | parser | PENDING_COMPILER |
| CALL.MISSING-COMMA | parser | parser | PENDING_COMPILER |
| CALL.RAW-SUM | parser | parser | PENDING_COMPILER |
| CALL.PAREN-SUM | binder | binder | PENDING_COMPILER |
| SELECT.postfixJoined | binder | binder | PENDING_COMPILER |
| SELECT.postfixSeparated | binder | binder | PENDING_COMPILER |
| SELECT.prefixJoined | binder | binder | PENDING_COMPILER |
| SELECT.prefixSeparated | binder | binder | PENDING_COMPILER |
| SELECT.NESTED | parser | parser | PENDING_COMPILER |
| ORD.PREFIX | binder | binder | PENDING_COMPILER |
| ORD.TRANSFER-NOT-VALUE | parser | parser | PENDING_COMPILER |
| CALL.LITERAL-POSTFIX | binder | binder | PENDING_COMPILER |
| CALL.LITERAL-PREFIX | parser | parser | PENDING_COMPILER |
| CALL.ROLE-NOT-A-VERB | parser | parser | PENDING_COMPILER |
| SELECT.SCOPED.ASCII.postfixJoined | binder | binder | PENDING_COMPILER |
| SELECT.SCOPED.UNICODE.postfixJoined | binder | binder | PENDING_COMPILER |
| SELECT.SCOPED.ASCII.postfixSeparated | binder | binder | PENDING_COMPILER |
| SELECT.SCOPED.UNICODE.postfixSeparated | binder | binder | PENDING_COMPILER |
| SELECT.SCOPED.ASCII.prefixJoined | binder | binder | PENDING_COMPILER |
| SELECT.SCOPED.UNICODE.prefixJoined | binder | binder | PENDING_COMPILER |
| SELECT.SCOPED.ASCII.prefixSeparated | binder | binder | PENDING_COMPILER |
| SELECT.SCOPED.UNICODE.prefixSeparated | binder | binder | PENDING_COMPILER |
| SELECT.SCOPED.PATH-PREFIX | binder | binder | PENDING_COMPILER |
| SELECT.SCOPED.TWO-ENTER | binder | binder | PENDING_COMPILER |
| SELECT.PATH-CEILING-DENIED | permission | permission | PENDING_COMPILER |
| SELECT.SCOPED.TUT.PRE | binder | binder | PENDING_COMPILER |
| SELECT.SCOPED.TUT.POST | binder | binder | PENDING_COMPILER |
| SELECT.SCOPED.ARG.PRE | binder | binder | PENDING_COMPILER |
| SELECT.SCOPED.ARG.POST | binder | binder | PENDING_COMPILER |
| CALL.WITH-COMMA | binder | binder | PENDING_COMPILER |
| CALL.NONNAME-SEPARATED-POSTFIX | parser | parser | PENDING_COMPILER |
| LEX.EMPTY-CHAR | token | token | PENDING_COMPILER |
| SELECT.SCOPED.MISSING-BASE | parser | parser | PENDING_COMPILER |
| SELECT.SCOPED.MISSING-COORDINATE | parser | parser | PENDING_COMPILER |
| DECL.NT-ILE-ALIAS | declaration | declaration | PENDING_COMPILER |
| DECL.SAME-KEY-DUPLICATE | declaration | declaration | PENDING_COMPILER |
| CALL.CALLABLE-GRANT-DENIED | permission | permission | PENDING_COMPILER |

| Fixture | Path under Tests/Golden | Bytes | Frozen SHA-256 | Current verification |
| --- | --- | --- | --- | --- |
| app | fixtures/demo.app | 744 | 490a7245b71c9f191b09608819f94cda069e22e08d281aaf366275aa05e8a4ce | NOT RUN (integrity pending) |
| nbl | fixtures/demo.nbl | 632 | 1ed30386e82d6de6456cd48f0436f4537677e8965cb5e184a73e024b81ddbf8b | NOT RUN (integrity pending) |
| param | fixtures/param.bin | 144 | 7123e1f423731bc4234198a29432b22b5f2742a0edd60295b89b5ef2accd8c94 | NOT RUN (integrity pending) |
| sig | fixtures/sig.bin | 96 | 1be2f3bf9fef3623d58b9336324e5a64918180cc6e6a2ba59db63c7b38eee00b | NOT RUN (integrity pending) |
| npm | fixtures/demo.npm2 | 278 | 58226099521a8518eb8407002cef3d00bf7eef21caf82430de43dec56f164059 | NOT RUN (integrity pending) |
| row-code | fixtures/row-code.bin | 80 | 9e73d4a825c969e21fee353fe7c63921339f5973a7716c96ac2a604484b240bf | NOT RUN (integrity pending) |

Overlay authority: [ROOT resolution](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7456449901), `Tests/Golden/v6.0/binder-resolution.json`: BIND.SELF-CHILD/SELF-CHILD, BIND.SELF-ESCAPE/SELF-ESCAPE, BIND.GROUP-AMBIG/MANIFEST-AMBIG; all current runs PENDING.

## Resume and test procedure

From repository root, on the authorized production branch, verify exact HEAD and read this ledger first. Do not wait for an intermediate assignment. A build failure reopens the affected checkpoint. Run all available prior production regressions after ordinary fixes; never run an old DLL as current evidence.

```sh
git rev-parse HEAD
dotnet build Compiler/Nopen.Compiler.csproj -c Release --disable-build-servers -m:1
dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -m:1
bash Tests/smoke-compiler.sh
node scripts/generate_v6_grammar.mjs --check
node Tests/Golden/run.mjs check
node Tests/Golden/v6-frontend.mjs --self-bind
node Tests/Golden/v6-declaration.mjs
node Tests/Golden/v6-binder.mjs --ledger
node Tests/Golden/v6-binder-review.mjs
node Tests/Golden/v6-binder-review.mjs --core
node Tests/Golden/v6-binder-review.mjs --continuation
node Tests/Golden/v6-binder-review.mjs --thinking-r2
node Tests/Golden/v6-binder-komut-eq.mjs
node Tests/Golden/v6-binder-callable.mjs
node Tests/Golden/v6-binder-callable-priority.mjs
node Tests/Golden/v6-binder-consumer.mjs
node Tests/Golden/v6-binder-ordinary-arithmetic.mjs
node Tests/emitter-s1.mjs
node Tests/emitter-values.mjs
```

Run the existing owner-approved ordinary Binder probes and measurement adapter (`--binder-probes`, `--binder-core-measurements`) with the rebuilt Release DLL. Independent SEC006 defensive acceptance remains an external gate; this worker does not recreate its unavailable artifact. Before final acceptance, add the required IR/format/link/CLI/project/scale cases, collect actual exit codes, hashes and sizes, compare with historical fixture hashes, and execute two clean complete rounds. Current status: **PARTIAL / BLOCKED_TEST_ENV; no technical acceptance**.

## CP11 — deterministic explicit provider plan

Parent a10117628b0e261639e73a97c2bb309b1b5c8a39. ModuleAssembly now consumes the entry snapshot already read by the driver. The existing explicit provider DAG uses a ready set ordered by kind and ordinal name. The measurement report includes the provider order, dependency counts, original source names and lengths, capture sites and link counts. No manifest discovery or executable root ordering is implied.
Release SDK 10.0.100 clean diagnostics. Tests/compiler-plan.mjs produced 1744 identical bytes across three provider orders (SHA256 c98e28c1e849a27d79476ffb82be6b314f9124d4055b070dc914a5dfd6b8a84c). Tests/compiler-multisource.mjs passed original SOURCE/MAP checks. Full rounds tracked separately.

## CP12 — ordinary lexical VALUE and control flow

Parent CP11. A nested executing block reading a Liste VALUE previously failed at Parameter with E_EMIT_UNSUPPORTED. AppLowering uses the existing immutable VALUE snapshot path for explicit list and result tags, retaining the original tag without GROUP conversion. Only a non-borrowed Read under the declared VALUE role qualifies. Consecutive conditional statements now lower iteratively with one continuation and distinct branch spans. No changes to authority checks or borrowed carriers.
Release build 0 warnings/errors. compiler-composite passed nested list capture, a three-branch join and qualified object selection inside a block, each compiled twice. emitter-scalar-capture and emitter-lowering passed. CP11 compiler-project and compiler-exams-measurements also passed. Runtime HOLD.

## CP13 — entry formatting in context

Parent ef2c87a. SourceFormatter rebinds the module and compares operation order, selections, callable routes, existing obligation checks and verified typed instruction streams including captures, signatures and imports. Edits remain conservative for borrowed forms, overlapping edits and unsupported emission. The read-only UTF-8 view avoids re-encoding declaration parts. The format command prints only the entry and preserves original BOM, literal content and CRLF. Example: nopen format main.ns --part definitions.ns. No source file is written.
Release SDK 10.0.100, no warnings/errors. compiler-format-complex passed three byte-identical CODE and idempotence comparisons plus a contextual entry check. compiler-multisource passed with original three-source package SHA256 bb540f7ecea297ee4b5343b88fbd540e67d3ee4d955fa3e869bf883d5b1471a7.

## CP14 — compile-only applications and current scope

Parent e662d2a. Tests/compiler-rounds.mjs passed three two-file builds twice each, including three CALL_REF sites per program, indexed data, conditional branches and Tut. Raw measurements, output identities and sizes are emitted as JSON. The full runner adds compiler-plan, compiler-composite, compiler-format-complex and compiler-rounds with all prior oracles intact.

### Superseding S1 inventory

| Historical boundary | Current producer | Current evidence or limit |
|---|---|---|
| S1 pure expressions | AppLowering.Value and Selection | emitter-values-successor and emitter-lowering cover GROUP, SELECT, MARK_SPAN, object reads and lists |
| S1 rejected binds, functions and branches | Statement, Function, Declaration, Call | compiler-composite, emitter-scalar-capture and compiler-rounds cover local values, children, closure sites, branches and VALUE snapshots |
| S1 single file | ModuleAssembly, ModuleTooling | compiler-multisource, compiler-module-tooling and compiler-format-complex cover original maps and entry formatting |
| S1 single root output | CompilationProviders, PackageCatalog, AppEmitter | compiler-project, compiler-plan and compiler-scale cover explicit rootless exports, native descriptors and .app links |
| CP10 unmeasured on delivery | CompileMeasurements | compiler-exams-measurements and compiler-rounds exercise measured vs plain byte equality |

This table supersedes the CP00 environment and historical S1 TODOs only within those suites. Unsupported cases remain explicit, including owner-sensitive initialization, captured owner identity, chained ROW, exact-owner inner signatures without nominal ABI identity, borrowed carriers and non-callable NNBL initialization. No authority policy work. Independent SEC006 and target acceptance remain open.

### Decisions required before disk support

1. XML. Choose a versioned namespace with explicit module ID, one entry, ordered declaration parts, exports and named provider paths, or supply the legacy Foundation schema and fixtures. Specify relative path base, duplicate canonical names, provider versions, ordering and unknown field behavior. Preserve existing explicit CLI builds byte-for-byte.
2. .nt. Choose a versioned per-project alias document or a manifest section, with file encoding, scope inheritance, collision and CLI precedence specified. Existing terminal whitelist, NFC/Turkish rules and role exclusions must remain unchanged.
3. Multiple executable roots. Choose separate .app products per entry or specify a dispatcher with explicit order, frame ownership, repeat boundaries, shared state and Tut aggregation. ABI 1.1 has one entry. No implicit concatenation of executable loops.

## CP15 — measured production stages

Parent 3520e874ad8453a00b80d4a70552176be1fd375d. The production compile path reuses its successfully bound token stream. Optional bindingStages split integrated-binder into lex, parse, declarations, static binding, semantic program and permission. The six timings and allocation deltas are nested in the existing total. Never add them twice. Parser includes work initialization. Process peak RSS is cumulative, including warmup. No permission rules or verification order changed.
Release build succeeded. Run dotnet run -c Release --project Tests/CompilerWarm -- Compiler/bin/Release/net10.0/Nopen.Compiler.dll after building the compiler. Three unmeasured warmups followed by five interleaved rounds produced 15 matching byte comparisons with all six phases recorded. Separate cold-process runs remain in compiler-rounds. CP14 preliminary regression interrupted for this change and excluded. Use the two fresh exact-HEAD runner summaries for qualification. See the revised section inventory and CP14 decisions above. Acceptance remains partial.

## CP16 — Owner-approved project v1 serialization and build integration (IMPLEMENTED_UNVERIFIED)

Parent `8c9c3609bb78c394c7bb9d8a3631b0a1b5b9f0c0`. [ROOT order](https://github.com/nopenstudio/NopenScript/issues/39#issuecomment-7819706222) approves project XML v1, independent optional UTF-8 .nt, separate .app per executable entry. CP14 pending decisions 1–3 are superseded; no modification to frozen language or ABI.

- [PROJECT-V1.md](PROJECT-V1.md) specifies the chosen XML elements, path base, identities, alias file syntax, target dependency order, CLI, diagnostics and output preservation limits.
- ProjectDocument loads strict explicit XML/.nt v1, validates canonical names, duplicate keys, paths, explicit provider inventory and internal library product DAG, selects named target closure. No implicit discovery. Project-wide aliases reuse the existing terminal whitelist, role exclusions, declaration collision gate and Binder; duplicates between file and CLI reject.
- Program plan/build routes selected targets through the existing integrated Compiler. Named providers must match validated ABI metadata; internal dependencies stage before consumers. Each .app is independently emitted with one entry. All selected products stage before normal source failure can replace existing output. Individual publication moves are atomic, not an OS-level cross-file transaction. Product output SHA-256/size and optional measurement reports.
- Tests/compiler-project-v1.mjs exercises ordering, selected closure, separate app roots, actual generated libraries and frozen native descriptor, explicit CLI byte equivalence, duplicate/invalid records, and later failure output preservation. Added to qualification runner.
- Current local environment: dotnet --info exit 127; dotnet install URL DNS unavailable. No new build or SDK test executed. CP15's two clean rounds are historical, not evidence for CP16. New behavior NOT RUN.

## CP17 — checked-in project examples and relocation equivalence (IMPLEMENTED_UNVERIFIED)

Parent `8fab5dfd4c16988bc65670f2f28d324d86ef7449`. Added three actual XML v1 projects under Examples/NS-COMPILER-FULL-001/project-v1: a one-target alias sample, the existing nine-module inventory chain plus application, and two separate executable roots sharing one explicit declaration part and one library. The latter pair has distinct repeat/Tut instruction streams. Tests/compiler-project-v1-examples.mjs builds the three projects in separate copied directory trees, checks per-product full byte/hash identity and measurement lengths, and checks selection closure. It is wired into the unchanged ordinary qualification sequence. Local Node syntax check exit 0 on exact test blob `85f7eb3ef50bffba37a4e786709c30b2813f83f4`; no behavioral test or package produced, because the SDK is unavailable. Existing 109-product workload remains in the runner. No Runtime execution.

## CP18 — conservative canonical-role formatter extension and project path consistency (IMPLEMENTED_UNVERIFIED)

Parent `16a512946720ed2fd38d3606eaeb84f833a3e5c1`. The opt-in explicit-source formatter option --canonical-roles additionally proposes adjacent parameter READ/CONFIGURE spellings and simple named-selector role spacing. It retains the original ordinal, literal text, comments/BOM/CRLF and existing reparse/rebind and typed-code equivalence requirements; default formatter behavior and old test oracles unchanged. No borrowed, owner-sensitive or ambiguous rewrite accepted. Project validation also rejects a product file path that would need to be the directory of another input/output before building. New compiler-format-roles suite tests exact expected formatting, code equality, idempotence and CLI option scope; the project-v1 suite adds a path conflict case. Local Node syntax check exit 0 on exact formatter test blob `393f719297b1ecf17a958a49f94b8cb5cc28c945`; C# behavior NOT RUN.

### Current scope and handoff

CP16–CP18 source implements the three approved architecture decisions. Project XML v1 and separate .nt v1 no longer have an outstanding design decision. Implementation is not yet validated on this candidate. Full remaining language production is not complete: exact captured object owner and child creator carrier (ABI requires the original exact path, not an authority-changing alias), source inner/external nominal receiver and convention selection, general REF/ROW/Configure captures and chained ROW evaluation, mutation/global/host-policy source production, and full #23 application and corpus conformance remain limited. Do not invent nominal identities, root dispatchers, package version fields or grants to pass these gates. Existing CP15 ordinary verified cases remain inherited historical evidence; independent SEC006, ABI/target acceptance and CI remain separate.

Local SDK is absent; no new Release build, project product, behavior test or performance result and no new two clean rounds. Run the updated Tests/compiler-full-termux.sh against exact delivery HEAD, two rounds after ordinary fixes. No Runtime, ABI, frozen fixtures/oracles, merge or release. PARTIAL_SOURCE / IMPLEMENTED_UNVERIFIED.

## CP19 — source delivery audit (no new executable code)

Parent CP18 `1daa1d7a42b70053b0d20612ae0d0191010efb73`. Exact file-content checks in the available local environment, Node v22.16.0:

```text
inventory.xml f7d1575187f280d2153cd134f7ee7af7f755a502 nopen-project 10 XML_PARSE_EXIT=0
inventory.nt ba743b3777570abc3c8986d8ae3f6e3d7a0d537b nopen-nt 2 XML_PARSE_EXIT=0
small.xml 26a0bb49927d12b48c7ab855a7ef14ff111db1b9 nopen-project 1 XML_PARSE_EXIT=0
multi.xml f3d4f76320eb71529f2604b395442ce96d0616b7 nopen-project 3 XML_PARSE_EXIT=0
node --check compiler-project-v1.mjs EXIT=0 SHA=f76dbbe457a35638144a2297e53d5672f79875b9
node --check compiler-project-v1-examples.mjs EXIT=0 SHA=85f7eb3ef50bffba37a4e786709c30b2813f83f4
node --check compiler-format-roles.mjs EXIT=0 SHA=393f719297b1ecf17a958a49f94b8cb5cc28c945
dotnet --info: command not found
SDK_EXIT=127
```

The XML check was Python ElementTree parsing of local copies with exact matching Git blob hashes; it did not execute ProjectDocument. The Node checks are syntax only. New suites' behavioral execution, clean builds, actual output hashes, peak RSS and both complete rounds remain NOT_RUN. The SDK download endpoint was not resolvable (curl exit 6). CP15 evidence does not qualify this source delta.

| Current gate | Implementation / evidence |
|---|---|
| C3 XML v1 schema | Owner approved; documented and implemented CP16; SDK tests pending |
| C3 separate .nt v1 | Owner approved; project-wide explicit alias metadata, duplicate/collision handling; SDK tests pending |
| C3 multiple roots | Owner approved separate .app; explicit product DAG and staged outputs; SDK tests pending |
| C3 library/native links | Existing CP15 verified explicit CLI; CP16 project identity and dependency plan source changes unverified |
| C3 examples | CP17 small/medium/multi-target files, exact XML well-formedness checked; per-product output checks pending |
| C4 tooling | CP18 opt-in role formatting, existing default retained; SDK tests pending |
| C1/C2 ordinary remaining | See CP18: exact owner carrier, source nominal/convention metadata, borrowed REF/ROW and Configure capture, chained ROW, general mutation/global/host-policy output |
| Final acceptance | PARTIAL_SOURCE; new exact build and two clean comprehensive rounds, independent ABI/defensive acceptance and corpus conformance remain open |

The named provider descriptors identify callable signatures, not a new arbitrary host-object or policy declaration format. The current project v1 schema does not invent such authority metadata. ABI's original exact-path/creator requirement and capture semantics must remain intact when solving the remaining lowering cases. No new merge/release or Runtime work.

Verification from an SDK-enabled checkout of the delivered exact HEAD: `bash Tests/compiler-full-termux.sh --expected-head "$(git rev-parse HEAD)" --rounds 2`. Read each suite log and summary; command exits alone do not substitute for conformance.

## CP20 — exact owner ROW selector-chain lowering (IMPLEMENTED_UNVERIFIED)

Parent `e31088903bedf2e0ad94d46ddcfa4ea27b6b6a52`. Authority #39 / ROOT [Warm PASS](https://github.com/nopenstudio/NopenScript/issues/39#issuecomment-7832382555): CP19 focused Release and Warm validation PASS (10/10 families, WARM_EXIT=0; 3 x 5 measured deterministic comparisons); no full regression. This is Owner historical proof for CP19 only.

- Previous ROW lowering accepts one selector family only. A chained `Panel_2__1_yı` has a semantic V6Coordinates linked prefix but the previous algorithm rejects its non-flat graph; trying consecutive SELECT snapshots would discard its original owner Ref.
- Added `RowSelection` that follows the integrated Binder's exact direct Selection.BaseId chain to its initial source Ref, checks the same original owner ScopeId/SymbolId/EntityId/path and every axis operation ID, and evaluates axes left-to-right once. It emits **one** `ROW_TARGET X=full-dimension-count`, retains per-axis `MARK_SPAN` and the final role marker/ROW argument. It refuses intermediate reference/command/unknown branches, role-bearing intermediate selections, unsupported owner-carrier chains, group wrappers, excessive chain length and mismatched original routes. These remain precisely `E_EMIT_UNSUPPORTED`; there is no guessed authority, slot rebinding, new ABI instruction or new permission inference.
- The existing qualified traversal from SelectionBase is reused for the initial owner, retaining each CHILD/Enter gate; no repeated canonical lookup. Existing unchained ROW emission is unchanged. `Tests/emitter-row-chain.mjs` constructs a strict byte-valid NPM2 descriptor with one INT ROW Configure|Row slot, checks one- vs multi-axis chains, 2D/3D code, qualified CHILD/Enter traversal, typed argument roles, original MAP cardinality, two exact-byte builds and failure output preservation. Its actual compiler execution is pending. The focused suite is registered once in the existing full runner, which is reserved for final rounds.
- REF and borrowed Configure cases were inspected; direct PARAM_REF already emits the ABI borrowed identity and direct PARAM snapshot reads preserve role bits. No unsafe generalized capture. Exact captured owner, borrowed REF/ROW/Configure lexical escape, nested owner semantics and full application/corpus acceptance remain open.

**Qualification:** local SDK unavailable, no new C# build, no actual ROW native descriptor build, no behavioral test, no final comprehensive rounds. SOURCE_ONLY / NOT_RUN. Owner's CP19 10/10 and Warm PASS do not qualify this commit. Runtime HOLD; no merge/release.

## CP21 — REF identity vs READ snapshot and Configure operand regression (IMPLEMENTED_UNVERIFIED)

Parent `2324e414e383019735589032ba694ff60369f24b`. The source Binder's FitsReference previously accepted a READ node whose original Route happened to name a Command, even though READ produces a payload snapshot and not a live Ref carrier. A REF slot must never obtain identity or borrowing rights from the remembered static route of a snapshot. Require an actual non-READ candidate before structural nominal/Command matching; add the same fail-closed guard before emitter REF argument production. Configure-role REF and Transfer-role REF remain distinct live identities; VALUE Configure still lowers through ABI PARAM with role 8 and MAKE_ARG role 8.
`Tests/emitter-argument-roles.mjs` creates two minimal byte-validated NPM2 metadata exports for Command REF Configure and Transfer; checks that REF calls emit distinct 8/4 MAKE_ARG role masks, an ordinary VALUE Configure emits PARAM 1,8, two READ-to-REF mismatches are rejected, and prior outputs are preserved. No native implementation is invoked. No frozen oracle, permission mask or Runtime changes. Test NOT RUN without SDK; ordinary source and targeted regression require Owner execution, not a fabricated PASS. Independent defensive/ABI acceptance remains open.

## CP22 — isolated targeted production qualification runner (SOURCE_ONLY)

Parent `6be29478fd3560a53cdf90cd1a701f095ac312ce`. New `Tests/compiler-lowering-targeted.sh` is a one-round, exact HEAD, clean-tree guarded ordinary qualification path for the CP20/21 lowering deltas. It builds the Compiler and V6 frontend Release projects then tests: chained ROW, REF/Configure argument roles, existing emitter-lowering, typed IR, scalar capture, ordinary composite, project v1, callable Binder, Binder core review and thinking-r2 review. Each command emits an individual raw log, exit/status/time and environment summary. On any build failure it marks production suites BLOCKED and never executes stale DLLs. It intentionally does NOT launch Runtime, independent SEC006/ABI acceptance or full corpus. This is a new test tool, **not a run**; SDK absent in this session. Local output size and hash for CP20/21 packages are unknown; no behavioral PASS is claimed.

To qualify the exact branch after review and once SDK is available:
```bash
bash Tests/compiler-lowering-targeted.sh --expected-head "$(git rev-parse HEAD)"
```
The standalone comprehensive two-clean-round runner is retained unchanged in scope except for registering the CP20/21 cases. Final `REVIEW_READY` must await separately requested full rounds and independent acceptance. ROOT [CP19 focused PASS](https://github.com/nopenstudio/NopenScript/issues/39#issuecomment-7832382555) remains historical proof on `e31088903bedf2e0ad94d46ddcfa4ea27b6b6a52`, not on the later candidate. Exact creator owner and borrowed REF/ROW/Configure capture remain blocked on real ABI representation; they have not been synthesized. No merge/release, Runtime HOLD.

## CP23–CP24 — historical Owner evidence (no retroactive qualification)

CP23 `903ec93e7e896919164d13ee0dc6e65d23354b78`: test-only PARAM -> TYPE index correction; ROOT [Owner targeted results](https://github.com/nopenstudio/NopenScript/issues/39#issuecomment-7853614664): Release builds 2/2 EXIT_0, 9/10 targeted suites EXIT_0, qualified ROW E_EMIT_UNSUPPORTED. CP24 `5dc3fc5cfddb1f73c3755f7e4f6cef17faec0c2c`: carries the outer scoped Enter prefix to SelectionBase; ROOT [CP24 log](https://github.com/nopenstudio/NopenScript/issues/39#issuecomment-7853945264) confirms the same qualified failure and unchanged first three output hashes. No new CP24 full-suite PASS claim.

## CP25 — opaque same-owner ROW projection (IMPLEMENTED_UNVERIFIED)

ROOT [extended production authority](https://github.com/nopenstudio/NopenScript/issues/39#issuecomment-7853982693). Parent `5dc3fc5cfddb1f73c3755f7e4f6cef17faec0c2c`. Source-derived cause: V6StaticBinder program restores its local flow (lines 508,516); declaration effects propagate through V6FlowState.ApplyEffects (153) with retainPayload:false; ApplyBinding (225) stores Unknown, not the initializer's List. V6StaticValues.SelectFamily (455,462,519) projects the exact Panel route; V6CarrierProjection.AddUnknown (241–251) creates a non-executable Unknown witness carrying the original locator, not a new Ref. Scoped (106) adds outer Enter input; FromSelected (185,189) indexes the base and local axes. CP24 RowSelection (731) rejects intermediate Unknown BEFORE SelectionBase (761) can use the corrected outer prefix. These are source-line deductions, not a captured dynamic trace.

ABI §8.2 and v6 selector contract require one original live Ref/route and complete tuple; runtime validates every axis, bounds and grant. Accept only a single opaque selection witness of the same exact owner (ScopeId, SymbolId, EntityId, Path), with no selected reference route, no role request, no borrowed witness or scalar-only result. Keep all earlier known-list/route/axis/prefix/count checks, no new identity, mask, grants or permission rule. Emit one ROW_TARGET, not a succession of SELECT snapshots. Known Ref/Command, ambiguous witness and incompatible intermediate cases remain unsupported. Runtime obligations remain mandatory; Unknown is not a claim that the payload is a list.

New Tests/emitter-row-graph.mjs invokes the existing integrated V6Frontend adapter on the exact qualified fixture with metadata matching CompilationProviders.Resolve (ordinary native import identity, INT ROW role 520, no capabilities). The isolated fixture logs actual semantic IDs, ordered input routes, role requests, BaseId and AxisIds BEFORE asserting the CP24 intermediate guard, original Panel route, outer Enter prefix and tuple [2,1]. This is a reproducible witness test, NOT an executed graph in this worker. It does not change frozen Golden adapter or production logging. Tests/emitter-row-chain.mjs retains earlier determinism, TYPE/PARAM, opcode, span and negative preservation checks; adds qualified flat case, tight final LOCAL/SLOT_REF/CHILD/SLOT_REF/coordinate opcode order and exact axis/role MAP spans. Both focused and comprehensive runners register graph evidence before ROW emission.

Local verification: dotnet --info exit 127; SDK endpoint DNS curl exit 6. Node v22.16.0 syntax checks exit 0 for exact graph blob c6defcf0b4cca70aaba271376fd7daa16147edac and exact row-chain blob 58f5413fda6ffc9b52435667a78218018535aeec (local git hash-object matched). C# build, integrated graph, new output bytes and behavior tests NOT_RUN. The new graph test is based on equivalent explicit Binder metadata, not a production Compiler trace. No final full rounds. Owner exact checkout: Tests/compiler-lowering-targeted.sh with explicit expected SHA and fresh logs; inspect both emitter-row-graph and emitter-row-chain even if one fails.

Remaining C2: captured original owner/creator carrier, REF/ROW/Configure borrow across executing lexical blocks, source nominal conventions and general source mutation/global/host-policy emissions remain open. Next high-value scope after CP25 targeted qualification: exact qualified persistent Bind/child place lowering and explicit imported mutation signatures, independently prove source route and authority before new code. No speculative additional executable changes here. No Runtime/.hardapp, merge, release, norm/ABI or frozen oracle changes. Runtime HOLD.

## CP25 — Owner observed result (exact CP25 only)

ROOT [Owner Termux evidence](https://github.com/nopenstudio/NopenScript/issues/39#issuecomment-7861324031), exact `9edaa38a8797f87b7c46ba704dc9ffbdfea280b0`: Compiler and V6Frontend Release 2/2 EXIT_0; targeted 10/11 EXIT_0, TEST_EXIT=1. Qualified flat and chained ROW emission now PASS including original CHILD traversal before axes, MAP spans, one ROW_TARGET, requested role mask, deterministic repeat and failed-output preservation. Both 2872 bytes; qualified flat SHA256 88122dd1678c0a9ba3d92101fe6ba5c412a7a0740cf92ff018c80778c7e48710; chained SHA256 6cd52565b738d97be91caa417f0c5134fec09ce52a940fb9e9699c1562181e74. Earlier three unqualified hashes unchanged. The graph test itself failed only at its mistaken outer child count assertion, after printing the actual integrated graph: outer id18 Selection Unknown, inputs inner id16/axis id17; inner id16 Selection Unknown, inputs Panel Ref id14/axis id15, request null, role None; exact [ekran,panel] route and outer tuple [2,1], cp24WouldRejectIntermediate:true. Unlike the earlier hypothetical outer-prefix shape, this fixture has no separate outer prefix input. No overall CP25 PASS.

## CP26 — graph witness correction (TEST_ONLY, NOT_RUN)

`0e0ca3a79610656a8a90ae5d509dc0d31fd96f85` (parent CP25). Correct the two-child graph expectation and remove the nonexistent outer Enter child expectation, retain exact source fixture, semantic IDs, BaseId, AxisIds, exact route, Unknown intermediate, Configure|Row request/required flags, and tuple. CHILD instruction order remains enforced by the independent emission test. Only Tests/emitter-row-graph.mjs changed. Exact blob 4b252020ed7d6fc643f7ad138c78453f1841c57d locally verified with git hash-object; Node v22.16.0 --check exit 0. No dynamic CP26 graph PASS.

## CP27 — stable initializer synchronous child places (IMPLEMENTED_UNVERIFIED)

Parent CP26 `0e0ca3a79610656a8a90ae5d509dc0d31fd96f85`. C2 audit: frozen v6 grammar defines Bind TARGET as an ordinary lexical slot. SourceCategories.Scan lines 259–271 allow dotted qualification for QUALIFIED_NAME/VERB/TYPE_NAME, **not TARGET**. Do not add external Owner.Child or Enter-qualified Bind syntax or invented slot creation. Existing direct initializer child Bind and explicit qualified read/ROW remain supported. Actual lowering gap: a nested synchronous body becomes flags=2 EXEC_BLOCK, with lexical parent capture but ActiveScopes=1. Owner rejects an inactive captured object scope even when CheckStableInitializer already proved the entire enclosing initializer cannot call or rebind its original owner. ABI §5 EXEC_BLOCK captures the lexical chain at its exact execution site; VM is single-threaded; BIND changes only the target slot; NEW/NEW_CHILD cannot replace existing owners. CheckStableInitializer scans executing descendants, rejects Call, SelfBind and every protected owner Bind, and skips non-executing callable bodies. This is enough for the synchronous region, not an escaping callable.

Retain that proof as immutable lowering-context scope IDs after CheckStableInitializer succeeds. Only flags=2 synchronous executing blocks inherit it. Owner can use a proven stable scope only if it is also in the actual captured lexical scope chain. Nested initializer checks protect previously proven ancestor scopes too. Ordinary flags=0 closures do not inherit proof and still reject captured object owners. Existing Place emits the original root LOCAL/SLOT_REF and successive CHILD/SLOT_REF until the final CHILD Lvalue; BIND consumes this place before RHS, preserving existing Access/Enter/Bind, runtime liveness, alias ceilings and escape checks. No hidden owner aliases, nominal IDs, new grants, ABI records, or weakening of CheckStableInitializer call/rebind rejection.

New Tests/emitter-child-place.mjs: four positive fixtures (declared child, implicit child BindSlot, nested owners and nested blocks, alias RHS); check capture-site PC, lexical depth 2/4, exact child names and opcode order, final CHILD not SLOT_REF on write target, source MAP spans and byte equality, no synthetic local owner or GLOBAL/POLICY_REQUEST. Three negative cases (owner rebind, call in initializer, ordinary closure capturing child) must reject and preserve output. Both focused/full runners register the suite. No frozen Golden changes. Static verification: exact test blob 82b4fd307b6c1ddcd0ce051a1da42bbcab5b94e4 matches local git hash-object; node --check exit 0. dotnet --info exit 127; no SDK/csc/mcs found in usual paths. C# compile and all new behavior NOT_RUN. No claim that these new fixtures already pass.

Next C2 gap: general exact captured creator/owner across escaped callable frames and mutation via explicit existing native signature metadata. Outside stable initializer proof, captured owners remain blocked; source-only qualified persistent TARGET syntax, nominal receiver semantics, borrowed REF/ROW/Configure capture and host-policy source generation still require distinct representation/proof or ROOT language decisions. Runtime HOLD. No full rounds, merge/release, ABI/normative changes.

## CP27 — Owner two-round Termux evidence and CALL_STATIC lowering gate (ROOT audit 2026-12-20)

**Evidence type, exact source:** Owner detached CP27 `3dff1aec2a5386803b89310ca51b00639b7b8962`. Targeted qualification: two Release builds and 12 focused suites all EXIT_0. Full runner `Tests/compiler-full-termux.sh --expected-head 3dff1aec2a5386803b89310ca51b00639b7b8962 --rounds 2`: Owner screenshot of persisted `summary.tsv` shows **each** round 68 EXIT_0, 0 FAIL, 0 BLOCKED, 4 intended NOT_RUN, 72 records. Two rounds therefore 136 successful runner commands; planned four NOT_RUN per round are historical superseded tests (2), independent SEC006 (1), Runtime (1). This evidence is **not** independent per-vector/ABI/SEC006/CI acceptance; raw environment/logs remain on Owner device. GitHub Actions CI runner issue remains open (run 50633856825 pre-runner fail).

**Open C2 lowering observation, CALL_STATIC vs CALL_REF:** CP27's `Compiler/Emission/AppLowering.cs` ordinary/non-imported call path emits **`IrOp.CallRef`** after evaluating live callable target; imported emits CallImport and inner emits CallInner. There is **no `IrOp.CallStatic` construction** in the exact CP27 lowering implementation. `Compiler/Emission/AppIr.cs` defines `CallStatic = 0x40`, `Compiler/Emission/AppEmitter.cs` supports writing its Y signature, and `Compiler/Emission/IrVerifier.cs` has a corresponding validation case. Missing producer selection is not caused solely by the specific `.ns` fixture, and **is not evidence that CALL_REF violates ABI 1.1 R2**: ABI §8.4 allows live CALL_REF with full callable/ref/signature/grant gate. The separate source-level ability to select/prove module-local capture-free exact-FUNC CALL_STATIC safely is currently **OPEN / NOT IMPLEMENTED**. Do not hide the absence by labeling a 0x42 package as 0x40 or bypassing current target identity/permission checks.

**Real Owner fixture evidence:** Four distinct NAPP packages compiled from CP27; `01_arith_tut.app` 2032 B SHA256 `e3aed045b4d5d2f7cd44d33a456113d7cff30b09e464a60a1c966c8a2e8d9800`; `02_branch_loop.app` 1504 B SHA256 `6a80bafe96ae0059bfcee430847002732e9043bb661d02e8a477d2b963ec530c`; `03_call_static.app` 1640 B SHA256 `7d3af57455d44f7e44c5ed677febd2e40160ecc4e7e94f0e5c2e4041f75061ec`, **opcode CALL_REF 0x42, no CALL_STATIC 0x40**; `04_unsupported_guard.app` 2080 B SHA256 `8d350af66f1bb61e0e08c40356f00580f54a43a906d057961d4732f2b4a6ceea`. `PHASE_0_EXIT=3` resulted from an incompatible CALL_STATIC-only MVP test assumption, **not** from Compiler build failure or invalid NAPP evidence. Fixture files remain in Owner's Termux private storage, not checked into GitHub.

**Classification and forward gate:** Keep `CALL_STATIC exact-FUNC producer selection` as an explicit remaining C2 Compiler lowering/coverage item for Issue #39, requiring proof that binding cannot change between target selection and call, full SIG/convention/permission validation, no erased capture/owner, independent test. The isolated `tools/runtime-mvp/` **proposal** may instead support a tightly allowlisted capture-free local immutable-target `CALL_REF` subset while always verifying actual live binding and grants; dynamic/mutating/captured/borrowed/host paths must reject before any execution. This MVP exception is not production Runtime approval. No runtime or source implementation authorized by this ledger entry; CP28 feature HOLD and production Runtime HOLD unchanged.
