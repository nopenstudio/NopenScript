# NOPEN STUDIO | NS-CONTRACT-CLOSURE-001

**Sürüm:** R1, 20 Aralık 2026  
**Durum:** DRAFT / kaynaklarla karşılaştırılmış / henüz normatif olarak kabul edilmemiş  
**Temel SHA:** 72a08ea9a4f2cb478ba645038ea45b3b7493a0f7 (CP27 kaynak SHA: 3dff1aec2a5386803b89310ca51b00639b7b8962)  
**Amaç:** v6.0, ABI 1.1 R2, Project v1, Runtime ve NopenOS host arayüzündeki kararları, eksik uygulamaları ve geleceğe bırakılan kapsamı aynı kapatma çerçevesinde tutmak.

> Bu belge kabul edilmiş dil, ABI, Golden oracle veya proje sözleşmesini değiştirmez. Yeni kararlar aşağıda açıkça ÖNERİ olarak işaretlidir. Owner'ın açık normatif kabulü ve bağımsız sözleşme incelemesi olmadan bu öneriler yeni dil semantiği, bir v6.1 sürümü veya Runtime uygulama izni değildir. Mevcut CP28 özellik HOLD'u ve Runtime HOLD sürer.

## 1. Sözleşme kaynakları ve kesinlik sınıfları

- **KARARLI:** Kabul edilmiş / onaylanmış normatif davranış. Eski sürümün yerine ancak açık sürümlü karar geçebilir.
- **UYGULAMA AÇIĞI:** Davranış kararlı, üretim kodu veya exact SHA test kanıtı eksik. Belge yazarak PASS olmaz.
- **KARAR ADAYI:** Gerçekten eksik politika, kaynak sözdizimi, host API veya sürüm sınırı. Bu belgede öneri bulunur; onay bekler.
- **SONRAKİ ÜRÜN:** .hardapp, Engine, NopenOS somut hizmetleri gibi kapsam. NopenScript ilk bytecode kabulünün parçası değildir.

Kaynak önceliği: onaylı Owner normatif kararı; v6.0 kaynak sözleşmesi ve SELF erratum, grammar.ebnf/operators.json/tooling.json; ABI 1.1 R2; Project v1; NopenOS NOS-ARCH-001; bütün bunların altında implementation ledger ve bu karar taslağı.

Dil sürümü 6.0, ABI 1.1 R2, Project schema v1 ve ürün yayın sürümü dört ayrı versiyon eksenidir. Historical Foundation .no/Project.xml ve v0.5.1 belgeleri v6.0'a gizli fallback sağlamaz.

## 2. Kaynak dili ve statik semantik

### 2.1 Kararlı hükümler

- Katı UTF-8, kaynak byte/scalar span, Türkçe Unicode 15 NFC/canonical isim çözümü, orijinal yazımın korunması; bozuk kaynak E_UTF8/E_TAG/E_LITERAL olarak gerçek konumunda reddedilir.
- Nesne kimliği, Liste/Result, alt nesneler ve Komut imzaları ayrıdır; Macro Name derleme zamanı kategorisidir. Dört rol yazımı aynı AST/rol/kimlik/operand düzenini oluşturur, yalnız kaynak MAP span'leri değişebilir.
- Kaynak scope, gölgeleme, declaration collision ve E_AMBIG kuralları, izinden bağımsız çözülür. E_PERMISSION daha yetkili alternatif aday seçtirmez.
- Bind ':' slotu RHS kimliğine bağlar, Read snapshot'tur, REF canlı kimliktir, ROW original live owner ile one-based koordinat tuple'ıdır. Tuple kendi exact grant'ını ister. Tut yalnız bir üst yürütme frame'ine katkıdır ve ek yetki taşımaz.
- Ordinary/external/inner CALL kimliği, nominal type, receiver/destination ve ordinal slotları mevcut ABI 1.1 R2 SIG/PARAM düzenine uyar. İsim, rol ve source değerlendirme sırası opcode üretiminde tekrar icat edilmez.
- Compiler, kaynakta geçerli ve temsil edilebilir ifadeyi doğru lowering ile üretir; temsil edilemeyende açık emit tanısı ve önceki çıktıyı koruma zorunludur. UNKNOWN statik payload, kendiliğinden hak veya List tipinin kanıtı değildir.

