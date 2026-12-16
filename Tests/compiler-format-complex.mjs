import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,readFileSync,writeFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {createHash} from 'node:crypto';
const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const dir=mkdtempSync(join(tmpdir(),'nopen-project-'));
const run=(...args)=>{
    const p=spawnSync('dotnet',[dll,...args],{encoding:'utf8',timeout:120000,maxBuffer:16*1024*1024});
    assert.ifError(p.error);return p;
};
function ok(...args){const p=run(...args);assert.equal(p.status,0,p.stderr);assert.equal(p.stderr,'');return p;}
try {
    const entry=join(dir,'program.ns'), out=join(dir,'program.app');
    for (const text of [
        'X: [1,2]. Xın tut. X_1_ tut.',
        'oluştur |F|: Tam Sayı { X: 1. Parametrenin. Xın tut. } (7)ın F.',
        'oluştur |Panel|: { oluştur |Kutu|. Kutu: [7,8]. } X: 2. Xın tut. Panel daki Kutu_1_ tut.'
    ]) {
        const before='\ufeff'+text+'\r\n"Xın" tut.\r\n';
        writeFileSync(entry,before);
        const after=ok('format',entry).stdout;
        assert.equal(after,before.replace('Xın tut.', 'X ın tut.'));
        const sections=[];
        for(const input of [before,after]){
            writeFileSync(entry,input);
            ok('compile',entry,'-o',out);
            const b=readFileSync(out), p=48+6*32;
            const start=Number(b.readBigUInt64LE(p+8));
            sections.push(b.subarray(start,start+Number(b.readBigUInt64LE(p+16))));
        }
        assert.deepEqual(sections[0],sections[1]);
        assert.equal(ok('format',entry).stdout,after);
        console.log('Idempotent CODE',createHash('sha256').update(sections[0]).digest('hex'));
    }
    const part=join(dir,'helper.ns'), helper='\ufeffoluştur |F|: Tam Sayı { T: 1. Parametrenin. Tın tut. }\r\n';
    const input='\ufeffX: ((7)ın F)_1_. Xın tut.\r\n';
    writeFileSync(part,helper);writeFileSync(entry,input);
    assert.equal(ok('format',entry,'--part',part).stdout,input.replace('Xın','X ın'));
    assert.equal(readFileSync(part,'utf8'),helper);
    assert.equal(readFileSync(entry,'utf8'),input);
} finally {rmSync(dir,{recursive:true,force:true})}
