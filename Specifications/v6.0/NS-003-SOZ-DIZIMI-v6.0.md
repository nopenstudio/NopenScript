# Nopen Script v6.0 normatif sözleşme adayı

**Durum:** REVIEW_READY adayı · **Dil sürümü:** 6.0 · **Fiziksel profil:** ABI 1.1 R2 değerlendirmesi §8

Bu sözleşme v6.0 kaynak modu içindir. Bağımsız normatif kabul, araçların üretim uygulamasından önce gerekir. v0.5.1 kaynak modu, belgeleri ve kanıtları kendi sürümünde geçerlidir. Derleme açık mod seçer. Dosyadaki apostrof veya bir derleme hatası başka moda otomatik geçiş başlatmaz. Düzenek, C# Compiler’ın kaynak çözümlediği ve Nopen Runtime’ın doğrulanmış paket çalıştırdığı modeldir.

## 1. Kaynak, tokenlar ve sürüm sınırı

Kaynak katı UTF-8. E_UTF8 ilk bozuk dizinin özgün bayt aralığını taşır. Bayt ofseti sıfır tabanlı, satır ve Unicode scalar sütunu bir tabanlı, aralık yarı açıktır. LF, CR ve CRLF bir satır adımı. İlk UTF-8 BOM'un baytları ofsete dahil, sütuna dahil değildir. Sonraki U+FEFF literal dışında, yorum ve Macro Name dahil, kendi üç baytlık aralığında E_TAG. Yazı veya Karakter içindeki U+FEFF ve gerçek U+0000 veridir. Literal dışındaki U+0000 E_TAG. // yorumu satır sonuna veya EOF'a kadar.

İsim Letter ile başlar ve Letter/Mark/Nd ile sürer. _ ve ₀–₉ isim dışıdır. Önce NFC, sonra Türkçe I→ı ve İ→i ile Unicode 15.0.0 basit küçük harf eşlemesi ve son NFC. Ham yazım ve kanonik anahtar ayrı saklanır. Platform NFC desteği Türkçe bileşim ve U+10EFD sıralamasıyla sınanır. Bu kontrolleri karşılayamayan platformda non-ASCII isimler için açık platform hatası verilir. Bu iki kontrol her hostun tam Unicode uyumluluğunu belgelemeye yetmez. Literaller canonical ad eşlemesine girmez. Macro Name dikey çizgiler arasında bir veya çok sözcük içerir. İçte yalnız ASCII boşluk veya yatay sekme ayırır ve tek boşluğa iner. Boş içerik, kenar boşluğu, satır sonu ve NBSP E_TAG. Macro Name bildirimde kullanılır. oluştur, ise, değil, tekrarla, tut, ile, bu rezerve. Al, eğer, bitir, dön, fiil ve Nesne~ çekirdek anahtarları değildir.

INT ASCII rakam dizisidir. DEC iki ASCII rakam dizisi arasında bitişik noktayı içerir. BYTE 0x ve tam iki ASCII hex hanedir. Üçüncü bitişik hex tek başına a/A/e/E isim adayıysa BYTE ve sözcük ayrı korunur. Bunun sınırı EOF veya pinli isim devam kümesinin dışında bir scalar'dır. 0x14a, 0x14e ve 0xFFa korunur, 0x14abc ve 0xAA3 E_LITERAL. 0xAAg örneğinde hex dışı g ayrı addır. 0x ve 0x0 E_LITERAL. Sayısal büyüklük lexer'da dönüştürülmez. Yazı çift, Karakter tek tırnaklıdır; Karakter tek scalar taşır. Ters eğik çizgi, iki tırnak ve n/r/t kaçışları geçerlidir. ; E_TAG.

Unicode sabit alt indis A₁₉, A_19_ ile aynı seçim AST'sini ve orijinal kaynağın span'ını üretir. Unicode ardışık alt rakam dizisi tek pozitif/0 aday INT'tir. Diğer matematiksel görsel alt indisler genel ASCII _ifade_ yazımına çevrilir; derleyici tipografik farklılık tahmin etmez. _ ayıracı bağlamı iç içe olabilir. Ctrl+B ve kayıpsız IDE görüntüleme hedefi, kaynak metin işlemenin önkoşulu değildir.

Düz tek tırnak yalnız Karakter literalini açar veya kapatır. Kaçışlar literal içinde değerlendirilir. Bir addan sonra gelen düz tırnak da literal diline girer. Örneğin kapanmayan `Ekran'ın.` dizisi lexer aşamasında E_LITERAL üretir. Sağ tek tırnak U+2019, literal metni dışında E_TAG üretir. Bir adın ağzında ayraç tokenı üretilmez. Yorum içeriği ve literal içeriği isim ayrıştırmasına katılmaz. Byte tokenındaki mevcut üçüncü hex sınırı değişmez. `0x14a` iki lexical token üretir. Transfer yorumu yalnız uygun sözdizimi bağlamında mümkündür.

## 2. Çekirdek gramer ve bağlamsal terminaller

[grammar.ebnf](grammar.ebnf) aşağıdaki gramerin makine okunabilir eşidir. [operators.json](operators.json) aktif yüzey biçimlerini ve token sözleşmesini tanımlar. Tırnaklı büyük adlar terminal kategorileridir. Kaynak tokenlarından önce bağımsız olarak lexical akış çıkarılır, sonra bu kategoriler için tüm geçerli özgün aralık adayları kurulur. Gramer her kapsamda tüm girişin tüketilmesini gerektirir.

~~~ebnf
program: declaration* statement*
declaration: "CREATE" "MACRO" ("DOT" | "COLON" (body | signature body))
signature: "LP" "RP" | type_ref ("COMMA" type_ref)*
type_ref: "MACRO" | "NAME"
body: "LB" program "RB"
statement: bind | conditional | repetition | emit | command | body | expression "DOT"
bind: "TARGET" "COLON" expression "DOT" | "SELF" "COLON" expression "DOT"
conditional: expression "IF" "COLON"? (body | statement)
repetition: "REPEAT" "DOT"
emit: (expression role? | prefixed_named) "KEEP" "DOT"
command: invoke "DOT" | "BARE" "DOT" | pipeline "DOT"
pipeline: expression "RIGHT" "VERB" | "VERB" "LEFT" expression
invoke: inner | external | combined | grouped | indexed
inner: "ENTER"* "INNER" destination? arguments? "VERB"
destination: "TRANSFER"
external: ("ENTER"* ("TRANSFER" | "CONFIGURE") | parameter_access) arguments? "VERB"
combined: "NAME" "WITH" operand "VERB"
grouped: (postfix role | prefixed_named) "VERB"
indexed: ("ENTER"* "NAME" selector+ role | "ENTER"* role "NAME" selector+ | role "ENTER"+ "NAME" selector+) "VERB"
arguments: operand ("COMMA" operand)*
operand: parameter_transfer | postfix role? | prefixed_named
prefixed_named: role named_postfix | "ENTER"+ role "NAME" selector*
named_postfix: ("ENTER"* "NAME" | "SELF") selector*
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

### 2.1 Token ve ayırıcı sözleşmesi

