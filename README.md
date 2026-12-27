# NopenScript

NopenScript, C# (.NET 10) derleyicisine (`Compiler/`) ve C11 sanal makinesi / gömülebilir çalışma zamanına (`Runtime/`) sahip, **ABI 1.1** baytkod (`.app` / `.nbl`) hedefleyen doğal Türkçe derlemeli programlama dilidir.

Tüm `.ns` kaynak dosyaları tek bir birleşik NopenScript standardıyla derlenir.

## Hızlı Bakış

```nopenscript
// Gömülü operatörler her zaman küçük harfle başlar.
// `bas` ekrana anında yazar, otomatik satır atlamaz.
"Merhaba " >> bas.
"Dünya!\n" >> bas.

// `yazdır` ekrana yazar ve satır atlar.
"NopenScript hazır." >> yazdır.

// Değişkenler ve fiiller boşluklu doğal Türkçe ile yazılır.
oluştur |Topla|: Tam Sayı a, Tam Sayı b {
    (a + b) tut.
}
30, 12 >> Topla tut.
```

## NopenScript Kodlama Tertibi ve Dil Anayasası

Bu depoda ve tüm Nopen Studio projelerinde aşağıdaki kurallar bağlayıcıdır (ayrıntılı yapay zekâ ve geliştirici kılavuzu için [AGENTS.md](AGENTS.md)):

1. **Gömülü Operatör Kanunu:** Tüm gömülü operatörler **küçük harfle** başlar:
   - Çekirdek operatörler: `oluştur`, `fiil`, `sil`, `ise`, `değil`, `tekrarla`, `tut`, `ile`, `bu`, `temel al`
   - Gömülü G/Ç operatörleri: `bas` (anında ekrana yazar, otomatik satır atlamaz), `yazdır` (satır atlayarak yazar), `sayıyazdır`, `satıroku`, `yazıyaçevir`
2. **Boşluklu Doğal Türkçe (Kural A):** Geliştirici yüzeyinde bitişik `PascalCase`/`camelCase` (`İstekOluştur`, `MetinGönder`) kullanılmaz; doğrusu `İstek Oluştur`, `Metin Gönder` biçimindedir.
3. **Eksiksiz Türkçe Karakter (Kural B):** ASCII bozması (`BAGLANDI`, `zaman_asimi`, `Sayac`) yasaktır; doğrusu `BAĞLANDI`, `zaman aşımı`, `Sayaç`.
4. **Alt Çizgisiz Yüzey (Kural C):** Geliştirici yüzeyinde `snake_case` yasaktır; haricî protokol alanları yalnızca `// @wire` işaretli kapalı iç katmanda kalır.

## Temel Dil Modeli: Nesne – Veri – Operatör

1. **Veri (Pure Data)** — `:` ile bağlanan değer değişkenleri (`Toplam Puan: 42.`, `Kullanıcı Adı: "Ali".`). Çok sözcüklü Türkçe adlar desteklenir; değişken, nesne veya parametre adlarında kesme işareti (`'` / `’`) yasaktır.
2. **Nesne (Live Object)** — `oluştur |Ad|.` / `oluştur |Ad|: <değer>.` / `oluştur |Ad|: { ... }` ile oluşturulan durumlu varlıklar ve `fiil oluştur |Fiil|: ... { ... }` ile tanımlanan iç fiiller. Beş kesme ekiyle erişilir (`'in değeri` Okuma, `'daki`/`'taki` Giriş, `'a`/`'e` Aktarım, `'ı`/`'i`/`'u`/`'ü` Yapılandırma, `'dan`/`'den` İç Çağrı) ve `sil` operatörüyle yok edilir (`Panel'i sil.` → ABI 1.1 `DESTROY 0x15`).
3. **Operatör (Operator)** — Sözcük çözümleyicideki küçük harfli temel anahtar sözcükler (`oluştur`, `fiil`, `sil`, `ise`, `değil`, `tekrarla`, `tut`, `ile`, `bu`, `temel al`, `bas`, `yazdır`, `satıroku`, `sayıyazdır`, `yazıyaçevir`).

## Çağrı Sözleşmesi (`>>` / `ile`) ve `temel al`

**`oluştur` türü sağ taraftan belirler** (`[TÜR] oluştur |İSİM|: DEĞER.`):

| Kaynak | Sonuç |
| --- | --- |
| `oluştur \|Sayaç\|: 0.` | `Tam Sayı` |
| `oluştur \|Ad\|: "Ali".` | `Yazı` |
| `oluştur \|Topla\|: Tam Sayı a, Tam Sayı b { ... }` | `Fiil` (parametreli blok) |
| `oluştur \|Ekran\|: { ... }` | `Nesne` (parametresiz blok) |
| `fiil oluştur \|Selamla\|: { ... }` | parametresiz `Fiil` |

- **Yalnızca `Fiil` çalıştırılır.** Bir `Nesne` doğrudan çalıştırılamaz (`E_NOT_CALLABLE`).
- **Parantezli çağrı (`func(a, b)`) yasaktır (`E_PARSE`).** Parantezler yalnızca ifade gruplar (`(a + b)`). Çağrılar `30, 12 >> Topla tut.` veya `30, 12 ile Topla tut.` biçiminde soldan sağa zincirlenir.
- **`bas` vs `yazdır`:**
  - `"Merhaba " >> bas.` ve `"Dünya" >> bas.` aynı satırda birleşik `Merhaba Dünya` çıktısı üretir (otomatik satır atlamaz).
  - `"Merhaba Dünya" >> yazdır.` çıktıyı yazar ve satır atlar.
