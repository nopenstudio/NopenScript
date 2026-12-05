---
title: "Nopen Script | NS-003 Normatif Aday"
version: "0.4"
date: "2026-12-04"
status: "REVIEW_READY"
---

# Nopen Script | NS-003 v0.4

Normatif aday. **S** onaylı tasarım, **M** bu sürümün gözlemlenebilir mühendislik sözleşmesidir. #6 fiziksel ABI/bellek, #7 geniş golden corpus, #23 uygulama kabulüdür. Compiler C# yalnız derler. Runtime C kaynak metin veya Türkçe dil çözümlemez.

## 1. Kaynak ve token sözleşmesi · M1

Kaynak katı UTF-8. Başlangıç BOM ve CRLF kabul edilir. Hatalı byte E_UTF8, sıfır tabanlı byte offset; diğer tanılar 1 tabanlı satır ve Unicode scalar sütunu, yarı açık span. // yorum LF'ye kadar. İsim NFC, Türkçe I→ı ve İ→i, sonra Unicode 15.0.0 küçük harf eşlemesi. Bunlar Yazı/Karakter içeriğine uygulanmaz. Kelime Unicode Letter ile başlar, Letter/Mark/Decimal_Number ile devam eder. Alt çizgi ve ₀–₉ isim karakteri değildir. Macro Name iki çizgi arasında bir veya çok kelimedir, iç ayrıcı tek boşluğa kanonikleştirilir. Makro adı bildirime ayrılır, mevcut nesne/tür adı tekrar makro yapılmaz. oluştur, ise, değil, tekrarla, tut, ile, bu rezerve. Al, eğer, bitir, dön, fiil, Nesne~ eski tasarımların anahtarları olarak taşınmaz.

INT ASCII rakamlar, DEC iki rakam dizisi arasında bitişik tek nokta, BYTE 0x ve iki hex hane. Yazı çift, Karakter tek tırnaklı, Karakter tam bir scalar. Kaçışlar ters eğik çizgi, iki tırnak, n/r/t. Kelimeye bitişik düz/sağ apostrof ek sınırı, bağımsız tek tırnak karakter literalidir. Nokta iki bitişik kelime arasında qualified kütüphane adı, iki rakam arasında ondalık, INT + bitişik nokta ve Parametre… etiketi önünde parametre ordinalidir. Kalan nokta komut sonudur ve sonrasında trivia, dosya sonu veya sağ sınırlayıcı gerekir. Liste ve açık argüman ayırıcı virgüldür. ; geçersiz. Çok sözcüklü adlar kayıtlı tam adlardan çözülür; rastgele boşluk/ek tahmini yok.

Ek aileleri: Read ın/in/un/ün, nın/nin/nun/nün; Transfer a/e, ya/ye; Configure ı/i/u/ü, yı/yi/yu/yü, nı/ni/nu/nü; Inner dan/den/tan/ten, ndan/nden; Enter daki/deki/taki/teki, ndaki/ndeki. Apostrofsuz yazımda lexer kelimeyi bakir tutar; bağlayıcı bilinen taban+ek adaylarını üretir. Açık ek tabanı ayırmayı sabitler. Ayrı ek tokenı, literal, kapalı grup/liste/indis bitişiğinde kullanılır. Kök yerel çıplak fiil komutu, çağrılabilir hedefi ve sıfır açık argümanı doğrular. -mek/-mak tarihsel açma kısayolu v0.4 çekirdeğinde desteklenmez (M3). Operand olarak ad kendi kendine çağrılmaz.

Unicode sabit alt indis A₁₉, A_19_ ile aynı seçim AST'sini ve orijinal kaynağın span'ını üretir. Unicode ardışık alt rakam dizisi tek pozitif/0 aday INT'tir. Diğer matematiksel görsel alt indisler genel ASCII _ifade_ yazımına çevrilir; derleyici tipografik farklılık tahmin etmez. _ ayıracı bağlamı iç içe olabilir. Ctrl+B ve kayıpsız IDE görüntüleme hedefi, kaynak metin işlemenin önkoşulu değildir.

## 2. Tam çekirdek EBNF · M2

Büyük harf tokenları aşağıdaki rollerin bağlı adaylarıdır. Her kabulde kaynak bütünü, tek eşdeğer AST'ye indirgenir. Yer bağlamları kaynak sırasıyla korunur. Önce en iç ifade, sonra postfix indis, unary, çarpım/bölüm, toplam/fark, ile, =, değil, en son komut biçimi. Sağ/sol biçimlerinin bağlayıcısı yalnız komut seviyesindedir.

