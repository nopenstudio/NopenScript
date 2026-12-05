# v6.0 geçiş ve fiziksel etki kaydı

Belge başlangıcı main `14db51edf787a446a0cf19d57f5aa351fcf101c5`. Kabul edilen v0.5.1 Parser girdisi PR #30, `a72dc5d952c28fdc90f972c4632ad0fe9d14ca17`. Ana dalın 230 kayıtlı corpus’u ile Parser kabulündeki 231 kayıtlı corpus aynı checkpoint değildir. Analiz 231 kayıtlı kabul edilen sürümü kullanır. Ana dalın veya PR #30’un dosyaları bu teslimde taşınmaz ya da düzenlenmez. [Parser yönetim kabulü](https://github.com/nopenstudio/NopenScript/pull/30#issuecomment-7443485675)

## Bileşen geçişi

| Bileşen ve kesin kaynak | Yeniden kullanım | v6.0 değişikliği ve uygulama kapısı |
| --- | --- | --- |
| Lexer `Compiler/Syntax/SourceText.cs`, `Unicode15.cs`, `Lexer.cs`, `SyntaxToken.cs` | UTF-8, BOM, CRLF, raw byte/scalar, Unicode15 Türkçe/NFC, Macro, literaller, sınır kontrollü Byte, SubscriptDigits, nokta | Açık source mode. v6.0’da `IsApostropheBoundary` ve Apostrophe role token yolu kapalı. ASCII tek tırnak literal yoluna gider, sağ tırnak dışarıda E_TAG. Türleşmiş literal ve eski Lexer kanıtı ayrı doğrulanır. Ayrık/ekli roller, lexical token sınıfı olarak rezerve edilmez. |
| Parser ve AST `Compiler/Syntax/Parser.cs`, `ParserSyntax.cs` (R3) | Root/body/declaration, operator precedence, balanced selector, request/owner/destination, TerminalSplits, exact spans, koşul/Tut | `ParseName` ve `AddWordCandidates`, `ParseRole`, `IsParameterAccess`, `HasLeadingSplit`, `ParseInvocationTail`, `TerminalSplits` ve scope/qualified yüzeyleri dört düzeni projekte etmeli. SuffixCandidate yalnız apostrof alanına veya bitişik sona bağlı değildir. Operand/rol aralığı ayrılır. Bounded states ve P1 projeksiyon güvenliği korunur. R3 parser yaması yeni sözdizimini çalıştırmış sayılmaz. |
| Binder (gelecek) | Fiziksel ordinal, effect ve grant sözleşmesi | Görünür scope snapshot, import/alias/NFC çakışma indeksi, kullanım bağlamı ve statik imza, tekilleştirme, deterministik E_AMBIG ve yetkiden bağımsız çatışma. Scope, exact path, role ve typed signature için testler. E_OPERATOR_CONFLICT emit öncesidir. |
| IR/emitter (gelecek) | Seçili Access/CallInner/Call/Read/row IR lowering ve deterministic wire profili | Spelling/yerleşim operasyon kimliğine girmez. Role/operand/path/koordinat kaynak aralıkları kalır. İşlem ve argüman sırası, effect, canlı kimlik ve stage tanı eşdeğerliği ispatlanır. Four-way normalized IR karşılaştırması, MAP ayrımı ve eski fixture doğrulama gerekli. |
| Runtime/host/Native (gelecek) | Abi v1.1 R2 Value/route/grant/borrow/GC/journal/Tut modeli, link sidecar | Source veya Türkçe ek çözümleme yok. Zorunlu Runtime-managed .app launch ve sürümlü modül çözümleme host kapısı. Gömülü yürütme aynı kontrolleri uygular. Yeni native backend, Engine bridge ve .hardapp sürümü ayrı onay. |
| Golden Runner ve adaptörler `Tests/Golden/run.mjs`, `LexerAdapter`, `ParserAdapter` | Byte fixture/hash, actual producing stage, P1 unsupported, exact span ve terminal split modeli | Kaynak modunu pinle. v6.0 corpus ayrı kabul ve çalışabilen üretim adaptörü gerektirir. v0.5.1 R3 15/15 parser, 16 yerel grup, historical Lexer 1/1 kendi profiline ait. Çalıştırılmamış yük ve semantik vakalar pending. |

