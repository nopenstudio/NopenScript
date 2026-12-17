import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,readFileSync,writeFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const dir=mkdtempSync(join(tmpdir(),'nopen-format-roles-'));
const entry=join(dir,'entry.ns'),out=join(dir,'entry.app');
function run(...args){
    const p=spawnSync('dotnet',[dll,...args],{encoding:'utf8',timeout:120000});
    assert.ifError(p.error);return p;
}
function ok(...args){const p=run(...args);assert.equal(p.status,0,p.stderr);assert.equal(p.stderr,'');return p.stdout;}
function code(){
    ok('compile',entry,'-o',out);
    const bytes=readFileSync(out),p=48+6*32,start=Number(bytes.readBigUInt64LE(p+8));
    return bytes.subarray(start,start+Number(bytes.readBigUInt64LE(p+16)));
}
try{
    for(const [text,expected] of [
        ['oluştur |F|: Tam Sayı { 1. Parametrenin tut. } (7)ın F.','oluştur |F|: Tam Sayı { 1. Parametre nin tut. } (7)ın F.'],
        ['oluştur |F|: Tam Sayı { 1. nin Parametre tut. } (7)ın F.','oluştur |F|: Tam Sayı { 1. Parametre nin tut. } (7)ın F.'],
        ['X: [1,2]. X_1_ın tut.','X: [1,2]. X_1_ ın tut.']
    ]){
        const source='\ufeff'+text+'\r\n"Parametrenin" tut.\r\n';
        const wanted='\ufeff'+expected+'\r\n"Parametrenin" tut.\r\n';
        writeFileSync(entry,source);
        const before=code();assert.equal(ok('format',entry),source);
        assert.equal(ok('format',entry,'--canonical-roles'),wanted);
        assert.equal(readFileSync(entry,'utf8'),source);
        writeFileSync(entry,wanted);
        assert.deepEqual(code(),before);assert.equal(ok('format',entry,'--canonical-roles'),wanted);
    }
    const rejected=run('compile',entry,'-o',out,'--canonical-roles');
    assert.notEqual(rejected.status,0);assert.match(rejected.stderr,/E_USAGE:/);
    console.log('Explicit canonical parameter and selector formatting: PASS');
}finally{rmSync(dir,{recursive:true,force:true});}
