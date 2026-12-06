# NS-007-BINDER-CORE-REBUILD-001 R1

Production checkpoint `f76f2c3915fc24d7bec919dcffc550e480c82441` on draft PR #38. The baseline for the continuation and paired measurements is `f3589da15298c8e61215045b255ebbb15634e41d`. [ROOT continuation](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7461296363) · [Approved design](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7460554495)

## Oracle resolution

The R2 assertion named **dynamic selection publishes escape check** alone changed. The source and environment are identical. In `X: [F]_I_.`, every successful in-range selection is the known borrowed Komut. The Binder now verifies permission `E_PERMISSION` over the original `F` at UTF-8 `[4,5)` and empty graph, facts and escape guards. The former assertion expected success and a dynamic escape guard. It remains in `714f7680ee2ddefb7810c1500bcc5dda15c3e5f4`, blob `05b917613a28e19a6a2ce36d9f74c7328e4aa4b7`. The previous 23/24 result remains recorded in the preceding report. This change does not affect the three historical ROOT resolutions. [Original blob at R2](https://github.com/nopenstudio/NopenScript/blob/714f7680ee2ddefb7810c1500bcc5dda15c3e5f4/Tests/Golden/v6-binder-review.mjs#L151)

## Invariant mapping

| Invariant | Implementation and independent control |
| --- | --- |
| Actual closure binding | `V6CallableAnalysis` resolves the callable's lexical body against the B1 body span. Capture templates and Result contributions are indexed by stable graph operation. `V6CaptureSubstitution` substitutes the current calling environment, including exact alias ceilings, and publishes symbolic capture bindings with mandatory live checks. The tests exercise a concrete scalar capture, a known source-alias denial, and mutually recursive source calls with both concrete and symbolic bindings. |
| Transitive effects and capture dependencies | A finite worklist unions callable effect masks and referenced template-operation sets through reverse call edges. Capture dependencies local to a caller's own lexical scope stay at their internal call site. The analyzer charges propagation and retains the template ID and invocation ID. |
| Alias flow and loop join | `V6FlowState` separates slots, storage identities and payload validity. Rebind establishes a new storage version, while mutation invalidates the referenced entity. An alias retains its prior storage identity and exact source ceilings. At a repeat header the first-entry and abstract back-edge facts meet under an idempotent kill transfer. Potential rebinds kill slot facts, entity mutations kill payload facts, and unknown call effects widen the entry state. Dominating assignments recover exact facts within the iteration. Tests exercise branch joins, the old entity surviving rebind, and host data invalidated at loop entry by the back edge. |
| Nested evaluation | Conditional tests, operands, aggregates, selector axes and call arguments propagate possible predecessor effects before resolving later operands. Unknown external mutation uses a payload epoch instead of rewriting all retained facts. Source or callback effects that can rebind slots make their bindings symbolic. The nested divisor control verifies that the old zero does not produce a speculative static diagnosis. A configured external receiver with an explicit borrow frame keeps only its supplied receiver-family snapshot at entry. Unknown effects invalidate that snapshot, and unrelated host payloads remain abstract. |
| Independent guards | The selected operation records the locator and ordered axis IDs for bounds and live checks. The persistence guard links the actual operand and sink, with an independent failure span. Source Result sizes are checked when established and call-site payload proofs refine a direct source-result escape when the complete output is known safe. Tests cover mixed, safe and all-borrowed choices, temporary use, invalid index/type precedence, and a statically invalid Result coordinate. |
| Retained benchmarks | The shared graph reuses the request and rights stored on the selected value, stores selector axis IDs in a slice of operation inputs, skips default scalar proof allocation on persistence, and does not scan a semantic graph for callable summaries when B1 contains no callable bodies. R2 text folding and structural manifest keys are retained. |

Unknown external effects, dynamic captures, actual live generations, changing grants, bounds and essential escape checks remain explicit or use conservative abstract values. The Binder does not execute source bodies, dispatch Runtime operations or emit IR. Target-hardware performance remains a separate acceptance gate.

## Reproduction

Use the existing .NET Release adapter and test entry points from the repository root.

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
node Tests/Golden/v6-binder-review.mjs --continuation
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --binder-probes
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --binder-core-measurements
```

## Exact verification

- Release build and smoke passed with zero warnings and no errors. The generator matched the checked-in grammar. Integrity passed with 231 historical records and six binary fixtures. Integrity executed zero conformance cases. All 84 frozen v6 inputs and the three-case overlay are unchanged.
- 186 affected frontend and declaration tests, 21 focused historical checks and four direct production groups passed.
- The R2 group passed 24/24 (23 unchanged and one ROOT-authorized correction). The 11 previous rebuild groups and 10 new continuation groups passed.
- The full ledger produced 125 static observations and 125 integrated dispositions. It reports 122 PASS and three ROOT_RESOLVED records with all three successors verified.
- Two repetitions of each adversarial workload produced identical E_RESOURCE diagnostics and no graph, permission or escape obligations. Binder depth 100 stopped at [128,278), Parser depth 257 at [512,513), and the 600-word packed stream at [451,461). The oversized metadata probe repeated the same 44/4,096 work result.

## Paired Release measurements

Linux x86-64, Intel Xeon Platinum 8573C, .NET SDK 10.0.100 and a two-CPU cgroup quota. Each workload used three warmups and seven measured calls in a separate process per revision. Both revisions used the same measurement harness, copied to the baseline adapter solely to add alias-loop and capture workloads. The baseline production code was unchanged. Projection rows serialize the corresponding revision's graph. Source decoding and startup are outside timing. The wall time shows median [minimum–maximum]. Allocation is median bytes on the measured thread. Whole-process peak RSS was 592,904 KiB before and 663,764 KiB after.

| Workload | Size | Before ms | After ms | Before → after work | Before → after bytes |
| --- | ---: | ---: | ---: | ---: | ---: |
| flat | 125 | 72.55 [43.72–223.02] | 57.65 [40.39–86.91] | 48,545 → 47,169 | 19,408,872 → 19,366,560 |
| flat | 250 | 104.88 [56.71–258.43] | 87.89 [70.66–144.86] | 97,045 → 94,294 | 38,840,784 → 38,757,240 |
| flat | 500 | 175.21 [92.11–376.89] | 159.23 [77.59–297.82] | 194,045 → 188,544 | 77,808,520 → 77,640,192 |
| flat | 1,000 | 356.72 [279.27–864.48] | 390.11 [304.06–716.37] | 388,045 → 377,044 | 155,679,704 → 155,343,376 |
| flat | 2,000 | 793.99 [565.89–1228.30] | 961.21 [702.86–1615.97] | 776,045 → 754,044 | 308,725,408 → 308,053,112 |
| text | 256 | 12.24 [11.60–13.45] | 12.30 [10.94–13.89] | 37,273 → 35,737 | 14,386,760 → 14,352,120 |
| text | 512 | 23.71 [22.29–112.20] | 24.18 [21.81–131.98] | 74,393 → 71,321 | 28,026,096 → 27,952,784 |
| text | 1,024 | 69.17 [59.39–237.61] | 69.85 [53.31–280.61] | 148,633 → 142,489 | 56,060,352 → 55,905,912 |
| selectors | 16 | 1.88 [1.38–35.31] | 1.40 [1.34–1.77] | 4,008 → 3,922 | 2,018,736 → 2,025,736 |
| selectors | 32 | 2.60 [2.56–2.73] | 2.96 [2.67–3.93] | 7,720 → 7,554 | 3,873,232 → 3,887,232 |
| selectors | 64 | 5.78 [5.33–6.65] | 10.12 [5.71–71.21] | 15,144 → 14,818 | 7,413,216 → 7,440,888 |
| selector-projection | 16 | 2.07 [1.86–39.59] | 1.85 [1.74–2.57] | 4,008 → 3,922 | 2,124,088 → 2,141,664 |
| selector-projection | 32 | 3.73 [3.42–4.21] | 4.01 [3.78–4.62] | 7,720 → 7,554 | 4,075,568 → 4,110,608 |
| selector-projection | 64 | 7.61 [6.40–22.10] | 7.93 [6.81–51.85] | 15,144 → 14,818 | 7,811,520 → 7,881,440 |
| alias-loop | 16 | 8.48 [7.80–11.07] | 9.94 [9.16–10.77] | 18,617 → 18,310 | 10,326,032 → 10,339,272 |
| capture-calls | 16 | 5.74 [5.48–12.44] | 5.86 [5.53–12.80] | 17,077 → 17,305 | 6,095,072 → 6,117,720 |
| alias-loop | 64 | 35.67 [32.27–156.19] | 39.86 [34.06–206.44] | 74,153 → 72,934 | 40,949,944 → 41,004,272 |
| capture-calls | 64 | 31.76 [19.77–54.50] | 22.84 [19.60–128.71] | 64,885 → 65,785 | 23,354,496 → 23,442,552 |
| slots | 4 | 1.86 [1.68–2.33] | 2.07 [1.68–2.63] | 3,415 → 3,412 | 1,193,896 → 1,194,568 |
| slots | 8 | 3.11 [2.83–32.50] | 3.01 [2.78–3.18] | 6,568 → 6,561 | 1,987,208 → 1,987,528 |
| slots | 16 | 5.98 [5.45–6.30] | 6.03 [5.61–7.58] | 12,875 → 12,860 | 3,618,584 → 3,618,216 |
| manifest | 64 | 2.42 [2.22–3.15] | 2.41 [2.30–3.49] | 8,756 → 8,819 | 3,324,824 → 3,330,688 |
| manifest | 128 | 2.68 [2.34–3.93] | 2.38 [2.33–46.92] | 9,552 → 9,615 | 3,370,344 → 3,376,208 |
| manifest | 256 | 2.86 [2.46–35.84] | 2.60 [2.49–3.50] | 11,216 → 11,279 | 3,464,488 → 3,470,352 |

Flat 2,000 work fell 2.8%, and the 1,024-term text workload fell 4.1% in charged work. Both had slightly lower median thread allocation. The 8- and 16-slot cases retained linear observed work and remained within the original caps. Capture and projection rows include newly recorded obligations. Peak RSS rose about 12% in this run and the flat 2,000 median was higher. The results show reduced repeated work on the stated workloads and mixed end-to-end timings. NS-PERF-001 hardware acceptance and all Runtime-only enforcement remain open.

**Disposition · REVIEW_READY** for independent Binder review. No merge or technical acceptance is implied by this worker verification.
