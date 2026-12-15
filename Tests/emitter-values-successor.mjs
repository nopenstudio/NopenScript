// Successor of emitter-values.mjs; original historical Bind rejection remains frozen there.
// Compiler-side ABI 1.1 structural tests; no Runtime execution is claimed.
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';

const dll = process.argv[2] ?? 'Compiler/bin/Release/net10.0/Nopen.Compiler.dll';
const dir = mkdtempSync(join(tmpdir(), 'nopen-emitter-values-'));
const source = join(dir, 'sample.ns');
const output = join(dir, 'output.app');
const other = join(dir, 'other.app');
function compile(text, target = output) {
    writeFileSync(source, text);
    const run = spawnSync('dotnet', [dll, 'compile', source, '-o', target, '--module', 'demo'],
        {encoding: 'utf8', timeout: 30_000});
    assert.ifError(run.error);
    return run;
}
function pass(text, target = output) {
    const run = compile(text, target);
    assert.equal(run.status, 0, run.stderr);
    assert.equal(run.stderr, '');
    return readFileSync(target);
}
function inspect(bytes, text) {
    assert.equal(bytes.toString('ascii', 0, 4), 'NAPP');
    assert.equal(bytes.readUInt16LE(4), 1);
    assert.equal(bytes.readUInt16LE(6), 1);
    assert.equal(bytes.readUInt32LE(8), 48);
    assert.equal(bytes.readUInt32LE(12), 13);
    assert.equal(bytes.readBigUInt64LE(16), BigInt(bytes.length));
    const sections = [];
    let end = 464;
    for (const [i, stride] of [0,16,0,16,24,40,16,8,32,24,8,12,16].entries()) {
        const at = 48 + i * 32;
        assert.equal(bytes.readUInt32LE(at), i + 1);
        const count = bytes.readUInt32LE(at + 4);
        const start = Number(bytes.readBigUInt64LE(at + 8));
        const length = Number(bytes.readBigUInt64LE(at + 16));
        assert.equal(bytes.readUInt32LE(at + 24), stride);
        assert.equal(bytes.readUInt32LE(at + 28), 0);
        assert.equal(start, Math.ceil(end / 8) * 8);
        assert(bytes.subarray(end, start).every(b => b === 0));
        if (stride) assert.equal(length, count * stride);
        assert(start + length <= bytes.length);
        end = start + length;
        sections.push({count, data: bytes.subarray(start, end)});
    }
    assert.equal(end, bytes.length);
    const [, , constants, , , fn, code, src, map] = sections;
    assert.equal(fn.count, 1);
    assert.equal(fn.data.readUInt32LE(8), 0);
    assert.equal(fn.data.readUInt32LE(12), code.count);
    assert.equal(src.count, 1);
    const size = Buffer.byteLength(text);
    assert.equal(src.data.readUInt32LE(4), size);
    assert.equal(map.count, code.count);
    assert(sections.slice(9).every(s => s.count === 0));
    const instructions = [], spans = [];
    let stack = 0, peak = 0;
    for (let pc = 0; pc < code.count; pc++) {
        const at = pc * 16;
        const op = code.data.readUInt32LE(at), x = code.data.readUInt32LE(at + 4);
        assert.equal(code.data.readUInt32LE(at + 8), 0);
        assert.equal(code.data.readUInt32LE(at + 12), 0);
        let pops, pushes;
        switch (op) {
            case 1: assert(x < constants.count); pops = 0; pushes = 1; break;
            case 0x10: case 0x11: pops = x; pushes = 1; break;
            case 0x12: assert(x >= 1); pops = x + 1; pushes = 1; break;
            case 0x1f: case 0x24: case 0x26: assert.equal(x, 0); pops = 1; pushes = 1; break;
            case 0x20: case 0x21: case 0x22: case 0x23: case 0x25:
                assert.equal(x, 0); pops = 2; pushes = 1; break;
            case 2: case 0x33: assert.equal(x, 0); pops = 1; pushes = 0; break;
            case 0x34: assert.equal(x, 0); assert.equal(stack, 0); assert.equal(pc, code.count - 1); pops = 0; pushes = 0; break;
            default: assert.fail(`unexpected opcode ${op}`);
        }
        assert(stack >= pops);
        stack = stack - pops + pushes;
        peak = Math.max(peak, stack);
        instructions.push([op, x]);
        const m = pc * 32;
        assert.equal(map.data.readUInt32LE(m), pc);
        assert.equal(map.data.readUInt32LE(m + 4), 0);
        const begin = map.data.readUInt32LE(m + 8), finish = map.data.readUInt32LE(m + 12);
        assert(begin <= finish && finish <= size);
        assert.equal(map.data.readUInt32LE(m + 16), 1);
        assert.equal(map.data.readUInt32LE(m + 24), 1);
        const utf8 = Buffer.from(text);
        assert.equal(map.data.readUInt32LE(m + 20), Array.from(utf8.subarray(0, begin).toString()).length + 1);
        assert.equal(map.data.readUInt32LE(m + 28), Array.from(utf8.subarray(0, finish).toString()).length + 1);
        spans.push(utf8.subarray(begin, finish).toString());
    }
    assert.deepEqual(instructions.at(-1), [0x34, 0]);
    assert.equal(fn.data.readUInt32LE(20), peak);
    return {instructions, spans, peak};
}
function shape(text, ops, axes = []) {
    const bytes = pass(text);
    const data = inspect(bytes, text);
    assert.deepEqual(data.instructions.map(([op]) => op), ops);
    assert.deepEqual(data.spans.filter((_, i) => data.instructions[i][0] === 0x1f), axes);
    assert.deepEqual(bytes, pass(text, other));
    return data;
}
try {
    assert.deepEqual(pass('19 tut.'), readFileSync(new URL('./Golden/fixtures/demo.app', import.meta.url)));
    const flat = shape('1 ile 2 ile 3 tut.', [1,1,1,0x11,0x33,0x34]);
    assert.deepEqual(flat.instructions[3], [0x11,3]);
    assert.equal(flat.peak, 3);
    const nested = shape('(1 ile 2) ile 3 tut.', [1,1,0x11,1,0x11,0x33,0x34]);
    assert.deepEqual(nested.instructions.filter(([op]) => op === 0x11), [[0x11,2],[0x11,2]]);
    const tuple = shape('[[1,2],[3,4]]_2,1_ tut.', [1,1,0x10,1,1,0x10,0x10,1,0x1f,1,0x1f,0x12,0x33,0x34], ['2','1']);
    assert.deepEqual(tuple.instructions.filter(([op]) => op === 0x12), [[0x12,2]]);
    assert.equal(tuple.peak, 3);
    const chain = shape('[[1,2],[3,4]]_2__1_ tut.', [1,1,0x10,1,1,0x10,0x10,1,0x1f,0x12,1,0x1f,0x12,0x33,0x34], ['2','1']);
    assert.deepEqual(chain.instructions.filter(([op]) => op === 0x12), [[0x12,1],[0x12,1]]);
    shape('[10,20]_1+1_ tut.', [1,1,0x10,1,1,0x20,0x1f,0x12,0x33,0x34], ['1+1']);
    shape('[7,8]₂ tut.', [1,1,0x10,1,0x1f,0x12,0x33,0x34], ['₂']);
    shape('(1 ile 2)_2_ tut.', [1,1,0x11,1,0x1f,0x12,0x33,0x34], ['2']);
    const previous = readFileSync(output);
    for (const [text, code] of [['[1,2]_0_ tut.','E_INDEX'], ['[1,2]_3_ tut.','E_INDEX'],
        ['[1,2]_"x"_ tut.','E_TYPE'], ['7_1_ tut.','E_TYPE']]) {
        const run = compile(text);
        assert.equal(run.status, 1, run.stderr);
        assert.match(run.stderr, new RegExp('binder ' + code + ':'));
        assert.deepEqual(readFileSync(output), previous);
    }
    const bindings = pass('19 tut. X: 8. X tut.');
    assert.equal(bindings.toString('ascii', 0, 4), 'NAPP');
    assert.deepEqual(bindings, pass('19 tut. X: 8. X tut.', other));
    assert(!readdirSync(dir).some(name => name.endsWith('.tmp')));
    console.log('Compiler value grouping and selector structure: PASS');
} finally {
    rmSync(dir, {recursive: true, force: true});
}
