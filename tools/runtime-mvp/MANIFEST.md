# NS-RUNTIME-MVP-001 | Reproducibility Manifest & Verification Evidence

- **Task Order:** `nopenstudio/NopenScript` Issue #41 (`NS-RUNTIME-MVP-001`)
- **Pinned Reference Compiler Commit (IMMUTABLE):** `3dff1aec2a5386803b89310ca51b00639b7b8962`
- **Isolated Experiment Branch:** `experiment/ns-runtime-mvp-001` (branched directly from `3dff1aec2a5386803b89310ca51b00639b7b8962`)
- **Isolated Path Scope:** `tools/runtime-mvp/**` exclusively (`Runtime/`, `Compiler/`, `Specifications/`, `Tests/`, `.github/`, and `main` untouched)
- **Status Boundary:** Experimental isolated C11 prototype only. Does **NOT** lift production `Runtime HOLD` or `CP28 feature HOLD`, and is **NOT** independent ABI/SEC006 or full Runtime acceptance.

## 1. Fixture Reproduction & Exact SHA-256 Verification

Toolchain used:
- `.NET SDK`: `10.0.115` (`ubuntu.24.04-x64`)
- Build command:
  ```bash
  dotnet build Compiler/Nopen.Compiler.csproj -c Release --disable-build-servers -m:1 --nologo
  ```
- Compile command (for each stem):
  ```bash
  dotnet Compiler/bin/Release/net10.0/Nopen.Compiler.dll compile \
    "tools/runtime-mvp/fixtures/$stem.ns" \
    -o "tools/runtime-mvp/fixtures/$stem.app" --module mvp
  ```

### Source Files (UTF-8, single trailing LF, no BOM)

| File | Bytes | SHA-256 |
|---|---:|---|
| `fixtures/01_arith_tut.ns` | 78 | `cfadfa4614017f44f4f1fcb5049580c94fad3f3720ab0d676f4497c335d76b14` |
| `fixtures/02_branch_loop.ns` | 58 | `3cf245a0bb2c2f857b36fc5557a318a44b485725dd888f917f0542edf3612e6b` |
| `fixtures/03_call_static.ns` | 59 | `99b983bd6fd5b276a2755ccf3348e439eaa6d56d63ac7a0f3a9baa6d527fe591` |
| `fixtures/04_unsupported_guard.ns` | 75 | `29db3e81fcc9037661ec63368794b7871b9fcac7ec9e8fab60cb3bbc9412b598` |

### Compiled NAPP Packages (Byte-for-Byte Match Against Issue #41 Reference)

| File | Bytes | Observed SHA-256 | Expected Match |
|---|---:|---|---|
| `fixtures/01_arith_tut.app` | 2032 | `e3aed045b4d5d2f7cd44d33a456113d7cff30b09e464a60a1c966c8a2e8d9800` | EXACT MATCH |
| `fixtures/02_branch_loop.app` | 1504 | `6a80bafe96ae0059bfcee430847002732e9043bb661d02e8a477d2b963ec530c` | EXACT MATCH |
| `fixtures/03_call_static.app` | 1640 | `7d3af57455d44f7e44c5ed677febd2e40160ecc4e7e94f0e5c2e4041f75061ec` | EXACT MATCH |
| `fixtures/04_unsupported_guard.app` | 2080 | `8d350af66f1bb61e0e08c40356f00580f54a43a906d057961d4732f2b4a6ceea` | EXACT MATCH (promoted to Block 1 positive) |
| `fixtures/05_dec_text.app` | 2576 | `fdc2b9de41a77e37a865f90ba11eead8fad9a2a05c7951eb94cfb175fe3468bb` | CP27 Block 1 |
| `fixtures/06_list_group.app` | 1888 | `52e1e3049ed06c08e3daab8b67a4dbf93b637ae2a16bc331499ba82b5b09550d` | CP27 Block 1 |
| `fixtures/07_scope_block.app` | 2048 | `f317024093a9d20643081a9f3572c1ab8d95a84dfcaf8992b915853a5ab07394` | CP27 Block 1 |
| `fixtures/08_select_child.app` | 2632 | `d9796d7e370dac7e754d472d1eef2730203c837d2f0793fd075f57e71a22f8a2` | CP27 Block 1 |
| `fixtures/09_repeat_child.app` | 4840 | `4e6cefab7defc31fd2388fb1727e97e0d2ea86221d410fd8416f4b83910d6fe0` | CP27 Block 1 |
| `fixtures/10_block2_unsupported_guard.app` | 2040 | `a659eb1d81fa49d6fdac942a9c91feef390088dec52a141c01dfecb67f0cf606` | CP27 Block 2 guard |

