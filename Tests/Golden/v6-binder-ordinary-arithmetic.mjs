// Ordinary arithmetic examples from normative v6 §4.
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';

const dll=process.argv[2]??'Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll';
const sourceId='ordinary-arithmetic.ns';
const origin={packageRef:'review/provider',sourceId:null,span:null};
function bind(text, hosts=[], staticOnly=false, capabilities=[]) {
  const project={moduleId:'ordinary-arithmetic',ntMode:false,aliases:[],imports:hosts.map(host=>({
    localName:host.path.at(-1),ownerPath:host.path.slice(0,-1),entityId:host.entityId,
    kind:host.signatures?.length?'Callable':'Object',origin
  }))};
  const input={version:1,language:'6.0',id:'ordinary-arithmetic',stage:'binder',staticOnly,
    input:{sourceId,bytesBase64:Buffer.from(text).toString('base64')},
    bindingInput:{project,hosts,capabilities,frames:[]}};
  const result=spawnSync('dotnet',[dll],{input:JSON.stringify(input),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
  assert.ifError(result.error);
  assert.equal(result.status,0,result.stderr);
  return JSON.parse(result.stdout);
}
function reject(text,hosts=[],staticOnly=false,stage='binder',code='E_TYPE',fragment='='){
  const out=bind(text,hosts,staticOnly);
  assert.equal(out.status,'diagnostic',JSON.stringify(out.diagnostics??out));
  assert.equal(out.root,null);
  for(const key of ['obligations','escapeObligations','invocations','callables'])
    assert.deepEqual(out[key],[],key);
  const [d]=out.diagnostics;
  assert.equal(d.stage,stage);assert.equal(d.code,code);
  assert.equal(d.primarySpan.sourceId,sourceId);
  const at=text.lastIndexOf(fragment);
  assert(at>=0);
  assert.deepEqual([d.primarySpan.start[0],d.primarySpan.end[0]],
    [Buffer.byteLength(text.slice(0,at)),Buffer.byteLength(text.slice(0,at+fragment.length))]);
}

const cases = [
  ['B2 and integrated diagnostics agree for ordinary scalar expressions', () => {
    for (const staticOnly of [true, false]) {
      reject('12 / 0 tut.', [], staticOnly, 'binder', 'E_DIV_ZERO', '/');
      reject('9223372036854775807 + 1 tut.', [], staticOnly, 'binder', 'E_RANGE', '+');
      reject('3 * "dört" tut.', [], staticOnly, 'binder', 'E_TYPE', '*');
    }
  }],
  ['ordinary values retain integer division, decimal promotion and singleton addition', () => {
    for (const [text, kind, value] of [['-7 / 2 tut.','Int',-3],
      ['3 * 1.5 tut.','Decimal',4.5],['[2] + [3] tut.','Int',5]]) {
      for (const staticOnly of [true,false]) {
        const out = bind(text,[],staticOnly);
        assert.equal(out.status,'ok',JSON.stringify(out.diagnostics??out));
        const expression=out.root.find(node=>node.kind==='Binary');
        assert.deepEqual([expression.value.kind,expression.value.constant],[kind,value]);
      }
    }
  }],
  ['converged callable arguments produce range and division diagnostics', () => {
    for (const [body, code, operator] of [
      ['12 / 1. Parametrenin','E_DIV_ZERO','/'],
      ['9223372036854775807 + 1. Parametrenin','E_RANGE','+'],
      ['9223372036854775807 * 1. Parametrenin','E_RANGE','*'],
    ]) {
      const arg=operator==='/'?'0':'2';
      const text='oluştur |Hesap|: Tam Sayı { '+body+' tut. } ('+arg+')ın Hesap.';
      assert.equal(bind(text,[],true).status,'ok');
      reject(text,[],false,'binder',code,operator);
    }
  }],
  ['recomputed callable value supplies the next evaluated operation', () => {
    const text='oluştur |Hesap|: Tam Sayı { 1. Parametrenin - 2 tut. } 9 / ((2)ın Hesap)_1_ tut.';
    assert.equal(bind(text,[],true).status,'ok');
    reject(text,[],false,'binder','E_DIV_ZERO','/');
  }],
  ['operand effects are observed left to right and dynamic inputs remain dynamic', () => {
    const ordered = 'X: 0. ({ X: 2. 6 tut. })_1_ / X tut.';
    const out = bind(ordered);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics??out));
    const dynamic = {path:['D'],entityId:'dynamic',value:{kind:'Int'},signatures:[]};
    const unknown = bind('12 / D tut.',[dynamic]);
    assert.equal(unknown.status,'ok',JSON.stringify(unknown.diagnostics??unknown));
    assert.equal(unknown.root.find(node=>node.operator==='SLASH').value.constant,null);
  }],
  ['root and callable scopes agree on converged ordinary arithmetic diagnostics', () => {
    const cond = {path:['C'],entityId:'cond',value:{kind:'Int'},signatures:[]};
    const cond2 = {path:['D'],entityId:'cond2',value:{kind:'Int'},signatures:[]};
    reject('X: 2. Y: ({ X: 0. }). 1/X tut.', [], false, 'binder', 'E_DIV_ZERO', '/');
    reject('oluştur |F|: Tam Sayı { X: 2. Y: ({ X: 0. }). 1/X tut. } (1)u F.', [], false, 'binder', 'E_DIV_ZERO', '/');
    reject('N: 0. C ise { N: 0. } 1/N tut.', [cond], false, 'binder', 'E_DIV_ZERO', '/');
    reject('N: 0. C ise { N: 0.0. } 1/N tut.', [cond], false, 'binder', 'E_DIV_ZERO', '/');
    const mixed = bind('N: 0. C ise { N: 1. } 1/N tut.', [cond]);
    assert.equal(mixed.status, 'ok', JSON.stringify(mixed.diagnostics ?? mixed));
    const partial = bind('N: 0. C ise { N: 1. } D ise { Y: 1 / N. 1 / (Y - 1) tut. }', [cond, cond2]);
    assert.equal(partial.status, 'ok', JSON.stringify(partial.diagnostics ?? partial));
  }],
  ['evaluated condition and scalar equality parity across root, branches and callables', () => {
    const cond = {path:['C'],entityId:'cond',value:{kind:'Int'},signatures:[]};
    reject('N: 2. C ise { N: 3. } N değil tut.', [cond], false, 'binder', 'E_TYPE', 'değil');
    reject('N: 2. C ise { N: 3. } N ise { 1 tut. }', [cond], false, 'binder', 'E_TYPE', 'ise');
    reject('oluştur |F|: Tam Sayı { 1. Parametrenin ise { 1 tut. } } (2)ın F.', [], false, 'binder', 'E_TYPE', 'ise');
    reject('X: 2. Y: ({ X: 2. }). 1 / ((X = 2) değil) tut.', [], false, 'binder', 'E_DIV_ZERO', '/');
    const okBool = bind('N: 0. C ise { N: 1. } N değil tut.', [cond]);
    assert.equal(okBool.status, 'ok', JSON.stringify(okBool.diagnostics ?? okBool));
    const okBranch = bind('N: 0. C ise { N: 1. } N ise { 1 tut. }', [cond]);
    assert.equal(okBranch.status, 'ok', JSON.stringify(okBranch.diagnostics ?? okBranch));
  }],
  ['evaluated text rope preserves exact equality, loop convergence and 1024-operand capacity', () => {
    reject('X: "c". Y: "bc". 1 / ((("ab" + X) = ("a" + Y)) değil) tut.', [], false, 'binder', 'E_DIV_ZERO', '/');
    const unequal = bind('X: "c". Y: "bd". 1 / ((("ab" + X) = ("a" + Y)) değil) tut.');
    assert.equal(unequal.status, 'ok', JSON.stringify(unequal.diagnostics ?? unequal));
    const loop = bind('X: "a". { X: X + "a". 0 ise { tekrarla. } } X + "b" tut.');
    assert.equal(loop.status, 'ok', JSON.stringify(loop.diagnostics ?? loop));
    const chunk = '"' + 'x'.repeat(64) + '"';
    const chain = 'X: ' + chunk + '. X + ' + Array(1023).fill(chunk).join(' + ') + ' tut.';
    const large = bind(chain);
    assert.equal(large.status, 'ok', JSON.stringify(large.diagnostics ?? large));
    assert(large.workUnits <= large.workLimit);
  }],
  ['lexical slot rebinding preserves pre-existing source Fiil alias identity', () => {
    const decl = 'oluştur |F|: () { 1 tut. } ';
    const cond = {path:['C'],entityId:'cond',value:{kind:'Int'},signatures:[]};
    for (const staticOnly of [true, false]) {
      const plus = bind(decl + 'X: F. F: 9. F + 1 tut.', [], staticOnly);
      assert.equal(plus.status, 'ok', JSON.stringify(plus.diagnostics ?? plus));
      assert.equal(plus.root.find(node => node.operator === 'PLUS').value.constant, 10);
      const eq = bind(decl + 'X: F. F: 9. F = 9 tut.', [], staticOnly);
      assert.equal(eq.status, 'ok', JSON.stringify(eq.diagnostics ?? eq));
      assert.equal(eq.root.find(node => node.operator === 'EQ').value.constant, 1);
      reject(decl + 'X: F. F: 9. X = 1 tut.', [], staticOnly, 'binder', 'E_TYPE', '=');
      reject(decl + 'X: F. F: 9. 1 + X tut.', [], staticOnly, 'binder', 'E_TYPE', '+');
      reject(decl + 'X: F. F: 9. 1 / X tut.', [], staticOnly, 'binder', 'E_TYPE', '/');
      reject(decl + 'X: F. C ise { F: 9. } X = 1 tut.', [cond], staticOnly, 'binder', 'E_TYPE', '=');
      const dyn = bind(decl + 'C ise { F: 9. } F = 1 tut.', [cond], staticOnly);
      assert.equal(dyn.status, 'ok', JSON.stringify(dyn.diagnostics ?? dyn));
      assert.equal(dyn.root.find(node => node.operator === 'EQ').value.constant, null);
    }
  }],
  ['lexical slot rebinding preserves imported object and nominal receiver aliases', () => {
    const panel = {path:['Panel'],entityId:'panel',value:{kind:'Int',constant:7},signatures:[]};
    for (const staticOnly of [true, false]) {
      const aliasOk = bind('X: Panel. Panel: "abc". X + 1 tut.', [panel], staticOnly);
      assert.equal(aliasOk.status, 'ok', JSON.stringify(aliasOk.diagnostics ?? aliasOk));
      assert.equal(aliasOk.root.find(node => node.operator === 'PLUS').value.constant, 8);
      const reboundOk = bind('X: Panel. Panel: "abc". Panel + "d" tut.', [panel], staticOnly);
      assert.equal(reboundOk.status, 'ok', JSON.stringify(reboundOk.diagnostics ?? reboundOk));
      assert.equal(reboundOk.root.find(node => node.operator === 'PLUS').value.constant, 'abcd');
      reject('X: Panel. Panel: "abc". Panel + 1 tut.', [panel], staticOnly, 'binder', 'E_TYPE', '+');
    }
    const screen = {path:['Ekran'],entityId:'screen',value:{kind:'Reference'},nominalName:'Screen',signatures:[]};
    const append = {
      path:['ekle'],entityId:'append',value:{kind:'Command'},
      signatures:[{
        id:'append/int',convention:'External',
        receiver:{mode:'Ref',type:'Reference',required:'Transfer',nominalName:'Screen'},
        destination:null,
        explicit:[{mode:'Value',type:'Int',required:'None'}]
      }]
    };
    for (const staticOnly of [true, false]) {
      const aliasCall = bind('X: Ekran. Ekran: 7. X a 1 ekle.', [screen, append], staticOnly);
      assert.equal(aliasCall.status, 'ok', JSON.stringify(aliasCall.diagnostics ?? aliasCall));
      const reboundBad = bind('X: Ekran. Ekran: 7. Ekran a 1 ekle.', [screen, append], staticOnly);
      assert.equal(reboundBad.status, 'diagnostic', JSON.stringify(reboundBad));
      assert.equal(reboundBad.diagnostics[0].stage, 'binder');
      assert.equal(reboundBad.diagnostics[0].code, 'E_TYPE');
    }
  }],
];
let failures=0;
for (const [name,check] of cases) {
  try { check(); console.log(JSON.stringify({name,status:'PASS'})); }
  catch (error) {
    failures++;
    console.log(JSON.stringify({name,status:'FAIL',detail:error.message.slice(0,4000)}));
  }
}
process.exitCode=failures===0?0:1;
