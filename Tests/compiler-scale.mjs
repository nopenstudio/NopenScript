import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync, mkdirSync, readFileSync, writeFileSync, rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {createHash} from 'node:crypto';
import {performance} from 'node:perf_hooks';

const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const root=mkdtempSync(join(tmpdir(),'nopen-compiler-scale-'));
const names=['quantity','reserve','shipment','packaging','audit','warehouse','dispatch','reconcile','report'];
const example=resolve('Examples/NS-COMPILER-FULL-001');
const sha=bytes=>createHash('sha256').update(bytes).digest('hex');
function compile(file,out,module,options){
    const start=performance.now();
    const p=spawnSync('dotnet',[dll,'compile',file,'-o',out,'--module',module,...options],{
        encoding:'utf8',timeout:120000,maxBuffer:16*1024*1024
    });
    assert.ifError(p.error);
    assert.equal(p.status,0,JSON.stringify({file,module,exit:p.status,stderr:p.stderr,stdout:p.stdout}));
    assert.equal(p.stderr,'');
    const bytes=readFileSync(out);
    assert.equal(bytes.toString('ascii',0,4),out.endsWith('.nbl')?'NNBL':'NAPP');
    assert.equal(bytes.readBigUInt64LE(16),BigInt(bytes.length));
    return {bytes,ms:performance.now()-start};
}
function chain(inputs,modules,dir){
    mkdirSync(dir,{recursive:true});
    const files=[],products=[];
    for(let i=0;i<inputs.length;i++){
        const out=join(dir,modules[i]+'.nbl');
        const args=['--export','F'];
        for(const file of files)args.push('--reference',file);
        if(i>0)args.push('--import','G',modules[i-1],'F');
        const product=compile(inputs[i],out,modules[i],args);
        files.push(out);
        products.push({...product,module:modules[i]});
    }
    return {files,products};
}
function report(products,label){
    const hashes=products.map(p=>({module:p.module,bytes:p.bytes.length,sha256:sha(p.bytes),ms:Math.round(p.ms)}));
    console.log(JSON.stringify({label,modules:products.length,totalBytes:hashes.reduce((a,p)=>a+p.bytes,0),
        elapsedMs:hashes.reduce((a,p)=>a+p.ms,0),products:hashes}));
}
function equivalent(a,b){
    assert.equal(a.length,b.length);
    for(let i=0;i<a.length;i++){
        assert.equal(a[i].module,b[i].module);
        assert.deepEqual(b[i].bytes,a[i].bytes,'non-deterministic package: '+a[i].module);
    }
}
function medium(dir){
    const c=chain(names.map(name=>join(example,name+'.ns')),names,dir);
    const args=c.files.flatMap(file=>['--reference',file]);
    args.push('--import','G','report','F');
    const result=compile(join(example,'application.ns'),join(dir,'application.app'),'inventory',args);
    return [...c.products,{...result,module:'inventory'}];
}
// Each district contains a distinct inventory workflow, with differing
// quantities and reservation adjustments, not a repetition of 108 empty files.
function generatedSources(dir){
    mkdirSync(dir,{recursive:true});
    const districts=[];
    const prefix='oluştur |F|: Tam Sayı { ';
    for(let d=0;d<12;d++){
        const suffix=String.fromCharCode(97+d);
        const prior='X: ((1. Parametrenin)ın G)_1_. ';
        const bodies=[
            '1. Parametrenin + '+(12+d)+' tut.',
            prior+'X - '+(2+d%3)+' tut.',
            prior+'X * '+(2+d%4)+' tut.',
            prior+'X / '+(2+d%3)+' tut.',
            prior+'Y: X. X: '+d+'. Y in tut.',
            'oluştur |Depo|: { oluştur |Stok|. Stok: '+(3+d)+'. } '+prior+'X + Depo daki Stok in tut.',
            prior+'1 ise { X: X + '+(1+d)+'. } X in tut.',
            prior+'[X in, '+(5+d)+']_1_ tut.',
            prior+'(X in ile '+d+')_1_ tut.'
        ];
        const modules=names.map(n=>'bolge'+suffix+n);
        const inputs=modules.map((n,i)=>{
            const file=join(dir,n+'.ns');
            writeFileSync(file,prefix+bodies[i]+' }\n','utf8');
            return file;
        });
        districts.push({inputs,modules});
    }
    const imports=districts.map((d,i)=>({local:'Rapor'+String.fromCharCode(65+i),provider:d.modules.at(-1)}));
    const app=join(dir,'consolidated.ns');
    writeFileSync(app,'"Bölge toplamları" tut. ['+imports.map((x,i)=>'(( '+(20+i)+' )ın '+x.local+')_1_').join(', ')+'] tut.\n','utf8');
    return {districts,imports,app};
}
function scale(input,dir){
    mkdirSync(dir,{recursive:true});
    const all=[],refs=[];
    for(const d of input.districts){
        const c=chain(d.inputs,d.modules,join(dir,d.modules[0]));
        refs.push(...c.files);
        all.push(...c.products);
    }
    assert.equal(all.length,108);
    const args=refs.flatMap(file=>['--reference',file]);
    for(const i of input.imports)args.push('--import',i.local,i.provider,'F');
    const app=compile(input.app,join(dir,'consolidated.app'),'consolidated',args);
    return [...all,{...app,module:'consolidated'}];
}
try{
    const m1=medium(join(root,'medium-a')),m2=medium(join(root,'medium-b'));
    equivalent(m1,m2);
    report(m1,'checked-in inventory build 1');report(m2,'checked-in inventory build 2');
    const input=generatedSources(join(root,'sources'));
    const a=scale(input,join(root,'scale-a')),b=scale(input,join(root,'scale-b'));
    equivalent(a,b);
    report(a,'108 source module build 1');report(b,'108 source module build 2');
    console.log('Compiler-only independent output-directory byte determinism: PASS');
}finally{
    rmSync(root,{recursive:true,force:true});
}
