// TRIAL-003: immutable reviewer evidence and explicit candidate pin.
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {readFileSync,mkdtempSync,writeFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {spawnSync} from 'node:child_process';
import {fileURLToPath} from 'node:url';

const args=process.argv.slice(2);
assert.equal(args.shift(),'--candidate','Usage: node Tests/Golden/v6-binder-trial003.mjs --candidate <exact HEAD> [--functional-only] [DLL]');
const candidate=args.shift();
assert(/^[a-f0-9]{40}$/.test(candidate??''),'Exact candidate SHA required');
const original=readFileSync(fileURLToPath(new URL('./v6-binder-trial003-review-original.mjs',import.meta.url)));
assert.equal(createHash('sha256').update(original).digest('hex'),'f3e1b613f34bb6514ae8165ff1c2e5e6c9e6f192ea62cebd4cd19e5dd5f31534');
const oldPin="const PINNED_SHA='cb30e2eaa338a084a942b82638020f9c43779151';";
const source=original.toString('utf8');
assert.equal(source.split(oldPin).length,2);
const pinned=source.replace(oldPin,"const PINNED_SHA='"+candidate+"';");
const dir=mkdtempSync(join(tmpdir(),'ns007-trial003-'));
try {
  const adapted=join(dir,'review.mjs');
  writeFileSync(adapted,pinned);
  const run=spawnSync(process.execPath,[adapted,...args],{stdio:'inherit'});
  assert.ifError(run.error);
  assert.equal(run.signal,null);
  const prefix=pinned.slice(0,pinned.indexOf('const cases=['));
  assert(prefix.endsWith('\n'));
  const extra=join(dir,'extra.mjs');
  writeFileSync(extra,prefix+`
const cases=[
  ['same selected identity preserves alias and independent selection check',()=>{
    const out=bind('X: [Panel,Panel]_I_. X in tut.',[panel,index],grant(3));
    ok(out);
    const alias=out.root.find(n=>n.kind==='Bind');
    assert.equal(alias.bind.isAlias,true);
    assert.equal(alias.bind.source.entityId,'panel');
    const text='X: [Panel,Panel]_3_.';
    reject(bind(text,[panel],grant(3)),text,'binder','E_INDEX','3');
  }],
  ['distinct selected references keep each source ceiling',()=>{
    const other=host(['Other'],'other',kind('Int',8));
    const text='X: [Panel,Other]_I_. X in tut.';
    ok(bind(text,[panel,other,index],(r,p)=>({capabilities:[p(r('panel'),3),p(r('other'),3)]})));
    reject(bind(text,[panel,other,index],(r,p)=>({capabilities:[p(r('panel'),1),p(r('other'),3)]})),text,'permission','E_PERMISSION','in');
  }],
  ['mutated host payload retains checked bounds',()=>{
    const text='Panel: [1,2]. Panel_3_ tut.';
    reject(bind(text,[panel],grant(131)),text,'binder','E_INDEX','3');
  }],
  ['nested Result and alias retain export ceiling',()=>{
    const list=host(['Panel'],'panel',{kind:'List',items:[kind('Int',7)]});
    const clear=host(['sil'],'clear',kind('Command'),{signatures:[{id:'clear',convention:'Ordinary',receiver:null,destination:null,explicit:[{mode:'Row',type:'Int',required:776}]}]});
    const model=(r,p)=>({capabilities:[p(r('panel'),1023),p(r('sil'),64)]});
    const inputs=[list,clear];
    const prefix='oluştur |G|: Tam Sayı { [Panel] tut. } X: ((1)u G)_1,1_. Y: (X). ';
    ok(bind(prefix+'Y_1_ tut.',inputs,model));
    const text=prefix+'Y_1_yı sil.';
    reject(bind(text,inputs,model),text,'permission','E_PERMISSION','yı');
  }]
];
let failed=0;
for(const [name,test] of cases){
  try{test();console.log(JSON.stringify({name,status:'PASS'}));}
  catch(error){failed++;console.log(JSON.stringify({name,status:'FAIL',detail:String(error.message).slice(0,4000)}));}
}
console.log(JSON.stringify({additional:{passed:cases.length-failed,failed,total:cases.length},candidate:PINNED_SHA}));
process.exitCode=failed?1:0;
`);
  const more=spawnSync(process.execPath,[extra,...args],{stdio:'inherit'});
  assert.ifError(more.error);
  assert.equal(more.signal,null);
  process.exitCode=(run.status===0&&more.status===0)?0:1;
} finally {
  rmSync(dir,{recursive:true,force:true});
}
