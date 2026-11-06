# Nopen Script — Foundation decisions (NS-001)

Status: **architecture foundation, no executable language implementation**. This document records approved directions without inventing unfinished syntax or runtime semantics.

## Confirmed decisions

### Component boundary
- **Nopen Compiler is written in C#**. Its responsibility is to analyze and compile source files. It does **not** interpret source programs.
- **Nopen Runtime is written in C**. It will execute *compiled operations* and must not parse/interpret Turkish source syntax.
- The Compiler will resolve source operator symbols and aliases defined using `.no` operator files. The Runtime will dispatch **numeric operation codes**. A C `switch/case` structure is the planned basic opcode-dispatch mechanism. **Neither opcode definitions nor an executor are implemented in NS-001.**
- `.ns` is the source file extension, `.no` denotes operator files, and `Project.xml` is the project configuration filename. File schemas are not specified here.
- The designated compilation output names are `.app`, `.nbl` (Nopen Bytecode Library) and `.hardapp` (native machine-code target). **Their internal formats, ABI, and implementation details remain unapproved.**

### Values and operations
- **Every variable is a list.** A newly created variable starts as an **empty list**.
- Seven data types are planned: **Ondalıklı Sayı**, **Tam Sayı**, **Byte**, **Yazı**, **Karakter**, **Komut**, **Liste**. This list does not prescribe a concrete memory representation or conversion policy.
- Adding an empty list produces an **error**. Whether execution terminates depends on error-handling rules yet to be established.
- When adding two lists that **both contain exactly one element**, the operation is defined according to the element types. If **either list has multiple elements**, addition concatenates the lists. This does not define conversion rules or the behavior of every possible element-type pair.
- Temporary operation results reside on a **stack**; unretained results are cleaned up when appropriate. The exact lifetime and ownership rules are not finalized.

### Recognized operators and notation
| Source form | Approved intent |
| --- | --- |
| `&` | variable creation |
| `:` | assignment |
| `=` | exact value equality |
| `;` | terminates data of type **Komut** |
| `>>`, `<<` | operators for element-bearing lists / function calls |
| `ile` | alias that may be used for the `>>` / `<<` family, resolved by Compiler |
| `tut` | exists; detailed semantics not yet approved |

This table does **not** establish precedence, associativity, tokenization, grammar, operand rules, or instruction encoding.

## Open architectural questions (not to implement yet)

1. Exact grammar and parsing of operators, including `>>`, `<<`, `ile`, `;` and the relationship between a `Komut` value and a callable function.
2. The detailed behavior of `tut`; equality edge cases; precedence; scope and assignment rules.
3. Valid type-pair addition operations and coercion, overflow, precision, character and byte rules; nested-list concatenation details.
4. Error representation, error handling/recovery, and when errors terminate execution.
5. Concrete list/value representation and stack ownership, retained-result rules, cleanup, and memory safety.
6. Numeric opcode assignments, bytecode format, module interface, dispatch semantics, and compiler/runtime compatibility.
7. Internal formats and portability contracts for `.app`, `.nbl`, `.hardapp`; platform-specific native ABI and artifact packaging.
8. Schemas for `.no` and `Project.xml`, how aliases are defined and loaded, and any project/build dependency rules.

## NS-001 scope boundaries

This PR creates only compilable **CLI scaffolds**, version commands, documentation, smoke tests, and CI. It does **not** add a lexer, parser, interpreter, virtual machine, bytecode executor, or example language execution. The version string `0.0.0-foundation` is a CLI scaffold marker rather than an approved language specification version.
