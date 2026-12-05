---
title: "Nopen Script | NS-003 Normatif Aday"
version: "0.5.1"
date: "2026-12-05"
status: "REVIEW_READY"
---

# Nopen Script | NS-003 v0.5.1

Yönetim kararlarının birleştirildiği tek normatif aday. **S** onaylı sahip tasarımı, **M** yönetimin gözlemlenebilir mühendislik tamamlamalarıdır. Yayın ve normatif freeze bağımsız denetim ile yönetim onayı bekler. #6 fiziksel ABI/bellek, #7 geniş golden corpus, #23 uygulama kabulüdür. Compiler C# yalnız derler. Runtime C kaynak metin veya Türkçe dil çözümlemez.

## 1. Kaynak ve token sözleşmesi · M1

Kaynak katı UTF-8. E_UTF8 ilk bozuk dizinin özgün bayt aralığını taşır. Bayt ofseti sıfır tabanlı, satır ve Unicode scalar sütunu bir tabanlı, aralık yarı açıktır. LF, CR ve CRLF bir satır adımı. İlk UTF-8 BOM'un baytları ofsete dahil, sütuna dahil değildir. Sonraki U+FEFF literal dışında, yorum ve Macro Name dahil, kendi üç baytlık aralığında E_TAG. Yazı veya Karakter içindeki U+FEFF ve gerçek U+0000 veridir. Literal dışındaki U+0000 E_TAG. // yorumu satır sonuna veya EOF'a kadar.

İsim Letter ile başlar ve Letter/Mark/Nd ile sürer. _ ve ₀–₉ isim dışıdır. Önce NFC, sonra Türkçe I→ı ve İ→i ile Unicode 15.0.0 basit küçük harf eşlemesi ve son NFC. Ham yazım ve kanonik anahtar ayrı saklanır. Platform NFC desteği Türkçe bileşim ve U+10EFD sıralamasıyla sınanır. Bu kontrolleri karşılayamayan platformda non-ASCII isimler için açık platform hatası verilir. Bu iki kontrol her hostun tam Unicode uyumluluğunu belgelemeye yetmez. Literaller canonical ad eşlemesine girmez. Macro Name dikey çizgiler arasında bir veya çok sözcük içerir. İçte yalnız ASCII boşluk veya yatay sekme ayırır ve tek boşluğa iner. Boş içerik, kenar boşluğu, satır sonu ve NBSP E_TAG. Macro Name bildirimde kullanılır. oluştur, ise, değil, tekrarla, tut, ile, bu rezerve. Al, eğer, bitir, dön, fiil ve Nesne~ çekirdek anahtarları değildir.

INT ASCII rakam dizisidir. DEC iki ASCII rakam dizisi arasında bitişik noktayı içerir. BYTE 0x ve tam iki ASCII hex hanedir. Üçüncü bitişik hex tek başına a/A/e/E isim adayıysa BYTE ve sözcük ayrı korunur. Bunun sınırı EOF veya pinli isim devam kümesinin dışında bir scalar'dır. 0x14a, 0x14e ve 0xFFa korunur, 0x14abc ve 0xAA3 E_LITERAL. 0xAAg örneğinde hex dışı g ayrı addır. 0x ve 0x0 E_LITERAL. Sayısal büyüklük lexer'da dönüştürülmez. Yazı çift, Karakter tek tırnaklıdır; Karakter tek scalar taşır. Ters eğik çizgi, iki tırnak ve n/r/t kaçışları geçerlidir. ; E_TAG.

Kelimeye bitişik düz veya sağ apostrof ayrı ek sınırı tokenıdır, bağımsız düz tek tırnak karakter literalini başlatır. F'mek Identifier/Apostrophe/Identifier, Fmek tek Identifier olarak kalır. Nokta ve bitişiklik ham aralıklarından korunur. Parser, INT + bitişik nokta + Parametre ekli adını ordinal bağlamında ve bitişik isim segmentlerini yalnız qualified ad bağlamında birleştirir. Kalan nokta komut sonudur; sonrasında trivia, EOF veya sağ sınırlayıcı gerekir. Liste ve açık argüman ayırıcısı virgül. Qualified sözcüklerin ve terminatörün ayrımı lexer'ın kararı değildir.

Ek aileleri Read ın/in/un/ün, nın/nin/nun/nün; Transfer a/e, ya/ye; Configure ı/i/u/ü, yı/yi/yu/yü, nı/ni/nu/nü; Inner dan/den/tan/ten, ndan/nden; Enter daki/deki/taki/teki, ndaki/ndeki. Explicit biçimi mek/mak adaylarıdır. Apostrof açık taban sınırı verir. Apostrofsuz ad ve rol ancak §2'deki aday çözümüyle ayrılır. Literal veya kapanan grup/liste/indis üzerindeki ek bitişik ayrı sözcükten çözülür. Çağrılabilir NESNE operand konumunda kendiliğinden çağrılmaz.

