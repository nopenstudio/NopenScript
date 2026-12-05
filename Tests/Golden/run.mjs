import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const here = new URL('./', import.meta.url);
const read = file => readFileSync(new URL(file, here));
const corpus = JSON.parse(read('corpus.json'));
const perf = JSON.parse(read('performance.json'));
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const has = (object, key) => Object.hasOwn(object, key);
const hex = /^[0-9a-f]*$/;
const integer = (n, min = 0) => Number.isSafeInteger(n) && n >= min;

function unhex(value) {
  assert(typeof value === 'string' && value.length % 2 === 0 && hex.test(value));
  return Buffer.from(value, 'hex');
}

function checkSpan(span, sourceId, bytes) {
  assert.equal(span.sourceId, sourceId);
  for (const position of [span.start, span.end]) {
    assert.equal(position.length, 3);
    assert(integer(position[0]) && position[0] <= bytes.length);
    assert(integer(position[1], 1) && integer(position[2], 1));
  }
  assert(span.start[0] <= span.end[0]);
  assert(span.start[1] < span.end[1] ||
    (span.start[1] === span.end[1] && span.start[2] <= span.end[2]));
}

function bytesFor(input, fixtures) {
  const keys = ['utf8', 'hex', 'fixture'].filter(key => has(input, key));
  assert.equal(keys.length, 1);
  const [key] = keys;
  if (key !== 'fixture') {
    assert(typeof input.sourceId === 'string' && input.sourceId.length > 0);
    assert(!has(input, 'patch'));
    return key === 'hex' ? unhex(input.hex) : Buffer.from(input.utf8, 'utf8');
  }
  assert(fixtures.has(input.fixture));
  const bytes = Buffer.from(fixtures.get(input.fixture));
  if (!input.patch) return bytes;
  if (has(input.patch, 'truncateTo')) {
    assert.deepEqual(Object.keys(input.patch), ['truncateTo']);
    assert(integer(input.patch.truncateTo) && input.patch.truncateTo < bytes.length);
    return bytes.subarray(0, input.patch.truncateTo);
  }
  assert.deepEqual(Object.keys(input.patch).sort(), ['hex', 'offset']);
  const patch = unhex(input.patch.hex);
  assert(integer(input.patch.offset) && patch.length > 0 &&
    input.patch.offset + patch.length <= bytes.length);
  assert(!patch.equals(bytes.subarray(input.patch.offset, input.patch.offset + patch.length)));
  patch.copy(bytes, input.patch.offset);
  return bytes;
}

function fixedDiagnosticStage(code) {
  if (code === 'E_UTF8') return 'source';
  if (code === 'E_PARSE') return 'parser';
  return undefined;
}

function loadCorpus() {
  assert.equal(corpus.version, 1);
  assert.match(corpus.baseline, /^[a-f0-9]{40}$/);
  const fixtures = new Map();
  for (const [id, record] of Object.entries(corpus.fixtures)) {
    assert.match(record.file, /^fixtures\/[a-z0-9.-]+\.(app|nbl|npm2|bin)$/);
    assert(['app','nbl','param-fragment','sig-fragment','native-manifest','code-fragment'].includes(record.kind));
    const bytes = read(record.file);
    assert.equal(bytes.length, record.bytes);
    assert.equal(hash(bytes), record.sha256);
    fixtures.set(id, bytes);
  }
  const clauses = new Map();
  const ids = new Set();
  for (const test of corpus.cases) {
    assert.match(test.id, /^[A-Z][A-Z0-9-]*\.[A-Z0-9-]+$/);
    assert(!ids.has(test.id), test.id);
    ids.add(test.id);
    assert(has(corpus.gates, test.stage));
    assert.equal(corpus.gates[test.stage], test.gate);
    assert.equal(test.status, 'pending');
    assert(test.refs.length > 0);
    for (const ref of test.refs) {
      assert.match(ref, /^(language|abi):[1-9][0-9]*(?:\.[1-9][0-9]*)?$/);
      if (!clauses.has(ref)) clauses.set(ref, []);
      clauses.get(ref).push({ id: test.id, stage: test.stage, gate: test.gate });
    }
    const bytes = bytesFor(test.input, fixtures);
    const outcome = Object.keys(test.expected).filter(key => key !== 'tokenSpans');
    assert(outcome.length === 1 && ['diagnostic', 'observation', 'tokens'].includes(outcome[0]));
    if (has(test.expected, 'tokenSpans')) {
      assert.equal(outcome[0], 'tokens');
      assert.equal(test.expected.tokenSpans.length, test.expected.tokens.length);
      for (const span of test.expected.tokenSpans) checkSpan(span, test.input.sourceId, bytes);
    }
    const diagnostic = test.expected.diagnostic;
    if (diagnostic) {
      assert.match(diagnostic.code, /^E_[A-Z0-9_]+$/);
      const stage = diagnostic.stage ?? test.stage;
      assert(has(corpus.gates, stage));
      assert.equal(stage, fixedDiagnosticStage(diagnostic.code) ?? stage);
      if (diagnostic.span) {
        const source = test.setup?.source ?? test.input;
        checkSpan(diagnostic.span, source.sourceId, bytesFor(source, fixtures));
      }
    }
    if ('tokens' in test.expected) {
      assert.equal(test.stage, 'token');
      for (const token of test.expected.tokens) {
        assert(Array.isArray(token) && token.length >= 2 && token.length <= 4);
        assert(typeof token[0] === 'string' && typeof token[1] === 'string');
      }
    }
    assert(Buffer.isBuffer(bytes));
  }
  assert.equal(corpus.legacy.file, 'Tests/NS-003/v04/cases.json');
  const legacy = JSON.parse(read('../NS-003/v04/cases.json'));
  assert.deepEqual(Object.keys(corpus.legacy.migration).sort(), legacy.cases.map(test => test.id).sort());
  for (const migration of Object.values(corpus.legacy.migration)) {
    const targets = Array.isArray(migration) ? migration : [migration];
    assert(targets.length > 0 && new Set(targets).size === targets.length);
    for (const target of targets) assert(ids.has(target), target);
  }
  assert.equal(perf.mandate, 28);
  assert.equal(perf.status, 'pending');
  assert(new Set(perf.workloads.map(w => w.id)).size === perf.workloads.length);
  return { fixtures, clauses };
}