~~~ebnf
program: declaration* statement*
declaration: "CREATE" "MACRO" ("DOT" | "COLON" (body | signature body))
signature: type_ref ("COMMA" type_ref)*
type_ref: "MACRO" | "NAME"
body: "LB" program "RB"
statement: bind | conditional | repetition | emit | command | body | expression "DOT"
bind: "TARGET" "COLON" expression "DOT"
conditional: expression "IF" "COLON"? (body | statement)
repetition: "REPEAT" "DOT"
emit: operand "KEEP" "DOT" | expression "KEEP" "DOT"
command: invoke "DOT" | "BARE" "DOT" | pipeline "DOT"
pipeline: expression "RIGHT" "VERB" | "VERB" "LEFT" expression
invoke: inner | external | combined | grouped | indexed
inner: "ENTER"* "INNER" ("TRANSFER" | operand)? "VERB"
external: ("ENTER"* ("TRANSFER" | "CONFIGURE") | param_access) arguments? "VERB"
combined: "NAME" "WITH" operand "VERB"
grouped: postfix role "VERB"
indexed: "ENTER"* "NAME" selector+ role "VERB"
arguments: operand ("COMMA" operand)*
operand: param_access | postfix role?
param_access: "ORD" "PARAM_ROLE"
role: "R_TRANSFER" | "R_CONFIGURE" | "R_READ"
expression: equality "NOT"?
equality: grouping ("EQ" grouping)?
grouping: sum ("WITH" sum)*
sum: product (("PLUS" | "MINUS") product)*
product: unary (("STAR" | "SLASH") unary)*
unary: "MINUS" unary | postfix
postfix: primary selector*
selector: "SUB" expression ("COMMA" expression)* "SUB" | "SUBDIGITS"
primary: literal | list_value | "NAME" | "SELF" | read | "LP" expression "RP" | "LP" invoke "RP"
literal: "INT" | "DEC" | "BYTE" | "CHAR" | "TEXT"
list_value: "LS" (expression ("COMMA" expression)*)? "RS"
read: "ENTER"* "READ"
%import common.WS
%ignore WS
~~~

LS/RS [], LB/RB {}, LP/RP (), SUB _, SUBDIGITS alt rakam dizisi, WITH ile, KEEP tut, IF ise, NOT değil, REPEAT tekrarla, ord parametre öneki. TARGET bağlanabilir NAME/SELF, BARE noktalı yalın çağrı adayıdır. R_ ekleri literal veya kapalı ifade üzerinde; PARAM_ROLE, Parametre sözcüğüne eklenmiş rolü taşır. Slot sonlandırma ayırıcıları COLON, DOT, COMMA; EQ =; RIGHT/LEFT >>/<<; diğer sembolik işlemler isimleriyle eşlenir. Eklerin başına ENTER* eklemek, final rolü veya yazma yetkisini el değiştirmez. EBNF aynı AST'ye inen sözdizimi alternatiflerine izin verir; sade postfix veya expression Tut, gruplu veya indeksli hedef çakışması tek kanonik biçime iner. Tam callable sonuç ifadesi için çağrıyı () içine al. Bildirim ve ayrık gövde kendi kapanışıyla tamamlanır.

## 3. Nesne, çağrı ve yetki · S1, S2, M3

NESNE kimlik, sıralı Liste verisi, çocuk kapsamı ve isteğe bağlı Komut taşır. Sekiz kategori Tam Sayı, Ondalıklı Sayı, Byte, Karakter, Yazı, Komut, Liste, Macro Name. Macro Name derleme zamanı kategorisi; NESNE dokuzuncu tür değildir. Sıralı parametre imzalı oluştur bildirimi Fiil'dir; imzasız gövde NESNE kapsamıdır. Tür slotunda yeni Macro Name yeni nominal tür kaydıdır; mevcut nominal/yerleşik tür çıplaktır. İlk kez görülen |Yazı| için sahip örneği tarihsel bırakıldı; aday kaynakta yerleşik Yazı tekrar bildirilemez (E_DUPLICATE). Parametre ordinali bir tabanlıdır; ilk parametre özgün örnekte alıcıdır. İmza boşluğu statik arity, tip ve yetki doğrulamasıyla kapanır. Örtük üye parametresi bu ayrı alıcıdır; CallInner için owner, dış fiil için tanımlı alıcı slotu. Kök/alıcısız bu E_CONTEXT.

