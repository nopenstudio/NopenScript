---
title: "Nopen Script | NS-003 Normatif Aday"
version: "0.3"
date: "2026-12-04"
status: "REVIEW_READY"
---

# Nopen Script | NS-003 v0.3

**Normatif aday · 4 Aralık 2026.** Bu sürümün sözdizimi ve gözlemlenebilir dil davranışı aşağıda tanımlanır. Sahip kararları **S**, onaya sunulan belirleyici mühendislik seçimleri **M** ile gösterilir. Kapsam Compiler C# çözümlemesi ve C Runtime'a teslim edilecek soyut işlemlerdir. ABI, bytecode, bellek modeli ve platform güvenliği #6'ya, geniş golden corpus #7'ye aittir.

## 1. NESNE ve kapsam · S1, M1

NESNE bir kimlik, sıralı Liste verisi, isimli çocuk kapsamı ve isteğe bağlı Komut taşır. Yeni NESNE'nin veri alanı boştur. Fiil çağrılabilir bir NESNE'dir. Sekiz tarihsel kategori Tam Sayı, Ondalıklı Sayı, Byte, Yazı, Karakter, Komut, Liste ve Macro Name'dir. Macro Name bildirime/ad çözümüne giren derleme zamanı kategorisidir. NESNE kimliği ayrıca korunur.

Tam Sayı işaretli 64 bit, Ondalıklı Sayı sonlu binary64, Byte 0–255, Karakter Unicode scalar, Yazı scalar dizisidir (M). Komut, bloktan çözülen çalıştırılabilir yapı, Liste sıralı öğelerdir. İç boş slot için NULL kullanılır; NULL bir sekizinci/dokuzuncu kullanıcı literal kategorisi oluşturmaz. Depolama düzeni #6.

## Sahiplenme ve kimlik · S5, M7

{} bir Liste verisi üretir. Bir bağlama hedefi, yeni üretilen veri varlığına veya mevcut bir varlığa bağlanabilir. Mehmet: Ali, Ali'nin varlığına ikinci bir erişim yolu kurar. Mehmet: {} bu yolu yeni bir Liste varlığına çevirir. Ali'nin yolu ve varlığı değişmez. Yeniden bağlama önceki bağı bırakır; varlığı zorla yok etmez. Değeri tüketilmiş ve hiçbir geçerli bağla tutulmayan geçici dil düzeyinde beklemez. Düşük düzey yaşam algoritması, cycle, GC/refcount, heap/stack ve pointer düzeni #6'dadır.

Sahip örneklerindeki yalın satırlar semantik gösterimdir. Aday tam kaynakta Komut bitişi noktalı virgüldür: Mehmet: Ali; ve Mehmet: {}; biçimindedir. Sağdaki çıplak ad bir varlık erişimidir. Çağrı ve -ın okuması ayrı AST düğümleridir. Değer gerektiren aritmetik/çağrı argümanı, varlığın verisini o bağlamda ve Read izniyle gözlemler (M7); bu, bağlamadaki kimlik eşlemesini kopyaya dönüştürmez. Literal, Liste ve ifade sonucunun bağlanması yeni değer kimliğini tutar. Call sonucu kendi sözleşmesiyle varlık veya yeni değer olabilir; prototip çağrı gövdesini yürütmez. Çıplak fiil adı yalnız noktalı komut pozisyonunda çağrıdır; hem Read hem fiil çağrısı AST'si geçerliyse E_AMBIG.

Alias bir yetki aktarımı değildir. Yeni yolun etkin yetkisi hedef bağlama yolunun izinleri, kaynak yolundan taşınmasına izin verilen yetki ve varlığın yetkisinin kesişimidir (M7). Kaynağın hakları sonradan değişse bile alias kendiliğinden hak kazanmaz. Read, Enter veya Transfer, Configure üretemez. Döngüsel erişim yolları, açık silmenin bütün alias'lara etkisi, -ın sonucunun snapshot/paylaşılan görünüm oluşu açık. Bu sürüm bunlardan gözlemlenebilir politika sonucu çıkarmayı yasaklar.

