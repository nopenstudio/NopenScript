// Unified NopenScript (.ns standard) + sil operator + .nst table -> C11 Runtime (nopen-runtime) E2E Suite
// Compiles genuine .ns sources directly (no --lang, no .ns7) into real .app/.nbl packages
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

const workDir = mkdtempSync(join(tmpdir(), 'nopen-e2e-standard-runtime-'));
const nativeSha256 = createHash('sha256').update(readFileSync(nativeSo)).digest('hex');

let passed = 0;
let failed = 0;

function writeSource(name, text) {
  const path = join(workDir, name);
  writeFileSync(path, text, 'utf8');
  return path;
}

function runCompiler(cmd, sourcePath, extraArgs = []) {
  const p = spawnSync('dotnet', [compilerDll, cmd, sourcePath, ...extraArgs], {
    encoding: 'utf8',
    timeout: 60_000,
    maxBuffer: 16 * 1024 * 1024,
  });
  assert.ifError(p.error);
  return p;
}

function compileStandard(sourceName, sourceText, outName, extraArgs = [], { allowWarnings = false } = {}) {
  const srcPath = writeSource(sourceName, sourceText);
  const outPath = join(workDir, outName);
  const lint = allowWarnings ? [] : ['--katı'];
  const args = ['-o', outPath, ...extraArgs, ...lint];
  const p = runCompiler('compile', srcPath, args);
  assert.equal(p.status, 0, `compile failed for ${sourceName}:\n${p.stderr}`);
  if (!allowWarnings) {
    assert.equal(p.stderr, '', `Unexpected compiler stderr/warnings for ${sourceName}:\n${p.stderr}`);
  }
  const bytes = readFileSync(outPath);
  // Deterministic reproducibility check
  const twinPath = join(workDir, `twin_${outName}`);
  const p2 = runCompiler('compile', srcPath, ['-o', twinPath, ...extraArgs, ...lint]);
  assert.equal(p2.status, 0, p2.stderr);
  assert.deepEqual(readFileSync(twinPath), bytes, `Non-deterministic output for ${outName}`);
  return { srcPath, outPath, bytes, stderr: p.stderr };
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

function parseCodeOps(bytes) {
  const p = 48 + (7 - 1) * 32;
  assert.equal(bytes.readUInt16LE(p), 7);
  const count = bytes.readUInt32LE(p + 4);
  const start = Number(bytes.readBigUInt64LE(p + 8));
  const length = Number(bytes.readBigUInt64LE(p + 16));
  const data = bytes.subarray(start, start + length);
  return Array.from({ length: count }, (_, i) => data.readUInt32LE(i * 16));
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
  test('STD-01-HESAP-MAKINESI | Kalıcı Hesap, Ek Bakiye, topla/böl, Doğru/Yanlış, tekrarla, NPM2 yazdır', () => {
    const src = `
      // Kalıcı Hesap nesnesi ve tek değerli Ek Bakiye (tekrarla döngüsünde sıfırlanmaz)
      oluştur |Hesap|: {
        Sonuç: 0.
        Adım: 0.
        Rapor: "hesap_tamam".
      }
      oluştur |Ek Bakiye|: 10.

      // İsimli parametreli fonksiyonlar + geriye uyumlu 1. Parametre fonksiyonu + esnek tut
      Fiil oluştur |topla|: Tam Sayı a, Tam Sayı b {
        (a + b) tut.
      }
      Fiil oluştur |böl|: Tam Sayı a, Tam Sayı b {
        b = 0 ise {
          0 tut.
        }
        b = 0 değil ise {
          (a / b)'yi tut.
        }
      }
      Fiil oluştur |fark|: Tam Sayı, Tam Sayı {
        (1. Parametre - 2. Parametre) tut.
      }

      Devam: Doğru.
      Hesap'taki Adım: Hesap'taki Adım + 1.
      Hesap'taki Sonuç: Hesap'taki Sonuç, Ek Bakiye'nin değeri >> topla.
      Ek Bakiye: Ek Bakiye'nin değeri + 5.
      Hesap'taki Adım = 3 ise {
        Devam: Yanlış.
      }
      Devam ise tekrarla.

      // 3 adım sonunda: Ek Bakiye: 10+15+20 = 45 (Sonuç), Ek Bakiye=25
      Devam değil ise {
        Bölüm: Hesap'taki Sonuç, 5 >> böl.
        Sıfıra Bölüm: Hesap'taki Sonuç, 0 >> böl.
        Fark Sonucu: Bölüm, 2 >> fark.
        Vergi Oranı: 1.5 + 2.5.
        Bayt Kodu: 0x2A.
        Veriler: [10, 20].

        Hesap'taki Sonuç tut.
        Ek Bakiye'nin değeri tut.
        Bölüm tut.
        Sıfıra Bölüm tut.
        Fark Sonucu tut.
        Vergi Oranı tut.
        Bayt Kodu tut.
        Veriler tut.
        Konsol'a (Hesap'taki Rapor) yaz.
      }
    `;

    const built = compileStandard('hesap_makinesi.ns', src, 'hesap_makinesi.app', [
      '--module', 'hesapapp',
      '--optimize',
      '--native-manifest', nativeManifest,
      '--native-import', 'yaz', 'demo', 'yazdır',
      '--host-ref', 'Konsol', 'sys', 'konsol', '7', 'sys:konsol',
    ]);

    const ops = parseCodeOps(built.bytes);
    assert.ok(ops.includes(0x40), 'topla/böl/fark must emit CALL_STATIC (0x40)');
    assert.ok(ops.includes(0x41), "Konsol'a ... yazdır must emit CALL_IMPORT (0x41)");
    assert.ok(ops.includes(0x0b), 'Konsol host ref must emit HOST_REF (0x0B)');
    assert.ok(ops.includes(0x32), 'tekrarla must emit REPEAT_MARK (0x32)');
    verifyPackage(built.outPath);

    const run = runVm('run', [
      '--native', `demo=${nativeSo}:${nativeSha256}`,
      '--allow-policy', 'sys:konsol:7',
      built.outPath,
    ]);
    assert.equal(run.status, 0, run.stderr);
    assert.equal(extractLine(run.stdout, 'ROOT_OUTGOING:'), '[45, 25, 9, 0, 7, 4, 0x2a, [10, 20]]');
    assert.match(extractLine(run.stdout, 'ROOT_INCOMING:'), /"LOG:hesap_tamam"/);

    // Verify removed --lang option is rejected with E_USAGE
    const badLang = runCompiler('validate', built.srcPath, ['--lang', 'v6.0']);
    assert.equal(badLang.status, 2, badLang.stderr);
    assert.match(badLang.stderr, /E_USAGE/);
  });

  test('STD-02-NOPEN-SHELL | Oturum iç fiilleri (Fiil oluştur yardım/kapat), CALL_INNER, SELF, temiz döngü çıkışı', () => {
    const src = `
      oluştur |Oturum|: {
        Açık: Doğru.
        Komut Puansi: 0.
        Son Mesaj: "basladi".

        Fiil oluştur |yardım|: {
          bu'daki Komut Puansi: bu'daki Komut Puansi + 1.
          bu'daki Son Mesaj: "yardim_gosterildi".
        }

        Fiil oluştur |kapat|: {
          bu'daki Komut Puansi: bu'daki Komut Puansi + 1.
          bu'daki Son Mesaj: "oturum_kapandi".
          bu'daki Açık: Yanlış.
        }
      }

      {
        Adım: Oturum'daki Komut Puansi.
        Adım = 0 ise {
          Oturum'u yardım.
        }
        Adım = 1 ise {
          Oturum'u kapat.
        }
        Oturum'daki Açık ise tekrarla.
      }

      Oturum'daki Komut Puansi tut.
      Oturum'daki Açık tut.
      Oturum'daki Son Mesaj tut.
      Konsol'a (Oturum'daki Son Mesaj) yaz.
    `;

    const built = compileStandard('nopen_shell.ns', src, 'nopen_shell.app', [
      '--module', 'shellapp',
      '--native-manifest', nativeManifest,
      '--native-import', 'yaz', 'demo', 'yazdır',
      '--host-ref', 'Konsol', 'sys', 'konsol', '7', 'sys:konsol',
    ]);

    const ops = parseCodeOps(built.bytes);
    assert.ok(ops.includes(0x2b), "Oturum'u yardım/kapat must emit PREP_INNER (0x2B)");
    assert.ok(ops.includes(0x43), "Oturum'u yardım/kapat must emit CALL_INNER (0x43)");
    assert.ok(ops.includes(0x0d), "bu'daki inside inner verbs must emit SELF (0x0D)");
    assert.ok(ops.includes(0x32), 'loop block must emit REPEAT_MARK (0x32)');
    verifyPackage(built.outPath);

    const run = runVm('run', [
      '--native', `demo=${nativeSo}:${nativeSha256}`,
      '--allow-policy', 'sys:konsol:7',
      built.outPath,
    ]);
    assert.equal(run.status, 0, run.stderr);
    assert.equal(extractLine(run.stdout, 'ROOT_OUTGOING:'), '[2, 0, "oturum_kapandi"]');
    assert.match(extractLine(run.stdout, 'ROOT_INCOMING:'), /"LOG:oturum_kapandi"/);
  });

  test("STD-03-TURKCE-ADLAR-VE-SIL | Boşluklu Türkçe adlar + Panel'i sil. (DESTROY 0x15) + yıkım sonrası erişim reddi + eski yok et reddi", () => {
    const posSrc = `
      Toplam Puan: 10.
      Çalışma Ölçütü: 5.
      Kullanıcı Adı: "Öğrenci Şükrü".
      Toplam Puan: Toplam Puan + Çalışma Ölçütü.

      oluştur |Panel|: 42.
      Panel'in değeri tut.
      Panel'i sil.

      Toplam Puan tut.
      Kullanıcı Adı tut.
      Konsol'a Kullanıcı Adı yaz.
    `;

    const built = compileStandard('turkce_sil.ns', posSrc, 'turkce_sil.app', [
      '--module', 'turkceapp',
      '--native-manifest', nativeManifest,
      '--native-import', 'yaz', 'demo', 'yazdır',
      '--host-ref', 'Konsol', 'sys', 'konsol', '7', 'sys:konsol',
    ]);
    const ops = parseCodeOps(built.bytes);
    assert.ok(ops.includes(0x15), "Panel'i sil. must emit DESTROY (0x15)");
    verifyPackage(built.outPath);

    const run = runVm('run', [
      '--native', `demo=${nativeSo}:${nativeSha256}`,
      '--allow-policy', 'sys:konsol:7',
      built.outPath,
    ]);
    assert.equal(run.status, 0, run.stderr);
    assert.equal(extractLine(run.stdout, 'ROOT_OUTGOING:'), '[42, 15, "Öğrenci Şükrü"]');
    assert.match(extractLine(run.stdout, 'ROOT_INCOMING:'), /"LOG:Öğrenci Şükrü"/);

    // Negative A: accessing Panel after `Panel'i sil.` -> runtime E_NULL (7), 0 side effects
    const negSrc = `
      oluştur |Panel|: 42.
      Panel'i sil.
      Panel'in değeri tut.
    `;
    const negBuilt = compileStandard('turkce_sil_neg.ns', negSrc, 'turkce_sil_neg.app', ['--module', 'turkceapp']);
    verifyPackage(negBuilt.outPath);
    const negRun = runVm('run', [negBuilt.outPath]);
    assert.equal(negRun.status, 12, negRun.stdout + negRun.stderr);
    assert.match(negRun.stderr, /abi=E_NULL\(7\)/);
    assert.equal(negRun.stdout, '');

    // Negative B: legacy two-word `yok et` is removed and rejected
    const oldYokEt = runCompiler('validate', writeSource('old_yoket.ns', "oluştur |Panel|: 42. Panel'i yok et."));
    assert.equal(oldYokEt.status, 1, oldYokEt.stderr);
    assert.match(oldYokEt.stderr, /E_UNRESOLVED/);

    // Negative C: `sil` on pure data -> E_TYPE
    const silPure = runCompiler('validate', writeSource('sil_pure.ns', "X: 5. X'i sil."));
    assert.equal(silPure.status, 1, silPure.stderr);
    assert.match(silPure.stderr, /E_TYPE/);

    // Negative D: reserved keywords (`ise`, `sil`) inside macro name rejected
    for (const bad of ['oluştur |ise|.', 'oluştur |sil|.']) {
      const badKw = runCompiler('validate', writeSource('bad_kw.ns', bad));
      assert.equal(badKw.status, 1, badKw.stderr);
      assert.match(badKw.stderr, /E_ÇAKIŞMA/);
    }
  });

  test('STD-04-SAF-VERI-UYARI-VE-NESNE-KORUMA | Saf veride uyarı (compile PASS) vs canlı NESNE matematik reddi', () => {
    const warnSrc = `
      Toplam Puan: 10.
      Toplam Puan: Toplam Puan'ın değeri + 5.
      Toplam Puan'ı tut.
    `;
    const built = compileStandard('saf_veri_uyari.ns', warnSrc, 'saf_veri_uyari.app', ['--module', 'warnapp'], {
      allowWarnings: true,
    });
    assert.match(built.stderr, /warning W_PURE_DATA_ROLE: Saf veride güvenlik operatörü gerekmez\./);
    verifyPackage(built.outPath);

    const run = runVm('run', [built.outPath]);
    assert.equal(run.status, 0, run.stderr);
    assert.equal(extractLine(run.stdout, 'ROOT_OUTGOING:'), '[15]');

    // Verify JSON diagnostics endpoint reports warning severity with exit code 0
    const diag = runCompiler('diagnostics', built.srcPath);
    assert.equal(diag.status, 0, diag.stderr);
    const items = JSON.parse(diag.stdout);
    assert.ok(items.length >= 2, `Expected warnings in diagnostics JSON, got: ${diag.stdout}`);
    assert.ok(items.every(d => d.severity === 'warning' && d.code === 'W_PURE_DATA_ROLE' && d.message.includes('Saf veride güvenlik operatörü gerekmez')));

    // Negative A: direct math on a Nesne (typed data like `oluştur |X|: 100.` is plain Tam Sayı now) -> compile error E_TYPE
    const badMath = runCompiler(
      'compile',
      writeSource('nesne_math_err.ns', 'oluştur |Panel|: { Alan: 100. } Sonuç: Panel + 5.'),
      ['-o', join(workDir, 'nesne_math_err.app')]
    );
    assert.equal(badMath.status, 1, badMath.stderr);
    assert.match(badMath.stderr, /E_TYPE/);

    // Negative B: direct equality on live NESNE -> compile error E_TYPE
    const badEq = runCompiler(
      'validate',
      writeSource('nesne_eq_err.ns', 'oluştur |Panel|: { Alan: 100. } Panel = 100 ise { 1 tut. }')
    );
    assert.equal(badEq.status, 1, badEq.stderr);
    assert.match(badEq.stderr, /E_TYPE/);

    // Positive contrast: live NESNE with 'nin değeri -> 0 warnings, PASS
    const goodObj = compileStandard(
      'nesne_math_ok.ns',
      "oluştur |Ek Bakiye|: 100. Sonuç: Ek Bakiye'nin değeri + 5. Sonuç tut.",
      'nesne_math_ok.app',
      ['--module', 'warnapp']
    );
    const runGood = runVm('run', [goodObj.outPath]);
    assert.equal(runGood.status, 0, runGood.stderr);
    assert.equal(extractLine(runGood.stdout, 'ROOT_OUTGOING:'), '[105]');
  });

  test("STD-05-KESME-VE-NEGATIF | Değişken adında ' reddi, eğik ’ normalizasyonu PASS, 'a' karakter sabiti PASS", () => {
    const negMacro = runCompiler('validate', writeSource('apos_macro.ns', "oluştur |Ali'nin Evi|."));
    assert.equal(negMacro.status, 1, negMacro.stderr);
    assert.match(negMacro.stderr, /E_TAG/);

    const negVar = runCompiler('validate', writeSource('apos_var.ns', "Ali's: 5."));
    assert.equal(negVar.status, 1, negVar.stderr);
    assert.match(negVar.stderr, /E_PARSE/);

    const negBind = runCompiler('validate', writeSource('apos_bind.ns', "Ali'nin: 5."));
    assert.equal(negBind.status, 1, negBind.stderr);
    assert.match(negBind.stderr, /E_PARSE/);

    const negBindMulti = runCompiler('validate', writeSource('apos_bind_multi.ns', "Ali’nin Evi: 5."));
    assert.equal(negBindMulti.status, 1, negBindMulti.stderr);
    assert.match(negBindMulti.stderr, /E_PARSE/);

    const negParam = runCompiler('validate', writeSource('apos_param.ns', "Fiil oluştur |F|: Tam Sayı a'b { a tut. }"));
    assert.equal(negParam.status, 1, negParam.stderr);
    assert.match(negParam.stderr, /E_PARSE/);

    // Positive 1: curly apostrophe (’) normalized to straight (') across all roles + inner verb
    const curlySrc = `
      oluştur |Ek Bakiye|: 50.
      oluştur |Oturum|: {
        Puan: 10.
        Fiil oluştur |artır|: {
          bu’daki Puan: bu’daki Puan + 5.
        }
      }
      Oturum’u artır.
      (Oturum’daki Puan + Ek Bakiye’nin değeri)’yi tut.
    `;
    const curlyBuilt = compileStandard('curly_apos.ns', curlySrc, 'curly_apos.app', ['--module', 'aposapp']);
    verifyPackage(curlyBuilt.outPath);
    const curlyRun = runVm('run', [curlyBuilt.outPath]);
    assert.equal(curlyRun.status, 0, curlyRun.stderr);
    assert.equal(extractLine(curlyRun.stdout, 'ROOT_OUTGOING:'), '[65]');

    // Positive 2: character literals ('a', 'ç', 'x', 'z') do NOT collide with role apostrophes (.ns directly)
    const charSrc = `
      Harf: 'a'.
      Türkçe Harf: 'ç'.
      oluştur |Kutu|: 'x'.
      Harf = 'a' ise {
        Harf tut.
      }
      Türkçe Harf tut.
      Kutu'nun değeri tut.
      ('z')'yi tut.
    `;
    const charBuilt = compileStandard('char_literal.ns', charSrc, 'char_literal.app', ['--module', 'charapp']);
    verifyPackage(charBuilt.outPath);
    const charRun = runVm('run', [charBuilt.outPath]);
    assert.equal(charRun.status, 0, charRun.stderr);
    assert.equal(extractLine(charRun.stdout, 'ROOT_OUTGOING:'), '[U+0061, U+00E7, U+0078, U+007A]');
  });

  test('STD-06-NBL-KUTUPHANE-VE-PARAMETRELI-IC-FIIL | .nbl export/import + parametreli iç fiil çağrısı', () => {
    const lib = compileStandard(
      'mat_kutuphane.ns',
      'Fiil oluştur |katla|: Tam Sayı Değer { (Değer * 2) tut. }',
      'mat_kutuphane.nbl',
      ['--module', 'matlib', '--export', 'katla']
    );
    verifyPackage(lib.outPath);

    const app = compileStandard(
      'ekran_app.ns',
      `
        oluştur |Ekran|: {
          Genişlik: 800.
          Fiil oluştur |yenile|: Tam Sayı Ek {
            bu'daki Genişlik: bu'daki Genişlik + Ek.
            bu'daki Genişlik tut.
          }
        }
        Yeni Genişlik: (40 >> Ekran'daki yenile).
        Katlanmis: Yeni Genişlik >> katla.
        Ekran'daki Genişlik tut.
        Katlanmis tut.
      `,
      'ekran_app.app',
      [
        '--module', 'ekranapp',
        '--reference', lib.outPath,
        '--import', 'katla', 'matlib', 'katla',
      ]
    );
    const ops = parseCodeOps(app.bytes);
    assert.ok(ops.includes(0x2b) && ops.includes(0x43) && ops.includes(0x0d), 'must emit PREP_INNER/CALL_INNER/SELF');
    assert.ok(ops.includes(0x41), 'must emit CALL_IMPORT (0x41)');
    verifyPackage(app.outPath, [lib.outPath]);

    const run = runVm('run', ['--lib', lib.outPath, app.outPath]);
    assert.equal(run.status, 0, run.stderr);
    assert.equal(extractLine(run.stdout, 'ROOT_OUTGOING:'), '[840, 1680]');
  });

  test('STD-07-NST-NWAY-AND-EMPTY | .nst N-yönlü eşleme (oluştur/create/yap, sil/destroy, tut/return, 200+ alias) + boş .nst', () => {
    // 1. Empty .nst works cleanly in standard Turkish
    const emptyTable = writeSource('empty.nst', '# yalnızca yorum\n\n   \n');
    const emptyBuilt = compileStandard(
      'empty_nst.ns',
      "oluştur |Kutu|: 99. Kutu'nun değeri tut. Kutu'yu sil.",
      'empty_nst.app',
      ['--module', 'emptynst', '--table', emptyTable]
    );
    verifyPackage(emptyBuilt.outPath);
    const emptyRun = runVm('run', [emptyBuilt.outPath]);
    assert.equal(emptyRun.status, 0, emptyRun.stderr);
    assert.equal(extractLine(emptyRun.stdout, 'ROOT_OUTGOING:'), '[99]');

    // 2. N-way table with 200+ aliases for oluştur plus fiil/sil/ise/tekrarla/tut/değil/Doğru/Yanlış
    const lines = [
      '# N-yönlü .nst tablosu',
      'oluştur create',
      'oluştur yap',
      'sil destroy',
      'tut return',
      'ise if',
      'değil not',
      'tekrarla repeat',
      'doğru true',
      'yanlış false',
    ];
    for (let i = 0; i < 205; i++) lines.push(`oluştur maker${i}`);
    const nwayTable = writeSource('nway.nst', lines.join('\n') + '\n');

    const nwaySrc = `
      oluştur |İlk Kutu|: 10.
      create |İkinci Kutu|: 20.
      yap |Son Kutu|: 30.
      maker204 |Panel|: {
        Puan: 0.
        Açık: true.
        Fiil oluştur |artır|: {
          bu'daki Puan: bu'daki Puan + 1.
        }
        Fiil create |ekle|: {
          bu'daki Puan: bu'daki Puan + 2.
        }
        Fiil yap |kapat|: {
          bu'daki Açık: false.
        }
      }

      {
        Adım: Panel'daki Puan.
        Adım = 0 if {
          Panel'i artır.
        }
        Adım = 1 ise {
          Panel'i ekle.
        }
        Adım = 3 if {
          Panel'i kapat.
        }
        Panel'daki Açık if repeat.
      }

      Panel'daki Açık not if {
        Toplam: İlk Kutu'nın değeri + İkinci Kutu'nin değeri + Son Kutu'nin değeri + Panel'daki Puan.
        Toplam return.
        İlk Kutu'yı sil.
        İkinci Kutu'yi destroy.
        "ok" tut.
      }
    `;

    const nwayBuilt = compileStandard('nway_test.ns', nwaySrc, 'nway_test.app', [
      '--module', 'nwayapp',
      '--table', nwayTable,
    ]);
    const ops = parseCodeOps(nwayBuilt.bytes);
    assert.ok(ops.includes(0x15), 'both sil and destroy must emit DESTROY (0x15)');
    assert.ok(ops.includes(0x2b) && ops.includes(0x43), 'inner verbs via Fiil oluştur / Fiil create / Fiil yap must emit PREP_INNER/CALL_INNER');
    verifyPackage(nwayBuilt.outPath);

    const nwayRun = runVm('run', [nwayBuilt.outPath]);
    assert.equal(nwayRun.status, 0, nwayRun.stderr);
    // İlk Kutu(10) + İkinci Kutu(20) + Son Kutu(30) + Panel.Puan(3) = 63
    assert.equal(extractLine(nwayRun.stdout, 'ROOT_OUTGOING:'), '[63, "ok"]');

    // Verify destroy alias actually destroys live object at runtime -> E_NULL (7)
    const destroyAfter = compileStandard(
      'nway_destroy_neg.ns',
      "create |Kutu|: 5. Kutu'yu destroy. Kutu'nun değeri return.",
      'nway_destroy_neg.app',
      ['--module', 'nwayapp', '--table', nwayTable]
    );
    const negRun = runVm('run', [destroyAfter.outPath]);
    assert.equal(negRun.status, 12, negRun.stdout + negRun.stderr);
    assert.match(negRun.stderr, /abi=E_NULL\(7\)/);
  });

  test('STD-08-NST-NEGATIF | Çakışma ("İki aynı operatör adı bulunamaz"), yasak karakter, 3 sütun, bilinmeyen operatör, ayrılmış kelime reddi', () => {
    const okSrc = writeSource('simple.ns', '1 tut.');

    // 1. Duplicate binder in same table
    const dupTable = writeSource('dup.nst', 'oluştur create\nsil create\n');
    let res = runCompiler('validate', okSrc, ['--table', dupTable]);
    assert.equal(res.status, 1, res.stderr);
    assert.ok(res.stderr.includes('İki aynı operatör adı bulunamaz'), res.stderr);

    // 2. Binder colliding with canonical operator name
    const canonColTable = writeSource('canon_col.nst', 'oluştur tut\n');
    res = runCompiler('validate', okSrc, ['--table', canonColTable]);
    assert.equal(res.status, 1, res.stderr);
    assert.ok(res.stderr.includes('İki aynı operatör adı bulunamaz'), res.stderr);

    // 3. Forbidden apostrophe (straight & curly)
    const aposTable1 = writeSource('apos1.nst', "oluştur don't\n");
    res = runCompiler('validate', okSrc, ['--table', aposTable1]);
    assert.equal(res.status, 1, res.stderr);
    assert.match(res.stderr, /E_TABLE/);

    const aposTable2 = writeSource('apos2.nst', 'oluştur don’t\n');
    res = runCompiler('validate', okSrc, ['--table', aposTable2]);
    assert.equal(res.status, 1, res.stderr);
    assert.match(res.stderr, /E_TABLE/);

    // 4. 3 columns & 1 column
    const threeCols = writeSource('three.nst', 'oluştur create extra\n');
    res = runCompiler('validate', okSrc, ['--table', threeCols]);
    assert.equal(res.status, 1, res.stderr);
    assert.match(res.stderr, /E_TABLE/);

    const oneCol = writeSource('one.nst', 'oluştur\n');
    res = runCompiler('validate', okSrc, ['--table', oneCol]);
    assert.equal(res.status, 1, res.stderr);
    assert.match(res.stderr, /E_TABLE/);

    // 5. Unknown canonical operator
    const unknownOp = writeSource('unknown.nst', 'bilinmeyen alias\n');
    res = runCompiler('validate', okSrc, ['--table', unknownOp]);
    assert.equal(res.status, 1, res.stderr);
    assert.match(res.stderr, /E_TABLE/);

    // 6. .nst binder cannot be used as variable or live object name
    const validTable = writeSource('valid.nst', 'oluştur create\ntut return\nsil destroy\n');
    const binderAsVar = runCompiler('validate', writeSource('binder_var.ns', 'create: 10.'), ['--table', validTable]);
    assert.equal(binderAsVar.status, 1, binderAsVar.stderr);
    assert.match(binderAsVar.stderr, /E_ÇAKIŞMA/);

    const binderAsVar2 = runCompiler('validate', writeSource('binder_var2.ns', 'return: 10.'), ['--table', validTable]);
    assert.equal(binderAsVar2.status, 1, binderAsVar2.stderr);
    assert.match(binderAsVar2.stderr, /E_ÇAKIŞMA/);

    const binderAsObj = runCompiler('validate', writeSource('binder_obj.ns', 'oluştur |destroy|: 10.'), ['--table', validTable]);
    assert.equal(binderAsObj.status, 1, binderAsObj.stderr);
    assert.match(binderAsObj.stderr, /E_ÇAKIŞMA/);
  });

  // ===================== CALL CONTRACT (otomatik tür, Fiil/Nesne, >> / ile) =====================

  function expectCompileError(name, src, code, messageRe, extraArgs = []) {
    const p = runCompiler('validate', writeSource(name, src), extraArgs);
    assert.equal(p.status, 1, `${name} must be rejected:\n${p.stdout}${p.stderr}`);
    assert.match(p.stderr, new RegExp(code), `${name}: expected ${code}, got:\n${p.stderr}`);
    if (messageRe) assert.match(p.stderr, messageRe, `${name}: message mismatch:\n${p.stderr}`);
  }

  test('STD-09-OTOMATIK-TUR-CIKARIMI | oluştur sağ taraftan Tam Sayı/Yazı/Fiil/Nesne çıkarır; açık tür kilidi; tür değişimi', () => {
    const src = `
      oluştur |Sayaç|: 0.
      oluştur |Ad|: "Ali".
      Tam Sayı oluştur |Limit|: 10.
      Yazı oluştur |Etiket|: "etiket".
      Fiil oluştur |topla|: Tam Sayı a, Tam Sayı b { (a + b) tut. }
      oluştur |Ekran|: { Genişlik: 5. }
      Fiil oluştur |selamla|: { "selam" tut. }

      Sayaç: Sayaç + Limit.
      Sayaç tut.
      Ad tut.
      Etiket tut.
      30, 12 >> topla tut.
      selamla.

      // Açık tür dönüşümü: Sayaç artık Yazı
      Sayaç: Yazı "abc".
      Sayaç tut.
      Sayaç: "def".
      Sayaç tut.

      // Nesne -> Fiil dönüşümü
      Ekran: Fiil { 77 tut. }
      Ekran tut.
    `;
    const built = compileStandard('tur_cikarim.ns', src, 'tur_cikarim.app', ['--module', 'turapp']);
    verifyPackage(built.outPath);
    const run = runVm('run', [built.outPath]);
    assert.equal(run.status, 0, run.stderr);
    assert.equal(extractLine(run.stdout, 'ROOT_OUTGOING:'), '[10, "Ali", "etiket", 42, "abc", "def", 77]');

    // Açık tür kilidi + yanlış tür atama
    expectCompileError('tur_kilit.ns', 'Tam Sayı oluştur |X|: "abc".', 'E_TYPE');
    expectCompileError('tur_kilit2.ns', 'Yazı oluştur |X|: 5.', 'E_TYPE');
    expectCompileError('tur_kilit3.ns', 'Nesne oluştur |X|: 5.', 'E_TYPE');
    expectCompileError('tur_kilit4.ns', 'Tam Sayı Fiil oluştur |F|: Tam Sayı a { a tut. }', 'E_TYPE');
    expectCompileError('tur_atama.ns', 'oluştur |Sayaç|: 0. Sayaç: "abc".', 'E_TYPE');
    expectCompileError('tur_atama2.ns', 'oluştur |Ad|: "Ali". Ad: 5.', 'E_TYPE');
    expectCompileError('tur_atama3.ns', 'Yazı oluştur |Ad|: "Ali". Ad: Tam Sayı "x".', 'E_TYPE');
  });

  test('STD-10-NESNE-CALISTIRILAMAZ | Nesne asla çalıştırılamaz: Ekran. / >> Ekran. / 1 >> Ekran. -> E_NOT_CALLABLE', () => {
    const nesne = 'oluştur |Ekran|: { Genişlik: 5. }\n';
    for (const [name, stmt] of [
      ['nc_bare.ns', 'Ekran.'],
      ['nc_pipe0.ns', '>> Ekran.'],
      ['nc_pipe1.ns', '1 >> Ekran.'],
      ['nc_ile.ns', '1 ile Ekran.'],
      ['nc_typed.ns', 'Nesne oluştur |Panel|: { A: 1. } Panel.'],
    ]) {
      expectCompileError(name, nesne + stmt, 'E_NOT_CALLABLE', /Nesne doğrudan çalıştırılamaz; bir fiil çağırın\./);
    }
    // Veri de fiil değildir
    expectCompileError('nc_data.ns', 'oluştur |Ad|: "x". 1 >> Ad.', 'E_NOT_CALLABLE');
    // Nesne içindeki alan (Nesne/Veri) da çalıştırılamaz
    expectCompileError('nc_child.ns', 'oluştur |Ekran|: { oluştur |Alt|: { A: 1. } } Ekran\'daki Alt.', 'E_NOT_CALLABLE', /Nesne doğrudan/);
  });

  test('STD-11-PARANTEZLI-CAGRI-YASAK | topla(30, 12) / selamla() / Ekran\'ı yenile(1) reddedilir; parantez yalnız gruplama', () => {
    const msg = /Parantezli çağrı yasaktır; 'arg1, arg2 >> Fiil' veya 'arg1, arg2 ile Fiil' kullanın\./;
    const decl = 'Fiil oluştur |topla|: Tam Sayı a, Tam Sayı b { (a + b) tut. }\nFiil oluştur |selamla|: { 1 tut. }\n';
    expectCompileError('paren1.ns', decl + 'topla(30, 12) tut.', 'E_CALL_SYNTAX', msg);
    expectCompileError('paren2.ns', decl + 'topla(30, 12).', 'E_CALL_SYNTAX', msg);
    expectCompileError('paren3.ns', decl + 'selamla().', 'E_CALL_SYNTAX', msg);
    expectCompileError('paren4.ns', decl + 'X: topla(1, 2).', 'E_CALL_SYNTAX', msg);
    expectCompileError('paren5.ns', "oluştur |Ekran|: { Fiil oluştur |yenile|: Tam Sayı n { n tut. } }\nEkran'ı yenile(1).", 'E_CALL_SYNTAX', msg);
    // Virgüllü argüman listesi çağrı operatörü olmadan geçersiz
    expectCompileError('paren6.ns', decl + '30, 12 topla.', 'E_PARSE');

    // Parantez yalnızca gruplama içindir: (a + b), 10, (30, 12 >> topla) >> topla
    const built = compileStandard('paren_group.ns', `
      Fiil oluştur |topla|: Tam Sayı a, Tam Sayı b { (a + b) tut. }
      10, (30, 12 >> topla) >> topla tut.
      (2 + 3) * 2 tut.
    `, 'paren_group.app', ['--module', 'parenapp']);
    const run = runVm('run', [built.outPath]);
    assert.equal(run.status, 0, run.stderr);
    assert.equal(extractLine(run.stdout, 'ROOT_OUTGOING:'), '[52, 10]');
  });

  test('STD-12-CAGRI-OPERATORU | >> == ile, zincirleme, iç içe fiil, parametresiz selamla., nesne içi fiil, Konsol rol akışı', () => {
    const decls = `
      Fiil oluştur |topla|: Tam Sayı a, Tam Sayı b { (a + b) tut. }
      Fiil oluştur |iki katına çıkar|: Tam Sayı x { (x * 2) tut. }
      Fiil oluştur |selamla|: { "selam" tut. }
      oluştur |Ekran|: {
        Genişlik: 800.
        Son: "yok".
        Fiil oluştur |göster|: Yazı mesaj { bu'daki Son: mesaj. }
        Fiil oluştur |yenile|: { bu'daki Genişlik: bu'daki Genişlik + 1. }
        Fiil oluştur |artır|: Tam Sayı n {
          bu'daki Genişlik: bu'daki Genişlik + n.
          bu'daki Genişlik tut.
        }
      }
      Fiil oluştur |dış|: Tam Sayı a {
        Fiil oluştur |iç|: Tam Sayı b { (b * 3) tut. }
        (a >> iç) tut.
      }
    `;
    const body = `
      30, 12 >> topla tut.
      30, 12 ile topla tut.
      30, 12 >> topla >> iki katına çıkar tut.
      30, 12 ile topla >> iki katına çıkar tut.
      selamla.
      "selam" >> Ekran'daki göster.
      Ekran'daki Son tut.
      "Merhaba" ile Ekran'daki göster.
      Ekran'daki Son tut.
      Ekran'daki yenile.
      10 >> Ekran'daki artır tut.
      7 >> dış tut.
      Konsol'a "selam" yaz.
      Konsol'a (Ekran'daki Son) yaz.
    `;
    const args = [
      '--module', 'cagriapp',
      '--native-manifest', nativeManifest,
      '--native-import', 'yaz', 'demo', 'yazdır',
      '--host-ref', 'Konsol', 'sys', 'konsol', '7', 'sys:konsol',
    ];
    const built = compileStandard('cagri.ns', decls + body, 'cagri.app', args);
    const ops = parseCodeOps(built.bytes);
    assert.ok(ops.includes(0x40), 'parametreli üst düzey çağrı CALL_STATIC (0x40) üretmeli');
    assert.ok(ops.includes(0x2b) && ops.includes(0x43), 'Ekran\'daki göster çağrısı PREP_INNER/CALL_INNER üretmeli');
    assert.ok(ops.includes(0x41), "Konsol'a ... yazdır CALL_IMPORT (0x41) üretmeli");
    verifyPackage(built.outPath);
    const run = runVm('run', [
      '--native', `demo=${nativeSo}:${nativeSha256}`,
      '--allow-policy', 'sys:konsol:7',
      built.outPath,
    ]);
    assert.equal(run.status, 0, run.stderr);
    assert.equal(
      extractLine(run.stdout, 'ROOT_OUTGOING:'),
      '[42, 42, 84, 84, "selam", "Merhaba", 811, 21]'
    );
    assert.match(extractLine(run.stdout, 'ROOT_INCOMING:'), /"selam"/);
    assert.match(extractLine(run.stdout, 'ROOT_INCOMING:'), /"LOG:selam"/);
    assert.match(extractLine(run.stdout, 'ROOT_INCOMING:'), /"LOG:Merhaba"/);

    // `>>` ve `ile` birebir aynı baytları üretir
    const viaShift = compileStandard('esdeger_shift.ns', decls + "30, 12 >> topla tut.\n\"x\" >> Ekran'daki göster.\n", 'esdeger_shift.app', ['--module', 'cagriapp']);
    const viaIle = compileStandard('esdeger_shift.ns', decls + "30, 12 ile topla tut.\n\"x\" ile Ekran'daki göster.\n", 'esdeger_ile.app', ['--module', 'cagriapp']);
    assert.deepEqual(parseCodeOps(viaShift.bytes), parseCodeOps(viaIle.bytes), '>> ve ile aynı çağrı operatörüne inmeli');

    // Parametreli çağrıda argüman sayısı uyuşmazlığı
    expectCompileError('arity.ns', decls + '1 >> topla.', 'E_ARITY');
    // Bilinmeyen fiil
    expectCompileError('unres.ns', decls + '1 >> Yok.', 'E_UNRESOLVED');
  });

  test('STD-13-NST-ILE-ESLEME | .nst içinde `ile with` eşlemesi: with ve >> aynı çağrı operatörü', () => {
    const table = writeSource('ile.nst', 'ile with\noluştur create\n');
    const decls = `
      Fiil create |topla|: Tam Sayı a, Tam Sayı b { (a + b) tut. }
      create |Ekran|: {
        Genişlik: 1.
        Fiil create |artır|: Tam Sayı n { bu'daki Genişlik: bu'daki Genişlik + n. bu'daki Genişlik tut. }
      }
    `;
    const withSrc = decls + "30, 12 with topla tut.\n5 with Ekran'daki artır tut.\n30, 12 >> topla tut.\n";
    const built = compileStandard('nst_with.ns', withSrc, 'nst_with.app', ['--module', 'withapp', '--table', table]);
    verifyPackage(built.outPath);
    const run = runVm('run', [built.outPath]);
    assert.equal(run.status, 0, run.stderr);
    assert.equal(extractLine(run.stdout, 'ROOT_OUTGOING:'), '[42, 6, 42]');

    // Aynı kaynak `ile` ile ve .nst ile birebir aynı IR
    const plain = compileStandard('nst_plain.ns',
      decls.replaceAll('Fiil create', 'Fiil oluştur').replace('create |Ekran|', 'oluştur |Ekran|') +
      "30, 12 ile topla tut.\n5 ile Ekran'daki artır tut.\n30, 12 >> topla tut.\n",
      'nst_plain.app', ['--module', 'withapp']);
    assert.deepEqual(parseCodeOps(plain.bytes), parseCodeOps(built.bytes));

    // `ile` takma adı tanımlıysa değişken adı olarak kullanılamaz
    expectCompileError('nst_with_var.ns', 'with: 5.', 'E_ÇAKIŞMA', null, ['--table', table]);
  });

  test('STD-14-TEMEL-AL-VE-BOSLUKLU-NBL | `Topluyo\'yu kat.`, boşluklu .nbl dışa aktarımları, canlı Nesne, E_ÇAKIŞMA ve .nst', () => {
    const topluyoLib = compileStandard(
      'topluyo_ornek.ns',
      `
        Fiil oluştur |anahtarı al|: { "TOPLUYO_BOT_TOKEN" tut. }
        Fiil oluştur |oturum aç|: Yazı token { ("OTURUM:" + token) tut. }
        Fiil oluştur |olay al|: Tam Sayı sure { (sure + 1) tut. }
        Fiil oluştur |ortak|: { "TOPLUYO_ORTAK" tut. }
      `,
      'topluyo_ornek.nbl',
      [
        '--module', 'topluyo',
        '--export', 'anahtarı al',
        '--export', 'oturum aç',
        '--export', 'olay al',
        '--export', 'ortak',
      ]
    );
    verifyPackage(topluyoLib.outPath);

    const yardimLib = compileStandard(
      'yardim_ornek.ns',
      `
        Fiil oluştur |ortak|: { "YARDIM_ORTAK" tut. }
        Fiil oluştur |selam|: { "MERHABA" tut. }
      `,
      'yardim_ornek.nbl',
      ['--module', 'yardim', '--export', 'ortak', '--export', 'selam']
    );
    verifyPackage(yardimLib.outPath);

    const commonArgs = [
      '--module', 'temelalapp',
      '--reference', topluyoLib.outPath,
      '--import', 'Topluyo.anahtarı al', 'topluyo', 'anahtarı al',
      '--import', 'Topluyo.oturum aç', 'topluyo', 'oturum aç',
      '--import', 'Topluyo.olay al', 'topluyo', 'olay al',
      '--import', 'Topluyo.ortak', 'topluyo', 'ortak',
    ];

    // 1. Both explicit `Topluyo'daki ...` and `Topluyo'yu kat.` + short names + live Nesne `Ekran'ı kat.`
    const app = compileStandard(
      'temel_al_app.ns',
      `
        Topluyo'yu kat.

        Temel Değer: 7.
        Anahtar1: Topluyo'daki anahtarı al.
        Anahtar2: anahtarı al.
        Oturum: "gizli" >> oturum aç.
        Olay: 10 ile olay al.

        oluştur |Ekran|: {
          Genişlik: 100.
          Fiil oluştur |büyüt|: Tam Sayı fark {
            bu'daki Genişlik: bu'daki Genişlik + fark.
            bu'daki Genişlik tut.
          }
        }
        Ekran'ı kat.
        Yeni: 25 >> büyüt.

        Anahtar1 tut.
        Anahtar2 tut.
        Oturum tut.
        Olay tut.
        Yeni tut.
        Genişlik tut.
        Temel Değer tut.
      `,
      'temel_al_app.app',
      commonArgs
    );
    verifyPackage(app.outPath, [topluyoLib.outPath]);
    const run = runVm('run', ['--lib', topluyoLib.outPath, app.outPath]);
    assert.equal(run.status, 0, run.stderr);
    assert.equal(
      extractLine(run.stdout, 'ROOT_OUTGOING:'),
      '["TOPLUYO_BOT_TOKEN", "TOPLUYO_BOT_TOKEN", "OTURUM:gizli", 11, 125, 125, 7]'
    );

    // 2. .nst alias for `temel al`
    const nstTable = writeSource('temel_al.nst', 'kat kullan\n');
    const nstApp = compileStandard(
      'temel_al_nst.ns',
      `
        Topluyo'yu kullan.
        anahtarı al tut.
      `,
      'temel_al_nst.app',
      [...commonArgs, '--table', nstTable]
    );
    verifyPackage(nstApp.outPath, [topluyoLib.outPath]);
    const nstRun = runVm('run', ['--lib', topluyoLib.outPath, nstApp.outPath]);
    assert.equal(nstRun.status, 0, nstRun.stderr);
    assert.equal(extractLine(nstRun.stdout, 'ROOT_OUTGOING:'), '["TOPLUYO_BOT_TOKEN"]');

    // 3. Ambiguity error when two kat modules both define `ortak`, resolved via explicit qualification
    const dualArgs = [
      ...commonArgs,
      '--reference', yardimLib.outPath,
      '--import', 'Yardım.ortak', 'yardim', 'ortak',
      '--import', 'Yardım.selam', 'yardim', 'selam',
    ];
    expectCompileError(
      'temel_al_ambig.ns',
      "Topluyo'yu kat.\nYardım'ı kat.\nOrtak tut.\n",
      'E_ÇAKIŞMA',
      null,
      dualArgs
    );
    const disambig = compileStandard(
      'temel_al_disambig.ns',
      "yardım'daki selam tut.\nTopluyo'daki ortak tut.\nYardım'daki ortak tut.\n",
      'temel_al_disambig.app',
      dualArgs
    );
    verifyPackage(disambig.outPath, [topluyoLib.outPath, yardimLib.outPath]);
    const disRun = runVm('run', ['--lib', topluyoLib.outPath, '--lib', yardimLib.outPath, disambig.outPath]);
    assert.equal(disRun.status, 0, disRun.stderr);
    assert.equal(extractLine(disRun.stdout, 'ROOT_OUTGOING:'), '["MERHABA", "TOPLUYO_ORTAK", "YARDIM_ORTAK"]');

    // 4. Negative checks: invalid target, missing suffix, forbidden macro name
    expectCompileError('temel_al_pure.ns', "Puan: 5.\nPuan'yı kat.\n", 'E_TYPE');
    expectCompileError('temel_al_nosuffix.ns', 'Topluyo Temel Al.\n', 'E_UNRESOLVED', null, commonArgs);
    expectCompileError('temel_al_macro.ns', 'oluştur |kat|: 1.\n', 'E_ÇAKIŞMA');
  });

  console.log(`STD_E2E_SUMMARY: PASS=${passed} FAIL=${failed} TOTAL=${passed + failed}`);
  if (failed !== 0) process.exit(1);
} finally {
  rmSync(workDir, { recursive: true, force: true });
}