Unicode sabit alt indis A₁₉, A_19_ ile aynı seçim AST'sini ve orijinal kaynağın span'ını üretir. Unicode ardışık alt rakam dizisi tek pozitif/0 aday INT'tir. Diğer matematiksel görsel alt indisler genel ASCII _ifade_ yazımına çevrilir; derleyici tipografik farklılık tahmin etmez. _ ayıracı bağlamı iç içe olabilir. Ctrl+B ve kayıpsız IDE görüntüleme hedefi, kaynak metin işlemenin önkoşulu değildir.

## 2. Tam çekirdek EBNF · M2

Büyük harf tokenları aşağıdaki rollerin bağlı adaylarıdır. Her kabulde kaynak bütünü, tek eşdeğer AST'ye indirgenir. Yer bağlamları kaynak sırasıyla korunur. Önce en iç ifade, sonra postfix indis, unary, çarpım/bölüm, toplam/fark, ile, =, değil, en son komut biçimi. Sağ/sol biçimlerinin bağlayıcısı yalnız komut seviyesindedir.

~~~ebnf
program: declaration* statement*
declaration: "CREATE" "MACRO" ("DOT" | "COLON" (body | signature body))
signature: "LP" "RP" | type_ref ("COMMA" type_ref)*
type_ref: "MACRO" | "NAME"
body: "LB" program "RB"
statement: bind | conditional | repetition | emit | command | body | expression "DOT"
bind: "TARGET" "COLON" expression "DOT"
conditional: expression "IF" "COLON"? (body | statement)
repetition: "REPEAT" "DOT"
emit: expression role? "KEEP" "DOT"
command: invoke "DOT" | "BARE" "DOT" | pipeline "DOT"
pipeline: expression "RIGHT" "VERB" | "VERB" "LEFT" expression
invoke: inner | external | combined | grouped | indexed
inner: "ENTER"* "INNER" destination? arguments? "VERB"
destination: "TRANSFER"
external: ("ENTER"* ("TRANSFER" | "CONFIGURE") | parameter_access) arguments? "VERB"
combined: "NAME" "WITH" operand "VERB"
grouped: postfix role "VERB"
indexed: "ENTER"* "NAME" selector+ role "VERB"
arguments: operand ("COMMA" operand)*
operand: parameter_transfer | postfix role?
parameter_access: parameter_transfer | parameter_value
parameter_transfer: "ORD" "PARAM_TRANSFER"
parameter_value: "ORD" ("PARAM_READ" | "PARAM_CONFIGURE")
role: "R_TRANSFER" | "R_CONFIGURE" | "R_READ"
expression: equality "NOT"?
equality: grouping ("EQ" grouping)?
grouping: sum ("WITH" sum)*
sum: product (("PLUS" | "MINUS") product)*
product: unary (("STAR" | "SLASH") unary)*
unary: "MINUS" unary | postfix
postfix: primary selector*
selector: "SUB" expression ("COMMA" expression)* "SUB" | "SUBDIGITS"
primary: literal | list_value | "NAME" | "SELF" | reference | read | parameter_value | "EXPLICIT" | group
group: "LP" (expression | invoke | body) "RP"
literal: "INT" | "DEC" | "BYTE" | "CHAR" | "TEXT"
list_value: "LS" (expression ("COMMA" expression)*)? "RS"
reference: "ENTER"+ "NAME"
read: "ENTER"* "READ"
~~~

LS/RS [], LB/RB {}, LP/RP (), SUB _, SUBDIGITS alt rakam dizisi, WITH ile, KEEP tut, IF ise, NOT değil ve REPEAT tekrarla. CREATE oluştur, MACRO Macro Name, SELF bu. COLON, DOT, COMMA, EQ, LEFT, RIGHT ve aritmetik terminalleri özgün noktalama başlıklarıdır. ORD, ordinal olarak bağlanan INT ve DOT'tur. PARAM_READ/CONFIGURE/TRANSFER, Parametre ve rolünün bağlı aday kategorisidir. NAME/TARGET/VERB/BARE ve ek terminalleri lexer tokenı değil, aynı lexer akışından kurulabilen adaylardır. R_ kategorisi bitişik postfix ekini, EXPLICIT görünür fiilin mek/mak adayını taşır. Token dizisinin tamamı tüketilir.

ENTER, izinli bir ad/yol veya alıcısı bağlanmış SELF (bu) ve bitişik -daki ailesi adayının tek çözümlü scope adımıdır. Açık apostroflu bu'daki, ham Keyword/Apostrophe/Identifier dizisinden; apostrofsuz biçim, tam token içindeki bilinen SELF ve ek ayrımından aday olur. Her adım tabanın, varsa apostrofun ve ekin özgün aralıklarını korur. İlk adım geçerli leksik veya SELF yolundan başlar; sonraki her adım yalnız önceki scope'taki doğrudan çocuğu çözer. Terminal NAME son scope'taki çıplak çocuk adıdır. Bu şekil BARE adayı üretmez ve terminal çocuk çağrılabilir olsa da kendiliğinden dispatch etmez.

