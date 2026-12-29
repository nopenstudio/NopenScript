---
title: "Nopen Script | NS-004 Fiziksel ABI"
version: "1.1"
date: "2026-12-05"
status: "REVIEW_READY"
---

# Nopen Script | NS-004 ABI 1.1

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
| Lvalue | 40 B başlık + 16 B/koordinat, §8.2. |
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

Kesin değerlendirme ve tüketim sırası §8.3. Destination ayrı slot; child owner Inner/child Call/destination Transfer ayrı gate. Tip/tag, explicit arity, shape, gerçek effective mask ve manifest effect aynı kapıda; kaynak Type gate C# ve dinamik C doğrulaması. Arg type mismatch E_TYPE, arity E_ARITY, eksik hak E_PERMISSION. Native receiver pointer verilmez. ile gruplu tek Liste veya statik üst düzey slotlar compiler tarafından hazırlanır. Runtime hesaplanmış Liste/Result için spread yapmaz. Parametre Read/Configure snapshot kendi tag'iyle, borrow ise çerçeveyle sınırlı.

Tam sayı işlemi signed overflow öncesi checked, MIN/-1 E_RANGE; sıfır ve ±0 bölümü E_DIV_ZERO. Tam bölme sıfıra doğru. Binary64 finite, nearest-even, contraction/fast-math kapalı. Byte sayısal operatörde terfi eder, imza/eşitlikte etiket korunur. + boş E_EMPTY, çok öğeli concat, singleton sayı veya iki Yazı. = sıra ve tag ile recursive şekil, Komut kıyası E_TYPE; NULL yapısal yer tutucular kıyaslanır, seçilmiş NULL tüketimi E_NULL. değil/ise yalnız Tam Sayı singleton 0/1. İndis soldan sağa, her boyut 1..length; tür E_TYPE, bounds E_INDEX, seçilmiş NULL E_NULL.

## 4. .app ve .nbl wire biçimi

Tüm scalar alanları little-endian. u32 index sıfır tabanlı, özel NONE=FFFFFFFF. Referanslar section index, pointer veya instance handle içermez. Kayıtların alan sırası tablodaki sıradır, padding yok. Başlık 48 B.

| Ofset | Tip | Alan ve doğrulama |
| ---: | --- | --- |
| 0 | byte[4] | APP: 4E 41 50 50 (NAPP), NBL: 4E 4E 42 4C (NNBL) |
| 4 | u16,u16 | major 1, minor 1. Şablon içeren NNBL paketleri §4'teki 1.2 kitaplık uzantısını kullanır. |
| 8 | u32,u32 | headerSize=48, sectionCount=13 |
| 16 | u64 | fileSize, gerçek dosya boyutu ile eş |
| 24 | u32,u32 | entry function (APP), NONE (NBL); moduleName STR |
| 32 | u64 | sectionDirectoryOffset=48 |
| 40 | u32,u32 | flags=0, reserved=0 |

Directory 13 adet 32 B ve ID sırası 1..13. Her kayıt u16 ID, u16 flags=0, u32 count, u64 absoluteOffset, u64 byteLength, u32 stride, u32 reserved=0. İlk içerik 464'te. Her içerik önceki bitişin 8'e yuvarlandığı yerde, pad byte=0. Boş section count/length=0, aynı sonraki offset'i paylaşabilir. 13. kaydın offset+length değeri EOF; sona gelen boş kayıtlar için yalnız canonical hizalama paddingi var. Sabit section count×stride=byteLength. Değişken stride=0, kayıtların toplamı length. Okuyucu u64 checked addition/multiplication ve subtraction bounds kullanır, sonra size_t'ye çevirir. Dosya ≤256 MiB, section count ≤16.777.216 kayıt, her UTF-8 string ≤16 MiB. Exec varsayılan üst sınırlar 1 GiB managed heap (VM bütçesi), 4096 dinamik frame, 1.048.576 toplam operand, 65.535 explicit args/locals bir function. Bütçe önceden host tarafından kısılabilir; dosya yükseltemez. Limitler uygulama profili, dil türünün sayısal sınırı değildir.

**NNBL 1.2 şablon uzantısı.** Yalnız `NNBL` biçiminde minor 2 ve `sectionCount=14` kullanılır. İlk bölümün ofseti 496'dır. İlk 13 kaydın biçimi ve hizalama sözleşmesi aynıdır. Son bölüm `TEMPLATE_SOURCE` (ID 14, count 1, stride 0) olur ve EOF'ta biter. Boş `FUNC` ve `EXPORT`, yalnız şablon veya sabit bildiren bu kitaplıklar için geçerlidir.

14. bölüm, sırayla üç little-endian u32 alanı ve iki UTF-8 veri parçası içerir. Alanlar veri sürümü (1), kaynak bayt uzunluğu ve kanonik `.nst` metninin bayt uzunluğudur. Kaynak boş olamaz ve `SOURCE[0]` kaydındaki uzunlukla eşleşir. `.nst` metni boş olabilir. Bölüm başlık dahil en çok 4 MiB'dir. Derleyici şablon alanlarını, varsayılanları, iç fiilleri ve çocuk bildirimlerini bu kaynaktan çözümler. Uygulama paketine yazılan MAP kayıtları özgün kitaplık kaynak konumunu korur. C11 yükleyici bölüm sınırlarını doğrular. VM çalıştırdığı kodu `CODE` bölümünden alır.

