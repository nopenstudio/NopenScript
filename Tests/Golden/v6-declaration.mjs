import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { readFileSync } from 'node:fs';

const read = name => JSON.parse(readFileSync(new URL(name, import.meta.url), 'utf8'));
const frozen = read('v6.0/candidates.json').vectors.filter(x => x.stage === 'declaration');
const historical = new Map(read('corpus.json').cases.map(x => [x.id, x]));
const migrated = read('v6.0/migration.json').cases.filter(x => x.targetStage === 'declaration')
  .map(x => historical.get(x.historicalId));
const config = read('v6-frontend.config.json');
const packageLocation = packageRef => ({ packageRef });

assert.deepEqual(frozen.map(test => test.id), [
  'DECL.POSTFIX.ORDER-A', 'DECL.POSTFIX.ORDER-B', 'DECL.PREFIX', 'DECL.POSTFIX.READ', 'DECL.NFC',
  'DECL.TURKISH', 'DECL.CHILD', 'DECL.SIBLINGS', 'DECL.SHADOW', 'DECL.IMPORT', 'DECL.ALIAS',
  'DECL.SEPARATED', 'DECL.DISTINCT-OWNER', 'DECL.NT-ILE-ALIAS', 'DECL.SAME-KEY-DUPLICATE',
]);
assert.deepEqual(migrated.map(test => test.id), [
  'BIND.DUPLICATE', 'BIND.BUILTIN-REDECLARE', 'BIND.NFC-DUP', 'BIND.QUALIFIED-OLD-ALIAS',
]);

function metadata(test) {
  const env = test.environment ?? test.setup ?? {};
  return {
    moduleId: test.input.sourceId,
    ntMode: env.projectMode === 'nt',
    imports: (env.imports ?? []).map(item => ({
      localName: item.localName, kind: 'Object', entityId: item.provider + '/' + item.export, ownerPath: [],
      origin: packageLocation(item.provider + '/' + item.export),
    })),
    aliases: Object.entries(env.aliases ?? {}).map(([name, terminal]) => ({
      name, terminal, ownerPath: [], insertion: packageLocation('fixture:' + test.id + '/nt-alias'),
    })),
  };
}

function actual(test, project = metadata(test), rejection = false) {
  const [command, ...args] = config.v6;
  const input = {
    version: 1, language: '6.0', stage: 'declaration', id: test.id, project,
    input: { sourceId: test.input.sourceId, bytesBase64: Buffer.from(test.input.utf8).toString('base64') },
  };
  const run = spawnSync(command, args, {
    input: JSON.stringify(input), encoding: 'utf8', maxBuffer: 8 * 1024 * 1024, timeout: 15_000,
  });
  assert.ifError(run.error);
  assert.equal(run.status, 0, run.stderr);
  const response = JSON.parse(run.stdout);
  assert.equal(response.stage, 'declaration');
  assert.equal(response.targetStage, 'declaration');
  assert.equal(response.id, test.id);
  assert.equal(response.language, '6.0');
  if (rejection) {
    assert.equal(response.status, 'invalid-input');
    assert.equal(response.error.kind, 'invalid-declaration-metadata');
    assert(!Object.hasOwn(response, 'scopes') && !Object.hasOwn(response, 'diagnostics'),
      'Malformed metadata must not publish scopes or source diagnostics');
    return response;
  }
  assert(['ok', 'diagnostic'].includes(response.status), 'Mandatory declaration result unsupported');
  assert(Array.isArray(response.scopes), 'Real declaration stage must return the scope result');
  return response;
}

function sourceRaw(test, span) {
  assert.equal(span.sourceId, test.input.sourceId);
  const bytes = Buffer.from(test.input.utf8);
  for (const pos of [span.start, span.end]) {
    const prefix = bytes.subarray(0, pos[0]).toString();
    const lines = prefix.split(/\r\n|\r|\n/);
    assert.deepEqual(pos.slice(1), [lines.length, [...lines.at(-1)].length + 1]);
  }
  return bytes.subarray(span.start[0], span.end[0]).toString();
}