Her gövde kendi leksik bildirim tablosunu kullanır. Bildirimler gövdenin başında toplanır; önce isimler ve imzalar bağlanır, ardından veri ve çağrı işlemleri kaynak sırasıyla yürür. İç nesneler ebeveyn örneğine bir kez bağlanır. Fiil çağrıldığında parametre bağlaması ve komut yürütme çerçevesi yenilenir. Çıplak ad araması parametre/yerel adlardan başlayıp alıcı kapsamına, sonra en yakın leksik üst kapsama gider. Adın bulunduğu ilk katman işlemin türüne uymuyorsa hata verilir; üst katmana atlanmaz. Aynı leksik katmanda aynı ad, yinelenen parametre veya parametreyle doğrudan çocuk adının çakışması E_DUPLICATE. İç içe farklı katmanlardaki aynı adlar geçerli. Açık kapsam geçişinden sonra arama yalnız seçilmiş kapsamın doğrudan çocuklarına bakar. Kayıtlı dış fiiller ayrı imza tablosundadır.

## 2. Beş ek ve yetki · S2, M2

| Ek | AST | İşlem ve yetki |
| --- | --- | --- |
| -ın | Read(path, object) | Veri talep eder. Veri erişimi; iç kapsam veya çağrı açılmaz. |
| -a | Transfer(path, object, args, verb) | Aktarım kanalına veri verir; root/configure yetkisi vermez. |
| -ı | Configure(path, target, args, verb) | Hedefe yönelik yönetim işlemi. Türüne uygulanan dış fiil seçilir. |
| -dan | CallInner(path, owner, verb, args, destination) | Owner'ın doğrudan çağrılabilir çocuğunu çözer ve çağırır. |
| -daki | Enter(scope, object) | Doğrudan çocuk kapsamına ilerler. Tek başına değer veya yürütme üretmez. |

Her geçiş mevcut erişilebilir kökten başlar. Enter ad çözümünü değiştirir. Root yönetimi, yazma, çağrı veya ek erişim izni taşımaz. Erişim alanı ve rol kesişimi her adımda kontrol edilir. İzin ayrımı dil sözleşmesidir; uygulama güvenlik garantileri #6.

Dış imza (rol, alıcı türü, ad, parametre türleri) ile seçilir. Transfer ve Configure farklı rol kayıtlarına bakar. Transfer fiili yalnız kendi açık aktarım işlemini kullanabilir. Örneğin append olarak kaydedilmiş ekle, aktarılan argümanı hedef verinin sonuna ekleyebilir; herhangi bir setter, alt NESNE yazımı, kimlik/id devri veya genel düzenleme yetkisi almaz. Read görünümünün alias/snapshot politikası açık. Prototip karşılaştırma için yalnız veri içeriğini gözlemler ve sonucu yazılabilir tanıtıcı yapmaz. Hedef kimliği aktarım rolünde ödünç ve görevle sınırlıdır; çağrı sonrasında saklanamaz. Aktarım davranışının araçta denetlenebilen kısmı izin ve imzadır. Veri kopyası/alias seçimi, pointer ve fiziksel yaşam politikası #6 öncesinde sahip kararı sayılmaz.

İç çağrıda bu, çağrılan çocuğun owner'ıdır. Dış çağrıda bu seçilen alıcıdır ve imzaya bağlı rol taşır. CallInner içindeki isteğe bağlı -a hedefi, açık argümanlardan ayrı destination slotudur, root yetkisi vermez. Tür adanmış Nesne~ gövdesi yalnız kaydedildiği tür ve rol eşleşince adaydır. Varsayılan rol Transfer. Configure ve özel iç destination izinleri kütüphane/derleme manifestinden gelir, kaynak biçiminden yetki türetilmez.

Read + ordinal + Configure birleşimi liste satırını adresler. RowConfigure(path, index) yetkisi ayrıca ve açıkça verilmelidir. Read, görünür sil imzası ve Enter yetkisi bu iznin yerine geçmez. Read yolu ve satır yetkisi ikisi de doğrulanır. Örnek: Panelin 6. satırını sil. için bir tabanlı 6 seçilir ve sil desteklenen imzayla satıra NULL yazar. M2 tercihi: boş slot yerinde kalır, uzunluk ve sonraki indeksler değişmez, yeniden silme E_NULL_SLOT, taşma E_INDEX. Read sonuçları bu boşluğu gözlemleyebilir. Boş Yazı geçerli dolu öğedir. Bu biçim yalnız tanımlı satır projeksiyonu ve o hedef için izinli dış fiil üzerinde geçerli. Genel Read bir yazma tanıtıcısı vermez.

