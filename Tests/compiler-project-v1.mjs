import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,writeFileSync,readFileSync,rmSync,readdirSync,existsSync,copyFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {createHash} from 'node:crypto';

const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const dir=mkdtempSync(join(tmpdir(),'nopen-v1-'));
const fixture=resolve('Tests/Golden/fixtures/demo.npm2');
const file=(name,text)=>{const path=join(dir,name);writeFileSync(path,text);return path;};
const xml=(name,body,attrs='')=>file(name+'.xml','<nopen-project version="1" language="6.0" name="inventory" '+attrs+'>'+body+'</nopen-project>');
const hash=bytes=>createHash('sha256').update(bytes).digest('hex');
function run(...args){
    const p=spawnSync('dotnet',[dll,...args],{cwd:dir,encoding:'utf8',timeout:120000,maxBuffer:16*1024*1024});
    assert.ifError(p.error);return p;
}
function ok(...args){const p=run(...args);assert.equal(p.status,0,p.stderr);assert.equal(p.stderr,'');return p;}
function no(pattern,...args){const p=run(...args);assert.notEqual(p.status,0,p.stdout);assert.match(p.stderr,pattern);return p;}
const json=(...args)=>JSON.parse(ok(...args).stdout);
const aliasArgs=['--alias','artı','+','--alias','sakla','tut'];
const math='<target name="arithmetic" module="mathlib" entry="math.ns" output="out/math.nbl"><export name="F"/></target>';
const service='<target name="service" module="servicelib" entry="service.ns" output="out/service.nbl"><export name="G"/><library name="mathlib" product="arithmetic"/><import local="F" provider="mathlib" symbol="F"/></target>';
const app=(name)=>'<target name="'+name+'" module="inventory" entry="'+name+'.ns" output="out/'+name+'.app"><part path="definitions.ns"/><library name="servicelib" product="service"/><import local="G" provider="servicelib" symbol="G"/></target>';
const names=['arithmetic','service','audit','report'];
const paths=['math.nbl','service.nbl','audit.app','report.app'].map(n=>join(dir,'out',n));
try{
    file('aliases.nt','\uFEFF<?xml version="1.0" encoding="UTF-8"?><nopen-nt version="1"><alias name="artı" terminal="+"/><alias name="sakla" terminal="tut"/></nopen-nt>');
    const mathSource=file('math.ns','oluştur |F|: Tam Sayı { 1. Parametrenin artı 1 sakla. }');
    const serviceSource=file('service.ns','oluştur |G|: Tam Sayı { ((1. Parametrenin)ın F)_1_ tut. }');
    const part=file('definitions.ns','oluştur |Panel|.');
    const audit=file('audit.ns','X: ((7)ın G)_1_. X in tut.');
    const reportSource=file('report.ns','X: ((11)ın G)_1_. X in tut. 1 ise { "hazır" tut. }');
    const manifest=xml('inventory',app('report')+service+app('audit')+math,'aliases="aliases.nt"');
    const plan=json('plan',manifest);
    assert.deepEqual(plan.targets.map(t=>t.name),names);
    assert.deepEqual(plan.targets.at(-1).providers.map(p=>p.name),['mathlib','servicelib']);
    assert.equal(plan.targets.at(-1).parts[0],part);
    assert(!existsSync(join(dir,'out')));
    assert.deepEqual(json('plan',manifest,'--target','report').targets.map(t=>t.name),['arithmetic','service','report']);
    const selected=json('build',manifest,'--target','report');
    assert.deepEqual(selected.products.map(p=>p.name),['arithmetic','service','report']);
    assert(!existsSync(paths[2]));
    const first=json('build',manifest);
    assert.deepEqual(first.products.map(p=>p.name),names);
    const expected=paths.map(p=>readFileSync(p));
    for(let i=0;i<paths.length;i++){
        const product=first.products[i];
        assert.equal(product.output,paths[i]);assert.equal(product.bytes,expected[i].length);
        assert.equal(product.sha256,hash(expected[i]));
        assert.equal(expected[i].toString('ascii',0,4),i<2?'NNBL':'NAPP');
        assert.equal(expected[i].readUInt32LE(24),i<2?0xffffffff:0);
    }
    assert.notDeepEqual(expected[2],expected[3]);
    const measured=json('build',manifest,'--measure');
    assert.equal(measured.products.length,4);
    for(let i=0;i<paths.length;i++){
        assert.deepEqual(readFileSync(paths[i]),expected[i]);
        assert.equal(measured.products[i].measurement.outputBytes,expected[i].length);
        assert.equal(measured.products[i].sha256,first.products[i].sha256);
    }
    const explicit=join(dir,'explicit.app');
    ok('compile',mathSource,'--module','mathlib','--export','F','-o',join(dir,'explicit.nbl'),...aliasArgs);
    assert.deepEqual(readFileSync(join(dir,'explicit.nbl')),expected[0]);
    ok('compile',serviceSource,'--module','servicelib','--export','G','--reference',paths[0],'--import','F','mathlib','F','-o',join(dir,'explicit-service.nbl'),...aliasArgs);
    assert.deepEqual(readFileSync(join(dir,'explicit-service.nbl')),expected[1]);
    ok('compile',audit,'--module','inventory','--part',part,'--reference',paths[0],'--reference',paths[1],'--import','G','servicelib','G','-o',explicit,...aliasArgs);
    assert.deepEqual(readFileSync(explicit),expected[2]);

    // Existing package paths and native descriptors: use the actual frozen
    // NPM2 fixture and validated output libraries, not invented signatures.
    copyFileSync(fixture,join(dir,'demo.npm2'));
    file('native.ns','(1 ile 2)u F.');
    const native='<target name="native" module="nativeapp" entry="native.ns" output="out/native.app"><native name="demo" path="demo.npm2"/><native-import local="F" provider="demo" symbol="f"/></target>';
    const external='<target name="external" module="inventory" entry="audit.ns" output="out/external.app"><part path="definitions.ns"/><library name="mathlib" path="out/math.nbl"/><library name="servicelib" path="out/service.nbl"/><import local="G" provider="servicelib" symbol="G"/></target>';
    const extern=xml('external',native+external,'aliases="aliases.nt"');
    assert.deepEqual(json('build',extern).products.map(p=>p.name),['external','native']);
    assert.deepEqual(readFileSync(join(dir,'out','external.app')),expected[2]);
    no(/link E_LINK:/,'build',xml('wrongprovider',native.replace('name="demo"','name="wrong"').replace('provider="demo"','provider="wrong"')));
    no(/E_ALIAS:/,'plan',manifest,'--alias','ARTI','+');
    no(/E_ALIAS:/,'build',manifest,'--alias','artı','-');
    no(/E_PROJECT:/,'plan',manifest,'--target','missing');
    no(/E_PROJECT:/,'plan',manifest,'--target','report','--target','REPORT');
    no(/E_PROJECT:/,'plan',xml('duplicate',math+math));
    no(/E_PROJECT:/,'plan',xml('unknown',math.replace('<export','<export unused="yes"')));
    no(/E_PROJECT:/,'plan',file('legacy.xml','<Project/>'));
    no(/E_PROJECT:/,'plan',file('future.xml','<nopen-project version="2" language="6.0" name="p">'+math+'</nopen-project>'));
    no(/E_PROJECT:/,'plan',xml('twooutputs',app('audit')+app('report').replace('out/report.app','out/audit.app')+math+service));
    no(/E_PROJECT:/,'plan',xml('cycle',math.replace('<export','<library name="servicelib" product="service"/><export')+service));
    no(/E_PROJECT:/,'plan',xml('missingdep',service));
    no(/E_PROJECT:/,'plan',xml('notlibrary',app('audit')+math+service+app('report').replace('product="service"','product="audit"')));
    no(/E_PROJECT:/,'plan',xml('overlap',math+external.replace('out/external.app','out/report.app')));
    no(/E_PROJECT:/,'plan',xml('parentpath',math+'<target name="nested" module="nested" entry="out/math.nbl/nested.ns" output="out/nested.app"/>'));
    const badNt=file('bad.nt','<nopen-nt version="1"><alias name="artı" terminal="+"/><alias name="ARTI" terminal="-"/></nopen-nt>');
    no(/E_ALIAS:/,'plan',xml('dupalias',math,'aliases="bad.nt"'));
    file('bad.nt','<nopen-nt version="1"><alias name="yol" terminal="pipeline"/></nopen-nt>');
    no(/E_ALIAS:/,'plan',xml('badterminal',math,'aliases="bad.nt"'));
    assert(existsSync(badNt));

    // Later ordinary source failure must preserve all earlier outputs.
    writeFileSync(mathSource,'oluştur |F|: Tam Sayı { 1. Parametrenin artı 2 sakla. }');
    writeFileSync(reportSource,'1 / 0 tut.');
    no(/E_DIV_ZERO/,'build',manifest);
    for(let i=0;i<paths.length;i++)assert.deepEqual(readFileSync(paths[i]),expected[i]);
    assert(!readdirSync(join(dir,'out')).some(n=>n.startsWith('.nopen-')));
    console.log(JSON.stringify({project:plan.project,products:first.products,deterministic:true}));
    console.log('Project XML v1, separate .nt, target closure and staged output controls: PASS');
}finally{rmSync(dir,{recursive:true,force:true});}