function check(test, response) {
  const expected = test.expected;
  if (expected.accepted) {
    assert.equal(response.status, 'ok');
    assert.equal(response.diagnostics.length, 0);
    const byName = name => response.scopes.filter(s => s.symbols.some(e => e.rawName === name));
    const [arab] = byName('Arab');
    const [araba] = byName('Araba');
    assert(arab && araba && arab.scopeId !== araba.scopeId);
    assert.equal(arab.parentScopeId, araba.parentScopeId);
    if (expected.mutuallyVisible === false) {
      assert.equal(arab.ownerSymbolId, null);
      assert.equal(araba.ownerSymbolId, null);
    } else {
      const root = response.scopes.find(s => s.scopeId === arab.parentScopeId);
      assert.deepEqual([arab.ownerSymbolId, araba.ownerSymbolId],
        ['A', 'B'].map(raw => root.symbols.find(s => s.rawName === raw).symbolId));
      assert.deepEqual(arab.symbols.find(s => s.rawName === 'Arab').path, ['a', 'arab']);
      assert.deepEqual(araba.symbols.find(s => s.rawName === 'Araba').path, ['b', 'araba']);
    }
    return;
  }
  assert.equal(response.status, 'diagnostic');
  const [d] = response.diagnostics;
  assert.equal(d.stage, 'declaration');
  assert.equal(d.code, expected.diagnostic.code);
  if (expected.diagnostic.span) assert.deepEqual(d.primarySpan, expected.diagnostic.span);
  if (d.code === 'E_OPERATOR_CONFLICT') {
    for (const [key, got] of [['base',d.base], ['expanded',d.canonicalKey], ['operator',d.operator]])
      if (key in expected) assert.equal(got, expected[key]);
    const [base] = d.related;
    assert.equal(base.canonicalKey, d.base);
    const expandedRaw = sourceRaw(test, d.primarySpan);
    const expandedSymbol = response.scopes.flatMap(scope => scope.symbols).find(s =>
      s.canonicalName === d.canonicalKey && s.rawName === expandedRaw);
    assert(expandedSymbol);
    assert.equal(expandedSymbol.declaration.span.start[0], d.primarySpan.start[0]);
    assert.equal(expandedSymbol.declaration.span.end[0], d.primarySpan.end[0]);
    if (expected.primary) assert.equal(expandedRaw, expected.primary);
    if (expected.path) {
      assert.deepEqual(expandedSymbol.path, [...expected.path.map(s => s.toLowerCase()), d.canonicalKey]);
      assert.deepEqual(d.path, expandedSymbol.path.slice(0, -1));
    }
    if (expected.related === 'inner Arab') {
      assert.equal(sourceRaw(test, base.span), 'Arab');
      assert.equal(base.span.start[0], Buffer.byteLength(test.input.utf8.slice(0, test.input.utf8.lastIndexOf('Arab|'))));
      assert.equal(expected.ignored, 'shadowed outer Arab');
      assert.equal(d.related.filter(x => x.canonicalKey === 'arab').length, 1);
    } else if (expected.related) {
      assert.equal(sourceRaw(test, base.span), expected.related);
    }
    if (!base.span) {
      assert.equal(base.locator.kind, 'package');
      const [imported] = test.environment.imports;
      assert.equal(base.locator.packageRef, imported.provider + '/' + imported.export);
    } else {
      const raw = sourceRaw(test, base.span);
      const declaration = response.scopes.flatMap(scope => scope.symbols).find(s =>
        s.canonicalName === base.canonicalKey && s.rawName === raw &&
        s.declaration.span?.start[0] === base.span.start[0]);
      assert(declaration);
      assert.equal(declaration.declaration.span.end[0], base.span.end[0]);
    }
  } else if (d.code === 'E_ALIAS') {
    assert.equal(d.primarySpan, null);
    assert.equal(d.locator.kind, 'package');
    assert.equal(d.locator.packageRef, 'fixture:' + test.id + '/nt-alias');
  } else {
    const [prior] = d.related;
    if (test.id === 'BIND.BUILTIN-REDECLARE') {
      assert.equal(prior.canonicalKey, 'yazı');
      assert.equal(prior.span, null);
      assert.equal(prior.locator.packageRef, 'nopen:v6.0/builtins');
    } else if (test.id === 'BIND.NFC-DUP') {
      assert.equal(prior.canonicalKey, 'güç');
      assert.equal(sourceRaw(test, prior.span), 'Güç');
    } else {
      assert.equal(sourceRaw(test, d.primarySpan), '|X|');
      const repeated = test.input.utf8.lastIndexOf('|X|');
      assert.equal(d.primarySpan.start[0], Buffer.byteLength(test.input.utf8.slice(0, repeated)));
      assert.equal(prior.canonicalKey, 'x');
      assert.equal(sourceRaw(test, prior.span), 'X');
      assert(prior.span.start[0] < d.primarySpan.start[0]);
    }
  }
}