## 3. Kaynak ve lexer · S3, M3

UTF-8 katı çözülür. Başlangıçta bir BOM kabul edilir, CRLF tek satır sonudur. Konum 1 tabanlı satır ve Unicode scalar sütunudur; hatada orijinal span kullanılır. Boşluk sekme ve satır sonu token ayırabilir. // yorum satır sonuna kadar sürer. Boşluk literal içindeyse kaynaktaki haliyle korunur. Kimlikler ve Macro Name içindeki kelimeler NFC'ye, sonra Türkçe eşlemesine alınır: I→ı, İ→i; i ve ı ayrı. Kalan harfler Unicode 15.0 küçük harf karşılığına çevrilir, marka yazımı kaynakta korunur. Bir kelime Letter ile başlar, devamında Letter/Mark/Decimal_Number veya alt çizgi olabilir. Macro Name, dikey çizgiler arasındaki bir veya daha çok kelimedir. Aralık tek boşluğa indirgenir, baş/son boşluğu ve satır sonu yasaktır. Anahtar sözcük ve alias kelimeleri adın parçası olamaz.

0–9 sayısal tokenları ASCII'dir. INT = rakam+, DEC = rakam+ nokta rakam+. Byte literal 0x ve tam iki ASCII hex hane biçimindedir. Yazı çift tırnak, Karakter tek tırnak içinde tam bir Unicode scalar taşır. Kaçışlar \\, \", \', \n, \r ve \t; satır sonu veya geçersiz kaçış E_LITERAL. Apostrof kelimeye bitişikse ek ayırıcısıdır; token başındaysa karakter literalini başlatır. Apostrof yazılmadığında lexer kelimeyi parçalamaz, §4 sonlu adaylar üzerinden rol üretir. Düz ' ve sağ tipografik ’ ek ayırıcıdır. Karakter literalinde düz ' kullanılır.

Ondalık önce en uzun geçerli token olarak okunur. Bir sayıdan hemen sonra nokta ve ardından ayırıcı varsa ordinal adayı olarak da tutulur; yalnız satır projeksiyonu konumunda ORD olur. Diğer konumda INT ve DOT olarak kalır. Qualified adlarda nokta iki bitişik sözcük arasında olur, örneğin Konsol.Kayıt. Nokta sonlandırıcı ise ardından trivia, dosya sonu veya } gerekir. Yenile.Kapat. bir qualified ad ve bir sonlandırıcıdır; iki ayrı komut için Yenile. Kapat. gerekir. Qualified ad yalnız bildirilmiş dış isim alanı için kullanılır. NESNE çocuk geçişi §2 rollerinden gelir.

## 4. İsim, ek ve ifade çözümü · S2–S3, M4

Ek tablosu kapalıdır. Read: ın/in/un/ün, nın/nin/nun/nün. Transfer: a/e, ya/ye. Configure: ı/i/u/ü, yı/yi/yu/yü, nı/ni/nu/nü. Inner: dan/den/tan/ten, ndan/nden. Enter: daki/deki/taki/teki, ndaki/ndeki. Explicit: mek/mak. Bu aday sürüm sözlük tablosu kullanır, ses uyumuyla ek üretmez. Panele ve Panel'e, Ekrandan ve Ekran'dan eşdeğer. Konsol Panelini, tam Konsol Paneli adı ile ni ekinin birleşimi olarak çözülür. Satırını, özel satırı etiketi artı Configure nı; satırı etiketi tek başına iç NESNE yaratmaz.

Sabit anahtarlar oluştur, fiil, nesne, bu, ise, değil, tekrarla, tut, dön. Adaylar token sınırında başlar. Her birleşik span için kayıtlı tam isim, izinli suffix ve doğru sözdizimi konumlarını sonlu olarak tara. Apostroflu form yalnız açık ayırma adayına izin verir. Apostrofsuz formda tüm kayıtlı tabanlar ve ek tablosu denenir. Tam ad ile suffix adayı aynı tokenı karşılayabiliyorsa bağlam aday azaltır, ikisi de geçerliyse E_AMBIG. En uzun ada otomatik üstünlük verilmez. Çok sözcüklü fiil ve veri adları aralıklar üzerindeki tam katalog eşleşmesidir.

