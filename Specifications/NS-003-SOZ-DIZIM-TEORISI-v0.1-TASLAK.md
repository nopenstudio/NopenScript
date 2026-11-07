---
title: "Nopen Script | Söz Dizim Teorisi"
version: "0.1-taslak"
date: "2026-11-07"
status: "OWNER REVIEW PENDING; NOT NORMATIVE"
issue: 5
---

# Nopen Script | Söz Dizim Teorisi v0.1

> **NS-003 MİMARİ TASLAĞI.** Bu dosya tasarım görüşmelerini birleştiren bir **teori metnidir**, henüz derleyiciye uygulanabilecek donmuş gramer değildir. İşaretler: **[K]** sahibin belirttiği yön; **[Ö]** öneri; **[A]** açık karar; **[T]** tarihsel.

## 1. Tasarım hedefi

Nopen Script, Türkçe dilbilgisinin sınırlı ve kesin bir alt kümesiyle **nesnelere erişen ve fiilleri çalıştıran** derlenebilir bir dil olacak. Örnek kökeni:

```text
Ekran'a "Merhaba" yazdır.
Ekran'ı Yenile.
```

Nopen Compiler **C# ile derler**, kaynak yorumlamaz. Nopen Runtime **C ile derlenmiş işlemleri yürütür**. Runtime Türkçe sözdizimini çözmez; adlar, ekler ve çağrıların anlamı derleme sırasında karara bağlanır. GNU bağımsız NopenOS hedefi yerel adaptör gerektirir.

Temel kullanıcı kavramı **Nesne**. Bir nesnenin verisi, çocuk nesneleri ve tercihen çalıştırılabilir fiil davranışı olabilir. **Liste = nesnenin taşıyabildiği veri**, nesnenin tüm kimliği değil.

## 2. Nesne, Veri, Fiil

**[Ö]** Soyut model:

```text
Nesne:
  kimlik / isim
  veri: (isteğe bağlı, varsayılanı yeniden kararlaştırılacak)
  alt_nesneler: isim -> nesne
  fiil: opsiyonel çalıştırılabilir Komut
```

Eski karar: yeni oluşturulan nesne/variable boş listeydi. **[A]** Yeni teoride nesnenin **veri alanı** varsayılan olarak boş liste kalabilir; ama nesnenin kendisi yalnızca bir liste değildir. Sessizce eski modeli silmiyoruz.

Tarihsel veri adları: **Tam Sayı, Ondalıklı Sayı, Byte, Yazı, Karakter, Komut, Liste, Macro Name**. **[A]** Bu kategorilerin hangileri çalışma zamanı tipi, hangileri yalnızca derleyici türü? Macro Name `|İsim|` ile adlandırma verisidir; çalışma zamanında kelimeyi tutmak gerekmeyebilir. **Nesne otomatik dokuzuncu veri türü değildir.**

Fiil, kullanıcı tarafından veya sistem kütüphanesinde tanımlanabilen **çalıştırılabilir nesnedir**. Ayrı C#/Java tarzı class, kalıtım veya iki ayrı “kök/yönlendirici fonksiyon” türü şart değildir.

### İç içe nesne

**[K] Sahip örneği:**

```text
oluştur |Fonksiyon|: {
    oluştur |Fonksiyon|: {
        ...
    }
}
```

**[Ö]** İki `Fonksiyon` adı farklı **kapsamların** parçasıdır; dıştaki nesne altında alt nesne olarak çözülebilir. **[A]** Çocuklar tanımda mı çağrıda mı oluşur? Aynı kapsamda isim çakışması nasıl ele alınır? Görünürlük ve yakalanan çevre nedir?

## 3. Türkçe eklerle ad seçimi ve çağrı

**[K] Sahip tarafından incelenen yazımlar:**

```text
Ekran'dan Yenile.
Ekran'daki Yenile.
Ekran'ı Yenile.
```

| Biçim | İleri sürülen anlam | Statü |
|---|---|---|
| `Ekran'daki Yenile` | Ekran'ın içindeki `Yenile` nesnesine **referans** | [Ö] |
| `Ekran'dan Yenile` | Ekran kapsamından `Yenile` nesnesini **al**, çalıştırma | [K] yön, [A] ayrım |
| `Ekran'ı Yenile` | Ekran'ın `Yenile` fiilini **çağır** | [K] yön |
| `Yenile` (Ekran kapsamı içinde) | Parametresiz iç fiil çağrısı olabilir | [K] yön, [A] bağlam |
| `Yenile'mek` | Çalıştırma / nesneyi veri sayma için bir ek önerisi | [A] çift anlamlı |

