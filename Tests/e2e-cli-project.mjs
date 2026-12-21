// NS-COMPILER-1.0 Block C: One-Command Project CLI (`new`, `build`, `run`) + nopen.project.json E2E Suite
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs';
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
  test('CLI-01-NEW-BUILD-RUN | nopen new -> nopen.project.json layout -> build -> run', () => {
    const projDir = join(workDir, 'merhaba');
    const created = runNopen(['new', 'merhaba']);
    assert.equal(created.status, 0, created.stderr);

    // Verify standard Nopen Editor-compatible layout
    assert.ok(existsSync(join(projDir, 'nopen.project.json')), 'missing nopen.project.json');
    assert.ok(existsSync(join(projDir, 'src', 'main.ns')), 'missing src/main.ns');
    assert.ok(statSync(join(projDir, 'libs')).isDirectory(), 'missing libs/');
    assert.ok(statSync(join(projDir, 'assets')).isDirectory(), 'missing assets/');
    assert.ok(statSync(join(projDir, 'build')).isDirectory(), 'missing build/');

    const manifest = JSON.parse(readFileSync(join(projDir, 'nopen.project.json'), 'utf8'));
    assert.equal(manifest.name, 'merhaba');
    assert.equal(manifest.lang, 'v0.7');
    assert.equal(manifest.entry, 'src/main.ns');
    assert.equal(manifest.libsDir, 'libs');
    assert.equal(manifest.assetsDir, 'assets');
    assert.equal(manifest.outDir, 'build');
    assert.deepEqual(manifest.policies, []);

    const built = runNopen(['build', projDir]);
    assert.equal(built.status, 0, built.stderr);
    const buildInfo = JSON.parse(built.stdout);
    assert.equal(buildInfo.project, 'merhaba');
    assert.equal(buildInfo.lang, 'v0.7');
    assert.ok(existsSync(buildInfo.app), 'compiled .app missing in build/');

    const ran = runNopen(['run', projDir]);
    assert.equal(ran.status, 0, ran.stderr);
    assert.equal(extractLine(ran.stdout, 'ROOT_OUTGOING:'), '[42, "Merhaba NopenScript v0.7"]');
  });

  test('CLI-02-LIBS-AND-NATIVE-HELPERS | libs/*.ns -> .nbl + demo.sayı_yazdır + demo.yazıya_çevir + Konsol\'a yazdır', () => {
    const projDir = join(workDir, 'hesapproj');
    const created = runNopen(['new', 'hesapproj']);
    assert.equal(created.status, 0, created.stderr);

    // Add a library under libs/
    writeFileSync(
      join(projDir, 'libs', 'matematik.ns'),
      'oluştur |Kare|: Tam Sayı x { (x * x) tut. }\n',
      'utf8'
    );

    // Enable console policy in nopen.project.json
    const manifestPath = join(projDir, 'nopen.project.json');
    const manifest = JSON.parse(readFileSync(manifestPath, 'utf8'));
    manifest.policies = ['sys:konsol:7'];
    writeFileSync(manifestPath, JSON.stringify(manifest, null, 2) + '\n', 'utf8');

    // Use library import + std_native helpers (yazıyaçevir, sayıyazdır, yazdır)
    writeFileSync(
      join(projDir, 'src', 'main.ns'),
      `
        Sonuc: Kare(6).
        Metin: YazıyaÇevir(Sonuc).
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

    const ran = runNopen(['run'], projDir);
    assert.equal(ran.status, 0, ran.stderr);
    assert.equal(extractLine(ran.stdout, 'ROOT_OUTGOING:'), '[36, "36"]');
    assert.match(extractLine(ran.stdout, 'ROOT_INCOMING:'), /"LOG:36"/);
  });

  test('CLI-03-NEGATIVE-DUPLICATE-NEW | Refuses overwriting an existing nopen.project.json', () => {
    const dup = runNopen(['new', 'merhaba']);
    assert.equal(dup.status, 1);
    assert.match(dup.stderr, /E_IO/);
  });

  console.log(`CLI_E2E_SUMMARY: PASS=${passed} FAIL=${failed} TOTAL=${passed + failed}`);
  if (failed !== 0) process.exit(1);
} finally {
  rmSync(workDir, { recursive: true, force: true });
}
