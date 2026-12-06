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

const candidateVectors = read('v6.0/candidates.json').vectors;
const kinds = {INT:'Int', DEC:'Decimal', BYTE:'Byte', CHAR:'Character', TEXT:'Text', LIST:'List', RESULT:'Result', KOMUT:'Command'};
const rights = {Access:1, Read:2, Transfer:4, Configure:8, Enter:16, Inner:32, Call:64, Bind:128, Destroy:256, Row:512};
const roleBits = names => (names ?? []).reduce((result, role) => result | rights[role], 0);
const declarationInput = sourceId => ({moduleId: sourceId, ntMode:false, imports:[], aliases:[]});
const canonical = path => path.map(s => s.normalize('NFC').toLocaleLowerCase('tr').replace(/[ \t]+/g,' '));
const routeKey = path => JSON.stringify(canonical(path));
function declaredEntries(response) {
  const entries = new Map();
  for (const scope of response.scopes)
    for (const symbol of scope.symbols)
      entries.set(JSON.stringify(symbol.path), {scopeId:scope.scopeId, symbolId:symbol.symbolId,
        entityId:symbol.entityId ?? symbol.symbolId, path:symbol.path});
  return entries;
}

function semanticInput(test, input, env) {
  const project = declarationInput(input.sourceId);
  const bindings = Array.isArray(env?.bindings) ? env.bindings : [];
  for (const binding of bindings) {
    if (!binding.path?.length || !(binding.entityId ?? binding.identity))
      throw new Error('Binding metadata lacks a path or entity identity');
    project.imports.push({
      localName: binding.path.at(-1), ownerPath: binding.path.slice(0,-1), entityId:binding.entityId ?? binding.identity,
      kind: binding.signature ? 'Callable' : 'Object',
      origin: {packageRef: 'fixture/host-surface', sourceId:null, span:null},
    });
  }
  const b1 = execute(test.id, input, 'declaration', {project});
  if (b1.status !== 'ok')
    return { project, frames: [], hosts:[], capabilities:[] };
  const entries = declaredEntries(b1);
  const hosts = [];
  const capabilities = [];
  for (const b of bindings) {
    const route = entries.get(routeKey(b.path));
    assert(route && route.entityId === (b.entityId ?? b.identity));
    const manifest = b.signature;
    const slots = slot => slot === null ? null : ({
      mode: {REF:'Ref',ROW:'Row',VALUE:'Value'}[slot.mode],
      type: kinds[slot.type] ?? 'Reference',
      nominalName: typeof slot.type === 'string' ? (kinds[slot.type] ? null : slot.type) : slot.type?.name,
      required: slot.requiredMask ?? roleBits(slot.requiredRoles),
    });
    const type = b.payload?.kind ?? b.payload?.type ?? b.type;
    const kind = typeof type === 'string' ? kinds[type] ?? 'Reference' : 'Reference';
    const payload = record => ({
      kind: kinds[record.kind ?? record.type] ?? 'Unknown', constant: record.value, items: record.items?.map(payload),
    });
    hosts.push({path:b.path, entityId:route.entityId,
      value: b.payload ? payload(b.payload) : {kind},
      nominalName: typeof b.type === 'string' ? (kinds[b.type] ? null : b.type) : b.type?.name,
      signatures: manifest ? [{id:route.entityId, convention:manifest.convention,
        receiver:slots(manifest.receiver), destination:slots(manifest.destination), explicit:manifest.explicit.map(slots)}] : [],
      borrowed:b.lifetime?.kind === 'borrowed',
    });
    const capability = {route, path:b.pathMask ?? roleBits(b.roles), entity:b.entityMask ?? 1023,
      host:b.hostMask ?? 1023, inherited:b.inheritedCeiling ?? 1023};
    capabilities.push(capability);
    for (const tuple of env.tuplePolicies ?? [])
      if (tuple.entityId === route.entityId && routeKey(tuple.path) === routeKey(route.path))
        capabilities.push({...capability, tuple:tuple.coordinateTuple, tupleMask:tuple.mask});
  }
  const frames = [];
  if (test.setup?.convention) {
    const sources = b1.scopes.flatMap(scope => scope.symbols).filter(symbol =>
      symbol.kind === 'Callable' && symbol.visibility === 'lexical');
    if (sources.length !== 1)
      throw new Error('Frame convention lacks a unique source callable');
    frames.push({callableSymbolId:sources[0].symbolId, convention:test.setup.convention});
  }
  return {project, frames, hosts, capabilities, denyUnlistedCapabilities: env?.unlistedGrants === 'deny'};
}

