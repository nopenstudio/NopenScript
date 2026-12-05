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
iterative, with a 256 enclosure depth check and a separate visited-work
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
