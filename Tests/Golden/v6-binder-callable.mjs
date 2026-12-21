// SEM006 Option C ordinary callable rebinding, live identity and compatibility controls.
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';

const dll = process.argv[2] ?? 'Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll';
const sourceId = 'callable.ns';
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
    moduleId: 'callable', ntMode: false, aliases: [],
    imports: hosts.map(host => ({
      localName: host.path.at(-1), ownerPath: host.path.slice(0, -1), entityId: host.entityId,
      kind: host.signatures?.length ? 'Callable' : 'Object', origin
    }))
  };
  let capabilities = [];
  if (policyFn) {
    const decl = runAdapter({
      version: 1, language: '6.0', id: 'callable', stage: 'declaration',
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
    const policy = (route, mask) => ({route, path: mask, entity: mask, host: mask, inherited: mask});
    capabilities = policyFn(routeOf, policy);
  }
  return runAdapter({
    version: 1, language: '6.0', id: 'callable', stage: 'binder', staticOnly,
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
const panel = {path: ['Panel'], entityId: 'panel', value: {kind: 'Int', constant: 7}, signatures: []};
const screen = {path: ['Ekran'], entityId: 'screen', value: {kind: 'Reference'}, nominalName: 'Screen', signatures: []};
const dynUnknown = {path: ['D'], entityId: 'dyn', value: {kind: 'Unknown'}, signatures: []};
const dynCmd = {path: ['K'], entityId: 'kcmd', value: {kind: 'Command'}, signatures: []};

const cases = [
  ['definitely noncallable rebound targets produce binder E_NOT_CALLABLE at call target', () => {
    const f0 = 'oluştur |F|: () { 1 tut. } ';
    const f1 = 'oluştur |F|: Tam Sayı { 1. Parametrenin tut. } ';
    for (const staticOnly of [true, false]) {
      reject(f0 + 'F: 9. F.', [], null, staticOnly, 'binder', 'E_NOT_CALLABLE', 'F');
      reject(f1 + 'F: 9. (1)ın F.', [], null, staticOnly, 'binder', 'E_NOT_CALLABLE', 'F');
      reject(f1 + 'F: "abc". (1)ın F.', [], null, staticOnly, 'binder', 'E_NOT_CALLABLE', 'F');
      reject(f1 + 'F: [1, 2]. (1)ın F.', [], null, staticOnly, 'binder', 'E_NOT_CALLABLE', 'F');
      reject(f1 + 'F: Ekran. (1)ın F.', [screen], null, staticOnly, 'binder', 'E_NOT_CALLABLE', 'F');
    }
    // Nested RHS effect stays conservative in B2 ProjectStatic, rejected in integrated B3.
    const nested = f0 + 'Y: ({ F: 9. }). F.';
    assert.equal(bind(nested, [], null, true).status, 'ok');
    reject(nested, [], null, false, 'binder', 'E_NOT_CALLABLE', 'F');
    // Rebound before calling wrapper callable G that calls F.
    const wrapped = f0 + 'oluştur |G|: Tam Sayı { F. } F: 9. (1)u G.';
    const wrappedOut = bind(wrapped);
    assert.equal(wrappedOut.status, 'diagnostic');
    assert.equal(wrappedOut.diagnostics[0].stage, 'binder');
    assert.equal(wrappedOut.diagnostics[0].code, 'E_NOT_CALLABLE');
    const innerF = wrapped.indexOf('{ F. }') + 2;
    assert.deepEqual([wrappedOut.diagnostics[0].primarySpan.start[0], wrappedOut.diagnostics[0].primarySpan.end[0]],
      [Buffer.byteLength(wrapped.slice(0, innerF)), Buffer.byteLength(wrapped.slice(0, innerF + 1))]);
    // Both branch arms definitely noncallable.
    reject(f0 + 'F: 9. C ise { F: "x". } F.', [cond], null, false, 'binder', 'E_NOT_CALLABLE', 'F');
  }],

  ['diagnostic priorities and visible signature surface are preserved without substitution', () => {
    const f0 = 'oluştur |F|: () { 1 tut. } ';
    const f1 = 'oluştur |F|: Tam Sayı { 1. Parametrenin tut. } ';
    const g1 = 'oluştur |G|: Tam Sayı { 1. Parametrenin + 1 tut. } ';
    const h0 = 'oluştur |H|: () { 1 tut. } ';
    const h1 = 'oluştur |H|: Tam Sayı { 1. Parametrenin tut. } ';
    for (const staticOnly of [true, false]) {
      // E_NOT_CALLABLE precedes E_TYPE and E_ARITY on explicit call of definitely noncallable target.
      reject(f1 + 'F: 9. ("x")i F.', [], null, staticOnly, 'binder', 'E_NOT_CALLABLE', 'F');
      reject(f1 + 'F: 9. (1 ile 2)yi F.', [], null, staticOnly, 'binder', 'E_NOT_CALLABLE', 'F');
      // Do not substitute H's visible signature to make an incompatible call succeed.
      reject(f0 + h1 + 'F: H. (1)ın F.', [], null, staticOnly, 'binder', 'E_ARITY', 'F');
      // F is declared 1-arity; rebinding F: H (0-arity) does not turn bare F. into a call.
      const bareAccess = bind(f1 + h0 + 'F: H. F.', [], null, staticOnly);
      assert.equal(bareAccess.status, 'ok', JSON.stringify(bareAccess.diagnostics ?? bareAccess));
      assert(!bareAccess.root.some(n => n.kind === 'Call'), 'Bare F. must remain ordinary access.');
      // Compatible callable rebind still checks argument type against visible signature.
      reject(f1 + g1 + 'F: G. ("x")i F.', [], null, staticOnly, 'binder', 'E_TYPE', '("x")');
    }
  }],

  ['compatible live source callable determines actual semantic summary, result length and captures', () => {
    // Arithmetic summary comes from live G, not stale F.
    const fPlus = 'oluştur |F|: Tam Sayı { 1. Parametrenin + 1 tut. } ';
    const gZero = 'oluştur |G|: Tam Sayı { 1. Parametrenin - 2 tut. } ';
    reject(fPlus + gZero + 'F: G. 9 / ((2)ın F)_1_ tut.', [], null, false, 'binder', 'E_DIV_ZERO', '/');

    const fZero = 'oluştur |F|: Tam Sayı { 1. Parametrenin - 2 tut. } ';
    const gPlus = 'oluştur |G|: Tam Sayı { 1. Parametrenin + 1 tut. } ';
    const safeDiv = bind(fZero + gPlus + 'F: G. 9 / ((2)ın F)_1_ tut.');
    assert.equal(safeDiv.status, 'ok', JSON.stringify(safeDiv.diagnostics ?? safeDiv));

    // Result length comes from live G, not stale F.
    const fOne = 'oluştur |F|: Tam Sayı { 7 tut. } ';
    const gTwo = 'oluştur |G|: Tam Sayı { 7 tut. 8 tut. } ';
    const okTwo = bind(fOne + gTwo + 'F: G. ((1)u F)_2_ tut.');
    assert.equal(okTwo.status, 'ok', JSON.stringify(okTwo.diagnostics ?? okTwo));
    reject(gTwo.replace('|G|', '|F|') + fOne.replace('|F|', '|G|') + 'F: G. ((1)u F)_2_ tut.',
      [], null, false, 'binder', 'E_INDEX', '2');

    // Invocation-specific captures and permissions follow live G, not stale F.
    const readPanel = (r, p) => [p(r('panel'), 1)]; // Access only (Read denied)
    const fCaptures = 'oluştur |F|: Tam Sayı { X in tut. } ';
    const gPure = 'oluştur |G|: Tam Sayı { 1 tut. } ';
    const noStaleRead = bind(fCaptures + gPure + 'X: Panel. F: G. (1)u F.', [panel], readPanel, false, false);
    assert.equal(noStaleRead.status, 'ok', JSON.stringify(noStaleRead.diagnostics ?? noStaleRead));
    reject(gPure.replace('|G|', '|F|') + fCaptures.replace('|F|', '|G|') + 'X: Panel. F: G. (1)u F.',
      [panel], readPanel, false, 'permission', 'E_PERMISSION', 'in', false);

    // Outer binding effect inside live G propagates through wrapper callable A.
    const wrapEffect = 'oluştur |F|: Tam Sayı { 1 tut. } oluştur |G|: Tam Sayı { X: 9. 1 tut. } ' +
      'oluştur |A|: Tam Sayı { (1)u F. } X: Panel. F: G. (1)u A. X in tut.';
    const wrappedOk = bind(wrapEffect, [panel], readPanel, false, false);
    assert.equal(wrappedOk.status, 'ok', JSON.stringify(wrappedOk.diagnostics ?? wrappedOk));

    // Pre-existing alias X: F preserves original F identity across F: G.
    reject(fPlus + gZero + 'X: F. F: G. X = 1 tut.', [], null, false, 'binder', 'E_TYPE', '=');
  }],

  ['compatible host callable rebinding enforces live Call ceiling and external effects', () => {
    const hostFn = {
      path: ['H'], entityId: 'hostfn', value: {kind: 'Command'},
      signatures: [{
        id: 'h/int', convention: 'Ordinary', receiver: null, destination: null,
        explicit: [{mode: 'Value', type: 'Int', required: 'Read'}]
      }]
    };
    const fZero = 'oluştur |F|: Tam Sayı { 1. Parametrenin - 2 tut. } ';
    // Rebound to compatible host callable: stale F body (0) does not execute; Call grant on H is enforced.
    const allowed = bind(fZero + 'F: H. 9 / ((2)ın F)_1_ tut.', [hostFn], (r, p) => [p(r('hostfn'), 65)], false, false);
    assert.equal(allowed.status, 'ok', JSON.stringify(allowed.diagnostics ?? allowed));
    assert.equal(allowed.invocations.length, 0, 'External host callee must not publish stale source invocation.');
    reject(fZero + 'F: H. (2)ın F.', [hostFn], (r, p) => [p(r('hostfn'), 1)], false, 'permission', 'E_PERMISSION', 'F', false);
  }],

  ['incompatible live callable identity rejects with E_ARITY or E_TYPE at call target', () => {
    const fIntRead = 'oluştur |F|: Tam Sayı { 1. Parametrenin tut. } ';
    const fZero = 'oluştur |F|: () { 1 tut. } ';
    const hZero = 'oluştur |H|: () { 1 tut. } ';
    const hIntRead = 'oluştur |H|: Tam Sayı { 1. Parametrenin tut. } ';
    const hTextRead = 'oluştur |H|: Yazı { 1. Parametrenin tut. } ';
    const hIntCfg = 'oluştur |H|: Tam Sayı { 1. Parametreyi tut. } ';
    for (const staticOnly of [true, false]) {
      reject(fIntRead + hZero + 'F: H. (1)ın F.', [], null, staticOnly, 'binder', 'E_ARITY', 'F');
      reject(fZero + hIntRead + 'F: H. F.', [], null, staticOnly, 'binder', 'E_ARITY', 'F');
      reject(fIntRead + hTextRead + 'F: H. (1)ın F.', [], null, staticOnly, 'binder', 'E_TYPE', 'F');
      reject(fIntRead + hIntCfg + 'F: H. (1)ın F.', [], null, staticOnly, 'binder', 'E_TYPE', 'F');
    }
  }],

  ['rebinding selected callable slot during argument evaluation rejects per ABI §8.4 while unrelated alias rebind succeeds', () => {
    const f1 = 'oluştur |F|: Tam Sayı { 1. Parametrenin tut. } ';
    const g1 = 'oluştur |G|: Tam Sayı { 1. Parametrenin tut. } ';
    reject(f1 + g1 + '(({ F: G. 2 tut. })_1_)ın F.', [], null, false, 'binder', 'E_NOT_CALLABLE', 'F');
    reject(f1 + '(({ F: 9. 2 tut. })_1_)ın F.', [], null, false, 'binder', 'E_NOT_CALLABLE', 'F');
    // Unrelated alias X: F rebound during argument evaluation does not invalidate F's binding.
    const aliasOk = bind(f1 + 'X: F. (({ X: 9. 2 tut. })_1_)ın F.');
    assert.equal(aliasOk.status, 'ok', JSON.stringify(aliasOk.diagnostics ?? aliasOk));
    // Conditional rebind during argument evaluation remains dynamic (not definitely changed).
    const condOk = bind(f1 + g1 + '(({ C ise { F: G. } 2 tut. })_1_)ın F.', [cond]);
    assert.equal(condOk.status, 'ok', JSON.stringify(condOk.diagnostics ?? condOk));
  }],

  ['mixed or unresolved callable identity stays conservative and retains CallableShape runtime check', () => {
    const f0 = 'oluştur |F|: () { 1 tut. } ';
    const mixedNonCall = bind(f0 + 'C ise { F: 9. } F.', [cond]);
    assert.equal(mixedNonCall.status, 'ok', JSON.stringify(mixedNonCall.diagnostics ?? mixedNonCall));
    assert(mixedNonCall.obligations.some(o => String(o.runtimeChecks).includes('CallableShape')));

    const fZero = 'oluştur |F|: Tam Sayı { 1. Parametrenin - 2 tut. } ';
    const gPlus = 'oluştur |G|: Tam Sayı { 1. Parametrenin + 1 tut. } ';
    const gZero = 'oluştur |G|: Tam Sayı { 1. Parametrenin - 2 tut. } ';
    const mixedSafe = bind(fZero + gPlus + 'C ise { F: G. } 9 / ((2)ın F)_1_ tut.', [cond]);
    assert.equal(mixedSafe.status, 'ok', JSON.stringify(mixedSafe.diagnostics ?? mixedSafe));
    // Both compatible callees provably return 0 -> converged division by zero.
    reject(fZero + gZero + 'C ise { F: G. } 9 / ((2)ın F)_1_ tut.', [cond], null, false, 'binder', 'E_DIV_ZERO', '/');

    for (const [text, hosts] of [[f0 + 'F: D. F.', [dynUnknown]], [f0 + 'F: K. F.', [dynCmd]]]) {
      const out = bind(text, hosts);
      assert.equal(out.status, 'ok', JSON.stringify(out.diagnostics ?? out));
      assert(out.obligations.some(o => String(o.runtimeChecks).includes('CallableShape')));
    }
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