Aday aralıkları orijinal token sınırlarından ve ek için tanımlı token içi sınırdan gelir. Kanonik tam kayıtlı ad ve bilinen tüm taban+ek ayrımları denenir. Bağlı rolü sözlüksel en uzun eşleşme belirlemez. Nokta, ordinal, postfix rol ve destination ayrımları sözdizimi, imza, kalıcı ad kapsamı ve gerçek grant'lerle sınanır. Destination, -dan sonrasındaki ilk Transfer slotu olarak ayrı adaydır. Aynı tokenlar açık argüman adayı da oluşturursa iki bağlama tür ve yetkiyle sınanır. Tek geçerli AST kabul edilir. Aynı anlam ve aynı seçili kimlikleri veren tekrarlı üretimler tek AST'ye indirilir. Birden çok farklı geçerli AST, ilk ayrışan özgün span'da E_AMBIG. Hiç geçerli aday yoksa ulaşılmış en ileri aşamanın tanısı verilir; aynı aşamada ilk kaynak span, aynı span'da §6 tanı sırası belirleyicidir. Aday çözümü hiçbir yürütme etkisi yaratmaz. Dinamik bağlamda statik seçimle daraltılan ad, imza, erişim yolu ve rol sınırı Runtime'da yine doğrulanır.

İfadedeki grup kapanmadan önce gövde, çağrı veya dolu ifade tamamlanır. Boş () yalnız signature. Expression DOT ve BARE DOT çakışmasında tek yalın ad görünür sıfır argümanlı fiil ise tek CallStmt AST'si oluşur; sıradan yalın ad Access ifadesidir. Açık mek/mak çağrısı ifade olarak Result üretir, noktalı komutta aynı çağrı sonucu bırakılır. Bildirim ve ayrık gövde kapanışla tamamlanır.

## 3. Nesne, çağrı ve yetki · S1, S2, M3

NESNE kimlik, sıralı Liste verisi, çocuk kapsamı ve isteğe bağlı Komut taşır. Sekiz kategori Tam Sayı, Ondalıklı Sayı, Byte, Karakter, Yazı, Komut, Liste, Macro Name. Macro Name derleme zamanı kategorisi; NESNE dokuzuncu tür değildir. Sıralı tip imzası veya boş () imzası taşıyan oluştur bildirimi Fiil'dir; imzasız gövde NESNE kapsamıdır. Adı belirtilen açık çağrı ve çıplak komut yalnız görünür, sıfır açık argümanlı fiili ortak kapı üzerinden çağırır. Tür slotunda yeni Macro Name yeni nominal tür kaydıdır; mevcut nominal/yerleşik tür çıplaktır. İlk kez görülen |Yazı| için sahip örneği tarihsel bırakıldı; aday kaynakta yerleşik Yazı tekrar bildirilemez (E_DUPLICATE). Parametre ordinali bir tabanlıdır; ilk parametre özgün örnekte alıcıdır. İmza boşluğu statik arity, tip ve yetki doğrulamasıyla kapanır. Örtük üye parametresi bu ayrı alıcıdır; CallInner için owner, dış fiil için tanımlı alıcı slotu. Kök/alıcısız bu E_CONTEXT. NESNE bildiriminde çağrılabilir imza yoktur. Bu nesnenin yalın erişimi çağrı üretmez, açık yürütme isteği E_NOT_CALLABLE.

Bildirim isimleri en yakın leksik katmanda gövde önünde kaydedilir. Önce parametre/yereller, sonra alıcı çocukları ve dış leksik katmanlar. Aynı katman tekrar E_DUPLICATE, bir iç katmandaki gölgeleme geçerli. Virgül ayrı argümandır. Katalog (rol, nominal tür, tam fiil adı, imza) içerir. İsim/ek adayları pozisyon, scope, yetki ve tür ile elenir; birden çok farklı geçerli AST E_AMBIG; bilinmeyen veya uygun olmayan hiçbir aday hata. Dinamik çağrı aynı statik izin sınırına sahiptir ve Runtime efekt önkoşulunu tekrar doğrular; bilinmeyen gövde için imza/effect manifesti zorunlu.

| Ek / işlem | Aday rol |
| --- | --- |
| -ın Read | Veriyi gözler. Anlık immutable gözlem döndürür (M), kimlik/yetki devri yok. |
| -a Transfer | İmzası açık aktarım/append rolü; Configure veya genel okuma vermez. |
| -ı Configure | Hedef için okuma ve değiştirme isteği; Transfer/append içermez. |
| -dan CallInner | Owner içindeki izinli çocuk fiil, bu owner, isteğe bağlı ayrı transfer destination. |
| -daki Enter | Bir kapsam adımı. Read, Modify, Transfer ya da Call üretmez. |

