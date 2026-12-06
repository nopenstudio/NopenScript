# NS-007-B2-V6-STATIC-BINDING-001 · BLOCKED

The exact accepted B1 baseline is `ed007a400aab1ffbc3e6b006d2d90b29876100fe`.
The [B2 order](https://github.com/nopenstudio/NopenScript/issues/37) requires all
72 frozen historical Binder migration obligations, preservation of original
stage producers, and a BLOCKED handoff on a concrete contract conflict.

## Mandatory case blocked before Binder

`BIND.INNER-BORROW-BIND` is a retained historical case. Its original source,
under `case.ns` with `setup.convention=external`, is:

```text
oluştur |F|: Konsol { bu: []. }
```

The migration entry keeps `targetStage=binder` and `producingStage=permission`.
Its frozen oracle expects `E_PERMISSION` on the half-open UTF-8 bytes
[23,25), line 1 scalar columns [23,25), covering `bu`.

The actual .NET Release v6 Lexer emits `Keyword` for `bu` at that range.
The accepted Parser returns `E_PARSE` at [25,26), line 1 scalar columns
[25,26), covering the following colon. It does so both without a spelling
catalogue and with `names=["Konsol","bu"], verbs=["F"]`. The latter is a
separate diagnostic probe. The existing declaration entry point reports
the same parser-stage result. No complete Bind AST reaches the next gate.

The frozen EBNF declares `bind: "TARGET" "COLON" expression "DOT"`.
`SELF` is a primary terminal. The accepted source-category projection
does not project the `bu` keyword as `TARGET`. A Binder that consumes only
complete packed derivations cannot produce a typed Bind witness for this
case. Management must decide whether to correct this migration oracle or
authorize a language/frontend change allowing this spelling to reach the
permission gate. The source, oracle, and accepted frontend are preserved.

## Reproduction on the accepted production code

Linux x86-64, .NET SDK 10.0.100. Release build and smoke passed with zero
warnings and zero errors. The corpus integrity command passed and verified
six fixture blobs. It executes zero conformance cases.

```sh
dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -m:1
bash Tests/smoke-compiler.sh
node Tests/Golden/run.mjs check
node --input-type=module <<'JS'
import fs from 'node:fs';
import {spawnSync} from 'node:child_process';
const find = (path, key, id) => JSON.parse(fs.readFileSync(path)).cases.find(x => x[key] === id);
const id = 'BIND.INNER-BORROW-BIND';
const fixture = find('Tests/Golden/corpus.json', 'id', id);
const migration = find('Tests/Golden/v6.0/migration.json', 'historicalId', id);
const source = migration.input ?? fixture.input;
for (const [stage, context] of [
  ['token', null], ['parser', null],
  ['parser', {names:['Konsol', 'bu'], verbs:['F']}], ['declaration', null],
]) {
  const request = {
    version: 1, language: '6.0', id, stage, context,
    project: {moduleId: 'probe', imports: [], aliases: []},
    input: {sourceId: source.sourceId, bytesBase64: Buffer.from(source.utf8).toString('base64')},
  };
  const result = spawnSync('dotnet', ['Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll'],
    {input: JSON.stringify(request), encoding: 'utf8'});
  if (result.status !== 0) throw new Error(result.stderr);
  console.log(result.stdout.trim());
}
JS
```

This checkpoint contains evidence only. B2 production implementation
and the 50 Binder, three Permission and 72 historical static acceptance
results remain pending, with the demonstrated historical blocker above.
Seven frozen v6 files, the 231 historical records, 84 v6 candidates, six
binary fixtures, ABI and NS-PERF-001 remain byte-identical.