| ID / section / stride | Kayıtlar ve alanlar |
| --- | --- |
| 1 STR / 0 | u32 byteCount ardından tam byteCount UTF-8 bayt; offsetler kayıt içi sıralı taramayla çıkarılır. Benzersiz, bytewise unsigned lexicographic sıra. UTF-8 katı. Yazı amaçlı string NUL olabilir; identifier/module/export/path için NUL yasak, kanonik adlar normative lexer kimliğine uyar. |
| 2 TYPE / 16 | u32 kind, u32 name, u32 ownerModuleName, u32 reserved=0. kind 1..8 built-in Value tag'leri, 9 nominal entity; 6 callable type; 7 List ve 8 Result ayrıdır. Yerleşik kayıtta name/owner=NONE. Nominalde iki STR zorunlu, tam çiftle cross-module kimlik. kind=0 kullanılmaz, NULL slot herhangi bir element olabilir. Kanonik unique tuple. |
| 3 CONST / 0 | u8 tag, u8 flags=0, u16 reserved=0, u32 bodyLength, body. NULL 0 B; INT/DEC 8 B; BYTE 1 B; CHAR 4 B; TEXT u32 STR; LIST u32 n + n u32 CONST ID, her referans daha küçük index. Tag 6,8–11 ve diğer tag'ler yasak. Sonlu/Unicode/range denetlenir. |
| 4 PARAM / 16 | u32 type, u32 requiredRoles, u32 mode, u32 reserved=0. mode 0 VALUE, 1 REF, 2 ROW. §8.1 tam matris ve §8.2 taşıyıcı. |
| 5 SIG / 24 | u32 firstParam, u32 explicitCount, u32 destinationParam veya NONE, u32 receiverParam veya NONE, u32 resultType (kind 8), u32 convention (0 ordinary, 1 external, 2 inner). firstParam explicit diziyi gösterir, boşta 0. Destination firstParam aralığına dahil değil ve REF/Transfer zorunlu. Receiver ayrı REF slotu. Mantıksal ordinal eşlemesi §8.3. |
| 6 FUNC / 40 | u32 name STR, u32 sig, u32 codeStart, u32 codeCount, u32 localCount, u32 maxStack, u32 flags, u32 lexicalParentFunc veya NONE, u32 captureSitePc veya NONE, u32 reserved=0. Flags 1 root, 2 block, 0 callable. Tek flag veya 0. Root/block signature explicit=0 ve destination/receiver NONE. Capture parent ve site birlikte vardır veya birlikte NONE. Root ikisi NONE. |
| 7 CODE / 16 | §5 instruction dizisi. FUNC aralıkları sıralı, örtüşmez, CODE tamamını kaplar. |
| 8 SOURCE / 8 | u32 displayName STR, u32 originalByteLength. Kaynak metin bulunmaz. Boş kaynak length=0. |
| 9 MAP / 32 | u32 pc, u32 source, u32 byteStart, u32 byteEnd, u32 lineStart, u32 columnStart, u32 lineEnd, u32 columnEnd. PC başına bir kayıt, PC artan, byteStart≤byteEnd≤originalByteLength ve satır/sütun ≥1, end line/col sıralı. Compiler özgün scalar bilgisini üretir; okuyucu kaynak yokken Unicode koordinatı yeniden üretmez. |
| 10 IMPORT / 24 | u32 providerKind (1 nbl, 2 native), u32 providerName STR, u32 symbol STR, u32 SIG, u32 reserved0, u32 reserved1. Host policy ile yalnız explicit configured provider; dosyadan kendiliğinden dosya yolu açılmaz. |
| 11 EXPORT / 8 | u32 symbol STR, u32 FUNC. Yalnız .nbl, root/block dışı bare function. |
| 12 GLOBAL / 12 | u32 name STR, u32 type, u32 initialConst veya NONE. NONE boş Liste payload'lu yeni local-owner nesne. Type nominal ise initialConst payload, aksi halde payload type uyumu. |
| 13 POLICY_REQUEST / 16 | u32 hostRoot STR, u32 path STR (dot-separated canonical segment, boş root), u32 requestedMask, u32 nominalType. Yalnız izin isteği; host her tam path/kimlik/tuple için kendi grant'ini sağlar. |

.app tam bir root fonksiyon içerir ve tek entry index onu gösterir, export boş. .nbl root veya entry yok; en az bir export. Static import nbl providerName ve symbol tek export ile eşleşir. İmza cross-module indeks yerine yapısal type/nominal tuple, rol, slot mode, convention, destination ve receiver ile eşleşir. Segment sırası arkadan gizli lookup yapmaz. İçe aktarma grafiği çevrimi ABI 1.1 loader'da E_LINK, (.nbl fonksiyon iç recursion ayrıdır). Aynı provider/symbol yeniden tanım E_LINK. Global'lardaki constant graph immutable. Çağrı öncesi tüm dependency graph doğrulanır ve linklenir. Modül alıcısı ve entry type host policy resolver ile kimliklendirir.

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
| 0E | PARAM X=ordinal,Y=role | –→V; VALUE, REF veya ROW salt değer okuması §8.3 |
| 0F | DESTINATION | –→V; ayrı Transfer borrow |
| 10 | LIST X=count | V×X→V; açık Liste ve operand tek-öğe kuralı, borrow validation storage anında |
| 11 | GROUP X=count | V×X→V; top-level ile öğeleri tek tek, Result |
| 12 | SELECT X=dims | base V, koordinat V×X→V; Ref base Read, her koordinat checked |
| 13 | ROW_TARGET X=dims | base Ref V, koordinat V×X→Lrow; §8.2 |
| 14 | REPLACE | Lrow,V→–; Row için exact Grant; slot değerini immutable kopyada değiştirir, Bind değildir |
| 15 | DESTROY | V→–; Ref Configure+Destroy, generation geçersiz |
| 16 | CLEAR_ROW | Lrow→–; Row Configure+Row+Destroy, slot NULL ve NESNE ise geçersiz |
| 17 | MAKE_ARG X=requested mask | V→A; param rol isteği, grant üretmez |
| 18 | ENV_ENTER X=slotCount | aynı; yeni lexical env aynı yürütme frame'inde |
| 19 | ENV_EXIT | aynı; son lexical scope bırak |
| 1A | EXEC_BLOCK X=function | –→V; block frame, lexical ve dynamic parent current |
| 20–26 | ADD, SUB, MUL, DIV, NEG, EQ, NOT | iki V→Result; NEG/NOT bir V. Sıra tabloda |
| 27 | MAKE_ROW_ARG X=mask | Lrow→A; Row taşıyıcı, §8.2 |
| 28 | PARAM_REF X=ordinal | –→V; REF ödünç kimlik |
| 29 | PARAM_ROW X=ordinal | –→Lrow; ROW ödünç hedef |
| 2A | READ_ROW X=role | Lrow→V; rol 2/8 |
| 2B | PREP_INNER X=child STR,Y=SIG | V→işaretli owner V; child callable snapshot sidecar, §8.3 |
| 30 | JUMP X=pc | aynı; aynı function hedefi |
| 31 | BR_FALSE X=pc | V→–; checked bool, false hedef, true pc+1 |
| 32 | REPEAT_MARK | aynı; frame repeat flag açık |
| 33 | EMIT | V→–; §3 tek Tut olayı |
| 34 | END | evaluation stack ve env derinliği sıfır; repeat varsa reset PC ve aynı locals, yoksa caller Result / host kök tamamlanır |
| 40 | CALL_STATIC X=function,Y=sig | canlı callable Ref V,[receiver A],explicit A×n→V; ordinary/external |
| 41 | CALL_IMPORT X=import,Y=sig | [receiver A],explicit A×n→V; ordinary/external, Y import imzası |
| 42 | CALL_REF X=sig | canlı callable Ref V,[receiver A],explicit A×n→V; ordinary/external |
| 43 | CALL_INNER X=child STR,Y=sig | owner Ref V,[destination A],explicit A×n→V; inner |

LexicalEnv gövdesi u64 parent handle, u32 slotCount, u32 flags=0, sonra 16 B bound Ref Value[slotCount] ve slotCount initialized bitmap biti (u8 low bit first); 8'e pad. Runtime route anahtarı (instance, env identity, local slot) veya (parent exact route, child symbol); child map aynı entity'de canonical symbol→binding Ref saklar, grant yolu üzerinden yeniden inşa edilir. Capture parent, kendi FUNC index'inden küçük. CaptureSitePc, parent içindeki closure NEW/NEW_CHILD veya block EXEC_BLOCK talimatı. Verifier parent CFG'yi önce çözer ve bu PC'nin pre-state lexical scope chain'ini captured descriptor yapar. Callee, önce kendi base env localCount slotunu ve sonra bu zinciri görür. Root/capture-free global Fiil parent NONE. Her capture-site opcode kendi FUNC ile PC bağının eşliğini doğrular. Bu düzen C stack adresi veya tahminli outer locals gerektirmez. ENV_EXIT base frame sınırından çıkamaz.

