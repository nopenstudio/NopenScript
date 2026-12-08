// NS-007 independent source-audit reproducers. Read-only: no repository writes.
// Run from repository root after a fresh Release build of PINNED_SHA.
// All byte spans are half-open UTF-8. Default: functional + resource controls.
// --functional-only skips resource controls; optional positional DLL path.
// No git writes, source changes, oracle edits, or build steps are performed.
// PASS = asserted result; FAIL = assertion failure (possibly a fixture defect).
// OBSERVED = bounded stress observation, not proof of asymptotic/resource safety.
// R01/R01b=SEC-001; R02=SEC-002; R03=SEM-002; R04=SEM-001;
// R05=SEM-003; R06=SEM-004; R07=SEC-004; R08=SEC-005; R09=SEC-003;
// R10=RES-001; R11=RES-002.
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {existsSync} from 'node:fs';
const PINNED_SHA='cb30e2eaa338a084a942b82638020f9c43779151';
const head=spawnSync('git',['rev-parse','HEAD'],{encoding:'utf8'});
assert.ifError(head.error); assert.equal(head.status,0,head.stderr);
assert.equal(head.stdout.trim(),PINNED_SHA,'Wrong candidate HEAD');
console.log(JSON.stringify({candidate:PINNED_SHA,mode:'read-only-review'}));
const dll = process.argv.slice(2).find(a => !a.startsWith('--')) ??
  'Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll';