let failed = 0;
let targetedCount = 0;
const seenIds = new Set();
for (const [group, tests] of [['v6-declaration', frozen], ['migration-declaration', migrated]])
  for (const test of tests) {
    assert(!seenIds.has(test.id), 'Duplicate mandatory case ' + test.id);
    seenIds.add(test.id);
    try {
      const response = actual(test);
      check(test, response);
      const d = response.diagnostics[0];
      console.log(JSON.stringify({ group, id: test.id, status: 'PASS', code: d?.code, primarySpan: d?.primarySpan,
        related: d?.related, workUnits: response.workUnits, workLimit: response.workLimit }));
    } catch (error) {
      failed++;
      console.log(JSON.stringify({ group, id: test.id, status: 'FAIL', detail: error.message }));
    }
  }


function fixture(id, utf8, environment) {
  return { id, input: { utf8, sourceId: 'targeted.ns' }, environment };
}

function targeted(id, utf8, verify, overrides = {}) {
  assert(!seenIds.has(id), 'Duplicate mandatory control ' + id);
  seenIds.add(id);
  targetedCount++;
  const test = fixture(id, utf8);
  try {
    const response = actual(test, { ...metadata(test), ...overrides });
    verify(response, test);
    console.log(JSON.stringify({ group: 'targeted', id, status: 'PASS', workUnits: response.workUnits, workLimit: response.workLimit }));
  } catch (error) {
    failed++;
    console.log(JSON.stringify({ group: 'targeted', id, status: 'FAIL', detail: error.message }));
  }
}

function diagnostics(response, codes) {
  assert.deepEqual(response.diagnostics.map(d => d.code), codes);
  assert.equal(response.status, codes.length ? 'diagnostic' : 'ok');
}

for (const [family, role] of [['Read','ın'], ['Transfer','a'], ['Configure','yı'],
  ['Inner','dan'], ['Enter','daki'], ['Explicit','mek']]) {
  const basis = family === 'Explicit' ? 'oluştur |Kavram|: () { }' : 'oluştur |Kavram|.';
  for (const [placement, expanded] of [
    ['prefix-joined', role + 'Kavram'], ['prefix-separated', role + ' Kavram'],
    ['postfix-joined', 'Kavram' + role], ['postfix-separated', 'Kavram ' + role],
  ]) {
    targeted(family + '/' + placement, basis + ' oluştur |' + expanded + '|.', (response, test) => {
      diagnostics(response, ['E_OPERATOR_CONFLICT']);
      const [d] = response.diagnostics;
      assert.equal(d.base, 'kavram');
      assert.equal(d.operator, role);
      assert.equal(sourceRaw(test,d.primarySpan), expanded);
      assert.equal(sourceRaw(test,d.related[0].span), 'Kavram');
    });
  }
}

targeted('lone-rolelike', 'oluştur |Araba|. oluştur |daki|.', r => diagnostics(r, []));
targeted('outer-visible', 'oluştur |Arab|. { oluştur |Araba|. }', (r,t) => {
  diagnostics(r, ['E_OPERATOR_CONFLICT']);
  assert.equal(sourceRaw(t,r.diagnostics[0].related[0].span), 'Arab');
});
targeted('same-key-shadows', 'oluştur |Arab|. { oluştur |Arab|. }', r => diagnostics(r, []));
targeted('bind-slot-preknown', 'oluştur |Arab|. Araba: 1. Araba: 2.', r => {
  diagnostics(r, ['E_OPERATOR_CONFLICT']);
  const root = r.scopes.find(s => s.parentScopeId === null);
  const slots = root.symbols.filter(s => s.kind === 'BindSlot');
  assert.equal(slots.length, 1);
  assert.equal(slots[0].canonicalName, 'araba');
});
targeted('signature-and-scope', 'oluştur |F|: |Tip Bir|, Tam Sayı { oluştur |Çocuk|. }', (r,t) => {
  diagnostics(r, []);
  const [root, body] = r.scopes;
  const f = root.symbols.find(s => s.rawName === 'F');
  assert.equal(f.kind, 'Callable');
  assert.equal(f.signatureId, f.signatures[0].id);
  assert.deepEqual(f.signatures[0].parameters.map(p => [p.typeText,p.declaredNominalType]),
    [['Tip Bir','tip bir'], ['Tam Sayı',null]]);
  assert.deepEqual(f.signatures[0].bodySpan, body.span);
  assert(f.signatures[0].span.end[0] < body.span.start[0]);
  assert.equal(sourceRaw(t, f.signatures[0].span), '|Tip Bir|, Tam Sayı');
  assert.equal(body.parentScopeId, root.scopeId);
  assert.equal(body.ownerSymbolId, null);
  assert.deepEqual(body.symbols[0].path, ['çocuk']);
});

