# NS-005 Golden Corpus

Binding inputs are language v0.5.1 and physical ABI v1.1 R2 at main checkpoint
`082602466591b60d46d84a5a21d08ef811b656b4`. The source and ABI paths are pinned
in `corpus.json`. Case IDs are stable. `legacy.migration` maps each v0.4 raw
fixture to its current coverage family. Historical sources and assertions
remain in their original suite. Current precedence and source conventions
come from v0.5.1.

## Integrity and coverage

```sh
node Tests/Golden/run.mjs check
node Tests/Golden/run.mjs controls
node Tests/Golden/run.mjs matrix
```

These commands need Node 20+ and no packages. Use `check` as an opt-in CI
integrity step. It validates fixture paths, sizes and SHA-256, patch bounds,
case IDs, gates, spans and historical links. `controls` exercises the
comparator only and runs no language cases. `matrix` emits the full
section-to-ID/stage/gate index from the same corpus.

| Contract | Coverage | Stages |
| --- | --- | --- |
| Language §1 and §6 | `SRC.*`, `LEX.*`, precedence and diagnostics | Source, token, parser, binder |
| Language §§2–3 and §§7, 9–10 | `PAR.*`, `BIND.*`, `RUN.SIG3` | Parser, binder, runtime |
| Language §§4–5 and §10 | `RUN.*`, `LIFE.*` | Binder, runtime, lifecycle |
| ABI §§4–6 and §9 | `EMIT.APP`, `WIRE.*`, `NAT.DESCRIPTORS` | Emit, format, verify, link |
| ABI §§8–9 | `RUN.ROW*`, `RUN.STATIC*`, `NAT.*`, `LIFE.*` | Runtime, native, lifecycle |

Source is UTF-8 encoded from the exact JSON string or supplied as hexadecimal
bytes for malformed input. No newline or normalization is added. A diagnostic
span is half-open. Each endpoint is `[byteOffset, line, scalarColumn]` with
zero-based byte offsets and one-based lines and columns. Ill-formed bytes do
not consume a Unicode scalar column. Diagnostics with no frozen byte range
assert the code and required stage. The grouped ambiguity case also asserts
the first-divergence selection rule. Values use strings for integers outside
the safe JSON number range. A diagnostic can belong to decoding, tokenization,
grammar, binding, access, or dynamic execution. The compound cases assert the
first error at the matching gate.

`demo.app` and `demo.nbl` are the complete frozen ABI §9 examples.
`param.bin`, `sig.bin` and `row-code.bin` are section or instruction fragments.
`demo.npm2` is a complete native manifest, supplied with test export metadata
where linking requires it. Fragments are passed to the relevant production
validation boundary or embedded in a complete module by an adapter. Any
wrapper must preserve the specified bytes, source mapping and intended first
failure. Submitting a bare fragment to the whole-file loader would test the
wrong boundary. Mutation offsets are zero-based. Mutations replace equal-length
bytes or truncate to the specified length in memory.

## External adapter protocol v1

`node Tests/Golden/run.mjs run /path/to/config.json` reads an explicit local
configuration. It starts one external process per configured case. Configure
trusted commands only. Commands are passed as argv without a shell. All paths
in a command are relative to the launch directory unless absolute. The
configuration shape is `{"version":1,"timeoutMs":10000,"commands":{"stage":["executable","arg"]}}`.
Use stage keys from `corpus.json`. An optional `caseIds` array selects a
targeted subset. Other cases are counted as NOT_SELECTED, never PASS.

Each adapter receives one UTF-8 JSON object on stdin:

- `version`, `id`, `stage`, `gate` identify the request.
- `input.bytesBase64` is the materialized case. `sourceId` identifies source
  input. `fixtureKind` identifies a wire input.
- `fixtures` gives local absolute paths, kinds and hashes for the untouched
  supporting fixtures. `setup` specifies deterministic environment inputs
  such as a signature, grants, host events or forced GC points. Logical
  identity labels are stable fixture labels. Translate them to actual handles
  in the engine and project the observed handles back to the labels.

