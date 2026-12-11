// Ordinary arithmetic examples from normative v6 §4.
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';

const dll=process.argv[2]??'Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll';
const sourceId='ordinary-arithmetic.ns';
const origin={packageRef:'review/provider',sourceId:null,span:null};
function bind(text, hosts=[], staticOnly=false) {
  const project={moduleId:'ordinary-arithmetic',ntMode:false,aliases:[],imports:hosts.map(host=>({
    localName:host.path.at(-1),ownerPath:host.path.slice(0,-1),entityId:host.entityId,kind:'Object',origin
  }))};
  const input={version:1,language:'6.0',id:'ordinary-arithmetic',stage:'binder',staticOnly,
    input:{sourceId,bytesBase64:Buffer.from(text).toString('base64')},
    bindingInput:{project,hosts,capabilities:[],frames:[]}};
  const result=spawnSync('dotnet',[dll],{input:JSON.stringify(input),encoding:'utf8',timeout:60000});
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
