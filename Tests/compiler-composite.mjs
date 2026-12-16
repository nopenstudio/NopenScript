import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,readFileSync,writeFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const dir=mkdtempSync(join(tmpdir(),'nopen-scalar-capture-'));
const input=join(dir,'capture.ns'),out=join(dir,'capture.app'),other=join(dir,'other.app');
function compile(text,target=out){
    writeFileSync(input,text);
    const p=spawnSync('dotnet',[dll,'compile',input,'-o',target,'--module','capture'],{encoding:'utf8',timeout:120000});
    assert.ifError(p.error);assert.equal(p.status,0,p.stderr);
    return readFileSync(target);
}
function rows(bytes,id,stride){
    const p=48+(id-1)*32,start=Number(bytes.readBigUInt64LE(p+8)),count=bytes.readUInt32LE(p+4);
    return Array.from({length:count},(_,i)=>Array.from({length:stride/4},(_,j)=>bytes.readUInt32LE(start+i*stride+j*4)));
}
function inspect(text){
    const a=compile(text);assert.deepEqual(compile(text,other),a);
    const funcs=rows(a,6,40),code=rows(a,7,16),maps=rows(a,9,32);
    const body=i=>code.slice(funcs[i][2],funcs[i][2]+funcs[i][3]);
    return {funcs,code,maps,body};
}
try{
    const nested=inspect('oluştur |F|: Liste { ({ ({ 1. Parametrenin tut. })_1_ tut. })_1_ tut. } (7 ile 8)ın F.');
    assert.equal(nested.funcs[1][4],1);
    assert.deepEqual(nested.body(1).slice(0,3).map(i=>i[0]),[4,14,8]);
    assert.deepEqual(nested.body(3).slice(0,3),[[4,0,2,0],[6,0,0,0],[12,2,0,0]]);
    assert.equal(nested.code.filter(i=>i[0]===0x10).length,1);
    const chain=inspect('1 ise 0 ise 1 ise 3 tut. 9 tut.');
    assert.deepEqual(chain.code.map(i=>i[0]),[1,49,1,49,1,49,1,51,1,51,52]);
    assert.deepEqual(chain.code.filter(i=>i[0]===49).map(i=>i[1]),[8,8,8]);
    const room=inspect('oluştur |Panel|: { oluştur |Kutu|. Kutu: [7,8]. } 1 ise { Panel daki Kutu_1_ tut. }');
    assert(room.body(1).some(i=>i[0]===9));
    assert(room.body(1).some(i=>i[0]===18));
    console.log('List snapshot, nested lexical functions, object projection and shared branch continuation PASS');
}finally{rmSync(dir,{recursive:true,force:true})}
