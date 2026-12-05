import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';

const read = path => JSON.parse(readFileSync(new URL(path, import.meta.url), 'utf8'));
const historic = read('corpus.json').cases;
const migration = read('v6.0/migration.json').cases;
const candidates = read('v6.0/candidates.json').vectors;
const config = read('v6-frontend.config.json');
const applicable = new Set(['source', 'token', 'parser']);

function invoke(command, payload) {
  const result = spawnSync(command[0], command.slice(1), {
    input: JSON.stringify(payload), encoding: 'utf8', maxBuffer: 8 * 1024 * 1024, timeout: 15000,
  });
  if (result.error) throw result.error;
  assert.equal(result.status, 0, result.stderr);
  const response = JSON.parse(result.stdout);
  assert.equal(response.id, payload.id);
  assert.equal(response.stage, payload.stage);
  if (payload.language === '6.0') assert.equal(response.language, '6.0');
  return response;
}

function contextOf(test) {
  const env = test.environment ?? test.setup?.environment;
  if (!env) return null;
  const names = [...(env.visible ?? [])], verbs = [...(env.visibleCallables ?? [])];
  for (const b of Array.isArray(env.bindings) ? env.bindings : []) {
    const name = b.path.at(-1);
    if (b.signature) verbs.push(name);
    else names.push(name);
  }
  return names.length > 0 || verbs.length > 0 ? { names, verbs } : null;
}

const tokenNames = {
  ByteLiteral: 'BYTE', CharacterLiteral: 'CHAR', TextLiteral: 'TEXT', Identifier: 'IDENTIFIER',
};

function subset(actual, expected) {
  if (expected === null || typeof expected !== 'object') assert.equal(actual, expected);
  else if (Array.isArray(expected)) {
    assert.equal(actual.length, expected.length);
    expected.forEach((item, i) => subset(actual[i], item));
  } else {
    for (const [key, value] of Object.entries(expected)) subset(actual[key], value);
  }
}

function inspect(test, response, historical) {
  const expected = test.expected;
  if (response.status === 'unsupported') return ['PENDING', response.reason ?? 'adapter unsupported'];
  if (expected.diagnostic) {
    assert.equal(response.status, 'diagnostic', JSON.stringify(response.diagnostic ?? 'syntax accepted'));
    subset(response.diagnostic, { stage: test.producingStage ?? test.stage, ...expected.diagnostic });
    if (!historical) assert.equal(response.diagnostic.locator.kind, 'source');
    return ['PASS', response.diagnostic.stage + ' ' + response.diagnostic.code];
  }
  assert.equal(response.status, 'ok', JSON.stringify(response.diagnostic ?? response.status));
  if (historical) {
    if (expected.observation) subset(response.observation, expected.observation);
    if (expected.tokens) {
      assert.equal(response.tokens.length, expected.tokens.length);
      expected.tokens.forEach((token, i) => subset(response.tokens[i].slice(0, token.length), token));
    }
    if (expected.tokenSpans) subset(response.tokenSpans, expected.tokenSpans);
    return ['PASS', test.stage];
  }
  if (test.stage === 'token') {
    const tokens = response.tokens;
    if (expected.tokens?.every(Array.isArray)) {
      assert.equal(tokens.length, expected.tokens.length);
      expected.tokens.forEach((token, i) => subset(
        [tokens[i].kind, tokens[i].raw, tokens[i].canonical, tokens[i].decoded].slice(0, token.length), token));
    } else if (expected.tokens) {
      // The frozen BYTE observation covers the literal and adjacent suffix, excluding the DOT.
      subset(tokens.slice(0, -1).map(x => tokenNames[x.kind]), expected.tokens);
      subset(tokens.slice(0, -1).map(x => x.raw), expected.raw);
      assert.equal(tokens.at(-1).kind, 'Dot');
    } else {
      assert.equal(tokenNames[tokens[0].kind], expected.type);
      if ('scalar' in expected) assert.equal(tokens[0].decoded.codePointAt(0), expected.scalar);
      if ('decoded' in expected) assert.equal(tokens[0].decoded, expected.decoded);
    }
    if (expected.tokenSpans) subset(tokens.map(x => x.span), expected.tokenSpans);
    return ['PASS', 'token and original spans where specified'];
  }
  if (test.stage === 'parser') return inspectSyntax(test, response.ast);
  return ['PASS', 'source'];
}

