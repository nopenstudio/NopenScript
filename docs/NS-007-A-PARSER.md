# NS-007-A production parser

The C# entry points are `Parser.Parse(SourceText)` and
`Parser.Parse(LexedSource)` in `Nopen.Compiler.Syntax`. The first calls the
accepted Lexer. The second consumes its existing token stream. The result
retains the original SourceText and half-open byte/scalar spans. Literal
nodes preserve their raw numeric spelling and the Lexer’s decoded strings.

Recursive descent implements declaration/block boundaries and language
precedence. Flat statement and operator chains advance one cursor with
append-only builders where needed. The parser does not relex or call
`SourceText.GetPosition` on a hot-path token. Suffix candidates derive their
split positions from the token's end and a bounded raw tail. A flat command
preserves its full name spelling and potential role splits. A suffix
candidate stores its terminal word's base range, optional apostrophe and
suffix. The containing token sequence lets the binder extend a candidate
base to prior words without allocating all combinations.

Qualified name segments are consumed in explicit contexts (type name and
pipeline target, or a contextual invocation tail). Bare dotted statements
still obey terminator rules. Contextual invocation parts and comma tokens
represent syntax only. The binder must later resolve names, suffix choices,
call signatures, destination, and role and arity requirements. A bare name
can denote data or a callable. Parser output alone does not certify that
candidate paths can be bound. ### R1 structural decisions

The parser indexes identifier runs and remaining underscore tokens in one
reverse pass. At an ambiguous delimiter it explores only feasible open/close
choices. Complete alternatives over the same statement span are represented
by `SyntaxAlternatives`. A decision-prefix queue explores each distinct
choice path once. An underscore decision changes which syntax node owns the
delimiter. An implicit receiver split changes the name and operand ranges,
so the distinct surviving paths are distinct syntax derivations. The
unambiguous statement path does not allocate the pending-choice queue.

Speculative work has hard ceilings of 64 candidate attempts per statement
and 32 consumed tokens of work per input token for the parse. Exhaustion
reports E_RESOURCE with the original span. Nested recursion retains its
256-depth host budget. The parser can handle a long flat chain without
deep recursive projection. Parentheses remain optional for supported nested
negative indices.

Explicit receiver/owner/destination surfaces retain their exact tokens and
role candidates. An indexed argument has its own base and extent, including
multiword names and Unicode selector tokens. Unsuffixed or implicitly
suffixed names remain available for contextual binding where both derivations
are valid. A call role attaches to a legal postfix surface. A parameter
transfer remains an operand/receiver candidate and cannot become a plain
value expression.

The test adapter checks projection depth before recursive AST projection and
returns unsupported for over-budget projection or an alternatives node. That
status does not change the parser's syntax outcome. The depth, long-chain and
20,000-statement checks are correctness probes. NS-PERF-001 remains a
standing requirement. No throughput or memory benchmarks were run.

## Reproduce

```sh
dotnet build Tests/Golden/ParserAdapter -c Release
dotnet build Tests/Golden/LexerAdapter -c Release
dotnet Tests/Golden/ParserAdapter/bin/Release/net10.0/Nopen.Golden.ParserAdapter.dll --self-test
bash Tests/smoke-compiler.sh
node Tests/Golden/run.mjs check
node Tests/Golden/run.mjs run Tests/Golden/parser-r1.config.json
```

The adapter projects actual AST fields and identifies which component
produced a diagnostic. The R1 config selects 15 parser records and one
Lexer record. The other 215 records are not selected.

