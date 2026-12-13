// P2 ordinary diagnostic priority consistency across direct, nested, branch,
// prior-call and external call spellings (NS-007-GEMINI-TRIAL-003).
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';

const dll = process.argv[2] ?? 'Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll';
const sourceId = 'callable-priority.ns';
const origin = {packageRef: 'review/provider', sourceId: null, span: null};

function runAdapter(payload) {
  const result = spawnSync('dotnet', [dll], {
    input: JSON.stringify(payload), encoding: 'utf8', timeout: 60000, maxBuffer: 32 * 1024 * 1024
  });
  assert.ifError(result.error);
  assert.equal(result.status, 0, result.stderr);
  return JSON.parse(result.stdout);
}

function bind(text, hosts = [], policyFn = null, staticOnly = false, denyUnlisted = false) {
  const project = {
    moduleId: 'callable-priority', ntMode: false, aliases: [],
    imports: hosts.map(host => ({
      localName: host.path.at(-1), ownerPath: host.path.slice(0, -1), entityId: host.entityId,
      kind: host.signatures?.length ? 'Callable' : 'Object', origin
    }))
  };
  let capabilities = [];
  if (policyFn) {
    const decl = runAdapter({
      version: 1, language: '6.0', id: 'callable-priority', stage: 'declaration',
      input: {sourceId, bytesBase64: Buffer.from(text).toString('base64')}, project
    });
    assert.equal(decl.status, 'ok', JSON.stringify(decl.diagnostics));
    const routeOf = entityId => {
      for (const scope of decl.scopes)
        for (const symbol of scope.symbols)
          if (symbol.entityId === entityId)
            return {scopeId: scope.scopeId, symbolId: symbol.symbolId, entityId: symbol.entityId, path: symbol.path};
      throw new Error(`Missing declared entity ${entityId}`);
    };
    const policy = (route, mask, extra = {}) => ({route, path: mask, entity: mask, host: mask, inherited: mask, ...extra});
    capabilities = policyFn(routeOf, policy);
  }
  return runAdapter({
    version: 1, language: '6.0', id: 'callable-priority', stage: 'binder', staticOnly,
    input: {sourceId, bytesBase64: Buffer.from(text).toString('base64')},
    bindingInput: {project, hosts, capabilities, frames: [], denyUnlistedCapabilities: denyUnlisted}
  });
}

function reject(text, hosts = [], policyFn = null, staticOnly = false, stage = 'binder', code = 'E_NOT_CALLABLE', fragment = 'F', denyUnlisted = false) {
  const out = bind(text, hosts, policyFn, staticOnly, denyUnlisted);
  assert.equal(out.status, 'diagnostic', JSON.stringify(out.diagnostics ?? out));
  assert.equal(out.root, null);
  for (const key of ['obligations', 'escapeObligations', 'invocations', 'callables'])
    assert.deepEqual(out[key], [], key);
  const [d] = out.diagnostics;
  assert.equal(d.stage, stage, JSON.stringify(d));
  assert.equal(d.code, code, JSON.stringify(d));
  assert.equal(d.primarySpan.sourceId, sourceId);
  const at = text.lastIndexOf(fragment);
  assert(at >= 0, `Fragment '${fragment}' not found in '${text}'`);
  assert.deepEqual([d.primarySpan.start[0], d.primarySpan.end[0]],
    [Buffer.byteLength(text.slice(0, at)), Buffer.byteLength(text.slice(0, at + fragment.length))]);
}

const cond = {path: ['C'], entityId: 'cond', value: {kind: 'Int'}, signatures: []};
const dynUnknown = {path: ['D'], entityId: 'dyn', value: {kind: 'Unknown'}, signatures: []};
const dynCmd = {path: ['K'], entityId: 'kcmd', value: {kind: 'Command'}, signatures: []};
const screen = {path: ['Ekran'], entityId: 'screen', value: {kind: 'Reference'}, nominalName: 'Screen', signatures: []};
const append = {
  path: ['ekle'], entityId: 'append', value: {kind: 'Command'},
  signatures: [{
    id: 'append/int', convention: 'External',
    receiver: {mode: 'Ref', type: 'Reference', required: 'Transfer', nominalName: 'Screen'},
    destination: null,
    explicit: [{mode: 'Value', type: 'Int', required: 'None'}]
  }]
};
const borrowedPanel = {path: ['Panel'], entityId: 'panel', value: {kind: 'Int', constant: 7}, borrowed: true, signatures: []};

