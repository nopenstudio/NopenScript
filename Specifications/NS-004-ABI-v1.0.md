---
title: "Nopen Script | NS-004 Fiziksel ABI"
version: "1.0"
date: "2026-12-05"
status: "REVIEW_READY"
---

# Nopen Script | NS-004 ABI 1.0

v0.5.1 dilinin C# Compiler, C Runtime ve native modül arasındaki fiziksel sözleşmesi. Compiler kaynak çözer, Runtime doğrulanmış işlemleri yürütür. .hardapp kapsam dışıdır. ABI sürümü ürün sürümü veya uygulanmış Runtime iddiası taşımaz.

## 1. Değer ve kimlik

Başlangıç profili x64 Windows/Linux, CHAR_BIT=8, int64 iki tümleyen, IEEE binary64, little-endian. Wire her hostta little-endian ve padding taşımayan alan dizisidir. Native aynı süreçte platform C çağrı sözleşmesini kullanır. C# ve C wire alanlarını tek tek işler, host struct veya pointer dump kullanılmaz.

Value 16 bayt, 8 hizalı. Ofset 0 tag u8, 1 flags u8, 2 reserved u16, 4 aux u32, 8 bits u64. Aksi belirtilmedikçe flags/aux/reserved sıfır.

| Tag | Değer | bits |
| ---: | --- | --- |
| 0 | NULL slot | 0; kaynak literal değil |
| 1 | Tam Sayı | signed64 bit dizisi |
| 2 | Ondalıklı Sayı | sonlu binary64 |
| 3 | Byte | düşük 8 bit, üstü sıfır |
| 4 | Karakter | scalar u32, üstü sıfır |
| 5 | Yazı | Text handle |
| 6 | Komut | closure handle |
| 7 | Liste | vector handle, 0 boş |
| 8 | Result | vector handle, 0 boş; flags=1 ise tek öğe, aux öğe tag'i, bits öğe bitleri |
| 9 | NESNE erişimi | Ref handle |
| 10 | Dahili bağlama/indis hedefi | Lvalue handle |
| 11 | Dahili çağrı operandı | Arg handle |

Macro Name derleme tablosunda, runtime Value tag'i yok. Ref, Result, Lvalue ve Arg dahili taşıyıcı. Singleton Result başka Result taşıyamaz; Result liste öğesine dönüştürülürken singleton açılır, boş ve çok öğeli tek iç Liste olur. Açık Liste her durumda bir öğe. NULL slotları yapısal olarak taşınır.

Handle düşük u32 slot, yüksek u32 generation. Slot 0 ve generation 0 ayrılmıştır. Boş değer için handle 0 yalnız Liste/Result. Tablo hücresi 16 bayt: gövde pointer u64, generation u32, tür u8, mark u8, flags u16. Yeniden kullanım generation artırır, taşacak slot emekli edilir. Her çözüm slot, generation, tür ve canlılık denetler. Ömür boyunca entity handle NESNE kimliği; Ref ayrı taşıyıcıdır. Eski generation E_NULL.

| Heap nesnesi, 8 hizalı | Fiziksel düzen |
| --- | --- |
| Text | u64 byteCount, u64 sıfır, UTF-8[byteCount], 8'e yuvarla. Gömülü NUL veri. |
| Vector | u32 length, u32 sıfır, u64 sıfır, Value[length]. |
| Entity 48 B | u32 nominal type, u32 ceiling, Value payload, u64 childrenMap, u64 closure, u64 sıfır. |
| Ref 40 B | u64 entity, u64 route, u64 borrowFrameId (0 kalıcı), u32 ceiling, u32 policyId, u64 sıfır. |
| Path 32 B | u64 parent route, u64 root anchor, u32 symbol, u32 approvedMask, u64 sıfır. |
| Closure 24 B | u32 module, u32 function, u64 lexicalEnv, u64 owner Ref (0 yok). |
| Arg 24 B | Value operand, u32 requestedMask, u32 sıfır. |
| Lvalue | u64 owner/ref veya frame, u64 route, u32 index veya symbol, u16 kind (0 local, 1 child, 2 row), u16 coordinateCount, u64 coordinates[coordinateCount]. |
| Tut event 40 B | u64 invocation, u64 iteration, u64 seq, Value contribution. |

Immutable vektör payload'u Read snapshot, sonradan mutasyon yeni vektör oluşturur. Snapshot, listede taşıdığı Ref kimliklerini ve mevcut sınırlarını korur. Borrowed kimliği kalıcı alana saklama taraması Liste/Komut içine de bakar. Borrowed parametrenin Read snapshot'unu Bind ile tutmak veri değeri üretir. Vektör şekli korunur, seçilen NULL veya ölü kimlik kullanımı E_NULL.

## 2. Yetki ve yaşam

| Bit | Rol | Ayrı denetim |
| ---: | --- | --- |
| 0 | Access | canlı kimliğe erişim |
| 1 | Read | anlık veri |
| 2 | Transfer | aktarım/append |
| 3 | Configure | okuma ve değiştirme |
| 4 | Enter | tam kapsam adımı |
| 5 | Inner | owner iç çağrısı |
| 6 | Call | seçilmiş callable |
| 7 | Bind | slot bağlama |
| 8 | Destroy | Configure'a ek yıkım yetkisi |
| 9 | Row | Configure'a ek tam koordinat grant'ı |

Bit 10–31 sıfır. Runtime etkili grant = host policy ve tam route grant ve Ref ceiling ve entity ceiling ve geçerli borrow. İstek/manifest metadata hak üretmez. Kendi lexical nesnesini oluştururken Runtime yeni owner route için açık bit kaydı açar. Başka nesne/alias/dış yola yayılmaz. Child ve row policy ayrı kayıt. Her -daki adımı gerçek route üzerinden Enter, çıplak çocuk Access; başka canonical parent'a dönüp yetki kazanma yok. Alias Bind, kaynak etkin ceiling ve hedef grant ve varlık ceiling kesişimini kaydeder. Rebind yalnız hedef slotu değiştirir. Eski Ref'ler önceki kimliği korur, ek yetki almaz. Row locator bir tabanlı tuple'dır; yazmadan önce grant, kimlik ve bounds tekrar denetlenir. Slot silme uzunluğu korur ve NULL yazar. Seçilen değer entity ise yetkili Destroy ayrıca bütün alias'ları geçersiz kılar.

