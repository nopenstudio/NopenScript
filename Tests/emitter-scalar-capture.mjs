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
    const direct=inspect('oluştur |F|: Tam Sayı { 1. Parametrenin tut. } (7)ın F.');
    assert.equal(direct.funcs[1][4],0);
    assert.deepEqual(direct.body(1).map(x=>x[0]),[0x0e,0x33,0x34]);
    const once=inspect('oluştur |F|: Tam Sayı { ({ 1. Parametrenin tut. })_1_ tut. } (7)ın F.');
    assert.equal(once.funcs.length,3);assert.equal(once.funcs[1][4],1);
    assert.equal(once.funcs[2][6],2);assert.equal(once.funcs[2][7],1);
    assert.deepEqual(once.body(1).slice(0,4),[[4,0,0,0],[0x0e,1,2,0],[8,0,0,0],[0x1a,2,0,0]]);
    assert.deepEqual(once.body(2),[[4,0,1,0],[6,0,0,0],[0x0c,2,0,0],[0x33,0,0,0],[0x34,0,0,0]]);
    const deep=inspect('oluştur |F|: Tam Sayı { ({ ({ 1. Parametrenin tut. })_1_ tut. })_1_ tut. } (7)ın F.');
    assert.equal(deep.funcs.length,4);
    assert.equal(deep.funcs[1][4],1);
    assert.deepEqual(deep.body(3).slice(0,3),[[4,0,2,0],[6,0,0,0],[0x0c,2,0,0]]);
    assert.equal(deep.code.filter(x=>x[0]===0x0e).length,1);
    const pair=inspect('oluştur |F|: Tam Sayı, Tam Sayı { ({ 2. Parametrenin + 1. Parametrenin tut. })_1_ tut. } (7 ile 8)ın F.');
    assert.equal(pair.funcs[1][4],2);
    assert.deepEqual(pair.body(1).filter(x=>x[0]===0x0e),[[0x0e,1,2,0],[0x0e,2,2,0]]);
    assert.deepEqual(pair.body(2).filter(x=>x[0]===4),[[4,1,1,0],[4,0,1,0]]);
    console.log('Ordinary scalar VALUE lexical block captures: PASS');
}finally{rmSync(dir,{recursive:true,force:true});}
