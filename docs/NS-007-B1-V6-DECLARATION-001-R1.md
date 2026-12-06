# NS-007-B1-V6-DECLARATION-001-R1 · Typed metadata and bounded work

[Management order](https://github.com/nopenstudio/NopenScript/pull/36#issuecomment-7453247815) · [Independent FAIL/HOLD](https://github.com/nopenstudio/NopenScript/pull/36#issuecomment-7453187393) · [Exact pre-R1 HEAD](https://github.com/nopenstudio/NopenScript/commit/c76c90b5a5721cea7b34831b86840c0240caa4d5)

## Production API

`V6DeclarationGate.Analyze` validates typed project metadata before
Parser invocation, scope collection, registration or lookup. The module
and source IDs, import entity ID, package references and external
provider references require nonblank strings. IDs retain their exact
spellings. Owner paths require a list of valid single name segments.
The gate canonicalizes those segments once. An empty path refers to the
root. Valid but unresolved owner paths still produce the existing
`E_ALIAS` language diagnostic at a verified location.

Each locator is either a source ID with a complete original span or a
package reference without a span. Byte offsets must be nonnegative and
ordered. Line and scalar coordinates are one-based and ordered, with
identical coordinates required for a zero-byte range. A range in the
current source is checked against its original bytes. The local lookup
rejects UTF-8 interiors, BOM interiors and the middle of a CRLF. A
range covering the complete initial BOM can have two byte offsets at
the same scalar position.

`V6DeclarationLocation.TrustedExternalSource` is a host assertion with
a nonblank `ProviderRef`. The caller must obtain the coordinates from
a trusted source-map provider. The gate checks their structural
consistency and preserves the provider reference; it does not fetch or
inspect external bytes. Use a package locator when verified external
coordinates are unavailable. The adapter JSON is a test host, so a
provider reference in that JSON is not network authentication. The
project arrays are stable indexed collections for the duration of a call.

Malformed records throw `V6DeclarationMetadataException`, a typed
`ArgumentException` with the affected field path in `ParamName`.
The test adapter returns `status: "invalid-input"` and
`error.kind: "invalid-declaration-metadata"`. It publishes neither a
scope table nor a Nopen diagnostic for that outcome. Language syntax and
declaration failures keep their existing producer and frozen oracles.

## Work accounting

The gate validates and charges metadata strings before traversal.
A local range lookup charges one full source pass per gate call for
the lazy line index. Each lookup then pays for its search and actual
line prefix before decoding that prefix. This charge is deterministic
even when the caller has previously populated the source's lazy index.
The public legacy source-position API retains its existing behavior,
including its CRLF interior mapping. The stricter method is scoped to
metadata.

The indexed four-forward/two-reverse algorithm is unchanged. The role
conflict set now hashes two bounded scalar declaration indexes and a
fixed spelling from the existing operator table. Owner-scope indexing
uses scalar indexes as well. Deduplication distinguishes individually
inserted names for the same provider entity, lexical shadows and
qualified owners. The gate charges metadata normalization, key and
owner traversal, name lookup and ID formatting, sort work, and output
bookkeeping for symbol paths, identities, locations and related
diagnostics. Source decoding, Lexer input and JSON serialization remain
outside the declaration budget.

The 4,096-unit minimum, 4,096 per lexical token or metadata record and
16,000,000-unit ceiling are unchanged. Variable work uses 32-byte or
32-UTF-16-code-unit blocks. Exhaustion produces deterministic
`E_RESOURCE` with an empty scope result. The resource diagnostic uses
an existing source location after source ID validation, or a fixed
package locator when even validating the current source identity would
exceed the budget.

## Reproduction and acceptance

Local .NET SDK 10.0.100, Linux 6.18.64 x86-64, Xeon Platinum 8573C.
Release built with zero warnings and errors. The smoke, generated
grammar and corpus integrity checks passed.

```sh
node scripts/generate_v6_grammar.mjs --check
dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -m:1
bash Tests/smoke-compiler.sh
node Tests/Golden/run.mjs check
node Tests/Golden/v6-declaration.mjs
node Tests/Golden/v6-frontend.mjs --parser-only
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --declaration-metadata-probes
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --declaration-probes
```

Actual Release results were 15/15 frozen v6 declarations, 4/4 migrated
historical declarations, 49/49 existing B1 controls and 58/58 new
metadata controls. The affected frontend integration reran 10/10 Parser
and 3/3 ECTX-001. The new targeted legacy probe checked public
`GetPosition` and V051 Lexer ranges, including BOM, CRLF, astral
scalars, EOF, invalid boundaries and the malformed UTF-8 diagnostic
range. No broad legacy replay was performed. Other historical
frontend evidence remains at its accepted checkpoint.

The earlier zero/full fixture grants are projected to identical
grant-free declaration inputs. The controls demonstrate that the
declaration API does not depend on grants. They do not execute two
different semantic permission states. The 50 Binder and three
permission outcomes remain PENDING for later slices.

## Before/after production observations

The worker ran the same focused harness cases against the pre-R1
production gate at `c76c90b` and the corrected Release gate. The
reviewer's counterexamples were independently reported as static
findings. Times are one-shot local observations. Allocations are bytes
on the current thread. Neither value establishes a performance target.

| Probe | Pre-R1 status and units | R1 status and units | Pre-R1 ms / bytes | R1 ms / bytes |
| --- | --- | --- | ---: | ---: |
| Malformed conflicting Arab origin | E_OPERATOR_CONFLICT, 679/12,288 | invalid-input, field `project.imports[0].origin.span` | 1.173 / 61,976 | 0.121 / 1,512 |
| Two root imports with shared 1M-code-unit identity | E_OPERATOR_CONFLICT, 679/12,288 | E_RESOURCE, 4/12,288 | 4.122 / 61,888 | 0.053 / 1,432 |
| Repeated long shared identity | E_OPERATOR_CONFLICT, 679/12,288 | E_RESOURCE, 4/12,288 | 4.628 / 61,888 | 0.011 / 1,384 |
| 1M-code-unit module | E_RESOURCE, 1/4,096 | E_RESOURCE, 1/4,096 | 0.714 / 50,352 | 0.025 / 1,112 |
| 1M-code-unit package locator | OK, 360/8,192 | E_RESOURCE, 6/8,192 | 0.507 / 60,800 | 0.014 / 1,624 |
| 1M-code-unit external source locator | OK, 360/8,192 | E_RESOURCE, 6/8,192 | 0.272 / 60,776 | 0.014 / 1,624 |
| 1M-code-unit owner segment | E_RESOURCE, 40/8,192 | E_RESOURCE, 8/8,192 | 0.596 / 59,752 | 0.124 / 1,952 |

Pre-R1 the malformed import published original bytes `[-9,-4)`
and zero line/column in the related source location. R1 returned only
the typed rejection. Its proper Unicode/CRLF control instead reported
a primary source span `[29,34)` in line two, related `[13,15)`
for the two-byte scalar and related insertion `[17,19)` spanning the
complete CRLF. The valid trusted external control preserved
`remote.ns [57,63)` with explicit provider provenance and a separate
source-less package insertion locator.

The two corrected long-identity runs returned the same complete
budget diagnostic at real source `[0,0)` and the same work counter,
with no scopes. Additional probes exhausted at 10,140/12,288 units
during scope publication for two 100,000-code-unit IDs, at 8/8,192
for a 1M-code-unit provider reference, at 8/8,192 before indexing a
400,000-byte local source, and at 8,204/12,288 while processing a local
prefix on a 131,072-byte line. The separate current-source-ID probe
exhausted at 0/4,096 and used the fixed package locator.

## Prior and corrected scaling controls

Pre-R1

```text
warmup: OK, 411/16384 work units, 63.16 ms, 206000 thread allocation bytes
250 declarations: OK, 92799/3076096 work units, 51.46 ms, 15303312 thread allocation bytes
500 declarations: OK, 186049/6148096 work units, 90.11 ms, 30564768 thread allocation bytes
32 nested scopes: OK, 531385/1495040 work units, 39.95 ms, 9657632 thread allocation bytes
200 role-like names: OK, 74649/2461696 work units, 37.08 ms, 12312432 thread allocation bytes
oversized import projection: E_RESOURCE, 8009/8192 work units, 3.29 ms, 109752 thread allocation bytes
repeated oversized import projection: E_RESOURCE, 8009/8192 work units, 3.94 ms, 109584 thread allocation bytes
```

R1

```text
warmup: OK, 487/16384 work units, 62.41 ms, 206552 thread allocation bytes
250 declarations: OK, 94867/3076096 work units, 64.31 ms, 15317784 thread allocation bytes
500 declarations: OK, 190117/6148096 work units, 90.05 ms, 30593240 thread allocation bytes
32 nested scopes: OK, 535517/1495040 work units, 39.69 ms, 9663704 thread allocation bytes
200 role-like names: OK, 76317/2461696 work units, 34.71 ms, 12324104 thread allocation bytes
oversized import projection: E_RESOURCE, 8015/8192 work units, 3.52 ms, 110904 thread allocation bytes
repeated oversized import projection: E_RESOURCE, 8015/8192 work units, 3.85 ms, 110736 thread allocation bytes
```

## Per-case metadata results

| Case | Expected boundary outcome or diagnostic |
| --- | --- |
| `R1.entity-id-null` | `project.imports[0].entityId` |
| `R1.entity-id-empty` | `project.imports[0].entityId` |
| `R1.entity-id-whitespace` | `project.imports[0].entityId` |
| `R1.module-id-null` | `project.moduleId` |
| `R1.module-id-empty` | `project.moduleId` |
| `R1.module-id-whitespace` | `project.moduleId` |
| `R1.null-import` | `project.imports[0]` |
| `R1.null-alias` | `project.aliases[0]` |
| `R1.null-import-array` | `project.imports` |
| `R1.null-alias-array` | `project.aliases` |
| `R1.invalid-import-kind` | `project.imports[0].kind` |
| `R1.null-import-origin` | `project.imports[0].origin` |
| `R1.whitespace-local-name` | `project.imports[0].localName` |
| `R1.import-owner-null` | `project.imports[0].ownerPath` |
| `R1.import-owner-null-entry` | `project.imports[0].ownerPath[0]` |
| `R1.import-owner-blank-entry` | `project.imports[0].ownerPath[0]` |
| `R1.import-owner-dotted-entry` | `project.imports[0].ownerPath[0]` |
| `R1.import-owner-bad-boundary` | `project.imports[0].ownerPath[0]` |
| `R1.alias-owner-null-entry` | `project.aliases[0].ownerPath[0]` |
| `R1.alias-blank-terminal` | `project.aliases[0].terminal` |
| `R1.alias-null-location` | `project.aliases[0].insertion` |
| `R1.alias-malformed-location` | `project.aliases[0].insertion.span` |
| `R1.import-malformed-insertion` | `project.imports[0].insertion.span` |
| `R1.malformed-nonconflicting` | `project.imports[0].origin.span` |
| `R1.locator-byte-negative` | `project.imports[0].origin.span` |
| `R1.locator-byte-reversed` | `project.imports[0].origin.span` |
| `R1.locator-line-zero` | `project.imports[0].origin.span` |
| `R1.locator-column-zero` | `project.imports[0].origin.span` |
| `R1.locator-line-reversed` | `project.imports[0].origin.span` |
| `R1.locator-column-reversed` | `project.imports[0].origin.span` |
| `R1.locator-zero-width-inconsistent` | `project.imports[0].origin.span` |
| `R1.locator-empty-source` | `project.imports[0].origin.sourceId` |
| `R1.locator-blank-source` | `project.imports[0].origin.sourceId` |
| `R1.locator-span-without-source` | `project.imports[0].origin` |
| `R1.locator-source-without-span` | `project.imports[0].origin` |
| `R1.locator-mixed-fields` | `project.imports[0].origin` |
| `R1.locator-missing-fields` | `project.imports[0].origin.packageRef` |
| `R1.locator-blank-package` | `project.imports[0].origin.packageRef` |
| `R1.locator-local-provider` | `project.imports[0].origin.providerRef` |
| `R1.locator-local-out-of-bounds` | `project.imports[0].origin.span.end` |
| `R1.locator-local-inside-utf8` | `project.imports[0].origin.span.end` |
| `R1.locator-local-inside-bom` | `project.imports[0].origin.span.start` |
| `R1.locator-local-inside-crlf` | `project.imports[0].origin.span.start` |
| `R1.locator-local-wrong-column` | `project.imports[0].origin.span.start` |
| `R1.locator-local-wrong-line` | `project.imports[0].origin.span.end` |
| `R1.locator-external-missing-provider` | `project.imports[0].origin.providerRef` |
| `R1.locator-external-blank-provider` | `project.imports[0].origin.providerRef` |
| `R1.locator-package-with-provider` | `project.imports[0].origin` |
| `R1.locator-external-impossible-line-width` | `project.imports[0].origin.span` |
| `R1.locator-external-impossible-column-width` | `project.imports[0].origin.span` |
| `R1.locator-external-inconsistent-same-coordinates` | `project.imports[0].origin.span` |
| `R1.local-bom-unicode-crlf-conflict` | `E_OPERATOR_CONFLICT` |
| `R1.local-bom-verified-span` | `E_OPERATOR_CONFLICT` |
| `R1.external-provider-and-package` | `E_OPERATOR_CONFLICT` |
| `R1.alias-valid-local-insertion` | `E_ALIAS` |
| `R1.primary-source-id-null` | `sourceId` |
| `R1.primary-source-id-empty` | `sourceId` |
| `R1.primary-source-id-whitespace` | `sourceId` |

The prior 15 v6 cases, four migration cases and all 49 targeted IDs listed in the [B1 evidence](NS-007-B1-V6-DECLARATION-001.md) each passed again on R1.

## Integrity and changed source hashes

PR #34 and the prior accepted review anchors remain intact. Seven frozen v6 files, the 231 historical cases, 84 v6 candidates, six binary fixtures, ABI v1.0/v1.1 and NS-PERF-001 match their previous blobs. The grammar and Runtime are unchanged.

```text
105b97567cef67197e5982c7c3416e935cfcd57fb2cbc22fb2e752d1c258a04a  Compiler/Declarations/V6DeclarationGate.cs
06b4e3126d52b0025a2bc8a29f68a7b3b88cf76be00e69142ff435767fa26216  Compiler/Declarations/V6DeclarationMetadata.cs
6f19b226ec22ffaa634f4e15d2da9e431997195d807a824f2e07b7294c46d1c3  Compiler/Declarations/V6DeclarationSyntax.cs
ad2eac8441ce72bec2c4f597f4b7bfe3715af915e98d2d1a4ad37835f7ede8cf  Compiler/Declarations/V6DeclarationValidation.cs
83ca0a9dc2555da36acd7f046b16874305f480435137847adb82846f5d3e801f  Compiler/Syntax/SourceText.cs
0193b3ebc0d94aa685cb7f539ff8e433f8df4971bb11a4ccfd3ca786828f9608  Tests/Golden/V6Frontend/MetadataChecks.cs
85af8927f7993df809db13d200fddcf47e21e4adf3e9d9e713a15c3036932d70  Tests/Golden/V6Frontend/Program.cs
de4995072feb9a0ee03dbfaacf9f6bff9769190ef8da0e4977a21adb1c372a4b  Tests/Golden/v6-declaration.mjs
```
