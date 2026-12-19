import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {resolve} from 'node:path';

// Existing integrated Binder adapter; no new production logging or grants.
// Mirror CompilationProviders.Resolve for the ROW fixture's native import.
const dll=resolve(process.argv[2]??'Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll');
const source='oluştur |Ekran|: { oluştur |Panel|. Panel: [[7,8],[9,10]]. } Ekran daki Panel_2__1_yı F.';
const entityId='import:2:rows:write';
const project={moduleId:'rowtest',ntMode:false,aliases:[],imports:[{
    localName:'f',ownerPath:[],entityId,kind:'Callable',
    origin:{packageRef:'rows.npm2',sourceId:null,span:null}
}]};
const hosts=[{path:['f'],entityId,value:{kind:'Command'},nominalName:null,signatures:[{
    id:entityId,convention:'Ordinary',receiver:null,destination:null,
    explicit:[{mode:'Row',type:'Int',required:520}]
}]}];
const request={version:1,language:'6.0',id:'cp25-row-graph',stage:'binder',staticOnly:false,
    input:{sourceId:'entry.ns',bytesBase64:Buffer.from(source).toString('base64')},
    bindingInput:{project,hosts,frames:[],capabilities:[],denyUnlistedCapabilities:false}};
const p=spawnSync('dotnet',[dll],{input:JSON.stringify(request),encoding:'utf8',timeout:120000,maxBuffer:16*1024*1024});
assert.ifError(p.error);assert.equal(p.status,0,p.stderr);
const result=JSON.parse(p.stdout);
assert.equal(result.status,'ok',JSON.stringify(result.diagnostics));
assert.equal(result.producingStage,'permission');
const graph=result.root;
const byId=new Map(graph.map(n=>[n.semanticId,n]));
const call=graph.find(n=>n.call?.callable.entityId===entityId);
assert(call,'selected native ROW call');
const outer=graph[call.call.explicit[0]];
const inner=byId.get(outer.selectionCheck?.baseId);
assert(inner,'inner selection operation');
function witness(n){
    return {id:n.semanticId,kind:n.kind,valueKind:n.value.kind,route:n.route,
        request:n.request,requested:n.requested,selection:n.selectionCheck,
        inputs:n.children.map(i=>{
            const x=graph[i];return {id:x.semanticId,kind:x.kind,valueKind:x.value.kind,
                route:x.route,request:x.request,requested:x.requested};
        })};
}
console.log(JSON.stringify({fixture:'qualified-chained-row',outer:witness(outer),inner:witness(inner),
    cp24WouldRejectIntermediate:inner.value.kind!=='List'||inner.request!=null||inner.requested!=='None'}));
assert.equal(outer.kind,'Selection');assert.equal(inner.kind,'Selection');
assert.equal(inner.value.kind,'Unknown','B2 initializer payload is opaque, not a known List');
assert.equal(inner.request,null);assert.equal(inner.requested,'None');
assert.deepEqual(inner.route,outer.request.route);
assert.deepEqual(inner.route.path,['ekran','panel']);
// CP25 Owner's integrated witness: the qualified route is carried by
// Panel's Reference, not an additional outer Selection input. Enter/CHILD
// emission is checked separately in emitter-row-chain.mjs.
assert.equal(outer.value.kind,'Unknown');
assert.deepEqual(outer.route,inner.route);
assert.equal(outer.requested,'Configure, Row');
assert.equal(outer.request.requested,'Configure, Row');
assert.equal(outer.request.required,'Configure, Row');
assert.equal(outer.children.length,2);assert.equal(inner.children.length,2);
assert.equal(graph[outer.children[0]],inner);
const base=graph[inner.children[0]];
assert.equal(base.kind,'Reference');assert.deepEqual(base.route,inner.route);
assert.equal(outer.semanticId,18);assert.equal(inner.semanticId,16);
assert.equal(base.semanticId,14);
assert.equal(outer.selectionCheck.operationId,outer.semanticId);
assert.equal(inner.selectionCheck.operationId,inner.semanticId);
assert.equal(graph[inner.children[1]].semanticId,15);
assert.equal(graph[outer.children[1]].semanticId,17);
for(const [selection,coordinate] of [[inner,2],[outer,1]]){
    const axis=graph[selection.children.at(-1)];
    assert.equal(axis.value.constant,coordinate);
    assert.deepEqual(selection.selectionCheck.axisIds,[axis.semanticId]);
}
assert.equal(inner.selectionCheck.baseId,base.semanticId);
assert.equal(outer.selectionCheck.baseId,inner.semanticId);
assert.deepEqual(outer.request.tuple,[2,1]);
console.log('Integrated Binder qualified ROW graph and CP24 intermediate guard witness: PASS');