| Golden record | Observed result |
| --- | --- |
| PAR.EMPTY | PASS AST |
| PAR.PRECEDENCE | PASS AST |
| PAR.ORDINAL | PASS AST |
| PAR.INDEX-NESTED | PASS AST |
| PAR.INDEX-UNICODE | PASS AST and spans |
| PAR.ZERO-VS-OBJECT | PASS AST |
| PAR.PIPELINES | PASS AST |
| PAR.EMPTY-GROUP | PASS parser E_PARSE |
| PAR.PAREN | PASS parser E_PARSE |
| PAR.BRACKET | PASS parser E_PARSE |
| PAR.UNTERMINATED | PASS parser E_PARSE |
| PAR.OLD-BLOCK | PASS token E_LITERAL at bytes [34,47), line 1 scalar columns [33,46) |
| PAR.OLD-BLOCK-BALANCED | PASS parser E_PARSE |
| BIND.PARSE-BEFORE-TYPE | PASS parser E_PARSE |
| PAR.FIVE-SUFFIX-NO-COMMA | PASS parser E_PARSE |
| PAR.QUALIFIED-BOUNDARY | PASS parser E_PARSE |

### Historical record and authorized erratum

At the initial PR checkpoint the Golden run had 14 PASS, 1 FAIL and
215 PENDING. PAR.OLD-BLOCK could not reach the parser because the accepted
Lexer reports the unterminated literal. R1 corrects that record's stage
and span while preserving its ID, original bytes, pending status and legacy
migration link. PAR.OLD-BLOCK-BALANCED supplies an independent parser
negative. The corpus has 231 records and retains every prior ID.

### R2 targeted follow-up

The reverse token index tracks balanced parentheses, brackets and braces.
A dot inside a region may end a local statement. Its viability cutoff retains
the suffix outside that region, so it cannot hide the selector delimiters
following a grouped block. Token indexing remains one reverse pass with the
same candidate, token-work and parser depth budgets.

An inner-call candidate can carry a destination before explicit operands.
A destination keeps its own name node and source span. It does not consume
the first explicit operand slot. The candidate search retains alternatives
where a suffix can also be part of a multiword name or a transfer operand.
When the final name surface contains both an operand and a callable,
`TerminalSplits` records every legal word boundary. Apostrophe and attached
suffix tokens stay in the same word unit. Qualified callable tails preserve
their original spans.

| R1 counterexample reproduced against the production parser | R2 check |
| --- | --- |
| `A_B_({1 tut.})__.` rejected by selector viability pruning | Nested selector retains the complete group/block and original spans |
| `Ekran'dan Konsola X_1_ yazdır.` only retained selector base `Konsola X` | Inner candidate preserves separate owner, destination, selector base and callable. Unicode and mixed spelling controls also pass. |
| `Konsol'a 1, X'a.` accepted without a callable | Parser E_PARSE on the role-bearing operand. Valid comma, role and multiword/qualified tail controls pass. |

For the R2 run, use the Release build, compiler smoke and `--self-test`
commands above, then run `node Tests/Golden/run.mjs run Tests/Golden/parser.config.json`.
That config executes all 15 production parser cases and reports 216 pending
unconfigured cases. The corrected Lexer case retains its R1 1/1 evidence.
The R2 flow does not require rebuilding or running the Lexer adapter. The
P1 projection contract remains unchanged.

### R3 terminal context

A call tail can contain a bare callable, or an operand followed by a
callable inside one name surface. The latter is allowed in the first
explicit operand position and immediately after a legal argument comma.
An inner destination leaves the first explicit position available. When
a preceding explicit operand already occupied that position, a new operand
requires a comma. A grouped or combined call already carries its operand.
The packed tail retains both bare and split interpretations where the
grammar admits both.

The R2 production adapter rejects `Ekran'dan Konsol'a X'ın yazdır.` at
parser E_PARSE over bytes [19,32). The R3 targeted test checks owner
[0,9), destination [10,18), Read operand [19,24) and callable [25,32).
The group includes qualified and multiword callables, bare alternatives,
a comma-separated subsequent operand, and malformed counterparts lacking
a separator or a callable.

Use the Release build, Compiler smoke, `--self-test` and parser-only
Golden commands above for R3. The impact is limited to parser call
surfaces. The R1 Lexer result remains historical. The corpus and P1
projection adapter are unchanged.