Her çözüm adımında (erişim yolu, bağlı kimlik) taşınır. Kök slot ve nesne grant'ı ayrıdır. Bir sonraki yol için açık descendant grant gerekir, kanonik asıl adın izinleri alias yoluna kopyalanmaz. Her ara yol Enter, son yol talep edilen rol ve aynı kimlik üst sınırı ile denetlenir. İç fiilin çağrı grant'ı ayrı, destination Transfer ve nominal tip ayrı. Ordinal/indis bir değer seçer; yazma için tam hedef yola ve koordinata özel Configure grant'ı gerekir. Okuma veya görünür imza yazma yetkisi üretmez. Parametre veya bu borcu ilgili çağrı çerçevesiyle sınırlı, Bind veya geri dönen yetki sağlamaz.

**Alt nesne referansı.** reference, özgün span'larıyla birlikte (erişim yolu, canlı bağlı kimlik, etkin kısıtlar ve varsa borrow süresi) taşır. Enter zincirinin her adımı erişilen yol ve bağlı kimlik için ayrı Enter grant ister. Terminal çocuk için mevcut yol/kimlik erişimi doğrulanır. Referansın kendisi Read, Configure, Transfer veya Call isteği yaratmaz. Bu roller yalnız ilgili açık işlem veya belgelenmiş değer tüketimiyle doğar ve yeniden denetlenir. Sonraki postfix/indis ve operand işlemleri referansın kısıtlarını devralır. Read, indexed ve CallInner aynı referans üretimine indirgenmez. Bağımsız ifadede referans değerlendirilir ve kullanılmayan sonuç bırakılır. Bind kalıcı erişim oluşturuyorsa kaynak etkin yetkileri, hedef yol ve varlık sınırı kesişir. bu'daki Yenile çağrı çerçevesinden borçluysa onu kalıcı alias olarak tutma isteği E_PERMISSION.

**Tipli parametre.** İmza gövde çözümünden önce kurulur. Ordinal 1..arity, taşması statik E_INDEX. ParameterValue düğümü (ordinal, yerleşik/nominal tip, Liste veya Result şekli, Read/Configure rolü, özgün span) taşır. Read ve Configure okuma biçimleri primary olarak aritmetik, eşitlik, Liste, indis, Tut ve Bind RHS'inde kullanılabilir. Read gözlemi immutable snapshot üretir. Bind bu sonucu yeni değer kimliğine bağlar. Borrowed parametre veya bu kimliğinin kalıcı Bind yoluna kaçışı E_PERMISSION. Transfer-only parametre value primary değildir. Okuma, ilgili READ veya CONFIGURE bitini slotun gövde effect özetine ekler.

**Ortak çağrı kapısı.** Her çağrı adayında tam ad, tür, açık slot sayısı ve sırası, ihtiyaç duyulan efekt ile gerçek granted roller bir bütün olarak doğrulanır. İmza eşleşmesi grant ispatı sayılmaz. İç fiil AST/IR owner erişim yolu, bağlı child kimliği, child Call grant, varsa ayrı Transfer destination, sıralı açık argümanlar, bağlanan imza, effect ve özgün span'ları taşır. Destination varsa ilk slot olarak etiketlenir; açık argüman sayısına gizlice eklenmez. Açık argümanın kimliği/yolu, tip, requested ve granted roller ile span ayrı korunur. 10 ve 11 farklı literal, AST ve IR'dir. Dinamik kontrol tekrar yapılır.

Fiil gövdesinden slot bazında asgari rol gereksinimi çıkar. Harici kapsam kullanımı kendi manifest grant'ı ile çözülür. Rol isteği ve mevcut grant kesişir; eksik bit E_PERMISSION. -ı, Transfer talebinin yerine geçmez. Yalnız özneyle başlayan birleşik çağrı Konsol ile "Merhaba Dünya"yı yazdır. sözdiziminde ilk parametreye Transfer+Configure ister. Parantezli ile çağrısı aşağıdaki imza kurallarını kullanır. Konsol'a "Merhaba Dünya"yı yazdır. yalnız ilk slot Transfer, ikinci slot Configure/Read gereksinimindeyse ve grant'ler uygunsa geçerli. Normal 9 ile 10 veri gruplaması yetkisiz salt değer işlemidir. Yeni -la/-le yok.

**Gruplu ile çağrısında imza bağlama.** Gruplu ifade, rol eki ve görünür tam fiil adı çözüldükten sonra adaylar görünür bildirilen imzalardan üretilir. Fiilin yazımına göre özel seçim yoktur.