Bildirim tablosu önce kurulur. Ardından her deyim için kelime bölüşümleri, roller, alıcı, çağrılabilirlik, görünürlük, izin, parametre sayısı ve türü ile süzülür. Kaynak sırası ve imza sabitken tek kalan aday AST olur, sıfır adayda ilk başarısız aşama tanısı, birden fazla farklı AST'de E_AMBIG. Aynı AST'ye çıkan normalizasyon alternatifleri bir adaydır. Örneğin Konsol'a A B C. ve imzalar B C(Tam Sayı), C(Tam Sayı), veriler A ve A B, E_AMBIG üretir. Konsol'a "x" Veri Oku. yalnız Yazı imzası eşleşirse tek adaydır. Birden fazla açık argüman virgülle ayrılır. Üçüncü aşamada doğru isim ve imza farklı rol altında varsa E_PERMISSION, aynı rolde kayıt yoksa E_NOT_FOUND. Aynı rolde isim olup imza tutmuyorsa önce E_ARITY, ardından E_TYPE değerlendirilir. Eşitlikte zincir yasaktır.

Çıplak ad, noktayla biten komutun tamamıysa mevcut alıcı/leksik kapsamda arity 0 Fiil çağrısıdır. Diğer ifade bağlamında VarlıkErişimi üretir. Yalnız değer-tüketen konum veri gözlemi yapar. Tam bir -mek/-mak işaretli ad, mevcut kapsamda arity 0 çağrısını açıkça belirtir ve sonuç üretebilir (M4). Dışarıdan görünen başka kök veya çocuk kapsamı yaratmaz. Bu biçim -dan iç çağrısı ve -a/-ı rolleriyle birleşmez. Bu, rol ve erişim değişimini engelleyen taşıma kurallarıyla değerlendirilir.

.nt dosyası UTF-8 ve her satırda operatör, bir boşluk, tek kelimelik alias biçimindedir. İzinli hedefler + - * / = >> << : ve anahtar tut, değil, ise. Alias tokenı aynı operatöre kanonikleştirilir. Anahtar, başka alias, kayıtlı ismin herhangi bir kelimesi ve başka sözlük rolüyle çakışma E_ALIAS. Örnek: >> ile. Alias mekanik değiştiremez. Proje seçimi `<proje adı>.xml` üzerinden dış yapılandırmadır; XML şeması bu kaynak gramerine girmez.

## 5. EBNF · M5

Aşağıdaki genişletilmiş BNF, çözümleyicinin ürettiği terminal sınıfları üzerindedir. Büyük harfli terminaller veri taşır ve satırları token türü adlarının eşlemesidir. NAME ve VERB aynı sözlükten gelen aday sınıflardır. VERB uygun imza taşır. TARGET yazılabilir çıplak yerel NESNE adı veya yetkili bu, QNAME dış qualified ad, SCOPE/READ/TRANSFER/MANAGE/INNER/EXPLICIT ek taşıyan adlar, ROW ise özel satır Configure etiketidir. Nokta ve noktalı virgül kaynakta kendi yerinde gerekir. Başlangıç program kuralı tüm girdiyi tüketir. EBNF biçimi Lark tarafından okunur. Lexer ve bağlayıcı sınıfları §§3–4'te tanımlıdır.

Tekil token eşlemesi: CREATE oluştur, CALLABLE fiil, TYPE Nesne, SELF bu, IF ise, NOT değil, REPEAT tekrarla, KEEP tut, RETURN dön. LB/RB küme ayraçları, LP/RP parantezler, SEMI noktalı virgül, DOT nokta, COLON iki nokta, COMMA virgül, TILDE ~, RIGHT >>, LEFT <<, EQ =, PLUS +, MINUS -, STAR *, SLASH /. MACRO dikey çizgi çiftiyle sınırlı isim. INT/DEC/BYTE/CHAR/TEXT §3 literalleri. Operatör taraması önce >>, << ve yorum başlangıcını dener. Uygun uzun token yoksa tek karakter denenir. Bilinmeyen işaret E_TAG.