**[A] Kritik:** `-dan` ve `-daki` aynı iç erişim mekanizmasını kullanabilir, ancak aynı sözdizimsel anlama sahip mi? `-mek/-mak` çağrı mı, yoksa çağrıyı baskılayıp nesne referansı elde etme mi? **Bir ek iki zıt işi aynı anda yapamaz.** Nihai gramer onayı olmadan uygulama yasak.

**[Ö] Compiler'ın iç modeli**: önce `Ekran` adını çöz, sonra çocuk `Yenile` adını çöz; kullanıldığı bağlam **referans** ise nesneyi değer olarak taşı, **çağrı** ise çalıştırılabilirliğini doğrula ve çağır.

Türkçe ekler **sınırlı tabloyla** çözülür; doğal dil tahminine ihtiyaç yok. Örnek roller: `-a/-e` yönelim; `-ı/-i/-u/-ü` belirtme; `-dan/-den` kaynak/ayrılma; `-daki/-deki` niteleme ve iç erişim; `-ın/-in/-un/-ün` sahiplik. Hangi ekin tam olarak fiil-dispatch seçtiği ayrıca kesinleşecek.

## 4. Çağrı ile nesne referansı farklıdır

```text
Ekran'daki Yenile.     // kavramsal: fiil nesnesinin referansı
Ekran'ı Yenile.        // kavramsal: o fiili çalıştır
```

`Ekran` veya `Yenile` tanımlı değilse hata; `Yenile` çalıştırılabilir değilse çağrı hatası. Derleyici otomatik bir `Yenile` fonksiyonu icat etmez.

### Çok sözcüklü fiiller

```text
Konsol'dan Veri Oku.
```

`Veri Oku` tek bir Macro Name / fiil adı olabilir. Parser, kayıtlı adlarla çözümleme yapmalı; `Oku` ve `Veri Oku` gibi birden çok olası yorum varsa hangi adın seçileceği kesin olarak belgelenmeli ve belirsizlik reddedilmeli.

### Türe adanmış fiil ve örtük alıcı

**[K] Tarihsel tasarım örneği:**

```text
&|yazdır|, |veri|: Nesne~{
    bu'daki veri: bu'daki veri + "\n" + veri
};
```

**[Ö]** `Nesne~` fiilin hedef aldığı veri/nesne ailesini, `bu` bu çağrıdaki alıcı nesneyi işaret edebilir. Bu, türlere atanmış fiiller fikridir, ayrı veri türü değildir. `fiil oluştur |Ekran|: ...` ifadesinde `fiil` bir **çağrılabilirlik niteliği** olabilir; C#'ın `static public class` sözdizimine benzerlik yalnızca *ön niteleyici* düzeyindedir.

**[A]** `bu` referansının sahipliği, değiştirilebilirliği, tip eşleme, argüman sırası, `Nesne~` ile `fiil` arasındaki ilişki henüz donmadı. Eski toplama kuralı boş listeyi hata saydığı için bu `yazdır` gövdesinin doğrudan çalışır olduğunu iddia edemeyiz.

## 5. Ekran ve Konsol ayrı hizmetlerdir

```text
Ekran'a "Merhaba" ekle.
Ekran'ı Yenile.
```

**[Ö]** `Ekran` sunulacak içeriğin hazırlandığı bir nesne; `ekle` ona veri ekleyen fiil; `Yenile` arka uç çizim hizmetinin görünür görüntüyü güncelleyen fiili. Bu, her nesnenin evrensel `Yenile` operatörü bulunduğu anlamına gelmez.

`Konsol` ise UTF-8 metin akışı / terminal hizmetidir; normal terminal akışı kendi başına zorunlu FPS döngüsü demek değildir. `Konsol` ve `Ekran` aynı kelimeyle anlatılmamalıdır.

**[A]** Yenile sonrasında hazırlanmış içerik kalıyor mu, tüketiliyor mu? Servis bulunamazsa hata nedir? Bunlar cihaz/kütüphane sözleşmesinde tanımlanacak.

## 6. Öteki sözdizimi kararları

- `oluştur |Ad|` ad bildirimi; `|...|` gerçek Macro Name ayıracıdır.
- `:` atama/gövde bağlama; `{ }` liste ve gövde için iki ayrı bağlamda geçebilir.
- `+ - * /` aritmetik; `=` eşitlik.
- **[K]** Koşul `eğer` değil, son eklenen `ise`: `10 = 9 ise: ...`.
- **[K]** `tekrarla;` sayısal sayaç veya liste operatörü olmak zorunda değil, örnekte tek başına.
- **[K]** `Al` rastgele öneri idi; onaylı çekirdek operatör değil.
- **[A]** `Tut`, `tekrarla` hedefi, `>>` / `<<` yönü, `değil` önceliği ve tam ifade grameri kapanmadı.
- **[A]** `.` veya `;` komut bitişi? İkisi birden otomatik onaylı değildir.
- `.nt` operatör takma adları, `<proje adı>.xml` proje ayarı; eski `.no` / `Project.xml` tarihsel.

