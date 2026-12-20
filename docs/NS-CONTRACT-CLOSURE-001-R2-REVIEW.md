# NS-CONTRACT-CLOSURE-001 | R2 BAĞIMSIZ İNCELEME YANITI

NOPEN STUDIO / YÖNETİM-02 NS
Tarih: 20 Aralık 2026
Durum: SOURCE-RECONCILED DRAFT / NORMATİF ONAYSIZ / KOD DEĞİŞİKLİĞİ YOK
Dayanak: Gemini bağımsız inceleme R1 (6 sayfa, 20 Aralık 2026); [R1 belge](NS-CONTRACT-CLOSURE-001.md); [ABI 1.1 R2](../Specifications/NS-004-ABI-v1.1.md); [v6.0](../Specifications/v6.0/NS-003-SOZ-DIZIMI-v6.0.md); [Project v1](PROJECT-V1.md).

Bu belge Gemini'nin önerilerini mevcut fiziksel sözleşmeye karşı kontrol eder. Onaylı ABI'yi, grameri, frozen fixture'ı, Compiler veya Runtime'ı değiştirmez. CP28 FEATURE HOLD, RUNTIME HOLD, no merge, no release.

## 1. İnceleme sınıflandırması

Gemini D01–D16 için 3 KABUL (D04, D11, D16), 12 DÜZELT (D01,D02,D03,D05,D06,D07,D08,D09,D10,D12,D13,D15), 1 RED (D14) verdi. Genel hüküm: ŞARTLI ONAY; R1 mevcut hâliyle reddedildi. Bu onay normatif veya kod sertifikasyonu değildir.

[MEVCUT] Kabul edilmiş v6.0/ABI/Project davranışı.
[ÖNERİ] Açık karar isteyen, ek test/tehdit modeli gerektiren hüküm.
[ERTELEME] Ayrı sürümlü ürün veya henüz onaylanmamış alt profil.
[UYGULAMA] Kuralı belli, kod ve/veya exact SHA test kanıtı eksik.

## 2. D01–D16 teknik çözüm tablosu

