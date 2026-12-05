# NS-003 v0.4 | C# Compiler ve C Runtime geçişi

**Girdi:** normatif [aday](../Specifications/NS-003-SOZ-DIZIMI-v0.4.md), [test kayıtları](../Tests/NS-003/v04/), [NS-002 yeniden kullanım matrisi](../Audit/NS-002/REUSE-MATRIX.md). **Yetki:** bu paket üretim uygulamasını başlatmaz. #6, #7, #8, #9 ve #23 ayrı yönetim emirlerine bağlıdır.

## Compiler → Runtime mantıksal sınırı

| Alan | Compiler C# | Runtime C, #6 tarafından fiziksel hale getirilecek |
| --- | --- | --- |
| Program | UTF-8/Rune tarayıcı, tek orijinal span, eşleme ve ordinal kaynak bilgisi. RootLoop daima var. Object/Fiil, Bind, Access, Read, Enter, Select, Call, CallInner, Tut, Repeat, If ve typed değer AST'si. | Kaynak çözümleme yok. Sürüm ve uzunlukları doğrulanan .app/.nbl derlenmiş işlemleri. .hardapp gelecek. |
| Kimlik | Sembol, slot, erişim yolu ve varlık kimliği farklı kavramlar. Root/alias yolu için her adım kontrol edilir. Başka adın grant'ı kullanılamaz. | Bağ kimliği tek değer alanı. Atomik rebind ve bütün alias'ları etkileyen tombstone. NULL kullanımı güvenli durur. ABA/stale handle ve concurrent policy #6. |
| Rol/effect | Read, Transfer, Configure, Inner, Enter ve ChildCall ayrı. Satır/indis grant yola ve tuple'a bağlı. Gövde gereksinim özetini parametre ve bu için sabit-nokta analiziyle türet. Overload seçiminde tam ad, slot, arity, dtype ve yetki. | Dinamik dispatch ve native callback öncesinde yol/kimlik/rol kesişimini yeniden doğrula. Verilen teknik taşıyıcı audit edilebilir. Mask bit değerleri, indeks tabloları ve hatanın C imzası #6. |
| Tipler | Byte ve CHAR etiketini INT/TEXT'e erken ezme. Makro derleme metadata. Liste sınırı ayrı, sonuç paketi ayrı, sabit folding operatörün span'ını korur. | Liste/Result mantığı fiziksel tahsis zorunluluğu doğurmaz. Reference/stack/inline optimizasyonu görünür sırayı, tag ve kimliği değiştiremez. |
| Yaşam ve Tut | Root/Loop, koşul, çağrı katkısı ile sahiplenmeyi ayrı ara işlemlere indir. Tut doğrudan üst, kökte Runtime. Tekrar flag ve aynı çerçeve, son komutların yürütülmesi. | Geçici cleanup, son erişim, cycle, borrowed role erişiminin bitişi, Tut katkısı ve hata halindeki taşıyıcı temizliği #6. Normal sonuç kanalının OS exit code ile eşdeğerleştirilmesi gerekmez. |
| Hata | Statik E_UTF8/E_PARSE/E_ARITY/E_TYPE/E_PERMISSION/E_INDEX/E_RANGE/E_NULL/E_DIV_ZERO. Scalar span ve dosya ID tablosu. | Dinamik hata güvenli duruş, kaynak eşleme ve cleanup. Native .so/.dll sürüm, erişim yetkisi, eksik sembol, trusted loader ve status/ownership sözleşmesi #6. |

