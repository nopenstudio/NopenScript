import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync, readFileSync, writeFileSync, readdirSync, rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
const dll=process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll';
const dir=mkdtempSync(join(tmpdir(),'nopen-compiler-ir-'));
const source=join(dir,'program.ns'), output=join(dir,'program.app'), other=join(dir,'other.app');
const NONE=0xffffffff;
function run(text,target=output){
    writeFileSync(source,text);
    const p=spawnSync('dotnet',[dll,'compile',source,'-o',target,'--module','demo'],{encoding:'utf8',timeout:60000});
    assert.ifError(p.error);
    return p;
}
function compile(text,target=output){
    const p=run(text,target);
    assert.equal(p.status,0,p.stderr); assert.equal(p.stderr,'');
    return readFileSync(target);
}
function reject(text,pattern){
    const previous=readFileSync(output), p=run(text);
    assert.equal(p.status,1,p.stderr); assert.match(p.stderr,pattern);
    assert.deepEqual(readFileSync(output),previous);
}
function packageInfo(bytes,text){
    assert.equal(bytes.toString('ascii',0,4),'NAPP');
    assert.equal(bytes.readUInt16LE(4),1);assert.equal(bytes.readUInt16LE(6),1);
    assert.equal(bytes.readUInt32LE(8),48);assert.equal(bytes.readUInt32LE(12),13);
    assert.equal(bytes.readBigUInt64LE(16),BigInt(bytes.length));
    assert.equal(bytes.readUInt32LE(24),0);assert.equal(bytes.readBigUInt64LE(32),48n);
    assert.equal(bytes.readBigUInt64LE(40),0n);
    let end=464;
    const sec=[0,16,0,16,24,40,16,8,32,24,8,12,16].map((stride,i)=>{
        const p=48+i*32;
        assert.equal(bytes.readUInt32LE(p),i+1);
        const count=bytes.readUInt32LE(p+4), start=Number(bytes.readBigUInt64LE(p+8)), length=Number(bytes.readBigUInt64LE(p+16));
        assert.equal(bytes.readUInt32LE(p+24),stride);assert.equal(bytes.readUInt32LE(p+28),0);
        assert.equal(start,Math.ceil(end/8)*8);assert(bytes.subarray(end,start).every(b=>b===0));
        if(stride)assert.equal(length,count*stride);
        assert(start+length<=bytes.length);end=start+length;
        return {count,data:bytes.subarray(start,end),stride};
    });
    assert.equal(end,bytes.length);
    const rows=(s)=>Array.from({length:s.count},(_,i)=>Array.from({length:s.stride/4},(_,j)=>s.data.readUInt32LE(i*s.stride+j*4)));
    const strings=[];for(let p=0;p<sec[0].data.length;){const len=sec[0].data.readUInt32LE(p);p+=4;
        const next=sec[0].data.subarray(p,p+len);assert.equal(next.length,len);
        if(strings.length)assert(Buffer.compare(strings.at(-1),next)<0);
        strings.push(next);p+=len;
    }
    assert.equal(strings.length,sec[0].count);
    assert.equal(strings[bytes.readUInt32LE(28)].toString(),'demo');
    const types=rows(sec[1]), params=rows(sec[3]), sig=rows(sec[4]), funcs=rows(sec[5]), code=rows(sec[6]), src=rows(sec[7]), maps=rows(sec[8]);
    assert.equal(src.length,1);assert.equal(src[0][1],Buffer.byteLength(text));
    assert.equal(maps.length,code.length);assert.equal(funcs.filter(f=>f[6]===1).length,1);
    assert.equal(funcs[0][6],1);assert.equal(funcs[0][7],NONE);assert.equal(funcs[0][8],NONE);
    let pc=0;
    for(const [i,f] of funcs.entries()){
        assert(f[0]<strings.length);assert(f[1]<sig.length);assert.equal(f[2],pc);assert(f[3]>0);
        assert(f[4]<=65535);assert(f[5]<=1048576);assert.equal(f[9],0);
        assert.equal(code[pc+f[3]-1][0],0x34);
        if(i>0){
            assert(f[7]<i);
            const parent=funcs[f[7]];
            assert(f[8]>=parent[2]&&f[8]<parent[2]+parent[3]);
            const capture=code[f[8]];
            assert(capture[0]===0x07&&capture[2]===i||capture[0]===0x0a&&capture[3]===i||capture[0]===0x1a&&capture[1]===i);
        }
        for(let j=pc;j<pc+f[3];j++){
            const [op,x,y,z]=code[j];
            assert(op<=255); // flags/reserved zero
            if(op===0x30||op===0x31){assert(x>=pc&&x<pc+f[3]);assert.equal(y,0);assert.equal(z,0);}
            if(op===0x42){assert(x<sig.length);assert.equal(y,0);assert.equal(z,0);}
            if(op===0x07){assert(x<types.length);assert(y===NONE||y<funcs.length);}
            if(op===0x0a){assert(x<strings.length);assert(y<types.length);assert(z===NONE||z<funcs.length);}
            if(op===0x04)assert.equal(z,0);
            if(op===0x01)assert(x<sec[2].count);
            const [mapPc,sourceId,start,end,line,col,endLine,endCol]=maps[j];
            assert.equal(mapPc,j);assert.equal(sourceId,0);assert(start<=end&&end<=src[0][1]);
            assert(line>=1&&col>=1&&endLine>=line&&endCol>=1);
        }
        pc+=f[3];
    }
    assert.equal(pc,code.length);
    for(const p of params){assert(p[0]<types.length);assert(p[1]<=1023);assert(p[2]<=2);assert.equal(p[3],0);}
    for(const s of sig){assert(s[0]+s[1]<=params.length);assert(s[2]===NONE||s[2]<params.length);assert(s[3]===NONE||s[3]<params.length);assert.equal(types[s[4]][0],8);assert(s[5]<=2);}
    return {types,params,sig,funcs,code,maps,strings:strings.map(s=>s.toString())};
}
function check(text){
    const bytes=compile(text);
    assert.deepEqual(bytes,compile(text,other));
    return packageInfo(bytes,text);
}
const ops=(data,f=0)=>data.code.slice(data.funcs[f][2],data.funcs[f][2]+data.funcs[f][3]).map(x=>x[0]);
try{
    const alias=check('X: 7. Y: X. X: 9. Y in tut.');
    assert.equal(alias.funcs[0][4],2);
    assert.deepEqual(ops(alias),[4,1,8,4,4,6,8,4,1,8,4,6,0x0c,0x33,0x34]);
    const cond=check('1 ise { 7 tut. } 0 ise 8 tut. 9 tut.');
    assert.equal(cond.funcs.length,2);assert.equal(cond.funcs[1][6],2);
    assert(ops(cond).includes(0x31));assert(ops(cond).includes(0x1a));
    assert.deepEqual(ops(cond,1),[1,0x33,0x34]);
    const block=check('X: 3. ({ X: 4. X in tut. })_1_ tut. X in tut.');
    assert.equal(block.funcs.length,2);
    const writes=block.code.slice(block.funcs[1][2],block.funcs[1][2]+block.funcs[1][3]).filter(x=>x[0]===4);
    assert(writes.length>=2);assert(writes.every(x=>x[2]===1));
    const loop=check('oluştur |Panel|. Panel: 1. 0 ise tekrarla. Panel in tut.');
    assert(ops(loop).includes(0x1b));assert(ops(loop).includes(0x07));assert(ops(loop).includes(0x32));
    const call=check('oluştur |F|: Tam Sayı { 1. Parametrenin tut. } (7)ın F.');
    assert.equal(call.funcs.length,2);assert.equal(call.funcs[1][6],0);
    assert.deepEqual(ops(call,1),[0x0e,0x33,0x34]);
    const root=ops(call);
    assert(root.lastIndexOf(6)<root.lastIndexOf(1));assert(root.lastIndexOf(1)<root.lastIndexOf(0x17));
    assert(root.lastIndexOf(0x17)<root.lastIndexOf(0x42));
    const nested=check('oluştur |F|: () { X in tut. } X: 7. F.');
    assert(nested.code.slice(nested.funcs[1][2]).some(x=>x[0]===4&&x[2]===1));
    const object=check('oluştur |Ekran|: { oluştur |Panel|. Panel: 7. } Ekran daki Panel in tut.');
    assert(ops(object).includes(0x18));assert(ops(object).includes(0x19));
    assert(ops(object).includes(0x0a));assert(ops(object).includes(0x09));
    assert(object.strings.includes('panel'));
    reject('1 / 0 tut.',/binder E_DIV_ZERO:/);
    reject('oluştur |F|: () {} F = F tut.',/binder E_TYPE:/);
    reject('bu: [].',/binder E_CONTEXT:/);
    reject('7_1_ tut.',/binder E_TYPE:/);
    assert(!readdirSync(dir).some(n=>n.endsWith('.tmp')));
    console.log('Compiler lexical IR / functions / CFG / wire structure: PASS');
}finally{rmSync(dir,{recursive:true,force:true});}
