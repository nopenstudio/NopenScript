# NS-006-A | C# Lexer, kaynak haritası ve test sınırı

Başlangıç main: 37595bef16cdb4a4999629856b47a0677b2184ea. Dal: work/ns-006-a-lexer. Kaynak önceliği: [iş emri](https://github.com/nopenstudio/NopenScript/issues/8#issuecomment-7432259172), [ADDENDUM-015](https://github.com/nopenstudio/NopenScript/issues/5#issuecomment-7432249910), [v0.4 exact HEAD](https://github.com/nopenstudio/NopenScript/blob/fdb71858938fc7ece524b26f050891981a4465ca/Specifications/NS-003-SOZ-DIZIMI-v0.4.md) ve [REVIEW-004](https://github.com/nopenstudio/NopenScript/pull/22#issuecomment-7432218182). #5 normatif freeze açık. Parser/binder, #6 fiziksel ABI, #7 tam golden corpus ve Runtime ayrı iş emirlerine bağlı.

## Üretim API ve kararlar

| İş | Sözleşme |
| --- | --- |
| Kaynak | SourceText.FromUtf8 bayt bloğunu sahiplenilen kopyaya alır ve katı UTF-8 doğrular. E_UTF8 orijinal ilk bozuk dizinin sıfır tabanlı bayt aralığını taşır. LF, CR ve CRLF bir satır adımı. Başlangıç BOM üç bayt olarak konuma dahil, sütuna dahil değil. Başka BOM literal dışında kaynak karakteri olarak tanılanır. |
| Konum | SourcePosition bayt sıfır tabanlı, satır ve scalar sütunu bir tabanlı. Span yarı açık. Lexer her tokenın konumunu tek geçişte hesaplar. GetPosition isteğe bağlı satır başlangıcı tablosu ile scalar sınırını çözer. CRLF'nin LF baytına özel sorgu önceki satırın sonunu verir, tarayıcı CRLF sonunda sonraki satıra geçer. |
| Tokenlar | Lexer.ReadNext akışlıdır ve EOF sabittir. Lexer.Lex immutable token dizisi döndürür. GetText(span) orijinal yazımı, CanonicalName bağımsız isim adayını verir. // yorumları trivia. Macro Name tek token; bir veya daha çok sözcük, iç boşluk/sekme tek boşluğa iner. İç satır kırılması, boş ad veya kenar boşluğu E_TAG. |
| Unicode | Harf, devam (Letter/Mark/Nd) ve basit küçük harf dönüşümü UnicodeData 15.0.0 tablosundan. Türkçe I→ı, İ→i açık eşleme. NFKC kullanılmaz. NFC platform normalizer'ı kullanır, yalnız pinli repertuardaki token girdilerinde Unicode normalizasyon kararlılığına dayanır. Non-ASCII isimlerde NFC desteği ayrıca sınanır. Hoş görülen repertoire host kategori sürümüne bağlı değildir. Macro/isimde _ ve ₀–₉ ayrı sınırlardır. |
| Sabitler | Byte, Integer, Decimal, Character ve Text ayrı. Sayısal büyüklük orijinal lexeme'de saklanır, lexer sayıya çevirmez. LiteralSyntax bağımsız ham yazımı, türü ve span'ı korur. Character tam bir scalar. Text/Char gerçek U+0000 değerlerini uzunluklu string olarak korur. Literal dışında, yorum dahil, U+0000 E_TAG. Byte 0x ve tam iki hex hane, ardışık üçüncü hex E_LITERAL. |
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