Golden dilimleri: (1) boş kök ve çoklu Tut, (2) Ayna→Ekran altında canonical child ile ayrı descendant grant, (3) Read ayrı indeks grant ile NULL ve rebind/destroy iki alias, (4) dört ile sonucu ve Runtime'da nested list içerik şekli, (5) Byte/Char tag ve ikinci bölme span'ı, (6) iki aşamalı çağrı ve bu/destination/yanlış rol reddi, (7) bozuk .app/.nbl, dinamik bounds/NULL ve native status. [Uygulama sınavı #23](https://github.com/nopenstudio/NopenScript/issues/23) giriş/timer/JSON/HTTP adaptörleri ve gerçek .ns uygulamaları ayrı.

## Legacy işlev düzeyi inceleme

Arşiv sabiti [5cc687c0](https://github.com/nopenstudio/NopenScript/tree/5cc687c0bc95c0519e6e9381057875f96c0f9e8b/Legacy/v0.6.0). Kaynakları doğrudan okudum. Aşağıdaki teknik ayrım NS-002 probelerinin kabulünü korur ve ölçülmemiş hız kazancı iddia etmez.

| Dosya / işlev | Uyarlanabilir parça | Değişiklik ve ölçüm kapısı |
| --- | --- | --- |
| NopenLexer.cs Pointer L27–94, L97–194 | Tek geçişli delimiter ve sayı durum makinesi, P05 girdi örnekleri. Token türleri ve sınır fikri korunabilir. | int sonu/EOF N04, macro C01, prefix heuristiği; Rune+byte/source map, apostrof, Unicode subscript ve candidate lattice. Uzun literal, kesik giriş, NFD ve bitişik nokta regresyonu. |
| NopenParser.cs Builder L23–100 / Parser L102+ | PST'den hiyerarşik düğüm toplama fikri ve nested fixture verisi. | L36–80, bool ile nesting; L53–55 Clear öncesi referans geçişi, liste/komut ayrımı eski ;/{}. Bağımsız frame/list sahipliği, precedence, eksik kapanış ve negatif N05/N06. |
| NopenNode.cs ctor L24–35 | Tagged düğüm fikri ve P04 int probe. Komut koleksiyonunda ToArray ile sahiplik ayırma fikri. | int/float/char eski genişlikleri, VERİ[0] ve VeriDeposu alias, Byte/Macro yok; immutable tagged AST, source span ve bytecode tag'leri ayrı. |
| Etken.cs ctor L20–24 | İsim ve ID kayıt fikri, P03. | Mutable Veri/Komut/ÖnBellek fields slot/kimlik/yetkiyi birleştiriyor. Registry metadata ayrılır. Aynı kapsam duplicate ve nested alias oracle. |
| NopenCompiler.cs Nodes L39–106, Factors L108+ | Etiketli ağaç parçaları ve L70–78 UTF-8 length prefix, negative serializer fixture için uygun. | BitConverter host endian, eski .nbn/.nbf ve tag'ler yeni ABI varsayılamaz. Versiyonlu format kararı sonrası bounds, deterministic bytes, uzunluk ve endian bench. |

Kaynaklar: [Lexer](https://github.com/nopenstudio/NopenScript/blob/5cc687c0bc95c0519e6e9381057875f96c0f9e8b/Legacy/v0.6.0/NopenLexer.cs#L27) · [Parser](https://github.com/nopenstudio/NopenScript/blob/5cc687c0bc95c0519e6e9381057875f96c0f9e8b/Legacy/v0.6.0/NopenParser.cs#L23) · [Node](https://github.com/nopenstudio/NopenScript/blob/5cc687c0bc95c0519e6e9381057875f96c0f9e8b/Legacy/v0.6.0/NopenNode.cs#L24) · [Etken](https://github.com/nopenstudio/NopenScript/blob/5cc687c0bc95c0519e6e9381057875f96c0f9e8b/Legacy/v0.6.0/Etken.cs#L12) · [Compiler](https://github.com/nopenstudio/NopenScript/blob/5cc687c0bc95c0519e6e9381057875f96c0f9e8b/Legacy/v0.6.0/NopenCompiler.cs#L39)

## NS-006/007 uygulama sırası ve ölçüm

1. Sabit UTF-8/Rune lexer + source map, token/Unicode negatifleri, ardından precedence lexer/parser ve type/binder dilimi. Küçük adaptasyon karşılaştırmasını kendi dalında fixture ile çalıştır. Eski state machine invariant'ı koruyorsa taşınabilir, aksi halde ölçülebilir refactor.
2. #6 kararı ve #7 golden corpus sonrası ilk .app serializer / C loader ve host call. Root Tut, tek checked aritmetik, Bind/Destroy ve role check dikey dilimleri; C# source interpreter veya Python prototipinin wholesale portu yok.
3. Aynı makine, sürüm, dosyalar ve seed ile warm/cold lexical throughput (MB/s ve token/s), C# allocation/B-token ve p95 AST latency; düz 10K komut, aynı isimli 4 aday, 16 seviye scope, NFD ve kesik literal. Loader validation, timer-free Runtime p50/p95, RSS ve per-call throughput. C tarafında ASan/UBSan dinamik bounds/ownership ve format mutasyon testleri. Ölçümleri basit baseline ile karşılaştır ve donanım/derleyici bayraklarını kaydet.