~~~
owner route ─ Ref ─┐
alias route ─ Ref ─┴─ (7,3) Entity ─ yeni payload
snapshot ─────────────── eski immutable vector
Destroy (7,3) ⇒ generation 4; iki eski yol da E_NULL.
~~~

Runtime tek thread, instance başına non-moving tracing mark/sweep. Kökler VM operand/local, aktif frame, lexical env, module globals/constants, Tut kanalları, host sonuç ve native geçici tokenları. Kenarlar immutable vektör, entity/Ref/closure/env ve event gövdelerindeki handle'lardır. C temporaries allocation öncesi shadow root. Allocation ve komut sınırı safepoint, explicit mark worklist, C recursion yok. Stack pop son tutucuyu bırakır; fiziksel toplama sonra. Çevrim toplanabilir. OOM'da tam GC ve bir retry; sürerse E_RESOURCE, yayınlanmamış yeni değişiklik bırakılır. Başarıda root Result host release/instance shutdown'a kadar kök. Hata/host stop, borrowed ve native tokenları iptal eder, frame'leri içten dışa bırakır; tamamlanmamış root Result teslim edilmez. Stop cooperative, callback sınırında kontrol. Native dış yan etki rollback edilmiş sayılmaz.

## 3. Frame, Tut ve değer işlemleri

Frame 96 B/align 8. Altı u64 frameId, dynamicParent (0 kök), invocation, iteration, lexicalEnv, receiver Ref. Ardından sekiz u32 module, function, pc, returnPc, stackBase, localCount, outgoingLen, incomingLen. Son iki u64 outgoing/incoming ref arrays. Parametre/local Value dizileri heap ve Repeat flag sidecar. Frame/iteration/invocation/event seq non-reuse u64, taşma E_RESOURCE. Scope closure lexical env, Tut parent dinamik caller. NESNE initializer aynı frame'de lexical alt scope. Çalışan blok ve fiil yeni frame'dir. Repeat aynı frame/locals ve katkıları korur, iterasyonu artırır, evaluation stack'i başlangıç noktasına getirir.

~~~
Runtime ◄─ root'un kendi emit'leri
    ▲
  root ◄── A'nın emit'i: A.outgoing ve root.incoming aynı tek event
    ▲
    A  ◄── B'nin emit'i: B.outgoing ve A.incoming aynı tek event
~~~

Bir Tut tek event ve iki 8 B event handle. Report, outgoing event payload'larından Result oluşturur. Incoming veya Result okuması emit yapmaz. Katkı açık/çoklu Listeyi tek öğe taşır, singleton Result açılır, boş Result boş Liste öğesi. Tut ile kimlik taşınırsa mevcut salt erişim/okuma sınırı dışında hak ve borrowed escape yok. Commit öncesi iki tarafın kapasitesi ayrılır; OOM'da olay hiç yayınlanmaz. Root sonuç kanalının OS çıkış koduyla ilişkisi yoktur.

Çağrı sırası callable hedef, varsa destination, soldan sağa explicit args. Destination ayrı slot; child owner Inner/child Call/destination Transfer ayrı gate. Tip/tag, explicit arity, shape, gerçek effective mask ve manifest effect aynı kapıda; kaynak Type gate C# ve dinamik C doğrulaması. Arg type mismatch E_TYPE, arity E_ARITY, eksik hak E_PERMISSION. Native receiver pointer verilmez. ile gruplu tek Liste veya statik üst düzey slotlar compiler tarafından hazırlanır. Runtime hesaplanmış Liste/Result için spread yapmaz. Parametre Read/Configure snapshot kendi tag'iyle, borrow ise çerçeveyle sınırlı.

Tam sayı işlemi signed overflow öncesi checked, MIN/-1 E_RANGE; sıfır ve ±0 bölümü E_DIV_ZERO. Tam bölme sıfıra doğru. Binary64 finite, nearest-even, contraction/fast-math kapalı. Byte sayısal operatörde terfi eder, imza/eşitlikte etiket korunur. + boş E_EMPTY, çok öğeli concat, singleton sayı veya iki Yazı. = sıra ve tag ile recursive şekil, Komut kıyası E_TYPE; NULL yapısal yer tutucular kıyaslanır, seçilmiş NULL tüketimi E_NULL. değil/ise yalnız Tam Sayı singleton 0/1. İndis soldan sağa, her boyut 1..length; tür E_TYPE, bounds E_INDEX, seçilmiş NULL E_NULL.

## 4. .app ve .nbl wire biçimi

Tüm scalar alanları little-endian. u32 index sıfır tabanlı, özel NONE=FFFFFFFF. Referanslar section index, pointer veya instance handle içermez. Kayıtların alan sırası tablodaki sıradır, padding yok. Başlık 48 B.

| Ofset | Tip | Alan ve doğrulama |
| ---: | --- | --- |
| 0 | byte[4] | APP: 4E 41 50 50 (NAPP), NBL: 4E 4E 42 4C (NNBL) |
| 4 | u16,u16 | major 1, minor 0; bu okuyucu diğer sürümleri reddeder |
| 8 | u32,u32 | headerSize=48, sectionCount=13 |
| 16 | u64 | fileSize, gerçek dosya boyutu ile eş |
| 24 | u32,u32 | entry function (APP), NONE (NBL); moduleName STR |
| 32 | u64 | sectionDirectoryOffset=48 |
| 40 | u32,u32 | flags=0, reserved=0 |

Directory 13 adet 32 B ve ID sırası 1..13. Her kayıt u16 ID, u16 flags=0, u32 count, u64 absoluteOffset, u64 byteLength, u32 stride, u32 reserved=0. İlk içerik 464'te. Her içerik önceki bitişin 8'e yuvarlandığı yerde, pad byte=0. Boş section count/length=0, aynı sonraki offset'i paylaşabilir. 13. kaydın offset+length değeri EOF; sona gelen boş kayıtlar için yalnız canonical hizalama paddingi var. Sabit section count×stride=byteLength. Değişken stride=0, kayıtların toplamı length. Okuyucu u64 checked addition/multiplication ve subtraction bounds kullanır, sonra size_t'ye çevirir. Dosya ≤256 MiB, section count ≤16.777.216 kayıt, her UTF-8 string ≤16 MiB. Exec varsayılan üst sınırlar 1 GiB managed heap (VM bütçesi), 4096 dinamik frame, 1.048.576 toplam operand, 65.535 explicit args/locals bir function. Bütçe önceden host tarafından kısılabilir; dosya yükseltemez. Limitler uygulama profili, dil türünün sayısal sınırı değildir.