| ID | Gemini | ROOT uzlaştırması | Etiket |
|---|---|---|---|
| D01 | Düzelt | Original owner/creator, lexical route ve grant ceiling korunur. Gemini'nin creator yalnız Transfer ile değişir cümlesi desteklenmiyor: Transfer otomatik sahiplik değişimi değildir. İspatlanamayan original owner güvenli reddedilir; Runtime her kullanımdaki canlı kimlik ve grant'i doğrular. | MEVCUT / UYGULAMA |
| D02 | Düzelt | Borrowed REF/ROW/Configure kalıcı alana veya kaçan closure'a yazılamaz, ancak ABI §8.4 geçici, aktif frame içi aggregate kullanımına izin verir. Toplu aggregate yasağı ABI'yi bozacaktır. ROW her kullanımda exact original owner, generation, route, tuple bounds ve type ile yeniden doğrulanır. Yeni E_BORROW_INVALIDATED yok; E_NULL, E_PERMISSION, E_INDEX, E_TYPE geçerlidir. | MEVCUT |
| D03 | Düzelt | ABI nominal TYPE kimliği tam (ownerModuleName,name) çiftidir; structural SIG eşleşmesi nominal çifti içerir. Provider allowlist ve import identity ayrıca link kapısıdır. Gemini'nin (provider_id,module,name) üçlüsü mevcut wire'da yok; ABI sürüm değiştirmeden eklenemez. | MEVCUT |
| D04 | Kabul | Dotted qualified TARGET frozen v6.0 dil gramerine eklenmez; ancak ayrı sürümlü kaynak dili kararı olabilir. | MEVCUT / ERTELEME |
| D05 | Düzelt | GLOBAL, HOST_REF, POLICY_REQUEST fiziksel varlığı otomatik host source sözdizimi veya grant vermez. Yeni E_UNSUPPORTED_HOST_SURFACE hata kodu icat edilmez. Mevcut source/emit tanıları kullanılır; general mutation lowering ayrı test kapısıdır. | MEVCUT / UYGULAMA |
| D06 | Düzelt | ABI §4'te 256 MiB dosya, 13 dizin bölümü, 16.777.216 record, 16 MiB string, 1 GiB heap, 4096 frame, 1.048.576 operand limitleri vardır. Checked section math, typed stack/CFG verifier ve pre-exec ret zaten kararlı. Verifier'ın kötü niyetli CFG work-unit bütçesi ve süre sınırı ayrıca ÖNERİ; sayısal eşik ölçülerek seçilir. E_VERIFY_LIMIT yeni kod olarak eklenmez. SOURCE/MAP opsiyonelliği ABI'nin per-PC map yükümlülüğüne karşı ayrıca kontrol edilmeden kabul edilmez. | MEVCUT / ÖNERİ |
| D07 | Düzelt | Tek thread Runtime instance, non-reentrant native callback, instruction/allocation safepoint, cooperative stop zaten ABI normudur. Üst sınır cancel latency ve takılı native callback kontrolü ayrıca ölçülebilir kabul kararıdır. E_CONCURRENCY yeni enum'a eklenmez. | MEVCUT / ÖNERİ |
| D08 | Düzelt | Trusted allowlist, canonical absolute path, host identity, callback-local token/thread ve nonreentrancy zaten vardır. Native TOCTOU riski gerçek: doğrulanan dosya nesnesinin yüklenen nesneyle aynı olması zorunlu güvenlik hedefidir. Linux fd ve Windows handle mekanizması ayrı; O_NOFOLLOW tek başına dlopen yarışı çözmez. SHA-256 pinleme host policy kararıdır. | MEVCUT / ÖNERİ |
| D09 | Düzelt | Smoke VM yapılmadı ve izni yok. Eski 8–12 blok tahmini izin veya garanti değildi. Önce CP27 gerçek SDK testleri; sonra gerekirse salt-okunur bağımsız ABI verifier/disassembler için dar, ayrı izin kararı. 2–3 blokta güvenli gerçek VM+GC+host üretimi garanti edilmez. | ERTELEME |
| D10 | Düzelt | ABI canonical STR/TYPE/IMPORT/EXPORT/GLOBAL/POLICY_REQUEST sıralamasını, Project v1 deterministik package üretimi ve kaynak basename gösterimini tanımlar. SOURCE/MAP yollarını topluca proje köküne göre değiştirmek mevcut gerçek original span kuralını bozabilir. Yeni düzenleme ancak ayrı kanıtla. | MEVCUT |
| D11 | Kabul | Project v1 içine örtük semver/registry yok; bunun için sürümlü Project v2/provider policy kararı gerekir. | MEVCUT / ERTELEME |
| D12 | Düzelt | NopenOS boot/recovery bağımsızlığı zaten var. Cached capability handle ancak her kullanımda current revocation, exact route/entity, borrow and ROW tuple kurallarına eşdeğer olduğunda güvenlidir. Tek acquisition check + epoch ABI §8.4 revalidation şartını silemez. Garantili O(1) iddiası ölçüm gerektirir. | MEVCUT / ÖNERİ |
| D13 | Düzelt | .hardapp ayrı ürün/ABI kapısı. Native kod imza veya VM verifier ile sandbox olmaz. Kernel, OS süreç ve donanım izolasyonu ayrı model ister; Linux seccomp/namespace diğer platformlara tek reçete olarak yazılamaz. | ERTELEME |
| D14 | RED | Resmî v6-Core etiketi bu taslaktan geri çekilir. Bugün onaylı bir v6-Core/v6.1 alt profili yoktur; Issue #39 full Compiler before Runtime talimatı sürer. Yeni profile geçiş açık Owner kararı ve tam IN/OUT capability matrix gerektirir. | MEVCUT / ERTELEME |
| D15 | Düzelt | Otomatik formatter reparse, rebind, same canonical target/permission/typed-CODE eşdeğerliğini korur. Geçersiz kaynak için kullanıcıya önerilen fixIt, doğrudan uygulanmış otomatik yeniden yazım sayılmamalıdır; tooling.json otomatik düzeltmede meaning/permission preservation ister. | MEVCUT / ÖNERİ |
| D16 | Kabul | Ölçülmemiş sayısal perf/AI üstünlük iddiası yoktur. Loader/verifier iş/bellek maliyeti NS-PERF-001'e ayrı ölçüm olarak eklenebilir. | MEVCUT / ÖNERİ |

## 3. Mevcut normda zaten tanımlı dört önemli nokta

**Sayısal semantik:** ABI §3 signed overflow öncesi checked; MIN/-1 E_RANGE; sıfıra ve ±0'a bölme E_DIV_ZERO. Binary64 finite, nearest-even; fast-math/contraction kapalı. Gemini'nin "tanımsız" dediği bu alanın çekirdek normu var.

