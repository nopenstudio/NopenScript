import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,writeFileSync,readFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const dir=mkdtempSync(join(tmpdir(),'nopen-lowering-'));
const input=join(dir,'input.ns'),plain=join(dir,'plain.app'),optimized=join(dir,'optimized.app');
function run(text,target,opts=[]){
    writeFileSync(input,text);
    const p=spawnSync('dotnet',[dll,'compile',input,'-o',target,'--module','demo',...opts],
        {encoding:'utf8',timeout:120000});
    assert.ifError(p.error);return p;
}
function compile(text,target,opts=[]){
    const p=run(text,target,opts);
    assert.equal(p.status,0,p.stderr);
    assert.equal(p.stderr,'');
    return readFileSync(target);
}
function sec(bytes,id){
    const at=48+(id-1)*32;
    const count=bytes.readUInt32LE(at+4);
    const start=Number(bytes.readBigUInt64LE(at+8));
    const length=Number(bytes.readBigUInt64LE(at+16));
    assert(start+length<=bytes.length);
    return {count,data:bytes.subarray(start,start+length)};
}
function code(bytes){
    const {count,data}=sec(bytes,7);
    return Array.from({length:count},(_,i)=>Array.from({length:4},(_,j)=>data.readUInt32LE(i*16+j*4)));
}
function spans(bytes){
    const {count,data}=sec(bytes,9);
    return Array.from({length:count},(_,i)=>Array.from({length:8},(_,j)=>data.readUInt32LE(i*32+j*4)));
}
try{
    const text='oluştur |Panel|. oluştur |Kutu|. Panel: 3. Kutu: 5. Panel in + Kutu in tut.';
    const a=compile(text,plain),b=compile(text,optimized,['--optimize']);
    const old=code(a),next=code(b);
    // Exact four-instruction declaration guards, only for fresh base
    // locals, disappear. Every retained instruction and source span stays.
    const removed=new Set();
    for(let i=0;i<old.length;i++)
        if(old[i][0]===0x1b){
            assert(i>0);assert.equal(old[i-1][0],0x04);
            assert.equal(old[i+1][0],0x31);assert.equal(old[i+2][0],0x30);
            for(let j=i-1;j<=i+2;j++)removed.add(j);
        }
    assert.equal(removed.size,8);
    assert.deepEqual(next,old.filter((_,i)=>!removed.has(i)));
    assert.deepEqual(spans(b).map(r=>r.slice(1)),spans(a).filter((_,i)=>!removed.has(i)).map(r=>r.slice(1)));
    assert(b.length<a.length);
    assert.deepEqual(b,compile(text,optimized,['--optimize']));
    console.log(JSON.stringify({optimization:'fresh-local guard elision',originalBytes:a.length,optimizedBytes:b.length,
        originalInstructions:old.length,optimizedInstructions:next.length}));
    const repeated='oluştur |Panel|. Panel: 1. 0 ise tekrarla. Panel in tut.';
    assert.deepEqual(compile(repeated,plain),compile(repeated,optimized,['--optimize']));
    const initializer='oluştur |Panel|: { oluştur |Kutu|. Kutu: 7. } Panel daki Kutu in tut.';
    const init=compile(initializer,plain);
    assert.deepEqual(init,compile(initializer,optimized,['--optimize']));
    const selected='oluştur |Panel|: { oluştur |Kutu|. Kutu: [7,8]. } Panel daki Kutu_1_ tut.';
    const selection=compile(selected,plain),ops=code(selection).map(i=>i[0]);
    assert(ops.includes(0x09));assert(ops.includes(0x12));assert(ops.indexOf(0x09)<ops.lastIndexOf(0x12));
    // No compile-time execution or output publication on the incomplete
    // exact-owner carrier path.
    const unsafe='oluştur |Panel|: { oluştur |Kutu|. Panel: 7. Kutu: 8. }';
    const prior=readFileSync(plain),p=run(unsafe,plain);
    assert.equal(p.status,1,p.stderr);
    assert.deepEqual(readFileSync(plain),prior);
    const long=Array(128).fill('1').join(' + ')+' tut.';
    const chain=code(compile(long,plain));
    assert.equal(chain.filter(i=>i[0]===1).length,128);
    assert.equal(chain.filter(i=>i[0]===0x20).length,127);
    console.log('Compiler lowering, owner guard and optimization structural controls: PASS');
}finally{rmSync(dir,{recursive:true,force:true});}