**[K] Sahip döngü örneği (henüz tam yürütülebilir değil):**

```text
oluştur |Fonksiyon|, |arg|: {
    arg = 10 değil ise: tekrarla;
    "başarılı" >> Konsol.Kayıt;
}
```

## 7. EBNF iskeleti (onaylı gramer değildir)

```ebnf
kaynak       = { bildirim | cumle } ;
bildirim     = [ "fiil" ], "oluştur", makro_ad,
               { ",", makro_ad }, [ ":", govde ], bitis? ;
makro_ad     = "|", makro_icerik, "|" ;
govde        = "{", { bildirim | cumle }, "}" ;
alt_secim    = ad, ek_daki, ad ;
kaynak_secim = ad, ek_dan, ad ;
fiil_cagri   = ad, ek_belirtme, fiil_ad, [ argumanlar ] ;
cumle        = (alt_secim | kaynak_secim | fiil_cagri), bitis ;
bitis        = "." | ";" ;
```

`bitis` alternatifleri dahil **tüm satırlar öneri iskeletidir**. Adların kapsamı, ek üretimi, öncelik ve argüman sırası tamamlanmadan derleyiciye uygulanmaz.

### Lexer sözleşmesi

UTF-8 kaynak; uygun Unicode normalizasyonu ve Türkçe `I/ı/İ/i` testleri; karakter literali `'A'` ile ek `Ekran'ı` ayrımı; Macro Name içinde boşluk ve Türkçe harf; `.` cümle sonu, sayı veya üye ayırıcı çakışması; kaynak dosya/satır/sütun hata konumu. Hatalı eklerden otomatik tahmin yürütme yok.

## 8. Derlenmiş C kütüphaneleri sistem nesnesi olurken

**C'de class oluşturmuyoruz.** C fonksiyonları, Nopen Runtime'ın nesne ağacına **fiil kaydı** olarak ekleniyor:

```text
Nopen kaynak (.ns)
   |
C# Compiler -> isim + Türkçe ek + veri türü + fiil çağrı çözümü
   |
derlenmiş .app / .nbl
   |
C Runtime -> nesne/fiil kayıt defteri -> yerel çağrı
   |
C platform kütüphanesi -> terminal, ekran, dosya, zaman
```

### Önerilen C ABI v1 (henüz uygulanmamış)

```c
#include <stddef.h>
#include <stdint.h>

typedef struct NopenHost NopenHost;
typedef struct NopenObject NopenObject;
typedef struct NopenValue NopenValue;
typedef int32_t NopenStatus;

typedef NopenStatus (*NopenNativeFn)(
    NopenHost *host, NopenObject *bu,
    const NopenValue *args, size_t argc, NopenValue *out);

typedef struct NopenNativeApiV1 {
    uint32_t abi_version;
    NopenStatus (*register_fiil)(
        NopenHost *host, const char *owner_path_utf8,
        const char *fiil_name_utf8, NopenNativeFn callback);
} NopenNativeApiV1;

/* Modülün dışa aktaracağı önerilen isim: */
NopenStatus nopen_module_init_v1(
    NopenHost *host, const NopenNativeApiV1 *api);
```

Bu öneri **gerçek çalışan bir başlık değildir**. Bellek sahipliği/ömür, fonksiyon çağırma konvansiyonu, NopenValue ayrıntıları, ABI sürüm tablosu ve hata kodları ayrıca onaylanmalıdır. C fonksiyonları, `Sistem.Ekran.Yenile` veya `Sistem.Konsol.Yazdır` gibi Nopen fiil kayıtlarına karşılık gelebilir. C pointer'ları kaynak dile açılmaz.

| Biçim | Anlam |
|---|---|
| `.nbl` | Nopen bytecode kütüphanesi; Nopen Runtime yürütür |
| `.so` | Linux native shared library; platform loader + C ABI |
| `.dll` | Windows native library; platform loader + C ABI |
| `.a` / `.lib` | Statik yerel kütüphane; önceden link gerekir |
| `.app` | Nopen derlenmiş uygulama (iç format henüz açık) |
| `.hardapp` | İleri aşama yerel makine-kodu hedefi |

Windows için `LoadLibraryEx` / `GetProcAddress`, Linux için `dlopen` / `dlsym` kullanılabilir. **Güvenilmeyen DLL/.so kod çalıştırır; otomatik yüklemek yasak olmalıdır.** NopenOS GNU kullanıcı alanına bağımlı olmamalı; platform adaptörü ve libc seçimi ayrı derlenmelidir.