**ROW ve parent mutation:** ABI §8.2, ROW_TARGET sonrası çağrı kabulü, PARAM/READ_ROW, mutation ve Native commit öncesi original owner, route, live generation, grant ve bounds için yeniden denetim tanımlar. Parent değiştiğinde otomatik yeni kimliğe yönlenme yoktur. Genel immutable-parent-lock veya bütün mutasyonları yasaklama kuralı yoktur.

**Borrowed aggregate:** ABI §8.4'te callee frame içi geçici aggregate mümkündür; storage/escape kontrolü, kalıcı payload/Tut/Result/closure sınırlarında borrowed escape'i reddeder. Salt borrowed içeriyor diye bütün geçici listeler yasak değildir.

**OOM, stop ve Tut:** ABI §3, her Tut event için commit öncesinde iki view kapasitesini ayırır; OOM o event'i hiç yayınlamaz. Stop/OOM'da tamamlanmamış root Result verilmez. Önceden gerçekleşmiş dış native I/O için rollback taahhüdü yoktur.

Ayrıca ABI §4'te .nbl root/entry içermez, explicit export gerekir, import graph cycle E_LINK; izinsiz yeni library initializer işlevi tanımlı değildir. Source original UTF-8 span ve sembol canonical key farklı katmanlardır.

## 4. Hata kodu ve wire uyumluluk kapısı

Gemini'nin önerdiği E_BORROW_INVALIDATED, E_VERIFY_LIMIT, E_CONCURRENCY, E_OUT_OF_SCOPE_SMOKE ve E_UNSUPPORTED_HOST_SURFACE mevcut ABI 1.1 R2 native/status katalog kayıtları değildir. Normatif ekleme ayrı sürüm/diagnostics uyumluluk kararı ister. Mevcut E_FORMAT, E_VERIFY, E_RESOURCE, E_LINK, E_NULL, E_INDEX, E_PERMISSION, E_STOP ve kaynak E_EMIT_UNSUPPORTED geçerli sınırlarında kullanılmalıdır.

ABI TYPE (kind,ownerModuleName,name) nominal pair, NAPP/NNBL 48-byte header ve 13 directory, 16-byte Value, NPM2 physical layout ve opcode contract aynen korunur.

## 5. Yürütülebilir karar ve hold durumu

**Yazılıp kayda geçen:** Bu R2 teknik uzlaştırma, normatif kararın yerine geçmez; belge revizyonu dışında herhangi bir değişiklik yapmaz.

**Bekleyen:** CP27 exact source SHA 3dff1aec2a5386803b89310ca51b00639b7b8962 SDK üzerinde Release+regression ile test edilmedi. Actions run 50633856825 iki Compiler job'da runner atanmadan (0 step, 0 artifact) başarısız; Runtime job bilerek SKIPPED. Bu bir Compiler regression PASS/FAIL kanıtı değildir.

**İlk gerçek teknik kapı:** Owner'ın SDK çalışan Termux ortamında CP27 HEAD ile hedefli suite, ardından mevcut full-two-round runner ve GitHub Actions runner provisioning hatasının açıklanması. CI düzeltmesi log/annotation ile kanıtlanmadan "CI PASS" yok.

**Yasaklar değişmez:** CP28 feature HOLD, Runtime HOLD; özellik geliştirme, yeni normatif kabul, merge/release ve Smoke VM üretimine bu doküman izin vermez.

## 6. Kaynak izi

- NopenScript ABI: Specifications/NS-004-ABI-v1.1.md, özellikle §2, §3, §4, §5, §6, §8.2–8.5.
- v6.0: Specifications/v6.0/NS-003-SOZ-DIZIMI-v6.0.md, özellikle §1, §2, §4, §6, §7.
- Project v1: docs/PROJECT-V1.md.
- R1: docs/NS-CONTRACT-CLOSURE-001.md.
- Gemini bağımsız raporu: Kullanıcının sağladığı 6 sayfalık NS-CONTRACT-CLOSURE-001 inceleme PDF'si, tarih 20 Aralık 2026.
- Compiler/CI: https://github.com/nopenstudio/NopenScript/issues/39#issuecomment-7887942439

**Nihai R2 sonucu:** Gemini'nin kapsamı netleştirme ve test/güvenlik kanıtı eleştirileri dikkate alınır. Fakat mevcut ABI 1.1'le çelişen yeni kimlik tuple, borrow toplu yasağı ve yeni hata kodları, açık Owner normatif kararı olmadan eklenmez. Belge gözden geçirilebilir; ürün/derleyici yayını onaylı değildir.