| ID / section / stride | Kayıtlar ve alanlar |
| --- | --- |
| 1 STR / 0 | u32 byteCount ardından tam byteCount UTF-8 bayt; offsetler kayıt içi sıralı taramayla çıkarılır. Benzersiz, bytewise unsigned lexicographic sıra. UTF-8 katı. Yazı amaçlı string NUL olabilir; identifier/module/export/path için NUL yasak, kanonik adlar normative lexer kimliğine uyar. |
| 2 TYPE / 16 | u32 kind, u32 name, u32 ownerModuleName, u32 reserved=0. kind 1..8 built-in Value tag'leri, 9 nominal entity; 6 callable type; 7 List ve 8 Result ayrıdır. Yerleşik kayıtta name/owner=NONE. Nominalde iki STR zorunlu, tam çiftle cross-module kimlik. kind=0 kullanılmaz, NULL slot herhangi bir element olabilir. Kanonik unique tuple. |
| 3 CONST / 0 | u8 tag, u8 flags=0, u16 reserved=0, u32 bodyLength, body. NULL 0 B; INT/DEC 8 B; BYTE 1 B; CHAR 4 B; TEXT u32 STR; LIST u32 n + n u32 CONST ID, her referans daha küçük index. Tag 6,8–11 ve diğer tag'ler yasak. Sonlu/Unicode/range denetlenir. |
| 4 PARAM / 16 | u32 type, u32 requiredRoles, u32 mode, u32 reserved=0. mode 0 VALUE, 1 REF. VALUE taşıyıcı sayısal veya List/Result, REF nominal veya Komut type. VALUE roller operand üzerinde, kimlik yetkisi üretmez. |
| 5 SIG / 24 | u32 firstParam, u32 explicitCount, u32 destinationParam veya NONE, u32 receiverParam veya NONE, u32 resultType (kind 8), u32 effectFlags (0 sürüm 1). firstParam explicit diziyi gösterir, boşta 0. Destination firstParam aralığına dahil değil ve REF/Transfer zorunlu. Receiver ayrı REF slotu. |
| 6 FUNC / 40 | u32 name STR, u32 sig, u32 codeStart, u32 codeCount, u32 localCount, u32 maxStack, u32 flags, u32 lexicalParentFunc veya NONE, u32 captureSitePc veya NONE, u32 reserved=0. Flags 1 root, 2 block, 0 callable. Tek flag veya 0. Root/block signature explicit=0 ve destination/receiver NONE. Capture parent ve site birlikte vardır veya birlikte NONE. Root ikisi NONE. |
| 7 CODE / 16 | §5 instruction dizisi. FUNC aralıkları sıralı, örtüşmez, CODE tamamını kaplar. |
| 8 SOURCE / 8 | u32 displayName STR, u32 originalByteLength. Kaynak metin bulunmaz. Boş kaynak length=0. |
| 9 MAP / 32 | u32 pc, u32 source, u32 byteStart, u32 byteEnd, u32 lineStart, u32 columnStart, u32 lineEnd, u32 columnEnd. PC başına bir kayıt, PC artan, byteStart≤byteEnd≤originalByteLength ve satır/sütun ≥1, end line/col sıralı. Compiler özgün scalar bilgisini üretir; okuyucu kaynak yokken Unicode koordinatı yeniden üretmez. |
| 10 IMPORT / 24 | u32 providerKind (1 nbl, 2 native), u32 providerName STR, u32 symbol STR, u32 SIG, u32 reserved0, u32 reserved1. Host policy ile yalnız explicit configured provider; dosyadan kendiliğinden dosya yolu açılmaz. |
| 11 EXPORT / 8 | u32 symbol STR, u32 FUNC. Yalnız .nbl, root/block dışı bare function. |
| 12 GLOBAL / 12 | u32 name STR, u32 type, u32 initialConst veya NONE. NONE boş Liste payload'lu yeni local-owner nesne. Type nominal ise initialConst payload, aksi halde payload type uyumu. |
| 13 POLICY_REQUEST / 16 | u32 hostRoot STR, u32 path STR (dot-separated canonical segment, boş root), u32 requestedMask, u32 nominalType. Yalnız izin isteği; host her tam path/kimlik/tuple için kendi grant'ini sağlar. |

.app tam bir root fonksiyon içerir ve tek entry index onu gösterir, export boş. .nbl root veya entry yok; en az bir export. Static import nbl providerName ve symbol tek export ile eşleşir. İmza cross-module indeks yerine yapısal type/nominal tuple, rol, slot mode, destination ve receiver ile eşleşir. Segment sırası arkadan gizli lookup yapmaz. İçe aktarma grafiği çevrimi ABI 1.0 loader'da E_LINK, (.nbl fonksiyon iç recursion ayrıdır). Aynı provider/symbol yeniden tanım E_LINK. Global'lardaki constant graph immutable. Çağrı öncesi tüm dependency graph doğrulanır ve linklenir. Modül alıcısı ve entry type host policy resolver ile kimliklendirir.

Kanonik writer STR'i sıralar, TYPE/IMPORT/EXPORT/GLOBAL/POLICY_REQUEST tekil anahtarları lexicographic tuple sırasına koyar, index cross-reference'ları yeniden yazar. TYPE (kind, ownerNameIndex, nameIndex), IMPORT (providerKind, providerName, symbol), EXPORT/GLOBAL symbol, POLICY_REQUEST (hostRoot,path) anahtar. FUNC root ilk, kalanlar kaynak deklarasyon sırası, bloklar lexical preorder. CODE function ve kaynak lowering sırasıyla. CONST eşdeğer ham kayıtları ilk kullanıma göre intern eder; çocuklar parent'tan önce. PARAM ve SIG ilk kullanan function, sonra canonical import sırasıyla oluşturulur. Aynı structural imza tek SIG, explicit PARAM kayıtları slot sırasında ardışık; receiver/destination ayrı kayıt (önce receiver, sonra destination). MAP her instruction için özgün başat span. Aynı typed lowering ve manifest aynı byte'ları üretir; bu sürüm farklı compiler optimizasyonlarının aynı bytecode üretmesini zorunlu kılmaz. Reserved olmayan bilinmeyen flag/tag/opcode/section veya sürüm E_FORMAT. ABI upgrade yeni explicit version tanımı ister.

