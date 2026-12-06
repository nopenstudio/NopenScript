# NS-007-BINDER-COMPLETE-001 R1

[ROOT order](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7456449901).
Continuation starts at `2126eb3de75c20331267d58a3f0716899167beca` on draft PR
#38. [Earlier blocked ledger](NS-007-BINDER-COMPLETE-001.md) remains
historical evidence. The accepted v6 freeze is
`b7ad10021abcf11597f9ee0a56173ed12b076064`.

## Production delta

Static binding resolves packed argument and selector alternatives under
the same work counter as the rest of static analysis. Successful subtree
results are memoized by source node, lexical scope and callable frame.
Call candidates compare source-ordered operands before falling back to
distinct callable signatures. Source-declared callable slots are projected
from B1 signatures. The source effect pass records explicit parameter role
uses in the owned body, excluding nested declarations. A bare zero-arity callable wins over
ordinary access to the same symbol in a command position. Bare object
access remains ordinary access. Manifest validation checks declared
nominal pair, mode, required roles, duplicate IDs and duplicate
structural signatures. Selection records ordered coordinate values,
original token spans, the base name span and the aggregate selector span.

A concrete external receiver requires a B1-registered host object, a
matching lexical signature's receiver type and explicit frame metadata.
Source SELF is usable only within its callable frame. Terminal child
access preserves the exact path, entity and borrow frame. Snapshot reads
record the original source right. Static alias binds carry both exact
source and target routes. No concrete runtime reference is synthesized
for an unbound symbolic frame slot.

The permission phase indexes each route and exact row tuple. Static
selection never consumes policy state. The permission phase intersects
explicit masks, retains observed evidence for a denial, and publishes
neither a bound graph nor success obligations on a denied path.
Integrated success reports the runtime checks still required for exact
binding, generations, live grants, borrowed frames, tuple bounds and
callable shape. Fixture policies with a legacy resolved mask map that
one explicit mask to each intersection input. Fully specified v6 policy
records preserve all four supplied masks. Absent and incomplete policy
metadata do not get a permissive default.

The source stages share the B1 declaration inventory. The test adapter
projects the bound graph once using node IDs. Binder work and its graph
projection remain bounded separately. The existing Lexer, Parser and
B1 budgets, wire ABI, Runtime and IR scope are unchanged.

## ROOT resolution overlay

`Tests/Golden/v6.0/binder-resolution.json` records exactly three IDs and
pins both original data digests. The runner asserts the frozen input,
setup, oracle and migrated input against the overlay before executing
any correction. It emits `ROOT_RESOLVED` only after the corrected full
source and its successor both pass.

| Historical ID | Original requirement retained in evidence | Corrected full-source result | Successor |
| --- | --- | --- | --- |
| BIND.SELF-CHILD | Receiver-dependent child reference | Binder E_CONTEXT at [0,2) | External source callable with explicit nominal receiver, exact Enter and child Access, original child entity and a borrowed route. |
| BIND.SELF-ESCAPE | Permission E_PERMISSION | Binder E_CONTEXT at [8,10) | Same external callable context. Persistent Bind reaches permission E_PERMISSION for borrow escape. |
| BIND.GROUP-AMBIG | Binder E_AMBIG | Declaration E_DUPLICATE for two entities sharing F | One B1 entity with the two input signature shapes. Binder E_AMBIG on `ile` [3,6). |

Receiver wrappers add 26 UTF-8 bytes before the original body fragment.
The related escape diagnostic is [42,48) on the child name in the new
source. The controls also assert an actual B1 callable/signature, bound
graph connectivity, no implicit Call or payload read on the access
variant, denied Enter and child Access, isolation from an alternate
grant on the same child entity, and an independent permitted snapshot.
The grouped successor tests both signature orders, differing policies,
both single-signature controls, and rejection for duplicate IDs and
duplicate structures.

The existing BIND.INNER-BORROW-BIND result is permission-stage
E_PERMISSION at [23,25), with neither bound graph nor published
obligations.

## Verification commands

```sh
dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -p:UseSharedCompilation=false -m:1
bash Tests/smoke-compiler.sh
node scripts/generate_v6_grammar.mjs --check
node Tests/Golden/run.mjs check
node Tests/Golden/v6-frontend.mjs --self-bind
node Tests/Golden/v6-declaration.mjs
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --binder-probes
node Tests/Golden/v6-binder.mjs --ledger
```

Linux x86-64, .NET SDK 10.0.100. The ledger enumerates the frozen
50 Binder vectors, three permission vectors and 72 historical migrations
in the static and integrated views. Positive cases compare meaning
and the available original source spans using the connected production
graph. Diagnostics compare their actual gate, code and frozen location
where supplied. The three resolutions remain separate from original
historical passes. Runtime facts remain verification obligations for a
later Runtime. No bytecode or Runtime execution was performed.

