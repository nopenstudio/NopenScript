// Narrow BIND.KOMUT-EQ successor controls. Frozen corpus/oracles are unchanged.
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';

const dll=process.argv[2]??'Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll';
const sourceId='komut-eq.ns';
const origin={packageRef:'review/provider',sourceId:null,span:null};
const command={path:['Panel'],entityId:'panel',value:{kind:'Command'},signatures:[]};
const unknown={path:['D'],entityId:'dynamic',value:{kind:'Unknown'},signatures:[]};
const index={path:['I'],entityId:'index',value:{kind:'Int'},signatures:[]};
function bind(text,hosts=[],mask=3,staticOnly=false){
  const project={moduleId:'komut-eq',ntMode:false,aliases:[],imports:hosts.map(h=>({
    localName:h.path.at(-1),ownerPath:h.path.slice(0,-1),entityId:h.entityId,kind:'Object',origin
  }))};
  function run(stage,extra){
    const input={version:1,language:'6.0',id:'komut-eq',stage,
      input:{sourceId,bytesBase64:Buffer.from(text).toString('base64')},...extra};
    const result=spawnSync('dotnet',[dll],{input:JSON.stringify(input),encoding:'utf8',timeout:60000});
    assert.ifError(result.error);assert.equal(result.status,0,result.stderr);
    return JSON.parse(result.stdout);
  }
  const decl=run('declaration',{project});
  assert.equal(decl.status,'ok',JSON.stringify(decl.diagnostics));
  const capabilities=decl.scopes.flatMap(scope=>scope.symbols.filter(s=>s.entityId==='panel').map(s=>({
    route:{scopeId:scope.scopeId,symbolId:s.symbolId,entityId:s.entityId,path:s.path},
    path:mask,entity:mask,host:mask,inherited:mask
  })));
  return run('binder',{staticOnly,bindingInput:{project,hosts,capabilities,frames:[]}});
}
function reject(text,hosts=[],mask=3,staticOnly=false,stage='binder',code='E_TYPE',fragment='='){
  const out=bind(text,hosts,mask,staticOnly);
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
function accept(text,hosts=[],mask=3,constant){
  const out=bind(text,hosts,mask);
  assert.equal(out.status,'ok',JSON.stringify(out.diagnostics??out));
  assert(out.root);assert.deepEqual(out.diagnostics,[]);
  const eq=out.root.find(n=>n.operator==='EQ');
  assert(eq);assert.equal(eq.value.kind,'Int');
  if(constant!==undefined)assert.equal(eq.value.constant,constant);
  assert.deepEqual(out.escapeObligations,[]);
  return out;
}
const source='oluştur |F|: () {} ';
const cases=[
  ['source Command direct, grouped and explicit read at the B2 gate',()=>{
    for(const expr of ['F = F','(F) = 1','F in = 1'])
      for(const staticOnly of [true,false])
        reject(source+expr+' tut.',[],3,staticOnly);
  }],
  ['source Command alias and read snapshot retain their type',()=>{
    for(const rhs of ['F','(F)','F in','[F]_1_'])
      reject(source+'X: '+rhs+'. X = 1 tut.');
  }],
  ['known imported Command type precedes a denied Read',()=>{
    for(const expr of ['Panel = 1','(Panel) = 1','Panel in = 1','Panel = D'])
      for(const staticOnly of [true,false])
        reject(expr+' tut.',[command,unknown],1,staticOnly);
    reject('X: Panel. X = 1 tut.',[command],1);
  }],
  ['nested equality sees actual Command leaves in B3',()=>{
    reject(source+'[[F]] = [[F]] tut.');
    reject('[[Panel]] = [[Panel]] tut.',[command],1);
    reject('[Panel]_1_ = 1 tut.',[command],1);
    reject('[Panel,Panel]_I_ = 1 tut.',[command,index],1);
    reject('Panel = Panel tut.',[{...command,value:{kind:'List',items:[{kind:'List',items:[{kind:'Command'}]}]}}]);
  }],
  ['invocation-local alias type survives capture substitution',()=>{
    reject('oluştur |G|: Tam Sayı { X = 1 tut. } X: Panel. (1)u G.',[command],1);
  }],
  ['scalar equality preserves folding and strict tags',()=>{
    accept('1 = 1 tut.',[],3,1);
    accept('1 = 2 tut.',[],3,0);
    accept('0x01 = 1 tut.',[],3,0);
    accept('[[1]] = [[1]] tut.');
  }],
  ['mutable host Command tag is not retained after payload replacement',()=>{
    accept('Panel: 7. Panel = 7 tut.',[command],131,1);
    accept('Panel: [1,2]. Panel_2_ = 2 tut.',[command],131);
    reject('Panel: [1,2]. Panel_3_ = 2 tut.',[command],131,false,'binder','E_INDEX','3');
  }],
  ['unknown payload and mixed successful leaves stay conservative',()=>{
    assert.equal(accept('D = 1 tut.',[unknown]).root.find(n=>n.operator==='EQ').value.constant,null);
    assert.equal(accept('[Panel,1]_I_ = 1 tut.',[command,index]).root.find(n=>n.operator==='EQ').value.constant,null);
  }],
  ['left-to-right evaluation and scalar alias identity remain intact',()=>{
    const effect=accept('X: 0. ({ X: 2. 2 tut. })_1_ = X tut.');
    assert([1,null].includes(effect.root.find(n=>n.operator==='EQ').value.constant));
    const number={...command,value:{kind:'Int',constant:7}};
    const allowed=accept('X: Panel. X = 7 tut.',[number],3,1);
    assert.equal(allowed.root.find(n=>n.kind==='Bind').bind.source.entityId,'panel');
    const denied=bind('X: Panel. X in = 7 tut.',[number],1);
    assert.equal(denied.status,'diagnostic');
    assert.equal(denied.diagnostics[0].stage,'permission');
    assert.equal(denied.diagnostics[0].code,'E_PERMISSION');
    assert.equal(denied.root,null);
    for(const key of ['obligations','escapeObligations','invocations','callables'])
      assert.deepEqual(denied[key],[],key);
  }]
];
let passed=0;
for(const [name,check] of cases){
  try{check();passed++;console.log(JSON.stringify({name,status:'PASS'}));}
  catch(error){console.log(JSON.stringify({name,status:'FAIL',detail:String(error.stack??error).slice(0,4000)}));}
}
console.log(JSON.stringify({passed,failed:cases.length-passed,total:cases.length}));
process.exitCode=passed===cases.length?0:1;