## 5. Instruction ve doğrulayıcı

CODE kaydı 16 B: u8 op, u8 flags=0, u16 reserved=0, u32 X, u32 Y, u32 Z. Aşağıda kullanılmayan operand 0. Dizi PC module-absolute instruction index. Stack şeması soldan sağa alt→üst, ok sonucu. V Value (Ref içerebilir), L Lvalue, A Arg. Ref gerektiren V runtime tag 9 denetler. NONE kullanımı yalnız tabloda yazılan yerlerde.

| Hex | İşlem / operand | Stack ve etki |
| --- | --- | --- |
| 00 | NOP | aynı |
| 01 | CONST X=constant | –→V |
| 02 | DROP | V→–; kök bırakılır |
| 03 | DUP | V→V,V; aynı kimlik |
| 04 | LOCAL X=slot, Y=lexicalDepth | –→L; scope çevresindeki slot locator |
| 05 | GLOBAL X=index | –→L |
| 06 | SLOT_REF | L→V; mevcut bound entity + exact route, Access kapısı |
| 07 | NEW X=type, Y=function veya NONE | L→V; yeni lex owner entity bind ve closure bağla; NONE callable kapalı |
| 08 | BIND | L,V→–; Ref alias veya değer için yeni payload entity. Borrow escape denetimi |
| 09 | CHILD X=STR | V→L; parent Ref'te Enter, child route; yoksa E_NOT_FOUND |
| 0A | NEW_CHILD X=STR, Y=type, Z=function veya NONE | V→V; creator ve ayrı child grant ile çocuk yaratır; duplicate E_DUPLICATE |
| 0B | HOST_REF X=policyRequest | –→V; exact host policy Ref |
| 0C | READ X=rol 2 veya 8 | V→V; Ref snapshot (sırasıyla Read veya Configure mask bitleri) |
| 0D | SELF | –→V; guarded receiver borrow |
| 0E | PARAM X=slot | –→V; explicit, destination/receiver için ayrı opcode. REF borrowed, VALUE aynı snapshot |
| 0F | DESTINATION | –→V; ayrı Transfer borrow |
| 10 | LIST X=count | V×X→V; açık Liste ve operand tek-öğe kuralı, borrow validation storage anında |
| 11 | GROUP X=count | V×X→V; top-level ile öğeleri tek tek, Result |
| 12 | SELECT X=dims | base V, koordinat V×X→V; Ref base Read, her koordinat checked |
| 13 | ROW_TARGET X=dims | base Ref V, koordinat V×X→L; Read+row locator, tuple ve span doğrula |
| 14 | REPLACE | L,V→–; Row için exact Grant; slot değerini immutable kopyada değiştirir, Bind değildir |
| 15 | DESTROY | V→–; Ref Configure+Destroy, generation geçersiz |
| 16 | CLEAR_ROW | L→–; Row Configure+Row+Destroy, slot NULL ve NESNE ise geçersiz |
| 17 | MAKE_ARG X=requested mask | V→A; param rol isteği, grant üretmez |
| 18 | ENV_ENTER X=slotCount | aynı; yeni lexical env aynı yürütme frame'inde |
| 19 | ENV_EXIT | aynı; son lexical scope bırak |
| 1A | EXEC_BLOCK X=function | –→V; block frame, lexical ve dynamic parent current |
| 20–26 | ADD, SUB, MUL, DIV, NEG, EQ, NOT | iki V→Result; NEG/NOT bir V. Sıra tabloda |
| 30 | JUMP X=pc | aynı; aynı function hedefi |
| 31 | BR_FALSE X=pc | V→–; checked bool, false hedef, true pc+1 |
| 32 | REPEAT_MARK | aynı; frame repeat flag açık |
| 33 | EMIT | V→–; §3 tek Tut olayı |
| 34 | END | evaluation stack ve env derinliği sıfır; repeat varsa reset PC ve aynı locals, yoksa caller Result / host kök tamamlanır |
| 40 | CALL_STATIC X=function,Y=sig | [receiver A], [destination A], explicit A×arity→V. Bracket slotları yalnız signature tanımlıysa |
| 41 | CALL_IMPORT X=import,Y=sig | CALL_STATIC şeklinde; Y imza import ile aynı |
| 42 | CALL_REF X=sig | callable Ref V, [destination A], explicit A×arity→V. Receiver varsa closure sahibi; dinamik signature eşliği |
| 43 | CALL_INNER X=child STR,Y=sig | owner Ref V, [destination A], explicit A×arity→V. Owner Inner, child Call, receiver owner |

LexicalEnv gövdesi u64 parent handle, u32 slotCount, u32 flags=0, sonra 16 B bound Ref Value[slotCount] ve slotCount initialized bitmap biti (u8 low bit first); 8'e pad. Runtime route anahtarı (instance, env identity, local slot) veya (parent exact route, child symbol); child map aynı entity'de canonical symbol→binding Ref saklar, grant yolu üzerinden yeniden inşa edilir. Capture parent, kendi FUNC index'inden küçük. CaptureSitePc, parent içindeki closure NEW/NEW_CHILD veya block EXEC_BLOCK talimatı. Verifier parent CFG'yi önce çözer ve bu PC'nin pre-state lexical scope chain'ini captured descriptor yapar. Callee, önce kendi base env localCount slotunu ve sonra bu zinciri görür. Root/capture-free global Fiil parent NONE. Her capture-site opcode kendi FUNC ile PC bağının eşliğini doğrular. Bu düzen C stack adresi veya tahminli outer locals gerektirmez. ENV_EXIT base frame sınırından çıkamaz.

NEW_CHILD için ayrı creator slot grant'i zorunludur. Yalnız mevcut lexical creator'ın kendi entity path'i altında runtime tarafından üretilir; foreign/native/alias Ref ile yeni owner hakları üretilemez. Host veya external path için açık host policy gerekir ve role mask'ı daraltır.