LS/RS `[]`, LB/RB `{}`, LP/RP `()`, SUB `_`, SUBDIGITS tek ardışık Unicode alt rakam tokenı. WITH `ile`, KEEP `tut`, IF `ise`, NOT `değil`, REPEAT `tekrarla`, CREATE `oluştur`, SELF `bu`. MACRO Macro Name bildirimi. COLON, DOT, COMMA, EQ, LEFT, RIGHT, PLUS, MINUS, STAR, SLASH sırasıyla `:`, `.`, `,`, `=`, `<<`, `>>`, `+`, `-`, `*`, `/`. INT/DEC/BYTE/CHAR/TEXT §1 tokenlarıdır. ORD bir INT ve bitişik nokta, ardından ordinal konumunda Parametre rol terminaliyle tamamlanır. Ondalık nokta DEC içinde kalır. İsim segmentleri arasında bitişik nokta yalnız qualified bağlamda kullanılır. Kalan nokta statement terminatörüdür ve onu trivia, sağ sınırlayıcı veya EOF izler. Söz konusu ayrımlar Lexer’da isim birleştirmesi gerektirmez. Virgül ayrı açık argüman, koordinat, Liste öğesi veya imza slotu ayırıcısıdır. Ayraçlar ait oldukları en iç üretimde çözülür. Role ve callable arasına virgül girmez. İç bloktaki terminatör dış selector adayının sınırını kesmez.

NAME kayıtlı tam ad adayı, TARGET Bind slotu, VERB çağırma konumundaki tam fiil adı adayı, BARE tek yalın adla yapılan sıfır argüman komut adayıdır. NAME veri tüketiminde implicit yürütme oluşturmaz. BARE ve erişim aynı adı aynı yerde seçerse görünür sıfır argümanlı Fiil komut sayılır, sıradan NESNE erişim sayılır. Erişim zincirinin son çıplak çocuğu implicit çağrıya dönüşmez. Qualified ad segmentleri görünür modül/kapsam bağlamında çözülür. Dotted sözcük dizisi qualified bağlam yoksa yeni komut oluşturmaz. MACRO nominal tür slotunda yeni nominal bildirebilir. Tip adları ve ordinals nesne operatörlerine dönüştürülmez.

Bind üretiminde TARGET sıradan leksik slot hedefidir. SELF yalnız çıplak bu hedefi için ayrı terminal olarak tanınır; TARGET, NAME, bildirim veya yeni slot olarak yorumlanmaz. Bu sözdizimsel tanıma bağlama yetkisi vermez. SELF hedefinin bağlamı, kimliği ve yetki isteği §3–4 uyarınca çözülür.

### 2.2 Dört yüzey biçimi

Bir adın kaynak yüzeyi için aşağıdaki dört biçim aynı rolü aynı operand aralığına bağlar. `AD·OP` ve `OP·AD` tek bitişik yüzey, `AD OP` ve `OP AD` ayrı kaynak tokenlarıdır. Ayrık rol başlığı ile en yakın ad kenarı arasında aynı satırda en az bir ASCII boşluk veya yatay sekme gerekir. Yorum veya satır sonu rol ve operandı birleştirmez. Çok sözcüklü adın ilan edilmiş iç boşlukları korunur ve kanonik ad anahtarında tek boşluğa iner. Bitişik biçim yalnız adın ilgili dış kenarındaki token içinde, Unicode scalar sınırında bölünür. Bağımsız OP sözcüğü genel bir anahtar sözcüğe dönüşmez.

| Rol ve mevcut etkisi | AD·OP | AD OP | OP·AD | OP AD |
| --- | --- | --- | --- | --- |
| Read | `Ekranın` | `Ekran ın` | `ınEkran` | `ın Ekran` |
| Transfer | `Konsola` | `Konsol a` | `aKonsol` | `a Konsol` |
| Configure | `Paneli` | `Panel i` | `iPanel` | `i Panel` |
| Inner | `Ekrandan` | `Ekran dan` | `danEkran` | `dan Ekran` |
| Enter | `Ekrandaki` | `Ekran daki` | `dakiEkran` | `daki Ekran` |
| Explicit | `Fmek` | `F mek` | `mekF` | `mek F` |

Her satır örnek yüzeydir. Read ve Explicit dışında satır tek başına tamamlanmış statement iddiası taşımaz. Ailedeki yazımlar değişmez. Read `ın in un ün nın nin nun nün`, Transfer `a e ya ye`, Configure `ı i u ü yı yi yu yü nı ni nu nü`, Inner `dan den tan ten ndan nden`, Enter `daki deki taki teki ndaki ndeki`, Explicit `mek mak`. Ünlü uyumu tahmini yeni operatör üretmez. Dört biçim Binary, Bind, Tut, koşul, değil veya pipeline yönünü ya da operand sırasını değiştirmez.

ENTER, tam bir kapsam adımıdır. `budaki`, `bu daki`, `dakibu`, `daki bu` bağlı SELF üzerinde aynı adımı kurar. Kök ad veya SELF, sonra her Enter adımında önceki scope’un doğrudan çocuğu seçilir. Terminal READ, TRANSFER, CONFIGURE ve INNER rolü kendine ait ad yüzeyiyle gelir. Ayrık Enter operatörü hedef çocuğa kaymaz. `daki Ekran ın Panel.` ifadesinde Enter Ekran’a, Read Panel’e aittir. Qualified modül adının prefix rolü ilk dış kenarda, postfix rolü son dış kenarda bulunur. Nitelik içindeki noktalar rolün operandını bölmez.

`PARAM_READ`, `PARAM_CONFIGURE`, `PARAM_TRANSFER` yalnız Parametre metin tabanında ilgili dört biçimi kabul eder. ORD bu terminalden önce kalır. Örneğin `1. Parametreyi` ile `1. yi Parametre` aynı ordinal ve Configure rolünü taşır. `yi 1. Parametre` yeni bir ordinal yüzeyi oluşturmaz. Salt Transfer parametresi yalnız operand veya receiver adaylığına girer.

Selector, rol uygulanmadan önce base ve koordinatlarıyla tamamlanır. Postfix `Panel_6_yı` ve `Panel_6_ yı`, prefix `yıPanel_6_` ve `yı Panel_6_` aynı indeksli Configure adayına dönüşür. İç içe ve zincir selector, Unicode sabit alt indis ve nitelikli yol gerçek sınırlarını korur. Prefix rol tek bir tamamlanmış ad/selector postfixine uygulanır. Örneğin `yı Panel_6_ sil.` indeksli çağrıdır. Aynı rol koordinatın içine taşınmaz. R_TRANSFER, R_CONFIGURE ve R_READ terminali çıplak/suffixed operand etkisini taşır. Ad olmayan literal, grup veya Liste önceki bitişik postfix rolünü korur. Örneğin `"x"yı` geçerli bir yüzeydir. Ad dışı operand için yeni prefix veya ayrık postfix biçimi bu profilde tanımlanmamıştır. `yı "x"` aday dışıdır. Ham aritmetik veya unary ifade çağrı operandı sayılmaz. Kullanıcı `(1+2)` gibi bir postfix grup kurabilir. Tut üretimindeki expression role? kendi kapsamını korur.

