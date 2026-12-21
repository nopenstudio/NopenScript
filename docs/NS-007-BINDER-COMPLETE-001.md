# NS-007-BINDER-COMPLETE-001 · BLOCKED

Accepted baseline `b7ad10021abcf11597f9ee0a56173ed12b076064` on draft
PR #38. This branch adds a partial production Binder. The protected
normative freeze, ABI, corpus, binary fixtures, NS-PERF-001 and Runtime
retain their accepted bytes.

## Implemented and exercised

- B2 consumes packed Parser productions and the real B1 scope inventory.
  Direct production projection follows ordered families and charges
  variable traversal. Static work includes typed literals, arithmetic,
  cardinality and ordinal checks, index projections, lexical and explicit
  owner lookup, a subset of source and host calls, and source-mapped
  static diagnostics. Grouped LIST and explicit parameter-list shape can
  compete under a single validated host callable.
- B3 runs after static selection. Exact route and tuple permission
  intersections, missing manifest rights, no alias fallback, type-before-
  permission order and borrowed SELF rebinding have exercised production
  paths. Known borrowed values are checked on aggregate escape paths
  covered by the current graph. Runtime obligations stay explicit.
- B4 takes source plus typed declaration, frame and host input. The real
  Lexer, Parser and B1 gate run before B2/B3. B1 shares the already parsed
  graph in this path. The adapter emits a flat source-bearing graph,
  separate static and integrated results and the producing gate for
  diagnostics. A failed or exhausted gate publishes no selected graph.

## Frozen obligations that require a decision

### Root SELF context

The retained language contract says `Kök/alıcısız bu E_CONTEXT` and
defines SELF against an implicit receiver in a callable frame. The
historical migration projects `BIND.SELF-CHILD` as a full v6 source file
`bu daki Yenile.` and `BIND.SELF-ESCAPE` as
`Mehmet: bu daki Yenile.`. It retains their historical `setup.self=screen`.
Neither source includes a callable declaration/body or an implicit
receiver slot. The first oracle requires a child reference and the
second requires permission-stage `E_PERMISSION`. The integrated source
gate reports binder-stage `E_CONTEXT` for both root SELF uses. Attaching
an implicit callable frame to this root source or changing the frozen
migration oracle requires a contract decision.

The separate historical `BIND.INNER-BORROW-BIND` case has a source
callable and an explicit external convention. It now reaches the actual
permission gate and returns `E_PERMISSION` at case.ns [23,25), with no
output graph.

### Host overload identity

`BIND.GROUP-AMBIG` supplies two separate host entities `call:F:0` and
`call:F:1` at the same root key `F`. The required declaration inventory
rejects the two imports with declaration-stage `E_DUPLICATE`, while the
historical oracle requires binder-stage `E_AMBIG`. This is reproduced
for the exact original source and both supplied identities. A separate
production control with one real B1 callable entity declaring both
physical signatures reaches the Binder and reports `E_AMBIG`.
An authoritative representation is needed for a shared overload
spelling with two distinct callable identities. The checkpoint preserves
both the B1 duplicate rule and the frozen fixture.

## Remaining acceptance

The Binder is incomplete. Unresolved areas include complete semantic
evaluation of every packed alternative, some historical metadata shapes,
full typed signatures and effect inference, receiver/lifetime/capture
evidence, alias and dynamic checks, and full field assertions. Ledger
rows report partial observations and unsupported or unverified cases
explicitly. A diagnostic match is credited only for asserted code,
producer and any frozen span. It does not establish unasserted evidence.
No IR or Runtime implementation is included.

## Reproduce

Linux x86-64, .NET SDK 10.0.100, Release and Node.js. The regular focused
command must exit zero. The ledger command exits nonzero while
mandatory observations remain unresolved.

```sh
dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -p:UseSharedCompilation=false -m:1
bash Tests/smoke-compiler.sh
node scripts/generate_v6_grammar.mjs --check
node Tests/Golden/run.mjs check
node Tests/Golden/v6-frontend.mjs --self-bind
node Tests/Golden/v6-declaration.mjs
node Tests/Golden/v6-binder.mjs
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --binder-probes
node Tests/Golden/v6-binder.mjs --ledger
```