### C native hizmet kaydı örneği

```text
Sistem
  Konsol
    Yazdır  -> np_console_write
    Temizle -> np_console_clear
  Ekran
    Yenile  -> np_screen_present
    Kapat   -> np_screen_close
```

Bu C++/C# sınıf ağacı değil: **Nopen nesne/isim kaydı**. C modülünün statik veya dinamik olarak bağlanması kaynak sözdizimini değiştirmemelidir. Native modüllerde sürümlü manifest, güvenli arama yolları, ad çakışma ve yetki kontrolleri gerekir.

## 9. Pozitif / negatif test yaklaşımı

- `Ekran'daki Yenile`: alt fiil referansı; olmayan isim: **REF_NOT_FOUND**.
- `Ekran'dan Yenile`: kaynak kapsamından nesne seçimi; otomatik çağrı **olmamalı** (son onay gerekli).
- `Ekran'ı Yenile`: fiil çağrısı; çağrılabilir değilse **NOT_CALLABLE**.
- İki aynı isimli iç nesne: kapsam ve çakışma politikası doğrulanmalı.
- `Ekran'a "Merhaba" ekle.` ve `Ekran'ı Yenile.`: iki ayrı fiil ve ayrı yan etki.
- C ABI yanlış sürüm: **yüklemeyi reddet**, rastgele native sembol çalıştırma yok.
- Türkçe Unicode ekleri, makro isimleri, çok sözcüklü fiiller, yanlış noktalama ve belirsiz çağrılar ayrı testler.

Bu hata isimleri öneridir, derleyicide henüz mevcut değildir.

## 10. NS-003 kabul edilmeden kapanmayacak kararlar

| Kod | Sahip onayı gereken nokta |
|---|---|
| D01 | Nesne ≠ Liste: varsayılan boş veri listesi kabul mü? |
| D02 | `-dan` ve `-daki` aynı iç seçimin hangi farklı biçimleri? |
| D03 | `-ı/-i/-u/-ü` her zaman çağrı mı; veri nesnesinde ne olur? |
| D04 | `-mek/-mak` tam olarak **çalıştır** mı **referans elde et** mi? |
| D05 | `fiil oluştur` çağrılabilirlik niteliği mi? |
| D06 | `-a/-e` harici fiil alıcısı/argüman rolü mü? |
| D07 | İç nesneler tanımda mı çağrıda mı yaratılır, görünürlük? |
| D08 | `:` ataması, tek veri/listenin soyut temsili, `{ }` ayrımı |
| D09 | `Tut`, `tekrarla`, `>>`, `değil`, koşul öncelikleri |
| D10 | `.` / `;` sonlandırma ve fiil çağrı grameri |
| D11 | `.nt` takma adları, Unicode kuralları, XML şeması |
| D12 | C native ABI v1 sürüm, sahiplik, yetki ve paketleme |

**KABUL KAPISI:** Onaylı sözdizimi, gramer, her kural için pozitif/negatif örnekler, golden testler ve bağımsız PR incelemesi olmadan NS-003 “tamamlandı” sayılmaz. Bu dosya bu kapıya hazırlıktır.

## 11. Kaynaklar

- Nopen Script: [yol haritası #3](https://github.com/nopenstudio/NopenScript/issues/3), [NS-003 #5](https://github.com/nopenstudio/NopenScript/issues/5), [taslak PR #2](https://github.com/nopenstudio/NopenScript/pull/2), [NS-002 PR #21](https://github.com/nopenstudio/NopenScript/pull/21).
- Lua C API ve kütüphaneler: https://www.lua.org/manual/5.4/manual.html
- Python C extension modules: https://docs.python.org/3/c-api/extension-modules.html
- Linux dlopen: https://man7.org/linux/man-pages/man3/dlopen.3.html
- Windows GetProcAddress: https://learn.microsoft.com/en-us/windows/win32/api/libloaderapi/nf-libloaderapi-getprocaddress
- Windows DLL arama düzeni: https://learn.microsoft.com/en-us/windows/win32/dlls/dynamic-link-library-search-order
- Rust isim kapsamı: https://doc.rust-lang.org/reference/names/name-resolution.html
- Linux GNU-dışı libc örneği: https://wiki.musl-libc.org/

**Sürüm kaydı:** 2026-11-07, v0.1-taslak: nesne/fiil kuramı; Türkçe erişim/çağrı; native C modül köprüsü; açık kararlar. Kaynaklar teknik karşılaştırmadır, Nopen Script tasarım onayı yerine geçmez.
