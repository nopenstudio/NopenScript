# NS-006-A | C# Lexer, kaynak haritası ve test sınırı

Başlangıç main: 37595bef16cdb4a4999629856b47a0677b2184ea. Dal: work/ns-006-a-lexer. Kaynak önceliği: [iş emri](https://github.com/nopenstudio/NopenScript/issues/8#issuecomment-7432259172), [ADDENDUM-015](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-7432249910), [v0.4 exact HEAD](https://github.com/nopenstudio/NopenScript/blob/fdb71858938fc7ece524b26f050891981a4465ca/Specifications/NS-003-SOZ-DIZIMI-v0.4.md) ve [REVIEW-004](https://github.com/nopenstudio/NopenScript/pull/22#issuecomment-7432218182). #5 normatif freeze açık. Parser/binder, #6 fiziksel ABI, #7 tam golden corpus ve Runtime ayrı iş emirlerine bağlı.

## Üretim API ve kararlar

| İş | Sözleşme |
| --- | --- |
| Kaynak | SourceText.FromUtf8 bayt bloğunu sahiplenilen kopyaya alır ve katı UTF-8 doğrular. E_UTF8 orijinal ilk bozuk dizinin sıfır tabanlı bayt aralığını taşır. LF, CR ve CRLF bir satır adımı. Başlangıç BOM üç bayt olarak konuma dahil, sütuna dahil değil. Başka U+FEFF literal dışında, yorum dahil, üç baytlık E_TAG tanısı verir. Literal içindeki U+FEFF veri olarak korunur. |
| Konum | SourcePosition bayt sıfır tabanlı, satır ve scalar sütunu bir tabanlı. Span yarı açık. Lexer her tokenın konumunu tek geçişte hesaplar. GetPosition isteğe bağlı satır başlangıcı tablosu ile scalar sınırını çözer. CRLF'nin LF baytına özel sorgu önceki satırın sonunu verir, tarayıcı CRLF sonunda sonraki satıra geçer. |
| Tokenlar | Lexer.ReadNext akışlıdır ve EOF sabittir. Lexer.Lex immutable token dizisi döndürür. GetText(span) orijinal yazımı, CanonicalName bağımsız isim adayını verir. // yorumları trivia. Macro Name tek token; bir veya daha çok sözcük, yalnız ASCII boşluk ve yatay sekme iç ayırıcıdır, bir boşluğa iner. NBSP, iç satır kırılması, boş ad veya kenar boşluğu E_TAG. |
| Unicode | Harf, devam (Letter/Mark/Nd) ve basit küçük harf dönüşümü UnicodeData 15.0.0 tablosundan. Türkçe I→ı, İ→i açık eşleme. NFKC kullanılmaz. NFC platform normalizer'ı kullanır, yalnız pinli repertuardaki token girdilerinde Unicode normalizasyon kararlılığına dayanır. Non-ASCII isimlerden önce Türkçe I+U+0307 bileşimi ve Unicode 15.0 ile atanan U+10EFD karakterinin combining class sıralaması platform üzerinde sınanır. Bu sınamaları karşılayamayan host non-ASCII isim normalizasyonunda PlatformNotSupportedException verir. Tablo sürümü pinlidir; platformun tüm NFC matrisi bu iki sentinel ile sertifikalanmaz. Hoş görülen repertoire host kategori sürümüne bağlı değildir. Macro/isimde _ ve ₀–₉ ayrı sınırlardır. |
| Sabitler | Byte, Integer, Decimal, Character ve Text ayrı. Sayısal büyüklük orijinal lexeme'de saklanır, lexer sayıya çevirmez. LiteralSyntax bağımsız ham yazımı, türü ve span'ı korur. Character tam bir scalar. Text/Char gerçek U+0000 değerlerini uzunluklu string olarak korur. Literal dışında, yorum dahil, U+0000 E_TAG. Byte 0x ve tam iki ASCII hex hane. Ardışık üçüncü hex yalnız tek başına a/A/e/E isim adayıysa ayrılır. Sonraki scalar yoksa veya pinli ismin devam karakteri değilse bu aday tek başınadır. Örnek 0x14a, 0x14e, 0xFFa ve 0x14A. sonuçta Byte ile ayrı Identifier ve bitişik özgün span verir. Aksi fazla hex E_LITERAL (0xAA3, 0x14abc, 0x14e𐐀). Hex dışı bitişik isim 0xAAg örneğindeki gibi ayrı kalır. Lexical ayrım rol/izin veya program geçerliliği kararı vermez. |
| Sözdizimi sınırı | Ondalık ancak iki ASCII rakam dizisinin arasındaki bitişik nokta. Sona gelen nokta, ordinal veya qualified ad yakınlıkları aynı Dot token ve byte konumlarıyla taşınır. İsimden sonra bitişik ASCII/sağ apostrof ayrı token. F'mek → Identifier/Apostrophe/Identifier; Fmek tek Identifier. Açık ekin rolü, yazımın bölünmesi ve arity parser/binder'a aittir. Üretim lexer A(1) ve A[1] ayraçlarını tanır; bunların eski postfix selector olarak kabulü bu katmanda gerçekleşmez. ; E_TAG. ASCII _ ve Unicode subscript digits bağımsız tokenlar. |
| Kapsam | Program.cs CLI sözleşmesi korunur. Minimal immutable SyntaxNode/LiteralSyntax ve token API, ilerideki parser tüketicisine hazırdır. IR, bytecode, rol veya değer değerlendirme altyapısı bu teslimde yoktur. |

Unicode verisi: [UnicodeData.txt 15.0.0](https://www.unicode.org/Public/15.0.0/ucd/UnicodeData.txt), SHA-256 806e9aed65037197f1ec85e12be6e8cd870fc5608b4de0fffd990f689f376a73. First/Last aralıkları dahil kategori sütunundan bitişik aralıklar birleştirildi. Simple_Lowercase_Mapping sütunundan bitişik ve aynı farkı taşıyan kod noktaları tek aralık. Lisans Compiler/Syntax/Unicode-LICENSE.txt. Tam bağlamsal Unicode case-folding hedeflenmedi. Bu teknik seçim lexer'ın isim adayı üretimiyle sınırlıdır.

## Legacy uyarlama

[Arşiv Pointer](https://github.com/nopenstudio/NopenScript/blob/5cc687c0bc95c0519e6e9381057875f96c0f9e8b/Legacy/v0.6.0/NopenLexer.cs#L27) sayısal durum ve tırnak ayırıcı çekirdeğini tek ileri işaretçiyle yürütür. Bu algoritmik yapı ReadNumber/ReadQuoted ve tek scanner cursor ile uyarlandı. Eski Etken önek taraması her adımda kayıtları gezer ve source lexer'ı isim tablosuna bağlar. Yeni scanner bu taramayı kaldırır. Unicode sınıfları sabit tablo araması, EOF güvenli lookahead, tırnaklar span ve tek geçişli kaçış toplama. Eski NopenNode int/float/char ve mutable runtime veri alanları lexer'a alınmadı. [NS-002 matrisi](../Audit/NS-002/REUSE-MATRIX.md). Legacy aynı sözleşmede bir lexer baseline'ı olmadığı için hız farkı ölçülmedi.

## REVIEW-004 / ADDENDUM-015 golden devri

| Bulgu | Bu işte kabul | Sonraki üretim golden |
| --- | --- | --- |
| A — İç çağrı açık argümanları | 10 ve 11 orijinal farklı LiteralSyntax; virgül, apostrof, grup ve alıcı tokenları | Tam AST/IR argument list, ayrı destination, (Panel)i izin ret/kabul, sıralı imza; parser/binder. |
| B — Statik parametre türleri | Byte/INT ve CHAR/TEXT ayrı, ordinal nokta konumu kayıpsız | ParameterRead/Configure primary, immutable snapshot, borrowed RHS kaçışının reddi, Yazı→INT ret; binder ve #6. |
| C — İmza ve açık çağrı | () ve {} ayrıdır, F'mek/F'mak ve bitişik isim korunur | Sıfır arity signature veya NESNE ayrımı, F. / operand F / F'mek, CallInner destination+çok argüman; parser/binder. |
| D — Min, NUL, scope, NULL | Min büyüklüğü + Minus + selector kayıpsız, U+0000 length-aware, bozuk UTF-8 ve ikinci operatör konumu | Unary-postfix önceliği ve range tanısı, sibling gölgeleme, owner/alias/NULL, nested Tut dynamic parent, aynı katkıyı iki defa yaymama ve güvenli dinamik duruş; parser/binder/#6/C golden. |

## Tekrar

    dotnet run -c Release --project Tests/Lexer -- --benchmark
    bash Tests/smoke-compiler.sh
    bash Tests/smoke-runtime.sh

C# conformance executable doğrudan production projeye referans verir ve her başarısızlıkta sıfır dışı çıkar. Sabit seed 602411, 800 rastgele bayt ve 800 sözlüksel örnek için ikişer deterministik çalışma. Uzun örnek 131.072 karakter ad/büyüklük, 262.144 scalar literal ve 20.000 belirsiz yazım tekrarı. Benchmark Release, hazırlanmış SourceText üstünde akışlı ReadNext, 3 warmup / 9 tekrar medyanı, thread tahsis ölçümü. UTF-8 hazırlama, token arşivleme, parser ve CLI bu ölçüme dahil değil. Yerel stdout Tests/Lexer/local-verification.txt. CI sonucu yerel sonuçtan bağımsızdır.


## NS-006-A-R1 denetim kapanışı

Başlangıç 4c59c68c0a8b9dfcb04b6986b453071e8d31316d. [Yönetim emri](https://github.com/nopenstudio/NopenScript/issues/8#issuecomment-7432575717) · [Bağımsız denetim](https://github.com/nopenstudio/NopenScript/pull/26#issuecomment-7432516302)

| Denetim | Yerel disposition |
| --- | --- |
| A Byte + ek | PASS. Bitişik tek a/e, ASCII case, EOF, nokta/virgül, trivia ve hex dışı ad; üç ve daha fazla hex, kesik Byte, mark/rakam/supplementary ile devam eden aday ret. |
| B BOM | PASS. Başlangıç BOM sayılmaz, sonraki BOM yorum ve normal kaynakta E_TAG; Text/Char içinde aynen veri. |
| C Unicode/NFC | PASS, çalışan Linux .NET 10 / ICU 76 ortamında U+10EFD combining order ve eşdeğer yazım. Üç pinli Unicode tablosu değişmedi. Başka host doğrulaması açık. |
| §5 oracle | PASS. Bozuk UTF-8 dizi genişlikleri ve offsetleri, BOM/supplementary/CRLF haritası, scalar içi byte retleri, kaçış/NUL/EOF, Macro NBSP, nested index, decimal/ordinal/qualified ve explicit-call token yüzeyi. Parser/role kabulü gelecekteki golden. |
| C GetPosition maliyeti | Ölçüldü. Lazy satır tablosundan sonra bütün tek satır için byte öneki taraması rastgele offset sorgularını büyütür. Normal lexer uniform scan sırasında bu API'yi çağırmaz. Tüketici token üzerindeki Start/End span'ı kullanır; keyfi yinelenen sorgu hot path olursa seyrek scalar checkpoint ayrı değişikliktir. Bu işte mimari maliyet eklenmedi. |

Performans, önceden hazırlanmış SourceText üstünde scan ve her denemede FromUtf8 + tam token biriktiren full yolu ayrı ölçer. Her 1/2/4/8 MiB girdi ASCII, Unicode ve uzun malformed EOF karışımıyla ayrı süreçte sınanır. Median üç ölçüm, küçük girdide üç warmup. Managed B thread tahsisi medyanı, peak-RSS işletim sisteminin tüm benchmark süreci için high-water değeri. Malformed full Lex hata anında prefix tokenları dışarı dönmediği için çıktıdaki -1 gösterimi token sayısı değildir. Map ölçümünde satır başlangıcı tablosu önceden hazırlanır, 128 sabit seed sorgunun konumları doğrulanır. Sözleşme normal taramada ileri cursor; mutlak throughput hedefi ya da her adversarial Unicode normalizasyonu için lineer süre iddiası yoktur.

    dotnet build Tests/Lexer -c Release
    dotnet Tests/Lexer/bin/Release/net10.0/Nopen.Lexer.Tests.dll --scale full unicode 8
    dotnet Tests/Lexer/bin/Release/net10.0/Nopen.Lexer.Tests.dll --scale scan malformed 8
    dotnet Tests/Lexer/bin/Release/net10.0/Nopen.Lexer.Tests.dll --scale map line 8

Tam çıktı [local-verification-r1.txt](../Tests/Lexer/local-verification-r1.txt). CI, bağımsız denetçi ortamı ve parser/ABI/Runtime gate'leri bu yerel kanıtın dışındadır.