### 2.2 Tamamlayıcı önerilen sözleşme hükümleri

**D01, exact owner/creator:** Emitter hiçbir durumda alias'tan canonical owner yeniden üretmez; çağrının o andaki original lexical owner/creator handle, exact route, owner scope, lifetime ve grant ceiling korunmalıdır. Eğer mevcut lexical env/capture site ve ABI ile kanıt yoksa üretim reddedilir. Stable initializer ispatı, otomatik olarak kaçabilen closure'a taşınmaz.

**D02, borrowed capture:** REF/ROW/Configure borrowed taşıyıcısı ancak mevcut frame lifetime ve tam grant kesişimiyle kullanılabilir. Permanent Bind, Tut, Result, persistent callable capture veya native callback dışına kaçan aggregate kapılarında mevcut escape yasağı uygulanır. Kaynak lowered path bu yasağı atlayamaz; bilinmeyen proof başarılı sayılmaz.

**D03, nominal/convention:** Source-linked nominal module:name, structural SIG, true receiver/destination/explicit ordinal, exact callable origin mevcut olmadığında Compiler yeni nominal tür veya receiver rolü uydurmaz. CALL_STATIC yalnız capture-free, CALL_REF canlı closure, CALL_INNER exact owner/child, CALL_IMPORT configured provider yoludur.

**D04, qualified TARGET:** Dotted qualified source TARGET bugünkü frozen v6.0 grammar'ında yoktur. Mevcut lexical child place/Bind bu gramerle lower edilir; dış qualified TARGET için yeni syntax ancak ayrı sürümlü dil kararıyla gelebilir. Bu sınıra kadar yeni syntax yerine E_PARSE / mevcut source gate kullanılır.

**D05, host/mutation syntax:** GLOBAL, HOST_REF ve POLICY_REQUEST wire bölümünün varlığı kaynak dilde ambient host operator veya yeni mutasyon komutu oluşturmaz. Açık provider manifesti ve görünür mevcut v6 syntax dışında özel host erişimi invent edilmez. GENERAL source mutation lowering'in eksikliği uygulama açığıdır; sahte grant ile kapatılmaz.

Bu beş öneri bir ABI/opcode/grammar yaması değildir. İlgili yaşam ve izin hükümleri hâlihazırda ABI §2, §5 ve §8'de vardır; belgenin katkısı Compiler sınırlarında fail-closed yorumunu tekleştirmektir.

### 2.3 Doğrulama oraklları

- Dört rol yazımında aynı semantic ID, route, role ve typed-CODE; gerçek span'lerde kaynak farkı.
- Name collision iki declaration sırası, gerçek E_AMBIG, no fallback on permission.
- READ-to-REF rejection; exact original owner, child Enter/Access ve ROW tuple/axis sırası; per-axis MARK_SPAN.
- Self Bind alıcı yoksa E_CONTEXT, borrowed Self Bind E_PERMISSION.
- Owner rebind, effectful call, captured borrowed REF/ROW/Configure, nominal signature mismatch: kaynak kurallarına uygun ret ve önceki çıktı korunması.
- Static analiz sonucu bilinmeyen değer, dinamik type/role/owner denetimini kaldırmaz.

## 3. ABI 1.1 R2, paketler ve VM sözleşmesi

### 3.1 Kararlı fiziksel sınır

- .app = NAPP, tek root/entry, portable bytecode; .nbl = NNBL, entry yok, explicit export ve structural import.
- Wire LE, 48-byte header, 13 canonical directory records, section/record/offset/stride/alignment/reserved ve max budget kontrolleri ABI 1.1 R2'de pinlidir. C struct dump ile disk payload oluşmaz.
- TYPE, PARAM, SIG, FUNC, CODE, SOURCE, MAP, IMPORT, EXPORT, GLOBAL, POLICY_REQUEST yeniden adresleme/identity ve deterministik sıralama kuralları korunur. CODE opcode, typed stack, lexical environment ve CFG verifier sözleşmesi değişmez.
- Grant talebi gerçek grant değildir; host policy, exact route/entity/ceiling, live identity/borrow, child gate, ROW tuple bound ve call role her etkili aşamada denetlenir.
- Runtime yalnız Compiler'ın derlediği işlemleri yürütür; Türkçe source parse etmez. Tek thread, native callback non-reentrant; GC non-moving mark/sweep, shadow roots, OOM retry, stop ve journal etkinlikleri ABI §2, §5 ve §8'deki gibidir.
- .hardapp fiziksel ABI 1.1 R2 kapsam dışıdır. APP ile native executable içeriği karıştırılmaz.