**Kapsamlı selector projeksiyonu.** Çocuk prefix biçimleri `Ekrandaki yıPanel_6_ sil.` ve `Ekrandaki yı Panel_6_ sil.`, kaynak sırasıyla `ENTER R_CONFIGURE NAME SUB INT SUB VERB DOT` üretir. Çocuk postfix biçimleri `Ekrandaki Panel_6_yı sil.` ve `Ekrandaki Panel_6_ yı sil.`, `ENTER NAME SUB INT SUB R_CONFIGURE VERB DOT` üretir. Tüm yola konan mevcut prefix `yı Ekrandaki Panel_6_ sil.` de geçerlidir. Bu üç kategori düzeni aynı exact çocuk yolu, tuple [6], ROW lokatörü ve Configure etkisine iner. Çoklu Enter zinciri her adımı ayrı korur. Unicode alt indis bir SUBDIGITS terminali, ASCII indis dengeli SUB dizisi olarak kalır.

Aynı projeksiyon Tut ve çağrı operandları için geçerlidir. `Ekrandaki ın Panel_6_ tut.` terminal çocuğun seçilmiş satırını okur. `ENTER R_READ NAME SUB INT SUB KEEP DOT` içinde rol tamamlanmış selector’a bağlıdır. Aday, prefix rolü çıplak `READ` ile tabanda tüketip ardından yeni bir selector uygulayamaz. Mevcut bağımsız Read-primary üzerinde kurulan postfix işlemler kendi aralık ve anlamlarını korur. `Konsol a Ekrandaki ın Panel₆ ekle.` içinde scope/selector aralıkları tek açık operandı, Transfer yüzeyi ayrı alıcıyı korur.

Aday kaydı, her Enter adımının tam/taban/rol aralıklarını kaynak sırasıyla ve terminal adın bağımsız aralığını taşır. Seçilen yolun tam aralığı rol önde ise rolün konumunu da kaplayan bir zarf olabilir. Koordinat ve tam selector span'ları ile terminal rol span'ı ayrı kalır. Çözümün sırası owner ve her Enter adımı, terminal base, soldan sağa koordinatlar, sonra seçime bağlı snapshot veya exact ROW grant/çağrı kapısıdır. İşlem öncesi canlılık ve revalidation kuralları değişmez.

Explicit, görünür sıfır açık argümanlı callable için tek rol adayı üretir. Literal, liste ve satır lokatörü üzerinde Explicit, Inner veya Enter sözdizimi türetilmez. Parametre, scope ve indeks operatörleri fiziksel olarak rol tokenlarını çalıştırmaz. Bir grupta boş `()` yalnız imzadır.

### 2.3 Aday çözümü ve kaynak aralığı

Kanonik tam adı ve her kayıtlı operatör bölünmesini ayrı aday yap. Kaynaktaki her adayda tam aralık, operand aralığı, ham rol aralığı, yerleşim, ayrıklık, gerekiyorsa her yol ve koordinat aralığı bulunur. Role ait bireysel aralık operandın tamamıyla değiştirilmez. Kanonikleştirme aralığı yeniden yazmaz. NFC altında birden fazla raw split aynı canonical sonuç ve erişim yolunu verirse tek anlamsal aday kalır. İlk ayrışan özgün aralığı belirleyebilmek için kaynak eşlemesi korunur.

İç owner’dan sonra Transfer yüzeyi bir destination adayıdır. Söz dizimi ve imza izin veriyorsa ayrı bir açık operand adayı da olabilir. Destination, açık argüman sayısını tüketmez. İlk operand receiver/owner/destination’dan sonra gelir. Sonraki açık operandlar virgül ister. Son ad yüzeyi, bulunduğu konum izin veriyorsa bir operand ve en az bir gerçek callable adı sözcüğü olarak bölünebilir. Önceden açık operand alınmışsa yeni operand için virgül gerekir. Tek operandlı grouped veya combined üretime ek operand türetilmez. Bağımsız rol sözcüğü bir operandı bitirebilir. Callable adı için zorunlu kalan ad aralığının yerini kendi başına dolduramaz. Çok sözcüklü ve qualified callable bölümleri korunur.

Aynı AST, çağrı convention’ı, rol, bağlı yol/kimlik, imza ve operand sırasına inen adaylar tekilleştirilir. Yol veya rol farklıysa aynı entity’ye işaret etse dahi adaylar farklıdır. Yapısal ve statik olarak birden fazla farklı aday kalırsa E_AMBIG. En uzun ek veya görünen ilk ad seçilmez. Yetki seçilmiş aday üzerinde denetlenir. Eksik izin başka ayrışım veya daha ayrıcalıklı yol seçtirmez.

Öncelik en iç grup, postfix selector, unary, çarpma/bölme, toplama/çıkarma, ile, eşitlik, değil ve komut biçimidir. Soldan sağa değerlendirme korunur. Çağrı gerçek callable hedefiyle başlar. External receiver, inner owner/child ve varsa destination ilgili convention’daki sırada, açık argümanlar soldan sağa değerlendirilir. Inner owner ve child seçimi destination ve açık operand etkilerinden önce belirlenir. Gate, etkilerden sonra canlılık, tam grant ve satır koordinatlarını yeniden doğrular. Rolün öne yazılması çağrı veya koordinat sırasını değiştirmez.

## 3. Nesne, çağrı ve yetki

NESNE kimlik, sıralı Liste verisi, çocuk kapsamı ve isteğe bağlı Komut taşır. Sekiz kategori Tam Sayı, Ondalıklı Sayı, Byte, Karakter, Yazı, Komut, Liste, Macro Name. Macro Name derleme zamanı kategorisi; NESNE dokuzuncu tür değildir. Sıralı tip imzası veya boş () imzası taşıyan oluştur bildirimi Fiil'dir; imzasız gövde NESNE kapsamıdır. Adı belirtilen açık çağrı ve çıplak komut yalnız görünür, sıfır açık argümanlı fiili ortak kapı üzerinden çağırır. Tür slotunda yeni Macro Name yeni nominal tür kaydıdır; mevcut nominal/yerleşik tür çıplaktır. Yerleşik Yazı tekrar bildirilemez (E_DUPLICATE). Parametre ordinali bir tabanlıdır; external imzada ilk slot ayrı alıcıdır. İmza boşluğu statik arity, tip ve yetki doğrulamasıyla kapanır. Örtük üye parametresi bu ayrı alıcıdır; CallInner için owner, dış fiil için tanımlı alıcı slotu. Kök/alıcısız bu E_CONTEXT. NESNE bildiriminde çağrılabilir imza yoktur. Bu nesnenin yalın erişimi çağrı üretmez, açık yürütme isteği E_NOT_CALLABLE.

Bildirim isimleri en yakın leksik katmanda gövde önünde kaydedilir. Önce parametre/yereller, sonra alıcı çocukları ve dış leksik katmanlar. Aynı katman tekrar E_DUPLICATE, bir iç katmandaki gölgeleme geçerli. Virgül ayrı argümandır. Katalog (rol, nominal tür, tam fiil adı, imza) içerir. Adaylar §2 ve §6 uyarınca sözdizimi, kapsam ve imzayla çözülür. Yetki okuması başka kimliğe fallback üretmez. Dinamik çağrı aynı statik izin sınırına sahiptir ve Runtime efekt önkoşulunu tekrar doğrular; bilinmeyen gövde için imza/effect manifesti zorunlu.

| Ek / işlem | Aday rol |
| --- | --- |
| -ın Read | Veriyi gözler. Anlık immutable gözlem döndürür (M), kimlik/yetki devri yok. |
| -a Transfer | İmzası açık aktarım/append rolü; Configure veya genel okuma vermez. |
| -ı Configure | Hedef için okuma ve değiştirme isteği; Transfer/append içermez. |
| -dan CallInner | Owner içindeki izinli çocuk fiil, bu owner, isteğe bağlı ayrı transfer destination. |
| -daki Enter | Bir kapsam adımı. Read, Modify, Transfer ya da Call üretmez. |

