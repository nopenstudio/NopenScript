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
  const args = ['-o', outPath, ...extraArgs];
  const p = runCompiler('compile', srcPath, args);
  assert.equal(p.status, 0, `compile failed for ${sourceName}:\n${p.stderr}`);
  if (!allowWarnings) {
    assert.equal(p.stderr, '', `Unexpected compiler stderr/warnings for ${sourceName}:\n${p.stderr}`);
  }
  const bytes = readFileSync(outPath);
  // Deterministic reproducibility check
  const twinPath = join(workDir, `twin_${outName}`);
  const p2 = runCompiler('compile', srcPath, ['-o', twinPath, ...extraArgs]);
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
  test('STD-01-HESAP-MAKINESI | Kalıcı Hesap, EkBakiye, Topla/Bol, Doğru/Yanlış, tekrarla, NPM2 yazdır', () => {
    const src = `
      // Kalıcı Hesap nesnesi ve tek değerli EkBakiye (tekrarla döngüsünde sıfırlanmaz)
      oluştur |Hesap|: {
        Sonuc: 0.
        Adim: 0.
        Rapor: "hesap_tamam".
      }
      oluştur |EkBakiye|: 10.

      // İsimli parametreli fonksiyonlar + geriye uyumlu 1. Parametre fonksiyonu + esnek tut
      oluştur |Topla|: Tam Sayı a, Tam Sayı b {
        (a + b) tut.
      }
      oluştur |Bol|: Tam Sayı a, Tam Sayı b {
        b = 0 ise {
          0 tut.
        }
        b = 0 değil ise {
          (a / b)'yi tut.
        }
      }
      oluştur |Fark|: Tam Sayı, Tam Sayı {
        (1. Parametre - 2. Parametre) tut.
      }

      Devam: Doğru.
      Hesap'taki Adim: Hesap'taki Adim + 1.
      Hesap'taki Sonuc: Hesap'taki Sonuc, EkBakiye'nin değeri >> Topla.
      EkBakiye: EkBakiye'nin değeri + 5.
      Hesap'taki Adim = 3 ise {
        Devam: Yanlış.
      }
      Devam ise tekrarla.

      // 3 adım sonunda: EkBakiye: 10+15+20 = 45 (Sonuc), EkBakiye=25
      Devam değil ise {
        Bolum: Hesap'taki Sonuc, 5 >> Bol.
        Sifira Bolum: Hesap'taki Sonuc, 0 >> Bol.
        Fark Sonucu: Bolum, 2 >> Fark.
        Kdv Orani: 1.5 + 2.5.
        Bayt Kodu: 0x2A.
        Liste Verisi: [10, 20].

        Hesap'taki Sonuc tut.
        EkBakiye'nin değeri tut.
        Bolum tut.
        Sifira Bolum tut.
        Fark Sonucu tut.
        Kdv Orani tut.
        Bayt Kodu tut.
        Liste Verisi tut.
        Konsol'a (Hesap'taki Rapor) yazdır.
      }
    `;

    const built = compileStandard('hesap_makinesi.ns', src, 'hesap_makinesi.app', [
      '--module', 'hesapapp',
      '--optimize',
      '--native-manifest', nativeManifest,
      '--native-import', 'yazdır', 'demo', 'yazdır',
      '--host-ref', 'Konsol', 'sys', 'konsol', '7', 'sys:konsol',
    ]);

    const ops = parseCodeOps(built.bytes);
    assert.ok(ops.includes(0x40), 'Topla/Bol/Fark must emit CALL_STATIC (0x40)');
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

  test('STD-02-NOPEN-SHELL | Oturum iç fiilleri (fiil oluştur Yardim/Kapat), CALL_INNER, SELF, temiz döngü çıkışı', () => {
    const src = `
      oluştur |Oturum|: {
        Acik: Doğru.
        Komut Sayisi: 0.
        Son Mesaj: "basladi".

        fiil oluştur |Yardim|: {
          bu'daki Komut Sayisi: bu'daki Komut Sayisi + 1.
          bu'daki Son Mesaj: "yardim_gosterildi".
        }

        fiil oluştur |Kapat|: {
          bu'daki Komut Sayisi: bu'daki Komut Sayisi + 1.
          bu'daki Son Mesaj: "oturum_kapandi".
          bu'daki Acik: Yanlış.
        }
      }

      {
        Adim: Oturum'daki Komut Sayisi.
        Adim = 0 ise {
          Oturum'u Yardim.
        }
        Adim = 1 ise {
          Oturum'u Kapat.
        }
        Oturum'daki Acik ise tekrarla.
      }

      Oturum'daki Komut Sayisi tut.
      Oturum'daki Acik tut.
      Oturum'daki Son Mesaj tut.
      Konsol'a (Oturum'daki Son Mesaj) yazdır.
    `;

    const built = compileStandard('nopen_shell.ns', src, 'nopen_shell.app', [
      '--module', 'shellapp',
      '--native-manifest', nativeManifest,
      '--native-import', 'yazdır', 'demo', 'yazdır',
      '--host-ref', 'Konsol', 'sys', 'konsol', '7', 'sys:konsol',
    ]);

    const ops = parseCodeOps(built.bytes);
    assert.ok(ops.includes(0x2b), "Oturum'u Yardim/Kapat must emit PREP_INNER (0x2B)");
    assert.ok(ops.includes(0x43), "Oturum'u Yardim/Kapat must emit CALL_INNER (0x43)");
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
      Konsol'a Kullanıcı Adı yazdır.
    `;

    const built = compileStandard('turkce_sil.ns', posSrc, 'turkce_sil.app', [
      '--module', 'turkceapp',
      '--native-manifest', nativeManifest,
      '--native-import', 'yazdır', 'demo', 'yazdır',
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
    for (const bad of ['oluştur |Toplam ise|.', 'oluştur |sil|.']) {
      const badKw = runCompiler('validate', writeSource('bad_kw.ns', bad));
      assert.equal(badKw.status, 1, badKw.stderr);
      assert.match(badKw.stderr, /E_TAG/);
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
      writeSource('nesne_math_err.ns', 'oluştur |Panel|: { Alan: 100. } Sonuc: Panel + 5.'),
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
      "oluştur |EkBakiye|: 100. Sonuc: EkBakiye'nin değeri + 5. Sonuc tut.",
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

    const negParam = runCompiler('validate', writeSource('apos_param.ns', "oluştur |F|: Tam Sayı a'b { a tut. }"));
    assert.equal(negParam.status, 1, negParam.stderr);
    assert.match(negParam.stderr, /E_PARSE/);

    // Positive 1: curly apostrophe (’) normalized to straight (') across all roles + inner verb
    const curlySrc = `
      oluştur |EkBakiye|: 50.
      oluştur |Oturum|: {
        Puan: 10.
        fiil oluştur |Artir|: {
          bu’daki Puan: bu’daki Puan + 5.
        }
      }
      Oturum’u Artir.
      (Oturum’daki Puan + EkBakiye’nin değeri)’yi tut.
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
      'oluştur |Katla|: Tam Sayı sayi { (sayi * 2) tut. }',
      'mat_kutuphane.nbl',
      ['--module', 'matlib', '--export', 'Katla']
    );
    verifyPackage(lib.outPath);

    const app = compileStandard(
      'ekran_app.ns',
      `
        oluştur |Ekran|: {
          Genislik: 800.
          fiil oluştur |Yenile|: Tam Sayı artis {
            bu'daki Genislik: bu'daki Genislik + artis.
            bu'daki Genislik tut.
          }
        }
        Yeni Genislik: (40 >> Ekran'daki Yenile).
        Katlanmis: Yeni Genislik >> Katla.
        Ekran'daki Genislik tut.
        Katlanmis tut.
      `,
      'ekran_app.app',
      [
        '--module', 'ekranapp',
        '--reference', lib.outPath,
        '--import', 'Katla', 'matlib', 'Katla',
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

  test('STD-07-NST-NWAY-AND-EMPTY | .nst N-yönlü eşleme (oluştur/create/yap, fiil/func, sil/destroy, tut/return, 200+ alias) + boş .nst', () => {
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
      'fiil func',
      'sil destroy',
      'tut return',
      'ise if',
      'değil not',
      'tekrarla repeat',
      'Doğru true',
      'Yanlış false',
    ];
    for (let i = 0; i < 205; i++) lines.push(`oluştur maker${i}`);
    const nwayTable = writeSource('nway.nst', lines.join('\n') + '\n');

    const nwaySrc = `
      oluştur |KutuA|: 10.
      create |KutuB|: 20.
      yap |KutuC|: 30.
      maker204 |Panel|: {
        Sayi: 0.
        Acik: true.
        fiil oluştur |ArtirTr|: {
          bu'daki Sayi: bu'daki Sayi + 1.
        }
        func create |ArtirEn|: {
          bu'daki Sayi: bu'daki Sayi + 2.
        }
        func yap |KapatMix|: {
          bu'daki Acik: false.
        }
      }

      {
        Adim: Panel'daki Sayi.
        Adim = 0 if {
          Panel'i ArtirTr.
        }
        Adim = 1 ise {
          Panel'i ArtirEn.
        }
        Adim = 3 if {
          Panel'i KapatMix.
        }
        Panel'daki Acik if repeat.
      }

      Panel'daki Acik not if {
        Toplam: KutuA'nın değeri + KutuB'nin değeri + KutuC'nin değeri + Panel'daki Sayi.
        Toplam return.
        KutuA'yı sil.
        KutuB'yi destroy.
        "ok" tut.
      }
    `;

    const nwayBuilt = compileStandard('nway_test.ns', nwaySrc, 'nway_test.app', [
      '--module', 'nwayapp',
      '--table', nwayTable,
    ]);
    const ops = parseCodeOps(nwayBuilt.bytes);
    assert.ok(ops.includes(0x15), 'both sil and destroy must emit DESTROY (0x15)');
    assert.ok(ops.includes(0x2b) && ops.includes(0x43), 'inner verbs via fiil oluştur / func create / func yap must emit PREP_INNER/CALL_INNER');
    verifyPackage(nwayBuilt.outPath);

    const nwayRun = runVm('run', [nwayBuilt.outPath]);
    assert.equal(nwayRun.status, 0, nwayRun.stderr);
    // KutuA(10) + KutuB(20) + KutuC(30) + Panel.Sayi(3) = 63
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
    assert.match(binderAsVar.stderr, /E_PARSE/);

    const binderAsVar2 = runCompiler('validate', writeSource('binder_var2.ns', 'return: 10.'), ['--table', validTable]);
    assert.equal(binderAsVar2.status, 1, binderAsVar2.stderr);
    assert.match(binderAsVar2.stderr, /E_PARSE/);

    const binderAsObj = runCompiler('validate', writeSource('binder_obj.ns', 'oluştur |destroy|: 10.'), ['--table', validTable]);
    assert.equal(binderAsObj.status, 1, binderAsObj.stderr);
    assert.match(binderAsObj.stderr, /E_TAG/);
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
      oluştur |Sayac|: 0.
      oluştur |Ad|: "Ali".
      Tam Sayı oluştur |Limit|: 10.
      Yazı oluştur |Etiket|: "etiket".
      oluştur |Topla|: Tam Sayı a, Tam Sayı b { (a + b) tut. }
      oluştur |Ekran|: { Genislik: 5. }
      Fiil oluştur |Selamla|: { "selam" tut. }

      Sayac: Sayac + Limit.
      Sayac tut.
      Ad tut.
      Etiket tut.
      30, 12 >> Topla tut.
      Selamla.

      // Açık tür dönüşümü: Sayac artık Yazı
      Sayac: Yazı "abc".
      Sayac tut.
      Sayac: "def".
      Sayac tut.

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
    expectCompileError('tur_kilit4.ns', 'Tam Sayı oluştur |F|: Tam Sayı a { a tut. }', 'E_TYPE');
    expectCompileError('tur_atama.ns', 'oluştur |Sayac|: 0. Sayac: "abc".', 'E_TYPE');
    expectCompileError('tur_atama2.ns', 'oluştur |Ad|: "Ali". Ad: 5.', 'E_TYPE');
    expectCompileError('tur_atama3.ns', 'Yazı oluştur |Ad|: "Ali". Ad: Tam Sayı "x".', 'E_TYPE');
  });

  test('STD-10-NESNE-CALISTIRILAMAZ | Nesne asla çalıştırılamaz: Ekran. / >> Ekran. / 1 >> Ekran. -> E_NOT_CALLABLE', () => {
    const nesne = 'oluştur |Ekran|: { Genislik: 5. }\n';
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

  test('STD-11-PARANTEZLI-CAGRI-YASAK | Topla(30, 12) / Selamla() / Ekran\'ı Yenile(1) reddedilir; parantez yalnız gruplama', () => {
    const msg = /Parantezli çağrı yasaktır; 'arg1, arg2 >> Fiil' veya 'arg1, arg2 ile Fiil' kullanın\./;
    const decl = 'oluştur |Topla|: Tam Sayı a, Tam Sayı b { (a + b) tut. }\nFiil oluştur |Selamla|: { 1 tut. }\n';
    expectCompileError('paren1.ns', decl + 'Topla(30, 12) tut.', 'E_PARSE', msg);
    expectCompileError('paren2.ns', decl + 'Topla(30, 12).', 'E_PARSE', msg);
    expectCompileError('paren3.ns', decl + 'Selamla().', 'E_PARSE', msg);
    expectCompileError('paren4.ns', decl + 'X: Topla(1, 2).', 'E_PARSE', msg);
    expectCompileError('paren5.ns', "oluştur |Ekran|: { fiil oluştur |Yenile|: Tam Sayı n { n tut. } }\nEkran'ı Yenile(1).", 'E_PARSE', msg);
    // Virgüllü argüman listesi çağrı operatörü olmadan geçersiz
    expectCompileError('paren6.ns', decl + '30, 12 Topla.', 'E_PARSE');

    // Parantez yalnızca gruplama içindir: (a + b), 10, (30, 12 >> Topla) >> Topla
    const built = compileStandard('paren_group.ns', `
      oluştur |Topla|: Tam Sayı a, Tam Sayı b { (a + b) tut. }
      10, (30, 12 >> Topla) >> Topla tut.
      (2 + 3) * 2 tut.
    `, 'paren_group.app', ['--module', 'parenapp']);
    const run = runVm('run', [built.outPath]);
    assert.equal(run.status, 0, run.stderr);
    assert.equal(extractLine(run.stdout, 'ROOT_OUTGOING:'), '[52, 10]');
  });

  test('STD-12-CAGRI-OPERATORU | >> == ile, zincirleme, iç içe fiil, parametresiz Selamla., nesne içi fiil, Konsol rol akışı', () => {
    const decls = `
      oluştur |Topla|: Tam Sayı a, Tam Sayı b { (a + b) tut. }
      oluştur |İkiKatı|: Tam Sayı x { (x * 2) tut. }
      Fiil oluştur |Selamla|: { "selam" tut. }
      oluştur |Ekran|: {
        Genislik: 800.
        Son: "yok".
        fiil oluştur |Yazdır|: Yazı mesaj { bu'daki Son: mesaj. }
        fiil oluştur |Yenile|: { bu'daki Genislik: bu'daki Genislik + 1. }
        fiil oluştur |Artır|: Tam Sayı n {
          bu'daki Genislik: bu'daki Genislik + n.
          bu'daki Genislik tut.
        }
      }
      Fiil oluştur |Dis|: Tam Sayı a {
        Fiil oluştur |Ic|: Tam Sayı b { (b * 3) tut. }
        (a >> Ic) tut.
      }
    `;
    const body = `
      30, 12 >> Topla tut.
      30, 12 ile Topla tut.
      30, 12 >> Topla >> İkiKatı tut.
      30, 12 ile Topla >> İkiKatı tut.
      Selamla.
      "Selam" >> Ekran'daki Yazdır.
      Ekran'daki Son tut.
      "Merhaba" ile Ekran'daki Yazdır.
      Ekran'daki Son tut.
      Ekran'daki Yenile.
      10 >> Ekran'daki Artır tut.
      7 >> Dis tut.
      Konsol'a "Selam" yazdır.
      Konsol'a (Ekran'daki Son) yazdır.
    `;
    const args = [
      '--module', 'cagriapp',
      '--native-manifest', nativeManifest,
      '--native-import', 'yazdır', 'demo', 'yazdır',
      '--host-ref', 'Konsol', 'sys', 'konsol', '7', 'sys:konsol',
    ];
    const built = compileStandard('cagri.ns', decls + body, 'cagri.app', args);
    const ops = parseCodeOps(built.bytes);
    assert.ok(ops.includes(0x40), 'parametreli üst düzey çağrı CALL_STATIC (0x40) üretmeli');
    assert.ok(ops.includes(0x2b) && ops.includes(0x43), 'Ekran\'daki Yazdır çağrısı PREP_INNER/CALL_INNER üretmeli');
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
      '[42, 42, 84, 84, "Selam", "Merhaba", 811, 21]'
    );
    assert.match(extractLine(run.stdout, 'ROOT_INCOMING:'), /"selam"/);
    assert.match(extractLine(run.stdout, 'ROOT_INCOMING:'), /"LOG:Selam"/);
    assert.match(extractLine(run.stdout, 'ROOT_INCOMING:'), /"LOG:Merhaba"/);

    // `>>` ve `ile` birebir aynı baytları üretir
    const viaShift = compileStandard('esdeger_shift.ns', decls + "30, 12 >> Topla tut.\n\"x\" >> Ekran'daki Yazdır.\n", 'esdeger_shift.app', ['--module', 'cagriapp']);
    const viaIle = compileStandard('esdeger_shift.ns', decls + "30, 12 ile Topla tut.\n\"x\" ile Ekran'daki Yazdır.\n", 'esdeger_ile.app', ['--module', 'cagriapp']);
    assert.deepEqual(parseCodeOps(viaShift.bytes), parseCodeOps(viaIle.bytes), '>> ve ile aynı çağrı operatörüne inmeli');

    // Parametreli çağrıda argüman sayısı uyuşmazlığı
    expectCompileError('arity.ns', decls + '1 >> Topla.', 'E_ARITY');
    // Bilinmeyen fiil
    expectCompileError('unres.ns', decls + '1 >> Yok.', 'E_UNRESOLVED');
  });

  test('STD-13-NST-ILE-ESLEME | .nst içinde `ile with` eşlemesi: with ve >> aynı çağrı operatörü', () => {
    const table = writeSource('ile.nst', 'ile with\noluştur create\nfiil func\n');
    const decls = `
      func create |Topla|: Tam Sayı a, Tam Sayı b { (a + b) tut. }
      create |Ekran|: {
        Genislik: 1.
        func create |Artir|: Tam Sayı n { bu'daki Genislik: bu'daki Genislik + n. bu'daki Genislik tut. }
      }
    `;
    const withSrc = decls + "30, 12 with Topla tut.\n5 with Ekran'daki Artir tut.\n30, 12 >> Topla tut.\n";
    const built = compileStandard('nst_with.ns', withSrc, 'nst_with.app', ['--module', 'withapp', '--table', table]);
    verifyPackage(built.outPath);
    const run = runVm('run', [built.outPath]);
    assert.equal(run.status, 0, run.stderr);
    assert.equal(extractLine(run.stdout, 'ROOT_OUTGOING:'), '[42, 6, 42]');

    // Aynı kaynak `ile` ile ve .nst ile birebir aynı IR
    const plain = compileStandard('nst_plain.ns',
      decls.replaceAll('func create', 'fiil oluştur').replace('create |Ekran|', 'oluştur |Ekran|') +
      "30, 12 ile Topla tut.\n5 ile Ekran'daki Artir tut.\n30, 12 >> Topla tut.\n",
      'nst_plain.app', ['--module', 'withapp']);
    assert.deepEqual(parseCodeOps(plain.bytes), parseCodeOps(built.bytes));

    // `ile` takma adı tanımlıysa değişken adı olarak kullanılamaz
    expectCompileError('nst_with_var.ns', 'with: 5.', 'E_PARSE', null, ['--table', table]);
  });

  test('STD-14-TEMEL-AL-VE-BOSLUKLU-NBL | `Topluyo\'yu Temel Al.`, boşluklu .nbl dışa aktarımları, canlı Nesne, E_AMBIG ve .nst', () => {
    const topluyoLib = compileStandard(
      'topluyo_ornek.ns',
      `
        fiil oluştur |Token Adı|: { "TOPLUYO_BOT_TOKEN" tut. }
        fiil oluştur |Oturum Aç|: Yazı token { ("OTURUM:" + token) tut. }
        fiil oluştur |Olay Al|: Tam Sayı sure { (sure + 1) tut. }
        fiil oluştur |Ortak|: { "TOPLUYO_ORTAK" tut. }
      `,
      'topluyo_ornek.nbl',
      [
        '--module', 'topluyo',
        '--export', 'Token Adı',
        '--export', 'Oturum Aç',
        '--export', 'Olay Al',
        '--export', 'Ortak',
      ]
    );
    verifyPackage(topluyoLib.outPath);

    const yardimLib = compileStandard(
      'yardim_ornek.ns',
      `
        fiil oluştur |Ortak|: { "YARDIM_ORTAK" tut. }
        fiil oluştur |Selam|: { "MERHABA" tut. }
      `,
      'yardim_ornek.nbl',
      ['--module', 'yardim', '--export', 'Ortak', '--export', 'Selam']
    );
    verifyPackage(yardimLib.outPath);

    const commonArgs = [
      '--module', 'temelalapp',
      '--reference', topluyoLib.outPath,
      '--import', 'Topluyo.Token Adı', 'topluyo', 'Token Adı',
      '--import', 'Topluyo.Oturum Aç', 'topluyo', 'Oturum Aç',
      '--import', 'Topluyo.Olay Al', 'topluyo', 'Olay Al',
      '--import', 'Topluyo.Ortak', 'topluyo', 'Ortak',
    ];

    // 1. Both explicit `Topluyo'daki ...` and `Topluyo'yu Temel Al.` + short names + live Nesne `Ekran'ı Temel Al.`
    const app = compileStandard(
      'temel_al_app.ns',
      `
        Topluyo'yu Temel Al.

        Temel Değer: 7.
        Anahtar1: Topluyo'daki Token Adı.
        Anahtar2: Token Adı.
        Oturum: "gizli" >> Oturum Aç.
        Olay: 10 ile Olay Al.

        oluştur |Ekran|: {
          Genislik: 100.
          fiil oluştur |Büyüt|: Tam Sayı fark {
            bu'daki Genislik: bu'daki Genislik + fark.
            bu'daki Genislik tut.
          }
        }
        Ekran'ı Temel Al.
        Yeni: 25 >> Büyüt.

        Anahtar1 tut.
        Anahtar2 tut.
        Oturum tut.
        Olay tut.
        Yeni tut.
        Genislik tut.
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
    const nstTable = writeSource('temel_al.nst', 'temel al kullan\n');
    const nstApp = compileStandard(
      'temel_al_nst.ns',
      `
        Topluyo'yu kullan.
        Token Adı tut.
      `,
      'temel_al_nst.app',
      [...commonArgs, '--table', nstTable]
    );
    verifyPackage(nstApp.outPath, [topluyoLib.outPath]);
    const nstRun = runVm('run', ['--lib', topluyoLib.outPath, nstApp.outPath]);
    assert.equal(nstRun.status, 0, nstRun.stderr);
    assert.equal(extractLine(nstRun.stdout, 'ROOT_OUTGOING:'), '["TOPLUYO_BOT_TOKEN"]');

    // 3. Ambiguity error when two Temel Al modules both define `Ortak`, resolved via explicit qualification
    const dualArgs = [
      ...commonArgs,
      '--reference', yardimLib.outPath,
      '--import', 'Yardim.Ortak', 'yardim', 'Ortak',
      '--import', 'Yardim.Selam', 'yardim', 'Selam',
    ];
    expectCompileError(
      'temel_al_ambig.ns',
      "Topluyo'yu Temel Al.\nYardim'ı Temel Al.\nOrtak tut.\n",
      'E_AMBIG',
      null,
      dualArgs
    );
    const disambig = compileStandard(
      'temel_al_disambig.ns',
      "Topluyo'yu Temel Al.\nYardim'ı Temel Al.\nSelam tut.\nTopluyo'daki Ortak tut.\nYardim'daki Ortak tut.\n",
      'temel_al_disambig.app',
      dualArgs
    );
    verifyPackage(disambig.outPath, [topluyoLib.outPath, yardimLib.outPath]);
    const disRun = runVm('run', ['--lib', topluyoLib.outPath, '--lib', yardimLib.outPath, disambig.outPath]);
    assert.equal(disRun.status, 0, disRun.stderr);
    assert.equal(extractLine(disRun.stdout, 'ROOT_OUTGOING:'), '["MERHABA", "TOPLUYO_ORTAK", "YARDIM_ORTAK"]');

    // 4. Negative checks: invalid target, missing suffix, forbidden macro name
    expectCompileError('temel_al_pure.ns', "Sayi: 5.\nSayi'yı Temel Al.\n", 'E_TYPE');
    expectCompileError('temel_al_nosuffix.ns', 'Topluyo Temel Al.\n', 'E_PARSE', null, commonArgs);
    expectCompileError('temel_al_macro.ns', 'oluştur |Temel Al|: 1.\n', 'E_TAG');
  });

  console.log(`STD_E2E_SUMMARY: PASS=${passed} FAIL=${failed} TOTAL=${passed + failed}`);
  if (failed !== 0) process.exit(1);
} finally {
  rmSync(workDir, { recursive: true, force: true });
}