The ledger emits per-ID, per-phase observations directly from real
adapter calls. It records asserted expected fields, unmatched fields,
source diagnostics and the actual producing phase. The 50 v6 Binder,
three Permission and 72 historical migration records are enumerated in
both the static and the integrated sections. Reproduce exact rows by
filtering the JSON Lines output by `id`.

## Local verification

- Release build and Compiler smoke passed with zero warnings and errors.
- Generator consistency and six-fixture corpus integrity passed. The
  integrity command ran zero conformance cases.
- SELF 14/14, Parser 10/10, ECTX-001 3/3 and B1 159/159 passed.
- All 21 focused historical diagnostic checks passed, including exact
  SELF [23,25), producer `permission`, null graph and no obligations.
- The Release probes verify grant-independent static selection, exact
  alias isolation, type-before-permission, and the distinct behavior of
  one manifest with multiple signatures versus duplicate B1 entities.

| Local Release probe | Work units / limit | ms | Thread allocation bytes |
| --- | ---: | ---: | ---: |
| 250 flat statements | 88,039 / 5,124,096 | 154.59 | 37,527,736 |
| 500 flat statements | 176,039 / 10,244,096 | 344.47 | 75,114,048 |
| 32 nested scopes | 2,799 / 278,528 | 13.55 | 3,791,248 |
| 1M UTF-16 policy identifier | E_RESOURCE, 39 / 4,096 | 0.52 | 66,768 |
| Same policy repeated | E_RESOURCE, 39 / 4,096 | 0.26 | 66,768 |

These one-shot observations include source byte ownership, Lexer, Parser
and Binder. Work units are B2/B3 units. Both exhaustion runs returned
identical diagnostics and no graph. The flat pair is approximately
2.00× charged Binder work and 2.00× allocation. No throughput or
NS-PERF-001 acceptance is inferred.

Intermediate checkpoints are
`4eb3d9bba91da4cce2c5ef2e4888440e6dc166f5` (production skeleton and
focused tests) and `c7186e3300345f8ad8c5d6cf032db8a08068cb1d`
(route and semantic call paths, output projection and evidence).

## Exact acceptance ledger summary

The command enumerated 125 records in each phase and exited 1.
A matching diagnostic is a code/producer/span check only.

| Group | Static adapter outcomes | Integrated evidence |
| --- | --- | --- |
| binder | 4 diagnostic, 46 ok | 50 BLOCKED |
| permission | 1 diagnostic, 2 ok | 1 BLOCKED, 2 DIAGNOSTIC_MATCH |
| migration | 46 diagnostic, 26 ok | 38 BLOCKED, 34 DIAGNOSTIC_MATCH |

<details>
<summary>Per-ID results</summary>