Her çözüm adımında (erişim yolu, bağlı kimlik) taşınır. Kök slot ve nesne grant'ı ayrıdır. Bir sonraki yol için açık descendant grant gerekir, kanonik asıl adın izinleri alias yoluna kopyalanmaz. Her ara yol Enter, son yol talep edilen rol ve aynı kimlik üst sınırı ile denetlenir. İç fiilin çağrı grant'ı ayrı, destination Transfer ve nominal tip ayrı. Ordinal/indis bir değer seçer; yazma için tam hedef yola ve koordinata özel Configure grant'ı gerekir. Okuma veya görünür imza yazma yetkisi üretmez. Parametre veya bu borcu ilgili çağrı çerçevesiyle sınırlı, Bind veya geri dönen yetki sağlamaz.

**Alt nesne referansı.** reference, özgün span'larıyla birlikte (erişim yolu, canlı bağlı kimlik, etkin kısıtlar ve varsa borrow süresi) taşır. Enter zincirinin her adımı erişilen yol ve bağlı kimlik için ayrı Enter grant ister. Terminal çocuk için mevcut yol/kimlik erişimi doğrulanır. Referansın kendisi Read, Configure, Transfer veya Call isteği yaratmaz. Bu roller yalnız ilgili açık işlem veya belgelenmiş değer tüketimiyle doğar ve yeniden denetlenir. Sonraki postfix/indis ve operand işlemleri referansın kısıtlarını devralır. Read, indexed ve CallInner aynı referans üretimine indirgenmez. Bağımsız ifadede referans değerlendirilir ve kullanılmayan sonuç bırakılır. Bind kalıcı erişim oluşturuyorsa kaynak etkin yetkileri, hedef yol ve varlık sınırı kesişir. budaki Yenile çağrı çerçevesinden borçluysa onu kalıcı alias olarak tutma isteği E_PERMISSION.

**Tipli parametre.** İmza gövde çözümünden önce kurulur. Ordinal 1..arity, taşması statik E_INDEX. ParameterValue düğümü (ordinal, yerleşik/nominal tip, Liste veya Result şekli, Read/Configure rolü, özgün span) taşır. Read ve Configure okuma biçimleri primary olarak aritmetik, eşitlik, Liste, indis, Tut ve Bind RHS'inde kullanılabilir. Read gözlemi immutable snapshot üretir. Bind bu sonucu yeni değer kimliğine bağlar. Borrowed parametre veya bu kimliğinin kalıcı Bind yoluna kaçışı E_PERMISSION. Transfer-only parametre value primary değildir. Okuma, ilgili READ veya CONFIGURE bitini slotun gövde effect özetine ekler.

**Ortak çağrı kapısı.** Her çağrı adayında tam ad, tür, açık slot sayısı ve sırası, ihtiyaç duyulan efekt ile gerçek granted roller bir bütün olarak doğrulanır. İmza eşleşmesi grant ispatı sayılmaz. İç fiil AST/IR owner erişim yolu, bağlı child kimliği, child Call grant, varsa ayrı Transfer destination, sıralı açık argümanlar, bağlanan imza, effect ve özgün span'ları taşır. Destination varsa ilk slot olarak etiketlenir; açık argüman sayısına gizlice eklenmez. Açık argümanın kimliği/yolu, tip, requested ve granted roller ile span ayrı korunur. 10 ve 11 farklı literal, AST ve IR'dir. Dinamik kontrol tekrar yapılır.

Fiil gövdesinden slot bazında asgari rol gereksinimi çıkar. Harici kapsam kullanımı kendi manifest grant'ı ile çözülür. Rol isteği ve mevcut grant kesişir; eksik bit E_PERMISSION. -ı, Transfer talebinin yerine geçmez. Yalnız özneyle başlayan birleşik çağrı Konsol ile "Merhaba Dünya"yı yazdır. sözdiziminde ilk parametreye Transfer+Configure ister. Parantezli ile çağrısı aşağıdaki imza kurallarını kullanır. Konsola "Merhaba Dünya"yı yazdır. yalnız ilk slot Transfer, ikinci slot Configure/Read gereksinimindeyse ve grant'ler uygunsa geçerli. Normal 9 ile 10 veri gruplaması yetkisiz salt değer işlemidir. Yeni -la/-le yok.

**Gruplu ile çağrısında imza bağlama.** Gruplu ifade, rol eki ve görünür tam fiil adı çözüldükten sonra adaylar görünür bildirilen imzalardan üretilir. Fiilin yazımına göre özel seçim yoktur.

1. Açık listesi tek Liste slotundan oluşan imzada parantezli ile grubunun tamamı bir Liste operandıdır. Örneğin (9 ile 10)u topla. bu imza için tek Configure slotuna [9,10] bağlar; uygun kütüphane sonucu [19].
2. Birden çok açık slotlu imzada, yalnız çağrıya verilen sözdizimsel ile grubunun en üst düzey operandları ayrılır. Operand sayısı açık slot sayısıyla eşit olmalı ve sıra korunmalıdır. İç Liste, parantezle içe alınmış ile grubu ve hesaplanmış operand tek öğe kalır. Keyfi Liste/Result değerinin öğeleri arity uydurmak için yayılmaz. Bir adet iç Liste üretmek için ekstra receiver/destination türetilmez.
3. Grup eki, seçilen bağlama biçimindeki her slota aynı mevcut rolü ister. Tek Liste slotunda rol yalnız o slota uygulanır. Elemanı Listeye koymak ona izin vermez. Her yetki isteyen yol/kimlik, etkin grant kesişimi ve manifest effect'i ortak çağrı kapısında denetlenir. (Konsol ile "Merhaba Dünya")yı yazdır. çok slotta iki Configure talebidir. İlk slot Transfer istiyorsa E_PERMISSION; yetkisiz alternatif çağrıya dönülmez.
4. Görünür adayda yanlış slot sayısı E_ARITY, arity uygun ama tip uyuşmazlığı E_TYPE, arity/tip uygun ama grant veya effect sağlanmıyorsa E_PERMISSION. Birden çok farklı imza/AST yetki kapısı öncesi yapısal çözümden geçerse E_AMBIG. Tek-Liste ve çok-slot adayları arasında otomatik öncelik yoktur. Kaynakta sıradan ile veri gruplaması ve parantezsiz birleşik çağrı kendi sözleşmelerini korur.

## 4. Değer, indis, Bind ve sil

Tam Sayı signed64; Ondalıklı Sayı sonlu binary64; Byte 0..255; Karakter Unicode scalar; Yazı scalar dizisi. Tip tag imzada/eşitlikte korunur. Aritmetik Byte'ı sayısal işlemde Tam Sayıya yükseltir; ondalıkla sonuç Ondalıklı. Tam bölme sıfıra doğru; taşma E_RANGE. + iki dolu listenin biri çok öğeliyse sıralı birleştirir; boşsa E_EMPTY; iki singleton türlerine göre sayı toplama veya iki Yazı birleştirme, uyumsuzsa E_TYPE. - × ÷ yalnız sayısal singleton. = sıra, uzunluk, iç yapı ve tag eşitliği; Komut karşılaştırılamaz. NULL slotu içeren Liste immutable snapshot, concat veya taşıma sırasında yapısal şeklini koruyabilir. Seçilmiş NULL slotunun değer tüketimi (aritmetik, Read veya çağrı) ve yok edilmiş varlığa erişim E_NULL. NULL kaynak literali değildir. değil ve ise yalnız Tam Sayı singleton 0/1; eşitlik sonucu bu şekildedir.

