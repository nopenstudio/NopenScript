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
| `fixtures/04_unsupported_guard.app` | 2080 | `8d350af66f1bb61e0e08c40356f00580f54a43a906d057961d4732f2b4a6ceea` | EXACT MATCH |

## 2. True Admitted MVP Subset vs Rejected Surfaces

- **Supported wire sections (nonempty):** `STR (1)`, `TYPE (2)`, `CONST (3, scalar INT/BYTE/CHAR)`, `PARAM (4, scalar Read-only VALUE)`, `SIG (5, ordinary receiverless/destinationless)`, `FUNC (6, root + proven capture-free local callable)`, `CODE (7)`, `SOURCE (8)`, `MAP (9)`.
- **Rejected nonempty sections (pre-execution `E_UNSUPPORTED_MVP` or `E_FORMAT`):** `IMPORT (10)`, `EXPORT (11, E_FORMAT for .app)`, `GLOBAL (12)`, `POLICY_REQUEST (13)`, and `NNBL` magic.
- **Admitted opcodes (26):** `NOP (0x00)`, `CONST (0x01, INT/BYTE/CHAR)`, `DROP (0x02)`, `DUP (0x03)`, `LOCAL (0x04, depth 0 only)`, `SLOT_REF (0x06)`, `NEW (0x07, local LIST or root-local KOMUT)`, `BIND (0x08)`, `READ (0x0C, role 2 only)`, `PARAM (0x0E, role 2 VALUE scalar)`, `MAKE_ARG (0x17, mask 2 scalar)`, `IS_INIT (0x1B)`, `MARK_SPAN (0x1F)`, `ADD (0x20)`, `SUB (0x21)`, `MUL (0x22)`, `DIV (0x23)`, `NEG (0x24)`, `EQ (0x25)`, `NOT (0x26)`, `JUMP (0x30)`, `BR_FALSE (0x31)`, `REPEAT_MARK (0x32)`, `EMIT (0x33)`, `END (0x34)`, and `CALL_REF (0x42)` **strictly gated by the 5-point full-package static provenance proof + live ABI §8.4 runtime checks**.
- **Rejected opcodes (pre-execution `E_UNSUPPORTED_MVP`):** `GLOBAL`, `CHILD`, `NEW_CHILD`, `HOST_REF`, `SELF`, `DESTINATION`, `LIST`, `GROUP`, `SELECT`, `ROW_TARGET`, `REPLACE`, `DESTROY`, `CLEAR_ROW`, `ENV_ENTER`, `ENV_EXIT`, `EXEC_BLOCK`, `HAS_CHILD`, `APPEND`, `SET_PAYLOAD`, `MAKE_ROW_ARG`, `PARAM_REF`, `PARAM_ROW`, `READ_ROW`, `PREP_INNER`, `CALL_STATIC`, `CALL_IMPORT`, `CALL_INNER`.
- **Normative ABI enum separation:** `np_status` contains **only** normative ABI 1.1 codes `NP_OK (0) .. NP_E_NOT_CALLABLE (18)`. Prototype diagnostics (`E_UNSUPPORTED_MVP`, `E_TIMEOUT`, `E_OOM`, `E_VERIFY_LIMIT`) live in a separate `mvp_proto_diag_t` field.

## 3. Build, Sanitizer & Test Outcomes

- **GCC 13.3.0 (`gcc -std=c11 -Wall -Wextra -Werror -O1 -g -fsanitize=address,undefined`):**
  - Command: `make -C tools/runtime-mvp CC=gcc clean all test cli-smoke`
  - Result: **EXIT 0**, 0 warnings, 0 ASan/UBSan/LSan errors, **PASS=16 FAIL=0 BLOCKED=0 NOT_RUN=0** (4 positive fixtures + 8 mandatory negative cases + 4 SEC006 closure test groups, with finding 2 also covered in `NEG-6`).
- **Clang 18 (`CC=clang`):**
  - Compiled all C11 translation units with `-std=c11 -Wall -Wextra -Werror` cleanly, but linking `-fsanitize=address,undefined` failed due to missing `libclang_rt.asan-x86_64.a` on host (`NOT_RUN` for Clang sanitizer execution; GCC ASan/UBSan executed and passed).