## ABI v1.1 R2 etkisi, kesin alanlar

| Fiziksel alan | v6.0 aday kararı ve gerekçe |
| --- | --- |
| Header, directory, version | NAPP/NNBL, major 1 minor 1, 48 B ve 13 bölüm aynı. Dil 6.0 dış build metadata’dır. Paket major/minor alanına yazılmaz. |
| STR, TYPE, CONST | Canonical module/name ve nominal tuple, scalar UTF-8, uzunluklu NUL, signed64/binary64/Byte/CHAR ve explicit Liste şekli korunur. Operatör spelling’in kendisi runtime ad veya constant olmaz. |
| PARAM, SIG, FUNC | PARAM VALUE/REF/ROW, requiredRoles, SIG ordinary/external/inner ve receiver/destination/explicit slot ayrımı aynı. Ordinal aynı. FUNC lexical capture, entry ve export kimliği korunur. |
| CODE ve verifier | 05 GLOBAL, 06 SLOT_REF, 08 BIND, 09 CHILD, 0B HOST_REF, 0C READ, 0D SELF, 0E PARAM, 0F DESTINATION aynı. 12 SELECT, 13 ROW_TARGET, 14 REPLACE, 15 DESTROY, 16 CLEAR_ROW, 17 MAKE_ARG, 27–2B ROW/PARAM/PREP_INNER aynı. 20–26 sayısal/boolean, 30–34 akış/Tut, 40–43 çağrı opcode’ları ve stack contract aynı. Prefix yeni bir opcode veya effect bitine dönüşmez. |
| SOURCE, MAP, MARK_SPAN | 8 B SOURCE, 32 B MAP, PC/offset/scalar kolon alanları aynı. Farklı yazımda MAP baytı değişebilir. MARK_SPAN ve locator sidecar doğru operand/koordinat/rol PC’lerini korur. Source compiler tanısının related spans listesi wire’a eklenmez. |
| IMPORT, EXPORT, GLOBAL, POLICY_REQUEST | Provider allowlist, exact canonical module:symbol, signature, immutable link ve runtime Call denetimi korunur. POLICY_REQUEST hak üretmez. Kaynak görünürlük ve ad/operator collision Compiler/import manifestinde çözülür. GLOBAL locator tipi değişmez. |
| Role, identity ve lifetime | Access, Read, Transfer, Configure, Enter, Inner, Call, Bind, Destroy, Row bitleri aynen. Frame/sidecar, generation, nonmoving GC kök/kenar, borrow kesişimi, revalidation ve Tut attenuation değişmez. |
| Native NPM2 | Flag 0/6/10/11, result kind, slot sırası, opaque token, row API, latched failure/journal korunur. x64 np_call 48 B, np_api 152 B, np_export 16 B, np_module 40 B aynı. Native status koduna source E_OPERATOR_CONFLICT eklenmez. |
| Uyumluluk ve matrisi | 744 B APP, 632 B NBL, PARAM/SIG/CODE fragmentleri ve NPM2 manifest aynı tarihsel dosyalar. Tam yükleme/binding ve bytecode doğrulama güvenilirliğinin yeniden kabulü uygulama sonrasında. Geçiş bu baytların v6.0 compiler tarafından yeniden üretildiğini iddia etmez. |

