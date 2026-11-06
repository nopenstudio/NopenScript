# NS-002 | Controlled legacy reuse matrix

**Source anchor:** all paths below are relative to `Legacy/v0.6.0/` at pinned `5cc687c0bc95c0519e6e9381057875f96c0f9e8b` (not a moving branch).  
**Approval boundary:** this is an **audit recommendation**, not authorization to edit modern production code or to freeze language grammar. See [audit](LEGACY-AUDIT.md), [roadmap #3](https://github.com/nopenstudio/NopenScript/issues/3), [control #20](https://github.com/nopenstudio/NopenScript/issues/20).

**Labels:** REUSE = direct reusable piece with unchanged semantics and measured tests; ADAPT = reuse *design ideas*, rewrite with new contracts and tests; ARCHIVE = retain historical reference only; DISCARD = explicitly prohibit or replace the implementation. The labels describe a **proposed disposition**, not proof of integration.

| Source / proposed class or function | Disposition | Evidence, benefits and risks | Rewrite/verification prerequisite; cost |
| --- | --- | --- | --- |
| `ConfigInfo.cs`, `ConfigInfo.versiyon` | **ARCHIVE** | Simple constant-like metadata, P01 PASS; mutable public field L9-L11. Current build metadata is independent | Replace with build/version stamping if needed; **low** effort |
| `DataInterface.cs`, `Denetle` | **DISCARD** | Tiny quote stripper P02 PASS but empty input/unterminated strings N01/N02 defective (L11-L14) | Create bounds-checked lexer/string literal handling *after grammar freeze*; **low** code volume, tests necessary |
| `Etken.cs`, `Etken(İsim, ID)` | **ADAPT** | Name/ID registry idea P03 PASS; mutable `VeriDeposu`, `KomutDeposu` and flags L12-L24 untyped and coupled | Distinct compiler symbol IDs, immutable metadata, no runtime values; **medium** |
| `NopenCompilerConfig.cs`, `Oluşturucu`, path parsing | **ARCHIVE** | Old macro lookup and file discovery exist L230-L329, but legacy `.ncc` path, dynamic loading L93-L106 and blanket catch L299-L314; full build fails L7 | New named XML project schema, `.nt` aliases, explicit safe dependency resolution. Rewrite from scratch; **high**, security-sensitive |
| `NopenInterpreter.cs`, `Çalıştır`, `Tetikleyici` | **DISCARD** | C# source interpreter L14-L35 incompatible with compile-only architecture; reflection L90-L105 and error suppression L37-L72. Execution deliberately not tested | **Never import into production Compiler**; C compiled-operation runtime is a distinct future task; **not applicable** |
| `NopenCompiler.cs`, `Nodes`, `Factors` | **ADAPT** (concepts only) | Old length-prefixed text L70-L78, per-node serialization L39-L106 could inform tests; current `.nbf/.nbn`, `BitConverter`, opaque opcodes L21-L36 are unusable as current ABI | Wait for approved versioned bytecode/values, bounds, endianness, deterministic encoding, negative loader tests; **high**, critical |
| `NopenLexer.cs`, `Pointer` | **ADAPT** | Scanner/delimiter state is a useful concept L27-L94; P05 PASS, EOF bug N04, `|Cam|` misclassified C01; prefix matching L97-L194 brittle | New grammar-driven scanner with Unicode and source spans, eight-type Macro Name syntax, modern operators and `.nt` alias contract; **high** |
| `NopenNode.cs`, `NopenNode` and AST collection fields | **ADAPT** | Tagged-data/tree concept L12-L35; integer construction P04 PASS; `doğru` mismatch N03; lacks Byte/Macro Name and guaranteed list-object semantics | Separate typed compiler AST from C runtime values, handle all eight kinds and ownership without legacy numeric tags; **medium-high** |
| `NopenParser.cs`, `Builder`, `Parser` | **ADAPT** (concepts only) | Grouping into nested statements/lists L23-L100 relevant; N05 tuple parsing and N06 list-alias bugs; no robust nesting/span tracking | Rewrite under approved grammar, stable AST ownership and negative tests for EOF, nesting, malformed input; **high** |

**Direct, unmodified production reuse approved by this audit: none.** The six-source diagnostic build does **not** imply six safe production components; the full historical compile failed. No historic bytecode opcode, memory layout or file extension has been accepted as a current runtime/ABI contract.

## Compatibility dependencies and order of work

| Future gate, not NS-002 implementation | Source to mine for concepts | Acceptance required before adaptation |
| --- | --- | --- |
| G1 grammar / aliases | Lexer `Pointer`, parser grouping | Owner-approved `Oluştur \|Macro Name\|`, hybrid `+ - * /`, `Tut`, `Al`, `=`, `:`, `{}`, `.nt`; draft PR #2 sample code is **not** executable grammar |
| G1 values and bytecode contract | Node discriminated tags, compiler `Nodes` | Eight approved kinds (including Byte, Komut, Macro Name), list-backed variables, explicit conversions, errors and stack cleanup; versioned data layout/ABI |
| G2 lexer/parser | Lexing loop and AST grouping *ideas* | Location-bearing diagnostics, regression suite for all known N01-N06 risks, unambiguous macro literal `|...|`, no C# interpretation |
| G2 serializer / C VM | Old serializer only as anti-regression reference | Approved numeric opcodes; C `switch/case` compiled operation dispatch; format/endianness/length checks; never decode legacy `.nbf/.nbn` by assumption |
| G3 project loading | Old path lookup only as behavior to avoid | Secure XML-named project convention, `.nt` aliases that do not alter built-in meaning, module dependencies by explicit policy |

## Benefit, cost and risk priorities

1. **P1: typed AST design research** from `NopenNode` and **P1: scanner regression inputs** from `NopenLexer`. Benefit: bounded, measurable unit tests; cost: medium-high; risk: high if old type tags or syntax are reused unchanged. Do **not** implement during NS-002.
2. **P2: parser/tree grouping regression set** from `NopenParser`. Benefit: reproducible nesting/list failure inputs; cost: high; risk: high from aliased lists and malformed numeric tuples.
3. **P3: serialization invariants** from `NopenCompiler.Nodes/Factors`. Benefit: recognition of hazards and candidate encoding test dimensions; cost: high; risk: critical because no versioned C ABI exists yet.
4. **No import:** `NopenInterpreter` and reflective config loader; old quote-strip utility; mutable version data. Historical context only, or replace entirely.

## Acceptance rules for future reuse proposals

- Require an explicit, approved architecture contract **before** importing/adapting.
- Each proposed algorithm needs positive + negative tests against the canonical grammar/spec, independent reviewer and single HEAD SHA; existing diagnostic tests do not replace language conformance.
- No production change in NS-002; particularly leave `Compiler/`, `Runtime/`, `Specifications/`, `Tests/` and existing foundation CI untouched.
- Maintain archive branch/source integrity and report any CI green result as **audit probe green**, not as compiler functionality.
