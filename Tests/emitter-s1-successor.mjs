// Successor of emitter-s1.mjs: original S1 unsupported-only assertions remain frozen there.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const compiler = process.argv[2] ?? 'Compiler/bin/Release/net10.0/Nopen.Compiler.dll';
const folder = mkdtempSync(join(tmpdir(), 'nopen-emitter-'));
const source = join(folder, 'sample.ns');
const output = join(folder, 'output.app');
const other = join(folder, 'other.app');

function compile(target = output) {
    const run = spawnSync('dotnet', [compiler, 'compile', source, '-o', target, '--module', 'demo'],
        { encoding: 'utf8', timeout: 30_000 });
    assert.ifError(run.error);
    return run;
}

function pass(text, target = output) {
    writeFileSync(source, text);
    const result = compile(target);
    assert.equal(result.status, 0, result.stderr);
    assert.equal(result.stderr, '');
    return readFileSync(target);
}

function reject(text, expected, target = output) {
    writeFileSync(source, text);
    const result = compile(target);
    assert.equal(result.status, 1, result.stderr);
    assert.match(result.stderr, expected);
}

function inspect(bytes) {
    assert.equal(bytes.toString('ascii', 0, 4), 'NAPP');
    assert.equal(bytes.readUInt16LE(4), 1);
    assert.equal(bytes.readUInt16LE(6), 1);
    assert.equal(bytes.readUInt32LE(8), 48);
    assert.equal(bytes.readUInt32LE(12), 13);
    assert.equal(bytes.readBigUInt64LE(16), BigInt(bytes.length));
    assert.equal(bytes.readBigUInt64LE(32), 48n);
    assert.equal(bytes.readBigUInt64LE(40), 0n);
    assert.equal(bytes.readUInt32LE(24), 0);

    const sections = [];
    let end = 464;
    for (const [index, stride] of [0, 16, 0, 16, 24, 40, 16, 8, 32, 24, 8, 12, 16].entries()) {
        const entry = 48 + 32 * index;
        assert.equal(bytes.readUInt32LE(entry), index + 1);
        assert.equal(bytes.readUInt32LE(entry + 24), stride);
        assert.equal(bytes.readUInt32LE(entry + 28), 0);
        const count = bytes.readUInt32LE(entry + 4);
        const start = Number(bytes.readBigUInt64LE(entry + 8));
        const length = Number(bytes.readBigUInt64LE(entry + 16));
        assert.equal(start, Math.ceil(end / 8) * 8);
        assert(bytes.subarray(end, start).every(value => value === 0));
        if (stride !== 0)
            assert.equal(length, count * stride);
        assert(start + length <= bytes.length);
        end = start + length;
        sections.push({ count, data: bytes.subarray(start, end) });
    }
    assert.equal(end, bytes.length);

    const strings = [];
    const [stringSection, type, constantSection, params, signature, functionSection, code, src, map] = sections;
    for (let at = 0; at < stringSection.data.length;) {
        const length = stringSection.data.readUInt32LE(at);
        const end = at + 4 + length;
        assert(end <= stringSection.data.length);
        const text = stringSection.data.subarray(at + 4, end);
        if (strings.length > 0)
            assert(Buffer.compare(strings.at(-1), text) < 0);
        strings.push(text);
        at = end;
    }
    assert.equal(strings.length, stringSection.count);
    assert.equal(strings[bytes.readUInt32LE(28)].toString(), 'demo');
    const fields = data => Array.from({ length: data.length / 4 }, (_, i) => data.readUInt32LE(i * 4));
    assert.deepEqual(fields(type.data), [8, 0xffffffff, 0xffffffff, 0]);
    assert.equal(params.count, 0);
    assert.deepEqual(fields(signature.data), [0, 0, 0xffffffff, 0xffffffff, 0, 0]);
    const fn = fields(functionSection.data);
    assert.equal(strings[fn[0]].toString(), 'main');
    assert.deepEqual(fn.slice(1), [0, 0, code.count, 0, fn[5], 1, 0xffffffff, 0xffffffff, 0]);
    assert.equal(src.count, 1);
    assert.equal(strings[src.data.readUInt32LE(0)].toString(), 'sample.ns');
    const size = src.data.readUInt32LE(4);

    const constants = [];
    for (let at = 0; at < constantSection.data.length;) {
        const tag = constantSection.data.readUInt32LE(at);
        const length = constantSection.data.readUInt32LE(at + 4);
        assert.equal(length, [0, 8, 8, 1, 4, 4][tag]);
        const start = at + 8;
        const end = start + length;
        assert(end <= constantSection.data.length);
        constants.push([tag, constantSection.data.subarray(start, end)]);
        at = end;
    }
    assert.equal(constants.length, constantSection.count);

    assert.equal(map.count, code.count);
    const instructions = [];
    const spans = [];
    for (let pc = 0; pc < code.count; pc++) {
        const [op, x, y, z] = fields(code.data.subarray(pc * 16, (pc + 1) * 16));
        assert.equal(y, 0);
        assert.equal(z, 0);
        if (op === 1)
            assert(x < constants.length);
        else if (op !== 0x10)
            assert.equal(x, 0);
        instructions.push([op, x]);
        const [mappedPc, sourceIndex, start, end, line, col, endLine, endCol] =
            fields(map.data.subarray(pc * 32, (pc + 1) * 32));
        assert.equal(mappedPc, pc);
        assert.equal(sourceIndex, 0);
        assert(start <= end && end <= size);
        assert(line >= 1 && col >= 1 && endLine >= line && endCol >= 1);
        spans.push([start, end, line, col, endLine, endCol]);
    }
    assert.deepEqual(instructions.at(-1), [0x34, 0]);
    assert.deepEqual(spans.at(-1).slice(0, 2), [size, size]);
    assert(sections.slice(9).every(section => section.count === 0));
    return { instructions, constants, strings, spans, maxStack: fn[5] };
}