Fiziksel değişiklik gerektirebilecek sınırlar ayrı backlog’dadır. Runtime’a yeni package provenance veya enforceable capability metadata gerekirse layout’u reserved alana sessizce sokma. Ayrı sürüm, yeni test vektörleri, downgrade/upgrade ve mixed-provider negatifleri gerekir. v6.0 source mode’da eski doğrulanmış provider yalnız aynı contract ve policy sağlandığında kullanılabilir. Yükleyici önceki kaynak dilin tanınmasını garanti etmez. NS-PERF-001’deki opt-in iyileştirmeler ABI’yi değiştirecekse bağımsız kapı açılır.

## Corpus geçişi

[231 kayıt eşlemesi](../../Tests/Golden/v6.0/migration.json) kabul SHA’sını ve tarihsel corpus SHA-256’yı pinler. Retained gözlem sözleşmesinin v6.0’da yine beklenmesi, migrated kaynak/fixture veya span yeniden kurulması, superseded eski syntax’a özgü beklentinin v6.0’daki karşılığına değiştirilmesi anlamındadır. Her satır R3 ID ve stage ile yükümlülük taşır. Kaynak değiştiren satırlarda ham eski aralık yeniden kullanılmaz. Yeni [aday vektörler](../../Tests/Golden/v6.0/candidates.json) aynı pakette ayrı ve pending. Beklenen sonuç prototip veya üretim çalıştırması değildir. Gramere bakarak semantik, GC, Native ya da performance PASS verilmez.

Geçiş kabulü, Lexer/Parser adaylarıyla birlikte v6.0 Binder, IR kaynak haritaları, v1.1 R2 reader, host capabilities ve performance kanıtlarını ayrı toplar. ROOT gerektiren uygulama kararları `.hardapp`, GPU kaynak yönetimi, kernel/OS teknik seçimleri ve paket provenance genişletmesidir. Bu belge onlara uygulama yetkisi vermez.

## Belge doğrulaması

- EBNF, ana belgedeki fenced blokla bayt düzeyinde aynı. Katalogdaki her terminal gramerde var ve her gramer terminali katalogda tanımlı.
- Lark 1.2.2 Earley ile 46 sabit, çözümlenmiş terminal dizisi doğrulandı. 40 kabul ve 6 ret beklendiği gibi çıktı. İlgili alanlar `candidates.json` içindeki `grammar.resolved` ve `grammar.accepted`. Lark’a verilen dil, kaynak metin değil bu terminal dizileridir.
- 24 yüzey vektöründe UTF-8 byte/scalar aralıkları, kanonik hedef/rol maskesi ve dört biçim grupları doğrulandı. Sonlu ad çiftleri üzerinde Unicode/Türkçe bileşim, prefix/postfix, iki bildirim sırası, tek başına Araba ve çoklu ayrışım ilişkisi kontrol edildi. Bu, tüm Unicode veya gerçek Binder kanıtı değildir.
- Kabul edilen R3 corpus’u `git show a72dc5d952c28fdc90f972c4632ad0fe9d14ca17:Tests/Golden/corpus.json` ile okunur. Eşleme aynı sırada 231 farklı kimlik ve stage içerir. 201 retained, 27 migrated, 3 superseded. 61 yeni vektör pending. Corpus ve runtime yükleme kanıtları değiştirilmedi.

Lark doğrulamasında `grammar.ebnf` yüklenip `%import common.WS` ve `%ignore WS` eklenir, `Lark(grammar, parser="earley", lexer="dynamic_complete", ambiguity="explicit", start="program")` oluşturulur. Her fixture’ın `grammar.resolved` alanı parse edilir. `UnexpectedInput` ret sayılır. Başka bir hata test verisi veya araç hatasıdır. Bu işlem source Lexer, Binder ve Runtime uygulamaz.

Gerekli sonraki kabul kanıtı gerçek v6.0 üretim katmanları üzerinden ayrı alınır. Dört biçimin normalize AST ve IR eşdeğerliği ile farklı provenance, declaration-stage collision, grants, ikili uyumluluk ve performans ölçümleri beklemededir.
