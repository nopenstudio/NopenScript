import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';

const dll = process.argv.slice(2).find(argument => !argument.startsWith('--')) ?? 'Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll';
const pkg = {packageRef:'review/provider',sourceId:null,span:null};
const sourceId = 'binder-review.ns';
const output = (text, stage, data) => {
  const request = {version:1, language:'6.0', id:'binder-review', stage,
    input:{sourceId,bytesBase64:Buffer.from(text).toString('base64')}, ...data};
  const run = spawnSync('dotnet',[dll],{input:JSON.stringify(request),encoding:'utf8',timeout:15000});
  assert.ifError(run.error);
  assert.equal(run.status,0,run.stderr);
  return JSON.parse(run.stdout);
};
const kind = (type,constant) => ({kind:type,constant});
function bind(text, imports=[], configure = () => ({})) {
  const project = {moduleId:'review',ntMode:false,aliases:[],imports:imports.map(host=>({
    localName:host.path.at(-1),ownerPath:host.path.slice(0,-1),entityId:host.entityId,
    kind:host.signatures?.length ? 'Callable':'Object',origin:pkg,
  }))};
  const b1 = output(text,'declaration',{project});
  assert.equal(b1.status,'ok',JSON.stringify(b1.diagnostics));
  const entries = b1.scopes.flatMap(scope=>scope.symbols.map(symbol=>({
    scopeId:scope.scopeId,symbolId:symbol.symbolId,path:symbol.path,entityId:symbol.entityId ?? symbol.symbolId,
    kind:symbol.kind,
  })));
  const route = (...path) => {
    const entry = entries.find(item=>item.path.join('/')===path.join('/'));
    assert(entry, path.join('/'));
    const {scopeId,symbolId,entityId} = entry;
    return {scopeId,symbolId,entityId,path};
  };
  const policy = (route,mask,more={}) => ({route,path:mask,host:mask,entity:mask,inherited:mask,...more});
  const {staticOnly=false,...model} = configure(route,policy);
  return output(text,'binder',{staticOnly,bindingInput:{project,capabilities:[],frames:[],hosts:imports, ...model}});
}
function denial(out,stage,code,text,fragment) {
  assert.equal(out.status,'diagnostic',JSON.stringify(out));
  assert.equal(out.root,null);
  assert.deepEqual(out.obligations,[]);
  const [d] = out.diagnostics;
  assert.equal(d.stage,stage);
  assert.equal(d.code,code);
  assert.equal(d.primarySpan.sourceId,sourceId);
  assert.equal(Buffer.from(text).subarray(d.primarySpan.start[0],d.primarySpan.end[0]).toString(),fragment);
}
const host = (path,entityId,value,extra={})=>({path,entityId,value,signatures:[], ...extra});
const receiver = host(['Ekran'],'screen',kind('List'),{nominalName:'Ekran'});
const child = host(['Ekran','Panel'],'child',kind('Int',4));
const borrowedCmd = host(['F'],'command',kind('Command'),{borrowed:true});
const knownRow = host(['Panel'],'panel',{kind:'List',items:[kind('Int',1)]},{borrowed:true});
const callable = host(['sil'],'clear',kind('Command'),{signatures:[{id:'clear',convention:'Ordinary',
  receiver:null,destination:null,explicit:[{mode:'Row',type:'Int',required:776}]}]});
