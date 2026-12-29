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

function run(app, result) {
  const child = execute(runtime, ['run', app]);
  assert.equal(child.status, 0, child.stdout + child.stderr);
  const line = child.stdout.split('\n').find(line => line.startsWith('ROOT_OUTGOING: '));
  assert.ok(line, child.stdout);
  assert.deepEqual(JSON.parse(line.slice('ROOT_OUTGOING: '.length)), JSON.parse(result));
}

try {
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
