import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';

const compiler = resolve('Compiler/bin/Release/net10.0/Nopen.Compiler.dll');
const runtime = resolve('Runtime/build/nopen-runtime');
const root = mkdtempSync(join(tmpdir(), 'nopen-v2-'));
let passed = 0;

function write(name, source) {
  const path = join(root, name);
  writeFileSync(path, source);
  return path;
}

function execute(tool, args) {
  const child = spawnSync(tool, args, { encoding: 'utf8', timeout: 60_000 });
  assert.ifError(child.error);
  return child;
}

function compile(name, source, args = []) {
  const app = join(root, name + '.app');
  const result = execute('dotnet', [compiler, 'compile', write(name + '.ns', source), '-o', app, ...args]);
  assert.equal(result.status, 0, result.stderr);
  return { app, stderr: result.stderr };
}

function check(name, action) {
  action();
  passed++;
  console.log(`PASS ${name}`);
}

function reject(name, source, code, args = []) {
  const result = execute('dotnet', [compiler, 'diagnostics', write(name + '.ns', source), ...args]);
  assert.equal(result.status, 1, result.stdout + result.stderr);
  const diagnostics = JSON.parse(result.stdout);
  const found = diagnostics.find(diagnostic => diagnostic.code === code);
  assert.ok(found, JSON.stringify(diagnostics));
  assert.equal(found.severity, 'error');
  return found;
}

function run(app, result, args = []) {
  const child = execute(runtime, ['run', ...args, app]);
  assert.equal(child.status, 0, child.stdout + child.stderr);
  const line = child.stdout.split('\n').find(line => line.startsWith('ROOT_OUTGOING: '));
  assert.ok(line, child.stdout);
  assert.deepEqual(JSON.parse(line.slice('ROOT_OUTGOING: '.length)), JSON.parse(result));
}