NEW_CHILD için ayrı creator slot grant'i zorunludur. Yalnız mevcut lexical creator'ın kendi entity path'i altında runtime tarafından üretilir; foreign/native/alias Ref ile yeni owner hakları üretilemez. Host veya external path için açık host policy gerekir ve role mask'ı daraltır.

READ X sayısal maske 2 (Read bit1) veya 8 (Configure bit3). SELECT/ROW_TARGET dims≥1. LOCAL index ve lexicalDepth, aktif scope descriptor'ları içinde. Child located missing adı slot yaratmaz; NEW_CHILD tek yaratma yolu. NEW local veya global boş slotu bir kez başlatır; yeniden atama BIND. VM initialized state'i ayrı izler, aynı NEW tekrar denemesi E_DUPLICATE. Repeat edilen scope'ta compiler NEW/NEW_CHILD declaration prologue'larını atlamak için initialized predicate kullanır: ek opcode 1B IS_INIT, L→V, initialized ise INT 1, değilse INT 0. CHILD mevcut olmayı gerektirdiği için aynı kontrol child varlığında 1C HAS_CHILD X=STR, owner Ref V→V; parent Enter ve tam çocuk Access yolu denetlenir. Scope init korunduğu sürece repeat aynı bağın ve locals'ın üzerindedir. REPLACE row dışı hedef türünde E_TYPE. REF receiver borrow yoksa SELF E_CONTEXT, destination yoksa DESTINATION E_CONTEXT. ReadSnapshot primitive V için yalnız source-level veri tüketimine compiler yerleştirir.

Verifier 1 dosya/header/section/typed record doğrular; 2 import structural link ve host capability bağlar; 3 her instruction için operand aralıkları, reserved, flags, function kind, lexical env ve SRC/MAP doğrular; 4 her function entry'den worklist ile stack V/L/A ve lexical depth/size taşır. Join tür/dizilim/env şekli aynı, jump aynı FUNC, giriş stack 0, END stack 0 ve başlangıç lexical scope. REPEAT_MARK sonrası olası END→entry verification edge'inde local base korunur. Erişilemeyen instruction'lar da yapısal doğrulanır ve unreachable E_VERIFY. Stack sonucu maxStack'i aşamaz; writer maxStack'i gerçek en büyük statik yükseklik olarak yazar. CALL signature match, argument count ve operand türü doğrulanır. Coarse V type doğrulayıcı statik dil tipi ve grant kanıtı değildir; semantic branch/runtime kontrollerini atlamak yasak. LOAD/selector/range/role hataları PC span ile, malformed wire önce E_FORMAT/E_VERIFY/E_LINK ve dosya offset, yürütme başlatılmaz. Bytecode içindeki sahiplik/permission claim yalnız talep; host resolver ve çalışma zamanı her ayrı grant'i doğrular.

CALL_STATIC yalnız module-level capture-free Fiil ve canlı bağ denetimiyle (§8.4). Lexical closure owner/env gerekiyorsa CALL_REF veya CALL_INNER. CALL_IMPORT statik linked export kendi modül env'ini kullanır. Bind slotları kaynak dilde untyped erişim yollarıdır; tip kayıtları varlığa veya imza slotuna uygulanır. NEW/NEW_CHILD boş payload oluşturur, BIND değerinde yeni entity nominal kind listesinin karşılığı olan built-in tür veya seçilmiş Ref kimliğidir. NESNE initializer, NEW ile yaratılan NESNE'nin çocuklarını aynı frame'de ellere ayırır; compiler owner Ref'i local'e koyup NEW_CHILD ve ENV ile scope kurar. Selector zincirleri SEL sırası, kaynak sil/ekle Fiil gereksinimleri gate'te korunur.

Her operand hücresinin ayrı u32 originPc shadow dizisi vardır. Sonuç instruction PC'yi, DUP ve MAKE_ARG kaynak origin'i taşır. 1F MARK_SPAN V→V veya Lrow→Lrow, değeri değiştirmeden mevcut PC'yi origin yapar. Writer, her selector koordinatının ve role operandının tam span'ını aktarmak için sonunda MARK_SPAN kullanır. SELECT/ROW_TARGET koordinat kusurunda onun originPc'si, CALL arg tanısında ilgili Arg originPc'si, normal işlem hatasında işlem PC'si kullanılır. Stack shadow verifier CFG tiplerini değiştirmez. Receiver veya callable yetkisi eksikse span hedef PC'si, bağlanan Ref callable değilse E_NOT_CALLABLE. External çağrıda receiver doğrulanmış ayrı receiver slotundan gelir. Bu çağrıda closure.owner=0 tek başına hata üretmez. Inner çağrı doğrulanmış owner kimliğini receiver olarak kullanır. Ordinary çağrıda receiver yoktur. E_CONTEXT, convention veya işlem için zorunlu receiver/owner bağlamı eksikse kullanılır. Verifier stack ve arity denetimleri ile E_TYPE ve E_PERMISSION sınırları §8.3–8.4 uyarınca uygulanır. OriginPc, Value bitlerine yazılmaz. Lrow ilgili PC’leri §8.2 uyarınca kopyalar.

Runtime role-aware Configure/Transfer primitive gerektiren trusted .nbl fonksiyonları için aynı CODE tablosunda 1D APPEND (Ref V, operand V→–), 1E SET_PAYLOAD (Ref V, operand V→–) vardır. APPEND yalnız Transfer, SET_PAYLOAD yalnız Configure. Payload dönüşümleri §8.1’e uyar. Empty ve çok elemanlı Result normal öğe tüketimiyle taşınır. Bu primitive'ler doğrudan kaynak keyword değildir. Ref'te call-borrow grants kısıtlanmıştır.

## 6. C Native ABI 1.1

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
    np_status (NP_CALL *row_read)(np_context *, np_token row, uint32_t role, np_token *);
    np_status (NP_CALL *row_replace)(np_context *, np_token row, np_token value);
    np_status (NP_CALL *row_clear)(np_context *, np_token row);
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

x64 assert np_call=48 B, np_api=152 B, np_export=16 B, np_module=40 B, her align=8. Minor 1 ve byte_size exact. API'deki tüm out alanları zorunlu, çağıranın writable C belleği. Boş dizide pointer NULL olabilir. inspect scalar bits yalnız tag 1..4 için, diğerinde 0; Ref hiçbir zaman pointer veya entity id açmaz. text bytes callback sonuna kadar, yazı immutable; length/at List/Result; at bir tabanlı ve NULL E_NULL. scalar 1..4 canonical bit, make_text katı UTF-8 kopya, make_list açık Liste. read rol 2/8, append Transfer, replace Configure, destroy Configure+Destroy, clear_row Configure+Row+Destroy ve tam tuple. emit native call frame için tek event. fail, ilk nonzero status ve kopyalanan geçerli UTF-8 mesaj (≤4096 B) kaydeder. API hatasında ilk status latched, sonraki çağrılar aynı status ve etkisiz. Callback nonzero dönerse ve latch yoksa status aralıktaysa o, değilse NP_E_NATIVE. Callback hataları terminal runtime diagnostics, kaynak CALL PC; kesin satır tanısı §8.2 uyarınca korunur.

