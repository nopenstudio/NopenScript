import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,cpSync,readFileSync,rmSync,existsSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {createHash} from 'node:crypto';
const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const examples=resolve('Examples/NS-COMPILER-FULL-001');
const root=mkdtempSync(join(tmpdir(),'nopen-v1-examples-'));
const sha=bytes=>createHash('sha256').update(bytes).digest('hex');
function run(...args){
    const p=spawnSync('dotnet',[dll,...args],{cwd:root,encoding:'utf8',timeout:120000,maxBuffer:16*1024*1024});
    assert.ifError(p.error);assert.equal(p.status,0,p.stderr);assert.equal(p.stderr,'');return JSON.parse(p.stdout);
}
function inspect(bytes){
    const code=48+6*32,start=Number(bytes.readBigUInt64LE(code+8)),count=bytes.readUInt32LE(code+4);
    const ops=Array.from({length:count},(_,i)=>bytes[start+i*16]);
    return {entry:bytes.readUInt32LE(24),ops};
}
try{
    const a=join(root,'a'),b=join(root,'b');
    for(const dest of [a,b])cpSync(examples,dest,{recursive:true,filter:p=>!p.endsWith('/out')});
    for(const [file,count] of [['small',1],['multi',3],['inventory',10]]){
        const manifest=dir=>join(dir,'project-v1',file+'.xml');
        const plan=run('plan',manifest(a));assert.equal(plan.targets.length,count);
        const first=run('build',manifest(a)),second=run('build',manifest(b),'--measure');
        assert.equal(first.products.length,count);assert.equal(second.products.length,count);
        const compiled=new Map();
        for(let i=0;i<count;i++){
            const p=first.products[i],q=second.products[i];
            assert.equal(p.name,plan.targets[i].name);assert.equal(q.name,p.name);
            const x=readFileSync(p.output),y=readFileSync(q.output);
            assert.deepEqual(x,y);assert.equal(p.sha256,sha(x));assert.equal(q.sha256,p.sha256);
            assert.equal(p.bytes,x.length);assert.equal(q.measurement.outputBytes,y.length);
            compiled.set(p.name,inspect(x));
            console.log(JSON.stringify({project:file,product:p.name,module:p.module,bytes:p.bytes,sha256:p.sha256,measurement:q.measurement}));
        }
        if(file==='multi'){
            assert.equal(compiled.get('stock').entry,0);assert.equal(compiled.get('audit').entry,0);
            assert.equal(compiled.get('quantity').entry,0xffffffff);
            assert(!compiled.get('stock').ops.includes(0x32));assert(compiled.get('audit').ops.includes(0x32));
            assert(compiled.get('stock').ops.includes(0x33));assert(compiled.get('audit').ops.includes(0x33));
        }
    }
    const only=join(root,'selected');cpSync(examples,only,{recursive:true,filter:p=>!p.endsWith('/out')});
    const result=run('build',join(only,'project-v1','multi.xml'),'--target','stock');
    assert.deepEqual(result.products.map(p=>p.name),['quantity','stock']);
    assert(!existsSync(join(only,'project-v1','out','multi','audit.app')));
    console.log('Checked-in small, medium and multi-target projects: PASS');
}finally{rmSync(root,{recursive:true,force:true});}