### 3.2 Tamamlayıcı host/runtime önerileri

**D06, loader default-deny:** Girişte header/sections/code CFG ve tam import dependency graph doğrulanmadan hiç instruction çalışmaz. Unknown version/opcode/section/flag, malformed offset, invalid lex env/capture, structural signature mismatch, incompatible NPM2 ve missing host provider açık format/verify/link hatasıdır. Her ret sıfır program side-effect ile gerçekleşir.

**D07, embedding:** Runtime instance bir explicit host policy provider, allowed module resolver, resource quota, stop/cancel token ve result/Tut event tüketim sınırıyla kurulmalıdır. Gömülü Runtime, ayrı launcher'dan daha zayıf verify/permission/lifetime kontrolü uygulayamaz. Farklı instance'ların mutable heap, route handle veya grant tabloları birbirine sızmaz. Varsayılan missing grant = DENY, missing provider = LINK FAIL. Bu belge yeni C API struct/function adı belirlemez; somut host adaptation API'si ayrı sürümlenecektir.

**D08, C Native:** ABI 1.1 NPM2 ve nopen_native_v1 ile trusted allowlist gerekli. No automatic relative search, no process-local hostile native sandbox claim. Native token callback/invocation scope ile sınırlıdır. Journal VM içi etkileri ancak başarıda yayımlar; trusted native dış I/O rollback garantisi yoktur. Bu mevcut ABI normunun izlenebilir uygulama kapısıdır.

**D09, test yürütücüsü:** Önceden ayrı izin verilirse sadece pinli gerçek Compiler fixture'ı ile en küçük .app load/CALL/heap lifecycle tanığı oluşturulabilir. Sözde bir smoke VM, desteklemediği opcode/host yetkisini açıkça reddetmelidir; tam ABI Runtime PASS veya bağımsız SEC006 PASS sayılmaz. Bu dosya bir Smoke VM işi başlatmaz.

## 4. Project v1, .nt ve paketleme

**Kararlı:** Explicit UTF-8 XML project v1, ayrı XML .nt, whitelist alias, her executable root için ayrı .app, declaration-only ordered parts, version/language/target identities, provider DAG ve import/export, exact path/duplicate/alias resolution, canonical build plan, stage-then-publish davranışı kabul edilmiştir.

**D10, reproducibility:** Derleme hedefi kaynak baytları, önceden bağlanmış provider metadata ve kayıtlı toolchain/dil/ABI profiliyle deterministik paket üretir. Bir kaynak/link/emit hatasında normal publish gerçekleşmez. Birden çok çıktı için filesystem genelinde atomik transaction garantisi iddia edilmez. Paket arama ortamdan kendiliğinden yapılmaz.

**D11, paket versiyonları:** Project v1'de tanımlanmayan semver/dependency registry alanları uydurulmaz. Versioned provider repository, imza/provenance ve remote update ayrı Project v2 veya host policy kararı ister. .nbl içine native makine kodu gizlenmez.

**Açık kanıt:** CP27 exact SHA'ya karşı tam project v1, multi-target, .nt, .nbl, native descriptor, 100+ module ve failure-output/byte-determinism testlerinin yeniden çalışması.

## 5. NopenOS ve Engine host hizmetleri

**Kararlı mimari:** NopenOS Linux kernel → Magma Core + Environments → Shell. Normal uygulama normal kullanıcı yetkisi; OS yönetim servislerinde kontrollü yükseltme. Nopen Runtime doğrulanmış Nopen paketlerini başlatır, Python/.NET/Wine kodunu Nopen bytecode'a dönüştürmez. Host GPU/Engine native typed/batched köprü üzerinden çalışır, Vulkan bir dil/Runtime zorunluluğu değildir. Boot/recovery ve kernel bağımsız kalır.