~~~ebnf
program: declaration* statement*
declaration: "CREATE" "MACRO" ("SEMI" | "COLON" body)
           | "CALLABLE" "CREATE" "MACRO" params? "COLON" body
           | "CALLABLE" "CREATE" "MACRO" params? "COLON" "TYPE" "TILDE" body
params: ("COMMA" "MACRO")+
body: "LB" program "RB"
statement: assignment | conditional | repeat | retention | result
         | expression "DOT" | pipeline "SEMI"
assignment: "TARGET" "COLON" expression "SEMI"
conditional: expression "IF" "COLON" (body | statement)
repeat: "REPEAT" "SEMI"
retention: expression "KEEP" "TARGET" "SEMI"
result: "RETURN" expression? "SEMI"
pipeline: expression "RIGHT" verb_ref | verb_ref "LEFT" expression
verb_ref: "VERB" | "QNAME"
expression: equality "NOT"?
equality: sum ("EQ" sum)?
sum: product (("PLUS" | "MINUS") product)*
product: unary (("STAR" | "SLASH") unary)*
unary: "MINUS" unary | primary
primary: literal | list_value | "NAME" | "SELF" | read | invoke
       | "LP" expression "RP"
literal: "INT" | "DEC" | "BYTE" | "CHAR" | "TEXT"
list_value: "LB" (expression ("SEMI" expression)* "SEMI"?)? "RB"
read: "SCOPE"* "READ"
invoke: "SCOPE"* (transfer | configure | inner)
      | "EXPLICIT"
transfer: "TRANSFER" args? "VERB"
configure: "MANAGE" args? "VERB" | "READ" "ORD" "ROW" "VERB"
inner: "INNER" "TRANSFER"? args? "VERB"
args: expression ("COMMA" expression)*
%import common.WS
%ignore WS
~~~

## 6. Operatör ve tanı sözleşmeleri · S4, M6

| Biçim | Sözleşme |
| --- | --- |
| oluştur, fiil oluştur, :, ~ | Bildirim başındaki : gövdeyi bağlar. Yazılabilir TARGET sonrasındaki : Bind üretir; kimlik paylaşılır, literal/ifade sonucu yeni kimliğiyle bağlanır. ~ yalnız çağrılabilir tür bildiriminde. |
| (), {}, ;, . | Parantez ifadeyi gruplar. Bildirim ve koşul sonrası {} lexik gövde; ifade yerinde {} Liste. ; Liste öğesi ayırır, atama, Komut sonu, tut, dön, tekrarla ve pipeline bitirir. Nokta ifade-komutunu bitirir. Boş komut geçersiz. |
| - tekli, *, /, +, - ikili | Tekli - en sıkı; * / sonra + -, ikili eş düzey soldan birleşir. Boş listeli + E_EMPTY. Dolulardan biri çok öğeliyse + sırayla birleştirir. İki singleton'da + sayısal toplama, Yazı+Yazı birleştirme. Diğer tür çiftleri E_TYPE. |
| Sayısal kurallar | -, *, / yalnız sayısal singleton. Byte operand aritmetikte Tam Sayıya yükselir. Ondalıklı operand varsa sonuç Ondalıklı. Tam sayı bölme sıfıra yuvarlanır. Sıfıra bölme E_DIV_ZERO, işaretli taşma veya sonlu olmayan sonuç E_RANGE. |
| =, değil, ise | = tam değer eşitliği, tür dönüşümü olmadan sıralı ve tip duyarlı. Komut karşılaştırması E_TYPE. İki boş slot eşit, boş slot ile dolu öğe farklıdır. Aritmetik için boş slot sayısal öğe sayılmaz; operandın tek öğesi NULL ise E_NULL_SLOT, liste birleştirmesi boş slot konumlarını korur. Karşılaştırma sonucu Tam Sayı 1/0. değil postfix, bütün eşitlik sonucunu tersler. ise yalnız tam sayı singleton 0/1 kabul eder; 1 ise gövde yürür. |
| tekrarla; | Standalone ve en yakın fiil içinde. Mevcut argümanlarla aynı fiil komut gövdesinin başına döner; kapsam nesnelerini yeniden yaratmaz, yığına yeni frame eklemez. Sonsuz tekrarı program kontrolü önler. Fiil dışında E_CONTEXT. |
| tut | Tarihsel tut, sonuç tutma amacı bakımından : ile örtüşür. Ek append davranışı sahipçe onaylanmadı. EBNF biçimi uyumluluk teşhisi için tanınır; anlamı E_DEFERRED. Yeni bağlama programı : kullanır. |
| >>, << | değer >> dış_fiil; ve dış_fiil << değer; bir argümanlı aynı pipeline çağrısı. İmza arity 1; implicit alıcı yok. Kayıtlı qualified fiil erişim kontrolüne tabi. İkinci pipeline operatörü E_PARSE. |
| dön | dön ifade; en yakın fiilin sonucunu iletir; çıplak dön; veya gövde sonu boş Liste. Komut konumunda sonuç bırakılır ve yaşamı biter. Fiil dışında E_CONTEXT. |