1. Açık listesi tek Liste slotundan oluşan imzada parantezli ile grubunun tamamı bir Liste operandıdır. Örneğin (9 ile 10)u topla. bu imza için tek Configure slotuna [9,10] bağlar; uygun kütüphane sonucu [19].
2. Birden çok açık slotlu imzada, yalnız çağrıya verilen sözdizimsel ile grubunun en üst düzey operandları ayrılır. Operand sayısı açık slot sayısıyla eşit olmalı ve sıra korunmalıdır. İç Liste, parantezle içe alınmış ile grubu ve hesaplanmış operand tek öğe kalır. Keyfi Liste/Result değerinin öğeleri arity uydurmak için yayılmaz. Bir adet iç Liste üretmek için ekstra receiver/destination türetilmez.
3. Grup eki, seçilen bağlama biçimindeki her slota aynı mevcut rolü ister. Tek Liste slotunda rol yalnız o slota uygulanır. Elemanı Listeye koymak ona izin vermez. Her yetki isteyen yol/kimlik, etkin grant kesişimi ve manifest effect'i ortak çağrı kapısında denetlenir. (Konsol ile "Merhaba Dünya")yı yazdır. çok slotta iki Configure talebidir. İlk slot Transfer istiyorsa E_PERMISSION; yetkisiz alternatif çağrıya dönülmez.
4. Görünür adayda yanlış slot sayısı E_ARITY, arity uygun ama tip uyuşmazlığı E_TYPE, arity/tip uygun ama grant veya effect sağlanmıyorsa E_PERMISSION. Birden çok farklı imza/AST bütün kapıları geçerse E_AMBIG. Tek-Liste ve çok-slot adayları arasında otomatik öncelik yoktur. Kaynakta sıradan ile veri gruplaması ve parantezsiz birleşik çağrı kendi sözleşmelerini korur.

## 4. Değer, indis, Bind ve sil · S3, M4

Tam Sayı signed64; Ondalıklı Sayı sonlu binary64; Byte 0..255; Karakter Unicode scalar; Yazı scalar dizisi. Tip tag imzada/eşitlikte korunur. Aritmetik Byte'ı sayısal işlemde Tam Sayıya yükseltir; ondalıkla sonuç Ondalıklı. Tam bölme sıfıra doğru; taşma E_RANGE. + iki dolu listenin biri çok öğeliyse sıralı birleştirir; boşsa E_EMPTY; iki singleton türlerine göre sayı toplama veya iki Yazı birleştirme, uyumsuzsa E_TYPE. - × ÷ yalnız sayısal singleton. = sıra, uzunluk, iç yapı ve tag eşitliği; Komut karşılaştırılamaz. NULL slotu içeren Liste immutable snapshot, concat veya taşıma sırasında yapısal şeklini koruyabilir. Seçilmiş NULL slotunun değer tüketimi (aritmetik, Read veya çağrı) ve yok edilmiş varlığa erişim E_NULL. NULL kaynak literali değildir. değil ve ise yalnız Tam Sayı singleton 0/1; eşitlik sonucu bu şekildedir.

Fiil ve operatör sonucu Liste. Sonuç paketinin tek öğesi, bir öğe bekleyen konumda çözülür. Açık Liste, arite 0/1 dahil, bir öğe olarak korunur. Boş işlem sonucu tek öğe bekleyen yerde boş Liste öğesi olarak paketlenir; çok öğe sonuç tek iç Liste olur. ile aynı seviyedeki zincirde soldan sağa her operandı bir öğe yapar; gruplu ile sonucu çok öğeliyse tek iç Liste. Örnekler 9 ile (5+5) → [9,10], 9 ile [5+5] → [9,[10]], 9 ile [10,20] → [9,[10,20]], 9 ile ([10,20]+30) → [9,[10,20,30]]. (9 ile 10)u topla. arity ve rol manifestiyle [19] sonucu verir. Nesne değer tüketimi Read iznine tabidir. Fiil/operatör Liste paketi fiziksel tahsis zorunluluğu doğurmaz.

A_19_, A_i_, A_i+1_, A_2,3_, A_2,3,4_: koordinatlar Tam Sayı singleton, sıra bir tabanlı ve soldan sağa. A_B_1__ iç içe indis, A_2__3_ zincir. Her eksen Liste üzerinde çalışır. 0/negatif/taşma E_INDEX, uyumsuz koordinat tipi E_TYPE, NULL varlık veya slot E_NULL. Aynı seçim ayrı yazma tanıtıcısı değildir. A_6_yı sil. için bağımsız slot grant'ı gerekir; slot silme NULL bırakır, liste uzunluğu ve sonraki indeksler korunur (M). Liste(1) ve Liste[1] erişim değildir.

: hedef slotu RHS kimliğine bağlar, veri kopyalamaz. Yeni literal/list/sonuç yeni değeri tutar. Mehmet: Ali. Mehmet: []. Bu yeniden bağlama Ali'yi geçersiz kılmaz. Yetkili sil, hedef varlığı yok eder ve tüm alias'lar aynı anda NULL/geçersiz olur. Seçilen slot bir NESNE kimliği taşıyorsa aynı destroy kuralı geçerli; slot değeri yok edildiğinde boş Yazı üretilmez. Source-created varlığın yaratıcı leksik bağı için izinli Read/Configure/Transfer ve kapsam işlemlerine açık owner grant kaydı üretilir. Çocuk/slot grant kendi yolu için ayrıca kaydedilir. Yetkili owner yolu silme yapabilir. Kayıt dış/native/alias yola kendiliğinden yayılmaz. Alias etkin rolü, kaynak izni, hedef yol izni ve varlık izin sınırı kesişimidir. Yeniden bağlama eski kimliği öldürmez; tutulmayan geçici kullanım sonunda bırakılır. Nesneye erişim çevrimlerinin fiziksel toplanması, pointer/handle, epoch ve eşzamanlılık #6'ya aittir.

