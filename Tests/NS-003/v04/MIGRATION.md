# v0.3 fixture geçiş matrisi

Tarihsel test girdileri ve beklenen sonuçlar değişmedi. Eşleşmeler karar veya vaka ailesini gösterir. Eski kaynak sözdizimi kabulü bu tablodan çıkarılmaz.

| Eski test | Durum | v0.4 karşılığı ve gerekçe |
| --- | --- | --- |
| program-ok | reject | NOTATION-011 nokta; noktalı virgül ve eski Liste ayıracı reddedilir |
| program-error | reject | NOTATION-011 nokta; noktalı virgül ve eski Liste ayıracı reddedilir |
| declaration-ok | reject | NOTATION-011 nokta; noktalı virgül ve eski Liste ayıracı reddedilir |
| declaration-error | migrate | INDEX/NOTATION/VERB/OWNERSHIP yeni üretimleri; eski token dizisi arşiv |
| params-ok | migrate | INDEX/NOTATION/VERB/OWNERSHIP yeni üretimleri; eski token dizisi arşiv |
| params-error | migrate | INDEX/NOTATION/VERB/OWNERSHIP yeni üretimleri; eski token dizisi arşiv |
| body-ok | reject | NOTATION-011 nokta; noktalı virgül ve eski Liste ayıracı reddedilir |
| body-error | reject | NOTATION-011 nokta; noktalı virgül ve eski Liste ayıracı reddedilir |
| statement-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| statement-error | reject | NOTATION-011 nokta; noktalı virgül ve eski Liste ayıracı reddedilir |
| assignment-ok | reject | NOTATION-011 nokta; noktalı virgül ve eski Liste ayıracı reddedilir |
| assignment-error | reject | NOTATION-011 nokta; noktalı virgül ve eski Liste ayıracı reddedilir |
| conditional-ok | reject | NOTATION-011 nokta; noktalı virgül ve eski Liste ayıracı reddedilir |
| conditional-error | reject | NOTATION-011 nokta; noktalı virgül ve eski Liste ayıracı reddedilir |
| repeat-ok | reject | NOTATION-011 nokta; noktalı virgül ve eski Liste ayıracı reddedilir |
| repeat-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| retention-ok | superseded | dön ve eski append biçimi yerine döngü Tut |
| retention-error | superseded | dön ve eski append biçimi yerine döngü Tut |
| result-ok | superseded | dön ve eski append biçimi yerine döngü Tut |
| result-error | superseded | dön ve eski append biçimi yerine döngü Tut |
| pipeline-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| pipeline-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| verb_ref-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| verb_ref-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| expression-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| expression-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| equality-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| equality-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| sum-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| sum-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| product-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| product-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| unary-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| unary-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| primary-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| primary-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| literal-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| literal-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| list_value-ok | reject | NOTATION-011 nokta; noktalı virgül ve eski Liste ayıracı reddedilir |
| list_value-error | migrate | INDEX/NOTATION/VERB/OWNERSHIP yeni üretimleri; eski token dizisi arşiv |
| read-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| read-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| invoke-ok | superseded | açık çağrı yeni fiil biçimine taşındı |
| invoke-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| transfer-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| transfer-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| configure-ok | migrate | INDEX/NOTATION/VERB/OWNERSHIP yeni üretimleri; eski token dizisi arşiv |
| configure-error | migrate | INDEX/NOTATION/VERB/OWNERSHIP yeni üretimleri; eski token dizisi arşiv |
| inner-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| inner-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| args-ok | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| args-error | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| program-empty-body-ast | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| program-empty-list-ast | reject | NOTATION-011 nokta; noktalı virgül ve eski Liste ayıracı reddedilir |
| program-chain-inner-ast | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| program-chain-read-ast | retain | Aynı üretim amacı ve olumlu/olumsuz polarite; v0.4 ham kaynak oracle ve eski token baseline |
| configure-owner | retain | owner-panel-clean |
| transfer-owner | retain | read-argument |
| configure-row | migrate | alias-row-grant |
| inner-owner | retain | inner-destination |
| read-path | retain | five-suffix-compose |
| transfer-path | migrate | read-argument |
| configure-path | retain | alias-descendant-allowed |
| inner-path | migrate | inner-self |
| transfer-wrong-role | retain | combined-missing-configure |
| configure-old-inner | retain | inner-child-grant |
| transfer-ambiguity | retain | multiword-ambiguity |
| transfer-unique | retain | multiword-unique |
| configure-row-out | migrate | index-bounds |
| configure-row-deleted | migrate | slot-null-not-empty |
| configure-null-effect | migrate | alias-row-grant |
| body-empty-object | retain | scoped-identity |
| list_value-empty-data | migrate | rebind-retains-ali |
| declaration-shadow | migrate | scoped-identity |
| declaration-duplicate | retain | nfc-duplicate |
| params-collision | superseded | VERB-012 positional slots |
| inner-not-callable | migrate | inner-child-grant |
| sum-empty | retain | Foundation arithmetic |
| sum-singleton | retain | read-consumption |
| sum-concat | retain | ile-multi-result |
| product-divide-zero | retain | operator-second-span |
| repeat-outside | superseded | root loop is present |
| result-outside | superseded | dön removed, root Tut |
| invoke-explicit | superseded | -mek no longer a core shortcut |
| invoke-args-required | superseded | -mek replaced by call arity |
| statement-bare | retain | inner-self |
| primary-self | retain | root-self |
| expression-precedence | retain | ile-singleton |
| retention-append | superseded | Tut inter-frame |
| result-return | superseded | Tut inter-frame |
| pipeline-forward | retain | pipeline retained explicitly |
| pipeline-reverse | retain | pipeline retained explicitly |
| transfer-apostrophe | retain | spans-decimal and malformed-apostrophe |
| inner-without-apostrophe | retain | inner-self |
| read-name-role-collision | retain | multiword-ambiguity |
| literal-invalid-character | retain | typed-char-eq and char-signature |
| literal-decimal | retain | spans-decimal |
| verb_ref-dot | retain | qualified-boundary |
| declaration-nfc | retain | nfc-duplicate |
| declaration-turkish-i | retain | turkish-i |
| pipeline-alias | superseded | ile becomes structural |
| pipeline-alias-clash | migrate | reserved ile diagnostic |
| row-visible-no-grant | migrate | row-independent-grant |
| row-grant-no-read | migrate | alias-row-denied |
| scope-no-enter | retain | alias-descendant-denied |
| scope-multi-hop | retain | five-suffix-compose |
| scope-multi-hop-denied | retain | alias-descendant-denied |
| destination-no-transfer | retain | inner-destination-grant |
| destination-wrong-type | retain | inner-destination typed slot |
| destination-missing | retain | inner-destination-missing |
| own-alias-rebind | migrate | rebind-retains-ali |
| own-source-rebind | migrate | rebind-retains-ali |
| own-alias-read-no-configure | retain | alias-root-configure |
| own-access-distinct-read | retain | scoped-identity |
| own-temporary-bound | migrate | rebind-retains-ali |
| transfer-self-upgrade | migrate | transfer-body-self-bind |
| transfer-receiver-full | migrate | combined-role |
| transfer-arity-full | migrate | explicit call arity |
| transfer-type-full | migrate | char-signature |
| transfer-multiple-extra | retain | explicit call arity |
| complete-repeat-return | superseded | repeat-structural and Tut |
| unicode-position | retain | spans-decimal |
| numeric-overflow | retain | sum-overflow |
| negative-division | retain | truncating division |
| transferred-ordinal | migrate | alias-row-grant |
| owner-no-implicit-invoke | retain | inner-self and five-suffix-compose |
| unicode-token-spans | retain | spans-decimal |
| return-runtime | blocked | runtime-call-result |
| apostrophe-unknown-suffix | retain | malformed-apostrophe |
| standalone-artifact | migrate | list-duplicates |
| alias-no-read-upgrade | retain | alias-row-denied |
| alias-bind-denial | retain | transfer-body-self-bind |
| declared-child-read | migrate | scoped-identity |
| declared-child-inner | migrate | inner-self |
| inner-child-denied | retain | inner-child-grant |