Fiil ve operatör sonucu Liste. Sonuç paketinin tek öğesi, bir öğe bekleyen konumda çözülür. Açık Liste, arite 0/1 dahil, bir öğe olarak korunur. Boş işlem sonucu tek öğe bekleyen yerde boş Liste öğesi olarak paketlenir; çok öğe sonuç tek iç Liste olur. ile aynı seviyedeki zincirde soldan sağa her operandı bir öğe yapar; gruplu ile sonucu çok öğeliyse tek iç Liste. Örnekler 9 ile (5+5) → [9,10], 9 ile [5+5] → [9,[10]], 9 ile [10,20] → [9,[10,20]], 9 ile ([10,20]+30) → [9,[10,20,30]]. (9 ile 10)u topla. arity ve rol manifestiyle [19] sonucu verir. Nesne değer tüketimi Read iznine tabidir. Fiil/operatör Liste paketi fiziksel tahsis zorunluluğu doğurmaz.

A_19_, A_i_, A_i+1_, A_2,3_, A_2,3,4_: koordinatlar Tam Sayı singleton, sıra bir tabanlı ve soldan sağa. A_B_1__ iç içe indis, A_2__3_ zincir. Her eksen Liste üzerinde çalışır. 0/negatif/taşma E_INDEX, uyumsuz koordinat tipi E_TYPE, NULL varlık veya slot E_NULL. Aynı seçim ayrı yazma tanıtıcısı değildir. A_6_yı sil. için bağımsız slot grant'ı gerekir; slot silme NULL bırakır, liste uzunluğu ve sonraki indeksler korunur (M). Liste(1) ve Liste[1] erişim değildir.

: hedef slotu RHS kimliğine bağlar, veri kopyalamaz. Yeni literal/list/sonuç yeni değeri tutar. Mehmet: Ali. Mehmet: []. Bu yeniden bağlama Ali'yi geçersiz kılmaz. Yetkili sil, hedef varlığı yok eder ve tüm alias'lar aynı anda NULL/geçersiz olur. Seçilen slot bir NESNE kimliği taşıyorsa aynı destroy kuralı geçerli; slot değeri yok edildiğinde boş Yazı üretilmez. Source-created varlığın yaratıcı leksik bağı için izinli Read/Configure/Transfer ve kapsam işlemlerine açık owner grant kaydı üretilir. Çocuk/slot grant kendi yolu için ayrıca kaydedilir. Yetkili owner yolu silme yapabilir. Kayıt dış/native/alias yola kendiliğinden yayılmaz. Alias etkin rolü, kaynak izni, hedef yol izni ve varlık izin sınırı kesişimidir. Yeniden bağlama eski kimliği öldürmez; tutulmayan geçici kullanım sonunda bırakılır. Nesne erişim çevrimlerinin fiziksel toplanması, handle nesilleri ve eşzamanlılık §8’de atıf verilen ABI profilindedir.

bu: ifade. biçimi, mevcut çağrı çerçevesinin örtük alıcısını hedefleyen Bind isteğidir. SELF yeni bir leksik Bind slotu, yeni nesne kimliği, alias veya sahiplik kaydı oluşturmaz. Alıcısız bağlam E_CONTEXT'tir. Alıcılı bağlamda statik çözüm mevcut alıcı yolu/kimliği, REF/borrow niteliği, RHS yapısı ve Bind (bit 7, maske 128) isteğini, SELF'in özgün aralığıyla taşır; bu istek grant değildir. Ödünç SELF'i yeniden bağlama isteği permission aşamasında E_PERMISSION ile reddedilir. Statik çözüm yetki reddini öne çekmez; geçerli kaynak/Parser/bildirim ve statik tip/bağlam kuralları ile §6.2 tanı önceliği korunur. Başarısız istekte slot, kimlik veya bağlama yayımlanmaz.

## 5. Döngü ve Tut

Her dosya tek kök döngü ile başlar, boş dosya da RootLoop([]). Her yürütülen {} ayrı leksik scope ve dinamik frame açar. Kardeş scope birbirinden bağımsız, iç gölgeleme geçerlidir. Bağımsız {} veya çağrılabilir gövde yürütme çerçevesidir; NESNE bildirim gövdesi bir defa çocuk kurar ve Tut için ek hedef üretmez. Koşulun {} gövdesi ayrı yürütme çerçevesi. Bir gövde sonundaki tekrarla. aynı çerçevede tekrar işaretler; koşullu olarak çalıştırılabilir, yineleme gövde bitiminde başlar. İşaret yoksa doğal bitiş, yeni bitir/erken çıkış yok. Tekrar locals bağlarını korur, işaret her tur sıfırlanır. Tut bitiş/repeat bayrağını değiştirmez.

ifade tut. her yürütmede bir sonuç katkısı olayı üretir. Alıcı deklarasyonun statik scope'u değil, çağrı/yürütme anındaki doğrudan üst frame'dir. Sıralama gerçekleşme sırası. Her Tut bir katkı; singleton normal tüketimle bir öğe, açık veya çok öğeli Liste tek iç öğe, boş sonuç tek boş Liste. Kimlik taşınabilse bile yazma/çağrı yetkisi devredilmez. B A'nın içindeyken B'nin Tut hedefi A; A'nın Tut'u köke; kök Runtime sonuç kanalına gönderir. Derece atlama yok. Kök çıktı süreç exit code değildir. Çalıştırılan blok veya fiilin Result görünümü kendi gönderdiği katkıların sıralı görünümüdür. Gönderen görünümü ve doğrudan üstün alınan katkı kanalı aynı olayı temsil eder. Alınan katkı kendiliğinden tekrar yayılmaz. ({"merhaba dünya"yı tut.})_1_ bu blok sonucunu seçer ve yeni olay üretmez. Seçilen sonucun açık Tut ile gönderilmesi yeni bir olaydır. AST/IR dinamik parent ile invocation/iteration kimliğini taşır; ayrı çağrı sonuçları ve tekrarlamaları karışmaz. Tut ve Bind ayrı. v0.2 append tut ve dön geçerli çekirdek işlemleri değildir.

## 6. Ad çakışması, tanılar ve uyumluluk

### 6.1 Bildirim çakışması

Bir ad çözüm kümesi ve kullanım bağlamında iki farklı görünür yüzey anahtarı `N` ve `B` için, etkin rol `O` ile `N = canon(B·O)`, `canon(B O)`, `canon(O·B)` veya `canon(O B)` ise ve bu yüzey aynı konumda hem çıplak ad hem rol operandı olabiliyorsa bildirim reddedilir. `canon`, §1 Unicode ve sözcük boşluğu kurallarıyla hesaplanır. Yalnız kayıtlı rol spellings ve §2’de etkin bu konuma ait adaylar kullanılır. Sayı, karakter, metin ve çıplak role benzeyen sıradan adlar bu nedenle tek başına yasaklanmaz. Operandın nominal tipi, imza, yetki ve canlılık durumu çakışmayı gizlemez. Aynı varlığa giden iki farklı görünür alias adı da farklı yüzeylerdir.