| ID | Static adapter producer/result | Integrated observation |
| --- | --- | --- |
| `OP.READ.postfixJoined` | ok | BLOCKED, ok |
| `OP.READ.postfixSeparated` | ok | BLOCKED, ok |
| `OP.READ.prefixJoined` | ok | BLOCKED, ok |
| `OP.READ.prefixSeparated` | ok | BLOCKED, ok |
| `OP.TRANSFER.postfixJoined` | ok | BLOCKED, ok |
| `OP.TRANSFER.postfixSeparated` | ok | BLOCKED, ok |
| `OP.TRANSFER.prefixJoined` | ok | BLOCKED, ok |
| `OP.TRANSFER.prefixSeparated` | ok | BLOCKED, ok |
| `OP.CONFIGURE.postfixJoined` | ok | BLOCKED, ok |
| `OP.CONFIGURE.postfixSeparated` | ok | BLOCKED, ok |
| `OP.CONFIGURE.prefixJoined` | ok | BLOCKED, ok |
| `OP.CONFIGURE.prefixSeparated` | ok | BLOCKED, ok |
| `OP.INNER.postfixJoined` | ok | BLOCKED, ok |
| `OP.INNER.postfixSeparated` | ok | BLOCKED, ok |
| `OP.INNER.prefixJoined` | ok | BLOCKED, ok |
| `OP.INNER.prefixSeparated` | ok | BLOCKED, ok |
| `OP.ENTER.postfixJoined` | ok | BLOCKED, ok |
| `OP.ENTER.postfixSeparated` | ok | BLOCKED, ok |
| `OP.ENTER.prefixJoined` | ok | BLOCKED, ok |
| `OP.ENTER.prefixSeparated` | ok | BLOCKED, ok |
| `OP.EXPLICIT.postfixJoined` | ok | BLOCKED, ok |
| `OP.EXPLICIT.postfixSeparated` | ok | BLOCKED, ok |
| `OP.EXPLICIT.prefixJoined` | ok | BLOCKED, ok |
| `OP.EXPLICIT.prefixSeparated` | ok | BLOCKED, ok |
| `DECL.ORDINARY` | ok | BLOCKED, ok |
| `RESOLVE.AMBIG` | binder E_NOT_FOUND [0,10) | BLOCKED, binder E_NOT_FOUND [0,10) |
| `RESOLVE.DENIED` | binder E_NOT_FOUND [0,9) | BLOCKED, binder E_NOT_FOUND [0,9) |
| `CALL.FIRST` | binder E_AMBIG [19,22) | BLOCKED, binder E_AMBIG [19,22) |
| `CALL.LATER` | binder E_AMBIG [24,27) | BLOCKED, binder E_AMBIG [24,27) |
| `CALL.PAREN-SUM` | ok | BLOCKED, ok |
| `SELECT.postfixJoined` | ok | BLOCKED, ok |
| `SELECT.postfixSeparated` | ok | BLOCKED, ok |
| `SELECT.prefixJoined` | ok | BLOCKED, ok |
| `SELECT.prefixSeparated` | ok | BLOCKED, ok |
| `ORD.PREFIX` | ok | BLOCKED, ok |
| `CALL.LITERAL-POSTFIX` | ok | BLOCKED, ok |
| `SELECT.SCOPED.ASCII.postfixJoined` | ok | BLOCKED, ok |
| `SELECT.SCOPED.UNICODE.postfixJoined` | ok | BLOCKED, ok |
| `SELECT.SCOPED.ASCII.postfixSeparated` | ok | BLOCKED, ok |
| `SELECT.SCOPED.UNICODE.postfixSeparated` | ok | BLOCKED, ok |
| `SELECT.SCOPED.ASCII.prefixJoined` | ok | BLOCKED, ok |
| `SELECT.SCOPED.UNICODE.prefixJoined` | ok | BLOCKED, ok |
| `SELECT.SCOPED.ASCII.prefixSeparated` | ok | BLOCKED, ok |
| `SELECT.SCOPED.UNICODE.prefixSeparated` | ok | BLOCKED, ok |
| `SELECT.SCOPED.PATH-PREFIX` | ok | BLOCKED, ok |
| `SELECT.SCOPED.TWO-ENTER` | ok | BLOCKED, ok |
| `SELECT.PATH-CEILING-DENIED` | ok | DIAGNOSTIC_MATCH, permission E_PERMISSION [8,11) |
| `SELECT.SCOPED.TUT.PRE` | ok | BLOCKED, permission E_PERMISSION [10,13) |
| `SELECT.SCOPED.TUT.POST` | ok | BLOCKED, permission E_PERMISSION [18,21) |
| `SELECT.SCOPED.ARG.PRE` | ok | BLOCKED, permission E_PERMISSION [19,22) |
| `SELECT.SCOPED.ARG.POST` | ok | BLOCKED, permission E_PERMISSION [28,31) |
| `CALL.WITH-COMMA` | binder E_AMBIG [25,27) | BLOCKED, binder E_AMBIG [25,27) |
| `CALL.CALLABLE-GRANT-DENIED` | ok | DIAGNOSTIC_MATCH, permission E_PERMISSION [11,15) |
| `BIND.LEGACY-NAMES` | ok | BLOCKED, ok |
| `BIND.CHILD` | binder E_NOT_FOUND [0,16) | BLOCKED, binder E_NOT_FOUND [0,16) |
| `BIND.CHILD-ALIAS` | binder E_NOT_FOUND [8,24) | BLOCKED, binder E_NOT_FOUND [8,24) |
| `BIND.CHILD-ARG` | binder E_NOT_FOUND [0,30) | BLOCKED, binder E_NOT_FOUND [0,30) |
| `BIND.SELF-CHILD` | binder E_CONTEXT [0,2) | BLOCKED, binder E_CONTEXT [0,2) |
| `BIND.CHAIN` | binder E_NOT_FOUND [0,24) | BLOCKED, binder E_NOT_FOUND [0,24) |
| `BIND.NO-ENTER` | binder E_NOT_FOUND [8,24) | BLOCKED, binder E_NOT_FOUND [8,24) |
| `BIND.SECOND-ENTER` | binder E_NOT_FOUND [0,24) | BLOCKED, binder E_NOT_FOUND [0,24) |
| `BIND.SELF-ESCAPE` | binder E_CONTEXT [8,10) | BLOCKED, binder E_CONTEXT [8,10) |
| `BIND.READS` | binder E_NOT_FOUND [0,17) | BLOCKED, binder E_NOT_FOUND [0,17) |
| `BIND.GROUP-LIST` | ok | BLOCKED, ok |
| `BIND.GROUP-SLOTS` | ok | BLOCKED, ok |
| `BIND.ARITY` | binder E_ARITY [12,13) | DIAGNOSTIC_MATCH, binder E_ARITY [12,13) |
| `BIND.TYPE` | binder E_TYPE [7,10) | DIAGNOSTIC_MATCH, binder E_TYPE [7,10) |
| `BIND.GROUP-AMBIG` | declaration E_DUPLICATE | BLOCKED, declaration E_DUPLICATE |
| `BIND.GROUP-TRANSFER` | ok | DIAGNOSTIC_MATCH, permission E_PERMISSION [29,32) |
| `BIND.DEST-TRANSFER` | ok | DIAGNOSTIC_MATCH, permission E_PERMISSION [17,18) |
| `BIND.PANEL-CONFIGURE` | ok | DIAGNOSTIC_MATCH, permission E_PERMISSION [17,18) |
| `BIND.ORDINAL` | binder E_INDEX [37,39) | DIAGNOSTIC_MATCH, binder E_INDEX [37,39) |
| `BIND.ROOT-SELF` | binder E_CONTEXT [0,2) | DIAGNOSTIC_MATCH, binder E_CONTEXT [0,2) |
| `BIND.NOT-CALLABLE` | binder E_NOT_CALLABLE [19,22) | DIAGNOSTIC_MATCH, binder E_NOT_CALLABLE [19,22) |
| `BIND.SIGNED-MIN-POSTFIX` | binder E_RANGE [1,20) | DIAGNOSTIC_MATCH, binder E_RANGE [1,20) |
| `BIND.INNER-10` | ok | BLOCKED, ok |
| `BIND.INNER-11` | ok | BLOCKED, ok |
| `BIND.INNER-DEST` | ok | BLOCKED, ok |
| `BIND.INNER-ROWLESS` | ok | BLOCKED, ok |
| `BIND.EXTERNAL` | ok | BLOCKED, ok |
| `BIND.COMBINED` | ok | BLOCKED, ok |
| `BIND.TYPED-BODY` | binder E_BINDER_UNSUPPORTED [30,44) | BLOCKED, binder E_BINDER_UNSUPPORTED [30,44) |
| `BIND.TYPED-BODY-INT` | binder E_BINDER_UNSUPPORTED [34,48) | BLOCKED, binder E_BINDER_UNSUPPORTED [34,48) |
| `BIND.READ-PARAM` | ok | BLOCKED, ok |
| `BIND.SIBLINGS` | ok | BLOCKED, ok |
| `BIND.SHADOW` | ok | BLOCKED, ok |
| `BIND.ORDINARY` | ok | BLOCKED, ok |
| `BIND.OPERAND-CALLABLE` | ok | BLOCKED, ok |
| `BIND.DIV-ZERO` | binder E_DIV_ZERO [1,2) | DIAGNOSTIC_MATCH, binder E_DIV_ZERO [1,2) |
| `BIND.MIN-DIV` | binder E_RANGE [22,23) | DIAGNOSTIC_MATCH, binder E_RANGE [22,23) |
| `BIND.OVERFLOW` | binder E_RANGE [19,20) | DIAGNOSTIC_MATCH, binder E_RANGE [19,20) |
| `BIND.DEC-OVERFLOW` | binder E_RANGE [0,311) | DIAGNOSTIC_MATCH, binder E_RANGE [0,311) |
| `BIND.EMPTY` | binder E_EMPTY [2,3) | DIAGNOSTIC_MATCH, binder E_EMPTY [2,3) |
| `BIND.MIX` | binder E_TYPE [1,2) | DIAGNOSTIC_MATCH, binder E_TYPE [1,2) |
| `BIND.BAD-SUB` | binder E_TYPE [3,4) | DIAGNOSTIC_MATCH, binder E_TYPE [3,4) |
| `BIND.BAD-MUL` | binder E_TYPE [5,6) | DIAGNOSTIC_MATCH, binder E_TYPE [5,6) |
| `BIND.BAD-DIV` | binder E_TYPE [3,4) | DIAGNOSTIC_MATCH, binder E_TYPE [3,4) |
| `BIND.BAD-NEG` | binder E_TYPE [0,1) | DIAGNOSTIC_MATCH, binder E_TYPE [0,1) |
| `BIND.BAD-NOT` | binder E_TYPE [2,8) | DIAGNOSTIC_MATCH, binder E_TYPE [2,8) |
| `BIND.BAD-BRANCH` | binder E_TYPE [2,5) | DIAGNOSTIC_MATCH, binder E_TYPE [2,5) |
| `BIND.KOMUT-EQ` | binder E_TYPE [22,23) | DIAGNOSTIC_MATCH, binder E_TYPE [22,23) |
| `BIND.INDEX-ZERO` | binder E_NOT_FOUND [0,1) | BLOCKED, binder E_NOT_FOUND [0,1) |
| `BIND.INDEX-NEGATIVE` | binder E_NOT_FOUND [0,1) | BLOCKED, binder E_NOT_FOUND [0,1) |
| `BIND.INDEX-TYPE` | binder E_NOT_FOUND [0,1) | BLOCKED, binder E_NOT_FOUND [0,1) |
| `BIND.EXAMPLE-TRANSFER` | ok | BLOCKED, ok |
| `BIND.EXAMPLE-CONFIGURE` | ok | BLOCKED, ok |
| `BIND.EXAMPLE-INNER-DEST` | ok | BLOCKED, ok |
| `BIND.OPERATOR-SECOND-SPAN` | binder E_DIV_ZERO [9,10) | DIAGNOSTIC_MATCH, binder E_DIV_ZERO [9,10) |
| `BIND.UNSIGNED-OVERFLOW` | binder E_RANGE [0,19) | DIAGNOSTIC_MATCH, binder E_RANGE [0,19) |
| `BIND.BYTE-SIGNATURE` | binder E_TYPE [7,11) | DIAGNOSTIC_MATCH, binder E_TYPE [7,11) |
| `BIND.CHAR-SIGNATURE` | binder E_TYPE [9,12) | DIAGNOSTIC_MATCH, binder E_TYPE [9,12) |
| `BIND.BYTE-CONDITION` | binder E_TYPE [5,8) | DIAGNOSTIC_MATCH, binder E_TYPE [5,8) |
| `BIND.STRING-CONDITION` | binder E_TYPE [4,7) | DIAGNOSTIC_MATCH, binder E_TYPE [4,7) |
| `BIND.COMBINED-GRANT` | ok | DIAGNOSTIC_MATCH, permission E_PERMISSION [0,6) |
| `BIND.TYPE-BEFORE-PERMISSION` | binder E_TYPE [7,11) | DIAGNOSTIC_MATCH, binder E_TYPE [7,11) |
| `BIND.INNER-CALL-GRANT` | ok | DIAGNOSTIC_MATCH, permission E_PERMISSION [19,26) |
| `BIND.INNER-OWNER-GRANT` | ok | DIAGNOSTIC_MATCH, permission E_PERMISSION [6,9) |
| `BIND.INNER-NO-DEST` | binder E_ARITY [10,17) | DIAGNOSTIC_MATCH, binder E_ARITY [10,17) |
| `BIND.MULTIWORD` | ok | BLOCKED, ok |
| `BIND.INDEX-COMPUTED` | binder E_NOT_FOUND [0,1) | BLOCKED, binder E_NOT_FOUND [0,1) |
| `BIND.TURKISH-KEYS` | ok | BLOCKED, ok |
| `BIND.INNER-BORROW-BIND` | ok | DIAGNOSTIC_MATCH, permission E_PERMISSION [23,25) |
| `BIND.READ-ARG` | binder E_AMBIG [9,13) | BLOCKED, binder E_AMBIG [9,13) |
| `BIND.FIVE-SUFFIX` | binder E_AMBIG [32,34) | BLOCKED, binder E_AMBIG [32,34) |
| `BIND.MULTIWORD-AMBIG` | binder E_NOT_FOUND [0,14) | BLOCKED, binder E_NOT_FOUND [0,14) |

</details>
