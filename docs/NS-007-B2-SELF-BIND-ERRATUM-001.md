# NS-007-B2-SELF-BIND-ERRATUM-001

[ROOT authorization](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7455664572).
Amends the reviewed v6.0 syntax on top of B1
`ed007a400aab1ffbc3e6b006d2d90b29876100fe` and the evidence checkpoint
`4106fd9d97ab9f3ce292168f98dfc7f59d7325dc`. The amended snapshot awaits
independent review and ROOT acceptance.

## Production observation

The [before run](NS-007-B2-V6-STATIC-BINDING-001.md) used the frozen
`BIND.INNER-BORROW-BIND` source `oluştur |F|: Konsol { bu: []. }` and
reported Lexer `Keyword` at [23,25) and Parser `E_PARSE` at [25,26).
The declaration request preserved the parser diagnostic.

After regeneration, the only generated production delta is
`bind SELF COLON expression DOT`. Both default and explicit catalogue runs
establish one connected callable declaration with signature `Konsol`.
The connected body Bind contains the original `SELF` at [23,25), colon
at [25,26), the `[]` expression and statement terminator. The lexer still
returns `Keyword` at [23,25). The actual B1 result has a callable and
body scope with the corresponding signature and no new symbol or BindSlot
for `bu`. The same new checks assert that the source has no `NAME` or
`TARGET` projection for the keyword, including with `bu` supplied in a
spelling catalogue.

B1's existing inventory follows `TARGET` and stops descent at the RHS
when collecting that target. Its separate RHS body walk preserves nested
body scopes and ordinary slots. No B1 source change was needed.

The historical `E_PERMISSION` expectation at [23,25) remains pending.
Root syntax acceptance moves a receiverless request to the future static
`E_CONTEXT` gate. The erratum implements no static or permission
decision, no runtime action and no ABI change.

## Reproduction and results

Toolchain .NET SDK 10.0.100, Release, Linux x86-64.

```sh
node scripts/generate_v6_grammar.mjs --check
dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -p:UseSharedCompilation=false -m:1
bash Tests/smoke-compiler.sh
node Tests/Golden/run.mjs check
node Tests/Golden/v6-frontend.mjs --self-bind
node Tests/Golden/v6-declaration.mjs
```

Release and Compiler smoke passed with zero build warnings or errors.
Corpus integrity verified six fixtures and reports zero conformance runs.
The direct runner passed 10 existing Parser cases, three ECTX-001
controls and 14 SELF Bind controls. The B1 runner passed 159 cases
(15 frozen, four historical, 49 focused, 58 metadata and 33 external
range cases). Shared Lexer, SourceText and legacy Parser sources were
unchanged, and legacy evidence remains attributed to prior checkpoints.

| SELF-BIND control | Actual output |
| --- | --- |
| HISTORICAL-DEFAULT, HISTORICAL-CATALOGUE | Keyword and connected SELF [23,25), colon [25,26), RHS and DOT, B1 without slot |
| ORDINARY-SLOT-REUSE | Connected TARGET in both statements, one B1 slot |
| RHS-SELF, RHS-SELF-REFERENCE | Connected RHS syntax and one ordinary B1 slot |
| ROOT-SELF, NESTED-AND-REPEATED-SELF | Connected SELF targets and expected B1 scopes without SELF slot or identity |
| RHS-BODY-SLOTS | Connected grouped body, independent B1 scope with ordinary RHS slot |
| MISSING-RHS | Parser E_PARSE [4,5) |
| MISSING-COLON | Parser E_PARSE [3,4) |
| MISSING-DOT | Parser E_PARSE [6,6) |
| ROLE-TARGET | Parser E_PARSE [6,7) |
| INDEX-TARGET | Parser E_PARSE [5,6) |
| DOTTED-TARGET | Parser E_PARSE [2,3) |

The full B2 acceptance set of 50 Binder, three Permission and 72
historical static obligations remains pending. The inherited frontend
runner also reports declaration outcomes as pending within its own
frontend scope. B1 results above come from the declaration runner.

## Freeze lineage and hashes

Original freeze `816b82cbf65a660af66de68844f3fa17b1737996`.
The three amended freeze files, generator output and focused test runner
are the production and test delta. This report records the evidence.

| Frozen path | Original → current Git blob | Original → current SHA-256 |
| --- | --- | --- |
| `Specifications/v6.0/MIGRATION.md` | `3a8f607cf081f632cee433a0ba91b0f209350bcf` → `f97a5e50ad189c986f9d3678c41f042fb34e120f` | `da06afeabd166a6e931b89824271048b04bb58d18cc9b9a31217066398eb39fa` → `71b7bd19368a134625e2d8b62f3fc604176c6635c1ed214daa02b19c1b50d0a2` |
| `Specifications/v6.0/NS-003-SOZ-DIZIMI-v6.0.md` | `76ecf300dcce37432f6e8ff6d222a07fef69b700` → `2d308b67edde3a7b0f574a9a0daf4196a6f763d0` | `da9bcc9dc2081712773a1d058d4322b9477d15c8ddefa9cc997b44e5362a33be` → `9086e88cfd564ca15a31da7921a0a0452ee6eca4104af4b53e0f93ff1f3bbacd` |
| `Specifications/v6.0/grammar.ebnf` | `4d839adf5ea99066b28ccc70331a3009d1443cd4` → `e305fa27689d161ce31a83d7080a5c512c27ce8f` | `4de74b7e22af18277304be73478794139b42da2c7ef82bc1feb7a087ade39cff` → `f1f5692984073aa73dcf35980cae8cd02ba43f4e347177fffbafb0db5987edf5` |
| `Specifications/v6.0/operators.json` | `6dedc346cb17c1c10ec027aad7c8dfbe37ee8377` (same) | `c112b4df0876ce23870246c6413a369f78fe7f9812a8bac3f0e8fab5a5ffb92e` (same) |
| `Specifications/v6.0/tooling.json` | `1d94979e57bebf3fb1905869fff94666f369cb9d` (same) | `7a1a69083e13c4a1a612c5b04916c86db244930fa42c64f54655fdd4afb496e5` (same) |
| `Tests/Golden/v6.0/candidates.json` | `7bb063b6fc0e9a59bcc1cb7a8fb16fb5a93e4cdc` (same) | `0d9b70088ac7dfd06825908c86bd5ee989899a521eba127ccb619adc228d4048` (same) |
| `Tests/Golden/v6.0/migration.json` | `44f4cfb78117a350e2d7e9672ab2d37b77e852f2` (same) | `f826857a2bde7a25ef2837b4ed94cd51f6718aea3aa737d3e64d5aa528d5de43` (same) |

The historical corpus, six binary fixtures, ABI 1.0/1.1, NS-PERF-001,
Runtime and the relevant frontend limits match the B1 baseline.
