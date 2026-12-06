# NS-007-BINDER-CORE-REBUILD-001

The starting checkpoint is `714f7680ee2ddefb7810c1500bcc5dda15c3e5f4` on draft PR #38. The implementation follows the approved interpretation that an in-range selection with only borrowed outcomes has a known borrow witness. The historical R2 assertion for that case is preserved and still reports its disagreement. [Approved design](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7460554495) · [ROOT order](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7460671347)

## Cutover

| Invariant | Production path | Evidence |
| --- | --- | --- |
| Distinct carrier, place and operation | `V6SemanticProgram.cs` stores carrier safety and witness, exact semantic places, evaluation inputs, control shapes, and explicit persistence operations. The public integrated result links persistence guards to stable operand and sink IDs. | Borrowed carrier aggregation, mixed dynamic choice, scalar selection and block Result controls. |
| Known denial before dynamic fallback | `V6PermissionGate.cs` consumes the selected program's explicit operations. The old syntax-kind-driven escape traversal is gone. Exact base, tuple and alias-origin ceilings constrain known permission before missing policy. Graph and obligations publish together. | Bare/grouped/uppercase expired SELF, tuple expiry, transitive alias ceiling, borrowed Bind/Tut and opaque snapshot controls. |
| Independent slot constraints | `V6StaticCalls.cs` filters each explicit slot by the applicable signature before assembling operands. The cartesian combination enumerator was removed. The structural comparator checks ordered children, shape, scope/route, permission requests, borrow facts and call identity. | Unary group and order invariance plus 4, 8 and 16 independent INT/TEXT slots. |
| Flow and callable graph | `V6FlowState.cs` tracks slot facts and alias origins. Nested effects invalidate affected facts and unknown calls clear mutable value facts. `V6SourceEffectFlow.cs` propagates role facts across source calls and forwarded carriers. `V6CallableAnalysis.cs` publishes linked contribution/capture operations and computes transitive effect flags. | Nested RHS in both directions, grouped local read, block Result and linked callable contribution. |
| Shared projection | Coordinates keep their prior prefix. The adapter emits the prefix owner and local coordinates and the ledger materializes a tuple only for the selected oracle. Text folding and manifest structural keys continue through the single production path. | Historical selector ledger and paired projection benchmarks. |

The executable plan preserves structured control regions. Flow remains conservative across callable or loop boundaries where an exact fact is unavailable. The callable summary records linked captures and Result contributions. This delivery does not establish full closure-capture substitution at call sites or a per-alias loop fixed point. Runtime execution, live generation, grant revalidation and actual dynamic bounds remain downstream work. Language, ABI, accepted Lexer/Parser/B1, frozen corpus and Runtime are unchanged.

## Acceptance conflict

`Tests/Golden/v6-binder-review.mjs` still contains the R2 control **dynamic selection publishes escape check**. Its source is `X: [F]_I_.`, with one element, a host Komut marked borrowed, and a dynamic integer coordinate. The control requires an OK graph and one dynamic escape guard.

The approved design makes this choice KnownBorrowed because every possible in-range carrier is borrowed. The rebuild therefore produces permission `E_PERMISSION` at the original `F` and publishes neither a graph nor obligations. A separate control asserts the same invariant on `[F,F]`. The mixed `[1,F]` control asserts an actual operand-linked guard, and the all-safe `[1,2]` control emits no escape guard. The legacy R2 assertion and the approved all-borrowed rule cannot both pass for the same input. The old assertion was retained.

## Reproduction

```sh
dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -m:1
bash Tests/smoke-compiler.sh
node scripts/generate_v6_grammar.mjs --check
node Tests/Golden/run.mjs check
node Tests/Golden/v6-frontend.mjs --self-bind
node Tests/Golden/v6-declaration.mjs
node Tests/Golden/v6-binder.mjs --ledger
node Tests/Golden/v6-binder-review.mjs
node Tests/Golden/v6-binder-review.mjs --core
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --binder-probes
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --binder-core-measurements
```

## Checkpoints and reproducibility

- `d3cbb36` introduced the typed permission handoff, removed the argument product enumerator, and added the first focused controls.
- `b61f7e4` connected flow, exact alias ceilings, source summaries, shared projection and the expanded matrix.
- `1a8809230e2374be794bb536b083de226865bf5f` is the tested production checkpoint. The final comparator change anchors a callable mismatch to its verb or an earlier differing operand. The historical multiword case must report Binder `E_AMBIG` at byte range `[9,10)`.

To rerun the new assertions on the rejected Binder, build its Release adapter separately and pass its DLL as the second positional argument after `--core`. For the paired performance run, copy only the benchmark harness to the baseline checkout and wire its projection delegate to the baseline adapter's existing `BoundGraph(root)`. The baseline production code stays at `714f768`; the measured rebuild uses the new production code and its own projection. The benchmark includes the entire binding entry point and optionally serializes its projection. The UTF-8 source and process startup are outside the samples.

## Exact verification

The Release build and smoke passed with zero warnings and errors. The grammar matched the generator. Integrity verified the frozen 231 records, 84 v6 candidates and six binary fixtures. The integrity command executed zero conformance cases. The protected language and ABI inputs, accepted frontend and B1, Runtime, performance contract and ROOT overlay match their accepted reference points.

