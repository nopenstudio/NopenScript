# NS-003 v0.2 fixture kapsamı

Her EBNF üretiminin en az bir olumlu ve bir olumsuz çözülmüş token örneği vardır. fixture.rule üretim adı, fixture.accept beklenti, fixture.tokens parser girdisi, fixture.expected beklenen kök veya hata kodudur. EBNF doğrudan normatif aday Markdown'dan yüklenir.

semantic örnekleri ham .ns kaynak kesiti, environment, AST/değer ya da tanı ve 1 tabanlı scalar konumu taşır. Ortamlar aday sözlükte bulunması gereken adları ve imzaları verir. extends taban anahtarlarını miras alır, sözlükler alan bazında birleştirilir. Başarılı semantik örneklerde position kaynak başlangıcını gösterir. E_PARSE satırındaki kaynak konumları gelecekteki ham kaynak tanısını tanımlar. Token checker bu konumları veya semantik beklentileri yürütmez.

    python -m pip install lark==1.2.2
    python scripts/check_ns003_grammar.py