READ X sayısal maske 2 (Read bit1) veya 8 (Configure bit3). SELECT/ROW_TARGET dims≥1. LOCAL index ve lexicalDepth, aktif scope descriptor'ları içinde. Child located missing adı slot yaratmaz; NEW_CHILD tek yaratma yolu. NEW local veya global boş slotu bir kez başlatır; yeniden atama BIND. VM initialized state'i ayrı izler, aynı NEW tekrar denemesi E_DUPLICATE. Repeat edilen scope'ta compiler NEW/NEW_CHILD declaration prologue'larını atlamak için initialized predicate kullanır: ek opcode 1B IS_INIT, L→V, initialized ise INT 1, değilse INT 0. CHILD mevcut olmayı gerektirdiği için aynı kontrol child varlığında 1C HAS_CHILD X=STR, owner Ref V→V; parent Enter ve tam çocuk Access yolu denetlenir. Scope init korunduğu sürece repeat aynı bağın ve locals'ın üzerindedir. REPLACE row dışı hedef türünde E_TYPE. REF receiver borrow yoksa SELF E_CONTEXT, destination yoksa DESTINATION E_CONTEXT. ReadSnapshot primitive V için yalnız source-level veri tüketimine compiler yerleştirir.

Verifier 1 dosya/header/section/typed record doğrular; 2 import structural link ve host capability bağlar; 3 her instruction için operand aralıkları, reserved, flags, function kind, lexical env ve SRC/MAP doğrular; 4 her function entry'den worklist ile stack V/L/A ve lexical depth/size taşır. Join tür/dizilim/env şekli aynı, jump aynı FUNC, giriş stack 0, END stack 0 ve başlangıç lexical scope. REPEAT_MARK sonrası olası END→entry verification edge'inde local base korunur. Erişilemeyen instruction'lar da yapısal doğrulanır ve unreachable E_VERIFY. Stack sonucu maxStack'i aşamaz; writer maxStack'i gerçek en büyük statik yükseklik olarak yazar. CALL signature match, argument count ve operand türü doğrulanır. Coarse V type doğrulayıcı statik dil tipi ve grant kanıtı değildir; semantic branch/runtime kontrollerini atlamak yasak. LOAD/selector/range/role hataları PC span ile, malformed wire önce E_FORMAT/E_VERIFY/E_LINK ve dosya offset, yürütme başlatılmaz. Bytecode içindeki sahiplik/permission claim yalnız talep; host resolver ve çalışma zamanı her ayrı grant'i doğrular.

CALL_STATIC yalnız module-level capture-free Fiil. Lexical closure owner/env gerekiyorsa CALL_REF veya CALL_INNER. CALL_IMPORT statik linked export kendi modül env'ini kullanır. Bind slotları kaynak dilde untyped erişim yollarıdır; tip kayıtları varlığa veya imza slotuna uygulanır. NEW/NEW_CHILD boş payload oluşturur, BIND değerinde yeni entity nominal kind listesinin karşılığı olan built-in tür veya seçilmiş Ref kimliğidir. NESNE initializer, NEW ile yaratılan NESNE'nin çocuklarını aynı frame'de ellere ayırır; compiler owner Ref'i local'e koyup NEW_CHILD ve ENV ile scope kurar. Selector zincirleri SEL sırası, kaynak sil/ekle Fiil gereksinimleri gate'te korunur.

Her operand hücresinin ayrı u32 originPc shadow dizisi vardır. Sonuç instruction PC'yi, DUP ve MAKE_ARG kaynak origin'i taşır. 1F MARK_SPAN V→V, değeri değiştirmeden mevcut PC'yi origin yapar. Writer, her selector koordinatının ve role operandının tam span'ını aktarmak için sonunda MARK_SPAN kullanır. SELECT/ROW_TARGET koordinat kusurunda onun originPc'si, CALL arg tanısında ilgili Arg originPc'si, normal işlem hatasında işlem PC'si kullanılır. Stack shadow verifier CFG tiplerini değiştirmez. Receiver veya callable yetkisi eksikse span hedef PC'si, bağlanan Ref callable değilse E_NOT_CALLABLE. Receiver istenmiş ve closure owner yoksa E_CONTEXT. OriginPc, runtime value veya wire handle içine saklanmaz; frame içi tanı metadata'sıdır.

Runtime role-aware Configure/Transfer primitive gerektiren trusted .nbl fonksiyonları için aynı CODE tablosunda 1D APPEND (Ref V, operand V→–), 1E SET_PAYLOAD (Ref V, operand V→–) vardır. APPEND yalnız Transfer, SET_PAYLOAD yalnız Configure. Payload sonuç-liste kuralıyla korunur; APPEND hedef vec'in sonuna tek operand öğesi ekler. Empty ve çok elemanlı Result normal öğe tüketimiyle taşınır. Bu primitive'ler doğrudan kaynak keyword değildir. Ref'te call-borrow grants kısıtlanmıştır.

## 6. C Native ABI 1.0

Destek Windows x64 __cdecl ve Linux x64 SysV C. Çağıran C Runtime, modül bütünüyle trusted host allowlist'inden ve platform loader'dan gelir; hostile native kod aynı süreçte sandbox edilmez. .nbl native makine kodu taşımaz. Host configured canonical absolute path ve kimlik doğrulama politikasıyla yükler, relative search veya environment fallback yok. Native dependency çözümü de host allowlist politikasına tabi. Dış symbol tam **nopen_native_v1**. Karşı platform .dll/.so, eksik symbol, incompatible major/minor/struct size veya signature E_LINK. C++ uygulaması extern C; C++ exception ve longjmp ABI'yi geçmez.

Aşağıdaki C11 bildirimleri normatif. Kod bloğu belge örneğidir. Vtable function pointer'ları platform ABI'yi kullanır. Context/args memory bütün callback boyunca borrowed. Native, konteyner veya runtime pointer'ını dil Value yapamaz. Token sıfır geçersiz; runtime opaque per-instance, per-invocation token tablosuna eşler. Native şifreli yetki tahmini varsayılmaz. Token başka invocation/callback/thread kullanılırsa E_PERMISSION.

~~~c
#include <stdint.h>
#include <stddef.h>

#if defined(_WIN32)
#define NP_CALL __cdecl
#else
#define NP_CALL
#endif

typedef int32_t np_status;
typedef uint64_t np_token;
typedef struct np_context np_context;

enum {
    NP_OK = 0, NP_E_FORMAT = 1, NP_E_VERIFY = 2, NP_E_LINK = 3,
    NP_E_TYPE = 4, NP_E_ARITY = 5, NP_E_PERMISSION = 6, NP_E_NULL = 7,
    NP_E_INDEX = 8, NP_E_RANGE = 9, NP_E_DIV_ZERO = 10, NP_E_EMPTY = 11,
    NP_E_NOT_FOUND = 12, NP_E_DUPLICATE = 13, NP_E_CONTEXT = 14,
    NP_E_RESOURCE = 15, NP_E_NATIVE = 16, NP_E_STOP = 17,
    NP_E_NOT_CALLABLE = 18
};

