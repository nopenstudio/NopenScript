// Live C# Compiler (unified .ns standard) -> C11 Runtime (nopen-runtime) ABI 1.1 E2E Suite
// Compiles genuine .ns sources with Nopen.Compiler.dll into real .nbl/.app packages
// and executes them directly on Runtime/build/nopen-runtime (ASan/UBSan C11 VM).
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';

const compilerDll = resolve(process.argv[2] ?? 'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const runtimeBin = resolve(process.argv[3] ?? 'Runtime/build/nopen-runtime');
const nativeSo = resolve(process.argv[4] ?? 'Runtime/build/libnopen_std_native.so');
const nativeManifest = resolve(process.argv[5] ?? 'Runtime/fixtures/std_native.npm2');

const NONE = 0xffffffff;
const workDir = mkdtempSync(join(tmpdir(), 'nopen-e2e-compiler-runtime-'));
const nativeSha256 = createHash('sha256').update(readFileSync(nativeSo)).digest('hex');

let passed = 0;
let failed = 0;

function writeSource(name, text) {
  const path = join(workDir, name);
  writeFileSync(path, text, 'utf8');
  return path;
}

function compileRaw(sourcePath, outPath, extraArgs = []) {
  const p = spawnSync('dotnet', [compilerDll, 'compile', sourcePath, '-o', outPath, ...extraArgs], {
    encoding: 'utf8',
    timeout: 60_000,
    maxBuffer: 16 * 1024 * 1024,
  });
  assert.ifError(p.error);
  return p;
}

function compileOk(sourceName, sourceText, outName, extraArgs = []) {
  const srcPath = writeSource(sourceName, sourceText);
  const outPath = join(workDir, outName);
  const p = compileRaw(srcPath, outPath, [...extraArgs, '--katı']);
  assert.equal(p.status, 0, `Compiler failed for ${sourceName}:\n${p.stderr}`);
  assert.equal(p.stderr, '', `Unexpected compiler stderr for ${sourceName}:\n${p.stderr}`);
  const bytes = readFileSync(outPath);
  // Deterministic reproducibility check
  const twinPath = join(workDir, `twin_${outName}`);
  const p2 = compileRaw(srcPath, twinPath, [...extraArgs, '--katı']);
  assert.equal(p2.status, 0, p2.stderr);
  assert.deepEqual(readFileSync(twinPath), bytes, `Non-deterministic output for ${outName}`);
  return { outPath, bytes };
}

function runVm(cmd, args) {
  const p = spawnSync(runtimeBin, [cmd, ...args], {
    encoding: 'utf8',
    timeout: 30_000,
    maxBuffer: 16 * 1024 * 1024,
  });
  assert.ifError(p.error);
  return p;
}

function verifyPackage(pkgPath, libs = []) {
  const args = [];
  for (const lib of libs) args.push('--lib', lib);
  args.push(pkgPath);
  const p = runVm('verify', args);
  assert.equal(p.status, 0, `nopen-runtime verify failed for ${pkgPath}:\n${p.stderr}\n${p.stdout}`);
  assert.match(p.stdout, /^VERIFY_OK:.*mvp_admitted=true/m, p.stdout);
  return p.stdout;
}

function parseSection(bytes, id, stride) {
  const p = 48 + (id - 1) * 32;
  assert.equal(bytes.readUInt16LE(p), id);
  const count = bytes.readUInt32LE(p + 4);
  const start = Number(bytes.readBigUInt64LE(p + 8));
  const length = Number(bytes.readBigUInt64LE(p + 16));
  const data = bytes.subarray(start, start + length);
  if (stride === 0) return { count, data };
  const rows = Array.from({ length: count }, (_, i) =>
    Array.from({ length: stride / 4 }, (_, j) => data.readUInt32LE(i * stride + j * 4))
  );
  return { count, data, rows };
}

function parseStrings(bytes) {
  const { count, data } = parseSection(bytes, 1, 0);
  const out = [];
  for (let at = 0; at < data.length; ) {
    const len = data.readUInt32LE(at);
    at += 4;
    out.push(data.subarray(at, at + len).toString('utf8'));
    at += len;
  }
  assert.equal(out.length, count);
  return out;
}

function extractLine(stdout, prefix) {
  const line = stdout.split('\n').find(l => l.startsWith(prefix));
  assert.ok(line !== undefined, `Missing '${prefix}' in stdout:\n${stdout}`);
  return line.slice(prefix.length).trim();
}

function test(name, fn) {
  try {
    fn();
    passed++;
    console.log(`[PASS] ${name}`);
  } catch (err) {
    failed++;
    console.error(`[FAIL] ${name}: ${err.message}`);
  }
}

try {
  // Shared primitive libraries compiled by C# Compiler (AppEmitter)
  let rowOpsLib, destroyLib, trustedLib;

  test('E2E-01-ROW-OPS | PARAM_ROW, READ_ROW, REPLACE, CLEAR_ROW, MAKE_ROW_ARG (pos + neg)', () => {
    rowOpsLib = compileOk('rowops.ns', '', 'rowops.nbl', [
      '--module', 'rowops',
      '--export', 'oku', '--export', 'değiştir', '--export', 'temizle',
      '--primitive', 'oku=read_row:int',
      '--primitive', 'değiştir=replace_row:int',
      '--primitive', 'temizle=clear_row:int',
    ]);
    const libOps = parseSection(rowOpsLib.bytes, 7, 16).rows.map(r => r[0]);
    assert.ok(libOps.includes(0x29), 'rowops.nbl must emit PARAM_ROW (0x29)');
    assert.ok(libOps.includes(0x2a), 'rowops.nbl must emit READ_ROW (0x2A)');
    assert.ok(libOps.includes(0x14), 'rowops.nbl must emit REPLACE (0x14)');
    assert.ok(libOps.includes(0x16), 'rowops.nbl must emit CLEAR_ROW (0x16)');
    verifyPackage(rowOpsLib.outPath);

    // Positive: read_row -> replace_row (CoW preserves snapshot) -> read_row -> clear_row (preserves sibling)
    const pos = compileOk(
      'row_pos.ns',
      `
        oluştur |Panel|: [[10, 20], [30, 40]].
        Anlık: Panel'in değeri.
        Panel_2,1_ >> Oku tut.
        Panel_2,1_, 99 >> Değiştir.
        Panel_2,1_ >> Oku tut.
        Anlık_2,1_ tut.
        Panel_2,1_ >> Temizle.
        (Panel'in değeri)_2,2_ tut.
      `,
      'row_pos.app',
      [
        '--module', 'rowapp',
        '--reference', rowOpsLib.outPath,
        '--import', 'Oku', 'rowops', 'oku',
        '--import', 'Değiştir', 'rowops', 'değiştir',
        '--import', 'Temizle', 'rowops', 'temizle',
      ]
    );
    const appCode = parseSection(pos.bytes, 7, 16).rows;
    assert.ok(appCode.some(r => r[0] === 0x27 && r[1] === 514), 'MAKE_ROW_ARG Read|Row (514)');
    assert.ok(appCode.some(r => r[0] === 0x27 && r[1] === 520), 'MAKE_ROW_ARG Configure|Row (520)');
    assert.ok(appCode.some(r => r[0] === 0x27 && r[1] === 776), 'MAKE_ROW_ARG Configure|Row|Destroy (776)');
    verifyPackage(pos.outPath, [rowOpsLib.outPath]);
    const runPos = runVm('run', ['--lib', rowOpsLib.outPath, pos.outPath]);
    assert.equal(runPos.status, 0, runPos.stderr);
    assert.equal(extractLine(runPos.stdout, 'ROOT_OUTGOING:'), '[30, 99, 30, 40]');

    // Negative A: reading cleared NULL slot -> E_NULL (7), 0 side effects
    const negNull = compileOk(
      'row_neg_null.ns',
      `
        oluştur |Panel|: [10, 20].
        Panel_1_ >> Temizle.
        Panel_1_ >> Oku tut.
      `,
      'row_neg_null.app',
      [
        '--module', 'rowapp',
        '--reference', rowOpsLib.outPath,
        '--import', 'Oku', 'rowops', 'oku',
        '--import', 'Temizle', 'rowops', 'temizle',
      ]
    );
    const runNull = runVm('run', ['--lib', rowOpsLib.outPath, negNull.outPath]);
    assert.equal(runNull.status, 12, runNull.stdout + runNull.stderr);
    assert.match(runNull.stderr, /abi=E_NULL\(7\)/);
    assert.equal(runNull.stdout, '');

    // Negative B: dynamic out-of-bounds row replace -> runtime E_INDEX (8), 0 side effects
    const negIdx = compileOk(
      'row_neg_idx.ns',
      `
        oluştur |Panel|: [10, 20].
        I: 2, 3 >> Hesap.
        Panel_I_, 99 >> Değiştir.
      `,
      'row_neg_idx.app',
      [
        '--module', 'rowapp',
        '--reference', rowOpsLib.outPath,
        '--native-manifest', nativeManifest,
        '--import', 'Değiştir', 'rowops', 'değiştir',
        '--native-import', 'Hesap', 'demo', 'hesap',
      ]
    );
    const runIdx = runVm('run', [
      '--lib', rowOpsLib.outPath,
      '--native', `demo=${nativeSo}:${nativeSha256}`,
      negIdx.outPath,
    ]);
    assert.equal(runIdx.status, 12, runIdx.stdout + runIdx.stderr);
    assert.match(runIdx.stderr, /abi=E_INDEX\(8\)/);
    assert.equal(runIdx.stdout, '');
  });

  test('E2E-02-DESTROY | Native sil (DESTROY 0x15) + alias invalidation + missing Destroy grant', () => {
    destroyLib = compileOk('destroyops.ns', '', 'destroyops.nbl', [
      '--module', 'destroyops',
      '--export', 'yoket', '--export', 'konsolyoket',
      '--primitive', 'yoket=destroy:komut',
      '--primitive', 'konsolyoket=destroy:sys:konsol',
    ]);
    const libOps = parseSection(destroyLib.bytes, 7, 16).rows.map(r => r[0]);
    assert.ok(libOps.includes(0x15), 'destroyops.nbl must emit DESTROY (0x15)');
    verifyPackage(destroyLib.outPath);

    // Positive: invoke callable, destroy with native `sil` operator, continue cleanly
    const pos = compileOk(
      'destroy_pos.ns',
      `
        Fiil oluştur |g|: Tam Sayı x { 7 tut. }
        1 >> g.
        g'yi sil.
        100 tut.
      `,
      'destroy_pos.app',
      ['--module', 'dapp']
    );
    const posOps = parseSection(pos.bytes, 7, 16).rows.map(r => r[0]);
    assert.ok(posOps.includes(0x15), "g'yi sil. must emit DESTROY (0x15)");
    verifyPackage(pos.outPath);
    const runPos = runVm('run', [pos.outPath]);
    assert.equal(runPos.status, 0, runPos.stderr);
    assert.equal(extractLine(runPos.stdout, 'ROOT_OUTGOING:'), '[100]');
    assert.equal(extractLine(runPos.stdout, 'ROOT_INCOMING:'), '[7]');

    // Negative A: alias bound to gel becomes E_NULL immediately after DESTROY
    const negAlias = compileOk(
      'destroy_neg_alias.ns',
      `
        Fiil oluştur |gel|: Tam Sayı x { 7 tut. }
        oluştur |Ayna|.
        Ayna: gelmek.
        gel'i YokEt.
        Ayna'nın değeri tut.
      `,
      'destroy_neg_alias.app',
      [
        '--module', 'dapp',
        '--reference', destroyLib.outPath,
        '--import', 'YokEt', 'destroyops', 'yoket',
      ]
    );
    const runAlias = runVm('run', ['--lib', destroyLib.outPath, negAlias.outPath]);
    assert.equal(runAlias.status, 12, runAlias.stdout + runAlias.stderr);
    assert.match(runAlias.stderr, /abi=E_NULL\(7\)/);
    assert.equal(runAlias.stdout, '');

    // Negative B: HOST_REF without Destroy bit granted -> E_PERMISSION (6), 0 side effects
    const negGrant = compileOk(
      'destroy_neg_grant.ns',
      `Konsol'u KonsolYokEt.`,
      'destroy_neg_grant.app',
      [
        '--module', 'dapp',
        '--host-ref', 'Konsol', 'sys', 'konsol', '265', 'sys:konsol',
        '--reference', destroyLib.outPath,
        '--import', 'KonsolYokEt', 'destroyops', 'konsolyoket',
      ]
    );
    const runGrant = runVm('run', [
      '--lib', destroyLib.outPath,
      '--allow-policy', 'sys:konsol:11', // Access|Read|Configure (no Destroy bit 256)
      negGrant.outPath,
    ]);
    assert.equal(runGrant.status, 12, runGrant.stdout + runGrant.stderr);
    assert.match(runGrant.stderr, /abi=E_PERMISSION\(6\)/);
    assert.equal(runGrant.stdout, '');
  });

  test('E2E-03-TRUSTED-PRIMITIVES | APPEND (0x1D) & SET_PAYLOAD (0x1E) trusted .nbl only (pos + neg)', () => {
    // Negative A: compiler rejects APPEND / SET_PAYLOAD without --trusted-library
    const emptySrc = writeSource('untrusted.ns', '');
    for (const prim of ['ekle=append:sys:konsol,int', 'ata=set_payload:sys:konsol,int']) {
      const exp = prim.split('=')[0];
      const bad = compileRaw(emptySrc, join(workDir, `bad_${exp}.nbl`), [
        '--module', 'badlib', '--export', exp, '--primitive', prim,
      ]);
      assert.equal(bad.status, 1, bad.stderr);
      assert.match(bad.stderr, /E_EMIT_UNSUPPORTED/);
    }
    // Negative B: compiler rejects --trusted-library on .app output
    const badApp = compileRaw(writeSource('bad_app.ns', '1 tut.'), join(workDir, 'bad.app'), [
      '--module', 'badapp', '--trusted-library',
    ]);
    assert.equal(badApp.status, 2, badApp.stderr);
    assert.match(badApp.stderr, /E_USAGE/);

    // Positive: compile trusted .nbl and execute APPEND + SET_PAYLOAD on granted HOST_REF
    trustedLib = compileOk('trusted.ns', '', 'trusted.nbl', [
      '--module', 'trusted',
      '--trusted-library',
      '--export', 'ekle', '--export', 'ata',
      '--primitive', 'ekle=append:sys:konsol,int',
      '--primitive', 'ata=set_payload:sys:konsol,int',
    ]);
    const tOps = parseSection(trustedLib.bytes, 7, 16).rows.map(r => r[0]);
    assert.ok(tOps.includes(0x1d), 'trusted.nbl must emit APPEND (0x1D)');
    assert.ok(tOps.includes(0x1e), 'trusted.nbl must emit SET_PAYLOAD (0x1E)');
    verifyPackage(trustedLib.outPath);

    const pos = compileOk(
      'trusted_pos.ns',
      `
        Konsol'a 10 Ekle.
        Konsol'a 20 Ekle.
        Konsol'un değeri tut.
        Konsol'u 77 Ata.
        Konsol'un değeri tut.
      `,
      'trusted_pos.app',
      [
        '--module', 'tapp',
        '--host-ref', 'Konsol', 'sys', 'konsol', '15', 'sys:konsol',
        '--reference', trustedLib.outPath,
        '--import', 'Ekle', 'trusted', 'ekle',
        '--import', 'Ata', 'trusted', 'ata',
      ]
    );
    verifyPackage(pos.outPath, [trustedLib.outPath]);
    const runPos = runVm('run', [
      '--lib', trustedLib.outPath,
      '--allow-policy', 'sys:konsol:15',
      pos.outPath,
    ]);
    assert.equal(runPos.status, 0, runPos.stderr);
    assert.equal(extractLine(runPos.stdout, 'ROOT_OUTGOING:'), '[[10, 20], 77]');

    // Negative C: missing Transfer grant on APPEND -> E_PERMISSION (6), 0 side effects
    const negPerm = compileOk(
      'trusted_neg_perm.ns',
      `
        Konsol'a 10 Ekle.
        Konsol'un değeri tut.
      `,
      'trusted_neg_perm.app',
      [
        '--module', 'tapp',
        '--host-ref', 'Konsol', 'sys', 'konsol', '3', 'sys:konsol',
        '--reference', trustedLib.outPath,
        '--import', 'Ekle', 'trusted', 'ekle',
      ]
    );
    const runPerm = runVm('run', [
      '--lib', trustedLib.outPath,
      '--allow-policy', 'sys:konsol:3', // Access|Read only (no Transfer)
      negPerm.outPath,
    ]);
    assert.equal(runPerm.status, 12, runPerm.stdout + runPerm.stderr);
    assert.match(runPerm.stderr, /abi=E_PERMISSION\(6\)/);
    assert.equal(runPerm.stdout, '');
  });

  test('E2E-04-INNER-SELF-DESTINATION | PREP_INNER, CALL_INNER, SELF, DESTINATION (pos + neg)', () => {
    // Positive A: Pure NopenScript object inner verb reading bu'daki Panel'in değeri
    const posInner = compileOk(
      'inner_pos.ns',
      `
        oluştur |Ekran|: {
          oluştur |Panel|: 40.
          Fiil oluştur |yenile|: Tam Sayı Ek {
            (bu'daki Panel'in değeri + Ek) tut.
          }
        }
        (Ekran'dan 2 yenile) tut.
      `,
      'inner_pos.app',
      ['--module', 'innerapp']
    );
    const iOps = parseSection(posInner.bytes, 7, 16).rows.map(r => r[0]);
    assert.ok(iOps.includes(0x2b), 'must emit PREP_INNER (0x2B)');
    assert.ok(iOps.includes(0x43), 'must emit CALL_INNER (0x43)');
    assert.ok(iOps.includes(0x0d), 'must emit SELF (0x0D)');
    verifyPackage(posInner.outPath);
    const runInner = runVm('run', [posInner.outPath]);
    assert.equal(runInner.status, 0, runInner.stderr);
    assert.equal(extractLine(runInner.stdout, 'ROOT_OUTGOING:'), '[42]');

    // Positive B: Inner verb with DESTINATION (0x0F) forwarding to trusted APPEND
    const posDest = compileOk(
      'inner_dest_pos.ns',
      `
        oluştur |Ekran|: {
          oluştur |Panel|: 50.
          Fiil oluştur |aktar|: KonsolTipi hedef, Tam Sayı Ek {
            hedef'e (bu'daki Panel'in değeri + Ek) Ekle.
          }
        }
        Ekran'dan Konsol'a 8 aktar.
        Konsol'un değeri tut.
      `,
      'inner_dest_pos.app',
      [
        '--module', 'destapp',
        '--host-ref', 'Konsol', 'sys', 'konsol', '7', 'sys:konsol',
        '--nominal-type', 'KonsolTipi', 'sys:konsol',
        '--reference', trustedLib.outPath,
        '--import', 'Ekle', 'trusted', 'ekle',
      ]
    );
    const dOps = parseSection(posDest.bytes, 7, 16).rows.map(r => r[0]);
    assert.ok(dOps.includes(0x2b), 'must emit PREP_INNER (0x2B)');
    assert.ok(dOps.includes(0x43), 'must emit CALL_INNER (0x43)');
    assert.ok(dOps.includes(0x0d), 'must emit SELF (0x0D)');
    assert.ok(dOps.includes(0x0f), 'must emit DESTINATION (0x0F)');
    verifyPackage(posDest.outPath, [trustedLib.outPath]);
    const runDest = runVm('run', [
      '--lib', trustedLib.outPath,
      '--allow-policy', 'sys:konsol:7',
      posDest.outPath,
    ]);
    assert.equal(runDest.status, 0, runDest.stderr);
    assert.equal(extractLine(runDest.stdout, 'ROOT_OUTGOING:'), '[[58]]');

    // Negative A: bu outside receiver frame -> binder E_CONTEXT
    const badSelf = compileRaw(writeSource('bad_self.ns', "bu'nun değeri tut."), join(workDir, 'bad_self.app'), ['--module', 'innerapp']);
    assert.equal(badSelf.status, 1, badSelf.stderr);
    assert.match(badSelf.stderr, /E_CONTEXT/);

    // Negative B: destination without Transfer grant -> E_PERMISSION (6), 0 side effects
    const negDest = compileOk(
      'inner_dest_neg.ns',
      `
        oluştur |Ekran|: {
          oluştur |Panel|: 50.
          Fiil oluştur |aktar|: KonsolTipi hedef, Tam Sayı Ek {
            hedef'e (bu'daki Panel'in değeri + Ek) Ekle.
          }
        }
        Ekran'dan Konsol'a 8 aktar.
        Konsol'un değeri tut.
      `,
      'inner_dest_neg.app',
      [
        '--module', 'destapp',
        '--host-ref', 'Konsol', 'sys', 'konsol', '3', 'sys:konsol',
        '--nominal-type', 'KonsolTipi', 'sys:konsol',
        '--reference', trustedLib.outPath,
        '--import', 'Ekle', 'trusted', 'ekle',
      ]
    );
    const runNegDest = runVm('run', [
      '--lib', trustedLib.outPath,
      '--allow-policy', 'sys:konsol:3',
      negDest.outPath,
    ]);
    assert.equal(runNegDest.status, 12, runNegDest.stdout + runNegDest.stderr);
    assert.match(runNegDest.stderr, /abi=E_PERMISSION\(6\)/);
    assert.equal(runNegDest.stdout, '');
  });

  test('E2E-05-CALL-STATIC | CALL_STATIC (0x40) + capture-free Parent=NONE & rebind safety', () => {
    const pos = compileOk(
      'call_static_pos.ns',
      `
        Fiil oluştur |topla|: Tam Sayı a, Tam Sayı b {
          (a + b) tut.
        }
        19, 23 >> topla tut.
      `,
      'call_static_pos.app',
      ['--module', 'staticapp', '--optimize']
    );
    const funcs = parseSection(pos.bytes, 6, 40).rows;
    const ops = parseSection(pos.bytes, 7, 16).rows.map(r => r[0]);
    assert.equal(funcs[1][7], NONE, 'capture-free FUNC[1] lexicalParentFunc must be NONE');
    assert.equal(funcs[1][8], NONE, 'capture-free FUNC[1] captureSitePc must be NONE');
    assert.ok(ops.includes(0x40), 'must emit CALL_STATIC (0x40)');
    assert.ok(!ops.includes(0x42), 'should not fall back to CALL_REF for static non-rebound callable');
    verifyPackage(pos.outPath);
    const runPos = runVm('run', [pos.outPath]);
    assert.equal(runPos.status, 0, runPos.stderr);
    assert.equal(extractLine(runPos.stdout, 'ROOT_OUTGOING:'), '[42]');

    // Safety check: rebound callable stays CALL_REF (0x42) even with --optimize and executes rebound target
    const rebound = compileOk(
      'call_static_rebind.ns',
      `
        Fiil oluştur |f|: Tam Sayı x { (x + 1) tut. }
        Fiil oluştur |gel|: Tam Sayı x { (x + 10) tut. }
        f: gelmek.
        5 >> f tut.
      `,
      'call_static_rebind.app',
      ['--module', 'staticapp', '--optimize']
    );
    const rOps = parseSection(rebound.bytes, 7, 16).rows.map(r => r[0]);
    assert.ok(rOps.includes(0x42), 'rebound slot must retain CALL_REF (0x42)');
    verifyPackage(rebound.outPath);
    const runReb = runVm('run', [rebound.outPath]);
    assert.equal(runReb.status, 0, runReb.stderr);
    assert.equal(extractLine(runReb.stdout, 'ROOT_OUTGOING:'), '[15]');
  });

  test('E2E-06-GLOBAL-AND-POLICY | SEC 12 GLOBAL (0x05) + SEC 13 POLICY_REQUEST (0x0B) (pos + neg)', () => {
    // Positive A: unsorted --global inputs -> canonically sorted SEC 12 GLOBAL + relocated GLOBAL (0x05)
    const globApp = compileOk(
      'global_pos.ns',
      `
        Fiil oluştur |artır|: Tam Sayı Ek {
          Beta: Beta + Ek.
          Beta tut.
        }
        Alfa tut.
        Zebra tut.
        7 >> artır tut.
        Beta tut.
      `,
      'global_pos.app',
      [
        '--module', 'globapp', '--optimize',
        '--global', 'Zebra:int=100',
        '--global', 'Alfa:text=merhaba',
        '--global', 'Beta:int=23',
      ]
    );
    const strs = parseStrings(globApp.bytes);
    const globSec = parseSection(globApp.bytes, 12, 12).rows;
    assert.deepEqual(globSec.map(r => strs[r[0]]), ['alfa', 'beta', 'zebra'], 'SEC 12 GLOBAL must be canonically sorted');
    const gOps = parseSection(globApp.bytes, 7, 16).rows.map(r => r[0]);
    assert.ok(gOps.includes(0x05), 'must emit GLOBAL (0x05)');
    assert.ok(gOps.includes(0x40), 'global-only callable must promote to CALL_STATIC (0x40)');
    verifyPackage(globApp.outPath);
    const runGlob = runVm('run', [globApp.outPath]);
    assert.equal(runGlob.status, 0, runGlob.stderr);
    assert.equal(extractLine(runGlob.stdout, 'ROOT_OUTGOING:'), '["merhaba", 100, 30, 30]');

    // Positive B: GLOBAL state inside an .nbl library persists across CALL_IMPORT invocations
    const counterLib = compileOk(
      'counter_lib.ns',
      `
        Fiil oluştur |artır|: Tam Sayı Ek {
          Sayaç: Sayaç + Ek.
          Sayaç tut.
        }
      `,
      'counter_lib.nbl',
      ['--module', 'counterlib', '--export', 'artır', '--global', 'Sayaç:int=10']
    );
    verifyPackage(counterLib.outPath);
    const counterApp = compileOk(
      'counter_caller.ns',
      `
        5 >> artır tut.
        3 >> artır tut.
      `,
      'counter_caller.app',
      [
        '--module', 'countercaller',
        '--reference', counterLib.outPath,
        '--import', 'artır', 'counterlib', 'artır',
      ]
    );
    verifyPackage(counterApp.outPath, [counterLib.outPath]);
    const runCounter = runVm('run', ['--lib', counterLib.outPath, counterApp.outPath]);
    assert.equal(runCounter.status, 0, runCounter.stderr);
    assert.equal(extractLine(runCounter.stdout, 'ROOT_OUTGOING:'), '[15, 18]');

    // Positive C & Negative D: SEC 13 POLICY_REQUEST canonical sort + HOST_REF (0x0B) + default DENY
    const polApp = compileOk(
      'policy_pos.ns',
      `
        Konsol'a 5 Ekle.
        Konsol'un değeri tut.
        Ekran'ın değeri tut.
      `,
      'policy_pos.app',
      [
        '--module', 'polapp',
        '--host-ref', 'Konsol', 'sys', 'konsol', '7', 'sys:konsol',
        '--host-ref', 'Ekran', 'sys', '', '3', 'sys:ekran',
        '--reference', trustedLib.outPath,
        '--import', 'Ekle', 'trusted', 'ekle',
      ]
    );
    const pStrs = parseStrings(polApp.bytes);
    const polSec = parseSection(polApp.bytes, 13, 16).rows;
    assert.deepEqual(
      polSec.map(r => [pStrs[r[0]], pStrs[r[1]]]),
      [['sys', ''], ['sys', 'konsol']],
      'SEC 13 POLICY_REQUEST must be canonically sorted by (hostRoot, path)'
    );
    assert.ok(parseSection(polApp.bytes, 7, 16).rows.some(r => r[0] === 0x0b), 'must emit HOST_REF (0x0B)');
    verifyPackage(polApp.outPath, [trustedLib.outPath]);

    // Default DENY without --allow-policy -> E_PERMISSION (6), 0 side effects
    const runDeny = runVm('run', ['--lib', trustedLib.outPath, polApp.outPath]);
    assert.equal(runDeny.status, 12, runDeny.stdout + runDeny.stderr);
    assert.match(runDeny.stderr, /abi=E_PERMISSION\(6\)/);
    assert.equal(runDeny.stdout, '');

    // Granted with --allow-policy -> succeeds!
    const runAllow = runVm('run', [
      '--lib', trustedLib.outPath,
      '--allow-policy', 'sys::3',
      '--allow-policy', 'sys:konsol:7',
      polApp.outPath,
    ]);
    assert.equal(runAllow.status, 0, runAllow.stderr);
    assert.equal(extractLine(runAllow.stdout, 'ROOT_OUTGOING:'), '[[5], []]');

    // Negative E: invalid global constant rejected by compiler
    const badGlob = compileRaw(writeSource('bad_glob.ns', '1 tut.'), join(workDir, 'bad_glob.app'), [
      '--module', 'globapp', '--global', 'X:int=not_a_number',
    ]);
    assert.equal(badGlob.status, 2, badGlob.stderr);
    assert.match(badGlob.stderr, /E_USAGE/);
  });

  test('E2E-07-NBL-AND-NPM2-NATIVE | .nbl CALL_IMPORT + NPM2 native yazdır & row (pos + neg)', () => {
    const mathLib = compileOk(
      'mathlib.ns',
      'Fiil oluştur |katla|: Tam Sayı x { (x * 2) tut. }',
      'mathlib.nbl',
      ['--module', 'mathlib', '--export', 'katla']
    );
    verifyPackage(mathLib.outPath);

    const app = compileOk(
      'native_e2e.ns',
      `
        oluştur |Panel|: [10, 21].
        A: Panel_2_ >> RowDoubler.
        B: A >> katla.
        C: 4, 2 >> Hesap.
        D: "merhaba_e2e" >> Yazdır.
        A tut.
        B tut.
        (Panel'in değeri)_2_ tut.
        C tut.
        D tut.
      `,
      'native_e2e.app',
      [
        '--module', 'nativee2e',
        '--reference', mathLib.outPath,
        '--native-manifest', nativeManifest,
        '--import', 'katla', 'mathlib', 'katla',
        '--native-import', 'RowDoubler', 'demo', 'row',
        '--native-import', 'Hesap', 'demo', 'hesap',
        '--native-import', 'Yazdır', 'demo', 'yazdır',
      ]
    );
    const code = parseSection(app.bytes, 7, 16).rows;
    assert.equal(code.filter(r => r[0] === 0x41).length, 4, 'must emit 4 CALL_IMPORT instructions');
    assert.ok(code.some(r => r[0] === 0x27), 'must emit MAKE_ROW_ARG for demo.row');
    verifyPackage(app.outPath, [mathLib.outPath]);

    // Positive: run with allowlisted .so SHA-256 + .nbl
    const runOk = runVm('run', [
      '--lib', mathLib.outPath,
      '--native', `demo=${nativeSo}:${nativeSha256}`,
      app.outPath,
    ]);
    assert.equal(runOk.status, 0, runOk.stderr);
    assert.equal(extractLine(runOk.stdout, 'ROOT_OUTGOING:'), '[42, 84, 42, 402, "LOG:merhaba_e2e"]');

    // Negative: unallowlisted native provider -> E_PERMISSION (6), 0 side effects
    const runDeny = runVm('run', ['--lib', mathLib.outPath, app.outPath]);
    assert.equal(runDeny.status, 12, runDeny.stdout + runDeny.stderr);
    assert.match(runDeny.stderr, /abi=E_PERMISSION\(6\)/);
    assert.equal(runDeny.stdout, '');
  });

  console.log(`E2E_SUMMARY: PASS=${passed} FAIL=${failed} TOTAL=${passed + failed}`);
  if (failed !== 0) process.exit(1);
} finally {
  rmSync(workDir, { recursive: true, force: true });
}