const shared = (localName, ownerPath = []) => ({
  localName, kind: 'Object', entityId: 'provider/entity', ownerPath,
  origin: packageLocation('metafile/provider/entity'),
  insertion: packageLocation('project/insertion/' + localName),
});
for (const [id, imports] of [['forward',[shared('Arab'),shared('Araba')]],
  ['reverse',[shared('Araba'),shared('Arab')]]]) {
  targeted('same-entity-' + id, '', r => {
    diagnostics(r, ['E_OPERATOR_CONFLICT']);
    const [d] = r.diagnostics;
    assert.equal(d.base, 'arab');
    assert.equal(d.canonicalKey, 'araba');
    assert.equal(d.primarySpan, null);
    assert.deepEqual(d.related.map(x => x.locator.packageRef),
      ['metafile/provider/entity','project/insertion/Arab','project/insertion/Araba']);
    const names = r.scopes[0].symbols.filter(s => s.entityId === 'provider/entity');
    assert.equal(new Set(names.map(s => s.symbolId)).size,2);
  }, { imports });
}
for (const bound of ['Arab','Araba']) {
  const visible = bound === 'Arab' ? 'Araba' : 'Arab';
  targeted('qualified-import-' + bound, 'oluştur |Sys|: { oluştur |' + visible + '|. }', r => {
    diagnostics(r, ['E_OPERATOR_CONFLICT']);
    assert.deepEqual(r.scopes[1].symbols.filter(s => s.entityId).map(s => s.path), [['sys',bound.toLowerCase()]]);
    assert.deepEqual(r.diagnostics[0].path, ['sys']);
  }, { imports: [shared(bound,['SYS'])] });
}
targeted('bind-reuses-import', 'Arab: 1.', r => {
  diagnostics(r, []);
  assert.equal(r.scopes[0].symbols.filter(s => s.canonicalName === 'arab').length,1);
  assert.equal(r.scopes[0].symbols.find(s => s.canonicalName === 'arab').entityId,'provider/entity');
}, { imports: [shared('Arab')] });

const alias = (name, terminal = '+', ownerPath = []) =>
  ({ name, terminal, ownerPath, insertion: packageLocation('project/aliases/' + name) });
targeted('valid-alias-key', '1 + 2.', r => diagnostics(r, []), { ntMode: true, aliases: [alias('artı')] });
for (const name of ['ile','daki','+','satır\nsonu'])
  targeted('reserved-alias-' + JSON.stringify(name), '1 + 2.', r => diagnostics(r,['E_ALIAS']),
    { ntMode: true, aliases: [alias(name)] });
targeted('scoped-alias', 'oluştur |Sys|: { oluştur |Artı|. }', r => {
  diagnostics(r, ['E_ALIAS']);
  assert.equal(r.diagnostics[0].related[0].canonicalKey, 'artı');
}, { ntMode: true, aliases: [alias('artı','+',['sys'])] });
targeted('diagnostic-order', 'oluştur |Araba|. oluştur |X|. oluştur |Arab|. oluştur |X|.', r =>
  diagnostics(r,['E_OPERATOR_CONFLICT','E_DUPLICATE']));
targeted('unicode-horizontal', 'oluştur |IŞIK\tGüç|. oluştur |IŞIK   Güç  ın|.', r => {
  diagnostics(r,['E_OPERATOR_CONFLICT']);
  assert.equal(r.diagnostics[0].base,'ışık güç');
  assert.equal(r.diagnostics[0].canonicalKey,'ışık güç ın');
});