Compiler kapsamı tamamen kaydeder, aynı anahtarın yinelenmesini denetler, sonra çakışmayı her görünür çözüm kümesinde saptar. `Arab` ve `Araba` birlikte Transfer `a` ile çakışır. `Araba` tek başına geçerlidir. `Ekran` ve `Ekranın`, ya da `Ekran` ve `ınEkran` birlikte Read ile çakışır. İki bildirim sırasının ikisi de aynı kanonik çift ve işlem için E_OPERATOR_CONFLICT üretir. Ana span, rol biçimine eşit tam adın bildirilen ad aralığıdır. İlişkili span, taban ad bildiriminin aralığıdır. Görünürlüğü import/alias oluşturduysa onun yerel ekleme span’ı ayrıca ilişkilendirilir. Sabit işlem, konum ve ad sırası teşhisleri yeniden üretilebilir kılar. Bildirim metni yer değiştirince byte ofsetleri kendi yeni konumlarını gösterir.

Her lexical kullanım noktasında mevcut gölgelemeden sonraki çözüm kümesi kullanılır. Aynı kanonik anahtardaki iç bildirim dıştaki aynı anahtarı gölgeler. İki farklı anahtar, biri dış katmandan kalıyorsa, birlikte görünür olabilir ve denetlenir. Birbirini görmeyen kardeş kapsamlar karşılaştırılmaz. Çocuk adları aynı çözümlenebilir owner kapsamı içinde karşılaştırılır. Ayrı owner’ların aynı yerel adları çakışma üretmez. İthal ad yalnız fiilen görünür takma adıyla ve nitelikli kullanılabilen scope’taki son anahtarıyla karşılaştırılır. .nt alias anahtarları çekirdek terminal, rol spellings, çıplak ad ve başka alias ile çakışamaz. Alias yeni bir rol ailesi veya ayrıcalık tanımlayamaz. Geçersiz alias E_ALIAS, ayrı gerçek nesne adı çakışması E_OPERATOR_CONFLICT.

İzinler denetimden sonra uygulanır. Oluşturma, ithal etme veya alias yüzeyi bir scope’a açacaksa kapsam doğrulanmadan kullanılmaz. Önceden bilinen Bind slot adları aynı kontrol kümesine dahildir. SELF hedefi bu slot envanterine dahil değildir. Var olan slotun kimliğini değiştirmek isim tablosunu genişletmez ve önceden geçersiz adları geçerli yapmaz. Dinamik host kaynağı ancak sabit kanonik isim/rol/manifest yüzeyiyle Compiler’a verilir. Linker doğrulanmış import kimliğini ve imzayı değiştiremez. Fiziksel v1.1 paket okuyucusuna kaynak düzeyi çakışmayı yeniden çözme görevi verilmez.

Tek ad eşleşmesi bulunmayabilir. Rol olarak bölünen bir yazım birden fazla farklı taban bulabilir. Örneğin yalnız `Ekranın` ve `inEkran` görünür olduğunda `inEkranın`, sırasıyla prefix `in` ve postfix `ın` ile iki Read adayı çıkarır. Kullanımın kendisi ortak bir bildirilen ad olmadığı için bu, bildirim çakışması yerine E_AMBIG işidir. Operatör olasılığı bulunan fakat görünür bir tabanla eşleşmeyen sıradan ad için araç isteğe bağlı uyarı verebilir. Uyarı derlemeyi reddetmez.

### 6.2 Tanı ve öncelik

| Aşama | Zorunlu sıra ve örnekler |
| --- | --- |
| Gerçek kaynak | E_UTF8 ilk bozuk byte aralığı. Geçerli UTF-8 içinde E_TAG ve E_LITERAL ilk lexical kusur. |
| Sözdizimi | E_PARSE tam girişteki ilk kesin sözdizimi kusuru. Satır, delimiter, operand ve callable boundary vektörleri izlenir. |
| Bildirim | Aynı kapsam/anahtar E_DUPLICATE, geçersiz proje alias E_ALIAS, farklı ad/rol yüzeyi E_OPERATOR_CONFLICT. Bu sıra aynı bildirim konumundaki eşit ilgiyi çözer. |
| Statik çözüm | İsim ve context, arity, tip ve statik değer kısıtları. E_NOT_FOUND, E_CONTEXT, E_NOT_CALLABLE, E_ARITY, E_TYPE, E_INDEX, E_RANGE, E_EMPTY, E_DIV_ZERO, E_NULL ilgili gate’ten. Birden fazla farklı yapısal/imzalı aday kaldığında E_AMBIG ilk ayrışan özgün aralıkta. |
| Yetki | E_PERMISSION tek seçili yapının eksik rol/route aralığında. Dinamik tekrar fiziksel gate’te. |
| Paket ve yürütme | E_FORMAT, E_VERIFY, E_LINK ve yürütme hızına bakılmaksızın fiziksel ABI’nin E_NULL, E_INDEX, E_PERMISSION, E_RESOURCE, E_STOP ve diğer tanıları. |

Hiçbir aday tamamlanmazsa ulaşılan en ileri gate’in tanısı, onun içinde en erken özgün span seçilir. Aynı konum ve gate’te sabit katalog/kod ve kanonik ad sırası kullanılır. Bağımsız bildirim kusurları için tanı listesi (dosya kimliği, başlangıç byte, gate içi sıra, canonical key) ile sıralanır. Aday veya kaynak bütçesi aşımı E_RESOURCE. Bütçe tükenişi E_PARSE, E_AMBIG veya başarılı tercih gibi raporlanmaz. Aralık yarı açık `(sourceId, byteStart, byteEnd, lineStart, scalarColumnStart, lineEnd, scalarColumnEnd)`. UTF-8 kusur baytları scalar sütun tüketmez. Statik/Runtime operator hatası gerçek operator span’ında, indis hatası kusurlu koordinatta, izin hatası role ait span’da. Kaynak aralığı olmayan paket tanısında primarySpan null ve package locator zorunludur. Locator packageRef ve üretim aşamasını, biliniyorsa bölüm/PC/byte ofseti veya provider referansını taşır. Kaynak tanısı source locator ile gerçek sourceId ve primarySpan taşır. Bir Null span yerine kurgusal dosya/kolon üretilemez. Kaynak tanıları, kaynak kimliği ve özgün byte başlangıcıyla, sonra gate ve kanonik tanı anahtarıyla sıralanır. Kaynaksız kayıtlar kendi packageRef, üretici aşama, bölüm, PC ve tanı anahtarıyla sıralanır. Lifecycle bir test zarfıdır. Runtime veya Native hangi aşamada tanıyı ürettiyse diagnostic.stage onu belirtir. Binder zarfındaki statik izin reddi permission üreticisine aittir. Runtime içinde üretilen E_PERMISSION runtime aşamasında kalır.

9223372036854775808 yalnız doğrudan unary minus ve çıplak INT ile signed minimuma dönüşür. Postfix önceliği korunur. Sabit sınır, sıfıra bölme, overflow ve NULL ispatlanabilirse önden reddedilir. Dinamik durumda tanı ve güvenli duruş ABI ile aynı olur. Native hata veya OOM’da yayımlanmamış VM journal bırakılır. Dış I/O atomik geri alınmış sayılmaz. Tut ve shell çıkış kodu ayrıdır.

