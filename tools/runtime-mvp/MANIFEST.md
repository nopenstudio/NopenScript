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
| `fixtures/10_block2_unsupported_guard.app` | 2040 | `a659eb1d81fa49d6fdac942a9c91feef390088dec52a141c01dfecb67f0cf606` | CP27 Block 2 (promoted capturing closure) |
| `fixtures/11_nbl_math.nbl` | 888 | `070d1f06706e70f63719022a922adc36cc9ee4f7fd24704b491c1a9359b499d1` | CP27 Block 2 (`NNBL` library export) |
| `fixtures/11_nbl_caller.app` | 1744 | `6064f31a952c34293ae5b3bf8ac798e819bba9a7e56d5c1379e3d942b0abf58c` | CP27 Block 2 (`CALL_IMPORT` caller) |
| `fixtures/12_gc_stress.app` | 6848 | `cd476424c6f8d0026547644d037c2b43fa7c245fc4f24fde371a4aaba1d019cd` | CP27 Block 2 (250-iter GC stress) |
| `fixtures/13_block3_native_guard.app` | 1176 | `b06781a35fb6080fd0fc2d03f861134558a41f127b327360272ee3a591c5ff2f` | CP27 Block 3 (promoted native `NPM2` positive) |
| `fixtures/14_e2e_session.ns` | 190 | `27a1e852a01cd24151cd234464c83c4f744bd88a65d0b7ae44d0908388f91d13` | CP27 Block 3 E2E session source |
| `fixtures/14_e2e_session.app` | 5160 | `be03cf6466e604b8310b5ce02c679e094c8b48adc7a486e19f1d842306492384` | CP27 Block 3 E2E (`.nbl` + `NPM2` `.so`) |
| `fixtures/std_native.npm2` | 305 | `d432e31fcd26b5711adc39a869e78074a4824b74ec1636649c22efb33086188e` | Canonical `NPM2` manifest (`demo`) |

## 2. Full ABI 1.1 Runtime 1.0 Candidate Surface (Blocks 1–3 Complete)

- **Supported wire sections (13/13):** `STR (1)`, `TYPE (2: scalar/LIST/RESULT/NOMINAL)`, `CONST (3: NULL/INT/DEC/BYTE/CHAR/TEXT/LIST)`, `PARAM (4: VALUE/REF/ROW)`, `SIG (5: ordinary/external/inner)`, `FUNC (6: root/blocks/capturing closures)`, `CODE (7)`, `SOURCE (8)`, `MAP (9)`, `IMPORT (10: .nbl providerKind==1 + NPM2 native providerKind==2)`, `EXPORT (11: NNBL libraries)`, `GLOBAL (12)`, `POLICY_REQUEST (13: default-DENY host policy gate + O(1) revocation epoch)`.
- **Admitted opcodes (53/53 — 0 missing):** All 49 ABI 1.1 §5 table opcodes plus all 4/5 prose extensions (`IS_INIT`, `HAS_CHILD`, `APPEND`, `SET_PAYLOAD`, `MARK_SPAN`).
- **Native Bridge (`NPM2` / `nopen_native_v1`):** TOCTOU-safe `open(..., O_RDONLY | O_NOFOLLOW | O_CLOEXEC)` + `fstat` regular file check + FIPS 180-4 SHA-256 over open fd + `dlopen("/proc/self/fd/<fd>")`, transactional `np_api_v1` journal with read-your-own-writes overlay and atomic commit/discard, default-DENY allowlist, `O(1)` revocation epoch, non-reentrancy lock, and single-thread owner verification.
- **Memory model:** Deterministic root-tracing Mark/Sweep GC with generation-checked handle table, shadow roots, threshold-based auto-collection, and GC retry before deterministic `NP_E_RESOURCE` / `MVP_PROTO_OOM` (0 side effects).
- **Normative ABI enum separation:** `np_status` contains **only** normative ABI 1.1 codes `NP_OK (0) .. NP_E_NOT_CALLABLE (18)`. Prototype diagnostics (`E_UNSUPPORTED_MVP`, `E_TIMEOUT`, `E_OOM`, `E_VERIFY_LIMIT`) live in a separate `mvp_proto_diag_t` field.

## 3. Build, Sanitizer & Test Outcomes