try {
    const demo = pass('19 tut.');
    assert.deepEqual(demo, readFileSync(new URL('./Golden/fixtures/demo.app', import.meta.url)));
    assert.deepEqual(demo, readFileSync(new URL('../Examples/NS-009-S1/demo.app', import.meta.url)));
    assert.deepEqual(compile(other).status, 0);
    assert.deepEqual(demo, readFileSync(other));

    const values = inspect(pass('1 + 2 * 3 tut. [1, [2], 0x2a] tut. [] tut.\n' +
        '"♞" tut. \'🙂\' tut. 1.5 tut. -5 tut. 9 / 3 - 1 tut. 0 değil tut. 1 = 2 tut. 1.'));
    assert.deepEqual(values.instructions.map(([op]) => op), [
        1, 1, 1, 0x22, 0x20, 0x33,
        1, 1, 0x10, 1, 0x10, 0x33, 0x10, 0x33,
        1, 0x33, 1, 0x33, 1, 0x33, 1, 0x24, 0x33,
        1, 1, 0x23, 1, 0x21, 0x33, 1, 0x26, 0x33, 1, 1, 0x25, 0x33, 1, 2, 0x34
    ]);
    assert.equal(values.maxStack, 3);
    assert.deepEqual(values.instructions.filter(([op]) => op === 0x10).map(([, count]) => count), [1, 3, 0]);
    assert.deepEqual(values.instructions.slice(0, 3), [[1, 0], [1, 1], [1, 2]]);
    assert.deepEqual(values.constants.map(([tag]) => tag), [1, 1, 1, 3, 5, 4, 2, 1, 1, 1]);
    assert.equal(values.constants[3][1].readUInt8(), 42);
    assert.equal(values.strings[values.constants[4][1].readUInt32LE()].toString(), '♞');
    assert.equal(values.constants[5][1].readUInt32LE(), 0x1f642);
    assert.equal(values.constants[6][1].readDoubleLE(), 1.5);
    assert.deepEqual(values.spans[15], [49, 52, 2, 5, 2, 8]);
    const minimum = inspect(pass('-9223372036854775808 tut.'));
    assert.equal(minimum.constants[0][1].readBigInt64LE(), -(1n << 63n));
    assert.deepEqual(minimum.instructions, [[1, 0], [0x33, 0], [0x34, 0]]);
    const empty = inspect(pass(''));
    assert.equal(empty.maxStack, 0);
    assert.deepEqual(empty.instructions, [[0x34, 0]]);

    const existing = readFileSync(output);
    reject('1 / 0 tut.', /sample\.ns:1:3: binder E_DIV_ZERO:/);
    reject('1 + tut.', /parser E_PARSE:/);
    reject(Buffer.from([0xff]), /source E_UTF8:/);
    assert.deepEqual(readFileSync(output), existing);
    // S1's two historical unsupported-only boundaries have production
    // successors now. Assert actual output, not merely a zero exit.
    const bindings = pass('19 tut. X: 8. X tut.');
    assert.equal(bindings.toString('ascii', 0, 4), 'NAPP');
    assert.deepEqual(bindings, pass('19 tut. X: 8. X tut.', other));
    const conditional = pass('0 ise { 1 tut. }');
    assert.equal(conditional.toString('ascii', 0, 4), 'NAPP');
    assert.deepEqual(conditional, pass('0 ise { 1 tut. }', other));
    const missing = join(folder, 'missing.app');
    reject('Ekran tut.', /binder E_NOT_FOUND:/, missing);
    assert(!readdirSync(folder).includes('missing.app'));
    assert.deepEqual(readFileSync(output), conditional);
    assert(!readdirSync(folder).some(name => name.endsWith('.tmp')));
    console.log('NS-009-S1 applicable regression and production successors: PASS');
} finally {
    rmSync(folder, { recursive: true });
}