Bildirim isimleri en yakın leksik katmanda gövde önünde kaydedilir. Önce parametre/yereller, sonra alıcı çocukları ve dış leksik katmanlar. Aynı katman tekrar E_DUPLICATE, bir iç katmandaki gölgeleme geçerli. Virgül ayrı argümandır. Katalog (rol, nominal tür, tam fiil adı, imza) içerir. İsim/ek adayları pozisyon, scope, yetki ve tür ile elenir; birden çok farklı geçerli AST E_AMBIG; bilinmeyen veya uygun olmayan hiçbir aday hata. Dinamik çağrı aynı statik izin sınırına sahiptir ve Runtime efekt önkoşulunu tekrar doğrular; bilinmeyen gövde için imza/effect manifesti zorunlu.

| Ek / işlem | Aday rol |
| --- | --- |
| -ın Read | Veriyi gözler. Anlık immutable gözlem döndürür (M), kimlik/yetki devri yok. |
| -a Transfer | İmzası açık aktarım/append rolü; Configure veya genel okuma vermez. |
| -ı Configure | Hedef için okuma ve değiştirme isteği; Transfer/append içermez. |
| -dan CallInner | Owner içindeki izinli çocuk fiil, bu owner, isteğe bağlı ayrı transfer destination. |
| -daki Enter | Bir kapsam adımı. Read, Modify, Transfer ya da Call üretmez. |

Her çözüm adımında (erişim yolu, bağlı kimlik) taşınır. Kök slot ve nesne grant'ı ayrıdır. Bir sonraki yol için açık descendant grant gerekir, kanonik asıl adın izinleri alias yoluna kopyalanmaz. Her ara yol Enter, son yol talep edilen rol ve aynı kimlik üst sınırı ile denetlenir. İç fiilin çağrı grant'ı ayrı, destination Transfer ve nominal tip ayrı. Ordinal/indis bir değer seçer; yazma için tam hedef yola ve koordinata özel Configure grant'ı gerekir. Okuma veya görünür imza yazma yetkisi üretmez. Parametre veya bu borcu ilgili çağrı çerçevesiyle sınırlı, Bind veya geri dönen yetki sağlamaz.

Fiil gövdesinden slot bazında asgari rol gereksinimi çıkar. Harici kapsam kullanımı kendi manifest grant'ı ile çözülür. Rol isteği ve mevcut grant kesişir; eksik bit E_PERMISSION. -ı, Transfer talebinin yerine geçmez. Yalnız özneyle başlayan birleşik çağrı Konsol ile "Merhaba Dünya"yı yazdır. sözdiziminde ilk parametreye Transfer+Configure ister. Grup çağrısı (Konsol ile "Merhaba Dünya")yı yazdır. her öğeye Configure ister ve Transfer gerektiren yazdır gövdesinde reddedilir. Konsol'a "Merhaba Dünya"yı yazdır. yalnız ilk slot Transfer, ikinci slot Configure/Read gereksinimindeyse ve grant'ler uygunsa geçerli. Normal 9 ile 10 veri gruplaması yetkisiz salt değer işlemidir. Yeni -la/-le yok.

## 4. Değer, indis, Bind ve sil · S3, M4

Tam Sayı signed64; Ondalıklı Sayı sonlu binary64; Byte 0..255; Karakter Unicode scalar; Yazı scalar dizisi. Tip tag imzada/eşitlikte korunur. Aritmetik Byte'ı sayısal işlemde Tam Sayıya yükseltir; ondalıkla sonuç Ondalıklı. Tam bölme sıfıra doğru; taşma E_RANGE. + iki dolu listenin biri çok öğeliyse sıralı birleştirir; boşsa E_EMPTY; iki singleton türlerine göre sayı toplama veya iki Yazı birleştirme, uyumsuzsa E_TYPE. - × ÷ yalnız sayısal singleton. = sıra, uzunluk, iç yapı ve tag eşitliği; Komut karşılaştırılamaz. NULL kullanılma girişimi E_NULL. değil ve ise yalnız Tam Sayı singleton 0/1; eşitlik sonucu bu şekildedir.

