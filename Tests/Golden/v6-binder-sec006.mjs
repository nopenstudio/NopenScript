// Defensive SEC006 multi-tuple permission gate regression suite.
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';

const dll = process.argv[2] ?? 'Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll';
const sourceId = 'sec006.ns';
const origin = {packageRef: 'review/provider', sourceId: null, span: null};

function runAdapter(payload) {
  const result = spawnSync('dotnet', [dll], {
    input: JSON.stringify(payload), encoding: 'utf8', timeout: 60000, maxBuffer: 32 * 1024 * 1024
  });
  assert.ifError(result.error);
  assert.equal(result.status, 0, result.stderr);
  return JSON.parse(result.stdout);
}

function bind(text, hosts, policyFn, denyUnlisted = false) {
  const project = {
    moduleId: 'sec006', ntMode: false, aliases: [],
    imports: hosts.map(host => ({
      localName: host.path.at(-1), ownerPath: host.path.slice(0, -1), entityId: host.entityId,
      kind: host.signatures?.length ? 'Callable' : 'Object', origin
    }))
  };
  const decl = runAdapter({
    version: 1, language: '6.0', id: 'sec006', stage: 'declaration',
    input: {sourceId, bytesBase64: Buffer.from(text).toString('base64')}, project
  });
  assert.equal(decl.status, 'ok', JSON.stringify(decl.diagnostics));
  const routeOf = entityOrPath => {
    for (const scope of decl.scopes)
      for (const symbol of scope.symbols)
        if (symbol.entityId === entityOrPath || symbol.path.join('.') === entityOrPath)
          return {scopeId: scope.scopeId, symbolId: symbol.symbolId, entityId: symbol.entityId ?? symbol.symbolId, path: symbol.path};
    throw new Error(`Missing declared entity ${entityOrPath}`);
  };
  const policy = (route, mask, extra = {}) => ({route, path: mask, entity: mask, host: mask, inherited: mask, ...extra});
  const capabilities = policyFn(routeOf, policy);
  return runAdapter({
    version: 1, language: '6.0', id: 'sec006', stage: 'binder', staticOnly: false,
    input: {sourceId, bytesBase64: Buffer.from(text).toString('base64')},
    bindingInput: {project, hosts, capabilities, frames: [], denyUnlistedCapabilities: denyUnlisted}
  });
}

const silHost = {
  path: ['sil'], entityId: 'sil', value: {kind: 'Command'},
  signatures: [{
    id: 'sil.row', convention: 'Ordinary', receiver: null, destination: null,
    explicit: [{mode: 'Row', type: 'Int', required: 776}], result: 'Result'
  }]
};
const panel2 = {
  path: ['Panel'], entityId: 'panel',
  value: {kind: 'List', items: [{kind: 'Int', value: 10}, {kind: 'Int', value: 20}]},
  signatures: []
};
const grid2x2 = {
  path: ['Tablo'], entityId: 'tablo',
  value: {
    kind: 'List',
    items: [
      {kind: 'List', items: [{kind: 'Int', value: 11}, {kind: 'Int', value: 12}]},
      {kind: 'List', items: [{kind: 'Int', value: 21}, {kind: 'Int', value: 22}]}
    ]
  },
  signatures: []
};
const ragged = {
  path: ['Duzensiz'], entityId: 'duzensiz',
  value: {
    kind: 'List',
    items: [
      {kind: 'List', items: [{kind: 'Int', value: 11}]},
      {kind: 'List', items: [{kind: 'Int', value: 21}, {kind: 'Int', value: 22}]}
    ]
  },
  signatures: []
};
const dynInt = (name) => ({path: [name], entityId: name.toLowerCase(), value: {kind: 'Int'}, signatures: []});

const isRowFact = (fact, entityId) =>
  fact.request.route.entityId === entityId && String(fact.request.required).includes('Row');

const hasTupleBoundsAndGrant = (fact) => {
  const checks = fact.runtimeChecks;
  return typeof checks === 'number' ? (checks & 16) !== 0 : String(checks).includes('TupleBoundsAndGrant');
};

function assertPermDeny(out, expectedTuples = null, expectedEntity = null) {
  assert.equal(out.status, 'diagnostic', JSON.stringify(out));
  assert.equal(out.root, null);
  for (const key of ['obligations', 'escapeObligations', 'invocations', 'callables'])
    assert.deepEqual(out[key], [], key);
  const [d] = out.diagnostics;
  assert.equal(d.stage, 'permission', JSON.stringify(d));
  assert.equal(d.code, 'E_PERMISSION', JSON.stringify(d));
  if (expectedTuples) {
    const checked = d.permission?.checked ?? [];
    for (const tuple of expectedTuples) {
      assert(
        checked.some(f =>
          JSON.stringify(f.request.tuple) === JSON.stringify(tuple) &&
          (expectedEntity === null || f.request.route.entityId === expectedEntity)),
        `expected checked tuple ${JSON.stringify(tuple)} in ${JSON.stringify(checked)}`
      );
    }
  }
}