## 5. Döngü ve Tut · S4, M5

Her dosya tek kök döngü ile başlar, boş dosya da RootLoop([]). Her yürütülen {} ayrı leksik scope ve dinamik frame açar. Kardeş scope birbirinden bağımsız, iç gölgeleme geçerlidir. Bağımsız {} veya çağrılabilir gövde yürütme çerçevesidir; NESNE bildirim gövdesi bir defa çocuk kurar ve Tut için ek hedef üretmez. Koşulun {} gövdesi ayrı yürütme çerçevesi. Bir gövde sonundaki tekrarla. aynı çerçevede tekrar işaretler; koşullu olarak çalıştırılabilir, yineleme gövde bitiminde başlar. İşaret yoksa doğal bitiş, yeni bitir/erken çıkış yok. Tekrar locals bağlarını korur, işaret her tur sıfırlanır. Tut bitiş/repeat bayrağını değiştirmez.

ifade tut. her yürütmede bir sonuç katkısı olayı üretir. Alıcı deklarasyonun statik scope'u değil, çağrı/yürütme anındaki doğrudan üst frame'dir. Sıralama gerçekleşme sırası. Her Tut bir katkı; singleton normal tüketimle bir öğe, açık veya çok öğeli Liste tek iç öğe, boş sonuç tek boş Liste. Kimlik taşınabilse bile yazma/çağrı yetkisi devredilmez. B A'nın içindeyken B'nin Tut hedefi A; A'nın Tut'u köke; kök Runtime sonuç kanalına gönderir. Derece atlama yok. Kök çıktı süreç exit code değildir. Çalıştırılan blok veya fiilin Result görünümü kendi gönderdiği katkıların sıralı görünümüdür. Gönderen görünümü ve doğrudan üstün alınan katkı kanalı aynı olayı temsil eder. Alınan katkı kendiliğinden tekrar yayılmaz. ({"merhaba dünya"yı tut.})_1_ bu blok sonucunu seçer ve yeni olay üretmez. Seçilen sonucun açık Tut ile gönderilmesi yeni bir olaydır. AST/IR dinamik parent ile invocation/iteration kimliğini taşır; ayrı çağrı sonuçları ve tekrarlamaları karışmaz. Tut ve Bind ayrı. v0.2 append tut ve dön geçerli çekirdek işlemleri değildir.

## 6. Hata ve uyumluluk · S5, M6

E_UTF8/E_TAG/E_LITERAL → E_PARSE → çözümleme/isim/arity/tip → erişim → çalışma zamanı güvenli durdurma. Birden fazla adayda aynı AST dışındakiler arasında çatışma E_AMBIG; adayın ilk farklı tokenı. Satır/sütun orijinal kaynakta, operatör hatası gerçek AST operatör span'ında. İndis hatası koordinatta; izinsiz hedef rol span'ında. 9223372036854775808 büyüklüğü yalnız doğrudan unary minus + çıplak INT operandıyla signed min olur. Postfix önce bağlanır; eksi işareti selector operandını atlamaz. Sabit bounds, division-by-zero, overflow ve NULL derlemede ret; aksi durumda Runtime aynı tanı kodu ve kaynak ID/span ile güvenli durur. Yarım native etki/rollback politikası #6, hata yutma yok.

Foundation .no/Project.xml arşiv biçimi. .nt ve <proje adı>.xml ayrı proje kipi (M); açık konfigürasyonla seçilir. Birlikte otomatik seçim yok. .nt alias çekirdek/isim/başka alias ile çakışamaz; ile artık çekirdek grup ve bağlamsal rol olduğu için eski >>/<< aliası olarak sessizce yüklenmez. Uyumluluk dönüşümü eski ile yönünü açık taşımalı veya E_ALIAS. .nt / proje manifesti yükleme ve alias bağlama entegrasyonu açık; kabul edilmiş lexer proje dosyası yorumlamaz. >> ve << yalnız açık tek argümanlı pipeline, aynı hedef yönü iki yazım; doğal çağrının varsayılanı değildir.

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