- **GCC 13.3.0 (`gcc -std=c11 -Wall -Wextra -Werror -O1 -g -fno-fast-math -ffp-contract=off -fsanitize=address,undefined`):**
  - Command: `make -C tools/runtime-mvp CC=gcc clean all test cli-smoke`
  - Result: **EXIT 0**, 0 warnings, 0 ASan/UBSan/LSan errors, **SUMMARY: PASS=51 FAIL=0 BLOCKED=0 NOT_RUN=0 TOTAL=51** (14 real CP27 fixtures + 8 mandatory negative cases + 4 SEC006 security suites + 4 Block 1 unit + 6 Block 1 negative + 3 Block 2 unit + 5 Block 2 negative + 1 Block 3 unit + 6 Block 3 negative security suites).

## 4. Production `Runtime/` Promotion Checklist

Promotion from isolated `tools/runtime-mvp/` to production `Runtime/` requires governance review and completion of all gates below:

- [x] **Loader & Wire Security:** All 13 ABI 1.1 sections, strict canonical sorting, bounds/DoS caps (`STR`/`CONST` pre-alloc bounds, exact `maxStack`, zero reserved/flag bytes).
- [x] **Two-Pass Verifier:** Pass 1 full ABI typed stack + CFG validation; Pass 2 provenance/borrow-escape analysis (`prov_cell_join` escape closure, `Lrow` pre-exec rejection, bounded `verify_steps_used`).
- [x] **Deterministic Mark/Sweep GC:** Root-tracing GC across operand stack, frames, envs, globals, closures, `tut` channels, policy host refs, and native tokens; verified under 16 KiB–64 KiB caps with 0 ASan/LSan leaks.
- [x] **Capability, Policy & Native FFI Security:** Default-DENY `POLICY_REQUEST` & native allowlist, `O_NOFOLLOW` + fd SHA-256 TOCTOU-safe `.so` loader, `O(1)` revocation epochs propagated through `HOST_REF`/`NEW_CHILD`/`BIND`/`EMIT`, non-reentrancy + cross-thread denial, transactional journal discard on native error/NaN/invalid tag (0 visible side effects).
- [x] **CLI & E2E Artifact:** `napp_mvp` (`run`, `verify`, `disasm`, `--lib`, `--native`, `--allow-policy`, `--max-mem`, `--max-steps`) + `libnopen_std_native.so` + CP27-compiled `14_e2e_session.app` verified in `cli-smoke`.
- [x] **ABI 1.1 Opcode Coverage (53/53 — 0 missing):**