let grantObservation;
for (const grant of [0, 1023]) {
  const env = { imports: [{ provider: 'display', export: 'ConsolePanel', localName: 'Ekran' }], grant };
  const test = fixture('grant-' + grant, 'oluştur |Ekranın|.', env);
  targeted('grant-independent-' + grant, test.input.utf8, r => {
    diagnostics(r,['E_OPERATOR_CONFLICT']);
    if (grantObservation) assert.deepEqual(r.diagnostics, grantObservation);
    else grantObservation = r.diagnostics;
  }, metadata(test));
}

targeted('identity-and-order-stable', 'oluştur |A|: { oluştur |X|. } oluştur |F|: () { } { oluştur |A|. }', (r,t) => {
  diagnostics(r, []);
  const next = actual(t);
  assert.deepEqual(r, next);
  const allIds = r.scopes.flatMap(scope => scope.symbols.map(symbol => symbol.symbolId));
  assert.equal(new Set(allIds).size, allIds.length);
  const [root] = r.scopes;
  const outerA = root.symbols.find(s => s.rawName === 'A');
  const owned = r.scopes.find(scope => scope.ownerSymbolId === outerA.symbolId);
  const lexical = r.scopes.find(scope => !scope.ownerSymbolId && scope.parentScopeId === root.scopeId &&
    scope.symbols.some(symbol => symbol.rawName === 'A'));
  assert(owned && lexical);
  assert.deepEqual(owned.symbols[0].path, ['a','x']);
  assert.deepEqual(lexical.symbols[0].path, ['a']);
  assert.notEqual(lexical.symbols[0].symbolId, outerA.symbolId);
});

targeted('bad-owner-is-not-root', 'oluştur |Araba|.', r => {
  diagnostics(r, ['E_ALIAS']);
  assert(!r.scopes[0].symbols.some(symbol => symbol.entityId === 'provider/entity'));
  assert.equal(r.diagnostics[0].primarySpan, null);
}, { imports: [shared('Arab',['missing'])] });

targeted('qualified-package-owner', '', r => {
  diagnostics(r, ['E_OPERATOR_CONFLICT']);
  const root = r.scopes.find(scope => scope.scopeId === 0);
  const owner = root.symbols.find(symbol => symbol.rawName === 'Sys');
  const nested = r.scopes.find(scope => scope.ownerSymbolId === owner.symbolId);
  assert.equal(nested.span, null);
  assert.equal(nested.parentScopeId, null);
  assert.deepEqual(nested.symbols.map(symbol => symbol.path), [['sys','arab'],['sys','araba']]);
  assert.equal(r.diagnostics[0].primarySpan, null);
  assert.equal(r.diagnostics[0].locator.packageRef, 'metafile/provider/entity');
}, { imports: [shared('Arab',['Sys']), shared('Araba',['Sys']), shared('Sys')] });

targeted('lexical-owner-not-externally-qualified', '{ oluştur |Sys|: { oluştur |Araba|. } }', r => {
  diagnostics(r, ['E_ALIAS']);
  assert(r.scopes.every(scope => scope.symbols.every(symbol => symbol.entityId === null)));
}, { imports: [shared('Arab',['Sys'])] });

targeted('nested-built-in-reserved', '{ oluştur |F|: |Yazı| { } }', (r,t) => {
  diagnostics(r, ['E_DUPLICATE']);
  assert.equal(sourceRaw(t,r.diagnostics[0].primarySpan),'|Yazı|');
  assert.equal(r.diagnostics[0].related[0].span,null);
  assert.equal(r.diagnostics[0].related[0].locator.packageRef,'nopen:v6.0/builtins');
});

let r1Count = 0;
const r1Source = '\uFEFFoluştur |Ü|.\r\noluştur |Araba|.';
const pos = (byteOffset, line, column) => ({byteOffset,line,column});
const sourceLocation = (sourceId, start, end, extra = {}) => ({sourceId,span: {start,end},...extra});
const local = (start,end,extra) => sourceLocation('targeted.ns',start,end,extra);
const small = [pos(13,1,10),pos(15,1,11)];
const remote = (start,end,extra) => sourceLocation('remote.ns',start,end,{providerRef:'trusted/provider/map',...extra});
const imported = (...imports) => ({imports});
const firstImport = shared('Arab');
const conflicting = source => fixture('R1.conflict', source);

