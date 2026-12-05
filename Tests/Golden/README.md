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
node Tests/Golden/run.mjs matrix
```

These commands need Node 20+ and no packages. Use `check` as an opt-in CI
integrity step. It validates fixture paths, sizes and SHA-256, patch bounds,
case IDs, gates, spans and historical links. `matrix` emits the full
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
Use stage keys from `corpus.json`.

Each adapter receives one UTF-8 JSON object on stdin:

- `version`, `id`, `stage`, `gate` identify the request.
- `input.bytesBase64` is the materialized case. `sourceId` identifies source
  input. `fixtureKind` identifies a wire input.
- `fixtures` gives local absolute paths, kinds and hashes for the untouched
  supporting fixtures. `setup` specifies deterministic environment inputs
  such as a signature, grants, host events or forced GC points. Logical
  identity labels are stable fixture labels. Translate them to actual handles
  in the engine and project the observed handles back to the labels.

The adapter drives the real implementation to the requested gate. Parser and
binder adapters project the real typed nodes, selected operands and diagnostics.
Runtime adapters compile or load input, set the declared environment, execute
the real engine, then project observed results and instrumented state. Native
and lifetime gates use the production runtime with controlled test fixtures.
The request omits expected output. Fixture state and requested checkpoints
come from the corpus. Adapters must not synthesize semantic results.

Reply on stdout with one UTF-8 JSON object, echoing `version`, `id` and
the stage that produced the outcome. Valid replies are:

- `status: "ok"` with `observation` or `tokens`.
- `status: "diagnostic"` with `diagnostic.code` and, where specified,
  `diagnostic.span` and any asserted diagnostic metadata.
- `status: "unsupported"` for a missing stage or required test hook.

Use stderr for logs and zero process exit for protocol replies. Runner
timeouts, crashes and mismatches fail. Unconfigured or explicitly unsupported
cases are pending. Observations use exact scalar and ordered array comparison.
Objects are asserted field by field, so adapters can expose extra fields.
Token tuples are `[kind, raw, canonicalName?, decodedText?]`, checked up to
the expected length. EOF is omitted. Root Result and OS exit status are
separate observations.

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