| Hex | Opcode | Pass 1 | Pass 2 | VM | Coverage |
|---|---|---|---|---|---|
| `0x00` | `NOP` | YES | YES | YES | CP27 / Unit |
| `0x01` | `CONST` | YES | YES | YES | CP27 `POS-01..14` |
| `0x02` | `DROP` | YES | YES | YES | CP27 / Unit |
| `0x03` | `DUP` | YES | YES | YES | CP27 / Unit |
| `0x04` | `LOCAL` | YES | YES | YES | CP27 `POS-01..14` |
| `0x05` | `GLOBAL` | YES | YES | YES | `BLK2-CLOS-STC` |
| `0x06` | `SLOT_REF` | YES | YES | YES | CP27 `POS-01..14` |
| `0x07` | `NEW` | YES | YES | YES | CP27 `POS-03,10` |
| `0x08` | `BIND` | YES | YES | YES | CP27 `POS-01..14` |
| `0x09` | `CHILD` | YES | YES | YES | CP27 `POS-04,08,09` |
| `0x0A` | `NEW_CHILD` | YES | YES | YES | CP27 `POS-04,08,09` |
| `0x0B` | `HOST_REF` | YES | YES | YES | `BLK3-HOST-REF`, `B3NEG-POLICY/REVOKED` |
| `0x0C` | `READ` | YES | YES | YES | CP27 `POS-01..14` |
| `0x0D` | `SELF` | YES | YES | YES | `BLK2-INNER` |
| `0x0E` | `PARAM` | YES | YES | YES | CP27 `POS-03,10,11` |
| `0x0F` | `DESTINATION` | YES | YES | YES | `BLK2-INNER` |
| `0x10` | `LIST` | YES | YES | YES | CP27 `POS-06`, `BLK1-RES-LST` |
| `0x11` | `GROUP` | YES | YES | YES | CP27 `POS-06` |
| `0x12` | `SELECT` | YES | YES | YES | CP27 `POS-07,08,11,14`, `B1NEG-SELECT` |
| `0x13` | `ROW_TARGET` | YES | YES | YES | `BLK1-ROW-COW`, `BLK3-HOST-REF` |
| `0x14` | `REPLACE` | YES | YES | YES | `BLK1-ROW-COW` |
| `0x15` | `DESTROY` | YES | YES | YES | `BLK1-APP-SET`, `B1NEG-PERM` |
| `0x16` | `CLEAR_ROW` | YES | YES | YES | `BLK1-ROW-COW`, `B1NEG-NULL` |
| `0x17` | `MAKE_ARG` | YES | YES | YES | CP27 `POS-03,10..14` |
| `0x18` | `ENV_ENTER` | YES | YES | YES | CP27 `POS-07,09`, `B1NEG-BORROW` |
| `0x19` | `ENV_EXIT` | YES | YES | YES | CP27 `POS-07,09`, `B1NEG-BORROW` |
| `0x1A` | `EXEC_BLOCK` | YES | YES | YES | CP27 `POS-07,09,12` |
| `0x1B` | `IS_INIT` | YES | YES | YES | CP27 `POS-09,12` |
| `0x1C` | `HAS_CHILD` | YES | YES | YES | CP27 `POS-09` |
| `0x1D` | `APPEND` | YES | YES | YES | `BLK1-APP-SET`, `B2NEG-GC-OOM` |
| `0x1E` | `SET_PAYLOAD` | YES | YES | YES | `BLK1-APP-SET` |
| `0x1F` | `MARK_SPAN` | YES | YES | YES | CP27 `POS-01..14`, `SEC-5` |
| `0x20` | `ADD` | YES | YES | YES | CP27 `POS-01,05,06,12` |
| `0x21` | `SUB` | YES | YES | YES | `BLK1-DEC-TXT` |
| `0x22` | `MUL` | YES | YES | YES | CP27 `POS-01`, `B1NEG-DEC` |
| `0x23` | `DIV` | YES | YES | YES | `BLK1-DEC-TXT`, `B1NEG-DEC` |
| `0x24` | `NEG` | YES | YES | YES | `BLK1-DEC-TXT` |
| `0x25` | `EQ` | YES | YES | YES | CP27 `POS-05`, `SEC-4`, `BLK1-DEC-TXT` |
| `0x26` | `NOT` | YES | YES | YES | CP27 `POS-02,09` |
| `0x27` | `MAKE_ROW_ARG` | YES | YES | YES | `BLK2-INNER`, `BLK3-HOST-REF` |
| `0x28` | `PARAM_REF` | YES | YES | YES | `BLK2-INNER` |
| `0x29` | `PARAM_ROW` | YES | YES | YES | `BLK2-INNER` |
| `0x2A` | `READ_ROW` | YES | YES | YES | `BLK1-ROW-COW`, `B1NEG-NULL` |
| `0x2B` | `PREP_INNER` | YES | YES | YES | `BLK2-INNER`, `B2NEG-INNER` |
| `0x30` | `JUMP` | YES | YES | YES | CP27 `POS-02,09,12` |
| `0x31` | `BR_FALSE` | YES | YES | YES | CP27 `POS-02,09,12` |
| `0x32` | `REPEAT_MARK` | YES | YES | YES | CP27 `POS-02,09,12`, `NEG-7/8` |
| `0x33` | `EMIT` | YES | YES | YES | CP27 `POS-01..14`, `SEC-1` |
| `0x34` | `END` | YES | YES | YES | CP27 `POS-01..14`, `SEC-5` |
| `0x40` | `CALL_STATIC` | YES | YES | YES | `BLK2-CLOS-STC` |
| `0x41` | `CALL_IMPORT` | YES | YES | YES | CP27 `POS-11,13,14`, `B2NEG-NBL-LINK`, `B3NEG-*` |
| `0x42` | `CALL_REF` | YES | YES | YES | CP27 `POS-03,10`, `NEG-6`, `SEC-5` |
| `0x43` | `CALL_INNER` | YES | YES | YES | `BLK2-INNER`, `B2NEG-INNER` |

- [ ] **Governance / Independent Sign-Off (Pending Management):** Independent ABI 1.1 R2 conformance audit, formal SEC006 review sign-off, cross-platform build matrix (Windows/macOS/Linux), and explicit authorization to lift `Runtime HOLD` and merge into `Runtime/`.