function inspectSyntax(test, ast) {
  assert.equal(ast[0].category, 'program');
  const category = (head, raw) => ast.filter(node => node.category === head &&
    (raw === undefined || bytes.subarray(node.span.start[0], node.span.end[0]).toString() === raw));
  const bytes = Buffer.from(test.input.utf8);
  const expected = test.expected.observation ?? test.expected;
  if (expected.selectorBase) {
    assert(category('NAME', expected.selectorBase).length && category('NAME', expected.innerSelectorBase).length);
    assert(category('selector', '_B_({1 tut.})__').length);
    assert(category('selector', '_({1 tut.})_').length && category('group', '({1 tut.})').length);
  } else if (expected.node === 'RootLoop') {
    assert.equal(category('statement').length, expected.statements.length);
  } else if (expected.shape) {
    assert(category('unary', '-A_1_').length);
    assert(category('product', '-A_1_ * 2').length);
    assert(category('sum', '-A_1_ * 2 + 3').length);
  } else if (expected.parameter) {
    const ordinal = category('ORD')[0];
    assert.equal(Number(ordinal.surface.raw.slice(0, -1)), expected.parameter.ordinal);
    assert(ast.some(n => n.category === 'PARAM_CONFIGURE' && n.surface.role === expected.parameter.role));
  } else if (expected.selectors) {
    for (const raw of ['_B_1__', '_1_', '_2_', '_3_', '_2,3,4_'])
      assert(category('selector', raw).length, raw);
  } else if (expected.selections) {
    for (const selection of expected.selections)
      assert(ast.some(n => ['INT', 'SUBDIGITS'].includes(n.category) &&
        JSON.stringify(n.span) === JSON.stringify(selection.span) &&
        Number(n.category === 'SUBDIGITS'
          ? [...n.surface.raw].map(c => c.codePointAt(0) - '₀'.codePointAt(0)).join('')
          : n.surface.raw) === selection.coordinate), JSON.stringify(selection));
  } else if (expected.declarations) {
    assert.equal(category('declaration').length, expected.declarations.length);
    assert.equal(category('signature').length, 1);
    assert(category('signature', '()').length);
  } else if (expected.targets) {
    assert.equal(category('pipeline').length, expected.targets.length);
    assert.deepEqual(category('VERB').map(x => x.surface.raw), expected.targets);
    assert(category('INT').every(x => Number(x.surface.raw) === 10));
  } else {
    return ['PENDING', 'AST projection does not cover this observation'];
  }
  return ['PASS', 'source-backed AST'];
}

function run(group, test, old) {
  const result = { group, id: test.id, stage: test.stage };
  if (!applicable.has(test.stage)) return { ...result, status: 'PENDING', detail: 'outside front-end' };
  const input = test.input;
  const bytes = 'hex' in input ? Buffer.from(input.hex, 'hex') : Buffer.from(input.utf8);
  const command = old ? config.legacy[test.stage] : config.v6;
  try {
    const response = invoke(command, {
      version: 1, language: old ? '0.5.1' : '6.0', id: test.id, stage: test.stage,
      input: { sourceId: input.sourceId, bytesBase64: bytes.toString('base64') },
      context: old ? null : contextOf(test),
    });
    const [status, detail] = inspect(test, response, old);
    return { ...result, status, detail };
  } catch (error) {
    return { ...result, status: 'FAIL', detail: error.message };
  }
}

const results = [];
for (const [i, test] of historic.entries()) {
  if (!applicable.has(test.stage)) continue;
  results.push(run('legacy', test, true));
  const entry = migration[i];
  assert.equal(entry.historicalId, test.id);
  if (entry.disposition === 'superseded') {
    results.push({ group: 'migration', id: test.id, status: 'SUPERSEDED', stage: test.stage,
      successors: entry.candidates });
    continue;
  }
  results.push(run('migration', { ...test, input: entry.input ?? test.input,
    stage: entry.targetStage, producingStage: entry.producingStage }, false));
}
for (const fixture of candidates)
  results.push(run('v6-design', fixture, false));
// Keep the frozen unconstrained outcome visible. The existing paired positive
// supplies a context for a separate control, never a replacement for that case.
const literalPrefix = candidates.find(x => x.id === 'CALL.LITERAL-PREFIX');
const literalPostfix = candidates.find(x => x.id === 'CALL.LITERAL-POSTFIX');
results.push(run('context-control', {
  ...literalPrefix, id: 'CALL.LITERAL-PREFIX.WITH-CATALOGUE', environment: literalPostfix.environment,
}, false));
const totals = {};
for (const result of results) {
  console.log(JSON.stringify(result));
  const key = result.group + '/' + result.stage;
  totals[key] ??= {};
  totals[key][result.status] = (totals[key][result.status] ?? 0) + 1;
}
console.log(JSON.stringify({ totals }));
process.exitCode = results.some(r => r.status === 'FAIL') ? 1 : 0;