function match(expected, actual, field = 'result') {
  if (expected === null || typeof expected !== 'object') {
    assert.equal(actual, expected, field);
    return;
  }
  if (Array.isArray(expected)) {
    assert(Array.isArray(actual), field);
    assert.equal(actual.length, expected.length, field);
    expected.forEach((value, index) => match(value, actual[index], `${field}[${index}]`));
    return;
  }
  assert(actual && typeof actual === 'object' && !Array.isArray(actual), field);
  for (const [name, value] of Object.entries(expected)) {
    match(value, actual[name], `${field}.${name}`);
  }
}

function compare(test, reply) {
  const [kind] = Object.keys(test.expected).filter(key => key !== 'tokenSpans');
  assert.equal(reply.version, 1);
  assert.equal(reply.id, test.id);
  assert.equal(reply.stage, test.stage);
  if (reply.status === 'unsupported') return 'PENDING';
  assert.equal(reply.status, kind === 'diagnostic' ? 'diagnostic' : 'ok');
  if (kind === 'tokens') {
    assert.equal(reply.tokens.length, test.expected.tokens.length);
    test.expected.tokens.forEach((token, i) => match(token, reply.tokens[i].slice(0, token.length)));
    if (test.expected.tokenSpans) match(test.expected.tokenSpans, reply.tokenSpans, 'tokenSpans');
  } else if (kind === 'diagnostic') {
    const producingStage = reply.diagnostic?.stage;
    assert.equal(producingStage, test.expected.diagnostic.stage ?? test.stage, 'producing diagnostic stage');
    assert.equal(producingStage, fixedDiagnosticStage(reply.diagnostic.code) ?? producingStage, 'diagnostic code stage');
    match(test.expected.diagnostic, reply.diagnostic, 'diagnostic');
  } else {
    match(test.expected[kind], reply[kind]);
  }
  return 'PASS';
}

