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
    const file=(name,text)=>{const p=join(dir,name+'.ns');writeFileSync(p,text);return p};
    const lib=(name,body,...args)=>{
        const p=join(dir,name+'.nbl');
        ok('compile',file(name,'oluştur |F|: Tam Sayı { '+body+' tut. }'),'-o',p,'--module',name,'--export','F',...args);
        return p;
    };
    const leaf=lib('base','1. Parametrenin + 1');
    const other=lib('other','1. Parametrenin * 3');
    const middle=lib('adapter','((1. Parametrenin)ın G)_1_','--reference',leaf,'--import','G','base','F');
    const entry=file('entry','\ufeffX: ((7)ın G)_1_. X in tut.');
    const part=file('part','oluştur |Panel|.\r\n');
    const out=join(dir,'plan.app');
    let first;
    for(const refs of [[other,middle,leaf],[leaf,other,middle],[middle,leaf,other]]){
        const m=JSON.parse(ok('compile',entry,'--part',part,'-o',out,'--measure',
            ...refs.flatMap(p=>['--reference',p]),'--import','G','adapter','F').stdout);
        assert.deepEqual(m.dependencyPlan.map(p=>[p.name,p.dependencies]),[['base',0],['adapter',1],['other',0]]);
        assert.deepEqual(m.sources.map(s=>[s.name,s.byteLength]),[part,entry].map(p=>[p.split('/').pop(),readFileSync(p).length]));
        const bytes=readFileSync(out);
        first??=bytes;assert.deepEqual(bytes,first);
    }
    console.log('Three provider orders, two original sources',first.length,createHash('sha256').update(first).digest('hex'));
} finally {rmSync(dir,{recursive:true,force:true})}