typedef struct {
    uint32_t byte_size;
    uint32_t explicit_count;
    const np_token *explicit_args;
    np_token receiver;
    np_token destination;
    uint64_t invocation;
    uint64_t iteration;
} np_call_v1;

typedef struct {
    uint32_t byte_size;
    uint32_t abi_major;
    uint32_t abi_minor;
    uint32_t reserved;
    np_status (NP_CALL *inspect)(np_context *, np_token, uint32_t *tag, uint64_t *scalar_bits);
    np_status (NP_CALL *text)(np_context *, np_token, const uint8_t **, uint64_t *);
    np_status (NP_CALL *length)(np_context *, np_token, uint32_t *);
    np_status (NP_CALL *at)(np_context *, np_token, uint32_t one_based, np_token *);
    np_status (NP_CALL *scalar)(np_context *, uint32_t tag, uint64_t bits, np_token *);
    np_status (NP_CALL *make_text)(np_context *, const uint8_t *, uint64_t, np_token *);
    np_status (NP_CALL *make_list)(np_context *, const np_token *, uint32_t, np_token *);
    np_status (NP_CALL *read)(np_context *, np_token ref, uint32_t role, np_token *);
    np_status (NP_CALL *append)(np_context *, np_token ref, np_token value);
    np_status (NP_CALL *replace)(np_context *, np_token ref, np_token value);
    np_status (NP_CALL *destroy)(np_context *, np_token ref);
    np_status (NP_CALL *clear_row)(np_context *, np_token ref, const uint64_t *, uint32_t);
    np_status (NP_CALL *emit)(np_context *, np_token);
    np_status (NP_CALL *fail)(np_context *, np_status, const uint8_t *, uint64_t);
} np_api_v1;

typedef np_status (NP_CALL *np_callback_v1)(np_context *, const np_api_v1 *, const np_call_v1 *);

typedef struct {
    uint32_t byte_size;
    uint32_t symbol_index;
    np_callback_v1 callback;
} np_export_v1;

typedef struct {
    uint32_t byte_size;
    uint32_t abi_major;
    uint32_t abi_minor;
    uint32_t export_count;
    const uint8_t *manifest;
    uint64_t manifest_size;
    const np_export_v1 *exports;
} np_module_v1;

const np_module_v1 *NP_CALL nopen_native_v1(void);
~~~

x64 assert np_call=48 B, np_api=128 B, np_export=16 B, np_module=40 B, her align=8. Minor 0 ve byte_size exact. API'deki tüm out alanları zorunlu, çağıranın writable C belleği. Boş dizide pointer NULL olabilir. inspect scalar bits yalnız tag 1..4 için, diğerinde 0; Ref hiçbir zaman pointer veya entity id açmaz. text bytes callback sonuna kadar, yazı immutable; length/at List/Result; at bir tabanlı ve NULL E_NULL. scalar 1..4 canonical bit, make_text katı UTF-8 kopya, make_list açık Liste. read rol 2/8, append Transfer, replace Configure, destroy Configure+Destroy, clear_row Configure+Row+Destroy ve tam tuple. emit native call frame için tek event. fail, ilk nonzero status ve kopyalanan geçerli UTF-8 mesaj (≤4096 B) kaydeder. API hatasında ilk status latched, sonraki çağrılar aynı status ve etkisiz. Callback nonzero dönerse ve latch yoksa status aralıktaysa o, değilse NP_E_NATIVE. Bütün callback hataları terminal runtime diagnostics, kaynak CALL PC'den.

Manifest byte dizisi Wire little-endian. u32 magic=0x314D504E (NPM1), u32 totalBytes, u32 moduleNameLength, u32 symbolCount, sonra moduleName UTF-8. Ardından symbolCount kayıt: u32 nameLength, UTF-8 name, u32 explicitCount, u32 flags (bit0 destination, bit1 receiver; diğerleri 0), u32 resultKind=8, slot descriptors (receiver varsa, destination varsa, explicit sırasıyla). Descriptor u32 kind, u32 requiredMask, u32 mode, u32 nominalNameLength, nominal UTF-8. non-nominal nameLength=0, nominal kind=9 için tam module:name. VALUE/REF §4. Names NUL'suz canonical, bytewise unique/sorted, trailing bytes yok. Export kayıtlarının symbol_index'i 0..symbolCount-1 artan, bir callback[non-null] her kayıt. Host structural signature ve trusted provider mapping ile IMPORT uyumu arar. Native initializer saf descriptor döndürür, yetki kaydetmez. Manifest eksikliği veya bozukluğu loader E_LINK.

Invocation tek thread ve **non-reentrant**. Native callback başka VM invocation açamaz, ctx başka threade geçmez. Host erişim API'si önce token/scope ve gerçek grant kontrol eder. Mutation ve emit çağrı-local journal; read-your-writes journal overlay. Başarıda onaylanan allocation ile journal sırasını uygulayıp eventleri atomik görünür yap. Native fail/stop/OOM'da VM journal discard. Trusted native dış I/O rollback garantisi yok; izinli modül belgelenmiş dış etki için sorumlu, otomatik retry yok. Kaynak kök Result önceki dış I/O'nun geri alındığını ifade etmez.

## 7. Maliyet ve uygulama devri

Ölçüm değil, bayt hesabı. 16 B Value, 64-bit tag-in-pointer/NaN-box 8 B alternatifi yerine seçildi. 8 B tasarım tam signed64 ve binary64'i aynı anda flags ile inline taşıyamaz; ek boxing, safepoint tahsisi veya pointer width varsayımı getirir. 24 B açık struct, 1M değer için 8.000.000 B ek yük. 1M değer burada 16.000.000 B (15,26 MiB), 64 B cache line başına dört öğe. 1M öğeli vector header dahil 16.000.016 B, Read snapshot bir 16 B Value + mevcut vector kökü. Tam vektör kopyalı update aynı boyutta yenisini ayırır, eski snapshot tutuluyorsa iki vector yaşar. 1024 öğeli vektörde replacement 16.400 B gövde. Uzunluklu 10 B Yazı 32 B gövde + 16 B slot. 10.000 bağımsız nesne için 480.000 B entity gövdesi + 160.000 B table, her nesneye tek Ref eklersek 400.000+160.000 B, path/payload hariç 1.200.000 B. 10.000 Tut = 400.000 B event + 160.000 B view indeksleri + 160.000 B handle slots = 720.000 B, kapasite slack ve result view hariç. 1000 frame × (96+16×(32 locals + 16 operand)+4×16 operand-shadow) = 928.000 B, sidecar/closure hariç. 100.000 instruction CODE 1,6 MB + MAP 3,2 MB; delta encoding ayrı sürüm. Diskte ilk 464 B sabit. Max managed budget allocator header/alignment ve gerçek allocation kapasitelerini saymalıdır; tablodaki sayılar payload tahmini. O(1) handle check, hash route lookup ortalama O(1) ve d hop O(d), row tuple O(d), vector update/concat O(n), GC linear graph traverse. Hostile hash girdisi için seed'li tablo ve sınırlı yük, token/dosya bütçesini aşamaz. Bu seçimler benchmark iddiası değildir.

