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
candidate paths can be bound. Structural underscore parsing handles nested
selectors, adjacent selector chains and Unicode subscript tokens. In a
nested selector, an underscore before a minus terminates the current
coordinate. A nested selector with a negative coordinate can use
parentheses; ambiguous raw underscore boundaries before unary minus are not
enumerated in this slice.

Nested recursion is capped at 256 by default as a host resource budget. The
API can lower it. Exhaustion reports E_RESOURCE with the current original
span. Neither numeric range checks nor execution occur here. The flat
20,000-statement check is a correctness probe, not a throughput benchmark.

## Reproduce

```sh
dotnet build Tests/Golden/ParserAdapter -c Release
dotnet Tests/Golden/ParserAdapter/bin/Release/net10.0/Nopen.Golden.ParserAdapter.dll --self-test
bash Tests/smoke-compiler.sh
node Tests/Golden/run.mjs check
node Tests/Golden/run.mjs run Tests/Golden/parser.config.json
```

The test adapter projects actual AST fields and determines the diagnostic
stage from the component being executed. The Golden run is expected to
return nonzero for the frozen-corpus discrepancy below. The other 215
cases remain pending because this run configures only the parser adapter.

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
| PAR.OLD-BLOCK | FAIL, token E_LITERAL at bytes [34,47), line 1 scalar columns [33,46) |
| BIND.PARSE-BEFORE-TYPE | PASS parser E_PARSE |
| PAR.FIVE-SUFFIX-NO-COMMA | PASS parser E_PARSE |
| PAR.QUALIFIED-BOUNDARY | PASS parser E_PARSE |

The parser cannot receive tokens for PAR.OLD-BLOCK because the historical
source contains an unmatched quote after the block. The accepted Lexer
diagnoses it before parsing, in agreement with the historical v0.4
legacy-tut expectation of E_LITERAL. The frozen Golden record expects
parser E_PARSE. Resolving the mismatch requires a management decision
on that record. The corpus, Lexer and frozen specifications remain unchanged.