- Frontend and declaration coverage passed 186 controls. The direct Binder probe ran four passing groups and two identical oversized-metadata failures.
- The ledger produced 125 static observations and 125 integrated dispositions, with 122 PASS and three ROOT_RESOLVED with verified successors. All 21 focused historical checks passed.
- All 11 new invariant groups passed at the rebuild checkpoint. The same 11 failed on the rejected baseline. The R2 suite recorded 23 PASS and the one explicit compatibility conflict above. The old expectation was retained verbatim.
- Repeated adversarial runs returned Binder E_RESOURCE at [128,278) for 100 nested blocks, Parser E_RESOURCE at [512,513) for 257 nested blocks, and Parser E_RESOURCE at [451,461) for 600 packed words. Outcomes and ranges matched across repetitions. None produced a graph, permission facts or escape guards.

## Paired Release measurements

Linux x86-64, Intel Xeon Platinum 8573C, .NET 10.0.100 and two-CPU cgroup quota. Each workload had three warmups and seven samples in separate processes for each revision. The time columns give median [minimum–maximum] milliseconds. The allocation columns give median bytes on the measured thread. Whole-process peak RSS was 662,636 KiB before and 676,784 KiB after.

| Workload | Size | Before elapsed | After elapsed | Before → after work | Before → after allocation | Before → after status |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| flat | 125 | 62.11 [54.81–182.12] | 59.70 [45.49–93.58] | 44,540 → 48,545 | 19,202,840 → 19,408,872 | OK → OK |
| flat | 250 | 85.60 [71.05–169.60] | 107.92 [61.67–169.04] | 89,040 → 97,045 | 38,428,360 → 38,841,552 | OK → OK |
| flat | 500 | 191.25 [87.81–472.82] | 129.72 [87.94–265.52] | 178,040 → 194,045 | 76,979,488 → 77,808,608 | OK → OK |
| flat | 1,000 | 443.71 [343.93–907.86] | 408.30 [289.44–467.85] | 356,040 → 388,045 | 154,084,064 → 155,679,656 | OK → OK |
| flat | 2,000 | 1069.73 [771.10–1443.27] | 874.75 [672.62–1401.31] | 712,040 → 776,045 | 305,528,720 → 308,725,400 | OK → OK |
| text | 256 | 18.48 [10.34–42.11] | 12.13 [11.25–164.37] | 33,174 → 37,273 | 14,228,944 → 14,386,760 | OK → OK |
| text | 512 | 23.08 [20.21–53.45] | 25.35 [22.58–191.64] | 66,198 → 74,393 | 27,705,848 → 28,026,096 | OK → OK |
| text | 1,024 | 72.92 [62.31–174.69] | 69.62 [48.14–196.24] | 132,246 → 148,633 | 55,409,304 → 56,060,296 | OK → OK |
| selectors | 16 | 1.38 [1.28–1.51] | 1.59 [1.40–4.60] | 3,716 → 4,008 | 2,005,888 → 2,018,736 | OK → OK |
| selectors | 32 | 2.58 [2.44–2.83] | 2.98 [2.51–3.15] | 7,156 → 7,720 | 3,848,728 → 3,873,232 | OK → OK |
| selectors | 64 | 5.52 [5.26–6.71] | 5.72 [5.23–6.42] | 14,036 → 15,144 | 7,364,944 → 7,413,216 | OK → OK |
| selector-projection | 16 | 1.90 [1.75–3.59] | 2.24 [1.86–2.88] | 3,716 → 4,008 | 2,094,376 → 2,124,088 | OK → OK |
| selector-projection | 32 | 3.94 [3.52–5.11] | 3.68 [3.29–4.04] | 7,156 → 7,720 | 4,033,000 → 4,075,568 | OK → OK |
| selector-projection | 64 | 7.40 [6.92–12.07] | 6.98 [6.57–20.48] | 14,036 → 15,144 | 7,781,000 → 7,811,520 | OK → OK |
| slots | 4 | 2.85 [2.80–7.09] | 2.19 [1.74–3.48] | 8,099 → 3,415 | 1,517,864 → 1,194,088 | OK → OK |
| slots | 8 | 17.76 [15.84–22.54] | 3.36 [3.05–3.93] | 81,915 → 6,568 | 6,134,112 → 1,987,528 | E_RESOURCE → OK |
| slots | 16 | 29.14 [23.41–65.97] | 8.64 [6.71–10.72] | 147,456 → 12,875 | 9,212,768 → 3,619,160 | E_RESOURCE → OK |
| manifest | 64 | 2.22 [2.19–5.97] | 2.50 [2.21–3.70] | 8,303 → 8,756 | 3,291,272 → 3,324,824 | OK → OK |
| manifest | 128 | 2.43 [2.12–2.84] | 2.62 [2.31–3.20] | 9,099 → 9,552 | 3,336,792 → 3,370,344 | OK → OK |
| manifest | 256 | 2.44 [2.39–3.04] | 2.93 [2.64–3.30] | 10,763 → 11,216 | 3,430,936 → 3,464,488 | OK → OK |

The constrained-slot workload now succeeds at 8 and 16 slots. Increasing from 8 to 16 roughly doubles charged work. Flat, text, selector and manifest rows include the cost of publishing the new semantic operation records. Charged work and allocation increased on those rows, and process peak RSS increased in this run. Timings vary by workload. Target-hardware acceptance under NS-PERF-001 remains open.

**Disposition · BLOCKED.** The architecture rule and unchanged R2 dynamic-selector oracle require opposite outcomes. The in-scope implementation and evidence are available on the draft for review. Independent technical acceptance, CI and merge remain open.
