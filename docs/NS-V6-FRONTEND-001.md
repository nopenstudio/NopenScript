# NS-006/007-A v6.0 front-end migration

## Checkpoints and entry points

- Accepted historical production base `a72dc5d952c28fdc90f972c4632ad0fe9d14ca17`.
- Frozen v6 design `816b82cbf65a660af66de68844f3fa17b1737996`; common ancestor `14db51edf787a446a0cf19d57f5aa351fcf101c5`.
- Integration checkpoint `f0db6f8e53b0339ec34f217e1def60cfa06a728b` adds only the seven frozen files. Lexer checkpoint `a64f5bb`. Both frozen PR heads remain separate.

`Lexer.Lex(source, SourceDialect.V60)` emits original tokens and labels its
stream. `Parser.Parse(source, SourceDialect.V60, context)` or
`V6Parser.Parse(v6Tokens, context)` selects the new front end explicitly.
Unversioned existing API calls retain the historical profile. The historical
parser and v6 parser reject each other's token streams. Neither API retries
with a different version after an error.

The accepted Lexer owns UTF-8, Unicode15/NFC/Turkish, exact spans, Byte,
Character and Yazı. v6 uses ASCII apostrophe only to open/close Character
and preserves literal empty vs unclosed errors. The C# chart scans a
source-backed category lattice. Its packed AST keeps role placement,
operator/operand span, selector and callable structure and all surviving
syntax alternatives without expanding combinations. An optional caller
surface catalogue constrains categories by spelling. It supplies neither
resolved identities nor paths, signature selection, grants or collision
diagnostics. The fixture adapter reads those spellings from frozen
environments without feeding expected terminals back into the parser.
The AST graph is source-bearing syntax, not typed IR.

The generated table expands the frozen EBNF using left-recursive list
repetition. Joined/separated role gates preserve the raw category rules.
Indexed invocations are represented by the selected operand of grouped
syntax, avoiding an equivalent second derivation. Scope, selection,
ordinal and distinct role derivations remain in the graph. The historical
64/32/256 parser budgets and adapter are unchanged. The v6 chart is
iterative, with a 256 parenthesis/brace/bracket enclosure check and a separate visited-work
budget of 4,096 units per lexical token (minimum 4,096, hard ceiling
16,000,000). Predictions, scans, name-prefix copies, state insertions
and completed-state propagation consume work. Exhaustion gives
`E_RESOURCE`, with no candidate truncation or version fallback. The
adapter projects a flat graph with a separate 25,000 node/edge budget.
Projection exhaustion returns unsupported. The alternate bounds reflect
chart operations rather than recursive-parser decision replay. The work
cap limits total exploration; no asymptotic throughput claim follows.

## Reproduce

```sh
node scripts/generate_v6_grammar.mjs --check
dotnet build Tests/Golden/V6Frontend -c Release
dotnet build Tests/Golden/LexerAdapter -c Release
dotnet build Tests/Golden/ParserAdapter -c Release
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --self-test
bash Tests/smoke-compiler.sh
node Tests/Golden/run.mjs check
node Tests/Golden/v6-frontend.mjs
```

The last command emits JSON Lines with the actual per-case stage and status.
`config.json` for this runner is `Tests/Golden/v6-frontend.config.json`.
Parser output uses a versioned envelope and source diagnostic locator,
original primary span, and actual producer. Format/link/Runtime behavior
and v6 Binder/declaration/permission expectations remain pending. Two
legacy source, 25 token and 15 parser records are the complete historical
front-end selection. All other historical records are preserved; they are
outside this run. The three superseded lexical records retain explicit links
to their successors in the frozen map and the runner output.

## Initial delivery: missing source category context

`CALL.LITERAL-PREFIX` has raw source `Konsol a yı "x" yazdır.` and a
resolved-terminal rejection expectation, but it has no frozen visible
name/callable environment. Under unrestricted syntax, the real parser
can retain a complete external call with a Configure role on a potential
multiword receiver `Konsol a`, literal argument `"x"`, and callable
`yazdır`. That interpretation applies the role to a name, so the v6
restriction on prefix roles for literals does not disallow it. The chart
does not validate whether the potential receiver exists.