function r1Case(id, test, project, verify, rejected = false) {
  assert(!seenIds.has(id), 'Duplicate R1 case ' + id);
  seenIds.add(id);
  r1Count++;
  try {
    const response = actual({...test,id}, project, rejected);
    verify(response);
    console.log(JSON.stringify({group:'r1-metadata',id,status:'PASS',
      result:response.status, field:response.error?.field, workUnits:response.workUnits, workLimit:response.workLimit,
      diagnostic: response.diagnostics?.[0]}));
  } catch (error) {
    failed++;
    console.log(JSON.stringify({group:'r1-metadata',id,status:'FAIL',detail:error.message}));
  }
}

function rejects(id, overrides, field, test = conflicting(r1Source)) {
  const project = {...metadata(test),...overrides};
  r1Case(id, test, project, r => assert.equal(r.error.field,field), true);
}

function rejectsImport(id, fields, field, test) {
  rejects(id, imported({...firstImport,...fields}), 'project.imports[0].' + field, test);
}

for (const [label, entityId] of [['null',null],['empty',''],['whitespace',' \t']])
  rejectsImport('R1.entity-id-' + label, {entityId}, 'entityId');
for (const [label, moduleId] of [['null',null],['empty',''],['whitespace',' \t']])
  rejects('R1.module-id-' + label, {moduleId}, 'project.moduleId');
rejects('R1.null-import', {imports:[null]}, 'project.imports[0]');
rejects('R1.null-alias', {aliases:[null]}, 'project.aliases[0]');
rejects('R1.null-import-array', {imports:null}, 'project.imports');
rejects('R1.null-alias-array', {aliases:null}, 'project.aliases');
rejectsImport('R1.invalid-import-kind', {kind:'BindSlot'}, 'kind');
rejectsImport('R1.null-import-origin', {origin:null}, 'origin');
rejectsImport('R1.whitespace-local-name', {localName:' \n'}, 'localName');
for (const [label, ownerPath, field] of [
  ['null',null,'ownerPath'],['null-entry',[null],'ownerPath[0]'],
  ['blank-entry',[' '],'ownerPath[0]'],['dotted-entry',['Sys.Nested'],'ownerPath[0]'],
  ['bad-boundary',[' Sys'],'ownerPath[0]'],
]) rejectsImport('R1.import-owner-' + label, {ownerPath}, field);
rejects('R1.alias-owner-null-entry', {ntMode:true,aliases:[{...alias('artı'),ownerPath:[null]}]},
  'project.aliases[0].ownerPath[0]');
rejects('R1.alias-blank-terminal', {ntMode:true,aliases:[alias('artı',' ')]}, 'project.aliases[0].terminal');
rejects('R1.alias-null-location', {ntMode:true,aliases:[{...alias('artı'),insertion:null}]},
  'project.aliases[0].insertion');
rejects('R1.alias-malformed-location', {ntMode:true,aliases:[{...alias('artı'),
  insertion:local(pos(-3,0,0),pos(-1,0,0))}]}, 'project.aliases[0].insertion.span');
rejectsImport('R1.import-malformed-insertion', {insertion:local(pos(13,1,0),small[1])}, 'insertion.span');
rejectsImport('R1.malformed-nonconflicting', {origin:local(pos(-9,0,0),pos(-4,0,0))}, 'origin.span',
  conflicting(''));