Bağlayıcı sıra son yönetim netleştirmeleri ve kabul edilmiş lexer sözleşmesi, çelişmeyen sahip kararları, Foundation, belgelenen M ayrıntıları. ADDENDUM-015 A typed param, B zero-arity ve -mek/-mak, C iç çağrı, D scope/frame/Tut, NULL, grant ve unary sınırlarını bağlar. v0.4'ün -mek kaldırma tercihi, tek operandlı inner ve eksik primary üretimi geçersizdir. v0.1–0.4 dosyaları ve prototipleri tarihsel kanıttır. REVIEW-004 adversarial FAIL sonuçları tarihsel kalır. Bu belgede yeni Python orağı veya üretim semantik davranışı sunulmaz.

| Güncel sözleşme | Bağlayıcı kayıt |
| --- | --- |
| Rol/fiil, birleşik ile, sembol ve çağrı | SUFFIX-002, VERB-012/R1/R2, DESIGN-CLOSE-014, ADDENDUM-015 A/B/C |
| Kimlik, yeniden bağlama, silme, yetki | OWNERSHIP-003/R1, DESTROY-009, ADDENDUM-015 A/D |
| Sıralı Liste ve sonuç şekli | CALL-006/R1–R3, NOTATION-011 |
| Scope, kök ve doğrudan üst Tut, tekrar | TUT-004/R1–R3, LOOP-008, ADDENDUM-015 D |
| Bir tabanlı _..._ ve subscript | INDEX-010/R1/R2, DESIGN-CLOSE-014. SELECTOR-005/007 eski postfix kuralları geçersiz |
| Katı hata ve konum | ERROR-013, ADDENDUM-015 D, NS-006-A-R1 ve kabul edilmiş lexer |
| Geçiş ve sınır | REVIEW-004, ADDENDUM-015 E, NS-003-CANONICAL-001. #6 fiziksel ABI, #7 corpus, #23 gerçek uygulama kabulü açık. |

## 9. R1 kabul vektörleri ve revizyon

v0.5.1, v0.5'in üç eksik alt referans üretimini ve gruplu bağlamanın imza sınırını kapatır. R1, DESIGN-CLOSE-014 kapsamındaki yönetim netleştirmesidir. v0.5 ve önceki belgeler tarihsel olarak korunur. [R1 yönetim emri](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-7434064485) · [Denetim transkripsiyonu](https://github.com/nopenstudio/NopenScript/pull/22#issuecomment-7434063984) · [Sahip tabanı A5/A8](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-6707861261).

Aşağıdaki gelecekteki tip/izin oracles'ı çözülmüş-token gramer kontrollerinden ayrıdır. Olumlu çağrı örneklerinde belirtilen imza, roller ve grant'ler mevcut kabul edilir.

| Kaynak ve ortam | Beklenen semantik oracle |
| --- | --- |
| Ekrandaki Yenile. ve Yenile sıfır arity Fiil | Tek ChildReference/Eval, çağrı ve payload okuma sayısı 0. |
| Mehmet: Ekrandaki Yenile. | Bind, özgün çocuk kimliğine sınırlandırılmış ikinci erişim yolu bağlar. Ekran Enter grant yoksa E_PERMISSION. |
| Konsol'a Ekrandaki Yenile ekle. ve referans kabul eden imza | Açık operand ChildReference; ekle çağrısı kendi gate'inden geçer. Yenile çağrılmaz. |
| bu'daki Yenile. ve Ekrandaki Odadaki Yenile. | Sırasıyla SELF'ten Enter ve iki bağımsız Enter. İkinci adımın grant'i yoksa E_PERMISSION. Mehmet: bu'daki Yenile. gerekli kalıcılık süresini aşan borrow için E_PERMISSION. |
| (9 ile 10)u topla. ve tek Liste imzası | Bir slot, [9,10], Configure; uygun kütüphane sonucu [19]. |
| (9 ile [10,20])u F. ve Tam Sayı, Liste | İki slot [9, [10,20]], Configure ikisine de istenir; iç Liste bir öğe. |
| (9 ile 10)u F. ve üç açık slot; (9 ile "x")u F. ve iki Tam Sayı | İlk E_ARITY, ikinci E_TYPE. Computed Liste/Result genişletme yoluyla arity kazanmaz. |
| (Konsol ile "Merhaba Dünya")yı yazdır. ve ilk slot Transfer gerektirir | E_PERMISSION. İkinci slot uyumlu olsa da Configure, Transfer yerine geçmez. |
| (9 ile 10)u F. ve hem tek Liste hem iki Tam Sayı imzası görünür ve yetkilidir | İki geçerli ayrı bağlama, E_AMBIG. |

## 10. Üretim kabul vektörleri

Aşağıdakiler gelecekte uygulanacak golden şartlarıdır. Basit adlar için görünür nesne ve fiil imzaları belirtilen ortama yerleştirilir. Çıktılar kanonik AST veya gözlemlenebilir değerdir. E_PERMISSION olumsuzlarında nesne ve imza mevcuttur; yalnız gerçek grant eksiktir.

