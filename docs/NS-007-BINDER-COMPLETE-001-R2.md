# NS-007-BINDER-COMPLETE-001 R2

Rework of the rejected production Binder at `ee82d61c9bb28c17f8b71d64646d35901f8423da` on draft PR #38. The accepted B1 base is `ed007a400aab1ffbc3e6b006d2d90b29876100fe`. [Independent review](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7459350136) · [ROOT order](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7459430467)

| Finding | Root cause and implementation | Independent production evidence |
| --- | --- | --- |
| P0 selector escape | A selector derived lifetime from its base. Selected carriers now share typed provenance with their producer, including nested selections and list concatenation. Permission validation follows the carrier. An unresolved selection with an escape risk emits a mandatory dynamic obligation. | Borrowed child Bind and Tut, borrowed command through nested and concatenated lists, unresolved selection with a dynamic escape obligation. |
| P0 exact Access and ROW | Only decorated references requested Access. Alias resolution missed groups, and incomplete policy could precede a known denial. Bare and grouped aliases now use the exact source route. The available base and tuple policies constrain rights and lifetime before incomplete policy is considered. | Bare reference with absent or zero policy, direct and parenthesized aliases, expired tuple, denied base with missing tuple, valid exact tuple, expired snapshot. |
| P1 static alternatives | A child's first ambiguity became terminal before the relevant operator or typed consumer. Bounded alternatives now reach arithmetic, slot, condition and selector constraints. Semantic comparison includes route, borrow frame, operand order and selected call details. | Opposite declaration orders, one/both/neither viable arithmetic candidates, typed slot and control/selector cases, divergent raw span. |
| P1 local values, receivers and effects | Value consumption omitted sequential local scalar facts, and receiver spelling used raw text. Flow-aware memoization keeps only available facts, SELF uses its canonical token, and reads keep borrow policy independent of snapshot value lifetime. Source effect summaries propagate over selected call edges via a budgeted fixed point. | Known scalar index rejection, source-local arithmetic, uppercase SELF, active and expired reads, transitive source parameter effects. |
| P2 adapter and ledger | Wrong JSON scalar kinds could unwind out of the adapter. The arg oracle could inspect unrelated graph nodes and identity labels were derived without verifying the connected declaration. Invalid input now has a structured response. Projection follows connected operation children and checks actual symbol/entity identity. | Bad host scalar returns `invalid-input`; complete ledger exercises the strengthened projection. |
| P1 scaling | Text folding retained and recopied prefixes, selectors copied coordinate arrays, and manifest checking compared pairs. The changes materialize eligible text once, share coordinate prefixes and use measured structural keys. | Same measurement harness and unchanged workloads on both heads. |

Normative §4 applies ordered concatenation to two nonempty list operands when at least one contains multiple elements. Under the existing scalar-as-singleton rule, `[1,2] + 7` retains order and remains valid. The controls retain singleton type mismatch and empty-list rejection. No language, ABI, corpus, fixture, IR or Runtime changes are included.

A successful Binder graph records dynamic requirements for the Runtime, including exact binding, live generation, current grant, applicable tuple bounds, borrow frames, callable shape and unresolved persistent escape. These controls concern Binder output. They do not establish Runtime or bytecode execution.

## Reproduction

Run from the repository root with .NET 10 and Node.js.

```sh
dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -m:1
bash Tests/smoke-compiler.sh
node scripts/generate_v6_grammar.mjs --check
node Tests/Golden/run.mjs check
node Tests/Golden/v6-frontend.mjs --self-bind
node Tests/Golden/v6-declaration.mjs
node Tests/Golden/v6-binder.mjs --ledger
node Tests/Golden/v6-binder-review.mjs
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --binder-probes
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --binder-r2-measurements
```

The review runner accepts a built adapter DLL as its first argument to replay assertions on the rejected head. The old comparison uses the same measurement harness with the rejected production assembly.

## Independent controls on the rejected head

The same 24 assertions yielded 21 failures and three positive controls on the rejected head. These are assertions against R2 requirements, including structured fields absent on the rejected head. A failing assertion does not always indicate a separate root cause.

| Control | Rejected head |
| --- | --- |
| borrowed child selector Bind | FAIL |
| borrowed child selector Tut | FAIL |
| borrowed concatenation selector Komut | FAIL |
| borrowed nested selector Komut | FAIL |
| bare imported denies missing and zero policy | FAIL |
| direct and parenthesized alias retain Access | FAIL |
| bare ordinary host callable keeps its call interpretation | PASS |
| expired exact tuple | FAIL |
| known base deny with missing tuple | FAIL |
| valid exact tuple | PASS |
| expired snapshot route | FAIL |
| canonical SELF and active snapshot | FAIL |
| static selection rejects scalar | FAIL |
| local static value flow | FAIL |
| normative scalar and multi-list append | PASS |
| static constraints choose numeric operand | FAIL |
| typed ambiguity and no viable operands remain distinct | FAIL |
| selection and condition retain admissible typed alternatives | FAIL |
| call slot rejects incompatible packed argument | FAIL |
| dynamic selection publishes escape check | FAIL |
| host aggregate element without provenance carries dynamic obligation | FAIL |
| transitive source parameter effects | FAIL |
| recursive source effects converge across nested scopes | FAIL |
| structured invalid host constant | FAIL |