function run(configFile, fixtures) {
  const config = JSON.parse(readFileSync(configFile, 'utf8'));
  assert.equal(config.version, 1);
  assert(config.commands && typeof config.commands === 'object' && !Array.isArray(config.commands));
  for (const [stage, command] of Object.entries(config.commands)) {
    assert(has(corpus.gates, stage));
    assert(Array.isArray(command) && command.length && command.every(arg => typeof arg === 'string'));
  }
  const timeout = config.timeoutMs ?? 10000;
  assert(integer(timeout, 1) && timeout <= 120000);
  const counts = { PASS: 0, FAIL: 0, PENDING: 0 };
  const selection = config.caseIds ?? corpus.cases.map(test => test.id);
  assert(Array.isArray(selection) && new Set(selection).size === selection.length);
  const selected = new Set(selection);
  const cases = corpus.cases.filter(test => selected.has(test.id));
  assert.equal(cases.length, selected.size, 'unknown case ID');
  for (const test of cases) {
    const command = has(config.commands, test.stage) && config.commands[test.stage];
    if (!command) {
      console.log(`PENDING ${test.id} ${test.gate}`);
      counts.PENDING++;
      continue;
    }
    try {
      const descriptors = Object.fromEntries([...fixtures].map(([id, data]) => [id, {
        kind: corpus.fixtures[id].kind, path: fileURLToPath(new URL(corpus.fixtures[id].file, here)),
        sha256: hash(data),
      }]));
      const request = {
        version: 1, id: test.id, stage: test.stage, gate: test.gate,
        input: {
          bytesBase64: bytesFor(test.input, fixtures).toString('base64'),
          ...(test.input.sourceId ? { sourceId: test.input.sourceId } : {}),
          ...(test.input.fixture ? { fixtureKind: corpus.fixtures[test.input.fixture].kind } : {}),
        },
        fixtures: descriptors, setup: test.setup ?? {},
      };
      const child = spawnSync(command[0], command.slice(1), {
        input: JSON.stringify(request), encoding: 'utf8', timeout, maxBuffer: 1024 * 1024,
      });
      if (child.error) throw child.error;
      assert.equal(child.status, 0, child.stderr || `adapter exit ${child.status ?? child.signal}`);
      const status = compare(test, JSON.parse(child.stdout));
      counts[status]++;
      console.log(`${status} ${test.id}`);
    } catch (error) {
      counts.FAIL++;
      console.error(`FAIL ${test.id}: ${error.message}`);
    }
  }
  console.log(JSON.stringify({ ...counts, NOT_SELECTED: corpus.cases.length - cases.length }));
  process.exitCode = counts.FAIL > 0 ? 1 : 0;
}

function controls() {
  const get = id => corpus.cases.find(test => test.id === id);
  const reply = (test, diagnostic) => ({
    version: 1, id: test.id, stage: test.stage, status: 'diagnostic', diagnostic,
  });
  const parse = get('BIND.PARSE-BEFORE-TYPE');
  assert.equal(compare(parse, reply(parse, { code: 'E_PARSE', stage: 'parser' })), 'PASS');
  assert.throws(() => compare(parse, reply(parse, { code: 'E_PARSE', stage: 'binder' })), /producing diagnostic stage/);
  const downstream = { ...parse, stage: 'binder' };
  assert.throws(() => compare(downstream, reply(downstream, { code: 'E_PARSE', stage: 'parser' })), /producing diagnostic stage/);
  assert.throws(() => compare(downstream, reply(downstream, { code: 'E_PARSE', stage: 'binder' })), /diagnostic code stage/);
  const decode = get('LEX.DECODE-PRECEDENCE');
  const diagnostic = decode.expected.diagnostic;
  assert.equal(compare(decode, reply(decode, diagnostic)), 'PASS');
  assert.throws(() => compare(decode, reply(decode, { ...diagnostic, stage: 'token' })), /producing diagnostic stage/);
  assert.throws(() => compare(decode, reply(decode, { code: diagnostic.code, span: diagnostic.span })), /producing diagnostic stage/);
  const row = get('RUN.ROW-RHS');
  const expected = { ...row.expected.diagnostic, stage: 'runtime' };
  assert.equal(compare(row, reply(row, expected)), 'PASS');
  const { state, ...withoutState } = expected;
  assert.throws(() => compare(row, reply(row, withoutState)), /diagnostic.state/);
  assert.throws(() => compare(row, reply(row, {
    ...expected, state: { ...state, replacementApplied: true },
  })), /diagnostic.state.replacementApplied/);
  console.log(JSON.stringify({ protocolControls: 10, conformanceExecuted: 0 }));
}

const [mode = 'check', config, ...rest] = process.argv.slice(2);
assert(rest.length === 0 && (mode === 'run' ? config : !config));
const { fixtures, clauses } = loadCorpus();
switch (mode) {
  case 'controls':
    controls();
    break;
  case 'check': {
    const stages = Object.fromEntries(Object.keys(corpus.gates).map(stage =>
      [stage, corpus.cases.filter(test => test.stage === stage).length]));
    console.log(JSON.stringify({ integrity: 'PASS', fixtures: fixtures.size, conformanceExecuted: 0,
      pending: corpus.cases.length, stages }));
    break;
  }
  case 'matrix':
    console.log(JSON.stringify(Object.fromEntries([...clauses].sort(([a], [b]) => a < b ? -1 : 1)), null, 2));
    break;
  case 'run':
    run(config, fixtures);
    break;
  default:
    throw new Error('Usage: node Tests/Golden/run.mjs check|controls|matrix|run [adapter-config.json]');
}
