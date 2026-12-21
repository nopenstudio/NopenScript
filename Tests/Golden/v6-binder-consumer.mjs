// Direct typed public API consumer conformance suite for V6Binder.Bind / ProjectStatic.
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';

const dll = process.argv[2] ?? 'Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll';
const run = spawnSync('dotnet', [dll, '--binder-consumer-checks'], {encoding: 'utf8', timeout: 60000});
assert.ifError(run.error);
assert.equal(run.signal, null);

const lines = run.stdout.trim().split(/\r?\n/).filter(Boolean);
assert(lines.length >= 2, `Expected JSON consumer check output, got:\n${run.stdout}\n${run.stderr}`);
const records = lines.map(line => JSON.parse(line));
const summary = records.at(-1);
const results = records.slice(0, -1);

for (const item of results) {
  console.log(JSON.stringify(item));
}
console.log(JSON.stringify(summary));

assert.equal(run.status, 0, run.stderr || run.stdout);
assert.equal(results.length, 8, 'Expected 8 typed consumer check groups.');
assert.equal(summary.passed, 8);
assert.equal(summary.failed, 0);
assert.equal(summary.total, 8);
for (const item of results) {
  assert.equal(item.status, 'PASS', item.detail ?? item.name);
}
