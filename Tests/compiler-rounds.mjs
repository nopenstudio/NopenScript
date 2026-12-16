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
    const root=resolve('Examples/NS-COMPILER-FULL-001/exams');
    for (const name of ['guess','snake','bot']){
        const entry=join(root,name+'-round.ns'), part=join(root,name+(name==='bot'?'-routes':'-rules')+'.ns');
        const out=join(dir,name+'.app');
        let first;
        for(const mode of [[],['--measure']]){
            const p=ok('compile',entry,'--part',part,'--module',name,'-o',out,...mode);
            const bytes=readFileSync(out);
            first??=bytes;assert.deepEqual(bytes,first);
            const offset=Number(bytes.readBigUInt64LE(48+6*32+8));
            const count=bytes.readUInt32LE(48+6*32+4);
            const ops=Array.from({length:count},(_,i)=>bytes[offset+i*16]);
            assert.equal(ops.filter(x=>x===0x42).length,3);
            assert(ops.includes(0x12)&&ops.includes(0x31)&&ops.includes(0x33));
            if(name==='snake')assert(ops.filter(x=>x===9).length>=2);
            if(mode.length){
                const m=JSON.parse(p.stdout);
                assert.equal(m.sourceCount,2);assert.equal(m.instructions,count);
                console.log(JSON.stringify({name,sha256:createHash('sha256').update(bytes).digest('hex'),...m}));
            }
        }
    }
}finally{rmSync(dir,{recursive:true,force:true})}