const executeFrame = (fragment,active=true)=>{
  const text = 'oluştur |F|: Ekran { '+fragment+' }';
  const result=bind(text,[receiver,child],(r,p)=>({
    frames:[{callableSymbolId:r('f').symbolId,convention:'External',receiverSymbolId:r('ekran').symbolId,borrowFrameId:'frame'}],
    capabilities:[p(r('ekran'),16),p(r('ekran','panel'),3,{borrowActive:active})],
    denyUnlistedCapabilities:true,
  }));
  return {text,result};
};
const cases = [
  ['borrowed child selector Bind',()=>{ const {text,result}=executeFrame('X: [bu daki Panel]_1_.');denial(result,'permission','E_PERMISSION',text,'Panel'); }],
  ['borrowed child selector Tut',()=>{ const {text,result}=executeFrame('[bu daki Panel]_1_ tut.');denial(result,'permission','E_PERMISSION',text,'Panel'); }],
  ['borrowed concatenation selector Komut',()=>{const text='X: ([1,F]+2)_2_.';
    denial(bind(text,[borrowedCmd]),'permission','E_PERMISSION',text,'F');}],
  ['borrowed nested selector Komut',()=>{const text='X: [[F]]_1__1_.';denial(bind(text,[borrowedCmd]),'permission','E_PERMISSION',text,'F');}],
  ['bare imported denies missing and zero policy',()=>{ const text='Panel.';
    for(const present of [false,true]) denial(bind(text,[knownRow],(r,p)=>({
      denyUnlistedCapabilities:true,capabilities:present?[p(r('panel'),0)]:[],
    })),'permission','E_PERMISSION',text,'Panel');
  }],
  ['direct and parenthesized alias retain Access',()=>{for(const text of ['X: Panel.','X: (Panel).']) {
    const out = bind(text,[host(['Panel'],'panel',kind('Int',7))],(r,p)=>({
      denyUnlistedCapabilities:true,capabilities:[p(r('panel'),1)],
    }));
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    assert.equal(out.root.find(node=>node.kind==='Bind').bind.source.entityId,'panel');
    assert(out.obligations.some(f=>f.request.requested==='Access'));
  }}],
  ['bare ordinary host callable keeps its call interpretation',()=>{
    const fn=host(['F'],'function',kind('Command'),{signatures:[{id:'ordinary',convention:'Ordinary',
      receiver:null,destination:null,explicit:[]}]});
    const out=bind('F.',[fn],(r,p)=>({capabilities:[p(r('f'),64)],denyUnlistedCapabilities:true}));
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    assert(out.root.some(n=>n.call?.signatureId==='ordinary'));
  }],
  ['expired exact tuple',()=>{const text='Panel_1_yı sil.';denial(bind(text,[knownRow,callable],(r,p)=>({
    denyUnlistedCapabilities:true,capabilities:[p(r('panel'),777),p(r('sil'),64),
      p(r('panel'),777,{tuple:[1],tupleMask:776,borrowActive:false})],
  })),'permission','E_PERMISSION',text,'yı');}],
  ['known base deny with missing tuple',()=>{const text='Panel_1_yı sil.';denial(bind(text,[knownRow,callable],(r,p)=>({
    capabilities:[p(r('panel'),0),p(r('sil'),64)],
  })),'permission','E_PERMISSION',text,'Panel');}],
  ['valid exact tuple',()=>{const text='Panel_1_yı sil.';const out=bind(text,[knownRow,callable],(r,p)=>({
    denyUnlistedCapabilities:true,capabilities:[p(r('panel'),777),p(r('sil'),64),
      p(r('panel'),777,{tuple:[1],tupleMask:776,borrowActive:true})],
  }));assert.equal(out.status,'ok');assert(out.obligations.some(f=>f.request.tuple?.[0]===1));}],
  ['expired snapshot route',()=>{const {text,result}=executeFrame('X: bu daki Panel in.',false);denial(result,'permission','E_PERMISSION',text,'in');}],
  ['canonical SELF and active snapshot',()=>{assert.equal(executeFrame('X: BU daki Panel in.').result.status,'ok');}],
  ['static selection rejects scalar',()=>{const text='7_1_ tut.';denial(bind(text),'binder','E_TYPE',text,'1');}],
  ['local static value flow',()=>{const out=bind('X: 2. X + 3 tut.');assert.equal(out.status,'ok');assert(out.root.some(n=>n.kind==='Binary'&&n.value.constant===5));}],
  ['normative scalar and multi-list append',()=>{const out=bind('[1,2] + 7 tut.');assert.equal(out.status,'ok');assert(out.root.some(n=>n.kind==='Binary'&&n.value.kind==='List'));}],
  ['static constraints choose numeric operand',()=>{
    const text='inEkranın + 1 tut.';
    const objects=[host(['Ekranın'],'number',kind('Int',4)),host(['inEkran'],'text',kind('Text','s'))];
    for(const inputs of [objects,[...objects].reverse()]) {
      const out=bind(text,inputs,(r,p)=>({capabilities:[p(r('ekranın'),2),p(r('inekran'),0)]}));
      assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
      assert(out.root.some(n=>n.kind==='Binary'&&n.value.constant===5));
    }
  }],
  ['typed ambiguity and no viable operands remain distinct',()=>{
    const text='inEkranın + 1 tut.';
    const two = (a,b)=>[host(['Ekranın'],'first',a),host(['inEkran'],'second',b)];
    const ambiguous=bind(text,two(kind('Int',3),kind('Int',4)),(r,p)=>({
      capabilities:[p(r('ekranın'),0),p(r('inekran'),2)],
    }));
    assert.equal(ambiguous.diagnostics[0].stage,'binder');
    assert.equal(ambiguous.diagnostics[0].code,'E_AMBIG');
    assert.equal(ambiguous.root,null);
    assert.equal(ambiguous.diagnostics[0].primarySpan.start[0],0);
    const mismatch=bind(text,two(kind('Text','a'),kind('Text','b')));
    assert.equal(mismatch.diagnostics[0].stage,'binder');
    assert.equal(mismatch.diagnostics[0].code,'E_TYPE');
    assert.equal(mismatch.root,null);
  }],
  ['selection and condition retain admissible typed alternatives',()=>{
    const choices=[host(['Ekranın'],'number',kind('Int',1)),host(['inEkran'],'text',kind('Text','s'))];
    for(const [text,kindName] of [['inEkranın ise { 1 tut. }','Conditional'],
      ['A_(inEkranın)_ tut.','Selection']]) {
      const out=bind(text,[...choices,host(['A'],'array',{kind:'List',items:[kind('Int',8)]})]);
      assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
      assert(out.root.some(n=>n.kind===kindName));
      assert(out.root.some(n=>n.kind==='Read' && n.route.entityId==='number'));
      assert(!out.root.some(n=>n.route?.entityId==='text'));
    }
  }],
  ['call slot rejects incompatible packed argument',()=>{
    const text='Konsol a inEkranın ekle.';
    const append=host(['ekle'],'append',kind('Command'),{signatures:[{id:'append',convention:'External',
      receiver:{mode:'Ref',type:'Reference',nominalName:'Konsol',required:4},destination:null,
      explicit:[{mode:'Value',type:'Int',required:2}]}]});
    const out=bind(text,[host(['Konsol'],'console',kind('List'),{nominalName:'Konsol'}),append,
      host(['Ekranın'],'number',kind('Int',4)),host(['inEkran'],'text',kind('Text','s'))]);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    const selected=out.root.find(n=>n.call);
    assert.equal(out.root[selected.call.explicit[0]].route.entityId,'number');
  }],
  ['dynamic selection publishes escape check',()=>{
    const text='X: [F]_I_.';
    const out=bind(text,[borrowedCmd,host(['I'],'index',kind('Int'))]);
    denial(out,'permission','E_PERMISSION',text,'F');
    assert.deepEqual(out.diagnostics[0].primarySpan.start,[4,1,5]);
    assert.deepEqual(out.diagnostics[0].primarySpan.end,[5,1,6]);
    assert.deepEqual(out.escapeObligations,[]);
  }],
  ['host aggregate element without provenance carries dynamic obligation',()=>{
    const out=bind('X: (Panel)_1_.',[host(['Panel'],'panel',{kind:'List',items:[kind('Reference')]})]);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    assert.equal(out.escapeObligations.length,1);
    assert.equal(out.escapeObligations[0].route.entityId,'panel');
  }],
  ['transitive source parameter effects',()=>{
    const text='oluştur |Leaf|: Tam Sayı { 1. Parametrenin tut. } oluştur |Wrap|: Tam Sayı { (1. Parametreyi)ın Leaf. } (1)u Wrap.';
    const staticResult=bind(text,[],()=>({staticOnly:true}));
    assert.equal(staticResult.status,'ok',JSON.stringify(staticResult.diagnostics));
    const wrapper=staticResult.root.find(n=>n.kind==='Declaration'&&n.route.path[0]==='wrap');
    assert.equal(wrapper.declaredSignatures[0].explicit[0].required,'Read, Configure');
    const integrated=bind(text);
    assert.equal(integrated.status,'diagnostic');
    assert.equal(integrated.diagnostics[0].stage,'permission');
    assert.equal(integrated.diagnostics[0].code,'E_PERMISSION');
    assert.equal(integrated.root,null);
  }],
  ['recursive source effects converge across nested scopes',()=>{
    const text='oluştur |F|: Tam Sayı { 1 ise { (1. Parametreyi)ın G. } } '
      +'oluştur |G|: Tam Sayı { (1. Parametreyi)ın F. 1. Parametrenin tut. }';
    const out=bind(text,[],()=>({staticOnly:true}));
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    for(const name of ['f','g']) {
      const declaration=out.root.find(n=>n.kind==='Declaration'&&n.route.path[0]===name);
      assert.equal(declaration.declaredSignatures[0].explicit[0].required,'Read, Configure');
    }
  }],
  ['structured invalid host constant',()=>{const out=bind('Panel in.',[host(['Panel'],'panel',kind('Int','wrong'))]);
    assert.equal(out.status,'invalid-input');}],
];
const coreCases = [
  ['bare, grouped and uppercase SELF enforce the expired receiver policy',()=>{
    for(const expr of ['bu','(bu)','BU','(BU)']) {
      const text = 'oluştur |F|: Ekran { '+expr+'. }';
      const input = active => bind(text,[receiver],(r,p)=>({
        frames:[{callableSymbolId:r('f').symbolId,convention:'External',receiverSymbolId:r('ekran').symbolId,borrowFrameId:'frame'}],
        capabilities:[p(r('ekran'),1,{borrowActive:active})], denyUnlistedCapabilities:true,
      }));
      denial(input(false),'permission','E_PERMISSION',text,expr.replace(/[()]/g,''));
      assert.equal(input(true).status,'ok');
    }
  }],
  ['ile and list selection retain identical borrow witnesses',()=>{
    for(const expr of ['(1 ile bu daki Panel)_2_','[1,bu daki Panel]_2_']) {
      for(const statement of ['X: '+expr+'.',expr+' tut.']) {
        const {text,result}=executeFrame(statement);
        denial(result,'permission','E_PERMISSION',text,'Panel');
      }
    }
    for(const expr of ['(1 ile bu daki Panel)_1_','[1,bu daki Panel]_1_']) {
      const {result}=executeFrame('X: '+expr+'.');
      assert.equal(result.status,'ok',JSON.stringify(result.diagnostics));
      assert.deepEqual(result.escapeObligations,[]);
    }
  }],
  ['snapshot of opaque aggregate emits an operand-linked persistence check',()=>{
    for(const tag of ['Reference','Command']) for(const text of ['X: Panel in.','Panel in tut.']) {
      const out=bind(text,[host(['Panel'],'panel',{kind:'List',items:[kind(tag)]})],(r,p)=>({
        capabilities:[p(r('panel'),2)],denyUnlistedCapabilities:true,
      }));
      assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
      assert.equal(out.escapeObligations.length,1);
      const check=out.escapeObligations[0];
      assert(check.operandId>=0 && check.sinkId>check.operandId);
      assert.equal(check.route.entityId,'panel');
    }
  }],
  ['nested RHS effects invalidate prior facts and grouped local reads agree',()=>{
    for(const text of ['X: 2. Y: ({ X: 0. }). 1/X tut.','X: 0. Y: ({ X: 2. }). 1/X tut.']) {
      const staticOut=bind(text,[],()=>({staticOnly:true}));
      assert.equal(staticOut.status,'ok',JSON.stringify(staticOut.diagnostics));
      const division=staticOut.root.find(n=>n.kind==='Binary'&&n.operator==='SLASH');
      assert(division);
      assert.equal(division.value.constant,null);
    }
    const zeroText='X: 2. Y: ({ X: 0. }). 1/X tut.';
    denial(bind(zeroText),'binder','E_DIV_ZERO',zeroText,'/');
    const safeOut=bind('X: 0. Y: ({ X: 2. }). 1/X tut.');
    assert.equal(safeOut.status,'ok',JSON.stringify(safeOut.diagnostics));
    const safeDivision=safeOut.root.find(n=>n.kind==='Binary'&&n.operator==='SLASH');
    assert(safeDivision);
    assert.equal(safeDivision.value.constant,null);
    const out=bind('X: 2. (X)+3 tut.');
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    assert(out.root.some(n=>n.kind==='Binary'&&n.value.constant===5));
  }],
  ['unary numeric demand is invariant under group and catalog order',()=>{
    for(const text of ['-inEkranın tut.','-(inEkranın) tut.']) {
      const choices=[host(['Ekranın'],'number',kind('Int',4)),host(['inEkran'],'text',kind('Text','s'))];
      for(const inputs of [choices,[...choices].reverse()]) {
        const out=bind(text,inputs);
        assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
        assert(out.root.some(n=>n.kind==='Unary'&&n.value.constant===-4));
      }
    }
  }],
  ['safe and mixed dynamic choices carry different escape proofs',()=>{
    const index=host(['I'],'index',kind('Int'));
    const safe=bind('X: [1,2]_I_.',[index]);
    assert.equal(safe.status,'ok',JSON.stringify(safe.diagnostics));
    assert.deepEqual(safe.escapeObligations,[]);
    const mixed=bind('X: [1,F]_I_.',[index,borrowedCmd]);
    assert.equal(mixed.status,'ok',JSON.stringify(mixed.diagnostics));
    const [guard]=mixed.escapeObligations;
    const operand=mixed.root.find(node=>node.semanticId===guard.operandId);
    const sink=mixed.root.find(node=>node.semanticId===guard.sinkId);
    assert.equal(operand.kind,'Selection');
    assert.equal(sink.kind,'Bind');
  }],
  ['all in-range dynamic choices borrowing rejects before publication',()=>{
    const text='X: [F,F]_I_.';
    const out=bind(text,[borrowedCmd,host(['I'],'index',kind('Int'))]);
    denial(out,'permission','E_PERMISSION',text,'F');
    assert.deepEqual(out.escapeObligations,[]);
  }],
  ['alias source ceilings reject known denial with a missing target policy',()=>{
    const text='X: Panel. Y: (X). Y in tut.';
    const out=bind(text,[host(['Panel'],'panel',kind('Int',4))],(r,p)=>({capabilities:[p(r('panel'),1)]}));
    denial(out,'permission','E_PERMISSION',text,'in');
  }],
  ['source summary links contributions to the callable body',()=>{
    const text='oluştur |F|: Tam Sayı { 7 tut. } (1)u F.';
    const out=bind(text);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    const [summary]=out.callables;
    assert.equal(summary.resultOperations.length,1);
    const contribution=out.root.find(node=>node.semanticId===summary.resultOperations[0]);
    assert.equal(contribution.kind,'Emit');
    assert(summary.effects.includes('Contribution'));
  }],
  ['block result selector preserves its emitted contribution',()=>{
    const out=bind('({ 7 tut. })_1_ tut.');
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    assert(out.root.some(node=>node.kind==='Selection' && node.value.constant===7));
    assert.deepEqual(out.escapeObligations,[]);
  }],
  ['4, 8 and 16 independent slot demands prune incompatible alternatives',()=>{
    for(const count of [4,8,16]) {
      const text='Konsol a '+Array(count).fill('inEkranın').join(', ')+' F.';
      const fn=host(['F'],'f',kind('Command'),{signatures:[{id:'f',convention:'External',
        receiver:{mode:'Ref',type:'Reference',nominalName:'Konsol',required:4},destination:null,
        explicit:Array.from({length:count},()=>({mode:'Value',type:'Int',required:2}))}]});
      const out=bind(text,[host(['Konsol'],'console',kind('List'),{nominalName:'Konsol'}),fn,
        host(['inEkran'],'text',kind('Text','s')),host(['Ekranın'],'number',kind('Int',4))]);
      assert.equal(out.status,'ok',JSON.stringify(out.diagnostics ?? out));
      const call=out.root.find(n=>n.call).call;
      assert.equal(call.explicit.length,count);
      assert(call.explicit.every(index=>out.root[index].route.entityId==='number'));
    }
  }],
];
const continuationCases = [
  ['non-escaping dynamic borrowed selection and earlier static index diagnostics',()=>{
    const inputs=[borrowedCmd,host(['I'],'index',kind('Int'))];
    const temporary=bind('[F]_I_.',inputs);
    assert.equal(temporary.status,'ok',JSON.stringify(temporary.diagnostics));
    assert.deepEqual(temporary.escapeObligations,[]);
    for(const [coordinate,code,span] of [['2','E_INDEX','2'],['"n"','E_TYPE','"n"']]) {
      const text='X: [F]_'+coordinate+'_.';
      denial(bind(text,inputs),'binder',code,text,span);
    }
  }],
  ['mixed selection links distinct bounds and persistence guards with exact spans',()=>{
    const out=bind('X: [1,F]_I_.',[borrowedCmd,host(['I'],'index',kind('Int'))]);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    const [guard]=out.escapeObligations;
    const selection=out.root.find(node=>node.semanticId===guard.operandId);
    const sink=out.root.find(node=>node.semanticId===guard.sinkId);
    assert.equal(sink.kind,'Bind');
    assert.equal(guard.checkPoint,'BeforePersistence');
    assert.equal(guard.carrierSpan.start.byteOffset,3);
    assert.equal(guard.carrierSpan.end.byteOffset,11);
    assert.equal(selection.selectionCheck.checkPoint,'BeforeSelection');
    assert.equal(selection.selectionCheck.operationId,selection.semanticId);
    assert.equal(selection.selectionCheck.axisIds.length,1);
    assert(out.root.some(node=>node.semanticId===selection.selectionCheck.axisIds[0]));
  }],
  ['source capture substitutes an exact binding and preserves the consumer request',()=>{
    const text='oluştur |F|: Tam Sayı { X in tut. } X: 7. (1)u F.';
    const out=bind(text);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    const invocation=out.invocations.find(item=>item.captures.some(capture=>capture.route.path[0]==='x'));
    assert(invocation);
    const capture=invocation.captures.find(item=>item.route.path[0]==='x');
    assert.equal(capture.valueKind,'Int');
    assert.equal(capture.requiresRuntimeBinding,false);
    assert(out.obligations.some(fact=>fact.operationId===invocation.operationId &&
      fact.templateOperationId===capture.templateOperationId && fact.request.required==='Read'));
  }],
  ['source capture checks the actual alias ceiling',()=>{
    const text='oluştur |F|: Tam Sayı { X in tut. } X: Panel. (1)u F.';
    const inputs=[host(['Panel'],'panel',kind('Int',7))];
    const out=bind(text,inputs,(r,p)=>({capabilities:[p(r('panel'),1)]}));
    denial(out,'permission','E_PERMISSION',text,'in');
    assert.deepEqual(out.escapeObligations,[]);
  }],
  ['source capture requirements propagate through a recursive call graph',()=>{
    const text='oluştur |F|: Tam Sayı { (1)u G. } oluştur |G|: Tam Sayı { (1)u F. X in tut. } X: 7. (1)u F.';
    const out=bind(text);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    const calls=out.invocations.filter(invocation=>invocation.captures.some(capture=>capture.route.path[0]==='x'));
    assert.equal(calls.length,3);
    assert(calls.some(invocation=>invocation.captures.some(capture=>capture.requiresRuntimeBinding)));
    assert(calls.some(invocation=>invocation.captures.some(capture=>!capture.requiresRuntimeBinding)));
  }],
  ['alias retains old entity after slot rebind and loop recovers definite facts',()=>{
    const text='X: 7. Y: X. X: 0. 1/Y tut. tekrarla.';
    const out=bind(text);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    assert(out.root.some(node=>node.operator==='SLASH'&&node.value.constant===0));
    const read=out.root.find(node=>node.kind==='Read'&&node.route.path[0]==='y');
    assert.equal(read.value.constant,7);
  }],
  ['known source Result length gives the selector its static diagnostic',()=>{
    const text='oluştur |F|: Tam Sayı { 7 tut. } ((1)u F)_2_ tut.';
    denial(bind(text),'binder','E_INDEX',text,'2');
  }],
  ['branch joins retain stable slots and discard possible rebindings',()=>{
    const text='X: 7. Y: 9. 1 ise { X: 0. } 1/X tut. Y+1 tut.';
    const out=bind(text);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    assert(out.root.some(node=>node.operator==='SLASH' && node.value.constant===null));
    assert(out.root.some(node=>node.operator==='PLUS' && node.value.constant===10));
  }],
  ['repeat header hides mutable host payload reachable from the back edge',()=>{
    const fx=host(['F'],'callable',kind('Command'),{signatures:[{id:'f',convention:'Ordinary',
      receiver:null,destination:null,explicit:[]}]});
    const text='1/Panel tut. F. tekrarla.';
    const out=bind(text,[fx,host(['Panel'],'panel',kind('Int',0))]);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    assert(out.root.some(node=>node.operator==='SLASH' && node.value.constant===null));
  }],
  ['a later operand never folds with a stale value across nested effects',()=>{
    const text='X: 0. ({ X: 2. 1 tut. })_1_ / X tut.';
    const out=bind(text);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    assert(out.root.some(node=>node.operator==='SLASH'&&node.value.constant===null));
  }],
];
// Isolated R2 experiment controls; existing case sets and oracles are unchanged.
const thinkingR2Cases = [
  ['all successful multi-axis selections retain the borrowed leaf',()=>{
    const inputs=[borrowedCmd,host(['I'],'index',kind('Int'))];
    for(const axes of ['I,1','1,I','I__1','1__I','1,1']){
      const text='X: [[F]]_'+axes+'_.';
      const out=bind(text,inputs);
      denial(out,'permission','E_PERMISSION',text,'F');
      assert.deepEqual(out.escapeObligations,[]);
      assert.equal(out.diagnostics[0].primarySpan.start[0],5);
      assert.equal(out.diagnostics[0].primarySpan.end[0],6);
    }
    const text='[[F]]_I,1_ tut.';
    denial(bind(text,inputs),'permission','E_PERMISSION',text,'F');
    const temporary=bind('[[F]]_I,1_.',inputs);
    assert.equal(temporary.status,'ok',JSON.stringify(temporary.diagnostics));
    assert.deepEqual(temporary.escapeObligations,[]);
  }],
  ['mixed multi-axis leaves retain connected dynamic guard',()=>{
    const out=bind('X: [[F],[7]]_I,1_.',[borrowedCmd,host(['I'],'index',kind('Int'))]);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    const guard=out.escapeObligations.find(g=>out.root.some(n=>n.semanticId===g.sinkId&&n.kind==='Bind'));
    assert(guard);
    const selection=out.root.find(n=>n.semanticId===guard.operandId);
    assert(selection?.selectionCheck);
    assert.equal(selection.selectionCheck.axisIds.length,2);
  }],
  ['stable aggregate bounds through local and alias slots',()=>{
    for(const [text,fragment] of [
      ['X: [1,2]. X_3_ tut.','3'],
      ['X: [1,[2,3]]. X_2,3_ tut.','3'],
      ['X: [1,2]. (X)_3_ tut.','3'],
      ['X: [1,2]. Y: X. X: [7,8,9]. Y_3_ tut.','3'],
    ]) {
      const out=bind(text);
      denial(out,'binder','E_INDEX',text,fragment);
      assert.deepEqual(out.escapeObligations,[]);
    }
    for(const text of ['X: [1,2]. X_2_ tut.','X: [1,[2,3]]. (X)_2,1_ tut.',
      'X: [1,2]. Y: X. X: [7,8,9]. Y_2_ tut.']){
      const out=bind(text);
      assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
      assert(out.root.some(n=>n.kind==='Selection'&&n.value.kind==='Int'&&n.value.constant===2));
      assert.deepEqual(out.escapeObligations,[]);
    }
  }],
  ['capture read resolves the binding at its operation',()=>{
    const inputs=[host(['Panel'],'panel',kind('Int',7))];
    const model=(r,p)=>({capabilities:[p(r('panel'),1)]});
    const text='oluştur |F|: Tam Sayı { X: 9. X in tut. } X: Panel. (1)u F.';
    const out=bind(text,inputs,model);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    const invocation=out.invocations.find(i=>i.captures.some(c=>c.route.path[0]==='x'));
    assert(invocation);
    assert(out.obligations.some(f=>f.operationId===invocation.operationId&&
      f.templateOperationId!=null&&f.request.required==='Read'&&f.request.route.path[0]==='x'));
    const reverse='oluştur |F|: Tam Sayı { X in tut. X: 9. } X: Panel. (1)u F.';
    denial(bind(reverse,inputs,model),'permission','E_PERMISSION',reverse,'in');
  }],
];
// ROOT rework controls: keep the pre-existing review and continuation oracles intact.
thinkingR2Cases.push(
  ['nested opaque host projections preserve locator and independent guards',()=>{
    const inputs=[host(['Panel'],'panel',{kind:'List',items:[{kind:'List',items:[kind('Reference'),kind('Int',7)]}]})];
    for(const expr of ['(Panel)_1,1_','(Panel)_1__1_','((Panel)_1_)_1_']){
      const out=bind('X: '+expr+'.',inputs);
      assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
      assert.equal(out.escapeObligations.length,1);
      const [guard]=out.escapeObligations;
      assert.equal(guard.route?.entityId,'panel');
      assert.equal(out.root.find(n=>n.semanticId===guard.sinkId)?.kind,'Bind');
      assert(out.root.find(n=>n.semanticId===guard.operandId)?.selectionCheck);
    }
    const safe=bind('X: (Panel)_1,2_.',inputs);
    assert.equal(safe.status,'ok',JSON.stringify(safe.diagnostics));
    assert.deepEqual(safe.escapeObligations,[]);
  }],
  ['unequal branches project only successful leaves and preserve diagnostic spans',()=>{
    const inputs=[borrowedCmd,host(['I'],'index',kind('Int'))];
    for(const [text,code,span] of [
      ['X: [[7],[7,F]]_I,2_.','E_PERMISSION','F'],
      ['X: [[F],[7,F]]_I,3_.','E_INDEX','3'],
      ['X: ([[F],[F]]+[[F]])_I,1_.','E_PERMISSION','F'],
    ]){
      const out=bind(text,inputs);
      denial(out,code==='E_PERMISSION'?'permission':'binder',code,text,span);
      assert.deepEqual(out.escapeObligations,[]);
    }
    const safe=bind('X: [[F],[7,8]]_I,2_.',inputs);
    assert.equal(safe.status,'ok',JSON.stringify(safe.diagnostics));
    assert.deepEqual(safe.escapeObligations,[]);
  }],
  ['nested invocation sees the preceding write, not the root entry alias',()=>{
    const inputs=[host(['Panel'],'panel',kind('Int',7))];
    const model=(r,p)=>({capabilities:[p(r('panel'),1)]});
    const prefix='oluştur |G|: Tam Sayı { X in tut. } oluştur |F|: Tam Sayı { ';
    const suffix=' } X: Panel. (1)u F.';
    const out=bind(prefix+'X: 9. (1)u G.'+suffix,inputs,model);
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    assert(out.invocations.some(i=>i.captures.some(c=>c.route.path[0]==='x'&&
      c.permission?.required==='Read'&&c.invocationOperationId!==i.operationId&&
      c.storageVersion<0&&c.sourceCeilings==null)));
    const reverse=prefix+'(1)u G. X: 9.'+suffix;
    denial(bind(reverse,inputs,model),'permission','E_PERMISSION',reverse,'in');
  }],
  ['independent invocations retain distinct entry storage witnesses',()=>{
    const inputs=[host(['Panel'],'panel',kind('Int',7))];
    const text='oluştur |G|: Tam Sayı { X in tut. } X: Panel. (1)u G. X: 9. (1)u G.';
    const out=bind(text,inputs,(r,p)=>({capabilities:[p(r('panel'),3)]}));
    assert.equal(out.status,'ok',JSON.stringify(out.diagnostics));
    const captures=out.invocations.flatMap(i=>i.captures.filter(c=>c.route.path[0]==='x'&&
      c.permission?.required==='Read'));
    assert(captures.some(c=>c.storageEntityId==='panel'&&c.sourceCeilings!=null));
    assert(captures.some(c=>c.storageVersion<0&&c.sourceCeilings==null));
  }],
  ['captured aliases preserve their own storage across rebind',()=>{
    const inputs=[host(['Panel'],'panel',kind('Int',7))];
    const model=(r,p)=>({capabilities:[p(r('panel'),1)]});
    const text='oluştur |F|: Tam Sayı { Y: X. X: 9. Y in tut. } X: Panel. (1)u F.';
    denial(bind(text,inputs,model),'permission','E_PERMISSION',text,'in');
    const permitted=bind(text,inputs,(r,p)=>({capabilities:[p(r('panel'),3)]}));
    assert.equal(permitted.status,'ok',JSON.stringify(permitted.diagnostics));
  }],
  ['conditional recursive capture rebind converges with stable identities',()=>{
    const inputs=[host(['Panel'],'panel',kind('Int',7))];
    const model=(r,p)=>({capabilities:[p(r('panel'),1)]});
    const text='oluştur |F|: Tam Sayı { X: 9. 1 ise { (1)u F. } X in tut. } X: Panel. (1)u F.';
    const first=bind(text,inputs,model),second=bind(text,inputs,model);
    assert.equal(first.status,'ok',JSON.stringify(first.diagnostics));
    assert.deepEqual(second,first);
    const reverse='oluştur |F|: Tam Sayı { X in tut. X: 9. 1 ise { (1)u F. } } X: Panel. (1)u F.';
    denial(bind(reverse,inputs,model),'permission','E_PERMISSION',reverse,'in');
  }],
  ['source return transfers outer binding before subsequent ordinary read',()=>{
    const inputs=[host(['Panel'],'panel',kind('Int',7))];
    const model=(r,p)=>({capabilities:[p(r('panel'),1)]});
    const text='oluştur |F|: Tam Sayı { X: Panel. } X: 9. (1)u F. X in tut.';
    denial(bind(text,inputs,model),'permission','E_PERMISSION',text,'in');
    const safe=bind('oluştur |F|: Tam Sayı { X: 9. } X: Panel. (1)u F. X in tut.',inputs,model);
    assert.equal(safe.status,'ok',JSON.stringify(safe.diagnostics));
  }],
  ['captured aggregate and returned Result use the relational projector',()=>{
    const text='oluştur |F|: Tam Sayı { X_3_ tut. } X: [1,2]. (1)u F.';
    denial(bind(text),'binder','E_INDEX',text,'3');
    const safe=bind('oluştur |F|: Tam Sayı { X_2_ tut. } X: [1,2]. (1)u F.');
    assert.equal(safe.status,'ok',JSON.stringify(safe.diagnostics));
    const result='oluştur |F|: Tam Sayı { [[1,2],[3,4]] tut. } X: ((1)u F)_1,2,3_.';
    denial(bind(result),'binder','E_INDEX',result,'3');
  }]
);
let failed=0;
for(const [name,test] of process.argv.includes('--thinking-r2') ? thinkingR2Cases : process.argv.includes('--continuation') ? continuationCases : process.argv.includes('--core') ? coreCases : cases) {
  try {test(); console.log(JSON.stringify({name,status:'PASS'}));}
  catch(error) {failed++;console.log(JSON.stringify({name,status:'FAIL',detail:error.message.slice(0,4000)}));}
}
process.exitCode=failed?1:0;
