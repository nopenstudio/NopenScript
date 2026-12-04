# NS-003 v0.3 | Yerel uygunluk kanıtı

Bu Python/Lark aracı doğrulama prototipidir. Ham kaynak tokenları ve alternatif ek/ad ayrımları v0.3 içindeki EBNF'ye verilir. Her ayrıştırma için bağımsız sembol/rol bağlama yapılır. Beklenen AST ve tanı konumları cases.json içindedir. Çalıştırma, aday gramerin konumlu ağaç özetini ve bağlanmış AST'yi evidence.json olarak kaydedebilir.

    python -m pip install Markdown==3.10 WeasyPrint==68.1 lark==1.2.2
    python scripts/check_ns003_grammar.py
    python scripts/check_ns003_grammar.py Specifications/NS-003-SOZ-DIZIMI-v0.3.md
    python Tests/NS-003/v03/check.py --evidence /tmp/ns003-raw.json
    diff -u Tests/NS-003/v03/evidence.json /tmp/ns003-raw.json
    python scripts/render_ns003_candidate.py Specifications/NS-003-SOZ-DIZIMI-v0.3.md /tmp/ns003-v03.pdf

PDF metnini ve sayfaları Poppler ile incelemek için:

    pdftotext -layout /tmp/ns003-v03.pdf /tmp/ns003-v03.txt
    pdftotext -layout Specifications/NS-003-SOZ-DIZIMI-v0.3.pdf /tmp/ns003-v03-reference.txt
    diff -u /tmp/ns003-v03-reference.txt /tmp/ns003-v03.txt
    pdftoppm -png -r 90 /tmp/ns003-v03.pdf /tmp/ns003-v03

| Denetim | Kanıt |
| --- | --- |
| P0-1 Read/Row yetkisi | configure-row, row-visible-no-grant, row-grant-no-read, row-out/deleted ve NULL gözlemi |
| P0-2 No-escalation | role, scope, destination ve alias retleri; bu üzerinden Bind reddi, transfer-only sembolik append, ayrı child Call yetkisi |
| P0-3 Ham lexer ve binding | Unicode/NFC, birleşik/ayrı ek, ordinal, apostrof, decimal ve qualified ad, exact aday/ambiguity, token span ve ret konumları |
| P0-4 Tam program ve imza | İç içe bildirim ve kaynak içi çağrı, alıcı/parametre, arity/tür, -mek, koşul/tekrarla/dön AST, sahiplenme/yeniden bağlama gözlemleri |
| Önceki kanıt | v0.2 56 token ve 46 ham kaynak örneği korundu. v0.3 bu 46 örneği lexer ve bağlayıcıdan geçirir. Tut için önceki append beklentisi E_DEFERRED, dönüş örneği AST doğrulamasına çevrildi. Tanılar tam scalar konumla sınanır. |

Doğrulama sınırları: 16.384 sözcüksel aday yolu üst sınırı, fixture tarafından sağlanan modül imzaları ve yetkiler, token ve bağlama doğrulaması. Çağrılabilir gövdeler, döngüler, koşullu dallar ve dönüş değerleri yürütülmez. Yalnız açıkça işaretlenmiş sahiplenme ve kütüphane etkileri soyut veride gözlemlenir. Fiziksel yaşam/GC, silme-alias etkileşimi, snapshot politikası, UCD 15 dışı tüm Unicode davranışı, gerçek ABI ve v1.0 uygulama testi bu kanıtın dışında. Runtime dönüş örneği ayrıca BLOCKED kaydedilir. Exact-head GitHub Actions sonucu yerel PASS ile değiştirilmez.
