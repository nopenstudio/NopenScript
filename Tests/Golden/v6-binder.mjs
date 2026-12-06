import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';

const read = file => JSON.parse(readFileSync(new URL(file, import.meta.url)));
const [command, ...args] = read('v6-frontend.config.json').v6;
const history = new Map(read('corpus.json').cases.map(v => [v.id, v]));
const migration = new Map(read('v6.0/migration.json').cases.map(v => [v.historicalId, v]));

function execute(id, input, stage, additional) {
  const request = {version: 1, language: '6.0', id, stage, ...additional,
    input: {sourceId: input.sourceId, bytesBase64: Buffer.from(input.utf8).toString('base64')}};
  const child = spawnSync(command, args, {input: JSON.stringify(request), encoding: 'utf8', timeout: 15000});
  assert.ifError(child.error);
  assert.equal(child.status, 0, child.stderr);
  return JSON.parse(child.stdout);
}

let failures = 0;
function historical(id, inspect, makeInput = () => ({})) {
  const frozen = history.get(id);
  const migrated = migration.get(id);
  assert.equal(migrated.targetStage, 'binder');
  const input = migrated.input ?? frozen.input;
  const project = {moduleId: input.sourceId, ntMode: false, imports: [], aliases: []};
  const result = execute(id, input, 'binder',
    {bindingInput: {project, frames: [], capabilities: [], ...makeInput(frozen, input, project)}});
  try {
    inspect(result, frozen, migrated);
    console.log(JSON.stringify({id, status: 'PASS', diagnostic: result.diagnostics.at(0), work: result.workUnits}));
  } catch (error) {
    failures++;
    console.log(JSON.stringify({id, status: 'FAIL', error: error.message, result}));
  }
}

function negative(result, frozen, migrated) {
  assert.equal(result.status, 'diagnostic');
  assert.equal(result.root, null);
  assert.deepEqual(result.obligations, []);
  const actual = result.diagnostics[0];
  assert.equal(actual.stage, migrated.producingStage);
  assert.equal(actual.code, frozen.expected.diagnostic.code);
  if (frozen.expected.diagnostic.span)
    assert.deepEqual(actual.primarySpan, frozen.expected.diagnostic.span);
}

historical('BIND.INNER-BORROW-BIND', negative, (test, input, project) => {
  const declared = execute(test.id, input, 'declaration', {project});
  assert.equal(declared.status, 'ok');
  const [callable] = declared.scopes.flatMap(s => s.symbols).filter(s => s.kind === 'Callable');
  assert(callable && callable.signatures.length === 1);
  return {frames: [{callableSymbolId: callable.symbolId, convention: test.setup.convention}]};
});
for (const id of [
  'BIND.ROOT-SELF', 'BIND.ORDINAL', 'BIND.DIV-ZERO', 'BIND.MIN-DIV', 'BIND.OVERFLOW',
  'BIND.DEC-OVERFLOW', 'BIND.EMPTY', 'BIND.MIX', 'BIND.BAD-SUB', 'BIND.BAD-MUL', 'BIND.BAD-DIV',
  'BIND.BAD-NEG', 'BIND.BAD-NOT', 'BIND.BAD-BRANCH', 'BIND.KOMUT-EQ',
  'BIND.OPERATOR-SECOND-SPAN', 'BIND.UNSIGNED-OVERFLOW', 'BIND.BYTE-CONDITION',
  'BIND.STRING-CONDITION', 'BIND.SIGNED-MIN-POSTFIX',
])
  historical(id, negative);

process.exitCode = failures ? 1 : 0;
