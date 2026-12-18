import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,writeFileSync,readFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {createHash} from 'node:crypto';

const dll=resolve(process.argv[2]??'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const dir=mkdtempSync(join(tmpdir(),'nopen-row-chain-'));
const source=join(dir,'entry.ns'),output=join(dir,'out.app');
const provider=join(dir,'rows.npm2');
const word=n=>{const b=Buffer.alloc(4);b.writeUInt32LE(n);return b;};
const text=s=>Buffer.from(s,'utf8');

// A minimal, explicit, existing NPM2 provider descriptor. It imports no
// executable code: the signature describes one INT ROW parameter with the
// Configure|Row permission requirements defined by ABI 1.1 R2.
function native(){
    const chunks=[word(0x324d504e),word(0),word(4),word(1),text('rows'),
        word(5),text('write'),word(1),word(0),word(8),
        word(1),word(520),word(2),word(0)];
    const bytes=Buffer.concat(chunks);
    bytes.writeUInt32LE(bytes.length,4);
    writeFileSync(provider,bytes);
}
function run(textSource,target=output){
    writeFileSync(source,textSource);
    const p=spawnSync('dotnet',[dll,'compile',source,'--module','rowtest',
        '--native-manifest',provider,'--native-import','F','rows','write','-o',target],
        {encoding:'utf8',timeout:120000,maxBuffer:16*1024*1024});
    assert.ifError(p.error);return p;
}
function compile(input){
    const p=run(input);
    assert.equal(p.status,0,p.stderr);assert.equal(p.stderr,'');
    const original=readFileSync(output);
    const twin=join(dir,'second.app');
    const again=run(input,twin);
    assert.equal(again.status,0,again.stderr);
    assert.deepEqual(readFileSync(twin),original);
    assert.equal(original.toString('ascii',0,4),'NAPP');
    return original;
}
function section(bytes,id,stride){
    const header=48+(id-1)*32;
    const count=bytes.readUInt32LE(header+4);
    const start=Number(bytes.readBigUInt64LE(header+8));
    return Array.from({length:count},(_,i)=>
        Array.from({length:stride/4},(_,j)=>bytes.readUInt32LE(start+i*stride+j*4)));
}
function inspect(textSource,expectedAxes){
    const bytes=compile(textSource);
    const code=section(bytes,7,16),maps=section(bytes,9,32),params=section(bytes,4,16);
    assert.equal(code.length,maps.length);
    assert.equal(params.length,1);
    const types=section(bytes,2,16);
    assert(params[0][0]<types.length,'PARAM type index must reference TYPE');
    assert.equal(types[params[0][0]][0],1,'ROW parameter TYPE kind must be INT');
    assert.deepEqual(params[0].slice(1),[520,2,0]);
    const rows=code.filter(instruction=>instruction[0]===0x13);
    assert.equal(rows.length,1,'one ROW_TARGET, never nested SELECT snapshots');
    assert.equal(rows[0][1],expectedAxes);
    assert.equal(code.filter(i=>i[0]===0x12).length,0);
    const rowIndex=code.findIndex(i=>i[0]===0x13);
    const argIndex=code.findIndex(i=>i[0]===0x27);
    assert(argIndex>rowIndex);
    assert.equal(code[argIndex][1],520);
    assert.equal(code.filter(i=>i[0]===0x1f).length,expectedAxes+1);
    assert(code.some(i=>i[0]===0x41));
    for(const map of maps)assert(map[2]<=map[3]);
    console.log(JSON.stringify({axes:expectedAxes,bytes:bytes.length,
        sha256:createHash('sha256').update(bytes).digest('hex')}));
    return bytes;
}
try{
    native();
    inspect('Panel: [[7,8],[9,10]]. Panel_2,1_yı F.',2);
    inspect('Panel: [[7,8],[9,10]]. Panel_2__1_yı F.',2);
    inspect('Panel: [[[7,8],[9,10]],[[11,12],[13,14]]]. Panel_2__2__1_yı F.',3);
    const initializer='oluştur |Ekran|: { oluştur |Panel|. Panel: [[7,8],[9,10]]. } ';
    for(const selector of ['Panel_2,1_yı','Panel_2__1_yı']){
        const input=initializer+'Ekran daki '+selector+' F.';
        const qualified=inspect(input,2);
        const code=section(qualified,7,16),maps=section(qualified,9,32);
        const row=code.findIndex(i=>i[0]===0x13);
        // This CHILD must belong to the ROW argument, not an earlier
        // initializer instruction. Owner is evaluated before either axis.
        assert.deepEqual(code.slice(row-8,row).map(i=>i[0]),
            [0x04,0x06,0x09,0x06,0x01,0x1f,0x01,0x1f]);
        const raw=Buffer.from(input);
        const span=pc=>raw.subarray(maps[pc][2],maps[pc][3]).toString();
        assert.equal(span(row-3),'2');
        assert.equal(span(row-1),'1');
        assert.equal(span(row+1),'yı');
        assert.equal(code[row+1][0],0x1f);
        assert.deepEqual(code[row+2].slice(0,2),[0x27,520]);
    }
    const preserved=readFileSync(output);
    const invalid=run('Panel: [[7,8],[9,10]]. Panel_2,1_yı Bilinmeyen.');
    assert.notEqual(invalid.status,0);
    assert.match(invalid.stderr,/E_NOT_FOUND|E_TYPE|E_ARITY/);
    assert.deepEqual(readFileSync(output),preserved);
    console.log('ABI-exact chained ROW locator and failed-output preservation: PASS');
}finally{rmSync(dir,{recursive:true,force:true});}