| Katman | Kabul yükümlülüğü |
| --- | --- |
| C# Compiler | Önce v0.5.1 tip/role/ordinal/ile alanları, exact span, constant checked folding. Layout writer alan alan LE, deterministic reindex, malformed source reddi. |
| C Runtime loader | Sıfır trust, checked offset ve stack CFG, type/import rekonstrüksiyonu, tam host policy. Format/geçerlilik hatasında instruction işlemez. |
| C Runtime executor | Stale aliases, child/row gates, borrow escape, snapshot/rebind, nested Tut ve safe stop. ASan/UBSan ve deterministik OOM noktaları sonraki issue'da. |
| C native / host | Exact exported ABI, incompatible symbol/role/manifest ret, stream NUL, callback-local token, dış etki sınırı. |
| #7 golden corpus | Aşağıdaki byte vectors ve v0.5.1 §§9–10 semantik pozitif/negatifler. Bu iş production serializer veya VM çalıştırmaz. |

Lifecycle oracles: Mehmet: Ali; Mehmet yeni boş Listeye Bind → Ali canlı; Ali'nin snapshot'u değer olarak kalır. Ali owner grant ile Destroy → eski Ali ve tüm Ref alias E_NULL, bir sonraki allocation farklı generation. Ekrandaki Yenile borrowed child için her Enter bitini iste; kalıcı Bind E_PERMISSION. Grup Configure ilk Transfer isteyen imzaya E_PERMISSION. A içindeki B'nin iki Tut olayı yalnız A incoming/B outgoing, A'nın açık bir Tut'u yalnız doğrudan üst; B Result okunduğunda emit sayısı değişmez.