| Kaynak / ortam | Beklenen | Katman |
| --- | --- | --- |
| Dıştan 10, 20 F. ve ikinci çalışma Dıştan 11, 20 F. | Ayrı child kimliği, destination yok, açık args [10,20] veya [11,20], iki ayrı AST/IR. Çocuk Call/owner Inner yoksa ret. | C# A/C |
| Ekran'dan Konsol'a 10, 20 yazdır. | Konsol ayrı Transfer destination, args [10,20]. Destination Transfer yoksa veya slot rolü sağlanmazsa E_PERMISSION, yanlış arity E_ARITY. | C# A/C, C dinamik |
| Ekran'dan (Panel)i yazdır. | Manifest Configure ister. Panel yalnız Read ise E_PERMISSION, Configure ve diğer gate'ler mevcutsa kabul. | C# A, C dinamik |
| oluştur \|F\|: Konsol, Yazı { 1. Parametreye 2. Parametreyi ekle. } | ekle ikinci slot INT ise E_TYPE; aynı gövdede ikinci slot Tam Sayı ise statik aday. | C# B |
| oluştur \|F\|: Tam Sayı, Tam Sayı { (1. Parametreyi + 2. Parametreyi) tut. } | Typed ordinal 1,2; iki Configure effect biti. Argüman 10,20 ile Result [30]. Ordinal 3 E_INDEX. | C# B/C, C sonuç |
| Fiil içinde X: 1. Parametrenin. | X immutable Read snapshot için yeni değer kimliği. Borrowed bu'yu doğrudan kalıcı X'e bağlama E_PERMISSION. | C# B, C kimlik |
| oluştur \|F\|: () { 1 tut. } F. | Boş imzalı Fiil ve sıfır argüman çağrısı. oluştur \|F\|: { } sıradan NESNE. Operand F = erişim; F'mek ve Fmak görünür tek sıfır arity adayıysa Result [1]. () tek başına E_PARSE. | C# C, C sonuç |
| A_19_, A₁₉ ve -9223372036854775808_1_. | İki indis aynı koordinat 19, özgün span ayrıdır. Eksi ve postfix AST'si korunur; postfix tabanındaki taşan pozitif literal E_RANGE, doğrudan çıplak signed min kabul. | C# D |
| 0x14a, 0x14abc, gerçek NUL quoted / unquoted, Macro Name içinde U+FEFF | Byte+Identifier; E_LITERAL; uzunluklu literal / E_TAG; örnek \|AU+FEFFB\| içinde BOM [2,5), sütun 3→4. | Kabul edilmiş C# lexer sözleşmesi |
| İki sibling {} aynı X bildirir; iç X dış X'i gölgeler | İkisi kabul, tek frame/scope içinde iki X E_DUPLICATE. | C# D |
| Mehmet: Ali. Mehmet: []. veya Mehmet: Ali. Ali'yi sil. | İlki Ali erişimini korur; yetkili ikinci akış eski varlığa bağlı her yolu NULL yapar. Creator grant dış/alias yola yayılmaz. | C# D, C kimlik |
| NULL slotlu Liste tümüyle Read ve concat; aynı slotu seçip çağırma | Liste işlemi slotu korur, seçilmiş NULL değerinde E_NULL. Dinamik dinleme durur ve doğru span yayınlar. | C D |
| ({"x"yı tut.})_1_ okuma ve sonra aynı değerin açık Tut'u | Blok çıkışı ve üst alınan kanalda bir olay, okuma yeni olay üretmez. Açık Tut ikinci, farklı olay. | C dinamik D |
| A kök dışındaki frame'den çağrılır, B A içinden; B iki Tut, A üç Tut. False branch 0, true branch 1; tekrarla iki tur. | B'nin iki olayı sadece A'ya, A'nın üçü çağrı anındaki doğrudan üstüne. False branch katkısız, true branch bir katkı. Tekrar aynı locals ve ayrı iteration, her açık Tut bir olay. | C dinamik D |
| İzinli zamanda değişen indis sınırı, sıfıra bölme, NULL | E_INDEX/E_DIV_ZERO/E_NULL, özgün source ID/span ve güvenli duruş. Statik ispatlanabilen eşdeğer program önden reddedilir. | C# ve C |

Kaynaklar: [DESIGN-CLOSE-014](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-7423143053) · [ADDENDUM-015](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-7432249910) · [REVIEW-004](https://github.com/nopenstudio/NopenScript/pull/22#issuecomment-7432218182) · [Lexer R1 lexical clarification](https://github.com/nopenstudio/NopenScript/issues/8#issuecomment-7432575717) · [Kabul edilmiş C# lexer sözleşmesi](https://github.com/nopenstudio/NopenScript/blob/a3e8fe0614d0d5d0bf03552d898d27de8b22e2e8/docs/NS-006-A-LEXER.md) · [Karar kayıtları ve aday iş emri](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-7432985436).

Geçiş paketi docs/NS-003-HANDOFF.md tarihsel iş planı olarak okunur. Çelişkide bu normatif aday üstündür. Lexer kabulü parser/binder, IR, ABI, Runtime, golden corpus veya uygulama kabulü değildir.