## 2. True Admitted Block 1 Subset vs Rejected Surfaces

- **Supported wire sections (nonempty):** `STR (1)`, `TYPE (2)`, `CONST (3: NULL/INT/DEC/BYTE/CHAR/TEXT/LIST)`, `PARAM (4, Read-only VALUE)`, `SIG (5, ordinary receiverless/destinationless)`, `FUNC (6, root + synchronous blocks + proven capture-free local callables)`, `CODE (7)`, `SOURCE (8)`, `MAP (9)`.
- **Rejected nonempty sections (pre-execution `E_UNSUPPORTED_MVP` or `E_FORMAT`):** `IMPORT (10)`, `EXPORT (11, E_FORMAT for .app)`, `GLOBAL (12)`, `POLICY_REQUEST (13)`, and `NNBL` magic.
- **Admitted opcodes (42):** `NOP`, `CONST`, `DROP`, `DUP`, `LOCAL`, `SLOT_REF`, `NEW`, `BIND`, `CHILD`, `NEW_CHILD`, `READ`, `PARAM`, `LIST`, `GROUP`, `SELECT`, `ROW_TARGET`, `REPLACE`, `DESTROY`, `CLEAR_ROW`, `MAKE_ARG`, `ENV_ENTER`, `ENV_EXIT`, `EXEC_BLOCK`, `IS_INIT`, `HAS_CHILD`, `APPEND`, `SET_PAYLOAD`, `MARK_SPAN`, `ADD`, `SUB`, `MUL`, `DIV`, `NEG`, `EQ`, `NOT`, `READ_ROW`, `JUMP`, `BR_FALSE`, `REPEAT_MARK`, `EMIT`, `END`, and proven `CALL_REF`.
- **Rejected opcodes (Block 2+, pre-execution `E_UNSUPPORTED_MVP`):** `GLOBAL`, `HOST_REF`, `SELF`, `DESTINATION`, `MAKE_ROW_ARG`, `PARAM_REF`, `PARAM_ROW`, `PREP_INNER`, `CALL_STATIC`, `CALL_IMPORT`, `CALL_INNER`.
- **Normative ABI enum separation:** `np_status` contains **only** normative ABI 1.1 codes `NP_OK (0) .. NP_E_NOT_CALLABLE (18)`. Prototype diagnostics (`E_UNSUPPORTED_MVP`, `E_TIMEOUT`, `E_OOM`, `E_VERIFY_LIMIT`) live in a separate `mvp_proto_diag_t` field.

## 3. Build, Sanitizer & Test Outcomes

- **GCC 13.3.0 (`gcc -std=c11 -Wall -Wextra -Werror -O1 -g -fno-fast-math -ffp-contract=off -fsanitize=address,undefined`):**
  - Command: `make -C tools/runtime-mvp CC=gcc clean all test cli-smoke`
  - Result: **EXIT 0**, 0 warnings, 0 ASan/UBSan/LSan errors, **PASS=32 FAIL=0 BLOCKED=0 NOT_RUN=0 TOTAL=32** (10 real CP27 fixtures + 8 mandatory negative cases + 4 SEC006 security suites + 4 Block 1 synthetic unit suites + 6 Block 1 negative security suites).

## 4. Remaining Risks & Explicit Exclusions

- No tracing mark/sweep GC (bounded bump arena only; sufficient for isolated prototype, not production memory reclamation).
- Block 2+ features (captured closures, `REF`/`ROW` call parameters, `GLOBAL`, `HOST_REF`, `SELF`, `DESTINATION`, `CALL_STATIC`/`IMPORT`/`INNER`, `.nbl` linking, native `NPM2` modules) remain strictly rejected pre-execution with `E_UNSUPPORTED_MVP`.
- Independent ABI audit, SEC006 security review, and full production Runtime implementation remain outside this isolated experiment.
