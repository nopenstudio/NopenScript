# Nopen Script: Syntax Prototype v0.1

> **Status: conceptual / NOT EXECUTABLE.** **For the latest hybrid default operator spellings, see the final section (2026-11-06); older tables preserve the design history.** This is a preservation record of the project owner's language design as of 2026-11-06, plus clearly marked illustrative spellings. No existing compiler/runtime is claimed to accept these examples. It is **not** an instruction to implement unapproved semantics.

## The entire language model: three building blocks

1. **Nesneler (Objects):** ordered list-like containers. Every variable denotes an object. Newly created variables start with an empty list.
2. **Veriler (Data):** exactly eight planned kinds: **Ondalıklı Sayı**, **Tam Sayı**, **Byte**, **Yazı**, **Karakter**, **Komut**, **Liste**, **Macro Name**.
3. **Operatörler (Operators):** all language actions, including creation, assignment, comparisons, conditional flow, function-like calling, and retaining results. Constructs such as `eğer` or `tut` are operators, **not** a separate fourth class of language building blocks.

Compiler-internal AST, bytecode, and parsing metadata do not count as user-visible language building blocks.

## Compiler / Runtime boundary

- **Compiler (C#):** reads `.ns` sources, the project's `.nt` alias table, and project metadata. Resolves names, symbolic operator spellings, and aliases at compile time. **No interpreter in the compiler.**
- **Runtime (C):** executes compiled operations and manages objects, values, and temporary results. The planned bytecode dispatcher uses a C `switch/case`. The Runtime must not interpret Turkish source syntax.
- The original operator **spellings** need not appear in bytecode or native machine code. Executable **semantics** necessarily remain represented as opcodes, native operations, or runtime calls.
- Outputs planned for the compiler: `.app`, `.nbl`, `.hardapp`. Their internal formats are **not yet defined**.

## Project shape (owner's latest proposal)

```text
İlk Projem/
├── İlk Projem.xml
├── İlk Projem.nt
├── Kaynak.ns
└── Rastgele İsim.ns
```

- `.ns`: Nopen Script source.
- `<project name>.xml`: project configuration. **The XML schema shown here is illustrative, not approved.**
- `<project name>.nt`: **Nopen Table**, editable as plain text or as a table in Nopen Editor.
- Earlier foundation drafts referenced `.no` and `Project.xml`. **The owner's newer design uses `.nt` and `<project name>.xml`; reconcile those older references before implementation.**

## Nopen Table: names extend, not replace

Example `İlk Projem.nt`:

```text
& oluştur
₺ eğer
>> ile
+ ekle
```

Each row associates an operator's existing **symbol** with a permitted **additional spelling**; it does **not** change implementation or semantics. Thus `+` and `ekle` may denote the same operator. `+ topla` is another possible choice in a different table. Both the symbol and its alias remain usable.

A built-in operator may itself use a Turkish word (e.g. `tut`), depending on eventual language design. The list of built-ins, escaping, conflicts, case sensitivity, and multiple aliases per symbol are **open**.

## Operators and established intent

| Spelling / symbol | Intent | Maturity |
| --- | --- | --- |
| `&` | Create object / variable; also create an argument-bearing function-like object | agreed principle |
| `:` | Assignment; may introduce an assigned body after a function declaration | agreed principle; exact grammar open |
| `;` | Finish a `Komut` datum / sentence | agreed principle; precise grammar open |
| `=` | Exact value equality | agreed; cross-type/nested equality details open |
| `+` | If both objects contain **one** element, type-dependent addition. If **either** has multiple elements, concatenate the lists. Adding an **empty** list produces an error. | agreed core; type pairs/errors open |
| `>>`, `<<` | Argument-bearing list / function calling | agreed family; direction and precedence open |
| `ile` | Sample alias of `>>` through `.nt` | proposed usage from owner's example |
| `₺` / `eğer` | Conditional flow as operator | sample binding from owner |
| `tut` | Retain/append a temporary result to an object | agreed intent; operands and exact effect open |

Results of operations live temporarily on a stack. Unless consumed or retained appropriately, temporary results are cleaned up. **This does not yet resolve persistent object ownership, copying, aliasing, or stack-frame lifetimes.**

## Macro Name: eighth data kind and declaration names (CORRECTED)

**`Macro Name` is the eighth Nopen Script data kind**, a string-like kind with a special role in the C# Compiler. It is delimited by **literal pipe characters**: `|İsim|`. These pipes are real source syntax, **not** documentation placeholders. The prior v0.1 draft mistakenly erased them; this version corrects that.

The creation operator `&` **must receive a Macro Name after it**. Without that name datum, the Compiler cannot identify the object to create. This requirement applies even to elementary variable declarations. A declaration such as `& Cam;` is therefore invalid in this prototype; it must be `&|Cam|;`.

Syntax illustrated by the owner:

```text
&|Değişken İsmi|;
&|Argümanlı Fonksiyon|, |Argüman 1|, |Argüman 2|;
```

Example of a declaration with argument Macro Names and a body:

```text
&|Toplamı Göster|, |Sol|, |Sağ|: {
    &|Sonuç|;
    Sonuç: Sol + Sağ;
    Sonuç ile Görüntü.Yazdır;
}
10, 20 ile Toplamı Göster;
```

`Macro Name` is a language data kind even though its primary purpose is compile-time naming. **Do not assume** its name strings must be retained in the bytecode or have a specific C Runtime representation. References in expressions (such as `Sonuç` or `Cam'ın 2.'si`) are left in their original conceptual form because their exact name-reference grammar is not yet confirmed. The owner allows an argument-bearing creation to close with `;`, or `:` to assign a body. Argument passing, returns, and `<<` orientation remain open.

## Examples checked against the stated model

### Empty object, assignment and single-element arithmetic

```text
&|A|;
A: 10;
&|B|;
B: 20;
&|Sonuç|;
Sonuç: A + B;
```

Illustrative semantic result: `Sonuç = [30]` if both operand values are single `Tam Sayı` elements.

### List concatenation

```text
&|Sol|;
Sol: { 10; 20; }
&|Sağ|;
Sağ: { 30; 40; }
&|Tümü|;
Tümü: Sol + Sağ;
```

Illustrative result: `Tümü = [10, 20, 30, 40]`. Brace- and item-separator grammar is provisional.

### Empty list error

```text
&|Boş|;
&|Sayı|;
Sayı: 5;
Boş + Sayı;
```

**Expected error**, not `[5]`. Whether execution stops depends on error-handling rules, which remain open. This example is a **negative test**, not included in the runnable-looking `Kaynak.ns`.

### Original “Cam” demonstration and condition

See `Examples/İlk Projem/Kaynak.ns`. This preserves `Cam'ın 2.'si`, `₺` conditional flow, `Madde.Kırılganlık`, and `Görüntü.Yazdır`. Names in the `Madde` and `Görüntü` namespaces are illustrative and no standard library contract is asserted.

### Temporary outputs and `tut`

```text
&|Korunan Sonuçlar|;
10 + 20 tut Korunan Sonuçlar;
```

**Provisional operand order and spelling:** this is a syntax illustration, not an approved rule for whether `tut` appends an element, appends a flat result list, or preserves a nested list.

## Eight data types in the companion example

`Examples/İlk Projem/Rastgele İsim.ns` sketches the seven runtime-oriented categories, while every `&|...|` declaration demonstrates the eighth, **Macro Name**:

| Kind | Proposed demonstration | Status |
| --- | --- | --- |
| Tam Sayı | `13` | illustrated |
| Ondalıklı Sayı | `3.14` | decimal literal grammar unapproved |
| Byte | `0x2A` | literal grammar unapproved |
| Yazı | `"Nopen Script"` | escaping grammar unapproved |
| Karakter | `'N'` | literal grammar unapproved; separate from apostrophe in Turkish access notation |
| Liste | `{ 13; 3.14; "Nopen Script"; }` | representation/brace grammar unapproved |
| Komut | `&|Komut Örneği|: { ... }` | exact body vs datum semantics unapproved |
| Macro Name | `|Komut Örneği|` inside creation | required compiler-relevant name datum, delimited by literal pipes |

**Do not build a parser from these illustrative literal spellings until the language owner confirms them.**

## Design questions remaining, not silently settled

1. Literal `|...|` is confirmed as Macro Name: how do name references, escaping, and nested/Unicode Macro Names work? Which separators are legal for declarations, list items, arguments and commands?
2. How are **Komut** values distinguished from a list of commands or a block using braces?
3. What are exact semantics and argument placement for `tut`, `<<`, results, and function returns?
4. Are names with spaces always allowed? What are Unicode normalization, operator lexing, precedence and associativity rules?
5. What is the concrete literal syntax for Byte, Karakter, Ondalıklı Sayı, Liste and nested Liste?
6. How do copying, sharing, scope, stack cleanup, and error propagation work?
7. Are equality rules type-strict recursively? What are valid mixed numeric operations and overflow rules?
8. What are the approved XML schema, `.nt` encoding/collision rules, bytecode ABI and output formats?

## Scope and integration safety

The examples are **conceptual demo files suitable for a website showcase**, not guaranteed-compilable programs. This documentation branch is intentionally separated from **NS-001 Foundation A0**, which is under independent review. No compiler implementation, runtime behavior, CI configuration, or executable-format decision is changed here.

## Latest operator-default decision: hybrid syntax (2026-11-06)

**This section supersedes older default-spelling examples above where they conflict.**

The project owner selected a **hybrid default**: conventional arithmetic operators **`+`, `-`, `/`, `*`** remain symbolic. Nopen-specific default operator words include **`Oluştur`, `Tut`, and `Al`**. Assignment **`:`**, exact equality **`=`**, and object/list delimiters **`{ }`** are retained. Curly braces are preferred over conventional list brackets **`[ ]`**.

- A normal declaration now appears as `Oluştur |Cam|;`, where `|Cam|` is the required **Macro Name datum** and the pipe characters are literal.
- The earlier `&|Cam|;` spelling records the historical prototype. Whether **`&` remains as a built-in equivalent or alias** is not yet decided. Do not assume that old spelling is valid in the new default.
- `Tut` remains a retention operator; exact operand order and retention behavior are still unspecified.
- `Al` is proposed as a named Nopen operator, but **its operand grammar, semantics and relationship to `>>`, `<<`, and object index access have not been defined**. Do not implement it from a guess.
- The owner has **not** decided case-sensitivity, interaction with `.nt` aliases, or how `₺`/conditional flow is spelled by default. Until confirmed, keep existing conditional example as an illustration, not a conformance rule.
- `.nt` adds alternative operator names, without changing behavior, and no longer needs to declare `& oluştur` merely to provide the default word `Oluştur`.

**The `Examples/İlk Projem` demo files have been updated to this new default.** They are still conceptual, not executable grammar tests.


## Owner clarification: remove speculative `Al`; postfix `ise` and list assignment (2026-11-06)

**This section overrides earlier references to `Al` as a default language operator, and earlier assumptions about `eğer`/the `₺` conditional.** Historical examples above may remain for archaeology, but MUST NOT be treated as a runnable or normative grammar.

### Confirmed by project owner

1. **`Al` is not part of the confirmed built-in operator set.** It was an uncommitted, arbitrary suggestion. Remove it from implementation plans; do not reserve its keyword without a future explicit decision.
2. The conditional operator is **postfix `ise`**, **not `eğer`**. Owner's exact shape: `10 = 9 ise:`. A conditional block after the colon is plausible but body grammar remains to be approved. In this illustration the equality expression is false.
3. **`:` is assignment to an object whose logical value is a list**. Objects retain the language-level list model. The owner is open to scalar assignment or optimized single-element representation for performance; whether `X: 10;` is formally shorthand for a one-element list is NOT YET RATIFIED.
4. **Repetition over a list uses a `tekrarla` concept**, rather than requiring `Al`. The owner's wording is that telling the list to `tekrarla` should suffice for a loop. **Exact operator placement, body grammar, iteration values, mutation behavior and control flow remain open.**
5. Former `₺ eğer` alias row in the illustrative `.nt` sample is historical, **not an approved conditional**. The older `eğer` keyword is not the default conditional.

### Technical recommendation under discussion (not approved semantics)

- Retain a single list abstraction for all objects, allowing **single data assignment as singleton-list shorthand** for usability.
- Optimize singleton storage internally in the C Runtime if benchmarks justify it; internal representation need not mirror source-level list structure.
- Postfix conditional example (conceptual only):

```text
10 = 9 ise: {
    // Conceptual body: this would be skipped because the condition is false.
}
```

### Next owner decisions

- Whether `X: 10;` is approved singleton-list shorthand, or a scalar assignment has different meaning.
- Exact `tekrarla` syntax: list-before-operator or operator-before-list; where the current element is bound; behavior if the list changes while looping.
- What `ise:` binds to, with and without braces; optional else form, scope, and truthiness/boolean result policy.
- Exact lifetime and behavior of `Tut` as a distinct operator.


## Owner-provided concrete example: `tekrarla` inside a function (2026-11-06)

**This latest owner's example supersedes the prior assumption that `tekrarla` necessarily iterates over a list or requires a number operand.** Preserve the exact source as supplied, including lowercase `oluştur`:

```text
oluştur |Fonksiyon|, |arg|: {
    arg = 10 değil ise: tekrarla;
    "başarılı" >> Konsol.Kayıt;
}
```

### Confirmed *syntax intentions* from this example
- `tekrarla;` is written as a **standalone command** inside a function-like body. No explicit repeat count or list argument is written.
- `değil` appears as negation in `arg = 10 değil ise:`; the owner's expected grouping is *plausibly* `(arg = 10) değil`, but grammar/precedence must be owner-confirmed, not assumed.
- `ise:` attaches to a condition with a single-command body (`tekrarla;`) in this example, so braces may not be required after every condition.
- `"başarılı" >> Konsol.Kayıt;` is the owner's example of forwarding/calling for console output. This does not by itself finalize all `>>`/`<<` call semantics.
- `oluştur` is lowercase here; whether operator keywords are case-insensitive or this is an alias of `Oluştur` is still undecided.

### Critical semantic ambiguity: do not implement before owner's answer

**What does `tekrarla;` restart?** The entire current function from its beginning, the enclosing command block, the most recent `ise` body, or some implicit iteration context? Does it reuse existing arguments/values or advance/update them?

If `tekrarla;` restarts the whole function with unchanged `arg`, the example with `arg=9` would indefinitely repeat, and the console output would not be reached; with `arg=10`, the condition is false and the message would be emitted once. This is a **hypothetical consequence**, not an approved runtime rule.

Do not insert implicit increments or mutate argument lists automatically without owner's decision.

**Status:** owner example recorded, precise repeat target / argument state / conditional binding / precedence pending.