Başarı iddia eden ROW fixture’ı `requested & path & entity & host & inherited & tuple` ile istenen role ulaşır. Access ve her Enter adımı ayrı gate. Silme için requiredMask 776 (Configure 8, Destroy 256, Row 512), çağrılabilir kimliğin Call 64 grant’ı ayrıca ispatlanır. Tuple policy eksik Configure veremez. Bu oracle sayıları fiziksel ABI 1.1 R2 ile aynı sözleşmedir. ROLE veya scope yazım biçimi yeni grant oluşturmaz.

### 6.3 Proje modu ve geçiş

Foundation .no/Project.xml tarihsel biçimdir. Açıkça seçilen .nt ve proje manifesti modu sürümlü, whitelist tabanlı alias kayıtları kullanabilir. `artı` gibi alias yalnız yapılandırıldığı çekirdek terminali ve o terminalin konum/önceliğini taşır. Sahte `ile` pipeline aliası E_ALIAS. `>>`, `<<` tek argümanlı pipeline yönleridir. Import, native discovery ve dil modu ortamdan veya kaynak yazımından sessizce çıkarılmaz. Kaynak dönüştürücü önce v0.5.1 token/span kanıtını kullanarak yalnız rol ayıracını dönüştürür ve v6.0 çakışmasını denetler. Tek tırnaklı Karakter, metin içi apostrof ve yorum baytlarına dokunmaz. Çakışmalı ad veya gerçekten belirsiz aday otomatik yeniden adlandırılmaz. v0.5.1 çıktıları kendi sürüm kayıtlarıyla yeniden üretilebilir.

## 7. Çalıştırma mimarisi ve NOS-ARCH-001

### 7.1 Nopen Runtime ve modüller

Nopen paketi için doğrulanmış giriş daima Nopen Runtime başlatıcısı veya aynı denetimleri sağlayan gömülü Runtime API’sidir. Runtime; sürüm, paket, bağımlılık, doğrulama, yetkilendirme, yürütme, nesne/bellek yaşam döngüsü ve denetimli kapanışı yönetir. Dosya adı, imza veya işletim sistemi association tek başına güvenlik denetimi değildir. Kullanıcı çift tıklamada ayrı Runtime penceresi açmaz. Uygulama başına izole yürütme, process-local sıcak yol ve mümkünse ortak salt okunur kod paylaşımı esastır. Tek global yürütme süreci, global kilit veya her çağrıda senkron merkezi IPC zorunluluğu yoktur. Runtime, NopenOS dışında da tanımlı host adaptörleri ile çalışabilmelidir.

Önce taşınabilir `.app` ve C Runtime bytecode VM. `.nbl` modülleri sürüm ve yapısal imza uyumlu bağımlılıklardır. Modüller yalnız açık tanımlı provider/bağımlılık ilkesinden çözülür. Dosya, ağ, matematik, UI, ses, AI, veritabanı ve kripto modülleri ihtiyaçla yüklenir, ayrı sürümlenir. Konsol uygulaması Engine veya GPU backend yüklemeden derlenip koşabilmelidir. Çekirdek modüller de etkisi ve kaynak ömrü bildirilmiş arayüz kullanır.

Gelecekte `.hardapp` yerel CPU makine kodu taşıyabilir. Nopen Runtime girişte paketi doğrular, bağlar, çalıştırma kapsamını ve ömrü kurar. Onaylı payload doğrudan CPU’da yürütülür. Her makine kodu komutu VM dispatch döngüsüne sokulmaz. Makine kodunun dil yetkilerini atlayamaması host süreç izolasyonu, uygulanabilir capability politikası ve kısıtlı backend ile kanıtlanmadan bu profil etkinleştirilmez. ABI, imzalı paket biçimi, native izolasyon ve shared resource layout ayrı onay konusudur. Bu aday o formatın baytlarını veya sandbox teknolojisini tanımlamaz.

### 7.2 Nopen Engine ve Vulkan sınırı

Vulkan yalnız Nopen Engine backend’idir. Dil grameri, çekirdek değerleri ve Nopen Runtime loader GPU tipi veya Vulkan bağımlılığı almaz. Engine, Runtime’ı gömebilir ve tanımlı typed/batched sürümlü yerel köprü ile hizmet sunabilir. İsteğe bağlı Vulkan Binding ve kontrollü C API gelişmiş kullanıcı ve eklenti yüzeyidir. Köprüde handle ömrü, ownership, doğrulanmış miktar/şekil, GPU senkronizasyonu, hata, kaynak ve memory limitleri ayrı tasarım kapılarıdır. Sürücü erişimi host yetkilerine bağlıdır. Grafik, fizik, animasyon, ses, AI, varlık aktarımı ve çizim gönderimi toplu işlenir. Nesne başına sınır geçişi veya Magma’ya senkron IPC zorunluluğu yoktur. Engine/Runtime sürümleri, uyumluluk kontrolü ve köprüden geçecek veri sözleşmesi ayrı yayımlanır.

### 7.3 NopenOS katmanları

- **Çekirdek.** NOS-ARCH-001 R1’de Linux-Zen varsayılan. Doğrulanmış Linux LTS, standart Linux veya özel Linux alternatifleri olabilir. Magma kararlı Linux kullanıcı alanı ABI’lerini kullanır. Sürücü/donanım testi ayrı. Son çalışan çekirdek ve bağımsız boot/recovery korunur. Kernel ayrıcalığı kullanıcı yönetici yetkisinden ayrıdır.
- **Magma Core.** Yetkisi görevle sınırlı sistem hizmetleri, politika, güncelleme, çekirdek, sistem kayıtları, sistem kütüphaneleri ve yükseltme istekleri. Kullanıcı ve sistem kayıtları ayrı. Merkezi yönetim sıcak yolda merkezi veritabanı gerektirmez. Core her süreçte root ayrıcalığı vermez. Kullanıcı kütüphanesi normal kullanıcıyla, sistem kaydı/kütüphanesi ve çekirdek değişimi yetkili, denetlenebilir işlemle kurulur.
- **Magma Environments.** Varsayılan normal kullanıcı ve uygun süreç izolasyonu. Nopen Runtime/Engine, Python, .NET, Windows uyumluluğu, Native Linux ve diğer ortamlar ayrı yürütme yolunu korur. Nopen uygulamalarında Runtime zorunludur. Diğer ortamlar Nopen VM’ye çevrilmez. Uyumluluk garanti kapsamı ayrıca doğrulanır.
- **Kabuk.** Normal çalışma alanı. Nopen Apps/Desktop ve Nopen Security kullanıcı arayüzü. Politika hizmeti Core’da, süreç/bellek/erişim izolasyonu çekirdektedir. UI kapansa da güvenlik ve denetim sürer. Ayrıcalıklı hizmet arayüzleri dar ve doğrulanmış olmalıdır.

