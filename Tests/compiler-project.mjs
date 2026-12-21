import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,readFileSync,writeFileSync,rmSync,readdirSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {createHash} from 'node:crypto';
const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const dir=mkdtempSync(join(tmpdir(),'nopen-project-'));
const fixture=name=>resolve('Tests/Golden/fixtures',name);
const run=(...args)=>{
    const p=spawnSync('dotnet',[dll,...args],{encoding:'utf8',timeout:120000,maxBuffer:16*1024*1024});
    assert.ifError(p.error);return p;
};
function ok(...args){const p=run(...args);assert.equal(p.status,0,p.stderr);assert.equal(p.stderr,'');return p;}
function no(pattern,...args){const p=run(...args);assert.notEqual(p.status,0,p.stdout);assert.match(p.stderr,pattern);return p;}
const sha=bytes=>createHash('sha256').update(bytes).digest('hex');
const src=(name,text)=>{const file=join(dir,name+'.ns');writeFileSync(file,text);return file;};
function section(bytes,id){
    const at=48+(id-1)*32;
    assert.equal(bytes.readUInt32LE(at),id);
    const start=Number(bytes.readBigUInt64LE(at+8)),length=Number(bytes.readBigUInt64LE(at+16));
    assert(start+length<=bytes.length);return{count:bytes.readUInt32LE(at+4),data:bytes.subarray(start,start+length)};
}
function build(file,out,module,opts=[]){
    ok('compile',file,'-o',out,'--module',module,...opts);
    const first=readFileSync(out);
    const repeat=out+'.repeat'+(out.endsWith('.nbl')?'.nbl':'.app');
    ok('compile',file,'-o',repeat,'--module',module,...opts);
    assert.deepEqual(readFileSync(repeat),first);
    console.log(JSON.stringify({file,module,output:out,size:first.length,sha256:sha(first),deterministic:true}));
    return first;
}
try{
    const math=src('arithmetic','oluştur |F|: Tam Sayı { 1. Parametrenin + 1 tut. }');
    const mathLib=join(dir,'arithmetic.nbl');
    const lib=build(math,mathLib,'arithmetic',['--export','F']);
    assert.equal(lib.toString('ascii',0,4),'NNBL');assert.equal(lib.readUInt32LE(24),0xffffffff);
    assert.equal(section(lib,11).count,1);
    const catalog=JSON.parse(ok('inspect-library',mathLib).stdout);
    assert.equal(catalog.module,'arithmetic');assert(catalog.exports.f);
    // Frozen independent example reader: no emitted replacement fixture.
    assert(JSON.parse(ok('inspect-library',fixture('demo.nbl')).stdout).exports);
    const service=src('service','oluştur |G|: Tam Sayı { ((1. Parametrenin)ın F)_1_ tut. }');
    const serviceLib=join(dir,'service.nbl');
    const linked=build(service,serviceLib,'service',['--export','G','--reference',mathLib,'--import','F','arithmetic','F']);
    assert.equal(section(linked,10).count,1);
    assert.equal(section(linked,11).count,1);
    const app=src('application','X: ((7)ın G)_1_. X in tut. 1 ise { "hazır" tut. }');
    const output=join(dir,'application.app');
    const options=['--reference',mathLib,'--reference',serviceLib,'--import','G','service','G'];
    const bytes=build(app,output,'application',options);
    assert.equal(bytes.toString('ascii',0,4),'NAPP');
    assert.equal(section(bytes,10).count,1);assert.equal(section(bytes,11).count,0);
    const code=section(bytes,7).data;
    assert(Array.from({length:code.length/16},(_,i)=>code[i*16]).includes(0x41));
    no(/link E_LINK:/,'compile',app,'-o',output,'--module','application','--reference',serviceLib,'--import','G','service','G');
    assert.deepEqual(readFileSync(output),bytes);
    no(/link E_LINK:/,'compile',app,'-o',output,'--module','application',...options,'--reference',mathLib);
    assert.deepEqual(readFileSync(output),bytes);
    no(/link E_LINK:/,'compile',app,'-o',output,'--module','application','--reference',mathLib,'--import','G','arithmetic','Missing');
    assert.deepEqual(readFileSync(output),bytes);
    const broken=join(dir,'bad.nbl');
    for(const offset of [0,4,6,24,48]){
        const copy=Buffer.from(lib);copy[offset]^=0xff;writeFileSync(broken,copy);
        no(/format E_FORMAT:/,'inspect-library',broken);
    }
    writeFileSync(broken,lib.subarray(0,lib.length-1));
    no(/format E_FORMAT:/,'inspect-library',broken);
    const native=src('native','(1 ile 2)u F.');
    const nativeOut=join(dir,'native.app');
    const nativeBytes=build(native,nativeOut,'nativeapp',['--native-manifest',fixture('demo.npm2'),'--native-import','F','demo','f']);
    const nativeImport=section(nativeBytes,10);assert.equal(nativeImport.count,1);assert.equal(nativeImport.data.readUInt32LE(0),2);
    const alias=src('alias','1 artı 2 sakla.');
    const aliasOut=join(dir,'alias.app');
    const aliasBytes=build(alias,aliasOut,'alias',['--alias','artı','+','--alias','sakla','tut']);
    const aliasCode=section(aliasBytes,7).data;
    assert.deepEqual(Array.from({length:aliasCode.length/16},(_,i)=>aliasCode[i*16]),[1,1,0x20,0x33,0x34]);
    const map=section(aliasBytes,9).data, text=readFileSync(alias);
    assert.equal(text.subarray(map.readUInt32LE(2*32+8),map.readUInt32LE(2*32+12)).toString(),'artı');
    assert.equal(text.subarray(map.readUInt32LE(3*32+8),map.readUInt32LE(3*32+12)).toString(),'sakla');
    const collision=src('collision','oluştur |artı|. 1 tut.');
    no(/declaration E_ALIAS:/,'compile',collision,'-o',aliasOut,'--alias','artı','+');
    assert.deepEqual(readFileSync(aliasOut),aliasBytes);
    const bad=src('diagnostics','1 / 0 tut.');
    const diagnostic=run('diagnostics',bad);assert.equal(diagnostic.status,1);
    const d=JSON.parse(diagnostic.stdout)[0];assert.equal(d.stage,'binder');assert.equal(d.code,'E_DIV_ZERO');
    assert.deepEqual(d.primarySpan.start,[2,1,3]);assert.deepEqual(d.primarySpan.end,[3,1,4]);
    const format=src('format','X: 7. Xın tut.');
    ok('validate',format);
    const formatted=ok('format',format).stdout;assert.equal(formatted,'X: 7. X ın tut.');
    assert(JSON.parse(ok('symbols',format).stdout).length>=1);
    assert(JSON.parse(ok('grant-requests',format).stdout).length>=1);
    assert(JSON.parse(ok('signatures',math).stdout).length>=1);
    assert.match(ok('--help').stdout,/--reference/);
    no(/E_USAGE:/,'compile',math,'-o',mathLib,'--module','arithmetic');
    no(/E_USAGE:/,'compile',math,'-o',math,'--module','arithmetic');
    no(/E_USAGE:/,'compile',join(dir,'project.xml'),'-o',output);
    assert(!readdirSync(dir).some(n=>n.endsWith('.tmp')));
    console.log('Compiler package/link/explicit multi-module/CLI controls: PASS');
}finally{rmSync(dir,{recursive:true,force:true});}
