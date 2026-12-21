import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';

const read = path => JSON.parse(readFileSync(new URL(path, import.meta.url), 'utf8'));
const historic = read('corpus.json').cases;
const migration = read('v6.0/migration.json').cases;
const frozenCandidates = readFileSync(new URL('v6.0/candidates.json', import.meta.url));
const candidates = JSON.parse(frozenCandidates).vectors;
const config = read('v6-frontend.config.json');
const applicable = new Set(['source', 'token', 'parser']);
const args = process.argv.slice(2);
assert(args.length === 0 || (args.length === 1 && ['--parser-only', '--r2', '--self-bind'].includes(args[0])));
const selfBindOnly = args[0] === '--self-bind';
const parserOnly = args[0] === '--parser-only' || selfBindOnly;
const focused = args[0] === '--r2';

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

function approvedOverride() {
  assert(Array.isArray(config.contextOverrides) && config.contextOverrides.length === 1,
    'Exactly one management-approved context override is required');
  const [entry] = config.contextOverrides;
  assert.deepEqual([entry.id, entry.fixture, entry.provider],
    ['ECTX-001', 'CALL.LITERAL-PREFIX', 'CALL.LITERAL-POSTFIX']);
  assert.equal(entry.authority, 'https://github.com/nopenstudio/NopenScript/pull/34#issuecomment-7445031141');
  assert.equal(entry.frozenCommit, '816b82cbf65a660af66de68844f3fa17b1737996');
  assert.equal(entry.candidatesSha256, '0d9b70088ac7dfd06825908c86bd5ee989899a521eba127ccb619adc228d4048');
  assert.equal(createHash('sha256').update(frozenCandidates).digest('hex'), entry.candidatesSha256);
  const fixture = id => {
    const matching = candidates.filter(x => x.id === id);
    assert.equal(matching.length, 1, id);
    return matching[0];
  };
  const negative = fixture(entry.fixture);
  const positive = fixture(entry.provider);
  assert.equal(negative.categoryContext.kind, 'explicit-environment');
  assert.equal(negative.environment, undefined);
  assert.deepEqual(entry.catalogue, { names: ['Konsol'], verbs: ['yazdır'] });
  assert.deepEqual(entry.catalogue, contextOf(positive), 'Catalogue must derive from the frozen provider');
  return { entry, negative, positive };
}
const { entry: override, negative: literalPrefix, positive: literalPostfix } = approvedOverride();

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
    if (test.id === override.fixture) {
      const diagnostic = response.diagnostic;
      assert.deepEqual(diagnostic.span, {
        sourceId: test.input.sourceId, start: [13, 1, 13], end: [16, 1, 16],
      });
      return ['PASS', 'ECTX-001: actual parser E_PARSE [13,16)'];
    }
    return ['PASS', response.diagnostic.stage + ' ' + response.diagnostic.code +
      (test.id === 'CALL.RAW-SUM' ? ' (original unrestricted syntax)' : '')];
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

// Match ordered children in one packed derivation. Each memo entry stores only
// reachable pattern offsets, never flattened alternatives or their products.
function syntaxGraph(ast, source) {
  const bytes = Buffer.from(source);
  const raw = span => bytes.subarray(span.start[0], span.end[0]).toString();
  assert.equal(ast[0].category, 'program');
  function match(id, pattern) {
    const memo = new Map();
    function step(index, offset) {
      const key = index * (pattern.length + 1) + offset;
      if (memo.has(key)) return memo.get(key);
      const node = ast[index];
      const spec = pattern[offset];
      const ends = new Set();
      if (node.category === "@sequence" && node.alternatives.length === 0) ends.add(offset);
      memo.set(key, ends);
      if (spec && node.category === spec.category &&
          (spec.raw === undefined || raw(node.span) === spec.raw) &&
          (spec.check === undefined || spec.check(node)) &&
          (spec.children === undefined || match(index, spec.children)))
        ends.add(offset + 1);
      // Only a complete family supplies edges, in production order. A leaf
      // with no matching terminal cannot be skipped.
      for (const family of node.alternatives) {
        let positions = new Set([offset]);
        for (const child of family) {
          const next = new Set();
          for (const position of positions)
            for (const end of step(child, position)) next.add(end);
          positions = next;
        }
        for (const end of positions) ends.add(end);
      }
      return ends;
    }
    return step(id, 0).has(pattern.length);
  }
  return { raw, matches: pattern => match(0, pattern) };
}