NopenOS kayıtları ve sistem kütüphaneleri Runtime merkezli Nopen ekosistemini destekler. Boot, çekirdek ve kurtarma Runtime veya Kabuk arızasına bağımlı değildir. Uygulama/Runtime arızası diğer süreçlere ve recovery’ye yayılmaz. Core IPC, depolama, dağıtım/init/libc/paket, kernel ve GPU uyumluluğu, .hardapp izolasyon teknolojisi ve Kabuk tasarımı NOS-ARCH-001’deki ayrı karar ve kabul kapılarındadır. [Kesin NOS-ARCH-001 R1](https://github.com/nopenstudio/nopenos/blob/6f1a16f069d9e7620ed3a320c33fb7508004812f/docs/architecture/NOS-ARCH-001.md)

## 8. Fiziksel profil ve değişiklik sınırı

İlk bytecode hedefi [ABI 1.1 R2](../NS-004-ABI-v1.1.md). Dil sürümü paketin major/minor alanı değildir. Dört yazım aynı AST/IR, işlem rolü, sıra ve sonuç sözleşmesine indiğinde fiziksel opcode veya role genişletmesi gerekmez. Açık ad/bağlam çakışması source/compiler gate’idir. Uygulama öncesi [geçiş ve fiziksel etki incelemesi](MIGRATION.md) ile kabul kapısı doğrulanır. ABI 1.1 R2 Runtime kaynağı, başvuru fixture’ı veya relabeled binary yazmaz.

Source/MAP gerçek span konumunu taşır ve bu nedenle eşdeğer yazımlar byte-for-byte aynı paketi zorunlu kılmaz. E_OPERATOR_CONFLICT, aşama ve related spans Compiler/tooling tanısıdır. Native status enum’una eklenmez. Üretim IR/bytecode karşılaştırması kaynak haritalarını hesaba katar. Kaynak dil modu build manifest ve cache anahtarının parçasıdır. Kabulde bir bağımlılık için aynı canonical import adı, yapısal imza, tasdik edilmiş provider ve grant sözleşmesi aranır. Dil sürümü ötesinde otomatik uyumluluk garantisi verilmez. Yeni trust metadata veya native enforcement mekanizması zorunlu hale gelirse ayrı versiyonlu ABI sözleşmesi ve uyumluluk/negatif kanıtı gerekir.

## 9. Performans ve yapay zekâ destekli araç sözleşmesi

Runtime kritik önceliktir. Semantik eşdeğerlik ve tanı kanıtlandığında Compiler’ın makul ek çalışması kabul edilebilir. Statik bağlama, sabit katlama, ölü kod eleme, inlining, specialization, ispatlı kontrol eleme ve gelecekte AOT ölçüm ve güvenlik eşikleriyle değerlendirilir. Runtime tekrar tekrar ad/ek çözümlemez. Doğrulanmış sayısal kimlikler, process-local izinli veri ve modül cache’i kullanır. Mevcut exact path, live callable, borrow, koordinat, hata sırası ve neredeyse eşzamanlı host etkilerinin kontrolleri ispat olmadan elenmez. Tahsis, kopya, GC tail latency ve native köprü maliyeti birlikte ölçülür.

Compiler collision index kanonik ad anahtarı, scope ve operatör kataloğunu kullanır. Yeni görünen scope anahtarları için birleştirme ve olası taban sorgusu indekslidir. Her bildirimde tüm isim tablosunun çift yönlü taranması veya sınırsız backtracking uygun değildir. Work/storage bütçesi açık tanımlı ve gözlemlenebilir olur. Eski 64/32/256 Parser sınırları v0.5.1 kanıtıdır. v6.0 optimum veya yetkili performans hedefi olarak ilan edilmez.

NS-PERF-001 ölçümleri [mevcut iş yükü kaydı](../../Tests/Golden/performance.json) ve yönetim #28 kapsamını taşır. Release, commit, toolchain, host, CPU/RAM, driver, cold/warm, ısınma/tekrar, seed, giriş, ham veriler, doğruluk digest’i ve profiler kanıtı kaydedilir. Runtime için yükleme/doğrulama, opcode throughput, list/handle/permission/çağrı, allocation, RSS, GC pause p50/p95/p99/max, native köprü ve uzun çalışma sonuçları ayrı. Compiler için byte/token throughput, stage süresi/tahsis/RSS, scope/collision ölçeklenmesi, kötü durum ek/alias yükü ve cold/warm build ayrı. Engine için sahne karmaşıklığı, çözünürlük/kalite, GPU driver, CPU/GPU kare zamanı, FPS/1% low, VRAM/RAM, draw calls, shader/asset yükü, pipeline stall ve uzun çalışma. Sürüm ve algoritma sabitli Lua, Python ve gerçekten eşdeğer tarihsel Nopen karşılaştırmaları yalnız mevcutsa kullanılır. Sıcak yol ve compiler latency raporları ayrı tutulur. Ölçülmüş hedef ve üstünlük iddiası yoktur.

Araçlar [gramer](grammar.ebnf), [operatör kataloğu](operators.json) ve [araç sözleşmesi](tooling.json) için sürüm/hash pinler. Kanonik formatter ad rolleri için yatay ayrık postfixi seçer, örneğin `Ekran ın.`, `Panel_6_ yı sil.`, `1. Parametre yi`. Ad dışı postfix rolünde bitişik biçim korunur. Yalnız çözümlenmiş, açık biçim yeniden parse ve bind edildiğinde aynı canonical AST/kimlik/rota ile doğrulanırsa otomatik rewrite güvenlidir. Belirsiz ifade, literal içeriği veya context eksiği için düzeltme zorlanmaz. CLI compile/validate ve Golden sonuçları deterministik, yapılandırılmış ve headless olmalıdır. Diagnostics, symbol/signature/grant ve related spans araçların doğrulama girdisidir, yetki verme mekanizması değildir.

AI kodlama değerlendirmesi sürüm sabitli aynı model/ayar, görev, toolchain ve doküman erişimi ile Python/Lua/C# karşılaştırması yapar. Hold-out ve referans örnekleri ayrı. İlk derleme, semantik test pass oranı, onarım turu, token, gecikme ve maliyet ayrı, model aşinalığı ve Runtime performansı ayrı raporlanır. Runtime yürütmesi, program doğruluğu ve yetkiler LLM kararına veya ağ servisine bağlı değildir. Eğitim ya da ücretli benchmark yetkisi yoktur. [NS-PERF-001](https://github.com/nopenstudio/NopenScript/issues/28) · [v6.0 yönetim kararı](https://github.com/nopenstudio/NopenScript/issues/31#issuecomment-7443285980)

## 10. Bağımsız kabul ve açık kararlar

Bu adayın kapsamı kaynak/semantik, portability ve uygulama kabul kontratıdır. [Vektörler](../../Tests/Golden/v6.0/candidates.json) çalışma zamanı testi kaydı değildir. Yönetim, normatif incelemede ayırma boşluğu, ad dışındaki rollerin mevcut postfix kapsamı, diagnostiğin birincil/ilişkili span seçimi ve ABI 1.1 hedefindeki paket provenance kapısını onaylar. Bunlar v6.0 uygulaması için gerekli ayrıntılardır. Mevcut onay, yeni literal operator ailesi, operatör önceliği, kullanıcı-sistem registry önceliği, native izolasyon uygulaması ya da iptal edilemeyen host etkileri için yeni semantik yetki vermez. Non-name prefix, AOT/package ABI, daha geniş name/path görünürlüğü veya platform enforcement gerekiyorsa ROOT kararına ayrı geçirilir.

[v0.5.1 sabit kaynak](../NS-003-SOZ-DIZIMI-v0.5.1.md) · [Sürüm emri](https://github.com/nopenstudio/NopenScript/issues/31#issuecomment-7443486098) · [NOS onayı](https://github.com/nopenstudio/NopenScript/issues/31#issuecomment-7443459361)