Operatörlerde önce çağrı, parantez, literal ve seçim; sonra unary, çarpma/bölme, toplama/çıkarma, eşitlik, değil; sonra ise/atama/tut/pipeline. E_TAG/E_LITERAL lexer span'ı ilk kusurlu karakter, E_PARSE ilk beklenmedik token (EOF ise kaynak sonu), E_DUPLICATE ikinci üye, E_NOT_FOUND çözülemeyen ad, E_NOT_CALLABLE hedef ad, E_ARITY/E_TYPE fiil adı veya operatör, E_PERMISSION rol tokenı, E_AMBIG iki AST'nin ilk ayrışan tokenı, E_CONTEXT söz konusu komut, E_INDEX ordinal, E_NULL_SLOT satır seçiminin ordinal konumunda. Aynı span'da lexer→syntax→binding→type/permission→runtime sıra önceliği. Geçersiz UTF-8 E_UTF8 bayt offseti taşır.

## 7. Sahip örnekleri ve AST sözleşmesi

Aşağıdaki bağımsız örnekler ortamda Konsol Paneli (Panel), Panel (Panel), Ekran (Ekran), Konsol (Konsol), Ekran/Panel çocuğu ve Ekran/Yazdır fiili kayıtlıyken değerlendirilir. Panel verisinde altı dolu satır, Panel türünde Configure Temizle, Transfer ekle, Satır projection için Configure sil ve Ekran/Panel altında Yenile imzası bulunur. Yazdır iç fiili bir Konsol destination kabul eder ve açık argüman sayısı sıfırdır.

~~~text
Konsol Panelini Temizle.
Panele 20 ekle.
Panelin 6. satırını sil.
Ekran'dan konsol'a yazdır.
Ekrandaki Panelin.
Ekrandaki Panele 20 ekle.
Ekrandaki Paneli Temizle.
Ekrandaki Panelden Yenile.
~~~

Sırasıyla AST Configure(Konsol Paneli, Temizle, []), Transfer(Panel, ekle, [20]), Configure(Row(Read(Panel),6), sil, []), CallInner(Ekran,Yazdır,args=[],destination=Konsol), Read(Enter(Ekran),Panel), Transfer(Enter(Ekran)/Panel,ekle,[20]), Configure(Enter(Ekran)/Panel,Temizle,[]), CallInner(Enter(Ekran)/Panel,Yenile,[],none). Ek tek başına yok etme, temizleme veya ekleme kararı vermez; ilgili fiil uygular. Satır silme örneğinin beklenen sonucu altıncı slot NULL, mevcut uzunluk aynı. Yanlış rol örnekleri Panele Temizle. ve Paneli ekle. E_PERMISSION; Ekran'daki. E_PARSE; Ekran'ı Yazdır. iç fiili seçemez, dış yapılandırma kaydı yoksa E_NOT_FOUND.

## 8. İzlenebilirlik ve sonraki kapılar