## Production verification

Release build and Compiler smoke passed with zero warnings and zero errors. Grammar generation matched the checked-in grammar. Golden Corpus integrity verified 231 historical records and six fixtures, with zero conformance cases attributed to the integrity command. The 84 v6 candidates, protected language and ABI files, Runtime, NS-PERF-001 inputs, and the existing ROOT-authorized resolution overlay retain their accepted bytes.

The frontend and declaration commands produced 186 passing affected controls (159 declaration, 14 SELF, 10 Parser and three ECTX-001). All 24 independent controls passed on the R2 production code. The direct C# controls passed, including grant-independent selection and exact alias isolation. Repeated oversized metadata validation stopped at the same `E_RESOURCE` with 39 of 4,096 charged units.

The 21 focused historical checks passed. The complete ledger recorded 125 static observations and 125 integrated dispositions. The integrated gate counted 122 PASS (50 Binder, three Permission and 69 historical) and three historical `ROOT_RESOLVED` records with production successor verification.

| Static observations | OK graph | Expected diagnostic observed |
| --- | ---: | ---: |
| Binder | 49 | 1 |
| Permission stage candidates, before the permission gate | 3 | 0 |
| Historical migration | 37 | 35 |

The tested source checkpoint is `7f7f90ecaecf55bdd24d975ffc371e5e428fb961`. The following evidence commit contains this report only. Remote CI had zero check runs on the tested source checkpoint.

## Release comparison

Linux x86-64, Intel Xeon Platinum 8573C, a two-CPU cgroup quota, .NET SDK 10.0.100. The two production versions used the same harness and workload in separate processes. Each point uses three warmups and seven measurements of the complete production binding entry point, with UTF-8 decoding and process startup outside the timed interval. Time is median [minimum–maximum]. Allocation is median bytes on the measured thread. Whole-process peak RSS was 630,508 KiB before and 577,320 KiB after, across all 14 workloads.

| Workload | Size | Before ms | After ms | Before → after charged work | Before → after allocated bytes |
| --- | ---: | ---: | ---: | ---: | ---: |
| flat | 125 | 50.74 [40.45–96.88] | 40.08 [38.51–165.23] | 44,540 → 44,540 | 19,190,672 → 19,202,840 |
| flat | 250 | 117.72 [72.70–221.96] | 62.40 [38.19–211.47] | 89,040 → 89,040 | 38,404,192 → 38,427,592 |
| flat | 500 | 186.26 [87.58–253.19] | 176.22 [69.50–306.60] | 178,040 → 178,040 | 76,931,328 → 76,979,480 |
| flat | 1,000 | 442.52 [242.27–742.44] | 414.60 [242.96–742.55] | 356,040 → 356,040 | 153,987,912 → 154,083,872 |
| flat | 2,000 | 905.06 [634.55–1050.11] | 1064.66 [907.61–1828.27] | 712,040 → 712,040 | 305,336,600 → 305,529,248 |
| text | 256 | 21.83 [16.83–400.17] | 69.29 [58.42–111.85] | 98,196 → 33,174 | 18,389,552 → 14,228,944 |
| text | 512 | 34.18 [27.27–190.40] | 26.19 [20.83–74.24] | 327,316 → 66,198 | 44,416,320 → 27,706,008 |
| text | 1,024 | 200.01 [76.71–516.41] | 96.95 [53.34–233.22] | 1,178,772 → 132,246 | 122,386,032 → 55,409,224 |
| selectors | 16 | 2.34 [1.38–2.95] | 2.07 [1.57–3.95] | 3,815 → 3,716 | 2,008,056 → 2,005,888 |
| selectors | 32 | 7.68 [5.92–9.15] | 5.42 [4.45–8.27] | 7,615 → 7,156 | 3,859,920 → 3,848,728 |
| selectors | 64 | 9.51 [7.99–71.12] | 6.41 [5.47–8.01] | 15,983 → 14,036 | 7,412,616 → 7,364,944 |
| manifest | 64 | 3.86 [3.12–6.16] | 2.32 [2.18–2.47] | 20,015 → 8,303 | 3,573,128 → 3,291,272 |
| manifest | 128 | 6.53 [5.68–10.07] | 2.76 [2.38–91.95] | 57,071 → 9,099 | 4,523,736 → 3,336,792 |
| manifest | 256 | 9.29 [5.98–28.90] | 3.02 [2.49–4.00] | 204,911 → 10,763 | 8,295,120 → 3,430,936 |

At 1,024 text operands, charged work fell by 88.8% and thread allocations by 54.7%. Doubling text operands from 512 to 1,024 now doubles charged work. At 256 manifest signatures, charged work fell by 94.7% and allocation by 58.6%. Selector allocations show a smaller improvement at these sizes. Flat work remained identical, while elapsed time varied in both directions. The 2,000 flat and 256 text rows had higher elapsed medians. The work, allocation and elapsed columns are reported separately. These measurements leave NS-PERF-001 target-hardware acceptance open and do not establish a general throughput improvement.