const term = (category, raw, check) => ({category, raw, check});
const branch = (category, ...children) => ({category, children});
const dot = term('DOT', '.');
const selector = (...coordinate) => branch('selector', term('SUB', '_'), ...coordinate, term('SUB', '_'));
const statement = (...children) => branch('statement', ...children);

function inspectSyntax(test, ast) {
  const graph = syntaxGraph(ast, test.input.utf8);
  const expected = test.expected.observation ?? test.expected;
  let pattern;
  if (expected.selectorBase) {
    assert.equal(expected.innerCoordinate, 'GroupedBlock');
    pattern = [statement(branch('grouped', term('R_CONFIGURE', 'yı'),
      term('NAME', expected.selectorBase), selector(term('NAME', expected.innerSelectorBase),
        selector(branch('group', term('LP', '('), branch('body', term('LB', '{'),
          statement(term('INT', '1'), term('KEEP', 'tut'), dot), term('RB', '}')), term('RP', ')')))),
      term('VERB', 'sil')), dot)];
  } else if (expected.node === 'RootLoop') {
    assert.deepEqual(expected.statements, []);
    pattern = [];
  } else if (expected.shape) {
    const [add, [multiply, [negate, [select, base, [index]]], factor], addend] = expected.shape;
    assert.deepEqual([add, multiply, negate, select], ['Add', 'Multiply', 'Negate', 'Select']);
    pattern = [statement(branch('sum', branch('product', branch('unary', term('MINUS', '-'),
      branch('postfix', term('NAME', base), selector(term('INT', String(index))))),
    term('STAR', '*'), term('INT', String(factor))), term('PLUS', '+'), term('INT', String(addend))), dot)];
  } else if (expected.parameter) {
    const parameter = branch('parameter_value', term('ORD', expected.parameter.ordinal + '.'),
      term('PARAM_CONFIGURE', 'Parametreyi', n => n.surface.role === expected.parameter.role));
    pattern = [branch('declaration', term('CREATE'), term('MACRO'), term('COLON'),
      branch('signature', term('NAME', 'Tam Sayı')),
      branch('body', term('LB'), statement(branch('emit', parameter, term('KEEP'), dot)), term('RB')))];
  } else if (expected.selectors) {
    function selection([base, ...coordinates]) {
      const baseTerms = Array.isArray(base) ? selection(base) : [term('NAME', base)];
      const coordinatesWithCommas = coordinates.flatMap((value, index) => [
        ...(index ? [term('COMMA')] : []), ...(Array.isArray(value) ? selection(value) : [term('INT', String(value))]),
      ]);
      return [...baseTerms, selector(...coordinatesWithCommas)];
    }
    pattern = expected.selectors.map(value => statement(branch('postfix', ...selection(value)), dot));
  } else if (expected.selections) {
    pattern = expected.selections.map((selection, index) => {
      const coordinate = term(index === 0 ? 'INT' : 'SUBDIGITS', undefined, n =>
        JSON.stringify(n.span) === JSON.stringify(selection.span) &&
        Number(index === 0 ? n.surface.raw :
          [...n.surface.raw].map(c => c.codePointAt(0) - '₀'.codePointAt(0)).join('')) === selection.coordinate);
      return statement(branch('postfix', term('NAME', 'A'),
        index === 0 ? selector(coordinate) : branch('selector', coordinate)), dot);
    });
  } else if (expected.declarations) {
    assert.deepEqual(expected.declarations, ['Fiil', 'NESNE']);
    assert.equal(expected.arity, 0);
    pattern = [
      branch('declaration', term('CREATE'), term('MACRO', '|F|'), term('COLON'),
        branch('signature', term('LP'), term('RP')),
        branch('body', term('LB'), statement(term('INT', '1'), term('KEEP'), dot), term('RB'))),
      branch('declaration', term('CREATE'), term('MACRO', '|X|'), term('COLON'),
        branch('body', term('LB'), term('RB'))),
      statement(branch('command', term('BARE', 'F'), dot)),
    ];
  } else if (expected.targets) {
    assert.equal(expected.pipelineArguments.length, expected.targets.length);
    pattern = expected.targets.map((target, index) => {
      const argument = branch('expression', term('INT', String(expected.pipelineArguments[index])));
      const callable = term('VERB', target);
      return statement(index === 0
        ? branch('pipeline', argument, term('RIGHT'), callable)
        : branch('pipeline', callable, term('LEFT'), argument), dot);
    });
  } else {
    return ['PENDING', 'AST projection does not cover this observation'];
  }
  assert(graph.matches(pattern), 'Missing complete connected syntax derivation');
  return ['PASS', ['CALL.RAW-SUM', 'SELECT.NESTED'].includes(test.id)
    ? 'original unrestricted syntax evidence' : 'connected source-backed AST'];
}