function projectObserved(out, expected, sourceId) {
  const nodes = out.root ?? [];
  const pos = point => [point.byteOffset, point.line, point.column];
  const span = value => value ? {sourceId, start:pos(value.start), end:pos(value.end)} : null;
  const equal = (a,b) => JSON.stringify(a) === JSON.stringify(b);
  const roleMask = Object.fromEntries(Object.entries(rights).concat([['Explicit',64]]));
  const expectedRoleSpan = expected.operatorSpan ?? expected.roleSpan;
  const candidate = nodes.find(n =>
    (!expectedRoleSpan || equal(span(n.operatorSpan ?? n.request?.span), expectedRoleSpan)) &&
    (!expected.path || equal(n.route?.path, canonical(expected.path))) &&
    (!expected.role || (roleBits(String(n.requested).split(', ')) | roleBits(String(n.request?.requested).split(', '))) & roleMask[expected.role]));
  const actualCall = nodes.find(n => n.call)?.call;
  const tested = {};
  if ('callableIdentity' in expected && actualCall)
    tested.callableIdentity = actualCall.callable.entityId === expected.callableIdentity;
  if ('path' in expected && candidate) tested.path = equal(candidate.route.path, canonical(expected.path));
  if ('role' in expected && candidate) tested.role = true;
  if ('operandSpan' in expected && candidate?.operandSpan)
    tested.operandSpan = equal(span(candidate.operandSpan), expected.operandSpan);
  for (const key of ['operatorSpan', 'roleSpan'])
    if (key in expected && candidate)
      tested[key] = equal(span(candidate.operatorSpan ?? candidate.request?.span), expected[key]);
  if ('coordinates' in expected && candidate?.coordinates)
    tested.coordinates = equal(candidate.coordinates.map(x => span(nodes[x].span)), expected.coordinates);
  if ('tuple' in expected && candidate?.coordinates)
    tested.tuple = equal(candidate.coordinates.map(x => nodes[x].value.constant), expected.tuple);
  if ('rowLocator' in expected && candidate?.coordinates && actualCall)
    tested.rowLocator = (actualCall.signature.explicit[0]?.mode === 'Row') === expected.rowLocator;
  if ('requestedMask' in expected && candidate)
    tested.requestedMask = roleBits(String(candidate.request?.requested ?? candidate.requested).split(', ')) === expected.requestedMask;
  const policies = Object.values(expected.permissions ?? {}).flat();
  if (policies.length && policies.every(item => Array.isArray(item?.path) && item.entityId) && out.obligations) {
    tested.permissions = policies.every(item => out.obligations.some(obligation =>
      equal(obligation.request.route.path, canonical(item.path)) &&
      obligation.request.route.entityId === item.entityId &&
      roleBits(String(obligation.request.requested).split(', ')) === item.requestedMask &&
      obligation.effective !== null && roleBits(String(obligation.effective).split(', ')) === item.effectiveMask));
  }
  return { tested, pending: Object.keys(expected).filter(k => !(k in tested)) };
}

function ledgerRun() {
  function observe(test, input, expectedProducer, group) {
    let out;
    try {
      const bindingInput = semanticInput(test, input, test.environment ?? test.setup?.environment);
      const projection = execute(test.id, input, 'binder', {bindingInput, staticOnly:true});
      out = execute(test.id, input, 'binder', {bindingInput});
      console.log(JSON.stringify({group:'static-' + group, id:test.id, status:projection.status,
        actual:projection.diagnostics?.[0] ?? projection.error,
        ...projectObserved(projection, test.expected, input.sourceId), work:projection.workUnits}));
    } catch (error) {
      failures++;
      console.log(JSON.stringify({group:'static-' + group, id:test.id,status:'BLOCKED',reason:error.message}));
      console.log(JSON.stringify({group, id:test.id,status:'BLOCKED',reason:error.message}));
      return;
    }
    const expected = test.expected;
    const actual = out.diagnostics?.[0];
    if (expected.diagnostic && actual) {
      const span = expected.diagnostic.span;
      const matching = actual.code === expected.diagnostic.code && actual.stage === expectedProducer &&
        (!span || JSON.stringify(actual.primarySpan) === JSON.stringify(span));
      if (!matching || Object.keys(expected).some(key => key !== 'diagnostic')) failures++;
      console.log(JSON.stringify({group,id:test.id,status:matching?'DIAGNOSTIC_MATCH':'BLOCKED',
        actual, expected:expected.diagnostic,producer:expectedProducer,work:out.workUnits}));
    } else {
      const fields = projectObserved(out, expected, input.sourceId);
      const passed = out.status === 'ok' && fields.pending.length === 0 && Object.values(fields.tested).every(Boolean);
      if (!passed) failures++;
      console.log(JSON.stringify({group,id:test.id,status:passed?'PASS':'BLOCKED',actual:actual ?? out.error ?? out.status,
        ...fields, work:out.workUnits}));
    }
  }
  assert.equal(candidateVectors.filter(test => test.stage === 'binder').length, 50);
  assert.equal(candidateVectors.filter(test => test.stage === 'permission').length, 3);
  assert.equal([...migration.values()].filter(test => test.targetStage === 'binder').length, 72);
  for (const test of candidateVectors.filter(test => ['binder','permission'].includes(test.stage)))
    observe(test, test.input, test.producingStage ?? test.stage, test.stage);
  for (const entry of migration.values()) {
    if (entry.targetStage !== 'binder') continue;
    const test = history.get(entry.historicalId);
    observe(test, entry.input ?? test.input, entry.producingStage, 'migration');
  }
}

if (process.argv.includes('--ledger')) ledgerRun();

process.exitCode = failures ? 1 : 0;