### Actual Fixture Execution / Refusal Results

| Fixture | Outcome | Observed Channels / Diagnostic |
|---|---|---|
| `01_arith_tut.app` | **PASS (executed)** | `steps=27`, `arena=39824 B`, `ROOT_OUTGOING=[8]`, `ROOT_INCOMING=[]` |
| `02_branch_loop.app` | **PASS (executed)** | `steps=16`, `arena=39424 B`, `ROOT_OUTGOING=[1]`, `ROOT_INCOMING=[]` |
| `03_call_static.app` | **PASS (executed via proven `CALL_REF 0x42`)** | Verified `PROVEN_CALL_REF pc=13 -> FUNC[1] (slot=0)` + live ABI §8.4 checks; `steps=18`, `arena=39696 B`, `CALLEE_OUTGOING[func=1 inv=2]=[7]`, `ROOT_INCOMING=[7]` (shared single event `seq=1`), `ROOT_OUTGOING=[]` |
| `04_unsupported_guard.app` | **PASS (pre-execution refusal, NOT executed)** | ABI Pass 1: `VERIFY_OK`; MVP Pass 2: `E_UNSUPPORTED_MVP` at `func=0 pc=7` (`ENV_ENTER`), `exit_code=20`, 0 instructions executed, 0 side effects |

### Actual 8 Mandatory Negative Cases (Mutated Test Inputs Only)

| ID | Description | Observed Result |
|---|---|---|
| `NEG-1` | Bad magic (`XAPP`), major=2, minor=0 | **PASS** (`E_FORMAT`, `E_FORMAT`, `E_FORMAT`) |
| `NEG-2` | Nonzero header/section/opcode flags & reserved | **PASS** (`E_FORMAT` × 4) |
| `NEG-3` | Offset u64 overflow, overlap, nonzero pad byte, truncated EOF | **PASS** (`E_FORMAT` × 4) |
| `NEG-4` | Out-of-bounds JUMP (`PC 99`), cross-function JUMP (`FUNC[0] -> FUNC[1]`) | **PASS** (`E_VERIFY`, `E_VERIFY`) |
| `NEG-5` | Stack underflow, `V/L` mismatch, `V/A` mismatch, incompatible CFG join | **PASS** (`E_VERIFY` × 4) |
| `NEG-6` | Unknown opcode `0xFE` + mutable/captured/tainted `CALL_REF` (all pass ABI Pass 1, fail MVP Pass 2) | **PASS** (`E_FORMAT` + 3× `E_UNSUPPORTED_MVP`, 0 steps executed) |
| `NEG-7` | Infinite repeat+emit loop exhausting `max_steps=2000` | **PASS** (`abi=E_STOP`, `proto=E_TIMEOUT`, `visible_out=0`) |
| `NEG-8` | Repeating+emitting loop exhausting `65536 B` bounded arena at step 1237 | **PASS** (`abi=E_RESOURCE`, `proto=E_OOM`, `visible_out=0`) |

## 4. Remaining Risks & Explicit Exclusions

- No tracing mark/sweep GC (bounded bump arena only; sufficient for narrow prototype, not production memory reclamation).
- Floating-point (`DEC`) arithmetic is not implemented in `ADD..DIV` (only checked signed 64-bit integer / promoted `BYTE`); `DEC` operands return `E_TYPE` rather than silently miscomputing.
- `CALL_REF` admission is intentionally restricted to root-to-leaf capture-free immutable local callables with Read-only scalar `VALUE` arguments; nested calls, closures capturing outer slots, mutable slots, `Configure`, `REF`, `ROW`, `CHILD`, `NEW_CHILD`, `EXEC_BLOCK`, `IMPORT`, `GLOBAL`, `POLICY_REQUEST`, and native modules are strictly rejected before execution.
- Independent ABI audit, SEC006 security review, and full production Runtime implementation remain outside this isolated experiment.