## Exact-head local results

Release build and smoke passed with zero warnings or errors. Grammar
generation and six-fixture integrity passed. The frontend and B1 runs
passed all 186 affected controls (14 SELF, 10 Parser, three ECTX-001
and 159 declaration). The 21 focused historical diagnostic checks and
four direct C# production-control groups passed.

| Original group | Cases | Production oracle PASS | ROOT_RESOLVED |
| --- | ---: | ---: | ---: |
| v6 Binder | 50 | 50 | 0 |
| v6 permission | 3 | 3 | 0 |
| Historical Binder migration | 72 | 69 | 3 |
| Total | 125 | 122 | 3 |

The integrated runner exited zero. There were zero unresolved mandatory
observations. The three successor witnesses passed separately. The
frozen oracle and source fixtures remain unchanged.

### Measured Release probes

The following one-shot outputs include source ownership, Lexer, Parser
and Binder. Charged figures count Binder work, and allocated bytes are
for the current thread. They establish neither peak RSS nor an
NS-PERF-001 throughput threshold.

```text
PASS static grant-independence, alias isolation, exact call policy and type-before-permission
PASS grouped manifest ambiguity and separate B1 duplicate-identity boundary
PASS bare callable preference and ordinary object access
PASS source-declared parameter type and inferred Configure effect
warmup: OK; 396/24576 units; 1.64 ms; 223168 allocated bytes
250 flat statements: OK; 89040/5124096 units; 131.98 ms; 38411224 allocated bytes
500 flat statements: OK; 178040/10244096 units; 587.14 ms; 76946360 allocated bytes
32 nested scopes: OK; 2866/278528 units; 7.22 ms; 3822280 allocated bytes
oversized policy identifier: E_RESOURCE; 39/4096 units; 0.47 ms; 68312 allocated bytes
oversized policy identifier repeat: E_RESOURCE; 39/4096 units; 0.17 ms; 68312 allocated bytes
```

The source statement pair doubled charged work and allocation within
rounding. Elapsed time varied under the local workload and did not
scale linearly in this run. The oversized policy repeated the same
E_RESOURCE diagnostic and charged counter without a graph.

### Per-ID production ledger

