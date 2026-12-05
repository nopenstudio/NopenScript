# NS-003 v0.4 uygunluk kanıtı

Python 3.12, Unicode UCD 15.0.0, Lark 1.2.2, Markdown 3.10 ve WeasyPrint 68.1. PDF için Poppler ve DejaVu Sans.

    python -m pip install Lark==1.2.2 Markdown==3.10 WeasyPrint==68.1
    python scripts/check_ns003_grammar.py
    python scripts/check_ns003_grammar.py Specifications/NS-003-SOZ-DIZIMI-v0.3.md
    python Tests/NS-003/v03/check.py --evidence /tmp/ns03.json
    cmp Tests/NS-003/v03/evidence.json /tmp/ns03.json
    python Tests/NS-003/v04/check.py --evidence /tmp/ns04.json
    cmp Tests/NS-003/v04/evidence.json /tmp/ns04.json
    python scripts/render_ns003_candidate.py Specifications/NS-003-SOZ-DIZIMI-v0.4.md /tmp/ns04.pdf
    pdftotext -layout /tmp/ns04.pdf /tmp/ns04.txt
    pdftotext -layout Specifications/NS-003-SOZ-DIZIMI-v0.4.pdf /tmp/ns04-reference.txt
    cmp /tmp/ns04.txt /tmp/ns04-reference.txt

- [Önce](review003-before.txt) REVIEW-003 kaynaklarının v0.3 ile tekrar yürütülmüş gözlemleri.
- [Geçiş matrisi](MIGRATION.md) 56 token ve 79 ham kaynak vakasının her biri. Eski fixture'lar yerinde kaldı.
- [Oracle](cases.json) ham kaynak ve bağımsız beklenen AST, değer, span veya tanı. [Kanıt](evidence.json) bütün AST, token span ve gözlemlenen sembolik sonuçları taşır.

| Denetim | v0.4 kanıtı |
| --- | --- |
| REVIEW-003 P0-2 | scoped-identity, alias-descendant-denied/allowed, alias-row-denied/grant, row-independent-grant, rebind-retains-ali, destroy-through-alias |
| REVIEW-003 P0-3 | typed-byte-eq, typed-char-eq, sequence-eq, byte/char-signature, operator-second-span, literal-range, condition-string/byte/not-boolean, read-consumption/argument, utf8-invalid |
| REVIEW-003 P0-4 | inner-self tam AST, inner-destination-grant/child-grant, transfer-body-self-bind, combined-role, grouped-role-lacks-transfer, explicit-transfer-call, multiword-ambiguity |
| Yeni kararlar | ile ve indis aileleri, NULL, nested-tut-order, root-tut-continues, empty-root, eski ;/[]/() retleri, owner-group-sum, old-ile-alias-rejected |

Prototip, aday sözcük yolları için 16.384 sınır ve fixture manifestleri kullanır. Genel çağrı, loop ve branch yürütümü, geçişli/özyinelemeli çağrı yetki analizi, native loader, proje dosyası yükleyicisi ve fiziksel cleanup #6/#7 ve uygulama dilimleriyle BLOCKED. Yalnız fixture'da açıkça tanımlı pending kabul edilir. Sembolik Tut kanıtı gerçek Runtime testinin yerine geçmez.