When present, `setup.environment.bindings` is the complete host fixture for
the declared paths. Load each row with its exact `path`, `identity`, `type` and
`roles`. Start from an empty fixture scope. A callable row also declares
`signature` with convention, optional receiver/destination, ordered explicit
slots, and Result. Each slot records type, mode and required roles. Rows with
the same spelling and distinct callable identities in an ambiguity case are
separate visible candidates. Child paths resolve under each listed parent.
Apply `environment.rows` only to the given path and full tuple. These are the
fixture's entire grants. Signatures, role suffixes and nominal types confer
no additional grants. Source-created paths listed in `localOwnerGrants` are
checked against the creator operations in the supplied program.

A `source-declaration` provider supplies an actual declaration to compile
before the input. For GROUP-SUM, use this declaration to implement the one
host fixture symbol, preserving the stated signature and grants. Do not
instantiate a second visible symbol from the metadata. A
`trusted-row-primitive` provider invokes the production row operation with
the registered signature and real grant checks. An unavailable provider or
probe makes the case pending.

The adapter drives the real implementation to the requested gate. Parser and
binder adapters project the real typed nodes, selected operands and diagnostics.
Runtime adapters compile or load input, set the declared environment, execute
the real engine, then project observed results and instrumented state. Native
and lifetime gates use the production runtime with controlled test fixtures.
The request omits expected output. Fixture state and requested checkpoints
come from the corpus. Adapters must not synthesize semantic results.

Reply on stdout with one UTF-8 JSON object, echoing `version`, `id` and the
requested `stage`. The diagnostic separately carries the stage that actually
produced it. Valid replies are:

- `status: "ok"` with `observation` or `tokens`.
- `status: "diagnostic"` with `diagnostic.code`, mandatory
  `diagnostic.stage`, and any asserted `diagnostic.span` or metadata.
  Use `source` for decoding errors and `parser` for grammar rejection.
  An expected diagnostic stage defaults to the requested stage unless
  the corpus explicitly tests a failure at an earlier gate.
- `status: "unsupported"` for a missing stage or required test hook.

Use stderr for logs and zero process exit for protocol replies. Runner
timeouts, crashes and mismatches fail. Unconfigured or explicitly unsupported
cases are pending. Observations use exact scalar and ordered array comparison.
Objects are asserted field by field, so adapters can expose extra fields.
Token tuples are `[kind, raw, canonicalName?, decodedText?]`, checked up to
the expected length. Optional parallel `tokenSpans` checks original coordinates.
EOF is omitted. Root Result and OS exit status are
separate observations.

A failing execution with asserted `diagnostic.state` captures actual state
at the failure boundary before cleanup hides published changes. Compare
that state even when the error code matches. Earlier successful effects
remain observable. For the row RHS failure the shorter payload survives,
while the failing replacement and its event do not publish. The nonescaping
SELF example resolves the owner during execution and also checks terminal
success. Report unsupported if the real state/probe cannot be observed.

## R1 coverage corrections

| Audit finding | Corpus or adapter correction |
| --- | --- |
| A | `BIND.FIVE-SUFFIX`, `PAR.FIVE-SUFFIX-NO-COMMA`, `BIND.EXAMPLE-CONFIGURE` |
| B | `BIND.PARSE-BEFORE-TYPE` was already parser at the audited HEAD. Separate diagnostic origin, `LEX.DECODE-PRECEDENCE`, transfer intent and comparator controls. |
| C | Explicit affected call fixtures, `RUN.INNER-SELF`, `RUN.GROUP-SUM`, `RUN.ROW-RHS`, borrow and cycle failure state. |
| D | Updated historical mappings for project alias, nested inequality, empty group element, Read arithmetic, scoped identity, token spans, runtime selectors and clear-then-select. |

The migration index can link multiple complementary cases. Fixtures for old
syntax remain historical. The qualified-boundary pair covers original token
adjacency and rejection in statement context.

## Run the production Lexer

```sh
dotnet build Tests/Golden/LexerAdapter -c Release
node Tests/Golden/run.mjs run Tests/Golden/lexer.config.json
```

The thin adapter calls `SourceText` and `Lexer` directly. It has no parsing,
binding or execution implementation. The existing Lexer regression project
remains separate:

```sh
dotnet run --project Tests/Lexer -c Release
```

The conformance record in the corpus defaults to pending. A run writes PASS,
FAIL and PENDING to stdout without modifying fixtures. The remaining gates
require real parser, binder, loader, verifier, linker, executor, Native and
lifecycle hooks. See `performance.json` for the separate NS-PERF-001 workload
backlog. It records reproducibility parameters and requested measurements.
No measurements or performance thresholds are supplied by this corpus.