**D12, sürümlü API katalog şablonu önerisi:** Her izinli NopenOS/Engine API'si için sistem dışı dokümanda şu alanlar tanımlanmalıdır: canonical provider:service kimliği; sürüm/OS/ABI ve platform; explicit SIG/PARAM convention/nominal types; effect mask; exact hostRoot/path/Call policy ve rate/resource limit; receiver/destination/explicit arg ownership ve borrow; Ref/ROW identity ve lifecycle; structured errors/cancellation/stop; native/journal dış etkileri ve rollback garantisi; thread/reentrancy; attack surface; positive/deny/malformed tests ve benchmark profili. Bu metin NPM2 binary alanlarına görünmez ek alan tanımlamaz. Eksik katalog girdisi varsayılan hizmet izni üretmez.

**D13, ayrı ürün sınırları:** .hardapp package/provenance, AOT codegen, kernel-level native sandbox, Magma IPC, Norella/GUI, Engine Vulkan handle/GPU lifetime, OS service manifest ve ARM64 native ABI farklı sürümlü tasarım/onay kapılarıdır. Mevcut ABI x64 native layout kabulü ARM64 native interop PASS sayılmaz. Native machine code uzantı veya imza ile sandbox olmaz.

## 6. Sürüm kapsamı: v6-Core ile v6.1

**Bugünkü gerçek:** Bağımsız ve resmen kabul edilmiş bir v6-Core normatif kaynak profili bulunmuyor. Issue #39 mevcut Compiler'ın bütün kapsamını Runtime üretimi öncesinde tamamlama talimatı veriyor. Ön sınıflandırma, bu talimatı değiştirmez.

**D14, Owner değerlendirmesine sunulan alt profil adayı:**

| İlk çalışan yürütme diliminin zorunlu kanıtı | v6.1 için aday, bugün ertelenmiş sayılmıyor |
| --- | --- |
| v6.0 lexer/parser/Binder, exact identity ve diagnostic spans | Yeni dış qualified dotted TARGET syntax |
| Temel List/scalar/Bind/CHILD/Read/SELECT, ordinary CALL/if/repeat/Tut alt kümesi | Escaped exact owner/creator across ordinary closures |
| Canonical APP ve tam fail-closed package loader/verifier | Karmaşık borrowed REF/ROW/Configure capture |
| Aktif Ref/route/tuple permissions, stack/frame, memory, stop/OOM | Bazı nominal inner/external receiver kenar durumları |
| Bir gerçek .ns → .app → C Runtime yürütme kanıtı | .hardapp, Engine/OS özel API genişlemesi |
| Regression + independent ABI/güvenlik kapısı | Geniş uygulama benchmark kataloğu |

v6-Core label'ının uygulanması için sürümlü feature matrix, unsupported diagnostics ve ayrı Owner kararı gereklidir. ABI loader güvenliği, grant/borrow/GC doğruluğu, hostile package validation sonraya bırakılamaz. İlk kullanılabilir yayın için mevcut v6.0+Project v1+.nbl/CLI/I-O ve uygulama sınavları taahhüdü aksi kararlaştırılmadıkça geçerlidir.

## 7. Diagnostik, tooling, AI ve performans

**Kararlı:** tooling.json gerçek diagnostic stage/code/severity, primary/related span, source veya package locator, canonical order ve conditional fixIt alanlarını tanımlar. Formatter yalnız reparse+rebind ve typed-CODE eşdeğerliği kanıtlanan reformu yazar. CLI/project output reproducible ve failed compile atomik korunur.

**D15, AI/sürüm izi önerisi:** Grammar/operator/tooling SHA, language mode, ABI profile, project schema ve provider identities CLI/benchmark raporuna yazılmalıdır. LLM isteği, permission grant veya test oracle yerine geçmez. AI başarısı eşdeğer görev/model/erişim ve holdout üzerinde first-pass success, repair, tokens, latency/cost ile ölçülür.

**D16, performans kabulü:** NS-PERF-001'in ayrı Compiler stage time/RSS, Runtime opcode/GC/native bridge ve Engine CPU/GPU frame ölçümü korunur. Sayısal bütçe donanım ve repeatable baseline olmadan normatif sayı olarak icat edilmez. İspatsız güvenlik kontrolü silme optimizasyon değildir.

## 8. Açık kararların tekil kapatma matrisi

