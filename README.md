# NopenScript

NopenScript, C# (.NET 10) derleyicisine (`Compiler/`) ve C11 sanal makinesi / gömülebilir çalışma zamanına (`Runtime/`) sahip, doğal Türkçe derlemeli programlama dilidir.

Dil ön yüzü NopenScript v2 sözdizimini kullanır. `.app` ve fiil kitaplıkları ABI 1.1, şablon içeren `.nbl` kitaplıkları ABI 1.2 kitaplık uzantısıyla yazılır. [Paket belirtimi](Specifications/NS-004-ABI-v1.1.md)

## Kullanım kılavuzları

- [Kitaplık derleme ve devralma](docs/kitaplik-kullanimi.md) gerçek bir `.nbl` üretir, dışa aktarımları inceler ve C11 çalışma zamanında örnek uygulamayı çalıştırır.
- [NopenUI ile masaüstü uygulaması](https://github.com/nopenstudio/NopenEngine/blob/main/docs/arayuz-kullanim.md) `arayüz.nbl`, bileşen ağacı ve Vulkan önizlemesini birleştirir.
- [NopenOS SDK ve Nopenium](https://github.com/nopenstudio/nopenos) sistem sağlayıcılarını ve QEMU masaüstünü belgeler.
- [Yerel MCP sunucusu](tools/nopen-mcp/README.md) kodlama araçlarına katı derleme, stil denetimi, SDK kataloğu ve çalışan örnekler sağlar.
- [Topluyo Bot SDK](https://github.com/nopenstudio/topluyo-ns) `Bot`, `Komut`, `Zamanlayıcı` ve `Duyuru` şablonlarının kurulumunu gösterir.

Sürüm arşivlerinde v1.1.x, dilin önceki `Temel Al` sözleşmesini kullanır. Aşağıdaki örnekler `kat` ve `--katı` desteği olan v2 kaynakları içindir. [NopenScript Releases](https://github.com/nopenstudio/NopenScript/releases)

## Başlangıç

```nopenscript
Fiil oluştur topla: Tam A, Tam B {
    (A + B) tut.
}

Sayı oluştur Sayaç: 12.
30, Sayaç'ın değeri >> topla tut.
```

Nesne ve şablon adları büyük harfle, fiil adları küçük harfle başlar. Adlarda Türkçe karakterler ve doğal kelime araları kullanılır. `oluştur`, `ise`, `değil`, `tekrarla`, `tut`, `sil`, `ile` ve `kat` tek kelimeli operatörlerdir. Kapsama kütüphane eklemek için `kat "matematik".` veya `Matematik'i kat.` yazın. [Dil anayasası](AGENTS.md)

`Fiil` ve diğer türlerden sonra `oluştur` gerekir. `|Sayaç|` ile `Sayaç` aynı adı bildirir. `30, 12 ile topla` ve `30, 12 >> topla` aynı çağrıyı yapar. Parantezler ifadeleri gruplar. Parantezli çağrılar `E_CALL_SYNTAX` alır.

Parametresiz fiiller tek başına veya değer konumunda çağrılabilir. `hazır.`, `Olay: adım.` ve `Durum'daki çalış.` doğrudan çağrıdır. `>> adım` çalışmaya devam eder. Parametreli fiillere argümanları `>>` veya `ile` ile verin.

Bir fiili çağırmadan seçmek için ünlü uyumuna göre `-mak` veya `-mek` ekleyin. `toplamak` ve `topla'mak` aynı fiili seçer. Önce tam ada bakılır. Gerçekten `yemek` adını taşıyan bir tanım korunur. Yerel fiil referansları `Komut Değeri: toplamak.` gibi saklanabilir ve `30, 12 >> Komut Değeri` ile çağrılabilir. İçe aktarılan veya alıcıya bağlı fiiller mastarla doğrudan çağrı hedefi olabilir. ABI 1.1 bunları yerel fiil değeri olarak saklamaya çalışınca `E_FIIL_REF` verir.

Standart konsol sağlayıcısını kullanan projelerde `"Merhaba" >> yaz.` satır sonu ekler ve `"Merhaba " >> bas.` aynı satırda kalır. Açık native bağlamada kaynak adı `yaz`, ABI sembolü `yazdır` olarak seçilir.

## Tekli şablon mirası

```nopenscript
Düğme oluştur Kırmızı Düğme: {
    Renk: "Kırmızı".
}

Pencere oluştur Ekran: {
    Tablo oluştur Reçete: {
        Sağ Alt Köşe >> sabitle.
        120 >> yükselt.
        60 >> genişlet.
        İçerik: [][]
    }
    Kırmızı Düğme oluştur Gönder: { Başlık: "Gönder". }
}

Ekran'daki Gönder'deki Renk tut.
```

Her şablon örneği miras alanlarını ve fiillerini kendi kapsamında alır. `İçerik: [][]` ilk satırı boş olan bir iç içe liste oluşturur. Blokta oluşturulan nesnelere `'daki` ile üst nesne üzerinden erişilir. Çakışan bildirim ve birden fazla üst şablon derlemeyi durdurur.

Nesne bloğunda `özel` bir alanı, fiili, ayarı ya da çocuğu tanımlandığı nesneye bağlar. Türeyen şablonlar öteki üyeleri devralır. Örneğin `özel "Örnek" >> metin.` sadece o nesnede çalışır. `.nst` tablosunda `özel yerinde` gibi bir eşleme kullanılabilir. Bu eşleme kitaplık şablonlarıyla birlikte taşınır.

### Şablon kitaplıkları

`.nbl` kaynağındaki üst düzey nesne bildirimleri şablon olarak dışa açılır. `Sağ Alt Köşe: "Sağ Alt Köşe".` gibi üst düzey değişmez bildirimleri sabit olarak dışa açılır. Şablon gövdesi varsayılan alanları, iç fiilleri ve alt nesneleri tanımlar. Üst düzey fiiller `--export` ile seçilir.

```nopenscript
Kızıl Işıltı: "Kızıl Işıltı".
Nesne oluştur Düğme: {
    Başlık: "Düğme".
    Fiil oluştur metin: Yazı İleti { Başlık: İleti. }
}
```

`compile arayüz.ns --module arayüz -o libs/arayüz.nbl --katı` komutuyla bu kitaplığı oluşturun. `kat "arayüz".` kaynak dosyaya göre `libs/arayüz.nbl` dosyasını veya `--reference` ile verilen aynı modülü açar. Projeler `libsDir` ve proje köküne göre çözümlenen `"dependencies": ["paketler/arayüz.nbl"]` yollarını kullanabilir. `kat` bildirimi dosya kapsamında yazılır.

```nopenscript
kat "arayüz".
Düğme oluştur Gönder: { "Kaydet" >> metin. }
Gönder'deki Başlık tut.
```

## Uyarılar ve `--katı`

Adın yanlış harf büyüklüğü, yalnızca harf büyüklüğüyle ayrılan adlar ve kısa Türkçe adlandırma kusurları varsayılan derlemede uyarı olarak gösterilir. `--katı` ya da `nopen.project.json` içindeki `"strict": true` bunları hataya dönüştürür.

```sh
dotnet Compiler/bin/Release/net10.0/Nopen.Compiler.dll compile Örnek.ns -o Örnek.app --katı
```

`E_ÇAKIŞMA` ilk ve çakışan bildirimlerin konumlarını gösterir. Eksik `oluştur` için `E_TUR_OLUSTUR`, nesneyi çağırma için `E_NOT_CALLABLE`, çoklu miras için `E_COKLU_MIRAS` ve uygunsuz atama için `E_TYPE` kullanılır.

## `.nst` operatör eşlemeleri

```text
oluştur yap
sil kaldır
tut dön
ile bağla
kat ekle
```

Her satır bir kanonik operatör ve bir takma ad taşır. Proje manifestinde `"table": "nopen.nst"` ile tablo kaynaklara ve kütüphanelere uygulanır. Çakışan takma adlar `E_ÇAKIŞMA` alır. Proje yolları kök dizini dışına taşamaz.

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
node Tests/e2e-v2-runtime.mjs
```

### Yerel Modül Nesneleri (NPM2)

NPM2 sağlayıcıları `os.metin`, `os.ag` gibi nitelikli kimlikler kullanır ve boşluklu doğal Türkçe takma adlarla bağlanır:

```nopenscript
Ölçü: "İzmir" >> Metin'deki Uzunluk.
Ölçü tut.
```

Gömülü uygulamalar `nopen_embed_register_native` veya `nopen_embed_load_native_with_context` ile yerel sağlayıcı kaydedebilir; `on_stdout` (`yazdır`/`sayıyazdır`) ve `on_stdout_raw` (`bas`, satır atlamasız anında çıktı) geri çağrılarıyla konsol akışını yönetebilir.

## Lisans

NopenScript derleyicisi ve C11 çalışma zamanı [Apache-2.0](LICENSE) ile lisanslanır. Unicode verisi kendi [Unicode lisansı](Compiler/Syntax/Unicode-LICENSE.txt) kapsamındadır. Nopen Studio’nun [NopenScript paket kataloğu](https://github.com/nopenstudio/ns-packages) ve [Topluyo Bot SDK’sı](https://github.com/nopenstudio/topluyo-ns) MIT kapsamındadır. [Telif bildirimi](NOTICE)