- **`temel al` operatörü:** Sürekli `Topluyo'daki ...` veya `HTTP'deki ...` yazmamak için modül/kütüphane/nesne kapsamını açar: `Topluyo'yu temel al.` (büyük harfli yazım da geriye dönük uyumluluk için desteklenir). Çoklu kapsam çakışmaları `E_AMBIG` ile derleme anında yakalanır.
- **Boşluklu Yerel Fiil Desteği:** `HTTP'deki İstek Oluştur`, `Sıkıştırma'daki Zip Oluştur`, `Koleksiyon'daki Sözlük'teki Sil` gibi `Oluştur`/`Sil` içeren çok sözcüklü yerel fiiller ayrıştırıcı ve bağlayıcı tarafından doğrudan desteklenir.

## `.nst` — Nopen Script Tablosu (Çok Yönlü Operatör Eşleme)

`.nst` dosyası, NopenScript'in küçük harfli kanonik operatörlerine isteğe bağlı tek sözcüklü takma adlar ekler:

```text
# Her etkin satır tam 2 alandan oluşur: <kanonik_operatör> <takma_ad>
oluştur create
oluştur yap
fiil func
sil destroy
tut return
ise if
değil not
tekrarla repeat
ile with
temel al use
```

- Orijinal Türkçe operatörler her zaman geçerli kalır; aynı operatöre birden fazla takma ad bağlanabilir.
- Çakışan takma adlar `İki aynı operatör adı bulunamaz` hatasıyla derlemeyi durdurur.
- `nopen.project.json` içinde `"table": "nopen.nst"` ile proje genelinde (kütüphaneler dâhil) uygulanır; tüm yollar proje kökü dışına taşma (`..`) ve sembolik bağ kaçışına karşı korunur (`E_SECURITY`).

## Bileşenler

- `Compiler/` — C# (.NET 10) `.ns` sözcük çözümleyici/ayrıştırıcı/bağlayıcı, `.nst` tablo yükleyici, ABI 1.1 IR doğrulayıcı, `.app`/`.nbl` üretici ve proje CLI (`new`, `build`, `run`, `compile`, `validate`, `diagnostics`, `inspect-library`).
- `Runtime/` — C11 ABI 1.1 baytkod doğrulayıcı, VM, GC, NPM2 yerel eklenti yükleyici ve gömülebilir C API (`include/nopen_embed.h`, `on_stdout` + satır atlamasız `on_stdout_raw`).
- `Specifications/` — Dil sözleşmesi (`FOUNDATION.md`) ve ABI 1.1 ikili biçim belirtimi (`NS-004-ABI-v1.1.md`).
- `Tests/` — Lexer/`.nst` uyumluluk testleri, derleyici/çalışma zamanı duman testleri ve canlı Derleyici → C11 Runtime E2E paketleri.
- `AGENTS.md` — Yapay zekâ ajanları ve katkıcılar için NopenScript Dil Anayasası.

## Gereksinimler

- .NET **10 SDK**
- CMake **3.20+** ve C11 derleyici (`gcc` / `clang` / MSVC)
- Node.js **22+** (E2E test paketleri için)

## Hızlı Başlangıç ve Doğrulama

```sh
# Derleyiciyi (Release) derle
dotnet build Compiler/Nopen.Compiler.csproj -c Release -nologo

# C11 çalışma zamanını (ASan/UBSan + embed API + CLI smoke) derle ve test et
make -C Runtime CC=gcc clean all test cli-smoke

# Proje oluştur, derle ve çalıştır
dotnet run --project Compiler/Nopen.Compiler.csproj -c Release --no-build -- new merhaba
dotnet run --project Compiler/Nopen.Compiler.csproj -c Release --no-build -- build merhaba
dotnet run --project Compiler/Nopen.Compiler.csproj -c Release --no-build -- run merhaba

# Tüm doğrulama kapıları
bash Tests/smoke-compiler.sh
dotnet run --project Tests/Lexer --configuration Release
bash Tests/smoke-runtime.sh
node Tests/e2e-compiler-runtime.mjs
node Tests/e2e-v07-runtime.mjs
node Tests/e2e-cli-project.mjs
```

### Yerel Modül Nesneleri (NPM2)

NPM2 sağlayıcıları `os.metin`, `os.ag` gibi nitelikli kimlikler kullanır ve boşluklu doğal Türkçe takma adlarla bağlanır:

```nopenscript
Ölçü: "İzmir" >> Metin'deki Uzunluk.
Ölçü tut.
```

Gömülü uygulamalar `nopen_embed_register_native` veya `nopen_embed_load_native_with_context` ile yerel sağlayıcı kaydedebilir; `on_stdout` (`yazdır`/`sayıyazdır`) ve `on_stdout_raw` (`bas`, satır atlamasız anında çıktı) geri çağrılarıyla konsol akışını yönetebilir.