İzlenebilirlik: [v0.5.1 sabit dil](https://github.com/nopenstudio/NopenScript/blob/6729b11cc557684223b2afe4ac43f8b396d3df80/Specifications/NS-003-SOZ-DIZIMI-v0.5.1.md) §§3–6 ve §§9–10, [iş emri](https://github.com/nopenstudio/NopenScript/issues/6#issuecomment-7434618124), [Foundation](FOUNDATION.md), [kabul edilmiş Lexer](../docs/NS-006-A-LEXER.md), [NS-002 yeniden kullanım](../Audit/NS-002/REUSE-MATRIX.md). Legacy Pointer ve Node ham span/typed AST başvuru noktası. NopenCompiler.Nodes length-prefix fikri taşınır, BitConverter host endian, int/float/char genişlikleri ve .nbf/.nbn kayıtları uyumlu wire değildir. Pinned [arşiv](https://github.com/nopenstudio/NopenScript/tree/5cc687c0bc95c0519e6e9381057875f96c0f9e8b/Legacy/v0.6.0).

## 8. Golden wire ve negatifler

Tüm hexdump ofsetleri hex, her bayt eksiksiz. Bunlar tasarım vektörüdür, üretim loader çıktısı değildir.

### APP, kaynak 19 tut.

Dosya 744 B. Section 1→13 decimal offset dizisi 464, 496, 512, 528, 528, 552, 592, 640, 648, 744, 744, 744, 744.

~~~text
0000  4e 41 50 50 01 00 00 00 30 00 00 00 0d 00 00 00
0010  e8 02 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0020  30 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0030  01 00 00 00 03 00 00 00 d0 01 00 00 00 00 00 00
0040  1d 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0050  02 00 00 00 01 00 00 00 f0 01 00 00 00 00 00 00
0060  10 00 00 00 00 00 00 00 10 00 00 00 00 00 00 00
0070  03 00 00 00 01 00 00 00 00 02 00 00 00 00 00 00
0080  10 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0090  04 00 00 00 00 00 00 00 10 02 00 00 00 00 00 00
00a0  00 00 00 00 00 00 00 00 10 00 00 00 00 00 00 00
00b0  05 00 00 00 01 00 00 00 10 02 00 00 00 00 00 00
00c0  18 00 00 00 00 00 00 00 18 00 00 00 00 00 00 00
00d0  06 00 00 00 01 00 00 00 28 02 00 00 00 00 00 00
00e0  28 00 00 00 00 00 00 00 28 00 00 00 00 00 00 00
00f0  07 00 00 00 03 00 00 00 50 02 00 00 00 00 00 00
0100  30 00 00 00 00 00 00 00 10 00 00 00 00 00 00 00
0110  08 00 00 00 01 00 00 00 80 02 00 00 00 00 00 00
0120  08 00 00 00 00 00 00 00 08 00 00 00 00 00 00 00
0130  09 00 00 00 03 00 00 00 88 02 00 00 00 00 00 00
0140  60 00 00 00 00 00 00 00 20 00 00 00 00 00 00 00
0150  0a 00 00 00 00 00 00 00 e8 02 00 00 00 00 00 00
0160  00 00 00 00 00 00 00 00 18 00 00 00 00 00 00 00
0170  0b 00 00 00 00 00 00 00 e8 02 00 00 00 00 00 00
0180  00 00 00 00 00 00 00 00 08 00 00 00 00 00 00 00
0190  0c 00 00 00 00 00 00 00 e8 02 00 00 00 00 00 00
01a0  00 00 00 00 00 00 00 00 0c 00 00 00 00 00 00 00
01b0  0d 00 00 00 00 00 00 00 e8 02 00 00 00 00 00 00
01c0  00 00 00 00 00 00 00 00 10 00 00 00 00 00 00 00
01d0  04 00 00 00 64 65 6d 6f 04 00 00 00 6d 61 69 6e
01e0  09 00 00 00 73 61 6d 70 6c 65 2e 6e 73 00 00 00
01f0  08 00 00 00 ff ff ff ff ff ff ff ff 00 00 00 00
0200  01 00 00 00 08 00 00 00 13 00 00 00 00 00 00 00
0210  00 00 00 00 00 00 00 00 ff ff ff ff ff ff ff ff
0220  00 00 00 00 00 00 00 00 01 00 00 00 00 00 00 00
0230  00 00 00 00 03 00 00 00 00 00 00 00 01 00 00 00
0240  01 00 00 00 ff ff ff ff ff ff ff ff 00 00 00 00
0250  01 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0260  33 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0270  34 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0280  02 00 00 00 07 00 00 00 00 00 00 00 00 00 00 00
0290  00 00 00 00 02 00 00 00 01 00 00 00 01 00 00 00
02a0  01 00 00 00 03 00 00 00 01 00 00 00 00 00 00 00
02b0  03 00 00 00 06 00 00 00 01 00 00 00 04 00 00 00
02c0  01 00 00 00 07 00 00 00 02 00 00 00 00 00 00 00
02d0  07 00 00 00 07 00 00 00 01 00 00 00 08 00 00 00
02e0  01 00 00 00 08 00 00 00
~~~

### NBL, export f, boş imzalı ve boş gövde

Dosya 632 B. Section 1→13 decimal offset dizisi 464, 488, 504, 504, 504, 528, 568, 584, 592, 624, 624, 632, 632.

~~~text
0000  4e 4e 42 4c 01 00 00 00 30 00 00 00 0d 00 00 00
0010  78 02 00 00 00 00 00 00 ff ff ff ff 00 00 00 00
0020  30 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0030  01 00 00 00 03 00 00 00 d0 01 00 00 00 00 00 00
0040  17 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0050  02 00 00 00 01 00 00 00 e8 01 00 00 00 00 00 00
0060  10 00 00 00 00 00 00 00 10 00 00 00 00 00 00 00
0070  03 00 00 00 00 00 00 00 f8 01 00 00 00 00 00 00
0080  00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0090  04 00 00 00 00 00 00 00 f8 01 00 00 00 00 00 00
00a0  00 00 00 00 00 00 00 00 10 00 00 00 00 00 00 00
00b0  05 00 00 00 01 00 00 00 f8 01 00 00 00 00 00 00
00c0  18 00 00 00 00 00 00 00 18 00 00 00 00 00 00 00
00d0  06 00 00 00 01 00 00 00 10 02 00 00 00 00 00 00
00e0  28 00 00 00 00 00 00 00 28 00 00 00 00 00 00 00
00f0  07 00 00 00 01 00 00 00 38 02 00 00 00 00 00 00
0100  10 00 00 00 00 00 00 00 10 00 00 00 00 00 00 00
0110  08 00 00 00 01 00 00 00 48 02 00 00 00 00 00 00
0120  08 00 00 00 00 00 00 00 08 00 00 00 00 00 00 00
0130  09 00 00 00 01 00 00 00 50 02 00 00 00 00 00 00
0140  20 00 00 00 00 00 00 00 20 00 00 00 00 00 00 00
0150  0a 00 00 00 00 00 00 00 70 02 00 00 00 00 00 00
0160  00 00 00 00 00 00 00 00 18 00 00 00 00 00 00 00
0170  0b 00 00 00 01 00 00 00 70 02 00 00 00 00 00 00
0180  08 00 00 00 00 00 00 00 08 00 00 00 00 00 00 00
0190  0c 00 00 00 00 00 00 00 78 02 00 00 00 00 00 00
01a0  00 00 00 00 00 00 00 00 0c 00 00 00 00 00 00 00
01b0  0d 00 00 00 00 00 00 00 78 02 00 00 00 00 00 00
01c0  00 00 00 00 00 00 00 00 10 00 00 00 00 00 00 00
01d0  04 00 00 00 64 65 6d 6f 01 00 00 00 66 06 00 00
01e0  00 6c 69 62 2e 6e 73 00 08 00 00 00 ff ff ff ff
01f0  ff ff ff ff 00 00 00 00 00 00 00 00 00 00 00 00
0200  ff ff ff ff ff ff ff ff 00 00 00 00 00 00 00 00
0210  01 00 00 00 00 00 00 00 00 00 00 00 01 00 00 00
0220  00 00 00 00 00 00 00 00 00 00 00 00 ff ff ff ff
0230  ff ff ff ff 00 00 00 00 34 00 00 00 00 00 00 00
0240  00 00 00 00 00 00 00 00 02 00 00 00 13 00 00 00
0250  00 00 00 00 00 00 00 00 13 00 00 00 13 00 00 00
0260  01 00 00 00 13 00 00 00 01 00 00 00 13 00 00 00
0270  01 00 00 00 00 00 00 00
~~~

APP entry 0, CONST[0] INT 19, SIG[0] sıfır args ve RESULT, CODE CONST/EMIT/END. MAP EMIT kaynak [3,6), 1:4→1:7. Host root kanalında tek INT19 event ve Result [19]. NBL entry NONE, EXPORT f→FUNC[0]. Statik import yapısal imzayla bağlanır, çağrıda END→boş Result, root sonucu üretmez.

| Negatif mutasyon (offset hex) | Beklenen ilk kapı |
| --- | --- |
| APP 0004: 02, major=2 | E_FORMAT, sürüm |
| Aynı APP son byte çıkarılır | E_FORMAT, fileSize/EOF |
| İlk directory offset (0038) 0xFFFFFFFFFFFFFFF8 | E_FORMAT, bounds checked |
| STR ilk veri (01D4) FF | E_FORMAT, UTF-8 |
| CONST tag (200) FE | E_FORMAT, tag |
| CODE[0] opcode (250) FE | E_FORMAT, opcode |
| CODE[0] opcode (250) 02, DROP empty | E_VERIFY, underflow |
| CODE[0] X (254) FF FF FF FF | E_VERIFY, constant index |
| NBL entry (0018) 00 00 00 00 | E_FORMAT, kind/entry |
| Callable provider signature mismatch veya onaysız native | E_LINK, işlem başlamadan |
| Emitted HOST_REF istek maskesinde opcode-supported ama host grant yok | Çalıştırmada E_PERMISSION; wire bitlerinden grant üretilmez |
