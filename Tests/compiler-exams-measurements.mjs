import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,mkdirSync,readFileSync,writeFileSync,rmSync} from 'node:fs';
import {tmpdir,cpus,totalmem,platform,arch,release} from 'node:os';
import {join,resolve} from 'node:path';
import {performance} from 'node:perf_hooks';
import {createHash} from 'node:crypto';
const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const root=mkdtempSync(join(tmpdir(),'nopen-exams-'));
const examples=resolve('Examples/NS-COMPILER-FULL-001/exams');
const hash=bytes=>createHash('sha256').update(bytes).digest('hex');
function compile(entry,out,module,options=[]){
    const start=performance.now();
    const p=spawnSync('dotnet',[dll,'compile',entry,'-o',out,'--module',module,...options],
        {encoding:'utf8',timeout:120000,maxBuffer:16*1024*1024});
    const elapsed=performance.now()-start;
    assert.ifError(p.error);
    assert.equal(p.status,0,p.stderr);
    assert.equal(p.stderr,'');
    const bytes=readFileSync(out);
    assert.equal(bytes.toString('ascii',0,4),'NAPP');
    assert.equal(bytes.readBigUInt64LE(16),BigInt(bytes.length));
    return {bytes,elapsed,stdout:p.stdout};
}
function report(product){
    const m=JSON.parse(product.stdout);
    assert.equal(m.outputBytes,product.bytes.length);
    assert(m.sourceCount>=1&&m.sourceBytes>0&&m.tokens>0);
    assert(m.totalMilliseconds>=0&&m.allocatedBytes>=0);
    assert(m.peakWorkingSetBytes===null||m.peakWorkingSetBytes>0);
    assert(m.workUnits>=0&&m.workUnits<=m.workLimit);
    assert(m.functions>=1&&m.instructions>=1&&m.maxStack>=0);
    assert.deepEqual(m.stages.map(x=>x.name),['input-and-link','source-assembly','integrated-binder','lower-and-relocate','emit','publish']);
    for(const s of m.stages)assert(s.milliseconds>=0&&s.allocatedBytes>=0);
    return {...m,processMilliseconds:product.elapsed,sha256:hash(product.bytes)};
}
try{
    console.log(JSON.stringify({environment:{platform:platform(),arch:arch(),release:release(),
        cpu:cpus()[0]?.model??null,logicalCpus:cpus().length,ramBytes:totalmem(),node:process.version},
        methodology:'fresh dotnet process per compile; no cold filesystem cache guarantee; no Runtime'}));
    const a=join(root,'a'),b=join(root,'b');mkdirSync(a);mkdirSync(b);
    for(const [module,part] of [['guess','guess-rules'],['snake','snake-rules'],['bot','bot-routes']]){
        const entry=join(examples,module+'-entry.ns'),args=['--part',join(examples,part+'.ns')];
        const first=compile(entry,join(a,module+'.app'),module,args);
        const second=compile(entry,join(b,module+'.app'),module,[...args,'--measure']);
        assert.deepEqual(second.bytes,first.bytes);
        const m=report(second);assert.equal(m.sourceCount,2);
        console.log(JSON.stringify({kind:'compile-only exam slice',module,...m}));
    }
    const file=join(root,'optimize.ns');
    writeFileSync(file,'oluştur |Panel|. oluştur |Kutu|. Panel: 3. Kutu: 5. Panel in + Kutu in tut.');
    const baseline=compile(file,join(a,'baseline.app'),'measure');
    const measured=compile(file,join(b,'baseline.app'),'measure',['--measure']);
    assert.deepEqual(baseline.bytes,measured.bytes);
    const raw={plain:[],optimized:[]};let optimizedBytes;
    // Interleave independent cold-process launches; preserve exact artifacts.
    for(let i=0;i<3;i++){
        for(const optimized of [i%2===1,i%2===0]){
            const name=optimized?'optimized':'plain';
            const result=compile(file,join(root,name+'.app'),'measure',
                optimized?['--optimize','--measure']:['--measure']);
            const m=report(result);assert.equal(m.optimized,optimized);
            if(optimized){
                if(optimizedBytes)assert.deepEqual(result.bytes,optimizedBytes);
                else optimizedBytes=result.bytes;
            }else assert.deepEqual(result.bytes,baseline.bytes);
            raw[name].push(m);
        }
    }
    assert(optimizedBytes.length<baseline.bytes.length);
    console.log(JSON.stringify({kind:'matched compiler measurements',repeats:3,raw}));
    console.log('Compile-only application slices and measured deterministic outputs: PASS');
}finally{rmSync(root,{recursive:true,force:true});}