The same source produces parser E_PARSE with the explicit `Konsol` and
`yazdır` surface catalogue from frozen `CALL.LITERAL-POSTFIX`. That
separate control does not substitute for the unconstrained frozen record.
The original case was FAIL and the initial delivery was BLOCKED at
`f62ac3f5f59c364b6d36a535aa2a107b9518eaa9`.
[Original delivery evidence](https://github.com/nopenstudio/NopenScript/issues/33#issuecomment-7444843508).

## Observed Release results at the initial checkpoint

Local Linux 6.18.64 x86-64, Xeon Platinum 8573C, .NET SDK 10.0.100.
Three adapters and Compiler built with zero warnings/errors. Compiler smoke
and corpus integrity passed. The self-test passed the 24 role surfaces,
eight scoped ASCII/Unicode shapes, whole-path/multiword/qualified and
ordinal/nesting probes, contextual negatives, ambiguous-read preservation,
and the adversarial E_RESOURCE control.

| Selection | PASS | FAIL | Other |
| --- | ---: | ---: | --- |
| v0.5.1 source/token/parser | 2/25/15 | 0 | 189 historical downstream cases out of scope |
| v6 migration source/token/parser | 2/22/15 | 0 | 3 superseded historical token records |
| v6 design token | 6 | 0 | |
| v6 design parser | 9 | 1 | CALL.LITERAL-PREFIX |
| v6 design Binder/declaration/permission | 0 | 0 | 50/15/3 PENDING |
| Separate explicit-catalogue parser control | 1 | 0 | Uses paired frozen positive's environment |

Focused one-shot Release probes (parser entry including source decode/lex,
current-thread allocated bytes, scheduling and GC noise present):

| Workload | ms | Allocated bytes |
| --- | ---: | ---: |
| 250 flat statements | 88.96 | 29,919,576 |
| 500 flat statements | 195.93 | 59,802,912 |
| 40 scoped selectors | 83.32 | 13,505,112 |
| 80 scoped selectors | 376.34 | 26,455,240 |
| 600 ambiguous words | 2,392.20 until E_RESOURCE | |

Allocation and selector latency leave room for profiling and optimization.
These measurements are local evidence, without a throughput target or
performance acceptance. NS-PERF-001 and the ABI are preserved.

## R1: ECTX-001

[Management authorized ECTX-001](https://github.com/nopenstudio/NopenScript/pull/34#issuecomment-7445031141).
The versioned `Tests/Golden/v6-frontend.config.json` entry records the order,
frozen commit and candidate SHA-256, target, provider and exact catalogue.
The runner checks the candidate bytes and confirms the catalogue against the
provider environment before sending any request. Only the original
`CALL.LITERAL-PREFIX` receives this override among the frozen candidates.
The source, source ID and parser diagnostic oracle retain their frozen values.

Run `node Tests/Golden/v6-frontend.mjs --parser-only` with the production
Release adapter built at the initial checkpoint and `dotnet` on PATH.

| Selection | Observed production Parser result |
| --- | --- |
| v6 design Parser | 10/10 PASS, including `CALL.LITERAL-PREFIX` with `Konsol` / `yazdır` and actual source diagnostic `E_PARSE` at UTF-8 bytes [13,16) |
| `ECTX-001.POSTFIX-SYNTAX` | PASS with the original catalogue and postfix literal role. The frozen Binder case remains pending. |
| `ECTX-001.UNRESTRICTED` and `ECTX-001.MULTIWORD-ONLY` | Both PASS as syntax controls. The returned AST contains Configure receiver `Konsol a` [0,8), separated role `yı` [9,12), text literal `"x"` and callable `yazdır`. |
| Binder / declaration / permission | 50 / 15 / 3 PENDING |

The three syntax controls are counted separately from the ten design Parser
cases. The earlier explicit-catalogue negative control is represented by
the corrected original case. The Release build, smoke and 42 historical,
39 migration and six v6 token results above are initial-checkpoint evidence.

## R2: independent review corrections

[Management order](https://github.com/nopenstudio/NopenScript/pull/34#issuecomment-7451178192) · [Independent FAIL at R1](https://github.com/nopenstudio/NopenScript/pull/34#issuecomment-7445299555)

The production Release adapter at `803a10444b023505c2f0f4673a0ccd8435e2984e`
returned `E_PARSE` for all eight qualified selector inputs. The separated
prefix counterexample `yı Sys.Panel_6_ sil.` failed on bytes [4,7).
The corrected grammar projection has a dedicated qualified base that must
consume at least one complete selector. The scanner retains adjacent dots,
original segment spans, and the selected base as a `NAME` surface. The
path works inside scoped operands, Tut, and arguments. Direct qualified
Read still uses its prior path. A standalone dotted bare operand remains
invalid under the targeted catalogue.

The chart charges each enclosure prepass token and batches variable
source work in units of up to 32 input bytes or UTF-16 code units. It bills
the first raw-token decode and first scan of each cached horizontal gap,
partial scalar-position traversal, normalization and canonical key
materialization. Whole words reuse the Lexer's pinned canonical spelling.
The chart budget is unchanged. Initial token storage is token-linear.
Source loading and lexing are separate from chart work. A resource
diagnostic resolves at most one already-decoded token prefix without
calling the budget again. The 256 enclosure guard covers parentheses,
braces and brackets. ASCII selectors, unary chains and packed
alternatives are bounded by iterative chart work and the existing
separate 25,000-node-and-edge projection guard.

Names and callables canonicalize each word with the same Unicode15/Turkish
NFC contract as source projection. Internal ASCII spaces and tabs collapse
to one space. Adjacent dots are preserved. Empty names, invalid segment
boundaries, newlines and NBSP are rejected. Catalogue entries still
provide spelling categories only.

The runner matches ordered children of one complete packed derivation.
It memoizes reachable pattern offsets and leaves other alternatives
available. Disconnecting the callable or coordinate in a real returned
graph fails the witness. The runner checks selected case IDs and counts
and exits unsuccessfully on any mandatory unsupported or missing result.
`CALL.RAW-SUM` and `SELECT.NESTED` use their original unrestricted inputs.
ECTX-001 still applies only to `CALL.LITERAL-PREFIX`.

### Execution and results

Linux 6.18.64 x86-64, Xeon Platinum 8573C, .NET SDK 10.0.100, Release.
Compiler and frontend adapter built with zero warnings or errors.
The compiler smoke, generated grammar check and six-fixture integrity
check passed.

```sh
node scripts/generate_v6_grammar.mjs --check
dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -p:UseSharedCompilation=false -m:1
bash Tests/smoke-compiler.sh
node Tests/Golden/run.mjs check
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --self-test
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --r2-resource
node Tests/Golden/v6-frontend.mjs --r2
```

R2 executed 39/39 migrated front-end cases (2 source, 22 Lexer and 15
Parser). Three superseded records retained their successors. The v6
design Parser passed 10/10, ECTX-001 controls 3/3, and new qualified and
catalogue controls 22/22. Binder, declaration and permission results remain
50/15/3 PENDING. Historical production Lexer, SourceText and Parser paths
have no R2 delta. Their 42 historical passes and six separate v6 design
Lexer passes are the initial-checkpoint evidence.

| Per-case group | Production result |
| --- | --- |
| migration / source | `SRC.UTF8-PRECEDENCE`, `SRC.UTF8-BEFORE-TAG` |
| migration / token | `LEX.BYTE-SUFFIX`, `LEX.TURKISH-NFC`, `LEX.MACRO`, `LEX.NUL-SUPPLEMENTARY`, `LEX.BOM-SUBSCRIPT`, `LEX.BYTE-LONG`, `LEX.BYTE-THIRD`, `LEX.BYTE-SHORT`, `LEX.NUL`, `LEX.NUL-COMMENT`, `LEX.BOM-MACRO`, `LEX.BOM-CRLF`, `LEX.BOM-COMMENT`, `LEX.BAD-ESCAPE`, `LEX.CHAR-COMBINING`, `LEX.SEMICOLON`, `LEX.MACRO-NBSP`, `LEX.MALFORMED-MACRO`, `LEX.DOT-ORDINAL`, `LEX.DECIMAL-SPANS`, `LEX.QUALIFIED-BOUNDARY`, `LEX.DECODE-PRECEDENCE` |
| migration / parser | `PAR.EMPTY`, `PAR.PRECEDENCE`, `PAR.ORDINAL`, `PAR.INDEX-NESTED`, `PAR.INDEX-UNICODE`, `PAR.ZERO-VS-OBJECT`, `PAR.PIPELINES`, `PAR.EMPTY-GROUP`, `PAR.PAREN`, `PAR.BRACKET`, `PAR.UNTERMINATED`, `PAR.OLD-BLOCK-BALANCED`, `BIND.PARSE-BEFORE-TYPE`, `PAR.FIVE-SUFFIX-NO-COMMA`, `PAR.QUALIFIED-BOUNDARY` |
| v6-design / parser | `CALL.MISSING-VERB`, `CALL.MISSING-COMMA`, `CALL.RAW-SUM`, `SELECT.NESTED`, `ORD.TRANSFER-NOT-VALUE`, `CALL.LITERAL-PREFIX`, `CALL.ROLE-NOT-A-VERB`, `CALL.NONNAME-SEPARATED-POSTFIX`, `SELECT.SCOPED.MISSING-BASE`, `SELECT.SCOPED.MISSING-COORDINATE` |
| context-control / parser | `ECTX-001.UNRESTRICTED`, `ECTX-001.MULTIWORD-ONLY`, `ECTX-001.POSTFIX-SYNTAX` |
| r2-control / parser | `QUALIFIED.ASCII.PrefixSeparated`, `QUALIFIED.ASCII.PrefixJoined`, `QUALIFIED.ASCII.PostfixJoined`, `QUALIFIED.ASCII.PostfixSeparated`, `QUALIFIED.UNICODE.PrefixSeparated`, `QUALIFIED.UNICODE.PrefixJoined`, `QUALIFIED.UNICODE.PostfixJoined`, `QUALIFIED.UNICODE.PostfixSeparated`, `QUALIFIED.SCOPE-NESTED`, `QUALIFIED.READ-TUT`, `QUALIFIED.ARGUMENT`, `QUALIFIED.TERMINATOR`, `QUALIFIED.DISTINCT`, `QUALIFIED.REJECT.GAP-DOT`, `QUALIFIED.REJECT.INCOMPLETE-DOT`, `QUALIFIED.REJECT.INCOMPLETE-COORD`, `QUALIFIED.REJECT.DOUBLE-ROLE`, `QUALIFIED.REJECT.NONNAME-PREFIX`, `QUALIFIED.REJECT.NO-BARE`, `CATALOGUE.CANONICAL`, `CATALOGUE.RAW-TAB`, `CATALOGUE.RAW-SPACES` |

New parser negative ranges are half-open UTF-8 byte offsets. Gap at dot
and incomplete dot both returned `E_PARSE` at [4,7). Incomplete coordinate
returned [14,15), double role [17,20), non-name prefix [13,16), and
standalone dotted bare [0,3). ECTX-001 still returns parser `E_PARSE`
at [13,16). Each accepted qualified surface verifies the complete linked
base, selector, coordinate, role and callable with exact source positions.

### Focused resource evidence

The same Release probes ran on R1 and R2 in this environment. Times are
one-shot and include decode and lexing. Allocations are current-thread bytes.

| Probe | R1 ms / bytes | R2 ms / bytes |
| --- | ---: | ---: |
| 250 flat | 106.91 / 29,919,576 | 105.81 / 31,198,936 |
| 500 flat | 256.47 / 59,802,912 | 229.76 / 62,358,272 |
| 40 scoped | 105.70 / 13,423,128 | 58.46 / 14,126,536 |
| 80 scoped | 308.01 / 26,126,152 | 240.85 / 28,211,856 |
| 600 ambiguous words to E_RESOURCE | 2,289.18 / unmeasured | 1,523.65 / unmeasured |

Allocation rose on these successful probes. The timings do not establish
a throughput guarantee or NS-PERF-001 acceptance.

The following R2 figures time only the chart on already-lexed input.
Observed diagnostics were identical on immediate repeat. The unit
column is the applicable budget ceiling, not the number consumed on
successful cases.

| Probe | Ceiling | Result and byte range | ms / allocated bytes |
| --- | ---: | --- | ---: |
| Astral joined split | 12,288 | OK, base [3,2051) | 31.46 / 377,176 |
| 64 KiB horizontal trivia | 20,480 | OK | 2.72 / 166,984 |
| Nested ASCII selectors | 454,656 | OK | 9.21 / 3,726,120 |
| Nested mixed selectors | 602,112 | OK | 15.56 / 4,577,592 |
| Malformed mixed selector | 36,864 | E_PARSE [9,10) | 1.31 / 284,128 |
| Enclosure 257 | 2,117,632 | E_RESOURCE [256,257) | 0.03 / 5,120 |
| Oversized horizontal gap | 16,384 | E_RESOURCE [0,3) | 0.08 / 12,760 |
| Oversized identifier decode | 12,288 | E_RESOURCE [0,524291) | 0.09 / 12,584 |
| Work exhausted at an interior scalar split | 12,288 | E_RESOURCE [28003,28005) | 4.17 / 820,744 |

All seven frozen files match `816b82c` by Git diff. The historical corpus
SHA-256 is `a68378f5fb2d674716877161e91cf87293fff97b1062d9808ffab317cf4d5c0d`.
The v6 candidate SHA-256 is
`0d9b70088ac7dfd06825908c86bd5ee989899a521eba127ccb619adc228d4048`.
Six binary fixtures, ABI v1.0/v1.1 and NS-PERF-001 are byte-identical to R1.
