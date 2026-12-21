import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,writeFileSync,readFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {createHash} from 'node:crypto';
const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const dir=mkdtempSync(join(tmpdir(),'nopen-sources-'));
const paths=new Map();
function source(name,text){
    const p=join(dir,name);writeFileSync(p,text);paths.set(name,p);return p;
}
function run(...args){
    const p=spawnSync('dotnet',[dll,...args],{encoding:'utf8',timeout:120000});
    assert.ifError(p.error);return p;
}
function ok(...args){const p=run(...args);assert.equal(p.status,0,p.stderr);return p;}
function fail(...args){const p=run(...args);assert.notEqual(p.status,0,p.stdout);return p;}
function sec(bytes,id){
    const at=48+(id-1)*32,start=Number(bytes.readBigUInt64LE(at+8)),length=Number(bytes.readBigUInt64LE(at+16));
    return {count:bytes.readUInt32LE(at+4),data:bytes.subarray(start,start+length)};
}
function inspect(bytes,expected){
    const strings=[];const str=sec(bytes,1).data;
    for(let i=0;i<str.length;){const n=str.readUInt32LE(i);i+=4;strings.push(str.subarray(i,i+n).toString());i+=n;}
    const sources=sec(bytes,8),map=sec(bytes,9),code=sec(bytes,7);
    assert.equal(sources.count,expected.length);assert.equal(map.count,code.count);
    for(let i=0;i<expected.length;i++){
        assert.equal(strings[sources.data.readUInt32LE(8*i)],expected[i]);
        assert.equal(sources.data.readUInt32LE(8*i+4),readFileSync(paths.get(expected[i])).length);
    }
    const markers=[];
    for(let i=0;i<map.count;i++){
        const p=i*32,id=map.data.readUInt32LE(p+4),a=map.data.readUInt32LE(p+8),b=map.data.readUInt32LE(p+12);
        assert.equal(map.data.readUInt32LE(p),i);assert(id<expected.length);
        const file=readFileSync(paths.get(expected[id]));
        assert(a<=b&&b<=file.length);
        function pos(offset){
            const prefix=file.subarray(0,offset).toString().replace(/^\uFEFF/,'');
            const lines=prefix.split(/\r\n|\r|\n/);
            return [lines.length,[...lines.at(-1)].length+1];
        }
        assert.deepEqual([map.data.readUInt32LE(p+16),map.data.readUInt32LE(p+20)],pos(a));
        assert.deepEqual([map.data.readUInt32LE(p+24),map.data.readUInt32LE(p+28)],pos(b));
        markers.push({id,op:code.data[i*16],span:file.subarray(a,b).toString()});
    }
    return markers;
}
try{
    const first=source('quantity.ns','\uFEFFoluştur |F|: Tam Sayı {\r\n  1. Parametrenin + 1 tut.\r\n}\r\n');
    const second=source('service.ns','oluştur |G|: Tam Sayı { ((1. Parametrenin)ın F)_1_ tut. }\n');
    const entry=source('entry.ns','"Miktar" tut. ((7)ın G)_1_ tut.\n');
    const out=join(dir,'module.app'),other=join(dir,'other.app');
    const opts=['--module','inventory','--part',first,'--part',second];
    ok('compile',entry,'-o',out,...opts);const bytes=readFileSync(out);
    ok('compile',entry,'-o',other,...opts);assert.deepEqual(readFileSync(other),bytes);
    const marks=inspect(bytes,['quantity.ns','service.ns','entry.ns']);
    assert(marks.some(m=>m.id===0&&m.op===0x20&&m.span==='+'));
    assert(marks.some(m=>m.id===1&&m.op===0x42));
    assert(marks.some(m=>m.id===2&&m.op===0x33&&m.span==='tut'));
    ok('validate',entry,...opts);
    assert.deepEqual(JSON.parse(ok('diagnostics',entry,...opts).stdout),[]);
    const duplicate=source('duplicate.ns','oluştur |F|.');
    const d=JSON.parse(fail('diagnostics',entry,...opts,'--part',duplicate).stdout);
    assert(d.some(x=>x.code==='E_DUPLICATE'&&x.primarySpan.sourceId==='duplicate.ns'&&
        x.related.some(r=>r.span?.sourceId==='quantity.ns')));
    const bad=source('bad.ns','oluştur |H|: () {\r\n  1 / 0 tut.\r\n}');
    const b=JSON.parse(fail('diagnostics',entry,...opts,'--part',bad).stdout);
    assert.equal(b[0].code,'E_DIV_ZERO');assert.equal(b[0].primarySpan.sourceId,'bad.ns');
    assert.deepEqual(b[0].primarySpan.start,[24,2,5]);
    const statement=source('statement.ns','1 tut.');
    assert.match(fail('compile',entry,'-o',out,...opts,'--part',statement).stderr,/E_USAGE:/);
    assert.deepEqual(readFileSync(out),bytes);
    assert.match(fail('compile',entry,'-o',out,...opts,'--part',first).stderr,/E_USAGE:/);
    const malformed=source('unfinished.ns','oluştur |H|: () {');
    const diagnostic=JSON.parse(fail('diagnostics',entry,...opts,'--part',malformed).stdout);
    assert.equal(diagnostic[0].stage,'parser');assert.equal(diagnostic[0].primarySpan.sourceId,'unfinished.ns');
    console.log(JSON.stringify({sources:3,bytes:bytes.length,sha256:createHash('sha256').update(bytes).digest('hex')}));
    console.log('Same-module declaration parts and original SOURCE/MAP: PASS');
}finally{rmSync(dir,{recursive:true,force:true});}
