# NS-007-B1-V6-DECLARATION-001 · v6.0 declaration gate

[Management order #35](https://github.com/nopenstudio/NopenScript/issues/35) · [Accepted frontend baseline 0593c8c](https://github.com/nopenstudio/NopenScript/commit/0593c8cb65efdba13e455102ce286ad4c588839e) · [Frozen specification 816b82c](https://github.com/nopenstudio/NopenScript/commit/816b82cbf65a660af66de68844f3fa17b1737996)

## Production entry

`Nopen.Compiler.Declarations.V6DeclarationGate.Analyze(LexedSource, V6DeclarationInput)`
requires an explicitly versioned V60 token stream. The gate invokes the
production Parser and consumes its source-bearing packed graph. There is
no source reparser. The existing JSON adapter accepts protocol 1 and stage
`declaration` with a typed `project` input. Source decode, Lexer and Parser
failures retain their actual producers. Declaration diagnostics have
machine-readable source or package locators, exact half-open byte and scalar
positions, related locations and canonical keys. Scope, declaration, signature and parameter JSON locations use the same sourceId and [byte,line,scalar] convention.

Each packed traversal follows reachable family edges with a bounded
visited set. The declaration production fixes the name MACRO, signature
and body boundaries. A signature is paired with the body from its own
declaration node. Each comma-delimited type span is kept in source order.
The gate neither selects a use-site alternative nor expands alternative
products. Block bodies open lexical scopes. Object bodies additionally
establish qualified ownership. Callable bodies have a lexical parent and
their declaration has a signature identity. An imported owner scope has
an explicit owner symbol and a null source body span. Qualified project
paths traverse scope-local keys from the module root, so a private lexical
scope does not become an externally reachable owner.

The gate registers declared names, built-in/nominal types, callables and
imports before projecting known Bind slots. Rebinding a known slot leaves
its symbol identity unchanged. Visible lookup resolves the nearest lexical
key. Imported aliases for one entity have different symbol IDs and can
conflict. Project mode and insertion/owner metadata are explicit. Source
ranges must come from an actual source locator. Corpus metadata without a
source location uses logical package references such as the provider/export
or the identified fixture alias entry. The gate validates .nt mappings to
core tokens, applies no alias token rewriting, and performs no grant
selection, module file discovery or native linking.

## Bounded work

The declaration budget is 4,096 units per token or project record,
including EOF, with a 4,096 minimum and 16,000,000 ceiling. The preexisting
frontend budgets apply independently. Declaration work counts packed
nodes and edges, key and source traversal in 32-byte or UTF-16 blocks,
lexical lookup steps, owner path construction, ordering and published
records. A scope compares its own insertion keys against indexed visible
keys. For each fixed role spelling, four forward probes and at most two
matched reverse edge probes cover either insertion order. Lookup borrows
UTF-16 spans, with a pooled buffer for long forward candidates. The gate
does not rebuild a visible-name table at each insertion. Inherited
lookups have a depth cost, which is charged for each visited scope. A
failed budget returns deterministic `E_RESOURCE` with no partial scope
result. Source decode, initial Lexer storage and JSON serialization remain
separate boundaries.

## Reproduction

```sh
node scripts/generate_v6_grammar.mjs --check
dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -m:1
bash Tests/smoke-compiler.sh
node Tests/Golden/run.mjs check
node Tests/Golden/v6-declaration.mjs
node Tests/Golden/v6-frontend.mjs --parser-only
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --declaration-probes
```

Release used .NET SDK 10.0.100 on Linux 6.18.64 x86-64, Xeon Platinum
8573C. The build had zero warnings and errors. Smoke and corpus integrity
passed. The focused run returned 15/15 v6 declaration, 4/4 migrated
historical declaration and 49/49 targeted controls. The accepted
frontend recheck passed 10/10 Parser cases and 3/3 ECTX-001 controls. Its
Parser-specific runner still reports declaration outcomes as outside its
slice. The B1 runner reports each actual result and exits nonzero for
failure, unsupported output or a missing selected record. Fifty v6 Binder
and three permission cases remain PENDING for separately authorized gates.

## Production observations

| Mandatory case | Observed result | Primary UTF-8 bytes | Related declaration or locator |
| --- | --- | --- | --- |
| `DECL.POSTFIX.ORDER-A` | E_OPERATOR_CONFLICT | [27,32) | arab [10,14) |
| `DECL.POSTFIX.ORDER-B` | E_OPERATOR_CONFLICT | [10,15) | arab [28,32) |
| `DECL.PREFIX` | E_OPERATOR_CONFLICT | [28,36) | ekran [10,15) |
| `DECL.POSTFIX.READ` | E_OPERATOR_CONFLICT | [10,18) | ekran [31,36) |
| `DECL.NFC` | E_OPERATOR_CONFLICT | [29,37) | güç [10,16) |
| `DECL.TURKISH` | E_OPERATOR_CONFLICT | [28,35) | ışık [10,15) |
| `DECL.CHILD` | E_OPERATOR_CONFLICT | [48,56) | ekran [30,35) |
| `DECL.SIBLINGS` | scope graph OK | — | — |
| `DECL.SHADOW` | E_OPERATOR_CONFLICT | [46,51) | arab [29,33) |
| `DECL.IMPORT` | E_OPERATOR_CONFLICT | [10,18) | display/ConsolePanel |
| `DECL.ALIAS` | E_ALIAS | package | ekran [10,15) |
| `DECL.SEPARATED` | E_OPERATOR_CONFLICT | [28,37) | ekran [10,15) |
| `DECL.DISTINCT-OWNER` | scope graph OK | — | — |
| `DECL.NT-ILE-ALIAS` | E_ALIAS | package | — |
| `DECL.SAME-KEY-DUPLICATE` | E_DUPLICATE | [23,26) | x [10,11) |
| `BIND.DUPLICATE` | E_DUPLICATE | [23,26) | x [10,11) |
| `BIND.BUILTIN-REDECLARE` | E_DUPLICATE | [14,21) | nopen:v6.0/builtins |
| `BIND.NFC-DUP` | E_DUPLICATE | [27,35) | güç [10,15) |
| `BIND.QUALIFIED-OLD-ALIAS` | E_ALIAS | package | — |

49 focused controls passed. Exact IDs appear below.

```text
Read/prefix-joined
Read/prefix-separated
Read/postfix-joined
Read/postfix-separated
Transfer/prefix-joined
Transfer/prefix-separated
Transfer/postfix-joined
Transfer/postfix-separated
Configure/prefix-joined
Configure/prefix-separated
Configure/postfix-joined
Configure/postfix-separated
Inner/prefix-joined
Inner/prefix-separated
Inner/postfix-joined
Inner/postfix-separated
Enter/prefix-joined
Enter/prefix-separated
Enter/postfix-joined
Enter/postfix-separated
Explicit/prefix-joined
Explicit/prefix-separated
Explicit/postfix-joined
Explicit/postfix-separated
lone-rolelike
outer-visible
same-key-shadows
bind-slot-preknown
signature-and-scope
same-entity-forward
same-entity-reverse
qualified-import-Arab
qualified-import-Araba
bind-reuses-import
valid-alias-key
reserved-alias-"ile"
reserved-alias-"daki"
reserved-alias-"+"
reserved-alias-"satır\nsonu"
scoped-alias
diagnostic-order
unicode-horizontal
grant-independent-0
grant-independent-1023
identity-and-order-stable
bad-owner-is-not-root
qualified-package-owner
lexical-owner-not-externally-qualified
nested-built-in-reserved
```

## Release probes

Inputs and repeat conditions are fixed in `DeclarationChecks.cs`. Times and current-thread allocation bytes include the production Parser and declaration gate on an already-lexed source. Work counters are declaration work only. This is focused evidence for deterministic bounds and scaling. It does not establish a performance target or NS-PERF-001 acceptance.

```text
warmup: OK, 411/16384 work units, 64.23 ms, 199808 thread allocation bytes
250 declarations: OK, 92799/3076096 work units, 49.22 ms, 15303312 thread allocation bytes
500 declarations: OK, 186049/6148096 work units, 106.28 ms, 30564768 thread allocation bytes
32 nested scopes: OK, 531385/1495040 work units, 38.72 ms, 9657632 thread allocation bytes
200 role-like names: OK, 74649/2461696 work units, 40.74 ms, 12312432 thread allocation bytes
oversized import projection: E_RESOURCE, 8009/8192 work units, 3.27 ms, 109752 thread allocation bytes
repeated oversized import projection: E_RESOURCE, 8009/8192 work units, 4.96 ms, 109584 thread allocation bytes
```

## Preserved baseline

The seven frozen v6 files compared equal to commit `816b82cbf65a660af66de68844f3fa17b1737996`. The 231 historical cases, 84 v6 cases, six binary fixtures, ABI v1.0/v1.1 and NS-PERF-001 match the accepted frontend. The frontend grammar and runtime code also compare equal. Shared scanner changes expose the existing spelling table and the unchanged six-code-unit maximum to the declaration gate.

SHA-256 evidence for preserved inputs and changed source files follows.

```text
a68378f5fb2d674716877161e91cf87293fff97b1062d9808ffab317cf4d5c0d  Tests/Golden/corpus.json
0d9b70088ac7dfd06825908c86bd5ee989899a521eba127ccb619adc228d4048  Tests/Golden/v6.0/candidates.json
490a7245b71c9f191b09608819f94cda069e22e08d281aaf366275aa05e8a4ce  Tests/Golden/fixtures/demo.app
1ed30386e82d6de6456cd48f0436f4537677e8965cb5e184a73e024b81ddbf8b  Tests/Golden/fixtures/demo.nbl
58226099521a8518eb8407002cef3d00bf7eef21caf82430de43dec56f164059  Tests/Golden/fixtures/demo.npm2
7123e1f423731bc4234198a29432b22b5f2742a0edd60295b89b5ef2accd8c94  Tests/Golden/fixtures/param.bin
9e73d4a825c969e21fee353fe7c63921339f5973a7716c96ac2a604484b240bf  Tests/Golden/fixtures/row-code.bin
1be2f3bf9fef3623d58b9336324e5a64918180cc6e6a2ba59db63c7b38eee00b  Tests/Golden/fixtures/sig.bin
04c8a5c348bedb9feefb33cb747541a4361d1b0ab2d0cda6913941bb8aa6b4b5  Tests/Golden/performance.json
8a5dc666965dc52e8c52da770af327930b8c5dcd95945738b47cd19596129d59  Compiler/Declarations/V6DeclarationCollection.cs
898420e9c0d91e76f18a5de1c8bd3284f33a5a3a4aea6b07fc4bc827a178f89e  Compiler/Declarations/V6DeclarationGate.cs
0b5e7b9c69c5bdbc0fc534c43771b784da7eecf206b8222cf62932ed2879ea07  Compiler/Declarations/V6DeclarationSyntax.cs
d23cc39e910b8f36bcc1ab14352d8b4852e74875a2fbdf989eb813777552ab90  Compiler/Declarations/V6DeclarationValidation.cs
28ca1a28e345a77f0aca58a55f35e4837e207985658b583aedcc320fb1835927  Compiler/Syntax/V60/SourceCategories.cs
add9972a9cfb3f18ff962ab552a6b26e3be348c34f53baa430934e2d202d8f4a  Compiler/Syntax/V60/V6Syntax.cs
169ec6e4132c4ba82a7ca58bbae5e7faaeb2cf9d99d8d43f9abdc9cb101ff885  Tests/Golden/V6Frontend/Program.cs
429e16bb9a4b1361a1c84438533a148f51b51019cb29eb470e82de5587d87162  Tests/Golden/V6Frontend/DeclarationChecks.cs
5a007f9bd2c92db333e42b21efb2ae3afccf2419d9cdb816d2f5f871db519e73  Tests/Golden/v6-declaration.mjs
```
