# NS-007-B1-V6-DECLARATION-001-R2 · Trusted external range feasibility

[Management order](https://github.com/nopenstudio/NopenScript/pull/36#issuecomment-7455049684) · [Independent REVIEW-002](https://github.com/nopenstudio/NopenScript/pull/36#issuecomment-7453999237) · [R1 baseline](https://github.com/nopenstudio/NopenScript/commit/256995d61c562d142d3e8fdb48c1bc41bfd0bd98)

R2 changes the external-only range check in `V6DeclarationMetadata.cs`.
A same-line span must fit 1–4 strict UTF-8 bytes per scalar. A span
beginning exactly at byte 0, line 1, column 1 can also include a
complete three-byte BOM without advancing the scalar column. The
calculation uses 64-bit arithmetic. A genuine zero-width range stays
valid. The multiline check retains the prior lower bound. External
locations remain explicit trusted-host assertions and preserve their
provider reference. The gate does no provider fetch or external-byte
verification. The local SourceText path, API and work limits are
unchanged.

## Actual production observations

| Case | R1 Release at 256995d | R2 Release |
| --- | --- | --- |
| `remote.ns [57,1057)`, line 3, columns 8 to 9 | Emitted `E_OPERATOR_CONFLICT` with that range as a related source span | `invalid-input` at `project.imports[0].origin.span`, with no scope result or Nopen diagnostic |
| `remote.ns [0,3)`, both endpoints line 1, column 1 | Rejected as `invalid-input` at `project.imports[0].origin.span` | Emitted the expected `E_OPERATOR_CONFLICT` with the original BOM span and provider locator as a related location |

The worker reproduced both observations on the actual R1 production
Release binary before modifying the gate. The independent finding
was static. Test envelopes send original source `oluştur |Araba|.` and
one import `Arab` whose origin is the external span in the table.
R2 tests verify the resulting location fields, and equivalent
acceptance/rejection for import and alias insertion spans.

## Reproduction and acceptance

Local .NET SDK 10.0.100, Linux 6.18.64 x86-64, Xeon Platinum 8573C.
Release built with zero warnings and errors. The smoke and corpus
integrity checks passed.

```sh
dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -m:1
bash Tests/smoke-compiler.sh
node Tests/Golden/run.mjs check
dotnet Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll --declaration-metadata-probes
node Tests/Golden/v6-declaration.mjs
```

Actual declaration results passed 15/15 frozen candidates, 4/4
migrated historical cases, 49/49 prior controls, 58/58 prior metadata
controls and 33/33 new external range controls. The focused metadata
resource probe retained repeated `E_RESOURCE` at 4/12,288 units and
empty scopes for the shared one-million-code-unit identity. Its
targeted legacy source-map check also passed. Parser 10/10 and ECTX-001
3/3 remain the accepted R1 evidence. No additional frontend replay
was necessary. The 50 Binder and three permission outcomes remain
pending.

## External range controls

| Case | Production result |
| --- | --- |
| `R2.external-one-scalar-1-bytes` | `E_OPERATOR_CONFLICT` |
| `R2.external-one-scalar-2-bytes` | `E_OPERATOR_CONFLICT` |
| `R2.external-one-scalar-3-bytes` | `E_OPERATOR_CONFLICT` |
| `R2.external-one-scalar-4-bytes` | `E_OPERATOR_CONFLICT` |
| `R2.external-one-scalar-5-bytes` | `project.imports[0].origin.span` |
| `R2.external-1000-bytes-one-scalar` | `project.imports[0].origin.span` |
| `R2.external-zero-width` | `E_OPERATOR_CONFLICT` |
| `R2.external-multiscalar-below-min` | `project.imports[0].origin.span` |
| `R2.external-multiscalar-min` | `E_OPERATOR_CONFLICT` |
| `R2.external-multiscalar-mixed` | `E_OPERATOR_CONFLICT` |
| `R2.external-multiscalar-max` | `E_OPERATOR_CONFLICT` |
| `R2.external-multiscalar-over-max` | `project.imports[0].origin.span` |
| `R2.external-complete-initial-bom` | `E_OPERATOR_CONFLICT` |
| `R2.external-partial-initial-bom` | `project.imports[0].origin.span` |
| `R2.external-over-width-initial-bom` | `project.imports[0].origin.span` |
| `R2.external-bom-away-from-zero` | `project.imports[0].origin.span` |
| `R2.external-bom-beyond-first-line` | `project.imports[0].origin.span` |
| `R2.external-bom-beyond-first-column` | `project.imports[0].origin.span` |
| `R2.external-bom-plus-scalar-min` | `E_OPERATOR_CONFLICT` |
| `R2.external-bom-plus-scalar-mixed` | `E_OPERATOR_CONFLICT` |
| `R2.external-bom-plus-scalar-max` | `E_OPERATOR_CONFLICT` |
| `R2.external-bom-plus-scalar-over-max` | `project.imports[0].origin.span` |
| `R2.external-large-feasible-scalar-width` | `E_OPERATOR_CONFLICT` |
| `R2.external-large-endpoint-valid-four-bytes` | `E_OPERATOR_CONFLICT` |
| `R2.external-large-width-one-scalar-invalid` | `project.imports[0].origin.span` |
| `R2.external-multiline-min` | `E_OPERATOR_CONFLICT` |
| `R2.external-multiline-larger-than-same-line-max` | `E_OPERATOR_CONFLICT` |
| `R2.external-multiline-below-min` | `project.imports[0].origin.span` |
| `R2.external-multiline-min-overflow-invalid` | `project.imports[0].origin.span` |
| `R2.external-import-insertion-complete-bom` | `E_OPERATOR_CONFLICT` |
| `R2.external-import-insertion-over-width` | `project.imports[0].insertion.span` |
| `R2.external-alias-insertion-complete-bom` | `E_ALIAS` |
| `R2.external-alias-insertion-over-width` | `project.aliases[0].insertion.span` |

## Integrity and changed source hashes

The seven frozen normative assets, 231 historical cases, 84 v6 candidates, six binary fixtures, ABI v1.0/v1.1 and NS-PERF-001 match their previous blobs. The production delta affects only external range validation.

```text
bd64020ce4b373990f206dccc27c42d5010c29b6812190def4e6804ceca161c2  Compiler/Declarations/V6DeclarationMetadata.cs
f13fd800cb46fd59e05c5a23b40534d61d53e8e427fa510fd6f1fc1167af95da  Tests/Golden/v6-declaration.mjs
```