Manifest byte dizisi Wire little-endian. u32 magic=0x324D504E (NPM2), u32 totalBytes, u32 moduleNameLength, u32 symbolCount, sonra moduleName UTF-8. Ardından symbolCount kayıt: u32 nameLength, UTF-8 name, u32 explicitCount, u32 flags (ordinary=0, external=6, inner=10 veya destination ile 11), u32 resultKind=8, slot descriptors (receiver varsa, destination varsa, explicit sırasıyla). Descriptor u32 kind, u32 requiredMask, u32 mode, u32 nominalNameLength, nominal UTF-8. non-nominal nameLength=0, nominal kind=9 için tam module:name. VALUE/REF/ROW §8.1. Names NUL'suz canonical, bytewise unique/sorted, trailing bytes yok. Export kayıtlarının symbol_index'i 0..symbolCount-1 artan, bir callback[non-null] her kayıt. Host structural signature ve trusted provider mapping ile IMPORT uyumu arar. Native initializer saf descriptor döndürür, yetki kaydetmez. Manifest eksikliği veya bozukluğu loader E_LINK.

Invocation tek thread ve **non-reentrant**. Native callback başka VM invocation açamaz, ctx başka threade geçmez. Host erişim API'si önce token/scope ve gerçek grant kontrol eder. Mutation ve emit çağrı-local journal; read-your-writes journal overlay. Başarıda onaylanan allocation ile journal sırasını uygulayıp eventleri atomik görünür yap. Native fail/stop/OOM'da VM journal discard. Trusted native dış I/O rollback garantisi yok; izinli modül belgelenmiş dış etki için sorumlu, otomatik retry yok. Kaynak kök Result önceki dış I/O'nun geri alındığını ifade etmez.

## 7. Maliyet ve uygulama devri

Ölçüm değil, bayt hesabı. 16 B Value, 64-bit tag-in-pointer/NaN-box 8 B alternatifi yerine seçildi. 8 B tasarım tam signed64 ve binary64'i aynı anda flags ile inline taşıyamaz; ek boxing, safepoint tahsisi veya pointer width varsayımı getirir. 24 B açık struct, 1M değer için 8.000.000 B ek yük. 1M değer burada 16.000.000 B (15,26 MiB), 64 B cache line başına dört öğe. 1M öğeli vector header dahil 16.000.016 B, Read snapshot bir 16 B Value + mevcut vector kökü. Tam vektör kopyalı update aynı boyutta yenisini ayırır, eski snapshot tutuluyorsa iki vector yaşar. 1024 öğeli vektörde replacement 16.400 B gövde. Uzunluklu 10 B Yazı 32 B gövde + 16 B slot. 10.000 bağımsız nesne için 480.000 B entity gövdesi + 160.000 B table, her nesneye tek Ref eklersek 400.000+160.000 B, path/payload hariç 1.200.000 B. 10.000 Tut = 400.000 B event + 160.000 B view indeksleri + 160.000 B handle slots = 720.000 B, kapasite slack ve result view hariç. 1000 frame × (96+16×(32 locals + 16 operand)+4×16 operand-shadow) = 928.000 B, sidecar/closure hariç. Her dolu parametre sidecar girişi 32 B ekler (frame başına 4 girişte 128.000 B ek). Lrow iki koordinatta 72 B gövde + 16 B handle slotu, eski iki koordinatlı gövdeden 32 B fazla. Arg 24 B ve header 48 B aynı. Native API 24 B büyür. Her pending PREP_INNER 16 B sidecar ekler. 100.000 instruction CODE 1,6 MB + MAP 3,2 MB; delta encoding ayrı sürüm. Diskte ilk 464 B sabit. Max managed budget allocator header/alignment ve gerçek allocation kapasitelerini saymalıdır; tablodaki sayılar payload tahmini. O(1) handle check, hash route lookup ortalama O(1) ve d hop O(d), row tuple O(d), vector update/concat O(n), GC linear graph traverse. Hostile hash girdisi için seed'li tablo ve sınırlı yük, token/dosya bütçesini aşamaz. Bu seçimler benchmark iddiası değildir.

| Katman | Kabul yükümlülüğü |
| --- | --- |
| C# Compiler | Önce v0.5.1 tip/role/ordinal/ile alanları, exact span, constant checked folding. Layout writer alan alan LE, deterministic reindex, malformed source reddi. |
| C Runtime loader | Sıfır trust, checked offset ve stack CFG, type/import rekonstrüksiyonu, tam host policy. Format/geçerlilik hatasında instruction işlemez. |
| C Runtime executor | Stale aliases, child/row gates, borrow escape, snapshot/rebind, nested Tut ve safe stop. ASan/UBSan ve deterministik OOM noktaları sonraki issue'da. |
| C native / host | Exact exported ABI, incompatible symbol/role/manifest ret, stream NUL, callback-local token, dış etki sınırı. |
| #7 golden corpus | §9 ikili vektörleri ve v0.5.1 §§9–10 semantik pozitif/negatifler. Bu iş production serializer veya VM çalıştırmaz. |

Lifecycle oracles: Mehmet: Ali; Mehmet yeni boş Listeye Bind → Ali canlı; Ali'nin snapshot'u değer olarak kalır. Ali owner grant ile Destroy → eski Ali ve tüm Ref alias E_NULL, bir sonraki allocation farklı generation. Ekrandaki Yenile borrowed child için her Enter bitini iste; kalıcı Bind E_PERMISSION. Grup Configure ilk Transfer isteyen imzaya E_PERMISSION. A içindeki B'nin iki Tut olayı yalnız A incoming/B outgoing, A'nın açık bir Tut'u yalnız doğrudan üst; B Result okunduğunda emit sayısı değişmez.