function run(group, test, old, context = contextOf(test), check = inspect) {
  const result = { group, id: test.id, stage: test.stage };
  if (!applicable.has(test.stage)) return { ...result, status: 'PENDING', detail: 'outside front-end' };
  const input = test.input;
  const bytes = 'hex' in input ? Buffer.from(input.hex, 'hex') : Buffer.from(input.utf8);
  const command = old ? config.legacy[test.stage] : config.v6;
  try {
    const response = invoke(command, {
      version: 1, language: old ? '0.5.1' : '6.0', id: test.id, stage: test.stage,
      input: { sourceId: input.sourceId, bytesBase64: bytes.toString('base64') },
      context: old ? null : context,
    });
    const [status, detail] = check(test, response, old);
    return { ...result, status, detail };
  } catch (error) {
    return { ...result, status: 'FAIL', detail: error.message };
  }
}

const results = [];
for (const [i, test] of historic.entries()) {
  if (parserOnly || !applicable.has(test.stage)) continue;
  if (!focused) results.push(run('legacy', test, true));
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
for (const fixture of candidates) {
  if ((parserOnly || focused) && applicable.has(fixture.stage) && fixture.stage !== 'parser') continue;
  results.push(run('v6-design', fixture, false,
    fixture.id === override.fixture ? override.catalogue : contextOf(fixture)));
}

function callShape(test, response, receiverCategory, receiver, role, placement) {
  assert.equal(response.status, 'ok');
  const graph = syntaxGraph(response.ast, test.input.utf8);
  const callable = term('VERB', 'yazdır');
  const text = term('TEXT', '"x"');
  const postfix = receiverCategory === 'TRANSFER';
  let surface;
  const receiverTerm = term(receiverCategory, undefined, n => {
    if (n.surface.placement !== placement || graph.raw(n.surface.nameSpan) !== receiver ||
        graph.raw(n.surface.roleSpan) !== role) return false;
    if (!postfix && (n.surface.nameSpan.start[0] !== 0 || n.surface.nameSpan.end[0] !== 8 ||
        n.surface.roleSpan.start[0] !== 9 || n.surface.roleSpan.end[0] !== 12)) return false;
    surface = n.surface;
    return true;
  });
  const operand = postfix ? branch('operand', text, term('R_CONFIGURE', 'yı',
    n => n.surface.placement === 'PostfixJoined')) : branch('operand', text);
  assert(graph.matches([statement(branch('external', receiverTerm, branch('arguments', operand), callable), dot)]),
    'Expected connected receiver, literal argument and callable');
  return surface;
}

for (const [suffix, catalogue] of [
  ['UNRESTRICTED', null],
  ['MULTIWORD-ONLY', { names: ['Konsol a'], verbs: ['yazdır'] }],
]) {
  results.push(run('context-control', {
    ...literalPrefix, id: 'ECTX-001.' + suffix,
  }, false, catalogue, (test, response) => {
    const receiver = callShape(test, response, 'CONFIGURE', 'Konsol a', 'yı', 'PostfixSeparated');
    assert.deepEqual([receiver.nameSpan.start[0], receiver.nameSpan.end[0]], [0, 8]);
    assert.deepEqual([receiver.roleSpan.start[0], receiver.roleSpan.end[0]], [9, 12]);
    return ['PASS', 'syntax candidate preserved; no Binder result'];
  }));
}
results.push(run('context-control', {
  ...literalPostfix, id: 'ECTX-001.POSTFIX-SYNTAX', stage: 'parser',
}, false, override.catalogue, (test, response) => {
  callShape(test, response, 'TRANSFER', 'Konsol', 'a', 'PostfixSeparated');
  return ['PASS', 'postfix syntax only; original Binder outcome remains PENDING'];
}));
function r2Case(id, utf8, context, check) {
  results.push(run('r2-control', { id, stage: 'parser', input: { utf8, sourceId: 'probe.ns' } },
    false, context, (test, response) => {
      check(test, response);
      return ['PASS', response.status === 'diagnostic'
        ? response.diagnostic.code + ' ' + JSON.stringify(response.diagnostic.span) : 'connected production AST'];
    }));
}

function qualifiedControls() {
  const simple = { names: ['Sys.Panel'], verbs: ['sil'] };
  for (const [variant, coordinate] of [['ASCII', '_6_'], ['UNICODE', '₆']]) {
    const base = 'Sys.Panel' + coordinate;
    for (const [placement, operation] of [
      ['PrefixSeparated', 'yı ' + base], ['PrefixJoined', 'yı' + base],
      ['PostfixJoined', base + 'yı'], ['PostfixSeparated', base + ' yı'],
    ]) {
      r2Case('QUALIFIED.' + variant + '.' + placement, operation + ' sil.', simple, (test, response) => {
        assert.equal(response.status, 'ok');
        const source = test.input.utf8;
        const at = (raw, from = 0) => {
          const offset = source.indexOf(raw, from);
          assert(offset >= 0);
          const start = source.slice(0, offset);
          const end = start + raw;
          const location = text => [Buffer.byteLength(text), 1, [...text].length + 1];
          return { sourceId: test.input.sourceId, start: location(start), end: location(end) };
        };
        const spanIs = (raw, from) => n => JSON.stringify(n.span) === JSON.stringify(at(raw, from));
        const name = term('NAME', 'Sys.Panel', spanIs('Sys.Panel'));
        const digit = variant === 'ASCII' ? '6' : '₆';
        const digitTerm = term(variant === 'ASCII' ? 'INT' : 'SUBDIGITS', digit, spanIs(digit));
        const index = { ...branch('selector', ...(variant === 'ASCII'
          ? [term('SUB', '_'), digitTerm, term('SUB', '_')] : [digitTerm])),
          check: spanIs(coordinate) };
        const role = term('R_CONFIGURE', 'yı', n => spanIs('yı')(n) &&
          n.surface.role === 'Configure' && n.surface.placement === placement &&
          JSON.stringify(n.surface.roleSpan) === JSON.stringify(at('yı')));
        const selected = branch('qualified_selection', name, index);
        const operand = placement.startsWith('Prefix') ? [role, selected] : [selected, role];
        const pattern = [statement(branch('grouped', ...operand, term('VERB', 'sil', spanIs('sil'))), dot)];
        assert(syntaxGraph(response.ast, source).matches(pattern));
        // The callable remains present in the mutated array, but no family
        // carries it. An incomplete selector still has its original span.
        if (variant === 'ASCII' && placement === 'PrefixSeparated') {
          for (const cut of ['VERB', 'INT']) {
            const disconnected = response.ast.map(node => ({
              ...node, alternatives: node.alternatives.filter(family =>
                !family.some(id => response.ast[id].category === cut)),
            }));
            assert(!syntaxGraph(disconnected, source).matches(pattern), 'Disconnected ' + cut);
          }
        }
      });
    }
  }
  const scope = { names: ['Sys.Panel', 'Ekran', 'Oda', 'B', 'Konsol', 'Ekranın', 'inEkran'], verbs: ['sil', 'ekle'] };
  const name = term('NAME', 'Sys.Panel');
  const s6 = branch('qualified_selection', name, branch('selector', term('SUBDIGITS', '₆')));
  const enters = [term('ENTER', 'Ekrandaki'), term('ENTER', 'Odadaki')];
  const scopedCases = [
    ['SCOPE-NESTED', 'Ekrandaki Odadaki yı Sys.Panel_B₆_ sil.',
      [branch('grouped', ...enters, term('R_CONFIGURE', 'yı'),
        branch('qualified_selection', name, selector(branch('postfix', term('NAME', 'B'),
          branch('selector', term('SUBDIGITS', '₆'))))), term('VERB', 'sil')), dot]],
    ['READ-TUT', 'Ekrandaki Odadaki Sys.Panel₆ ın tut.',
      [branch('emit', ...enters, s6, term('R_READ', 'ın'), term('KEEP', 'tut'), dot)]],
    ['ARGUMENT', 'Konsol a Ekrandaki Odadaki ınSys.Panel₆ ekle.',
      [branch('external', term('TRANSFER', 'Konsol a'),
        branch('arguments', branch('operand', ...enters, term('R_READ', 'ın'), s6)),
        term('VERB', 'ekle')), dot]],
    ['TERMINATOR', 'ınSys.Panel. yı Sys.Panel₆ sil.', null],
    ['DISTINCT', 'yı Sys.Panel_(inEkranın)_ sil.', null],
  ];
  for (const [id, source, shape] of scopedCases) {
    r2Case('QUALIFIED.' + id, source, scope, (_, response) => {
      assert.equal(response.status, 'ok');
      const graph = syntaxGraph(response.ast, source);
      if (shape) assert(graph.matches([statement(...shape)]));
      else if (id === 'TERMINATOR')
        assert(graph.matches([statement(term('READ', 'ınSys.Panel'), dot),
          statement(branch('grouped', term('R_CONFIGURE', 'yı'), s6, term('VERB', 'sil')), dot)]));
      else
        for (const base of ['Ekranın', 'inEkran']) {
          const read = term('READ', 'inEkranın', n => graph.raw(n.surface.nameSpan) === base);
          assert(graph.matches([statement(branch('grouped', term('R_CONFIGURE', 'yı'),
            branch('qualified_selection', name, selector(branch('group', term('LP'), read, term('RP')))), term('VERB', 'sil')), dot)]));
        }
    });
  }
  for (const [id, source] of [
    ['GAP-DOT', 'yı Sys. Panel₆ sil.'], ['INCOMPLETE-DOT', 'yı Sys._6_ sil.'],
    ['INCOMPLETE-COORD', 'yı Sys.Panel__ sil.'], ['DOUBLE-ROLE', 'yı Sys.Panel₆ yı sil.'],
    ['NONNAME-PREFIX', 'Konsol a yı "x" ekle.'], ['NO-BARE', 'Sys.Panel.'],
  ])
    r2Case('QUALIFIED.REJECT.' + id, source, scope, (_, r) => {
      assert.equal(r.status, 'diagnostic');
      subset(r.diagnostic, { stage: 'parser', code: 'E_PARSE' });
    });
}

function catalogueControls() {
  const source = 'ın Uzun\tAd. ın Uzun   Ad. ın Sys.I\u0307ş. 1 >> Sys.Uzun\tFiil.';
  const canonical = { names: ['uzun ad', 'sys.iş'], verbs: ['sys.uzun fiil'] };
  let canonicalAst;
  for (const [id, context] of [
    ['CANONICAL', canonical],
    ['RAW-TAB', { names: ['Uzun\tAd', 'Sys.I\u0307ş'], verbs: ['Sys.Uzun\tFiil'] }],
    ['RAW-SPACES', { names: ['Uzun   Ad', 'Sys.İş'], verbs: ['Sys.Uzun   Fiil'] }],
  ])
    r2Case('CATALOGUE.' + id, source, context, (_, r) => {
      assert.equal(r.status, 'ok');
      assert(syntaxGraph(r.ast, source).matches([
        statement(term('READ', 'ın Uzun\tAd'), dot), statement(term('READ', 'ın Uzun   Ad'), dot),
        statement(term('READ', 'ın Sys.I\u0307ş'), dot),
        statement(branch('pipeline', branch('expression', term('INT', '1')),
          term('RIGHT', '>>'), term('VERB', 'Sys.Uzun\tFiil')), dot),
      ]));
      if (id === 'CANONICAL') canonicalAst = r.ast;
      else assert.deepEqual(r.ast, canonicalAst);
    });
}

if (focused) {
  qualifiedControls();
  catalogueControls();
  assert.equal(results.filter(r => r.group === 'r2-control').length, 22);
}

function selfBindChecks() {
  const id = 'BIND.INNER-BORROW-BIND';
  const fixture = historic.find(test => test.id === id);
  const entry = migration.find(test => test.historicalId === id);
  assert.equal(entry.disposition, 'retained');
  assert.equal(entry.producingStage, 'permission');
  assert.equal(fixture.expected.diagnostic.code, 'E_PERMISSION');
  assert.equal(fixture.setup.convention, 'external');
  const input = entry.input ?? fixture.input;

  const colon = term('COLON', ':');
  const empty = branch('list_value', term('LS', '['), term('RS', ']'));
  const self = term('SELF', 'bu');
  const bind = (target, rhs) => statement(branch('bind', target, colon, branch('expression', rhs), dot));
  const body = (...statements) => branch('body', term('LB', '{'), ...statements, term('RB', '}'));
  const signature = branch('signature', term('NAME', 'Konsol'));
  const callable = (...statements) => branch('declaration', term('CREATE'), term('MACRO', '|F|'),
    colon, signature, body(...statements));
  const historicalSpan = {sourceId: input.sourceId, start: [23, 1, 23], end: [25, 1, 25]};
  const colonSpan = {sourceId: input.sourceId, start: [25, 1, 25], end: [26, 1, 26]};
  const sameSpan = (actual, expected) => JSON.stringify(actual) === JSON.stringify(expected);
  const projected = {names: ['Konsol', 'bu'], verbs: ['F']};

  function request(test, stage, context) {
    return invoke(config.v6, {
      version: 1, language: '6.0', stage, id: test.id, context,
      input: {sourceId: test.input.sourceId, bytesBase64: Buffer.from(test.input.utf8).toString('base64')},
    });
  }

  function checkCase(suffix, source, pattern, scopes, context = null, sourceId = 'self-bind.ns') {
    const test = {id: 'SELF-BIND.' + suffix, stage: 'parser', input: {sourceId, utf8: source}};
    results.push(run('self-bind', test, false, context, (_, response) => {
      if (!pattern) {
        assert.equal(response.status, 'diagnostic');
        subset(response.diagnostic, {stage: 'parser', code: 'E_PARSE'});
        return ['PASS', 'parser E_PARSE ' + JSON.stringify(response.diagnostic.span)];
      }
      assert.equal(response.status, 'ok');
      assert(syntaxGraph(response.ast, source).matches(pattern), 'Missing connected ordered derivation');
      assert(!response.ast.some(n => ['NAME', 'TARGET'].includes(n.category) && n.surface?.raw === 'bu'));
      const declaration = request(test, 'declaration', null);
      assert.equal(declaration.status, 'ok');
      assert.deepEqual(declaration.diagnostics, []);
      assert.equal(declaration.scopes.length, scopes.length);
      const byId = new Map(declaration.scopes.map(s => [s.scopeId, s]));
      const allSymbols = declaration.scopes.flatMap(s => s.symbols);
      assert.equal(new Set(allSymbols.map(s => s.symbolId)).size, allSymbols.length);
      assert(!allSymbols.some(s => s.canonicalName === 'bu' || s.rawName === 'bu'));
      for (const [index, scope] of declaration.scopes.entries()) {
        const {parent, slots, call} = scopes[index];
        assert.equal(scope.parentScopeId === null ? null : declaration.scopes.indexOf(byId.get(scope.parentScopeId)), parent);
        assert.deepEqual(scope.symbols.filter(s => s.kind === 'BindSlot').map(s => s.rawName), slots);
        if (call) {
          const f = scope.symbols.find(s => s.rawName === 'F');
          assert.equal(f.kind, 'Callable');
          assert.equal(f.signatures.length, 1);
          assert.deepEqual(f.signatures[0].parameters.map(p => p.typeText), ['Konsol']);
          assert.deepEqual(f.signatures[0].bodySpan, declaration.scopes[index + 1].span);
        }
      }
      if (source === input.utf8) {
        const lex = request(test, 'token', context);
        assert.equal(lex.status, 'ok');
        const token = lex.tokens.find(t => t.raw === 'bu');
        assert.equal(token.kind, 'Keyword');
        assert.deepEqual(token.span, historicalSpan);
        return ['PASS', 'Keyword and connected SELF [23,25), colon [25,26), [] RHS, DOT and B1 without slot'];
      }
      return ['PASS', 'connected production Parser and B1 scopes'];
    }));
  }

  const root = (slots = [], call = false) => ({parent: null, slots, call});
  const inner = (parent, slots = []) => ({parent, slots});
  const historicalBind = statement(branch('bind',
    term('SELF', 'bu', n => sameSpan(n.span, historicalSpan)),
    term('COLON', ':', n => sameSpan(n.span, colonSpan)),
    branch('expression', empty), dot));
  for (const [suffix, context] of [['HISTORICAL-DEFAULT', null], ['HISTORICAL-CATALOGUE', projected]])
    checkCase(suffix, input.utf8, [callable(historicalBind)], [root([], true), inner(0)], context, input.sourceId);
  checkCase('ORDINARY-SLOT-REUSE', 'X: []. X: [].', [bind(term('TARGET', 'X'), empty), bind(term('TARGET', 'X'), empty)], [root(['X'])]);
  checkCase('RHS-SELF', 'X: bu.', [bind(term('TARGET', 'X'), self)], [root(['X'])], {names:['X', 'bu'], verbs:[]});
  checkCase('RHS-SELF-REFERENCE', 'X: budaki Yenile.',
    [bind(term('TARGET', 'X'), branch('reference', term('ENTER', 'budaki'), term('NAME', 'Yenile')))], [root(['X'])]);
  checkCase('ROOT-SELF', 'bu: [].', [bind(self, empty)], [root()], projected);
  checkCase('NESTED-AND-REPEATED-SELF', 'oluştur |F|: Konsol { bu: []. { bu: []. bu: []. } }',
    [callable(bind(self, empty), statement(body(bind(self, empty), bind(self, empty))))],
    [root([], true), inner(0), inner(1)]);
  checkCase('RHS-BODY-SLOTS', 'X: ({ Y: []. bu: []. }).',
    [bind(term('TARGET', 'X'), branch('group', term('LP'), body(bind(term('TARGET', 'Y'), empty), bind(self, empty)), term('RP')))],
    [root(['X']), inner(0, ['Y'])]);

  for (const [suffix, source] of [
    ['MISSING-RHS', 'bu: .'], ['MISSING-COLON', 'bu [].'], ['MISSING-DOT', 'bu: []'],
    ['ROLE-TARGET', 'bu nun: [].'], ['INDEX-TARGET', 'bu_1_: [].'], ['DOTTED-TARGET', 'bu.X: [].'],
  ]) checkCase(suffix, source, null, [], projected);
}

if (selfBindOnly) {
  selfBindChecks();
  assert.equal(results.filter(r => r.group === 'self-bind').length, 14);
}

const totals = {};
const seenResults = new Set();
for (const result of results) {
  const resultKey = result.group + '/' + result.id;
  assert(!seenResults.has(resultKey), 'Duplicate result: ' + resultKey);
  seenResults.add(resultKey);
  console.log(JSON.stringify(result));
  const key = result.group + '/' + result.stage;
  totals[key] ??= {};
  totals[key][result.status] = (totals[key][result.status] ?? 0) + 1;
}
console.log(JSON.stringify({ totals }));
const requiredParser = [
  'CALL.MISSING-VERB', 'CALL.MISSING-COMMA', 'CALL.RAW-SUM', 'SELECT.NESTED',
  'ORD.TRANSFER-NOT-VALUE', 'CALL.LITERAL-PREFIX', 'CALL.ROLE-NOT-A-VERB',
  'CALL.NONNAME-SEPARATED-POSTFIX', 'SELECT.SCOPED.MISSING-BASE', 'SELECT.SCOPED.MISSING-COORDINATE',
];
const ids = (group, stage) => results.filter(r => r.group === group && r.stage === stage).map(r => r.id).sort();
assert.deepEqual(ids('v6-design', 'parser'), requiredParser.sort());
assert.deepEqual(ids('context-control', 'parser'), [
  'ECTX-001.MULTIWORD-ONLY', 'ECTX-001.POSTFIX-SYNTAX', 'ECTX-001.UNRESTRICTED',
]);
assert.deepEqual(['binder', 'declaration', 'permission'].map(stage =>
  totals['v6-design/' + stage]?.PENDING), [50, 15, 3]);
if (!parserOnly) {
  for (const stage of applicable) {
    const expectedIds = historic.flatMap((test, index) => {
      if (!applicable.has(test.stage)) return [];
      const entry = migration[index];
      const actualStage = entry.disposition === 'superseded' ? test.stage : entry.targetStage;
      return actualStage === stage ? [test.id] : [];
    });
    assert.deepEqual(ids('migration', stage), expectedIds.sort());
  }
  assert.deepEqual(['source', 'token', 'parser'].map(stage =>
    results.filter(r => r.group === 'migration' && r.stage === stage && r.status !== 'SUPERSEDED').length),
  [2, 22, 15]);
  assert.equal(results.filter(r => r.group === 'migration' && r.status === 'SUPERSEDED').length, 3);
}
process.exitCode = results.some(r => applicable.has(r.stage) &&
  r.status !== 'PASS' && r.status !== 'SUPERSEDED') ? 1 : 0;
