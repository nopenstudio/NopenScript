import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,writeFileSync,readFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {createHash} from 'node:crypto';
const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const dir=mkdtempSync(join(tmpdir(),'nopen-child-place-'));
const entry=join(dir,'entry.ns'),out=join(dir,'entry.app'),other=join(dir,'repeat.app');
function run(source,target=out){
    writeFileSync(entry,source);
    const p=spawnSync('dotnet',[dll,'compile',entry,'--module','childtest','-o',target],
        {encoding:'utf8',timeout:120000,maxBuffer:16*1024*1024});
    assert.ifError(p.error);return p;
}
function compile(source,target=out){
    const p=run(source,target);assert.equal(p.status,0,p.stderr);assert.equal(p.stderr,'');
    return readFileSync(target);
}
function section(bytes,id,stride){
    const p=48+(id-1)*32;
    assert.equal(bytes.readUInt32LE(p),id);
    const count=bytes.readUInt32LE(p+4),start=Number(bytes.readBigUInt64LE(p+8)),length=Number(bytes.readBigUInt64LE(p+16));
    assert.equal(bytes.readUInt32LE(p+24),stride);
    assert(start+length<=bytes.length);
    if(stride)assert.equal(length,count*stride);
    return {count,data:bytes.subarray(start,start+length)};
}
function inspect(source){
    const bytes=compile(source);assert.deepEqual(compile(source,other),bytes);
    assert.equal(bytes.toString('ascii',0,4),'NAPP');
    const rows=(id,stride)=>{
        const {count,data}=section(bytes,id,stride);
        return Array.from({length:count},(_,i)=>Array.from({length:stride/4},(_,j)=>data.readUInt32LE(i*stride+j*4)));
    };
    const funcs=rows(6,40),code=rows(7,16),maps=rows(9,32),strings=[];
    const str=section(bytes,1,0);
    for(let i=0;i<str.data.length;){
        const n=str.data.readUInt32LE(i);i+=4;
        strings.push(str.data.subarray(i,i+n).toString('utf8'));i+=n;
    }
    assert.equal(strings.length,str.count);
    assert.equal(code.length,maps.length);
    assert.equal(section(bytes,12,12).count,0);
    assert.equal(section(bytes,13,16).count,0);
    for(const [id,f] of funcs.entries()){
        if(id===0)continue;
        assert.equal(f[6],2,'only synchronous executing blocks in positive fixtures');
        assert(f[7]<id);
        const parent=funcs[f[7]],pc=f[8];
        assert(pc>=parent[2]&&pc<parent[2]+parent[3]);
        assert.deepEqual(code[pc],[0x1a,id,0,0]);
        assert.equal(f[4],0,'no synthetic local owner alias');
    }
    const body=id=>code.slice(funcs[id][2],funcs[id][2]+funcs[id][3]);
    const span=(id,i)=>{
        const pc=funcs[id][2]+i;
        assert.equal(maps[pc][0],pc);assert.equal(maps[pc][1],0);
        return Buffer.from(source).subarray(maps[pc][2],maps[pc][3]).toString('utf8');
    };
    console.log(JSON.stringify({bytes:bytes.length,sha256:createHash('sha256').update(bytes).digest('hex'),functions:funcs.length}));
    return {funcs,code,body,span,strings};
}
function write(data,id,depth,children){
    const body=data.body(id),expected=[4,6];
    for(let i=0;i<children.length;i++){
        expected.push(9);if(i+1<children.length)expected.push(6);
    }
    expected.push(1,8,0x34);
    assert.deepEqual(body.map(i=>i[0]),expected);
    assert.equal(body[0][2],depth,'root owner comes from captured lexical environment');
    assert.deepEqual(body.filter(i=>i[0]===9).map(i=>data.strings[i[1]]),children);
    assert.equal(data.span(id,body.length-2),':');
}
function reject(source,pattern){
    const previous=readFileSync(out),p=run(source);
    assert.equal(p.status,1,p.stderr);assert.match(p.stderr,pattern);
    assert.deepEqual(readFileSync(out),previous);
}
try{
    const direct=inspect('oluştur |Ekran|: { oluştur |Panel|. Panel: 1. 1 ise { Panel: 2. } } Ekran daki Panel in tut.');
    assert.equal(direct.funcs.length,2);write(direct,1,2,['panel']);
    assert.equal(direct.span(1,2),'Panel');
    const implicit=inspect('oluştur |Ekran|: { Panel: 1. 1 ise { Panel: 2. } } Ekran daki Panel in tut.');
    assert.equal(implicit.funcs.length,2);write(implicit,1,2,['panel']);
    assert.equal(implicit.code.filter(i=>i[0]===0x0a&&implicit.strings[i[1]]==='panel').length,1);
    const nested=inspect('oluştur |Ekran|: { oluştur |Kutu|: { oluştur |Panel|. Panel: 1. 1 ise { 1 ise { Panel: 2. } } } } Ekran daki Kutu daki Panel in tut.');
    assert.equal(nested.funcs.length,3);write(nested,2,4,['kutu','panel']);
    const alias=inspect('oluştur |Ekran|: { oluştur |Panel|. oluştur |Kutu|. Panel: 1. Kutu: 7. 1 ise { Panel: Kutu. } } Ekran daki Panel in tut.');
    assert.equal(alias.funcs.length,2);
    const a=alias.body(1);
    assert.deepEqual(a.map(i=>i[0]),[4,6,9,4,6,9,6,8,0x34]);
    assert.equal(a[0][2],2);assert.equal(a[3][2],2);
    assert.deepEqual(a.filter(i=>i[0]===9).map(i=>alias.strings[i[1]]),['panel','kutu']);
    assert.equal(alias.span(1,2),'Panel');assert.equal(alias.span(1,5),'Kutu');
    assert.equal(alias.span(1,7),':');
    reject('oluştur |Ekran|: { oluştur |Panel|. Panel: 1. 1 ise { Ekran: 7. Panel: 2. } }',
        /emit E_EMIT_UNSUPPORTED: Initializer may change its live owner/);
    reject('oluştur |F|: () { 1 tut. } oluştur |Ekran|: { oluştur |Panel|. 1 ise { F. Panel: 2. } }',
        /emit E_EMIT_UNSUPPORTED: Initializer may change its live owner/);
    reject('oluştur |Ekran|: { oluştur |Panel|. Panel: 1. 1 ise { oluştur |F|: () { Panel: 2. } } }',
        /emit E_EMIT_UNSUPPORTED: Captured object owner requires an exact lexical owner carrier/);
    console.log('Stable initializer EXEC_BLOCK child places, alias order and capture rejection: PASS');
}finally{rmSync(dir,{recursive:true,force:true});}