| ID | Static projection | Integrated result |
| --- | --- | --- |
| `OP.READ.postfixJoined` | ok | PASS, ok |
| `OP.READ.postfixSeparated` | ok | PASS, ok |
| `OP.READ.prefixJoined` | ok | PASS, ok |
| `OP.READ.prefixSeparated` | ok | PASS, ok |
| `OP.TRANSFER.postfixJoined` | ok | PASS, ok |
| `OP.TRANSFER.postfixSeparated` | ok | PASS, ok |
| `OP.TRANSFER.prefixJoined` | ok | PASS, ok |
| `OP.TRANSFER.prefixSeparated` | ok | PASS, ok |
| `OP.CONFIGURE.postfixJoined` | ok | PASS, ok |
| `OP.CONFIGURE.postfixSeparated` | ok | PASS, ok |
| `OP.CONFIGURE.prefixJoined` | ok | PASS, ok |
| `OP.CONFIGURE.prefixSeparated` | ok | PASS, ok |
| `OP.INNER.postfixJoined` | ok | PASS, ok |
| `OP.INNER.postfixSeparated` | ok | PASS, ok |
| `OP.INNER.prefixJoined` | ok | PASS, ok |
| `OP.INNER.prefixSeparated` | ok | PASS, ok |
| `OP.ENTER.postfixJoined` | ok | PASS, ok |
| `OP.ENTER.postfixSeparated` | ok | PASS, ok |
| `OP.ENTER.prefixJoined` | ok | PASS, ok |
| `OP.ENTER.prefixSeparated` | ok | PASS, ok |
| `OP.EXPLICIT.postfixJoined` | ok | PASS, ok |
| `OP.EXPLICIT.postfixSeparated` | ok | PASS, ok |
| `OP.EXPLICIT.prefixJoined` | ok | PASS, ok |
| `OP.EXPLICIT.prefixSeparated` | ok | PASS, ok |
| `DECL.ORDINARY` | ok | PASS, ok |
| `RESOLVE.AMBIG` | binder E_AMBIG [0,7) | PASS, binder E_AMBIG [0,7) |
| `RESOLVE.DENIED` | ok | PASS, permission E_PERMISSION [0,3) |
| `CALL.FIRST` | ok | PASS, ok |
| `CALL.LATER` | ok | PASS, ok |
| `CALL.PAREN-SUM` | ok | PASS, ok |
| `SELECT.postfixJoined` | ok | PASS, ok |
| `SELECT.postfixSeparated` | ok | PASS, ok |
| `SELECT.prefixJoined` | ok | PASS, ok |
| `SELECT.prefixSeparated` | ok | PASS, ok |
| `ORD.PREFIX` | ok | PASS, ok |
| `CALL.LITERAL-POSTFIX` | ok | PASS, ok |
| `SELECT.SCOPED.ASCII.postfixJoined` | ok | PASS, ok |
| `SELECT.SCOPED.UNICODE.postfixJoined` | ok | PASS, ok |
| `SELECT.SCOPED.ASCII.postfixSeparated` | ok | PASS, ok |
| `SELECT.SCOPED.UNICODE.postfixSeparated` | ok | PASS, ok |
| `SELECT.SCOPED.ASCII.prefixJoined` | ok | PASS, ok |
| `SELECT.SCOPED.UNICODE.prefixJoined` | ok | PASS, ok |
| `SELECT.SCOPED.ASCII.prefixSeparated` | ok | PASS, ok |
| `SELECT.SCOPED.UNICODE.prefixSeparated` | ok | PASS, ok |
| `SELECT.SCOPED.PATH-PREFIX` | ok | PASS, ok |
| `SELECT.SCOPED.TWO-ENTER` | ok | PASS, ok |
| `SELECT.PATH-CEILING-DENIED` | ok | PASS, permission E_PERMISSION [8,11) |
| `SELECT.SCOPED.TUT.PRE` | ok | PASS, ok |
| `SELECT.SCOPED.TUT.POST` | ok | PASS, ok |
| `SELECT.SCOPED.ARG.PRE` | ok | PASS, ok |
| `SELECT.SCOPED.ARG.POST` | ok | PASS, ok |
| `CALL.WITH-COMMA` | ok | PASS, ok |
| `CALL.CALLABLE-GRANT-DENIED` | ok | PASS, permission E_PERMISSION [11,15) |
| `BIND.LEGACY-NAMES` | ok | PASS, ok |
| `BIND.CHILD` | ok | PASS, ok |
| `BIND.CHILD-ALIAS` | ok | PASS, ok |
| `BIND.CHILD-ARG` | ok | PASS, ok |
| `BIND.SELF-CHILD` | binder E_CONTEXT [0,2) | ROOT_RESOLVED, binder E_CONTEXT [0,2) |
| `BIND.CHAIN` | ok | PASS, ok |
| `BIND.NO-ENTER` | ok | PASS, permission E_PERMISSION [13,17) |
| `BIND.SECOND-ENTER` | ok | PASS, permission E_PERMISSION [13,17) |
| `BIND.SELF-ESCAPE` | binder E_CONTEXT [8,10) | ROOT_RESOLVED, binder E_CONTEXT [8,10) |
| `BIND.READS` | ok | PASS, ok |
| `BIND.GROUP-LIST` | ok | PASS, ok |
| `BIND.GROUP-SLOTS` | ok | PASS, ok |
| `BIND.ARITY` | binder E_ARITY [12,13) | PASS, binder E_ARITY [12,13) |
| `BIND.TYPE` | binder E_TYPE [7,10) | PASS, binder E_TYPE [7,10) |
| `BIND.GROUP-AMBIG` | declaration E_DUPLICATE | ROOT_RESOLVED, declaration E_DUPLICATE |
| `BIND.GROUP-TRANSFER` | ok | PASS, permission E_PERMISSION [29,32) |
| `BIND.DEST-TRANSFER` | ok | PASS, permission E_PERMISSION [17,18) |
| `BIND.PANEL-CONFIGURE` | ok | PASS, permission E_PERMISSION [17,18) |
| `BIND.ORDINAL` | binder E_INDEX [37,39) | PASS, binder E_INDEX [37,39) |
| `BIND.ROOT-SELF` | binder E_CONTEXT [0,2) | PASS, binder E_CONTEXT [0,2) |
| `BIND.NOT-CALLABLE` | binder E_NOT_CALLABLE [19,22) | PASS, binder E_NOT_CALLABLE [19,22) |
| `BIND.SIGNED-MIN-POSTFIX` | binder E_RANGE [1,20) | PASS, binder E_RANGE [1,20) |
| `BIND.INNER-10` | ok | PASS, ok |
| `BIND.INNER-11` | ok | PASS, ok |
| `BIND.INNER-DEST` | ok | PASS, ok |
| `BIND.INNER-ROWLESS` | ok | PASS, ok |
| `BIND.EXTERNAL` | ok | PASS, ok |
| `BIND.COMBINED` | ok | PASS, ok |
| `BIND.TYPED-BODY` | binder E_TYPE [45,59) | PASS, binder E_TYPE [45,59) |
| `BIND.TYPED-BODY-INT` | ok | PASS, ok |
| `BIND.READ-PARAM` | ok | PASS, ok |
| `BIND.SIBLINGS` | ok | PASS, ok |
| `BIND.SHADOW` | ok | PASS, ok |
| `BIND.ORDINARY` | ok | PASS, ok |
| `BIND.OPERAND-CALLABLE` | ok | PASS, ok |
| `BIND.DIV-ZERO` | binder E_DIV_ZERO [1,2) | PASS, binder E_DIV_ZERO [1,2) |
| `BIND.MIN-DIV` | binder E_RANGE [22,23) | PASS, binder E_RANGE [22,23) |
| `BIND.OVERFLOW` | binder E_RANGE [19,20) | PASS, binder E_RANGE [19,20) |
| `BIND.DEC-OVERFLOW` | binder E_RANGE [0,311) | PASS, binder E_RANGE [0,311) |
| `BIND.EMPTY` | binder E_EMPTY [2,3) | PASS, binder E_EMPTY [2,3) |
| `BIND.MIX` | binder E_TYPE [1,2) | PASS, binder E_TYPE [1,2) |
| `BIND.BAD-SUB` | binder E_TYPE [3,4) | PASS, binder E_TYPE [3,4) |
| `BIND.BAD-MUL` | binder E_TYPE [5,6) | PASS, binder E_TYPE [5,6) |
| `BIND.BAD-DIV` | binder E_TYPE [3,4) | PASS, binder E_TYPE [3,4) |
| `BIND.BAD-NEG` | binder E_TYPE [0,1) | PASS, binder E_TYPE [0,1) |
| `BIND.BAD-NOT` | binder E_TYPE [2,8) | PASS, binder E_TYPE [2,8) |
| `BIND.BAD-BRANCH` | binder E_TYPE [2,5) | PASS, binder E_TYPE [2,5) |
| `BIND.KOMUT-EQ` | binder E_TYPE [22,23) | PASS, binder E_TYPE [22,23) |
| `BIND.INDEX-ZERO` | binder E_INDEX [2,3) | PASS, binder E_INDEX [2,3) |
| `BIND.INDEX-NEGATIVE` | binder E_INDEX [2,4) | PASS, binder E_INDEX [2,4) |
| `BIND.INDEX-TYPE` | binder E_TYPE [2,5) | PASS, binder E_TYPE [2,5) |
| `BIND.EXAMPLE-TRANSFER` | ok | PASS, ok |
| `BIND.EXAMPLE-CONFIGURE` | ok | PASS, ok |
| `BIND.EXAMPLE-INNER-DEST` | ok | PASS, ok |
| `BIND.OPERATOR-SECOND-SPAN` | binder E_DIV_ZERO [9,10) | PASS, binder E_DIV_ZERO [9,10) |
| `BIND.UNSIGNED-OVERFLOW` | binder E_RANGE [0,19) | PASS, binder E_RANGE [0,19) |
| `BIND.BYTE-SIGNATURE` | binder E_TYPE [7,11) | PASS, binder E_TYPE [7,11) |
| `BIND.CHAR-SIGNATURE` | binder E_TYPE [9,12) | PASS, binder E_TYPE [9,12) |
| `BIND.BYTE-CONDITION` | binder E_TYPE [5,8) | PASS, binder E_TYPE [5,8) |
| `BIND.STRING-CONDITION` | binder E_TYPE [4,7) | PASS, binder E_TYPE [4,7) |
| `BIND.COMBINED-GRANT` | ok | PASS, permission E_PERMISSION [0,6) |
| `BIND.TYPE-BEFORE-PERMISSION` | binder E_TYPE [7,11) | PASS, binder E_TYPE [7,11) |
| `BIND.INNER-CALL-GRANT` | ok | PASS, permission E_PERMISSION [19,26) |
| `BIND.INNER-OWNER-GRANT` | ok | PASS, permission E_PERMISSION [6,9) |
| `BIND.INNER-NO-DEST` | binder E_ARITY [10,17) | PASS, binder E_ARITY [10,17) |
| `BIND.MULTIWORD` | ok | PASS, ok |
| `BIND.INDEX-COMPUTED` | ok | PASS, ok |
| `BIND.TURKISH-KEYS` | ok | PASS, ok |
| `BIND.INNER-BORROW-BIND` | ok | PASS, permission E_PERMISSION [23,25) |
| `BIND.READ-ARG` | ok | PASS, ok |
| `BIND.FIVE-SUFFIX` | ok | PASS, ok |
| `BIND.MULTIWORD-AMBIG` | binder E_AMBIG [9,10) | PASS, binder E_AMBIG [9,10) |

The implementation checkpoints before this evidence are `558e39d`
(Binder R1 and ROOT fixture overlay) and `b3846b6` (source signatures
and body parameter effects).