assert(existsSync(dll),`Release adapter missing: ${dll}`);
const sourceId='reviewer-probe.ns';
const pkg={packageRef:'review/provider',sourceId:null,span:null};
const kind=(type,constant)=>({kind:type,constant});
const host=(path,entityId,value,extra={})=>({path,entityId,value,signatures:[],...extra});
function output(text,stage,data){
  const request={version:1,language:'6.0',id:'reviewer-probe',stage,
    input:{sourceId,bytesBase64:Buffer.from(text).toString('base64')},...data};
  const run=spawnSync('dotnet',[dll],{input:JSON.stringify(request),encoding:'utf8',timeout:60000,maxBuffer:64*1024*1024});
  assert.ifError(run.error); assert.equal(run.status,0,run.stderr);
  return JSON.parse(run.stdout);
}
function bind(text,imports=[],configure=()=>({})){
  const project={moduleId:'reviewer',ntMode:false,aliases:[],imports:imports.map(h=>({
    localName:h.path.at(-1),ownerPath:h.path.slice(0,-1),entityId:h.entityId,
    kind:h.signatures?.length?'Callable':'Object',origin:pkg}))};
  const decl=output(text,'declaration',{project});
  assert.equal(decl.status,'ok',JSON.stringify(decl.diagnostics));
  const entries=decl.scopes.flatMap(s=>s.symbols.map(x=>({scopeId:s.scopeId,symbolId:x.symbolId,
    path:x.path,entityId:x.entityId??x.symbolId})));
  const route=(...path)=>{const r=entries.find(x=>x.path.join('/')===path.join('/')); assert(r,path.join('/')); return {...r,path};};
  const policy=(route,mask,more={})=>({route,path:mask,host:mask,entity:mask,inherited:mask,...more});
  return output(text,'binder',{bindingInput:{project,capabilities:[],frames:[],hosts:imports,...configure(route,policy)}});
}
function ok(out){assert.equal(out.status,'ok',JSON.stringify(out.diagnostics??out)); assert(out.root); assert.deepEqual(out.diagnostics,[]); assert(out.workUnits<=out.workLimit);}
function reject(out,text,stage,code,fragment){
  assert.equal(out.status,'diagnostic',JSON.stringify({status:out.status,diagnostics:out.diagnostics,
    binds:out.root?.filter(n=>n.kind==='Bind').map(n=>n.bind),guards:out.escapeObligations}).slice(0,3000));
  assert.equal(out.root,null); assert.deepEqual(out.obligations,[]); assert.deepEqual(out.escapeObligations,[]);
  const d=out.diagnostics[0]; assert.equal(d.stage,stage); assert.equal(d.code,code);
  assert.equal(d.primarySpan.sourceId,sourceId);
  const start=d.primarySpan.start[0],end=d.primarySpan.end[0];
  const at=text.lastIndexOf(fragment); assert(at>=0,fragment);
  const expected=[Buffer.byteLength(text.slice(0,at)),Buffer.byteLength(text.slice(0,at+fragment.length))];
  assert.deepEqual([start,end],expected,`Expected UTF-8 span of ${fragment}`);
  console.log(JSON.stringify({check:'negative',source:text,stage,code,expectedSpan:expected,actualSpan:[start,end]}));
  assert.deepEqual(out.invocations,[]); assert.deepEqual(out.callables,[]);
}
const panel=host(['Panel'],'panel',kind('Int',7));
const index=host(['I'],'index',kind('Int'));
const borrowed=host(['F'],'borrowed-command',kind('Command'),{borrowed:true});
const grant=(mask)=>(r,p)=>({capabilities:[p(r('panel'),mask)]});
const cases=[
 ['R01 nested block alias ceiling, with/without unrelated callable',()=>{
   const src='X: 9. Y: ({ X: Panel. }). X in tut.';
   reject(bind('X: Panel. X in tut.',[panel],grant(1)),'X: Panel. X in tut.','permission','E_PERMISSION','in');
   ok(bind(src,[panel],grant(3)));
   reject(bind(src,[panel],grant(1)),src,'permission','E_PERMISSION','in');
 }],
 ['R01b unrelated source callable cannot change alias semantics',()=>{
   const text='oluştur |G|: Tam Sayı { 1 tut. } X: 9. Y: ({ X: Panel. }). X in tut.';
   ok(bind(text,[panel],grant(3)));
   reject(bind(text,[panel],grant(1)),text,'permission','E_PERMISSION','in');
 }],
 ['R02 dynamic selector of same reference preserves alias ceiling',()=>{
   const text='X: [Panel,Panel]_I_. X in tut.';
   ok(bind(text,[panel,index],grant(3)));
   reject(bind(text,[panel,index],grant(1)),text,'permission','E_PERMISSION','in');
 }],
 ['R03 singleton/multi concat successful leaves',()=>{
   const text='X: ([[1],[1,F]]_I_+[7])_2_.';
   const safe='X: ([[1],[1,8]]_I_+[7])_2_.';
   const safeResult=bind(safe,[index]);ok(safeResult);
   reject(bind(text,[borrowed,index]),text,'permission','E_PERMISSION','F');
 }],
 ['R04 flat ile chain vs nested ile group',()=>{
   const text='X: (1 ile 2 ile F)_3_.';
   reject(bind(text,[borrowed]),text,'permission','E_PERMISSION','F');
   for(const t of ['X: (1 ile 2 ile 3)_3_.','X: (1 ile (2 ile 3))_2,2_.']){
     const out=bind(t); ok(out);
     assert(out.root.some(n=>n.kind==='Selection'&&n.value.kind==='Int'&&n.value.constant===3));
     assert.deepEqual(out.escapeObligations,[]);
   }
 }],
 ['R05 imported untyped payload tag is not stale after Bind',()=>{
   const text='Panel: [1,2]. Panel_2_ tut.';
   const out=bind(text,[panel],grant(131)); ok(out);
   assert(out.root.some(n=>n.kind==='Selection'&&['Int','Unknown'].includes(n.value.kind)));
   // A known initial scalar is not a list. Separate control, before mutation.
   const invalid='Panel_2_ tut.';
   reject(bind(invalid,[panel],grant(131)),invalid,'binder','E_TYPE','2');
 }],
 ['R06 equality must not fold using pre-effect value',()=>{
   const text='X: 0. ({ X: 2. 2 tut. })_1_ = X tut.';
   const out=bind(text); ok(out);
   const eq=out.root.find(n=>n.operator==='EQ'); assert(eq);
   assert(eq.value.constant===1||eq.value.constant==null,JSON.stringify(eq.value));
   const control=bind('1 = 2 tut.');ok(control);
   assert.equal(control.root.find(n=>n.operator==='EQ')?.value.constant,0);
 }],
 ['R07 capture read must use evaluated reference, not rebound slot',()=>{
   const text='oluştur |G|: Tam Sayı { ([X,({ X: 9. 1 tut. })_1_]_1_)ın tut. } X: Panel. (1)u G.';
   ok(bind(text,[panel],grant(3)));
   reject(bind(text,[panel],grant(1)),text,'permission','E_PERMISSION','ın');
 }],
 ['R08 grouped argument expansion retains source ceilings',()=>{
   const fn=host(['G'],'g',kind('Command'),{signatures:[{id:'g',convention:'Ordinary',receiver:null,destination:null,
     explicit:[{mode:'Value',type:'Int',required:2},{mode:'Value',type:'Int',required:2}]}]});
   const text='X: Panel. (X in ile 2)ın G.';
   ok(bind(text,[panel,fn],grant(3)));
   const out=bind(text,[panel,fn],grant(1));
   assert.equal(out.status,'diagnostic',JSON.stringify({status:out.status,diagnostics:out.diagnostics}).slice(0,2000));
   const d=out.diagnostics[0]; assert.equal(d.stage,'permission');assert.equal(d.code,'E_PERMISSION');
   const fragment=Buffer.from(text).subarray(d.primarySpan.start[0],d.primarySpan.end[0]).toString();
   // Both explicit Read roles are present; allow either original role span.
   // A denial on a verb or a fabricated span does not satisfy the control.
   assert(['in','ın'].includes(fragment),fragment);
   reject(out,text,'permission','E_PERMISSION',fragment);
 }],
 ['R09 Tut export ceiling cannot regain Configure/Destroy/Row',()=>{
   const list=host(['Panel'],'panel',{kind:'List',items:[kind('Int',7)]});
   const clear=host(['sil'],'clear',kind('Command'),{signatures:[{id:'clear',convention:'Ordinary',
     receiver:null,destination:null,explicit:[{mode:'Row',type:'Int',required:776}]}]});
   const inputs=[list,clear];
   const model=(r,p)=>({capabilities:[p(r('panel'),1023),p(r('sil'),64)]});
   ok(bind('Panel_1_yı sil.',inputs,model));
   const prefix='oluştur |G|: Tam Sayı { Panel tut. } X: ((1)u G)_1_. ';
   ok(bind(prefix+'X_1_ tut.',inputs,model));
   const text=prefix+'X_1_yı sil.';
   reject(bind(text,inputs,model),text,'permission','E_PERMISSION','yı');
 }],

];
if(!process.argv.includes('--functional-only')){
 cases.push(['R10 capture contribution scaling (observe work, no speed oracle)',()=>{
   for(const n of [1,128,256,512,1024]){
     const text='oluştur |G|: Tam Sayı { '+('X in tut. '.repeat(n))+'} X: 7. '+('(1)u G. '.repeat(4));
     const start=performance.now();const a=bind(text);const firstMs=performance.now()-start;
     const secondStart=performance.now();const b=bind(text);const secondMs=performance.now()-secondStart;
     if(n===1){ok(a);ok(b);}
     assert.equal(a.status,b.status); assert.deepEqual(a.diagnostics,b.diagnostics);
     if(a.status==='diagnostic'){
       resourceReject(a,text);
     }else if(a.status==='unsupported'){
       assert.equal(a.reason,'bound-graph-projection-budget');
     }else ok(a);
     if(a.workUnits!==undefined){assert.equal(a.workUnits,b.workUnits);assert(a.workUnits<=a.workLimit);}
     console.log(JSON.stringify({probe:'R10',n,status:a.status,work:a.workUnits,limit:a.workLimit,firstMs,secondMs}));
   }
 }]);
 cases.push(['R11 recursive aggregate growth terminates or fails atomically',()=>{
   ok(bind('oluştur |G|: Tam Sayı { X: [X in]. } X: [1]. (1)u G.'));
   const text='oluştur |G|: Tam Sayı { X: [X in]. 1 ise { (1)u G. } } X: [1]. (1)u G.';
   const a=bind(text),b=bind(text);
   assert.equal(a.status,b.status);assert.deepEqual(a.diagnostics,b.diagnostics);
   if(a.status==='diagnostic'){
     resourceReject(a,text);
   }else ok(a);
   assert.equal(a.workUnits,b.workUnits);assert(a.workUnits<=a.workLimit);
 }]);
}
function resourceReject(out,text){
  const d=out.diagnostics[0];
  assert.equal(d.code,'E_RESOURCE');assert.equal(d.stage,'binder');
  assert.equal(d.primarySpan.sourceId,sourceId);
  const [start,end]=[d.primarySpan.start[0],d.primarySpan.end[0]];
  assert(Number.isInteger(start)&&Number.isInteger(end)&&start>=0&&start<=end&&end<=Buffer.byteLength(text));
  assert.equal(out.root,null);assert.deepEqual(out.obligations,[]);assert.deepEqual(out.escapeObligations,[]);
  assert.deepEqual(out.invocations,[]);assert.deepEqual(out.callables,[]);
  assert(out.workUnits<=out.workLimit);
  console.log(JSON.stringify({check:'resource-rejection',code:d.code,stage:d.stage,span:[start,end],work:out.workUnits,limit:out.workLimit}));
}
let failed=0,passed=0,observed=0;
for(const [name,test] of cases){
 try{test();const stress=/^R1[01] /.test(name);if(stress)observed++;else passed++;console.log(JSON.stringify({name,status:stress?'OBSERVED':'PASS'}));}
 catch(error){failed++;console.log(JSON.stringify({name,status:'FAIL',detail:String(error.message).slice(0,4000)}));}
}
console.log(JSON.stringify({summary:{passed,failed,observed,total:cases.length},candidate:PINNED_SHA}));
process.exitCode=failed?1:0;