for (const [label, origin, field] of [
  ['byte-negative',local(pos(-9,0,0),pos(-4,0,0)),'origin.span'],
  ['byte-reversed',local(small[1],small[0]),'origin.span'],
  ['line-zero',local(pos(13,0,10),small[1]),'origin.span'],
  ['column-zero',local(pos(13,1,0),small[1]),'origin.span'],
  ['line-reversed',local(pos(13,2,1),small[1]),'origin.span'],
  ['column-reversed',local(pos(13,1,12),small[1]),'origin.span'],
  ['zero-width-inconsistent',local(small[0],pos(13,1,11)),'origin.span'],
  ['empty-source',sourceLocation('',...small),'origin.sourceId'],
  ['blank-source',sourceLocation(' \n',...small),'origin.sourceId'],
  ['span-without-source',sourceLocation(null,...small),'origin'],
  ['source-without-span',{sourceId:'targeted.ns'},'origin'],
  ['mixed-fields',local(...small,{packageRef:'bundle'}),'origin'],
  ['missing-fields',{},'origin.packageRef'],
  ['blank-package',{packageRef:' \n'},'origin.packageRef'],
  ['local-provider',local(...small,{providerRef:'unneeded'}),'origin.providerRef'],
  ['local-out-of-bounds',local(small[0],pos(500,3,200)),'origin.span.end'],
  ['local-inside-utf8',local(small[0],pos(14,1,11)),'origin.span.end'],
  ['local-inside-bom',local(pos(1,1,1),small[0]),'origin.span.start'],
  ['local-inside-crlf',local(pos(18,1,13),pos(19,2,1)),'origin.span.start'],
  ['local-wrong-column',local(pos(13,1,9),small[1]),'origin.span.start'],
  ['local-wrong-line',local(small[0],pos(15,2,1)),'origin.span.end'],
  ['external-missing-provider',sourceLocation('remote.ns',...small),'origin.providerRef'],
  ['external-blank-provider',remote(...small,{providerRef:' '}),'origin.providerRef'],
  ['package-with-provider',{packageRef:'bundle',providerRef:'map'},'origin'],
  ['external-impossible-line-width',remote(pos(8,1,2),pos(9,2,7)),'origin.span'],
  ['external-impossible-column-width',remote(pos(8,1,2),pos(9,1,7)),'origin.span'],
  ['external-inconsistent-same-coordinates',remote(pos(8,1,2),pos(9,1,2)),'origin.span'],
]) rejectsImport('R1.locator-' + label, {origin}, field);

const bom = [pos(0,1,1),pos(3,1,1)];
const crlf = [pos(17,1,13),pos(19,2,1)];
const localProject = test => ({...metadata(test), ...imported({...firstImport,
  origin:local(...small),insertion:local(...crlf)})});
const valid = conflicting(r1Source);
r1Case('R1.local-bom-unicode-crlf-conflict', valid, localProject(valid), r => {
  diagnostics(r,['E_OPERATOR_CONFLICT']);
  const [detail] = r.diagnostics;
  assert.deepEqual(detail.primarySpan,{sourceId:'targeted.ns',start:[29,2,10],end:[34,2,15]});
  assert.deepEqual(detail.related[0].span,{sourceId:'targeted.ns',start:[13,1,10],end:[15,1,11]});
  assert.deepEqual(detail.related[1].span,{sourceId:'targeted.ns',start:[17,1,13],end:[19,2,1]});
});
r1Case('R1.local-bom-verified-span', valid, {...metadata(valid),...imported({
  ...firstImport,origin:local(...bom),insertion:local(pos(19,2,1),pos(19,2,1))})}, r => {
  diagnostics(r,['E_OPERATOR_CONFLICT']);
  assert.deepEqual(r.diagnostics[0].related[0].span,{sourceId:'targeted.ns',start:[0,1,1],end:[3,1,1]});
  assert.deepEqual(r.diagnostics[0].related[1].span,{sourceId:'targeted.ns',start:[19,2,1],end:[19,2,1]});
});
r1Case('R1.external-provider-and-package', valid, {...metadata(valid),...imported({
  ...firstImport,origin:remote(pos(57,3,8),pos(63,3,13)),insertion:packageLocation('manifest/import/Arab')})}, r => {
  diagnostics(r,['E_OPERATOR_CONFLICT']);
  const [external, insertion] = r.diagnostics[0].related;
  assert.deepEqual(external.span,{sourceId:'remote.ns',start:[57,3,8],end:[63,3,13]});
  assert.deepEqual(external.locator,{kind:'source',sourceId:'remote.ns',providerRef:'trusted/provider/map'});
  assert.equal(insertion.span,null);
  assert.equal(insertion.locator.packageRef,'manifest/import/Arab');
});
r1Case('R1.alias-valid-local-insertion', valid, {...metadata(valid),ntMode:true,
  aliases:[{...alias('ile','>>'),insertion:local(...small)}]}, r => {
  diagnostics(r,['E_ALIAS']);
  assert.deepEqual(r.diagnostics[0].primarySpan,{sourceId:'targeted.ns',start:[13,1,10],end:[15,1,11]});
});
for (const [label, sourceId] of [['null',null],['empty',''],['whitespace',' \t']]) {
  const test = {id:'source', input:{utf8:'.',sourceId}};
  rejects('R1.primary-source-id-' + label, {}, 'sourceId', test);
}
assert.equal(r1Count, 58);

