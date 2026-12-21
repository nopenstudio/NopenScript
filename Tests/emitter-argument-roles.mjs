import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,readFileSync,writeFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {createHash} from 'node:crypto';
const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const dir=mkdtempSync(join(tmpdir(),'nopen-argument-roles-'));
const entry=join(dir,'roles.ns'),out=join(dir,'roles.app'),native=join(dir,'roles.npm2');
const u32=n=>{const b=Buffer.alloc(4);b.writeUInt32LE(n);return b;};
const utf8=s=>Buffer.from(s,'utf8');
function writeNative(){
    // Two sorted ordinary native symbols, both explicitly REF Command.
    // cfg accepts Configure, move accepts Transfer; no executable is loaded.
    const chunks=[u32(0x324d504e),u32(0),u32(5),u32(2),utf8('roles')];
    for(const [name,required] of [['cfg',8],['move',4]]){
        chunks.push(u32(name.length),utf8(name),u32(1),u32(0),u32(8),
            u32(6),u32(required),u32(1),u32(0));
    }
    const bytes=Buffer.concat(chunks);bytes.writeUInt32LE(bytes.length,4);
    writeFileSync(native,bytes);
}
const base=['--module','roles','--native-manifest',native,
    '--native-import','C','roles','cfg','--native-import','T','roles','move'];
function run(source,outFile=out){
    writeFileSync(entry,source);
    const p=spawnSync('dotnet',[dll,'compile',entry,...base,'-o',outFile],
        {encoding:'utf8',timeout:120000,maxBuffer:16*1024*1024});
    assert.ifError(p.error);return p;
}
function compile(source){
    const a=run(source);assert.equal(a.status,0,a.stderr);assert.equal(a.stderr,'');
    const first=readFileSync(out),other=join(dir,'repeat.app');
    const b=run(source,other);assert.equal(b.status,0,b.stderr);assert.deepEqual(readFileSync(other),first);
    return first;
}
function rows(bytes,id,stride){
    const head=48+(id-1)*32,start=Number(bytes.readBigUInt64LE(head+8)),count=bytes.readUInt32LE(head+4);
    return Array.from({length:count},(_,i)=>
        Array.from({length:stride/4},(_,j)=>bytes.readUInt32LE(start+i*stride+j*4)));
}
try{
    writeNative();
    const value='oluştur |H|: Tam Sayı { 1. Parametreyi tut. } (7)u H.';
    const vb=compile(value),vcode=rows(vb,7,16);
    assert(vcode.some(i=>i[0]===0x0e&&i[1]===1&&i[2]===8),
        'VALUE Configure is a PARAM snapshot with role 8');
    assert(vcode.some(i=>i[0]===0x17&&i[1]===8),
        'configured VALUE argument carries role 8');
    const command='oluştur |G|: () { 1 tut. } G ye T. G yi C.';
    const bytes=compile(command),code=rows(bytes,7,16),parameters=rows(bytes,4,16);
    const types=rows(bytes,2,16);
    for(const p of parameters)assert(p[0]<types.length,'PARAM type index must reference TYPE');
    assert(parameters.some(p=>types[p[0]][0]===6&&p[1]===4&&p[2]===1));
    assert(parameters.some(p=>types[p[0]][0]===6&&p[1]===8&&p[2]===1));
    assert(code.some(i=>i[0]===0x17&&i[1]===4));
    assert(code.some(i=>i[0]===0x17&&i[1]===8));
    assert.equal(code.filter(i=>i[0]===0x41).length,2);
    const prior=readFileSync(out);
    for(const invalid of [
        'oluştur |G|: () { 1 tut. } G in T.',
        'oluştur |G|: () { 1 tut. } G in C.'
    ]){
        const result=run(invalid);
        assert.notEqual(result.status,0,'READ snapshot must not fill REF slot');
        assert.match(result.stderr,/E_TYPE|E_ARITY|E_EMIT_UNSUPPORTED/);
        assert.deepEqual(readFileSync(out),prior);
    }
    console.log(JSON.stringify({byteLength:bytes.length,
        sha256:createHash('sha256').update(bytes).digest('hex')}));
    console.log('REF original-identity, VALUE Configure role and READ rejection: PASS');
}finally{rmSync(dir,{recursive:true,force:true});}
