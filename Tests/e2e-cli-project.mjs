// One-Command Project CLI (`new`, `build`, `run`) + nopen.project.json + .nst Table & Security E2E Suite
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, statSync, symlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';

const compilerDll = resolve(process.argv[2] ?? 'Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const runtimeBin = resolve(process.argv[3] ?? 'Runtime/build/nopen-runtime');
const nativeSo = resolve(process.argv[4] ?? 'Runtime/build/libnopen_std_native.so');
const nativeManifest = resolve(process.argv[5] ?? 'Runtime/fixtures/std_native.npm2');

const workDir = mkdtempSync(join(tmpdir(), 'nopen-e2e-cli-project-'));

let passed = 0;
let failed = 0;

function runNopen(args, cwd = workDir) {
  const p = spawnSync('dotnet', [compilerDll, ...args], {
    cwd,
    encoding: 'utf8',
    timeout: 60_000,
    maxBuffer: 16 * 1024 * 1024,
    env: {
      ...process.env,
      NOPEN_RUNTIME_BIN: runtimeBin,
      NOPEN_STD_NATIVE_LIB: nativeSo,
      NOPEN_STD_NATIVE_MANIFEST: nativeManifest,
    },
  });
  assert.ifError(p.error);
  return p;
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
  test('CLI-01-NEW-BUILD-RUN | nopen new creates empty nopen.nst + table field -> build -> run', () => {
    const projDir = join(workDir, 'merhaba');
    const created = runNopen(['new', 'merhaba']);
    assert.equal(created.status, 0, created.stderr);

    // Verify standard Nopen Editor-compatible layout including empty nopen.nst
    assert.ok(existsSync(join(projDir, 'nopen.project.json')), 'missing nopen.project.json');
    assert.ok(existsSync(join(projDir, 'nopen.nst')), 'missing empty nopen.nst');
    assert.equal(readFileSync(join(projDir, 'nopen.nst'), 'utf8'), '', 'nopen.nst must start empty');
    assert.ok(existsSync(join(projDir, 'src', 'main.ns')), 'missing src/main.ns');
    assert.ok(statSync(join(projDir, 'libs')).isDirectory(), 'missing libs/');
    assert.ok(statSync(join(projDir, 'assets')).isDirectory(), 'missing assets/');
    assert.ok(statSync(join(projDir, 'build')).isDirectory(), 'missing build/');

    const manifest = JSON.parse(readFileSync(join(projDir, 'nopen.project.json'), 'utf8'));
    assert.equal(manifest.name, 'merhaba');
    assert.equal(manifest.entry, 'src/main.ns');
    assert.equal(manifest.table, 'nopen.nst');
    assert.equal(manifest.libsDir, 'libs');
    assert.equal(manifest.assetsDir, 'assets');
    assert.equal(manifest.outDir, 'build');
    assert.deepEqual(manifest.policies, []);

    const built = runNopen(['build', projDir]);
    assert.equal(built.status, 0, built.stderr);
    const buildInfo = JSON.parse(built.stdout);
    assert.equal(buildInfo.project, 'merhaba');
    assert.equal(buildInfo.table, 'nopen.nst');
    assert.ok(existsSync(buildInfo.app), 'compiled .app missing in build/');

    const ran = runNopen(['run', projDir]);
    assert.equal(ran.status, 0, ran.stderr);
    assert.equal(extractLine(ran.stdout, 'ROOT_OUTGOING:'), '[42, "Merhaba NopenScript"]');

    // Existing nopen.project.json with legacy "lang": "v0.7" (and missing nopen.nst) builds cleanly
    rmSync(join(projDir, 'nopen.nst'));
    writeFileSync(
      join(projDir, 'nopen.project.json'),
      JSON.stringify({ ...manifest, lang: 'v0.7' }, null, 2) + '\n',
      'utf8'
    );
    const legacyOk = runNopen(['build', projDir]);
    assert.equal(legacyOk.status, 0, legacyOk.stderr);

    // Removed "lang": "v6.0" is rejected cleanly
    writeFileSync(
      join(projDir, 'nopen.project.json'),
      JSON.stringify({ ...manifest, lang: 'v6.0' }, null, 2) + '\n',
      'utf8'
    );
    const v6Denied = runNopen(['build', projDir]);
    assert.equal(v6Denied.status, 2, v6Denied.stderr);
    assert.match(v6Denied.stderr, /E_USAGE/);
  });

  test('CLI-02-LIBS-AND-POLICY-GATING | libs/*.ns + explicit manifest policy opt-in (--allow-manifest-policies / --allow-policy)', () => {
    const projDir = join(workDir, 'hesapproj');
    const created = runNopen(['new', 'hesapproj']);
    assert.equal(created.status, 0, created.stderr);

    // Add a library under libs/
    writeFileSync(
      join(projDir, 'libs', 'matematik.ns'),
      'oluştur |Kare|: Tam Sayı x { (x * x) tut. }\n',
      'utf8'
    );

    // Declare console policy in nopen.project.json
    const manifestPath = join(projDir, 'nopen.project.json');
    const manifest = JSON.parse(readFileSync(manifestPath, 'utf8'));
    manifest.policies = ['sys:konsol:7'];
    writeFileSync(manifestPath, JSON.stringify(manifest, null, 2) + '\n', 'utf8');

    // Use library import + std_native helpers (yazıyaçevir, sayıyazdır, yazdır)
    writeFileSync(
      join(projDir, 'src', 'main.ns'),
      `
        Sonuc: 6 >> Kare.
        Metin: Sonuc >> YazıyaÇevir.
        Sonuc tut.
        Metin tut.
        Konsol'a Sonuc SayıYazdır.
        Konsol'a Metin yazdır.
      `,
      'utf8'
    );

    const built = runNopen(['build'], projDir);
    assert.equal(built.status, 0, built.stderr);
    const buildInfo = JSON.parse(built.stdout);
    assert.equal(buildInfo.libs.length, 1, 'must compile libs/matematik.ns into build/matematik.nbl');
    assert.ok(buildInfo.libs[0].endsWith('matematik.nbl'), buildInfo.libs[0]);
    assert.equal(buildInfo.usesStdNative, true);

    // Running without explicit policy opt-in MUST fail with E_PERMISSION
    const denied = runNopen(['run'], projDir);
    assert.notEqual(denied.status, 0, 'nopen run must not silently grant manifest policies');
    assert.match(denied.stderr, /E_PERMISSION/);
    assert.match(denied.stderr, /--allow-manifest-policies/);

    // Explicit --allow-manifest-policies succeeds
    const ranAll = runNopen(['run', '--allow-manifest-policies'], projDir);
    assert.equal(ranAll.status, 0, ranAll.stderr);
    assert.equal(extractLine(ranAll.stdout, 'ROOT_OUTGOING:'), '[36, "36"]');
    assert.match(extractLine(ranAll.stdout, 'ROOT_INCOMING:'), /"LOG:36"/);

    // Explicit individual --allow-policy succeeds
    const ranOne = runNopen(['run', '--allow-policy', 'sys:konsol:7'], projDir);
    assert.equal(ranOne.status, 0, ranOne.stderr);
    assert.equal(extractLine(ranOne.stdout, 'ROOT_OUTGOING:'), '[36, "36"]');
    assert.match(extractLine(ranOne.stdout, 'ROOT_INCOMING:'), /"LOG:36"/);
  });

  test('CLI-03-NST-PROJECT-NWAY | Project nopen.nst works across libs/*.ns and src/main.ns + collision error', () => {
    const projDir = join(workDir, 'nstproj');
    assert.equal(runNopen(['new', 'nstproj']).status, 0);

    writeFileSync(
      join(projDir, 'nopen.nst'),
      `
        # Proje operatör tablosu
        oluştur create
        oluştur yap
        fiil func
        sil destroy
        tut return
      `,
      'utf8'
    );

    writeFileSync(
      join(projDir, 'libs', 'yardim.ns'),
      'create |UcKat|: Tam Sayı x { (x * 3) return. }\n',
      'utf8'
    );

    writeFileSync(
      join(projDir, 'src', 'main.ns'),
      `
        oluştur |SayacA|: 5.
        yap |Oda|: {
          Deger: 10.
          func create |Artir|: {
            bu'daki Deger: bu'daki Deger + 2.
          }
        }
        Oda'yı Artir.
        Sonuc: (SayacA'nın değeri >> UcKat) + Oda'daki Deger.
        SayacA'yı destroy.
        Oda'yı sil.
        Sonuc return.
      `,
      'utf8'
    );

    const ran = runNopen(['run', projDir]);
    assert.equal(ran.status, 0, ran.stderr);
    // UcKat(5)=15 + Oda.Deger(12) = 27
    assert.equal(extractLine(ran.stdout, 'ROOT_OUTGOING:'), '[27]');

    // Collision inside project nopen.nst -> exact error message
    writeFileSync(join(projDir, 'nopen.nst'), 'oluştur create\ntut create\n', 'utf8');
    const col = runNopen(['build', projDir]);
    assert.equal(col.status, 1, col.stderr);
    assert.ok(col.stderr.includes('İki aynı operatör adı bulunamaz'), col.stderr);
  });

  test('CLI-04-NEGATIVE-DUPLICATE-NEW | Refuses overwriting an existing nopen.project.json', () => {
    const dup = runNopen(['new', 'merhaba']);
    assert.equal(dup.status, 1);
    assert.match(dup.stderr, /E_IO/);
  });

  test('CLI-05-NEG-PATH-TRAVERSAL | Rejects outDir/entry/libsDir/assetsDir/table traversal, absolute paths, and unsafe name without touching victim files', () => {
    const projDir = join(workDir, 'travproj');
    assert.equal(runNopen(['new', 'travproj']).status, 0);

    const victimDir = join(workDir, 'victim');
    mkdirSync(victimDir, { recursive: true });
    const victimApp = join(victimDir, 'travproj.app');
    const sentinel = 'DO-NOT-OVERWRITE-SENTINEL';
    writeFileSync(victimApp, sentinel, 'utf8');

    const outsideSource = join(workDir, 'outside.ns');
    writeFileSync(outsideSource, '999 tut.\n', 'utf8');

    const evilTable = join(workDir, 'evil.nst');
    writeFileSync(evilTable, 'oluştur create\n', 'utf8');

    const manifestPath = join(projDir, 'nopen.project.json');
    const baseManifest = JSON.parse(readFileSync(manifestPath, 'utf8'));

    // 1. outDir: "../victim"
    writeFileSync(manifestPath, JSON.stringify({ ...baseManifest, outDir: '../victim' }, null, 2) + '\n', 'utf8');
    let res = runNopen(['build', projDir]);
    assert.notEqual(res.status, 0, 'outDir ../victim must be rejected');
    assert.match(res.stderr, /E_SECURITY/);
    assert.equal(readFileSync(victimApp, 'utf8'), sentinel, 'victim file must not be modified');

    // 2. Absolute outDir
    writeFileSync(manifestPath, JSON.stringify({ ...baseManifest, outDir: victimDir }, null, 2) + '\n', 'utf8');
    res = runNopen(['build', projDir]);
    assert.notEqual(res.status, 0, 'absolute outDir must be rejected');
    assert.match(res.stderr, /E_SECURITY/);
    assert.equal(readFileSync(victimApp, 'utf8'), sentinel, 'victim file must not be modified');

    // 3. entry: "../outside.ns"
    writeFileSync(manifestPath, JSON.stringify({ ...baseManifest, entry: '../outside.ns' }, null, 2) + '\n', 'utf8');
    res = runNopen(['build', projDir]);
    assert.notEqual(res.status, 0, 'entry ../outside.ns must be rejected');
    assert.match(res.stderr, /E_SECURITY/);

    // 4. Absolute entry
    writeFileSync(manifestPath, JSON.stringify({ ...baseManifest, entry: outsideSource }, null, 2) + '\n', 'utf8');
    res = runNopen(['build', projDir]);
    assert.notEqual(res.status, 0, 'absolute entry must be rejected');
    assert.match(res.stderr, /E_SECURITY/);

    // 5. libsDir / assetsDir traversal
    writeFileSync(manifestPath, JSON.stringify({ ...baseManifest, libsDir: '../victim' }, null, 2) + '\n', 'utf8');
    res = runNopen(['build', projDir]);
    assert.notEqual(res.status, 0, 'libsDir ../victim must be rejected');
    assert.match(res.stderr, /E_SECURITY/);

    writeFileSync(manifestPath, JSON.stringify({ ...baseManifest, assetsDir: '../victim' }, null, 2) + '\n', 'utf8');
    res = runNopen(['build', projDir]);
    assert.notEqual(res.status, 0, 'assetsDir ../victim must be rejected');
    assert.match(res.stderr, /E_SECURITY/);

    // 6. table: "../evil.nst" traversal and absolute path table
    writeFileSync(manifestPath, JSON.stringify({ ...baseManifest, table: '../evil.nst' }, null, 2) + '\n', 'utf8');
    res = runNopen(['build', projDir]);
    assert.notEqual(res.status, 0, 'table ../evil.nst must be rejected');
    assert.match(res.stderr, /E_SECURITY/);

    writeFileSync(manifestPath, JSON.stringify({ ...baseManifest, table: evilTable }, null, 2) + '\n', 'utf8');
    res = runNopen(['build', projDir]);
    assert.notEqual(res.status, 0, 'absolute table path must be rejected');
    assert.match(res.stderr, /E_SECURITY/);

    // 7. name: "../evil" and path separators
    const evilApp = join(workDir, 'evil.app');
    writeFileSync(evilApp, sentinel, 'utf8');
    writeFileSync(manifestPath, JSON.stringify({ ...baseManifest, name: '../evil' }, null, 2) + '\n', 'utf8');
    res = runNopen(['build', projDir]);
    assert.notEqual(res.status, 0, 'name ../evil must be rejected');
    assert.match(res.stderr, /E_SECURITY/);
    assert.equal(readFileSync(evilApp, 'utf8'), sentinel, 'outside evil.app must not be modified');

    writeFileSync(manifestPath, JSON.stringify({ ...baseManifest, name: 'bad\\name' }, null, 2) + '\n', 'utf8');
    res = runNopen(['build', projDir]);
    assert.notEqual(res.status, 0, 'name with backslash must be rejected');
    assert.match(res.stderr, /E_SECURITY/);
  });

  if (process.platform !== 'win32') {
    test('CLI-06-NEG-SYMLINK-ESCAPE | Rejects outDir, entry, table, libs/, and output file symlinks pointing outside project', () => {
      const projDir = join(workDir, 'symproj');
      assert.equal(runNopen(['new', 'symproj']).status, 0);

      const symVictimDir = join(workDir, 'sym_victim');
      mkdirSync(symVictimDir, { recursive: true });
      const symVictimApp = join(symVictimDir, 'symproj.app');
      const sentinel = 'SYMLINK-VICTIM-UNCHANGED';
      writeFileSync(symVictimApp, sentinel, 'utf8');

      const outsideLib = join(workDir, 'outside_lib.ns');
      writeFileSync(outsideLib, 'oluştur |Gizli|: Tam Sayı x { (x + 1) tut. }\n', 'utf8');
      const outsideEntry = join(workDir, 'outside_entry.ns');
      writeFileSync(outsideEntry, '123 tut.\n', 'utf8');
      const outsideTable = join(workDir, 'outside_table.nst');
      writeFileSync(outsideTable, 'oluştur create\n', 'utf8');

      const manifestPath = join(projDir, 'nopen.project.json');
      const baseManifest = JSON.parse(readFileSync(manifestPath, 'utf8'));

      // 1. Symlink outDir -> ../sym_victim
      symlinkSync(symVictimDir, join(projDir, 'out_link'));
      writeFileSync(manifestPath, JSON.stringify({ ...baseManifest, outDir: 'out_link' }, null, 2) + '\n', 'utf8');
      let res = runNopen(['build', projDir]);
      assert.notEqual(res.status, 0, 'symlink outDir outside project must be rejected');
      assert.match(res.stderr, /E_SECURITY/);
      assert.equal(readFileSync(symVictimApp, 'utf8'), sentinel, 'symlink victim file must not be modified');

      // 2. Symlink entry -> ../../outside_entry.ns
      symlinkSync(outsideEntry, join(projDir, 'src', 'link_entry.ns'));
      writeFileSync(manifestPath, JSON.stringify({ ...baseManifest, entry: 'src/link_entry.ns' }, null, 2) + '\n', 'utf8');
      res = runNopen(['build', projDir]);
      assert.notEqual(res.status, 0, 'symlink entry outside project must be rejected');
      assert.match(res.stderr, /E_SECURITY/);

      // 3. Symlink table -> ../outside_table.nst
      symlinkSync(outsideTable, join(projDir, 'evil_link.nst'));
      writeFileSync(manifestPath, JSON.stringify({ ...baseManifest, table: 'evil_link.nst' }, null, 2) + '\n', 'utf8');
      res = runNopen(['build', projDir]);
      assert.notEqual(res.status, 0, 'symlink table outside project must be rejected');
      assert.match(res.stderr, /E_SECURITY/);

      // 4. Symlink in libs/ -> ../../outside_lib.ns
      writeFileSync(manifestPath, JSON.stringify(baseManifest, null, 2) + '\n', 'utf8');
      const libLink = join(projDir, 'libs', 'escape.ns');
      symlinkSync(outsideLib, libLink);
      res = runNopen(['build', projDir]);
      assert.notEqual(res.status, 0, 'symlink inside libs/ pointing outside project must be rejected');
      assert.match(res.stderr, /E_SECURITY/);
      rmSync(libLink);

      // 5. Symlink output file build/symproj.app -> ../sym_victim/symproj.app
      const outFileLink = join(projDir, 'build', 'symproj.app');
      symlinkSync(symVictimApp, outFileLink);
      res = runNopen(['build', projDir]);
      assert.notEqual(res.status, 0, 'symlink output file must be rejected');
      assert.match(res.stderr, /E_SECURITY/);
      assert.equal(readFileSync(symVictimApp, 'utf8'), sentinel, 'symlink target must not be modified');
    });
  }

  test('CLI-07-BAS-NO-NEWLINE | Built-in lowercase bas prints immediately without auto-newline', () => {
    const projDir = join(workDir, 'basproj');
    assert.equal(runNopen(['new', 'basproj']).status, 0);
    writeFileSync(
      join(projDir, 'src', 'main.ns'),
      '"Merhaba " >> bas.\n"Dünya" >> bas.\n',
      'utf8'
    );
    const ran = runNopen(['run', projDir]);
    assert.equal(ran.status, 0, ran.stderr);
    assert.ok(ran.stdout.startsWith('Merhaba DünyaRUN_OK:'), `Expected no auto-newline after bas, got:\n${ran.stdout}`);
  });

  console.log(`CLI_E2E_SUMMARY: PASS=${passed} FAIL=${failed} TOTAL=${passed + failed}`);
  if (failed !== 0) process.exit(1);
} finally {
  rmSync(workDir, { recursive: true, force: true });
}