try {
  check('NS_V2_BARE_CALL PASS yerel, şablon, nitelikli ve eski boru çağrıları', () => {
    const program = `
Nesne oluştur Komut: {
    Fiil oluştur çalış: { 9 tut. }
    Fiil oluştur özet: { 10 tut. }
}
Komut oluştur Durum: {}
Fiil oluştur hazır: { "hazır" tut. }
Fiil oluştur adım: { 7 tut. }
Fiil oluştur aktif mi: { 1 tut. }
Olay: adım.
hazır.
Durum'daki çalış.
(aktif mi) = 1 ise { Olay tut. }
Sonuç: Durum'daki özet.
Sonuç tut.
(>> adım) tut.
>> hazır.
>> Durum'daki çalış.
`;
    const output = compile('çıplak', program, ['--katı']);
    assert.equal(output.stderr, '');
    run(output.app, '[7,10,7]');
    const execution = execute(runtime, ['run', output.app]);
    for (const value of ['["hazır"]', '[9]'])
      assert.equal(execution.stdout.split('\n').filter(line => line.includes('CALLEE_OUTGOING') && line.endsWith(value)).length, 2);
  });

  check('NS_V2_BARE_IMPORT PASS nitelikli ve kat ile açılan sıfır argümanlı içe aktarım', () => {
    const library = join(root, 'mastar-kitap.nbl');
    const packageResult = execute('dotnet', [compiler, 'compile',
      write('mastar-kitap.ns', 'Fiil oluştur say: { 8 tut. }'),
      '--module', 'kitap', '--export', 'say', '--katı', '-o', library]);
    assert.equal(packageResult.status, 0, packageResult.stderr);
    const args = ['--reference', library, '--import', 'Kitap.say', 'kitap', 'say', '--katı'];
    const output = compile('çıplak içe aktarım', `
kat "kitap".
İlk: say.
İkinci: Kitap'daki say.
İlk tut.
İkinci tut.
(>> Kitap'daki saymak) tut.
`, args);
    run(output.app, '[8,8,8]', ['--lib', library]);
    assert.match(reject('içe aktarılmış referans', 'kat "kitap".\nAd: Kitap\'daki saymak.', 'E_FIIL_REF',
      args).message, /ABI 1.1/);
  });

  check('NS_V2_MASTAR PASS ünlü uyumu, tam ad önceliği, aktarım ve ABI çağrısı', () => {
    const source = `
Fiil oluştur topla: Tam Değer { (Değer + 1) tut. }
Fiil oluştur gör: { 11 tut. }
Fiil oluştur yeniden bağlan: { 12 tut. }
Fiil oluştur ye: { 13 tut. }
Fiil oluştur yemek: { 14 tut. }
Nesne oluştur Durum: { Fiil oluştur çalış: { 15 tut. } }
Komut Değeri: toplamak.
İkinci: Komut Değeri.
Görüş: gör'mek.
Yemek Değeri: ye'mek.
(3 >> İkinci) tut.
(5 ile topla'mak) tut.
(6 >> topla-mak) tut.
(>> Görüş) tut.
(>> görmek) tut.
(>> yeniden bağlanmak) tut.
yemek tut.
(>> Yemek Değeri) tut.
(>> Durum'daki çalışmak) tut.
(>> Durum'daki çalış'mak) tut.
`;
    const output = compile('mastar', source, ['--katı']);
    assert.equal(output.stderr, '');
    run(output.app, '[4,6,7,11,11,12,14,13,15,15]');
  });

  check('NS_V2_MASTAR_DIAGNOSTICS PASS çıplak parametreli fiil ve yanlış mastar eki', () => {
    const header = 'Fiil oluştur topla: Tam Değer { Değer tut. }\n';
    for (const source of ['topla.', 'Sonuç: topla.']) {
      const diagnostic = reject('argümansız', header + source, 'E_ARITY', ['--katı']);
      for (const hint of ['>>', 'ile', '-mak', '-mek'])
        assert.ok(diagnostic.message.includes(hint), diagnostic.message);
    }
    assert.match(reject('ünlü uyumu', header + "Sonuç: topla'mek.", 'E_FIIL_REF', ['--katı']).message, /-mak/);
  });

  check('Normal mod dört uyarıyı yayımlar ve tam adları ayrı bağlar', () => {
    const program = `
oluştur Saat: 3.
oluştur saat: 9.
Fiil oluştur Topla: Tam A, Tam B { (A + B) tut. }
Gösterge_Adı: 2.
Saat'in değeri, saat'in değeri >> Topla tut.
Gösterge_Adı tut.
`;
    const { app, stderr } = compile('uyarı', program);
    for (const code of ['U_NESNE_AD', 'U_FİİL_AD', 'U_BENZER_AD', 'U_KISA_AD'])
      assert.equal(stderr.split(code).length - 1, 1, stderr);
    run(app, '[12,2]');
    for (const code of ['U_NESNE_AD', 'U_FİİL_AD', 'U_BENZER_AD', 'U_KISA_AD'])
      reject('katı', program, code, ['--katı']);
  });

  check('Katı mod, kesin hatayla birlikte gelen ad uyarısını da hataya çevirir', () => {
    const code = 'oluştur saat: 1.\noluştur |sil|: 2.';
    reject('birlikte', code, 'E_ÇAKIŞMA', ['--katı']);
    reject('birlikte', code, 'U_NESNE_AD', ['--katı']);
  });

  check('Katı proje ayarı ve CLI çıktıdan önce tüm uyarıları reddeder', () => {
    mkdirSync(join(root, 'src'));
    write('src/main.ns', 'oluştur saat: 1.\nSaat\'in değeri tut.');
    write('nopen.project.json', '{ "name": "demet", "strict": true }');
    const result = execute('dotnet', [compiler, 'build', root]);
    assert.equal(result.status, 1, result.stdout + result.stderr);
    assert.match(result.stderr, /U_NESNE_AD/);
    write('nopen.project.json', '{ "name": "demet", "strict": false }');
    const normal = execute('dotnet', [compiler, 'build', root]);
    assert.equal(normal.status, 0, normal.stderr);
    const path = join(root, 'build', 'demet.app');
    const original = readFileSync(path);
    const strict = execute('dotnet', [compiler, 'build', root, '--katı']);
    assert.equal(strict.status, 1, strict.stderr);
    assert.deepEqual(readFileSync(path), original);
  });

  check('Kesin tanılar, eski operatörler ve tekli miras kilidi', () => {
    reject('fiil_tür', 'Fiil |selamla|: {}', 'E_TUR_OLUSTUR');
    reject('tablo_tür', 'Tablo Reçete: {}', 'E_TUR_OLUSTUR');
    reject('sayı_tür', 'Sayı Sayaç: 0.', 'E_TUR_OLUSTUR');
    reject('çoklu', 'Düğme, Tablo oluştur Gönder: {}', 'E_COKLU_MIRAS');
    reject('döngü', 'İkinci oluştur İlk: {} İlk oluştur İkinci: {}', 'E_TYPE');
    reject('çağrı', 'Fiil oluştur topla: {}\ntopla(1, 2).', 'E_CALL_SYNTAX');
    reject('nesne', 'Nesne oluştur Oda: {}\n>> Oda.', 'E_NOT_CALLABLE');
    reject('tür', 'Sayı oluştur Sayaç: 0.\nSayaç: "bir".', 'E_TYPE');
    reject('alan_türü', "Nesne oluştur Oda: { Durum: 1. } Oda'daki Durum: \"bir\".", 'E_TYPE');
    reject('tekli_değer_türü', 'oluştur Kaynak: 1. Kaynak oluştur Kopya: "bir".', 'E_TYPE');
    reject('veri_türü', 'Sayaç: 0.\nSayaç: "bir".', 'E_TYPE');
    reject('eski_kat', 'Nesne oluştur Oda: {}\nOda\'yı Temel Al.', 'E_UNRESOLVED');
    reject('eski_sil', 'oluştur Ad: 1. Ad\'ı yok et.', 'E_UNRESOLVED');
  });

  check('Yerleşik, üst kapsam, aynı dosya, .nst ve .nbl çakışma konumları', () => {
    assert.match(reject('yerleşik', 'oluştur |sil|: 1.', 'E_ÇAKIŞMA').message, /<yerleşik>:1:1/);
    const same = reject('çift', 'oluştur Ad: 1.\noluştur Ad: 2.', 'E_ÇAKIŞMA');
    assert.match(same.message, /çift\.ns:1:9/);
    assert.equal(same.primarySpan.start[1], 2);
    assert.match(reject('üst', 'Fiil oluştur aç: { oluştur Ad: 2. }\noluştur Ad: 1.', 'E_ÇAKIŞMA').message, /üst\.ns:1:/);
    const table = write('özel.nst', 'oluştur yap\nkat ekle\n');
    assert.match(reject('eşleme', 'oluştur |yap|: 1.', 'E_ÇAKIŞMA', ['--table', table]).message, /özel\.nst:1:9/);
    const dup = write('çift.nst', 'oluştur yap\nsil yap\n');
    assert.match(reject('tablo', '1 tut.', 'E_ÇAKIŞMA', ['--table', dup]).message, /çift\.nst:1:9/);
    const library = join(root, 'kitap.nbl');
    const exported = execute('dotnet', [compiler, 'compile', write('kitap.ns', '\nFiil oluştur basamak: { 7 tut. }'),
      '-o', library, '--module', 'kitap', '--export', 'basamak', '--katı']);
    assert.equal(exported.status, 0, exported.stderr);
    const imports = ['--reference', library, '--import', 'Kitap.basamak', 'kitap', 'basamak'];
    const collision = reject('kapsam', 'Fiil oluştur basamak: {}\nKitap\'ı kat.', 'E_ÇAKIŞMA', imports);
    assert.match(collision.message, /kapsam\.ns:1:14/);
    assert.match(collision.message, /kitap\.ns:2:14/);
    const alias = compile('kat', 'Kitap\'ı ekle.\n>> basamak tut.', [...imports, '--table', table, '--katı']);
    const live = execute(runtime, ['run', '--lib', library, alias.app]);
    assert.equal(live.status, 0, live.stderr);
    assert.match(live.stdout, /ROOT_OUTGOING: \[7\]/);
  });

  check('Sayı türü tam ve ondalıklı sayıları kabul eder', () => {
    const { app } = compile('sayı', "Sayı oluştur Sayaç: 0.5. Sayaç'ın değeri tut.", ['--katı']);
    run(app, '[0.5]');
  });

  check('özel alan, fiil, ayar ve çocuk zincirleme mirasa katılmaz', () => {
    const declarations = `
Nesne oluştur Kök: {
    Başlık: "Ortak".
    Fiil oluştur metin: Yazı İçerik { Başlık: İçerik. }
    Nesne oluştur Kalıcı: { Alan: 2. }
    özel "Yalnız" >> metin.
    özel Fiil oluştur an: { 7 tut. }
    özel Gizli: 9.
    özel Nesne oluştur Taslak: {
        Taslak: 0.
        Alan: 0.
        Fiil oluştur ayarla: Tam Değer { Alan: Değer. }
        5 >> ayarla.
    }
}
Kök oluştur Dal: { özel "Ara" >> metin. }
Dal oluştur Yaprak: {}
`;
    const { app, stderr } = compile('özel zincir', declarations + `
Kök'teki Başlık tut.
Kök'teki Gizli tut.
Kök'teki Taslak'taki Alan tut.
(>> Kök'teki an) tut.
Dal'daki Başlık tut.
Yaprak'taki Başlık tut.
Yaprak'taki Kalıcı'daki Alan tut.
`, ['--katı']);
    assert.equal(stderr, '');
    run(app, '["Yalnız",9,5,7,"Ara","Ortak",2]');
    for (const statement of ["Dal'daki Gizli tut.", "Yaprak'taki Taslak'taki Alan tut.", ">> Dal'daki an."]) {
      const result = execute('dotnet', [compiler, 'compile', write('özel eksik.ns', declarations + statement),
        '-o', join(root, 'özel eksik.app'), '--katı']);
      assert.equal(result.status, 1, result.stderr);
    }
    reject('özel kapsam', 'özel 1 tut.', 'E_OZEL');
    reject('özel yerleşik', 'oluştur |özel|: 1.', 'E_ÇAKIŞMA');
    const collision = write('özel-çakışma.nst', 'ise özel\n');
    reject('özel eşleme çakışması', '1 tut.', 'E_ÇAKIŞMA', ['--table', collision]);
  });

  check('özel .nst eşlemesi ayrı derlenen .nbl şablonunda korunur', () => {
    const table = write('yerinde.nst', 'özel yerinde\n');
    const library = join(root, 'özel-katman.nbl');
    const binary = execute('dotnet', [compiler, 'compile', write('özel-katman.ns', `
Nesne oluştur Kaynak: { Başlık: "Ortak". yerinde Başlık: "Yerel". }
`), '--table', table, '--module', 'kaynak', '--export', 'Kaynak', '--katı', '-o', library]);
    assert.equal(binary.status, 0, binary.stderr);
    const { app, stderr } = compile('özel kitaplık', `
kat "kaynak".
Kaynak oluştur Örnek: {}
Örnek'teki Başlık tut.
`, ['--reference', library, '--katı']);
    assert.equal(stderr, '');
    run(app, '["Ortak"]', ['--lib', library]);
  });

  check('Mevcut özel oturum bileşik adı kitaplıkta açılır', () => {
    const library = join(root, 'oturum.nbl');
    const binary = execute('dotnet', [compiler, 'compile', write('oturum.ns', `
Fiil oluştur özel oturum: { 7 tut. }
`), '--module', 'oturum', '--export', 'özel oturum', '--katı', '-o', library]);
    assert.equal(binary.status, 0, binary.stderr);
    const { app, stderr } = compile('bileşik ad', `
kat "oturum".
(>> özel oturum) tut.
`, ['--reference', library, '--katı']);
    assert.equal(stderr, '');
    run(app, '[7]', ['--lib', library]);
  });

  check('Zincirli şablon, bağımsız alanlar, doğal bağlam, çocuklar ve iç içe liste', () => {
    const { app } = compile('şablon', `
Düğme oluştur Kırmızı Düğme: {
    Başlık: "Temel".
    Fiil oluştur etiket: { Başlık tut. }
}
Kırmızı Düğme oluştur Gönder: { Başlık: "Gönder". }
Pencere oluştur Oda: {
    Tablo oluştur Reçete: {
        Sağ Alt Köşe >> sabitle.
        120 >> yükselt.
        60 >> genişlet.
        İçerik: [][]
    }
    Kırmızı Düğme oluştur Alt Düğme: { Başlık: "Alt". }
}
>> Kırmızı Düğme'deki etiket tut.
>> Gönder'deki etiket tut.
Oda'daki Reçete'deki Konum tut.
Oda'daki Reçete'deki Yükseklik tut.
Oda'daki Reçete'deki Genişlik tut.
Oda'daki Reçete'deki İçerik tut.
>> Oda'daki Alt Düğme'deki etiket tut.
`, ['--katı']);
    run(app, '["Temel","Gönder","Sağ Alt Köşe",120,60,[[]],"Alt"]');
  });

  const librarySource = `Sağ Alt Köşe: "Sağ Alt Köşe".
Kızıl Işıltı: "Kızıl Işıltı".
Nesne oluştur Pencere: { }
Nesne oluştur Tablo: {
    Konum: "Merkez".
    Yükseklik: 0.
    Genişlik: 0.
    İçerik: [].
    Fiil oluştur sabitle: Yazı Yer { Konum: Yer. }
    Fiil oluştur yükselt: Tam Ölçü { Yükseklik: Ölçü. }
    Fiil oluştur genişlet: Tam Ölçü { Genişlik: Ölçü. }
}
Nesne oluştur Düğme: {
    Başlık: "Düğme".
    Görünüm: "Düz".
    Fiil oluştur metin: Yazı İleti { Başlık: İleti. }
    Fiil oluştur efekt: Yazı Seçim { Görünüm: Seçim. }
    Fiil oluştur tıkla: { Başlık tut. }
}
Düğme oluştur Kırmızı Düğme: { Kızıl Işıltı >> efekt. }
Fiil oluştur bildir: { Kızıl Işıltı tut. }
`;
  mkdirSync(join(root, 'libs'));
  const arayuz = join(root, 'libs', 'arayüz.nbl');
  const libraryTable = write('şablon.nst', 'oluştur kur\nile aktar\n');
  const builtLibrary = execute('dotnet', [compiler, 'compile',
    write('arayüz.ns', librarySource.replaceAll('oluştur ', 'kur ').replaceAll(' >> ', ' aktar ')),
    '--module', 'arayüz', '--export', 'bildir', '--table', libraryTable, '--katı', '-o', arayuz]);
  assert.equal(builtLibrary.status, 0, builtLibrary.stdout + builtLibrary.stderr);
  assert.equal(builtLibrary.stderr, '');

  check('Tırnaklı kat, dış şablon zinciri, doğal fiiller ve otomatik çocuklar', () => {
    const source = `kat "arayüz".

Pencere oluştur Ana Ekran: {
    Tablo oluştur Reçete: {
        Sağ Alt Köşe >> sabitle.
        120 >> yükselt.
        60 >> genişlet.
        İçerik: [][]
    }
    Kırmızı Düğme oluştur Gönder: { "Kaydet" >> metin. }
    Düğme oluştur İptal: { }
}
Ana Ekran'daki Reçete'deki Konum tut.
Ana Ekran'daki Reçete'deki Yükseklik tut.
Ana Ekran'daki Reçete'deki Genişlik tut.
Ana Ekran'daki Reçete'deki İçerik tut.
Ana Ekran'daki Gönder'deki Görünüm tut.
Ana Ekran'daki İptal'deki Görünüm tut.
>> Ana Ekran'daki Gönder'deki tıkla tut.
>> bildir tut.
`;
    const { app, stderr } = compile('reçete', source, ['--katı']);
    assert.equal(stderr, '');
    run(app, '["Sağ Alt Köşe",120,60,[[]],"Kızıl Işıltı","Düz","Kaydet","Kızıl Işıltı"]', ['--lib', arayuz]);

    const legacy = compile('eski arayüz', `Arayüz'ü kat.\nTablo oluştur Reçete: {}\nReçete'deki Konum tut.`,
      ['--reference', arayuz, '--katı']);
    run(legacy.app, '["Merkez"]', ['--lib', arayuz]);
  });

  check('Kitaplıktan alınan şablon, sabit ve fiil çakışmaları iki kaynak konumu taşır', () => {
    for (const [name, statement, originalLine] of [
      ['şablon çakışması', 'Nesne oluştur Tablo: {}', 4],
      ['sabit çakışması', 'oluştur Sağ Alt Köşe: 1.', 1],
      ['fiil çakışması', 'Fiil oluştur bildir: {}', 21],
    ]) {
      const diagnostic = reject(name, 'kat "arayüz".\n' + statement, 'E_ÇAKIŞMA', ['--katı']);
      assert.match(diagnostic.message, new RegExp(`arayüz\\.ns:${originalLine}:`));
      assert.equal(diagnostic.primarySpan.start[1], 2);
    }
    reject('yol hatası', 'kat "../arayüz".', 'E_LINK', ['--katı']);
    reject('yok kitaplık', 'kat "yok".', 'E_LINK', ['--katı']);
    reject('sabit değişmez', 'kat "arayüz".\nSağ Alt Köşe: "Sol".', 'E_PERMISSION', ['--katı']);
    reject('dış tür kilidi', 'kat "arayüz".\nKırmızı Düğme Gönder: {}', 'E_TUR_OLUSTUR', ['--katı']);
    assert.match(reject('miras öncesi çakışma', 'kat "arayüz".\nTablo oluştur Tablo: {}', 'E_ÇAKIŞMA', ['--katı']).message,
      /arayüz\.ns:4:/);
    const alias = write('çakışan.nst', 'sil bildir\n');
    assert.match(reject('içe aktarılan operatör', 'kat "arayüz".', 'E_ÇAKIŞMA', ['--table', alias, '--katı']).message,
      /çakışan\.nst:1:5/);
  });

  check('Yalnız şablon içeren kitaplık ve proje bağımlılık yolu', () => {
    const project = join(root, 'arayüz-proje');
    mkdirSync(join(project, 'bağımlılıklar'), { recursive: true });
    const dependency = join(project, 'bağımlılıklar', 'model.nbl');
    const library = execute('dotnet', [compiler, 'compile', write('model.ns', 'Nesne oluştur Kart: { İçerik: [1, 2]. }'),
      '--module', 'model', '--katı', '-o', dependency]);
    assert.equal(library.status, 0, library.stderr);
    write('arayüz-proje/nopen.project.json', JSON.stringify({ name: 'uygulama', entry: 'main.ns',
      strict: true, dependencies: ['bağımlılıklar/model.nbl'] }));
    write('arayüz-proje/main.ns', 'kat "model".\nKart oluştur Reçete: {}\nReçete\'deki İçerik tut.');
    const result = execute('dotnet', [compiler, 'build', project, '--katı']);
    assert.equal(result.status, 0, result.stderr);
    run(join(project, 'build', 'uygulama.app'), '[[1,2]]', ['--lib', dependency]);

    const corrupted = Buffer.from(readFileSync(dependency));
    const section = Number(corrupted.readBigUInt64LE(48 + 13 * 32 + 8));
    corrupted.writeUInt32LE(0xffffffff, section + 4);
    const invalid = write('bozuk.nbl', corrupted);
    const rejected = execute('dotnet', [compiler, 'inspect-library', invalid]);
    assert.equal(rejected.status, 1, rejected.stdout + rejected.stderr);
    assert.match(rejected.stderr, /E_FORMAT/);
    const rejectedRuntime = execute(runtime, ['run', '--lib', invalid, join(project, 'build', 'uygulama.app')]);
    assert.equal(rejectedRuntime.status, 10, rejectedRuntime.stdout + rejectedRuntime.stderr);
    assert.match(rejectedRuntime.stderr, /Invalid template metadata envelope/);
  });

  check('Şablon mirası ayrı derlenen iki kitaplık üzerinden çözülür', () => {
    const bridge = join(root, 'libs', 'katman.nbl');
    const library = execute('dotnet', [compiler, 'compile',
      write('katman.ns', 'kat "arayüz".\nKırmızı Düğme oluştur Onay Düğmesi: { "Onayla" >> metin. }'),
      '--module', 'katman', '--export', 'Onay Düğmesi', '--katı', '-o', bridge]);
    assert.equal(library.status, 0, library.stderr);
    const { app, stderr } = compile('zincir', 'kat "katman".\nOnay Düğmesi oluştur Gönder: {}\n>> Gönder\'deki tıkla tut.', ['--katı']);
    assert.equal(stderr, '');
    run(app, '["Onayla"]', ['--lib', arayuz, '--lib', bridge]);
  });

  check('Depodaki örnekler ve çalışma zamanı kaynakları katı derlemede', () => {
    const examples = 'Examples/NS-COMPILER-FULL-001';
    const fixtures = 'Runtime/fixtures';
    const manifest = resolve(fixtures, 'std_native.npm2');
    let files = 0;
    function build(source, name, args = [], library = false) {
      const dest = join(root, name + (library ? '.nbl' : '.app'));
      const invocation = ['compile', resolve(source), '-o', dest, '--katı', ...args];
      const out = execute('dotnet', [compiler, ...invocation]);
      assert.equal(out.status, 0, source + '\n' + out.stderr);
      files++;
      return dest;
    }

    build('Examples/NS-009-S1/sample.ns', 'ornek');
    const modules = ['quantity', 'reserve', 'shipment', 'packaging', 'audit', 'warehouse',
      'dispatch', 'reconcile', 'report'];
    const libraries = [];
    for (const [index, name] of modules.entries()) {
      const references = libraries.flatMap(path => ['--reference', path]);
      if (index > 0) references.push('--import', 'g', modules[index - 1], 'f');
      libraries.push(build(`${examples}/${name}.ns`, name, ['--module', name, '--export', 'f', ...references], true));
    }
    const report = [...libraries.flatMap(path => ['--reference', path]), '--import', 'g', 'report', 'f'];
    const app = build(`${examples}/application.ns`, 'depo', report);
    const live = execute(runtime, ['run', ...libraries.flatMap(path => ['--lib', path]), app]);
    assert.equal(live.status, 0, live.stdout + live.stderr);
    assert.match(live.stdout, /ROOT_OUTGOING: \["Depo hareketi", 38\]/);
    for (const name of ['audit-root', 'stock', 'common', 'small'])
      build(`${examples}/project-v1/${name}.ns`, name, name === 'common' || name === 'small' ? [] : report);

    const exams = [
      ['bot', 'routes', ['yönlendir']],
      ['guess', 'rules', ['karşılaştır']],
      ['snake', 'rules', ['ilerle', 'sınırda']],
    ];
    for (const [name, part, symbols] of exams) {
      const library = build(`${examples}/exams/${name}-${part}.ns`, name,
        ['--module', name, ...symbols.flatMap(symbol => ['--export', symbol])], true);
      const args = ['--reference', library, ...symbols.flatMap(symbol => ['--import', symbol, name, symbol])];
      for (const shape of ['entry', 'round'])
        build(`${examples}/exams/${name}-${shape}.ns`, `${name}-${shape}`, args);
    }

    const math = build(`${fixtures}/11_nbl_math.ns`, 'math', ['--module', 'math', '--export', 'f'], true);
    const standard = [
      '01_arith_tut', '02_branch_loop', '03_call_static', '04_unsupported_guard', '05_dec_text',
      '06_list_group', '07_scope_block', '08_select_child', '09_repeat_child', '10_block2_unsupported_guard', '12_gc_stress',
    ];
    for (const name of standard) build(`${fixtures}/${name}.ns`, name);
    build(`${fixtures}/11_nbl_caller.ns`, 'caller', ['--reference', math, '--import', 'f', 'math', 'f']);
    build(`${fixtures}/13_block3_native_guard.ns`, 'guard', ['--native-manifest', manifest,
      '--native-import', 'f', 'demo', 'hesap']);
    build(`${fixtures}/14_e2e_session.ns`, 'session', ['--native-manifest', manifest, '--reference', math,
      '--import', 'ekle', 'math', 'f', '--native-import', 'hesap', 'demo', 'hesap', '--native-import', 'yaz', 'demo', 'yazdır']);
    assert.equal(files, 39);
  });

  console.log(`NS_V2_E2E_SUMMARY: PASS=${passed} FAIL=0`);
} finally {
  rmSync(root, { recursive: true, force: true });
}