| Kimlik | Kaynak | v0.3 farkı veya devamı |
| --- | --- | --- |
| S1 | 7 Kasım A1–A4 ve B, FOUNDATION değerler | NESNE, çağrılabilirlik, çocuk ve Liste veri alanı. Sekiz kategori ve shadowing. |
| S2 | SUFFIX-002, 4 Aralık | Önceki -dan payload, -ı inner ve -daki doğrudan referans yürürlükten kalkar. -a ek rolü veri aktarımı ile sınırlandırılır, -ın veri talebi tanımlanır. |
| S3 | SUFFIX-002, 7 Kasım A10, A/B | Macro Name, apostrofsuz biçim, açık alias ve kaynak token kuralları. |
| S4 | FOUNDATION §§14–32, PR #2 son bölüm, 7 Kasım A10–11 | + boş/singleton/birleştirme ve postfix ise korunur. tekrarla standalone. Al ve eğer varsayılan operatör kümesi dışında. |
| S5 | OWNERSHIP-003 ve R1 | : bağlama, kimliğin paylaşımı, yeniden bağlama ve tutulmayan geçici sonuç. |
| M1–M7 | İş emri ve A raporu | Kapsam ve gövde, rol ve NULL, Unicode, aday kümesi, EBNF, değer/operatör kararları denetime sunulan mühendislik varsayımlarıdır. |

v0.1 ve v0.2 taslak/aday kaynak ve PDF tarihsel olarak korunur. Önceki taslakta düşünülen & ve .no/Project.xml adları Foundation kaydıdır. M uyumluluk önerisi: .nt/<proje adı>.xml bir ayrı proje kipi, .no/Project.xml eski kip olarak birlikte desteklenebilir. Kip açıkça seçilir, iki alias kümesi otomatik birleştirilmez, ile yalnız açık bir yönde eşlenir. Öneri henüz onaylanmadı; bu prototip yalnız önceden sağlanan tek yönlü alias tablosunu sınar. 7 Kasım -mek davranışı M4 ile yerel/arity 0 sınırında yeni eklerle uzlaştırıldı. UI veya ağ mekanizması çekirdek operatör değildir.

Issue #23 kapsamındaki sayı tahmini için sayı, karşılaştırma, koşul ve fiil var; seeded RNG, stdin ve güvenli sayı parse kütüphane ister. Snake için kapsam, durum ve güncellemenin dil yolu var; timer/girdi/terminal ve deterministik oyun akışı gerekir. Bot için native kayıt ve çağrı biçimi var; JSON/HTTP, hata/bağlantı iptali ve platform adaptörü gerekir. Uygulamaların .ns kaynaklarıyla çalıştığına ilişkin kabul BLOCKED. #6 callback/ownership/NULL temsilini ve güvenlik testlerini, #7 geniş corpus'u, #23 uygulama sınavını yürütür.

- [NS-003-SUFFIX-002 sahip kararı](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-7420484831)
- [7 Kasım yönetim tabanı](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-6707861261)
- [Formalizasyon emri](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-7420535483)
- [Bağımsız A raporu](https://github.com/nopenstudio/NopenScript/pull/22#issuecomment-7420145280)
- [Tarihsel PR #2](https://github.com/nopenstudio/NopenScript/pull/2)

## 9. Uygunluk paketi

Önceki 56 çözülmüş-token testi korunur. v0.3 ham kaynak prototipi Unicode lexer'dan aday token kafesine, EBNF ağacına, bağlamaya ve yetki denetimine kadar çalışır. Kaynak span'ı ve AST/diagnostic karşılaştırması yapılır. Sembolik model yalnız açıkça işaretlenmiş kimlik/yeniden bağlama ve kütüphane veri gözlemlerini sınar. Uygulama gövdesi yürütme, bytecode veya fiziksel Runtime yoktur. Tut davranışı E_DEFERRED; M kapsamındaki dönüş sözleşmesi ancak statik olarak denetlenir. Test listesi Tests/NS-003/v03 dizinindedir. PDF kapağı Markdown SHA-256 değerini taşır.

- [OWNERSHIP-003](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-7421074626)
- [OWNERSHIP-003-R1](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-7421110153)
- [Bağımsız denetim P0-1–4 ve P1-5–7](https://github.com/nopenstudio/NopenScript/pull/22#issuecomment-7421066641)