İzlenebilirlik: [v0.5.1 sabit dil](https://github.com/nopenstudio/NopenScript/blob/6729b11cc557684223b2afe4ac43f8b396d3df80/Specifications/NS-003-SOZ-DIZIMI-v0.5.1.md) §§3–6 ve §§9–10, [iş emri](https://github.com/nopenstudio/NopenScript/issues/6#issuecomment-7434618124), [Foundation](FOUNDATION.md), [kabul edilmiş Lexer](../docs/NS-006-A-LEXER.md), [NS-002 yeniden kullanım](../Audit/NS-002/REUSE-MATRIX.md). Legacy Pointer ve Node ham span/typed AST başvuru noktası. NopenCompiler.Nodes length-prefix fikri taşınır, BitConverter host endian, int/float/char genişlikleri ve .nbf/.nbn kayıtları uyumlu wire değildir. Pinned [arşiv](https://github.com/nopenstudio/NopenScript/tree/5cc687c0bc95c0519e6e9381057875f96c0f9e8b/Legacy/v0.6.0).

## 8. R1 fiziksel sözleşmesi

Bu bölüm wire, VM ve Native için normatiftir. v1.0 dosyaları tarihsel kanıttır. v1.1 okuyucu 1.0 dosyayı ve NPM1'i reddeder (sırasıyla E_FORMAT ve E_LINK). Native giriş sembolü aynı, minor ve byte_size doğrulanmadan API çağrısı yapılmaz. Dil v0.5.1 bağlayıcıdır.

### 8.1 TYPE, PARAM ve payload

Aşağıda her satır için üç modun tamamı listelenir. “—” geçersiz bir tip ve mod birleşimini gösterir. Wire PARAM kaydında E_FORMAT, Native NPM2 descriptor kaydında E_LINK döner. Geçerli bir imzaya uymayan gerçek çağrı operandının tipi, modu veya şekli E_TYPE üretir. Nominal eşlik ownerModule ve name ile, diğerleri tam kind ile. Çağrı sırasında otomatik sayı terfisi ve singleton açılması yok.

| TYPE kind | VALUE (0) | REF (1) | ROW (2), okunan öğenin şekli |
| --- | --- | --- | --- |
| 1 INT | tag 1, signed64 | — | tag 1 |
| 2 DEC | tag 2, sonlu binary64 | — | tag 2 |
| 3 BYTE | tag 3, 0..255 | — | tag 3 |
| 4 CHAR | tag 4, Unicode scalar | — | tag 4 |
| 5 TEXT | tag 5, uzunluklu UTF-8 | — | tag 5 |
| 6 KOMUT | tag 6, closure değeri | tag 9, canlı closure taşıyan entity | tag 6 |
| 7 LIST | tag 7, açık Liste şekli | — | tag 7 |
| 8 RESULT | tag 8, Result şekli | — | tag 8 |
| 9 nominal | — | tag 9, eş nominal kimlik | tag 9, eş nominal kimlik |

VALUE için roller 0, Read ve Configure alt kümesi. İstenen rol, metadata ve kaynak değer okuma izni ayrı doğrulanır. Literal/hesaplanmış saf değer rol etiketini taşıyabilir. Entity üzerinden gelen VALUE için compiler READ 2/8 ile gerçek kaynak grant'ını denetler, payload'u snapshot yapar ve shape guard uygular. İmza iki rolü gerektiriyorsa her ikisi kaynakta doğrulanır, snapshot bir kez alınır. Salt snapshot yeni entity grant'ı vermez. REF 0 veya §2 rolleri (Row hariç). Destroy için Configure zorunlu. REF Komut şekli salt closure ile karşılanmaz. ROW requiredRoles içinde Row ve Read/Configure'dan en az biri bulunur. Row hem Read ile hem Configure ile okunabilir, mutasyon ayrıca Configure ve silme Destroy ister. Row qualifier tek başına işlem vermez. Arg maskesi ve Native manifest aynı doğrulamaya tabidir. Gövdede bildirilmeyen rol eklenmez.

Yeni değer Bind (Ref olmayan), doğrudan scalar/tag 6, açık Liste veya Result olarak tam tag ile payload saklar. Ref Bind sadece kimlik/route alias kurar. NEW boş Liste, GLOBAL const varsa tam const şekli ile başlar. Read tag/shape kopyalar, vektör immutable ve paylaşılır. X: 10. → tag 1, X: [10]. → tag 7 (bir öğe), X: (5+5). → tag 8 (inline INT 10). SET_PAYLOAD tam sağ tag'i değiştirir, Ref sağ operandı önce yetkili Read snapshot ister. APPEND hedef mevcut payload'u sıra olarak açar (scalar tek öğe, List/Result kendi öğeleri); ek operand §1 katkı dönüşümü ile bir öğe, sonuç daima tag 7. Explicit singleton Liste bir öğe olarak korunur. Türü zorunlu entity/row'da uyumsuz yeni şekil E_TYPE. Null slot seçimi E_NULL. Native inspect, read ve length/at aynı şekilleri görür.

### 8.2 Lokatör ve indisli çağrı köprüsü

Lvalue başlık alanları sırasıyla u64 owner, u64 route, u32 index, u16 kind, u16 depth, u32 sourceModule, u32 rolePc, u64 borrowFrameId. Her koordinat u64 oneBased, u32 sourcePc, u32 reserved=0. kind 0 LOCAL ve 3 GLOBAL için owner Env ve index slot; 1 CHILD için owner parent Ref ve index symbol; 2 ROW için owner live Ref, index=0, depth≥1. Diğerlerinde depth=0. GLOBAL owner ilgili module global env, LOCAL lexical env. route tam Path handle. borrowFrameId ömür kimliği, heap kenarı değildir. Satır sadece Lrow taşıyıcısı ve Arg içindeki tag 10 ile çağrıya gider. SELECT daima snapshot/öğe sonucu verir.

ROW_TARGET X koordinatları soldan sağa tüketir, her birini ve exact owner/route'u saklar. MARK_SPAN ile koordinat PC'leri ayrı alınır, rolePc işlem/span marker PC'sidir. Lrow üzerinde MARK_SPAN rol PC'sini, koordinatlar üzerindeki MARK_SPAN koordinat PC'sini yazar. Satır başta kontrol edilir ve çağrı kabulünde, PARAM/READ_ROW veya her mutasyondan ve Native commit'ten önce tekrar çözülür. Kontrol sırası aktif borrow, owner generation ve canlılık, exact route ve grant, tuple bounds soldan sağa, seçili öğe ve TYPE. Eski/kopmuş route E_NULL, grant E_PERMISSION rol span'ı, sınır E_INDEX kusurlu koordinat span'ı, yanlış öğe E_TYPE aynı nihai koordinat span'ı. CALL kapısı sonrası oluşturulan borrow kopyası kaynak module/PC'leri ve tüm koordinatları korur. Yeniden bağlanan farklı owner'a yönelme yok. Aynı owner'da RHS veya sonraki arg değişiklikleri işlem anındaki payload'dan yeniden okunur. CLEAR_ROW yapı içindeki NULL yer tutucusunu korur. Native journal için aynı test sıralı overlay üzerinden yapılır.

MAKE_ROW_ARG X locator'ı tag 10 Arg olarak paketler ve gerçek §8.4 kesişimini çağrıya bırakır. Verifier L, Lrow, V ve A'yı ayrı izler; A için ROW veya VALUE/REF adayı alt türü vardır. CFG birleşiminde bunlar eşit olmalıdır. SLOT_REF/NEW/BIND sadece L alır. REPLACE/CLEAR_ROW/READ_ROW sadece Lrow alır. CALL'da ROW slotu A(ROW), diğerleri A(normal) alır. Yerel değer, List, Tut veya sonuç olarak Lrow/Arg çıkamaz. MAKE_ARG ve MAKE_ROW_ARG, span metadata'sını korur. Mutation root sahibi Ref'i yeniden üretmez.

Native ROW token inspect'te tag=10 ve bits=0 verir. read/replace/clear_row REF ile çalışır ve ROW token kabul etmez. row_read(2/8) snapshot, row_replace yeni öğe ve row_clear NULL ile aynı gate kullanır; sonuncusu Configure+Row+Destroy ister. Native callback seçtiği koordinatları değiştiremez. Tanı saklanan sourceModule/PC'yi kullanır; pozisyonu olmayan diğer callback hataları CALL PC'sine düşer.

### 8.3 Çağrı ordinali ve frame

| convention | Mantıksal ordinal sırası | Fiziksel taşıyıcı sırası |
| --- | --- | --- |
| 0 ordinary | explicit[0..n) | explicit |
| 1 external | ordinal 1 receiver, sonra explicit | receiver, explicit |
| 2 inner | varsa ordinal 1 destination, sonra explicit. bu ordinal dışı | owner, varsa destination, explicit |

SIG alanları §4 sırasıyla. Ordinary receiver/destination NONE, external receiver REF ve destination NONE, inner receiver (bu) REF ve optional Transfer REF destination. n explicitCount. Ordinal 0 veya arity üstü statik E_VERIFY (kaynak E_INDEX). Ordinal sırasındaki ilk slot REF olsa da ordinary durumda receiver üretilmez. Genişletilmiş ile grubunun arity ve nominal denetimi ordinal sırasıyla. Tek Liste slotu açık Liste alır, dinamik List/Result açılımı yok.

Önce callable hedef veya inner owner/child seçimi, sonra varsa external receiver ya da inner destination, sonra explicit soldan sağa. Seçim sırasında callable kimliği saklanır, nihai CALL anında aynı canlı hedef yeniden doğrulanır. CALL_INNER owner stack hücresinin sidecar'ı seçilmiş child Ref'i tutar. Writer bunu opcode 2B PREP_INNER X=child STR,Y=SIG (V→V owner, özel sidecar) ile destination/explicit değerlendirmeden önce oluşturur. Verifier bu işaretli V'yi yalnız karşılık gelen CALL_INNER operandı olarak tüketir. CALL_IMPORT link hedefi sabit olduğu için ayrı hedef hücresi taşımaz. CALL §5 tablosunun belirtilen hücrelerini tek işlemde pop eder ve Result push eder. Hata çağrı açmadan root'ları bırakır. Başka bir imzaya fallback yok.

PREP_INNER sidecar fiziksel olarak u64 child Ref handle ve u32 child origin PC, u32 reserved=0 (16 B) taşır. Diğer hücrelerde sidecar yoktur. Aynı child STR/SIG ile eşleşir, MARK_SPAN bu işaretli hücreyi değiştiremez. Kaynak gösterimi birden fazla adımı gerektirirse CALL gate hiçbirini bypass etmez.

Frame §3'teki gövdeyi korur. Parametre sidecar'da fiziksel sırada 32 B kayıt: Value (16), u32 effectiveMask, u32 PARAM index, u32 originModule, u32 originPc. Owner/receiver ve destination kayıtları da bu dizidedir. REF ve ROW değerleri callee için yeni ödünç kapsamla başlatılır, VALUE snapshot aynı tag ile. PARAM X,Y sırayla tür/mod ve rol denetler: VALUE aynen döner, REF READ normal payload snapshot, ROW READ_ROW ile öğe snapshot. Nominal REF snapshot verisi nominal kimlik yerine payload olur; ordinalin nominal tip bilgisi bağlanan slot için geçerlidir. PARAM_REF ve PARAM_ROW sadece ilgili modda kimlik/hedefi geri verir. SELF frame'in receiver Ref'ini, DESTINATION aynı dizideki destination Ref'ini verir. Native explicit_count=n; receiver/destination yoksa token=0, n=0'da explicit_args=NULL. NPM2 descriptor sırası fiziksel sırayla aynı, inner owner ordinal dışı. Native import yapısal eşleşme convention, mode, roller, nominal, arity, destination, receiver ve Result türünün tamamını karşılaştırır.

### 8.4 Canlı callable, yetki ve borrow

Callable Ref gösterdiği entity/closure, seçildiği exact route ve path üzerindeki mevcut binding ile doğrulanır. CALL_STATIC X yalnız module-local capture-free FUNC için, V'deki canlı callable Ref'in closure (module,FUNC) çifti tam X ise ve Y aynı structural imza ise çalışır. CALL_REF de canlılık, aynı binding, structural imza ve gerçek Call denetimi yapar. İç çağrıda PREP_INNER owner yolu üzerinden Inner ve çocuk kimliği seçer; CALL_INNER aynı live owner, child binding ve child Call'u yeniden denetler. Destroy geçmiş generation E_NULL. Rebind ile seçilmiş canlı hedef değişirse E_NOT_CALLABLE; başka bir alias üzerinden rebind kendi seçilmiş binding'i değiştirmediyse hedef çalışır. Taze seçim yeni hedefi kullanabilir. Slot REF üretirken yol ve bağlı entity eşini kaydeder. Çağrı gate'i Read'i Call yerine kullanmaz.

CALL_IMPORT provider ve symbol link/allowlist denetimine ek olarak host'un exact (caller module, provider, symbol) Call grant'ını ister; .nbl export global kayıt olarak canlı ve yeniden bağlanamaz, native callback kayıtları da aynı immutable link tablosundadır. Native inner için trusted host bir child closure kaydında function alanının bit31'ini işaretleyip alt 31 bitine linked native import index'i koyabilir. module import sahibidir, owner Ref aynı çağrının owner'ıyla eşleşir. Bu kodlamayı NEW veya wire FUNC üretemez. Native inner aynı child Call ve Inner gate'lerine ek exact import Call grant'ı ister; inner SIG yalnız bu bağlantı ve CALL_INNER aracılığıyla çalışır.

Callee işlemsel tavanı B = requestedMask ∩ currentPathEntityHostGrant ∩ inheritedCeiling. Ödünç çağrıda B callee lifetime'ıyla saklanır ve her kullanımda güncel grant ile yeniden kesişir. requiredRoles ⊆ B, aksi E_PERMISSION. Request Read=2 ve grant=10 → B=2. Configure isteği sonraki çağrıdan veya aggregate içinden de başarı sağlamaz. Access/Enter traversal prerequisites gerçek yolda ayrıca doğrulanır; kontroller B'ye operasyon biti eklemez. Receiver için external normal Arg isteği; inner implicit owner isteği manifestin receiver requiredRoles değeridir, exact owner ve mevcut tavanı daraltır. Destination kendi explicit Transfer isteğini taşır. ROW maskesi exact tuple policy ile ayrıca kesişir. Native token kapısı aynı lifetime ve tavanla çalışır. VALUE saf veride kimlik tavanı yok; içindeki Ref/Closure ve iç Liste/Result, paylaşım/çevrim koruyan taramayla işlenir. Aggregate slot, iç kimliklere bağımsız rol isteği aktarmadığı için iç Ref'ler ancak gerçek Access/Read kesişimiyle ödünç alınır. İç closure çevresi de aynı kontrolden geçer; tutulan yetkileri çağrı içine genişletmez.

Ödünç ömrü aktif callee frame ve yaşayan üst kaynak borrow frame'lerine bağlı, reborrow yalnız daraltır. Kapsam içi geçici Liste taşıyabilir; Bind veya payload yazma, kalıcı closure capture, callable Result ve Tut için tam erişilebilir closure/aggregate grafinde borrow escape E_PERMISSION. Tut kalıcı Ref'leri exact route ve identity ile korur, tüm taşıyıcı grafiğinde Ref tavanını Access/Read kesişimine indirir; değiştirme, Call, Enter ve diğer roller taşınmaz. Closure yakalama grafiği de aynı kurala tabidir. Kopya/attenuation/escape denetimi tamamlanmadan event veya payload yayınlanmaz. Çevrim için visited (handle, generation); kopyalamada eski→yeni eşlemesi paylaşım ve şekli korur. Native token callback dönüşünde iptal edilir. Receiver, destination, satır ve transient aggregate aynı kaçış kurallarını kullanır.

### 8.5 GC kökleri ve fiziksel kenarlar

Handle bilinen heap türü ile çözülür. Generation/tür uyuşmazsa işaretlenmez; runtime tüketimi hata verir. Tarayıcı, destroyed entity slotunun yeni generation'ını eski bir kenardan işaretlemez. Kullanılmayan alanlar ve kapasite boşluğu taranmaz. Value flags=0 için tag 5 Text, 6 Closure, 7 Vector, 8 Vector, 9 Ref, 10 Lvalue, 11 Arg kenarıdır. Tag 0..4 bitleri sayısaldır. Tag 8 flags=1 için aux 5/6/7/9 ilgili handle, aux 0..4 scalar. Diğer aux değerleri geçersiz. Boş Vector handle=0 kenarsızdır. Dahili Value tag 10/11 kullanıcı snapshot/Result/List içine giremez.

| Heap veya kök taşıyıcı | Canlı Handle kenarları | Handle olmayan alanlar |
| --- | --- | --- |
| Text / Vector | Text yok; Vector canlı Value öğeleri | byte/length, pad |
| Entity / binding map | payload Value, childrenMap, closure; map initialized Ref bağları | type, ceiling, symbol, bitmap, sayaç |
| Ref / Path | entity, route; Path parent (varsa), root anchor | policyId, mask, borrow ID, symbol |
| RootAnchor | lexical veya module Env, dış kök için gerçek entity | kind ve host policy index |
| Env / Closure | Env parent ve initialized Value; Closure lexicalEnv ve owner Ref | slot count, bitmap, module/FUNC/import index |
| Lvalue / Arg | locator owner Env/Ref ve route; Arg operand Value | index, koordinat, PC/module, mask, lifetime |
| Tut event / view | contribution Value, canlı event handle dizileri | invocation, sequence, iteration, view length |
| Frame / operand | Env, receiver, param Value dizisi, local kökleri, outgoing/incoming view, operand Value ve PREP_INNER child sidecar | bütün frame ID/sayaç/PC'ler ve origin/slot metadata |
| Modül / host | global Env, loaded const Text/Vector değerleri, yayımlanmış root Result; host registry'nin canlı kök anchor'ları | module index/manifest ve host opaque kimlik |
| Native active + staged | token table Value ve row Lvalue, overlay owner/route ve staged replacement Value, queued event, iki view reservation, result | token ID, işlem/sıra, span ve tuple sayıları |
| Shadow roots | allocation sınırında C temp Value ve typed managed handle, geçici yeni vec/env/event | C pointer değeri tek başına kök sayılmaz |

RootAnchor gövde 16 B: u64 target, u32 kind (0 lexical Env, 1 global Env, 2 host Entity), u32 policy index (NONE lexical/module). Path root anchor zorunlu, parent ilk segmentte 0. Child map yatay slotları source sıra ile taranmak zorunda değildir; initialized sınırı kullanılır. Frame param/operand buffer'larının ayrı yönetilen storage'ı var ise frame referansı da köktür. Journal ve partially-built object yalnız initialized sınırına kadar taranır, commit/discard bitince staging kökleri bırakılır. Worklist iteratif, mark generation ve tür doğrulanmış canlı slot başına bir kez. OOM retry öncesi temporaries shadow-root'lar, tekrar hatada journal/event yayınlanmaz. Tut projection ve escape kontrolü de GC ile aynı typed kenar dizisini temel alır; visited ve worklist scratch budget'a dahildir.

| Zorunlu yaşam döngüsü oracle'ı | Beklenti |
| --- | --- |
| İkinci arg allocation'ında zorla GC | İlk Arg, iç snapshot Ref/route ve PREP_INNER child canlı |
| Singleton Result aux=5/9 ve aux=1 | Text/Ref hayatta, aynı sayısal bits başka handle'ı işaretlemez |
| ROW_TARGET sonrası RHS allocation | Owner, exact route ve tuple canlı; bounds commit öncesi tekrar |
| Native staged replace + emit sonrası zorla GC ve commit | Yeni Value, overlay ve tek shared event doğru; iki view aynı event ID |
| Aynı aşamada OOM/discard | Eski payload ve view uzunlukları değişmez, staging kökleri bırakılır |
| Aggregate çevrimi ve geçersiz generation | Sonlu tarama, ödünç kaçış E_PERMISSION, yeni slot generation yanlış işaretlenmez |


## 9. Golden wire ve negatifler

Tüm hexdump ofsetleri hex, her bayt eksiksiz. Bunlar tasarım vektörüdür, üretim loader çıktısı değildir.

### APP, kaynak 19 tut.

Dosya 744 B. Section 1→13 decimal offset dizisi 464, 496, 512, 528, 528, 552, 592, 640, 648, 744, 744, 744, 744.

~~~text
0000  4e 41 50 50 01 00 01 00 30 00 00 00 0d 00 00 00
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
0000  4e 4e 42 4c 01 00 01 00 30 00 00 00 0d 00 00 00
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

### İmzalı slot kayıtları ve Native eşleri

Aşağıdaki section parçaları §4 formatındadır. TYPE index→kind: 0 INT (1), 1 TEXT (5), 2 RESULT (8), 3 sys:ekran (9), 4 sys:konsol (9). Örnek çağrı sırası FUNC/imza 0 f, 1 row, 2 writelocal, 3 yazdır. NPM2 callback export index'leri de bu örnekte 0–3'tür.

| SIG | Mantıksal slotlar | Frame / Native taşıyıcısı |
| --- | --- | --- |
| 0 F(INT,INT) | 1 ve 2 VALUE Configure | explicit[0]=10, explicit[1]=20; receiver=destination=0 |
| 1 row(INT) | 1 ROW Configure+Row | explicit[0]=exact locator [2]; receiver=destination=0 |
| 2 writelocal | 1 destination, 2 ve 3 explicit | receiver=Ekran Access, destination=Konsol Transfer, explicit 10,20 |
| 3 yazdır(Konsol,Yazı) | 1 Konsol Transfer, 2 Yazı Configure | receiver=Konsol, destination=0, explicit[0]=Yazı |


**Başarı oracle’ı (SIG[3]).** Canlı bağ ve Call yetkisi doğrulanmış module-level capture-free yazdır callable’ı closure.owner=0 ile çağrılır. Ayrı receiver slotu Transfer yetkili canlı Konsol Ref’ini, tek explicit slot Configure koşulunu sağlayan TEXT değerini taşır. Çağrı kabul edilir. SELF ve ordinal 1 aynı doğrulanmış borrowed receiver’a bağlanır. Ordinal 2 TEXT değerine bağlanır. closure.owner=0 bu external çağrıda E_CONTEXT üretmez.

PARAM (9 × 16 B)

~~~text
0000  00 00 00 00 08 00 00 00 00 00 00 00 00 00 00 00
0010  00 00 00 00 08 00 00 00 00 00 00 00 00 00 00 00
0020  00 00 00 00 08 02 00 00 02 00 00 00 00 00 00 00
0030  00 00 00 00 08 00 00 00 00 00 00 00 00 00 00 00
0040  00 00 00 00 08 00 00 00 00 00 00 00 00 00 00 00
0050  03 00 00 00 01 00 00 00 01 00 00 00 00 00 00 00
0060  04 00 00 00 04 00 00 00 01 00 00 00 00 00 00 00
0070  01 00 00 00 08 00 00 00 00 00 00 00 00 00 00 00
0080  04 00 00 00 04 00 00 00 01 00 00 00 00 00 00 00
~~~

SIG (4 × 24 B)

~~~text
0000  00 00 00 00 02 00 00 00 ff ff ff ff ff ff ff ff
0010  02 00 00 00 00 00 00 00 02 00 00 00 01 00 00 00
0020  ff ff ff ff ff ff ff ff 02 00 00 00 00 00 00 00
0030  03 00 00 00 02 00 00 00 06 00 00 00 05 00 00 00
0040  02 00 00 00 02 00 00 00 07 00 00 00 01 00 00 00
0050  ff ff ff ff 08 00 00 00 02 00 00 00 01 00 00 00
~~~

NPM2 manifest (demo)

~~~text
0000  4e 50 4d 32 16 01 00 00 04 00 00 00 04 00 00 00
0010  64 65 6d 6f 01 00 00 00 66 02 00 00 00 00 00 00
0020  00 08 00 00 00 01 00 00 00 08 00 00 00 00 00 00
0030  00 00 00 00 00 01 00 00 00 08 00 00 00 00 00 00
0040  00 00 00 00 00 03 00 00 00 72 6f 77 01 00 00 00
0050  00 00 00 00 08 00 00 00 01 00 00 00 08 02 00 00
0060  02 00 00 00 00 00 00 00 0a 00 00 00 77 72 69 74
0070  65 6c 6f 63 61 6c 02 00 00 00 0b 00 00 00 08 00
0080  00 00 09 00 00 00 01 00 00 00 01 00 00 00 09 00
0090  00 00 73 79 73 3a 65 6b 72 61 6e 09 00 00 00 04
00a0  00 00 00 01 00 00 00 0a 00 00 00 73 79 73 3a 6b
00b0  6f 6e 73 6f 6c 01 00 00 00 08 00 00 00 00 00 00
00c0  00 00 00 00 00 01 00 00 00 08 00 00 00 00 00 00
00d0  00 00 00 00 00 07 00 00 00 79 61 7a 64 c4 b1 72
00e0  01 00 00 00 06 00 00 00 08 00 00 00 09 00 00 00
00f0  04 00 00 00 01 00 00 00 0a 00 00 00 73 79 73 3a
0100  6b 6f 6e 73 6f 6c 05 00 00 00 08 00 00 00 00 00
0110  00 00 00 00 00 00
~~~

### Satır aktarımı ve negatif doğrulama

Aşağıdaki bağımsız CODE parçalarında stack başta [callable Ref, owner Ref, INT 2]. Koordinat marker PC 13, rol marker PC 15 (PC 14 MAP aynı rol span’ını gösterir). X=1 tek boyut. CALL_STATIC FUNC 1, SIG 1. Callee ilk ordinali PARAM 1,8 ile scalar olarak okuyabilir, PARAM_ROW 1 ve REPLACE ile aynı locator'a yazabilir. Native callback 1 eşdeğer row_read(8)/row_replace yapar. Owner payload [10,20], geçerli grant 520 ve alternatif RHS yoksa okuma 20; replace 30 sonrası owner [10,30] ve önceki snapshot [10,20].

~~~text
PC 13  1f 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
PC 14  13 00 00 00 01 00 00 00 00 00 00 00 00 00 00 00
PC 15  1f 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
PC 16  27 00 00 00 08 02 00 00 00 00 00 00 00 00 00 00
PC 17  40 00 00 00 01 00 00 00 01 00 00 00 00 00 00 00
~~~

Genişletilmiş scalar örnekleri: CHAR U+1F642 CONST kaydı (12 B) `04 00 00 00 04 00 00 00 42 f6 01 00`. TEXT iç NUL için STR[0] `03 00 00 00 61 00 62`, CONST kaydı `05 00 00 00 04 00 00 00 00 00 00 00`. C text length=3; C string sonlandırıcı araması yapılmaz.

| Değişiklik / durum | Beklenen ilk sonuç |
| --- | --- |
| APP byte 0006 → 00 | Eski minor, E_FORMAT |
| PARAM[2]+8 → 03 00 00 00 | Bilinmeyen mod, E_FORMAT |
| PARAM[8] REF→VALUE | Nominal VALUE yasak, E_FORMAT |
| SIG[3]+8 → 08 00 00 00 | External destination yasak, E_FORMAT |
| SIG[3] arity=2, ordinal 3 | E_VERIFY (wire), E_INDEX (kaynak) |
| NPM2 magic son byte 31 | E_LINK |
| NPM2 row nominal descriptor uzunluğu değişir veya mode 0 olur | E_LINK |
| PC 16 opcode → 17 MAKE_ARG | Lrow bir V değil, E_VERIFY |
| Host grant 8, row mask 520 | E_PERMISSION, rol PC 15 |
| Owner Destroy veya aynı slot farklı owner'a Bind | E_NULL, rol PC 15 |
| Başka işlem owner'ı [10] yapar, sonra replace | E_INDEX, koordinat PC 13; payload ve event değişmez |
| Statik hedef yıkılır veya exact slot başka callable'a bağlanır | E_NULL veya E_NOT_CALLABLE; eski FUNC çalışmaz |
| Başka alias yeniden bağlanır, callable'ın kendi yolu canlı | Aynı kimlikle çağrı, exact Call grant ayrıca gerekli |
| grant 10, istek 2, sonradan Configure | B=2, E_PERMISSION; reborrow/List/Result bunu yükseltemez |
| Nested Liste içindeki borrowed Ref ile kalıcı Bind/Tut | E_PERMISSION; event veya binding yayınlanmaz |