Fiil ve operatör sonucu Liste. Sonuç paketinin tek öğesi, bir öğe bekleyen konumda çözülür. Açık Liste, arite 0/1 dahil, bir öğe olarak korunur. Boş işlem sonucu tek öğe bekleyen yerde boş Liste öğesi olarak paketlenir; çok öğe sonuç tek iç Liste olur. ile aynı seviyedeki zincirde soldan sağa her operandı bir öğe yapar; gruplu ile sonucu çok öğeliyse tek iç Liste. Örnekler 9 ile (5+5) → [9,10], 9 ile [5+5] → [9,[10]], 9 ile [10,20] → [9,[10,20]], 9 ile ([10,20]+30) → [9,[10,20,30]]. (9 ile 10)u topla. arity ve rol manifestiyle [19] sonucu verir. Nesne değer tüketimi Read iznine tabidir. Fiil/operatör Liste paketi fiziksel tahsis zorunluluğu doğurmaz.

A_19_, A_i_, A_i+1_, A_2,3_, A_2,3,4_: koordinatlar Tam Sayı singleton, sıra bir tabanlı ve soldan sağa. A_B_1__ iç içe indis, A_2__3_ zincir. Her eksen Liste üzerinde çalışır. 0/negatif/taşma E_INDEX, uyumsuz koordinat tipi E_TYPE, NULL varlık veya slot E_NULL. Aynı seçim ayrı yazma tanıtıcısı değildir. A_6_yı sil. için bağımsız slot grant'ı gerekir; slot silme NULL bırakır, liste uzunluğu ve sonraki indeksler korunur (M). Liste(1) ve Liste[1] erişim değildir.

: hedef slotu RHS kimliğine bağlar, veri kopyalamaz. Yeni literal/list/sonuç yeni değeri tutar. Mehmet: Ali. Mehmet: []. Ali'yi geçersiz kılmaz. Yetkili sil, hedef varlığı yok eder ve tüm alias'lar aynı anda NULL/geçersiz olur. Seçilen slot bir NESNE kimliği taşıyorsa aynı destroy kuralı geçerli; slot değeri yok edildiğinde boş Yazı üretilmez. Alias etkin rolü, kaynak izni, hedef yol izni ve varlık izin sınırı kesişimidir. Yeniden bağlama eski kimliği öldürmez; tutulmayan geçici kullanım sonunda bırakılır. Nesneye erişim çevrimlerinin fiziksel toplanması, pointer/handle, epoch ve eşzamanlılık #6'ya aittir.

## 5. Döngü ve Tut · S4, M5

Her dosya tek kök döngü ile başlar, boş dosya da RootLoop([]). Bağımsız {} veya çağrılabilir gövde yürütme çerçevesidir; NESNE bildirim gövdesi bir defa çocuk kurar ve Tut için ek hedef üretmez. Koşulun {} gövdesi ayrı yürütme çerçevesi. Bir gövde sonundaki tekrarla. aynı çerçevede tekrar işaretler; koşullu olarak çalıştırılabilir, yineleme gövde bitiminde başlar. İşaret yoksa doğal bitiş, yeni bitir/erken çıkış yok. Tekrar locals bağlarını korur, işaret her tur sıfırlanır. Tut bitiş/repeat bayrağını değiştirmez.

ifade tut. ifadeyi bir sonuç katkısı olarak en yakın üst yürütme döngüsüne aktarır. Sıralama gerçekleşme sırası. Her Tut bir katkı; singleton normal tüketimle bir öğe, açık veya çok öğeli Liste tek iç öğe, boş sonuç tek boş Liste. Kimlik taşınabilse bile yazma/çağrı yetkisi devredilmez. B A'nın içindeyken B'nin Tut hedefi A; A'nın Tut'u köke; kök Runtime sonuç kanalına gönderir. Derece atlama yok. Kök çıktı süreç exit code değildir. Çağrının yerel katkı grubu, üst çerçeveye aktarılan katkıların çağrı sonucu olarak görünümüdür (M); ifade tüketimi aynı olayları ikinci kez dış kanala eklemez. Tut ve Bind ayrı. v0.2 append tut ve dön geçerli çekirdek işlemleri değildir.

## 6. Hata ve uyumluluk · S5, M6

E_UTF8/E_TAG/E_LITERAL → E_PARSE → çözümleme/isim/arity/tip → erişim → çalışma zamanı güvenli durdurma. Birden fazla adayda aynı AST dışındakiler arasında çatışma E_AMBIG; adayın ilk farklı tokenı. Satır/sütun orijinal kaynakta, operatör hatası gerçek AST operatör span'ında. İndis hatası koordinatta; izinsiz hedef rol span'ında. Sabit bounds, division-by-zero, overflow ve NULL derlemede ret; aksi durumda Runtime aynı tanı kodu ve kaynak ID/span ile güvenli durur. Yarım native etki/rollback politikası #6, hata yutma yok.

