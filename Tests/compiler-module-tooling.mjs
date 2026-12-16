import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,readFileSync,writeFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const dir=mkdtempSync(join(tmpdir(),'nopen-module-tools-'));
function file(name,text){const p=join(dir,name);writeFileSync(p,text);return p;}
function run(...args){
    const p=spawnSync('dotnet',[dll,...args],{encoding:'utf8',timeout:120000});
    assert.ifError(p.error);return p;
}
function ok(...args){const p=run(...args);assert.equal(p.status,0,p.stderr);return p.stdout;}
function json(...args){return JSON.parse(ok(...args));}
try{
    const part=file('definitions.ns','\uFEFFoluştur |F|: Tam Sayı {\r\n  1. Parametrenin tut.\r\n}\r\n');
    const entry=file('entry.ns','X: ((7)ın F)_1_. X in tut.');
    const args=['--module','tools','--part',part];
    const scopes=json('symbols',entry,...args);
    const root=scopes.find(x=>x.scopeId===0);assert(root);
    const f=root.symbols.find(x=>x.canonicalName==='f'),x=root.symbols.find(x=>x.canonicalName==='x');
    assert.equal(f.declarationSpan.sourceId,'definitions.ns');
    assert.equal(x.declarationSpan.sourceId,'entry.ns');
    assert.equal(f.signatures[0].span.sourceId,'definitions.ns');
    assert.equal(f.signatures[0].parameters[0].span.sourceId,'definitions.ns');
    assert.deepEqual(f.signatures[0].span.start,[17,1,14]);
    const signatures=json('signatures',entry,...args);
    assert(signatures.some(s=>s.symbolId===f.symbolId&&s.declarationSpan.sourceId==='definitions.ns'));
    const grants=json('grant-requests',entry,...args);
    assert(grants.length>0);
    for(const grant of grants){
        assert(grant.sourceRoleSpan);
        assert(['entry.ns','definitions.ns'].includes(grant.sourceRoleSpan.sourceId));
    }
    assert.deepEqual(json('symbols',entry,...args),scopes);
    const empty=file('empty.ns','19 tut.');
    const baseline=join(dir,'baseline.app'),nt=join(dir,'nt.app');
    ok('compile',empty,'-o',baseline);ok('compile',empty,'-o',nt,'--nt-mode');
    assert.deepEqual(readFileSync(nt),readFileSync(baseline));
    const alias=file('alias.ns','1 artı 2 sakla.');
    ok('validate',alias,'--nt-mode','--alias','artı','+','--alias','sakla','tut');
    const fmt=file('format.ns','oluştur |Panel|.\r\nPanel: 7.\r\nPanelın tut.\r\n');
    const formatted=ok('format',fmt);
    assert.equal(formatted,'oluştur |Panel|.\r\nPanel: 7.\r\nPanel ın tut.\r\n');
    writeFileSync(fmt,formatted);assert.equal(ok('format',fmt),formatted);
    const unchanged=file('unchanged.ns','"Ekranın" tut.\r\n');
    assert.equal(ok('format',unchanged),readFileSync(unchanged,'utf8'));
    console.log('Multi-source symbol/signature/permission reports and explicit alias mode: PASS');
}finally{rmSync(dir,{recursive:true,force:true});}