const f1 = 'oluştur |F|: Tam Sayı { 1. Parametrenin tut. } ';
const f0 = 'oluştur |F|: () { 1 tut. } ';
const g1 = 'oluştur |G|: Tam Sayı { 1. Parametrenin + 1 tut. } ';
const h1 = 'oluştur |H|: Tam Sayı { 1. Parametrenin tut. } ';

const cases = [
  ['direct and nested noncallable rebindings agree on E_NOT_CALLABLE before argument type and arity', () => {
    for (const prefix of [
      'F: 9. ',
      'Y: ({ F: 9. }). ',
      '{ F: 9. } ',
      'F: 9. C ise { F: "a". } ',
      'oluştur |R|: () { F: 9. } R. ',
    ]) {
      const hosts = prefix.includes('C ise') ? [cond] : [];
      reject(f1 + prefix + '("x")i F.', hosts, null, false, 'binder', 'E_NOT_CALLABLE', 'F');
      reject(f1 + prefix + '(1 ile 2)yi F.', hosts, null, false, 'binder', 'E_NOT_CALLABLE', 'F');
      reject(f0 + prefix + '(1)ın F.', hosts, null, false, 'binder', 'E_NOT_CALLABLE', 'F');
    }
    // Inside callable body: direct and nested rebind agree on E_NOT_CALLABLE.
    for (const body of ['F: 9. ("x")i F.', 'Y: ({ F: 9. }). ("x")i F.']) {
      const text = f1 + 'oluştur |G|: Tam Sayı { ' + body + ' } (1)u G.';
      const out = bind(text);
      assert.equal(out.status, 'diagnostic', JSON.stringify(out));
      assert.equal(out.diagnostics[0].stage, 'binder');
      assert.equal(out.diagnostics[0].code, 'E_NOT_CALLABLE');
      const at = text.indexOf('("x")i F.') + '("x")i '.length;
      assert.deepEqual([out.diagnostics[0].primarySpan.start[0], out.diagnostics[0].primarySpan.end[0]],
        [Buffer.byteLength(text.slice(0, at)), Buffer.byteLength(text.slice(0, at + 1))]);
    }
    // Later failing statement does not preempt an earlier deferred call diagnostic.
    reject(f1 + 'F: 9. ("x")i F. 1 / 0 tut.', [], null, false, 'binder', 'E_NOT_CALLABLE', 'F');
    reject(f1 + 'Y: ({ F: 9. }). ("x")i F. 1 / 0 tut.', [], null, false, 'binder', 'E_NOT_CALLABLE', 'F');
  }],

  ['direct and nested external call noncallable rebindings agree on E_NOT_CALLABLE', () => {
    const hosts = [screen, append];
    for (const prefix of ['ekle: 9. ', 'Y: ({ ekle: 9. }). ']) {
      reject(prefix + 'Ekran a "x" ekle.', hosts, null, false, 'binder', 'E_NOT_CALLABLE', 'ekle');
      reject(prefix + 'Ekran a 1, 2 ekle.', hosts, null, false, 'binder', 'E_NOT_CALLABLE', 'ekle');
    }
  }],

  ['genuinely unresolved targets preserve proven argument E_TYPE and E_ARITY diagnostics', () => {
    reject(f1 + 'C ise { F: 9. } ("x")i F.', [cond], null, false, 'binder', 'E_TYPE', '("x")');
    reject(f1 + 'C ise { F: 9. } (1 ile 2)yi F.', [cond], null, false, 'binder', 'E_TYPE', '(1 ile 2)');
    reject(f0 + 'C ise { F: 9. } (1)ın F.', [cond], null, false, 'binder', 'E_ARITY', 'F');
    reject(f1 + 'F: D. ("x")i F.', [dynUnknown], null, false, 'binder', 'E_TYPE', '("x")');
    reject(f0 + 'F: D. (1)ın F.', [dynUnknown], null, false, 'binder', 'E_ARITY', 'F');
    reject(f1 + 'F: K. ("x")i F.', [dynCmd], null, false, 'binder', 'E_TYPE', '("x")');
    reject('Y: ({ ekle: D. }). Ekran a "x" ekle.', [screen, append, dynUnknown], null, false, 'binder', 'E_TYPE', '"x"');
    reject('Y: ({ ekle: D. }). Ekran a 1, 2 ekle.', [screen, append, dynUnknown], null, false, 'binder', 'E_ARITY', 'ekle');
  }],

  ['nested rebinding to a callable preserves argument E_TYPE, non-substitution E_ARITY and positive controls', () => {
    reject(f1 + g1 + 'Y: ({ F: G. }). ("x")i F.', [], null, false, 'binder', 'E_TYPE', '("x")');
    reject(f0 + h1 + 'Y: ({ F: H. }). (1)ın F.', [], null, false, 'binder', 'E_ARITY', 'F');
    const nestedOk = bind(f1 + g1 + 'Y: ({ F: G. }). (2)ın F.');
    assert.equal(nestedOk.status, 'ok', JSON.stringify(nestedOk.diagnostics ?? nestedOk));
    const restoredOk = bind(f1 + g1 + 'F: 9. ({ F: G. }). (2)ın F.');
    assert.equal(restoredOk.status, 'ok', JSON.stringify(restoredOk.diagnostics ?? restoredOk));
  }],

  ['packed overload ambiguity and expired borrowed slot Bind rejection remain preserved', () => {
    const overloaded = {
      path: ['F'], entityId: 'overload', value: {kind: 'Command'},
      signatures: [
        {id: 'list', convention: 'Ordinary', receiver: null, destination: null,
          explicit: [{mode: 'Value', type: 'List', required: 'Configure'}]},
        {id: 'pair', convention: 'Ordinary', receiver: null, destination: null,
          explicit: [{mode: 'Value', type: 'Int', required: 'Configure'}, {mode: 'Value', type: 'Int', required: 'Configure'}]},
      ]
    };
    const ambig = bind('(9 ile 10)u F.', [overloaded]);
    assert.equal(ambig.status, 'diagnostic');
    assert.equal(ambig.diagnostics[0].stage, 'binder');
    assert.equal(ambig.diagnostics[0].code, 'E_AMBIG');
    // Expired borrowed host slot still rejects Bind at root and inside callable.
    const expired = (r, p) => [p(r('panel'), 131, {borrowActive: false})];
    reject('Panel: 9.', [borrowedPanel], expired, false, 'permission', 'E_PERMISSION', 'Panel');
    reject('oluştur |R|: () { Panel: 9. } R.', [borrowedPanel], expired, false, 'permission', 'E_PERMISSION', 'Panel');
  }],

  ['post-argument target rebinding preserves proven argument E_TYPE when target was uncertain or callable at selection time', () => {
    // Uncertain at selection time (branch), wrong-typed argument rebinds F: 9. -> must preserve E_TYPE at argument.
    reject(f1 + 'C ise { F: 9. } (({ F: 9. "x" tut. })_1_)i F.', [cond], null, false, 'binder', 'E_TYPE', '(({ F: 9. "x" tut. })_1_)');
    // Uncertain at selection time (dynamic unknown D), wrong-typed argument rebinds F: 9. -> must preserve E_TYPE at argument.
    reject(f1 + 'F: D. (({ F: 9. "x" tut. })_1_)i F.', [dynUnknown], null, false, 'binder', 'E_TYPE', '(({ F: 9. "x" tut. })_1_)');
    // Callable at selection time, wrong-typed argument rebinds F: 9. -> must preserve E_TYPE at argument.
    reject(f1 + '(({ F: 9. "x" tut. })_1_)i F.', [], null, false, 'binder', 'E_TYPE', '(({ F: 9. "x" tut. })_1_)');
    // External call uncertain at selection time, wrong-typed argument rebinds ekle: 9. -> must preserve E_TYPE at argument.
    reject('C ise { ekle: 9. } Ekran a ({ ekle: 9. "x" tut. })_1_ ekle.', [screen, append, cond], null, false, 'binder', 'E_TYPE', '({ ekle: 9. "x" tut. })_1_');
    // Contrast: target ALREADY provably noncallable at selection time, even if argument rebinds back to callable -> E_NOT_CALLABLE at target.
    reject(f1 + g1 + 'Y: ({ F: 9. }). (({ F: G. "x" tut. })_1_)i F.', [], null, false, 'binder', 'E_NOT_CALLABLE', 'F');
    // Positive ABI §8.4 control: valid argument rebinding selected callable still rejects with E_NOT_CALLABLE at target.
    reject(f1 + '(({ F: 9. 1 tut. })_1_)i F.', [], null, false, 'binder', 'E_NOT_CALLABLE', 'F');
  }],
];

let passed = 0;
for (const [name, check] of cases) {
  try {
    check();
    passed++;
    console.log(JSON.stringify({name, status: 'PASS'}));
  } catch (error) {
    console.log(JSON.stringify({name, status: 'FAIL', detail: String(error.stack ?? error).slice(0, 4000)}));
  }
}
console.log(JSON.stringify({passed, failed: cases.length - passed, total: cases.length}));
process.exitCode = passed === cases.length ? 0 : 1;