const r2Test = fixture('R2', 'oluştur |Araba|.');
const r2Base = metadata(r2Test);
const r2Locator = { kind:'source', sourceId:'remote.ns', providerRef:'trusted/provider/map' };
const positionTuple = p => [p.byteOffset,p.line,p.column];
let r2Count = 0;
function externalRange(id, start, end, accepted, field = 'origin') {
  const testsAlias = field === 'alias';
  const location = remote(start,end);
  const project = testsAlias
    ? {...r2Base,ntMode:true,aliases:[{...alias('ile','>>'),insertion:location}]}
    : {...r2Base,...imported({...firstImport,[field]:location})};
  const fieldPath = testsAlias ? 'project.aliases[0].insertion.span' : 'project.imports[0].' + field + '.span';
  const caseId = 'R2.external-' + id;
  assert(!seenIds.has(caseId), 'Duplicate R2 case ' + caseId);
  seenIds.add(caseId);
  r2Count++;
  try {
    const response = actual({...r2Test,id:caseId},project,!accepted);
    if (accepted) {
      diagnostics(response,[testsAlias ? 'E_ALIAS' : 'E_OPERATOR_CONFLICT']);
      const [d] = response.diagnostics;
      const item = testsAlias ? {...d,span:d.primarySpan} : d.related[field === 'origin' ? 0 : 1];
      assert.deepEqual(item.locator,r2Locator);
      assert.deepEqual(item.span,{sourceId:'remote.ns',start:positionTuple(start),end:positionTuple(end)});
    } else assert.equal(response.error.field,fieldPath);
    console.log(JSON.stringify({group:'r2-external',id:caseId,status:'PASS',
      result:response.status,field:response.error?.field,diagnostic:response.diagnostics?.[0]}));
  } catch (error) {
    failed++;
    console.log(JSON.stringify({group:'r2-external',id:caseId,status:'FAIL',detail:error.message}));
  }
}
const away = pos(57,3,8);
const initial = pos(0,1,1);
for (let width=1; width<=5; width++)
  externalRange('one-scalar-' + width + '-bytes',away,pos(57+width,3,9),width<=4);
for (const [id,start,end,ok] of [
  ['1000-bytes-one-scalar',away,pos(1057,3,9),false],
  ['zero-width',away,away,true],
  ['multiscalar-below-min',away,pos(59,3,11),false],
  ['multiscalar-min',away,pos(60,3,11),true],
  ['multiscalar-mixed',away,pos(64,3,11),true],
  ['multiscalar-max',away,pos(69,3,11),true],
  ['multiscalar-over-max',away,pos(70,3,11),false],
  ['complete-initial-bom',initial,pos(3,1,1),true],
  ['partial-initial-bom',initial,pos(2,1,1),false],
  ['over-width-initial-bom',initial,pos(4,1,1),false],
  ['bom-away-from-zero',pos(1,1,1),pos(4,1,1),false],
  ['bom-beyond-first-line',pos(0,2,1),pos(3,2,1),false],
  ['bom-beyond-first-column',pos(0,1,2),pos(3,1,2),false],
  ['bom-plus-scalar-min',initial,pos(4,1,2),true],
  ['bom-plus-scalar-mixed',initial,pos(5,1,2),true],
  ['bom-plus-scalar-max',initial,pos(7,1,2),true],
  ['bom-plus-scalar-over-max',initial,pos(8,1,2),false],
  ['large-feasible-scalar-width',initial,pos(2147483647,1,2147483647),true],
  ['large-endpoint-valid-four-bytes',pos(2147483643,1,2147483646),pos(2147483647,1,2147483647),true],
  ['large-width-one-scalar-invalid',away,pos(2147483647,3,9),false],
  ['multiline-min',away,pos(61,5,3),true],
  ['multiline-larger-than-same-line-max',away,pos(1057,5,3),true],
  ['multiline-below-min',away,pos(60,5,3),false],
  ['multiline-min-overflow-invalid',initial,pos(2147483647,2147483647,2147483647),false],
]) externalRange(id,start,end,ok);
externalRange('import-insertion-complete-bom',initial,pos(3,1,1),true,'insertion');
externalRange('import-insertion-over-width',away,pos(62,3,9),false,'insertion');
externalRange('alias-insertion-complete-bom',initial,pos(3,1,1),true,'alias');
externalRange('alias-insertion-over-width',away,pos(62,3,9),false,'alias');
assert.equal(r2Count, 33);

assert.equal(targetedCount, 49);
process.exitCode = failed ? 1 : 0;