Foundation .no/Project.xml arşiv biçimi. .nt ve <proje adı>.xml ayrı proje kipi (M); açık konfigürasyonla seçilir. Birlikte otomatik seçim yok. .nt alias çekirdek/isim/başka alias ile çakışamaz; ile artık çekirdek grup ve bağlamsal rol olduğu için eski >>/<< aliası olarak sessizce yüklenmez. Uyumluluk dönüşümü eski ile yönünü açık taşımalı veya E_ALIAS. >> ve << yalnız açık tek argümanlı pipeline, aynı hedef yönü iki yazım; doğal çağrının varsayılanı değildir.

## 7. Özgün ve güncel örnekler

Aşağıdaki tarihsel kaynaklar aynen korunur. Aday sözdizimi altında otomatik geçerli sayılmaz.

~~~text
Konsol'a {"merhaba dünya"yı tut}"un 1ini yaz.

oluştur |yazdır|: |konsol|, |Yazı| {
1. Parametreye 2. Parametreyi ekle.
Ekranı tazele.
}

Mehmet: Ali
Mehmet: {}
~~~

Aday örnekler. Ortamda ilgili nominal tipler, imzalar ve grant'ler olduğunu varsayar.

~~~text
oluştur |yazdır|: Konsol, Yazı {
  1. Parametreye 2. Parametreyi ekle.
  Ekranı tazele.
}
Konsol ile "Merhaba Dünya"yı yazdır.
Konsol'a "Merhaba Dünya"yı yazdır.
oluştur |Ali|.
oluştur |Mehmet|.
~~~

Bildirimler komuttan önce gelir. Örneğin son iki bildirim ayrı program fragmanıdır. Diğer doğal biçimler: Konsol Panelini Temizle. Panele 20 ekle. Panel_6_yı sil. Ekran'dan Konsol'a yazdır. Ekrandaki Panelin. Ayna: Ekran. Aynadaki Paneli Temizle. yalnız Ayna/Panel için açık yetki ile.

## 8. İzlenebilirlik, alternatifler ve kalan kapılar

| Karar | Durum ve uygulama |
| --- | --- |
| SUFFIX-002 / VERB-012, R1/R2 | S1 aktif. İmza+path+rol; -ı üst hiyerarşi alternatifinin yerine bağımsız bitler. |
| OWNERSHIP-003/R1, DESTROY-009 | S2/S3 aktif. Bind kopya değildir. Explicit destroy bütün alias'ları geçersiz kılar. |
| CALL-006/R1–R3 | S3 aktif. Açık nested Liste ve tek öğeli sonuç tüketimi; flatten reddedildi. |
| TUT-004/R1–R3, LOOP-008 | S4 aktif. Sıralı katkı, doğrudan üst/kök, akış bozulmaz. Append ve dön superseded. |
| SELECTOR-005 ve SELECTOR-007 | Sırasıyla postfix () ve [] tarihsel, INDEX-010-R2 tarafından superseded. |
| INDEX-010/R1/R2, NOTATION-011 | S3 aktif. Komut nokta, [] Liste, {} gövde, () grouping, _..._ seçim. Eski ; ve {} Liste tarihsel. |
| ERROR-013, DESIGN-CLOSE-014 | S5 aktif. Güvenli dinamik durdurma ve deterministik birleşik rol/indis. |
| M1–M3 | Katı UTF-8, NFC, virgül ve kapalı aday kümesi. En uzun ad tahmini yerine tüm bağlanabilir adayları denetle. Scope ve tip kayıtlarını önceden kur, çağrı arity/rolü açık. |
| M4–M6 | Gözlemlenebilir readonly okuma, signed64/binary64, stabil NULL slotlar, sıralı Tut ve açık tanılar. Slot sıkıştırması indeks anlamını değiştirirdi; fiziksel GC, ABI ve bytecode ayrı. |

Geçiş paketi docs/NS-003-HANDOFF.md. Fixture ve yeniden üretim Tests/NS-003/v04. Sınırlandırılmış uygunluk aracı üretim compiler/interpreter/VM değildir. Aracın doğrulamadığı üretim davranışı ayrı BLOCKED. Eski v0.1–0.3 Markdown/PDF ve 56/79 baseline korunur.

- [Formalizasyon emri ve tüm karar kayıtları](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-7423214019)
- [DESIGN-CLOSE-014](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-7423143053)
- [REVIEW-003](https://github.com/nopenstudio/NopenScript/pull/22#issuecomment-7421912444)