| ID | Alan | Önerilen sonuç | Kanıt / yetki eşiği |
| --- | --- | --- | --- |
| D01–D05 | owner, borrow, nominal, qualified TARGET, host mutation | Original identity/grant korunamadığında açık ret; yeni syntax yok | v6.0+ABI kaynak eşliği, owner normatif seçim yalnız yeni syntax için |
| D06–D09 | loader, embedding, native, smoke | Exact ABI verifier default-deny; smoke yalnız ayrı yetkiyle | C Runtime testleri ve bağımsız ABI/SEC006 |
| D10–D11 | Project, package versions | Project v1 değişmesin; yeni registry/version ayrı v2 | Approved Project v1, no invented fields |
| D12–D13 | NopenOS/Engine/.hardapp/ARM64 | Ayrı sürümlü host API/Native kararları; ilk sürüme eklenmesin | NopenOS Owner+security, target port testleri |
| D14 | v6-Core/v6.1 | Alt profil Owner onayı olmadan mevcut full Compiler sözleşmesi sürsün | ayrı normatif scope ve capability matrix |
| D15–D16 | AI/performance | Sürümle/ölç; LLM online runtime bağımlılığı yok, sayı uydurma | pinned benchmark methodology |

Bir satırın kapanması için **(A)** mevcut kararlı normla tam eşleşmesi, **(B)** açık Owner sürüm kararı ya da **(C)** belirtilmiş ileri sürümde sınırı çizilmiş erteleme gerekir. Bunların ardından ayrıca kaynak, test, bağımsız kabul ve CI uygulanabilirlik kapısı vardır. Source commit = normatif onay = test PASS değildir.

## 9. Mevcut gerçek durum ve değişmez kapılar

- CP25 Owner Termux: 2 Release build PASS, hedefli testler 10/11; nitelikli ROW bytecode PASS, eski graph oracle FAIL.
- CP26 graph oracle'ını güncel gerçek operasyona göre düzeltti; CP27 stable initializer içindeki child place lowering getirdi. **CP26/27 dinamik testleri henüz çalıştırılmadı.**
- .github/workflows/foundation.yml üretim dalı için güncellendi. GitHub Actions tetiklendi fakat iki Compiler işi runner atanmadan failure verdi (steps boş, runner_id=0), ham test log/artifact yok. Bu bir Compiler regresyonunun kanıtı değil.
- Runtime/src/main.c foundation --version iskeletidir; bytecode yükleyici, interpreter, GC henüz yok. Smoke VM mevcut değil.
- CP28 yeni özellik HOLD, Runtime HOLD, merge/release yok.
- Tam iki clean regression round, bağımsız Binder/Compiler/ABI/SEC006, gerçek Runtime execution ve host policy kabulü henüz açık.

## 10. Kaynaklar

- [NopenScript v6.0](../Specifications/v6.0/NS-003-SOZ-DIZIMI-v6.0.md), [grammar](../Specifications/v6.0/grammar.ebnf), [operators](../Specifications/v6.0/operators.json), [tooling](../Specifications/v6.0/tooling.json) ve [migration](../Specifications/v6.0/MIGRATION.md).
- [NS-004 ABI 1.1 R2](../Specifications/NS-004-ABI-v1.1.md).
- [Project v1](PROJECT-V1.md).
- [Compiler ledger](NS-COMPILER-FULL-001-LEDGER.md), [Issue #39](https://github.com/nopenstudio/NopenScript/issues/39).
- [Roadmap #3](https://github.com/nopenstudio/NopenScript/issues/3), [NS-PERF #28](https://github.com/nopenstudio/NopenScript/issues/28), [CONTROL #20](https://github.com/nopenstudio/NopenScript/issues/20).
- [NopenOS mimari baseline](https://github.com/nopenstudio/nopenos/blob/6f1a16f069d9e7620ed3a320c33fb7508004812f/docs/architecture/NOS-ARCH-001.md).
- [CP27 CI pre-runner fail kaydı](https://github.com/nopenstudio/NopenScript/issues/39#issuecomment-7887942439).

**Sonuç:** Sözleşme bakımından belirli olan kurallar uygulama ve testlerle, yeni olan kararlar ise sürümlü Owner normatif onayıyla kapanır. Bu metin tamamlayıcı karar paketidir; yayınlanmış veya yürürlüğe girmiş yeni dil/ABI standardı değildir.
