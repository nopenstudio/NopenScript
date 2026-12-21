# NopenScript — Dil Sözleşmesi ve Mimari Temel (NS-STANDARD-NST)

Durum: **Tek standart `.ns` sözleşmesi (ABI 1.1 + `.nst` N-yönlü operatör tablosu)**. Eski v6.0 ön yüz modu, `--lang` sürüm dallanması ve `.ns7` uzantı ayrımı kaldırılmıştır; tüm `.ns` dosyaları doğrudan ve varsayılan olarak bu standartla derlenir.

## 1. Bileşen Sınırı

- **Nopen Compiler (`Compiler/`, C# / .NET 10):** `.ns` kaynak kodunu ve isteğe bağlı `.nst` operatör tablosunu çözümler, doğrular ve ABI 1.1 ikili paketlerini (`.app`, `.nbl`) üretir. Kaynak kodu yorumlamaz.
- **Nopen Runtime (`Runtime/`, C11):** Yalnızca doğrulanmış ABI 1.1 sayısal işlem kodlarını (`.app`, `.nbl`, `.npm2`) yürütür; Türkçe kaynak sözdizimi ayrıştırmaz.
- **Tek kaynak uzantısı:** `.ns`. Operatör değiştirme tablosu uzantısı: `.nst`. Proje manifesti: `nopen.project.json`.

## 2. Üç Temel Kavram: Nesne – Veri – Operatör

### 2.1. Veri (Saf Veri)
- Doğrudan `:` ile bağlanan değer odaklı değişkenlerdir (`Toplam Puan: 42.`, `Devam: Doğru.`, `Kullanıcı Adı: "Ali".`).
- Boşluklu çok kelimeli Türkçe isimler desteklenir. Değişken, nesne ve parametre adlarında kesme işareti (`'` / `’`) kesinlikle yasaktır.
- Saf veride gereksiz rol eki kullanımı derlemeyi durdurmaz; `W_PURE_DATA_ROLE` (`Saf veride güvenlik operatörü gerekmez.`) uyarısı üretir.

### 2.2. Nesne (Canlı NESNE)
- `oluştur |Ad|.`, `oluştur |Ad|: <değer>.` veya `oluştur |Ad|: { ... }` ile oluşturulan kalıcı, durumlu varlıklardır (`tekrarla.` döngülerinde `IS_INIT`/`HAS_CHILD` korumasıyla yeniden sıfırlanmaz).
- İç fiiller canlı nesne gövdesi içinde `fiil oluştur |Ad|: ... { ... }` ile tanımlanır (`PREP_INNER` / `CALL_INNER` / `SELF`).
- Canlı nesneler doğrudan matematik/eşitlik işlemine sokulamaz (`E_TYPE`); kesme işaretiyle ayrılan 5 rol ekiyle erişilir:
  - **Okuma (Read):** `'ın/'in/'un/'ün/'nın/'nin/'nun/'nün değeri`
  - **Giriş (Enter):** `'daki/'deki/'taki/'teki/'ndaki/'ndeki <Alan>`
  - **Aktarım (Transfer):** `'a/'e/'ya/'ye`
  - **Yapılandırma (Configure):** `'ı/'i/'u/'ü/'yı/'yi/'yu/'yü/'nı/'ni/'nu/'nü`
  - **İçerik/Kaynak (Inner):** `'dan/'den/'tan/'ten/'ndan/'nden`
  - Eğik kesme işareti (`’`) otomatik olarak düz kesmeye (`'`) normalize edilir; karakter sabitleri (`'a'`) ile çakışmaz.
- **Yıkım (`sil`):** Canlı nesneler tek kelimeli **`sil`** operatörü ile yok edilir (`Panel'i sil.` → ABI 1.1 `DESTROY 0x15`). Yıkım sonrası erişim C11 Runtime'da `E_NULL (7)` hatasıyla reddedilir. Eski iki kelimeli `yok et` yazımı kaldırılmıştır.

### 2.3. Operatör (Çekirdek Tek Kelimeli Anahtar Kelimeler)
- Lexer'daki tek kelimeli çekirdek operatörler:
  `oluştur`, `fiil`, `sil`, `ise`, `tekrarla`, `tut`, `değil`, `Doğru`, `Yanlış` (ayrıca bağlaç/öz-alıcı çekirdek kelimeleri `ile`, `bu`).
- `fiil oluştur` ayrı birleşik bir operatör değildir; iki tekil operatörün (`fiil` + `oluştur`) yan yana çalışmasıdır. Bu sayede `.nst` tablosunda ayrı ayrı yeniden adlandırılabilir (`func create`, `func yap`, `fiil create` vb.).

## 3. `.nst` (Nopen Script Table — N-Yönlü Operatör Değiştirme Tablosu)

- **Dosya biçimi:** Düz metin UTF-8 (`.nst`). Boş satırlar ve `#` ile başlayan yorum satırları yok sayılır.
- **Satır sözdizimi:** Her geçerli satır tam olarak 2 alan içerir: `<kanonik_operatör> <bağlayıcı>` (ör. `oluştur create`).
- **Katı doğrulama:**
  - Operatör ve bağlayıcı adları boşluk, `\n` veya kesme işareti (`'` / `’`) içeremez; 2'den az veya fazla sütun içeren satırlar `E_TABLE` derleme hatasıdır.
  - Bilinmeyen bir kanonik operatör yazılırsa `E_TABLE` derleme hatası verilir.
- **N-yönlü eşleme:** Orijinal Türkçe kanonik operatör her zaman geçerli kalır. Aynı operatöre sınırsız sayıda (2, 10, 200+) farklı bağlayıcı tanımlanabilir; tümü Lexer aşamasında kanonik operatör token'ına iner.
- **Çakışma kuralı:** Aynı bağlayıcı adı tabloda birden fazla kez kullanılırsa veya mevcut herhangi bir kanonik operatör adıyla çakışırsa derleyici tam olarak **`İki aynı operatör adı bulunamaz`** hata mesajıyla durur.
- **Ayrılmış kelime kuralı:** `.nst` ile tanımlanan her bağlayıcı o derlemede ayrılmış anahtar kelime sayılır; değişken, nesne, alan veya parametre adı olarak kullanılamaz.

## 4. Proje ve Güvenlik Sözleşmesi (`nopen.project.json`)

- `nopen new <proje_adı>` komutu `nopen.project.json`, `src/main.ns`, boş bir `nopen.nst` ve `libs/`, `assets/`, `build/` klasörlerini oluşturur.
- `nopen.project.json` içinde `"table": "nopen.nst"` isteğe bağlıdır; dosya boşsa veya yoksa standart Türkçe çalışır. Eski manifestlerdeki `"lang": "v0.7"` alanı hata vermeden açılır.
- Tekil derleme komutunda `--table <dosya.nst>` bayrağı desteklenir.
- **Yol güvenliği (`E_SECURITY`):** `entry`, `table`, `libsDir`, `assetsDir` ve `outDir` alanları proje kökü içinde göreceli yol olmak zorundadır; mutlak yollar, `..` traversal girişimleri ve proje dışına bakan symlink'ler `E_SECURITY` ile reddedilir.
- Manifestteki host politikaları varsayılan olarak reddedilir (`E_PERMISSION`); yalnızca açık `--allow-manifest-policies` veya `--allow-policy <spec>` bayraklarıyla etkinleştirilir.