const groups = [
  ['SEC006 exact multi-tuple all-deny rejects statically with exact checked tuple witnesses', () => {
    const hosts = [panel2, silHost, dynInt('C')];
    const caps = (r, p) => [
      p(r('panel'), 777),
      p(r('panel'), 777, {tuple: [1], tupleMask: 0}),
      p(r('panel'), 777, {tuple: [2], tupleMask: 0}),
      p(r('sil'), 64),
      p(r('c'), 3),
    ];

    assertPermDeny(bind('N: 1. Panel_N_yı sil.', hosts, caps), [[1]], 'panel');
    assertPermDeny(bind('N: 2. Panel_N_yı sil.', hosts, caps), [[2]], 'panel');

    const combined = bind('N: 1. C ise { N: 2. } Panel_N_yı sil.', hosts, caps);
    assertPermDeny(combined, [[1], [2]], 'panel');
    assert.equal(combined.diagnostics[0].permission.missing, 'Configure, Destroy, Row');
  }],

  ['multi-axis, ragged nested, expired and denyUnlisted all-deny multi-tuple selections reject statically', () => {
    const hosts2d = [grid2x2, silHost, dynInt('C'), dynInt('D')];
    const caps2d = (r, p) => [
      p(r('tablo'), 777),
      p(r('tablo'), 777, {tuple: [1, 1], tupleMask: 0}),
      p(r('tablo'), 777, {tuple: [1, 2], tupleMask: 0}),
      p(r('tablo'), 777, {tuple: [2, 1], tupleMask: 0}),
      p(r('tablo'), 777, {tuple: [2, 2], tupleMask: 0}),
      p(r('sil'), 64),
      p(r('c'), 3),
      p(r('d'), 3),
    ];
    assertPermDeny(
      bind('N: 1. C ise { N: 2. } M: 1. D ise { M: 2. } Tablo_N,M_yı sil.', hosts2d, caps2d),
      [[1, 1], [1, 2], [2, 1], [2, 2]],
      'tablo'
    );

    const hosts1d = [panel2, silHost, dynInt('C')];
    const capsExpired = (r, p) => [
      p(r('panel'), 777),
      p(r('panel'), 777, {tuple: [1], tupleMask: 0}),
      p(r('panel'), 777, {tuple: [2], tupleMask: 776, borrowActive: false}),
      p(r('sil'), 64),
      p(r('c'), 3),
    ];
    assertPermDeny(bind('N: 1. C ise { N: 2. } Panel_N_yı sil.', hosts1d, capsExpired), [[1], [2]], 'panel');

    const capsUnlisted = (r, p) => [
      p(r('panel'), 777),
      p(r('panel'), 777, {tuple: [1], tupleMask: 0}),
      p(r('sil'), 64),
      p(r('c'), 3),
      p(r('n'), 131),
    ];
    assertPermDeny(bind('N: 1. C ise { N: 2. } Panel_N_yı sil.', hosts1d, capsUnlisted, true), [[1], [2]], 'panel');

    const hostsRagged = [ragged, silHost, dynInt('C')];
    const capsRagged = (r, p) => [
      p(r('duzensiz'), 777),
      p(r('duzensiz'), 777, {tuple: [1, 2], tupleMask: 776}),
      p(r('duzensiz'), 777, {tuple: [2, 2], tupleMask: 0}),
      p(r('sil'), 64),
      p(r('c'), 3),
    ];
    assertPermDeny(bind('N: 1. C ise { N: 2. } Duzensiz_N,2_yı sil.', hostsRagged, capsRagged), [[2, 2]], 'duzensiz');
  }],

  ['alias ceilings, callable parameter captures and repeat-converged multi-tuple all-deny reject statically', () => {
    const hosts = [panel2, silHost, dynInt('C')];
    const caps = (r, p) => [
      p(r('panel'), 777),
      p(r('panel'), 777, {tuple: [1], tupleMask: 0}),
      p(r('panel'), 777, {tuple: [2], tupleMask: 0}),
      p(r('sil'), 64),
      p(r('c'), 3),
    ];

    assertPermDeny(bind('A: (Panel). N: 1. C ise { N: 2. } A_N_yı sil.', hosts, caps), [[1], [2]]);
    assertPermDeny(
      bind('oluştur |F|: Tam Sayı { I: 1. Parametrenin. Panel_I_yı sil. } N: 1. C ise { N: 2. } (N)i F.', hosts, caps),
      [[1], [2]],
      'panel'
    );
    assertPermDeny(
      bind('N: 1. { Panel_N_yı sil. N: 2. tekrarla. }', hosts, caps),
      [[1], [2]],
      'panel'
    );
  }],

  ['mixed deny+allow, deny+unresolved and all-allowed multi-tuple selections publish separate exact facts with TupleBoundsAndGrant', () => {
    const hosts = [panel2, silHost, dynInt('C')];

    const mixed = bind('N: 1. C ise { N: 2. } Panel_N_yı sil.', hosts, (r, p) => [
      p(r('panel'), 777),
      p(r('panel'), 777, {tuple: [1], tupleMask: 0}),
      p(r('panel'), 777, {tuple: [2], tupleMask: 776}),
      p(r('sil'), 64),
      p(r('c'), 3),
    ]);
    assert.equal(mixed.status, 'ok', JSON.stringify(mixed.diagnostics ?? mixed));
    const rowFacts = mixed.obligations.filter(f => isRowFact(f, 'panel'));
    const f1 = rowFacts.find(f => JSON.stringify(f.request.tuple) === '[1]');
    const f2 = rowFacts.find(f => JSON.stringify(f.request.tuple) === '[2]');
    assert(f1 && f2, `expected exact facts for [1] and [2], got ${JSON.stringify(rowFacts)}`);
    assert.equal(f1.effective, 'None');
    assert.equal(f2.effective, 'Configure, Destroy, Row');
    assert(hasTupleBoundsAndGrant(f1) && hasTupleBoundsAndGrant(f2));

    const mixedUnlisted = bind('N: 1. C ise { N: 2. } Panel_N_yı sil.', hosts, (r, p) => [
      p(r('panel'), 777),
      p(r('panel'), 777, {tuple: [1], tupleMask: 0}),
      p(r('sil'), 64),
      p(r('c'), 3),
    ]);
    assert.equal(mixedUnlisted.status, 'ok', JSON.stringify(mixedUnlisted.diagnostics ?? mixedUnlisted));
    const muRows = mixedUnlisted.obligations.filter(f => isRowFact(f, 'panel'));
    const mu1 = muRows.find(f => JSON.stringify(f.request.tuple) === '[1]');
    const mu2 = muRows.find(f => JSON.stringify(f.request.tuple) === '[2]');
    assert(mu1 && mu2);
    assert.equal(mu1.effective, 'None');
    assert.equal(mu2.effective, null);
    assert(hasTupleBoundsAndGrant(mu1) && hasTupleBoundsAndGrant(mu2));

    const allAllowed = bind('N: 1. C ise { N: 2. } Panel_N_yı sil.', hosts, (r, p) => [
      p(r('panel'), 777),
      p(r('panel'), 777, {tuple: [1], tupleMask: 776}),
      p(r('panel'), 777, {tuple: [2], tupleMask: 776}),
      p(r('sil'), 64),
      p(r('c'), 3),
    ]);
    assert.equal(allAllowed.status, 'ok', JSON.stringify(allAllowed.diagnostics ?? allAllowed));
    const aaRows = allAllowed.obligations.filter(f => isRowFact(f, 'panel'));
    assert(aaRows.some(f => JSON.stringify(f.request.tuple) === '[1]' && f.effective === 'Configure, Destroy, Row' && hasTupleBoundsAndGrant(f)));
    assert(aaRows.some(f => JSON.stringify(f.request.tuple) === '[2]' && f.effective === 'Configure, Destroy, Row' && hasTupleBoundsAndGrant(f)));
  }],

  ['truly dynamic coordinates preserve dynamic TupleBoundsAndGrant while base denial still rejects statically', () => {
    const hosts = [panel2, silHost, dynInt('C'), dynInt('D')];

    const dynOk = bind('Panel_D_yı sil.', hosts, (r, p) => [
      p(r('panel'), 777),
      p(r('panel'), 777, {tuple: [1], tupleMask: 0}),
      p(r('panel'), 777, {tuple: [2], tupleMask: 0}),
      p(r('sil'), 64),
      p(r('d'), 3),
    ]);
    assert.equal(dynOk.status, 'ok', JSON.stringify(dynOk.diagnostics ?? dynOk));
    const dynRow = dynOk.obligations.find(f => isRowFact(f, 'panel'));
    assert(dynRow && dynRow.request.tuple === null && dynRow.effective === null && hasTupleBoundsAndGrant(dynRow));

    const knownPlusDyn = bind('N: 1. C ise { N: D. } Panel_N_yı sil.', hosts, (r, p) => [
      p(r('panel'), 777),
      p(r('panel'), 777, {tuple: [1], tupleMask: 0}),
      p(r('sil'), 64),
      p(r('c'), 3),
      p(r('d'), 3),
    ]);
    assert.equal(knownPlusDyn.status, 'ok', JSON.stringify(knownPlusDyn.diagnostics ?? knownPlusDyn));
    const kdRows = knownPlusDyn.obligations.filter(f => isRowFact(f, 'panel'));
    assert(kdRows.some(f => f.request.tuple === null && f.effective === null && hasTupleBoundsAndGrant(f)));

    assertPermDeny(bind('Panel_D_yı sil.', hosts, (r, p) => [
      p(r('panel'), 0),
      p(r('sil'), 64),
      p(r('d'), 3),
    ]));
  }],
];

let passed = 0;
for (const [name, fn] of groups) {
  try {
    fn();
    passed++;
    console.log(JSON.stringify({name, status: 'PASS'}));
  } catch (error) {
    console.log(JSON.stringify({name, status: 'FAIL', detail: String(error.stack ?? error).slice(0, 4000)}));
  }
}
console.log(JSON.stringify({passed, failed: groups.length - passed, total: groups.length}));
process.exitCode = passed === groups.length ? 0 : 1;
