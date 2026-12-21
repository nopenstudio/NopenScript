# NS-RUNTIME-MVP-001 | ABI 1.1 R2 vs CP27 AppEmitter Comparison

- **Normative specification:** `Specifications/NS-004-ABI-v1.1.md` (ABI 1.1 R2)
- **Reference Compiler commit (exact):** `3dff1aec2a5386803b89310ca51b00639b7b8962`
- **Reference Compiler files compared:**
  - `Compiler/Emission/AppIr.cs`
  - `Compiler/Emission/AppEmitter.cs`
  - `Compiler/Emission/AppLowering.cs`
  - `Compiler/Emission/IrVerifier.cs`

## Verdict for Validated Wire Subset

**`NO OBSERVED MISMATCH IN SUPPORTED SUBSET`**

Across all four unmodified CP27 `.app` fixtures reproduced byte-for-byte with `dotnet Compiler/bin/Release/net10.0/Nopen.Compiler.dll compile ... --module mvp`:

| Fixture | Bytes | Verified SHA-256 | Wire Decode | ABI Pass 1 Verify |
|---|---:|---|---|---|
| `01_arith_tut.app` | 2032 | `e3aed045b4d5d2f7cd44d33a456113d7cff30b09e464a60a1c966c8a2e8d9800` | PASS | PASS |
| `02_branch_loop.app` | 1504 | `6a80bafe96ae0059bfcee430847002732e9043bb661d02e8a477d2b963ec530c` | PASS | PASS |
| `03_call_static.app` | 1640 | `7d3af57455d44f7e44c5ed677febd2e40160ecc4e7e94f0e5c2e4041f75061ec` | PASS | PASS |
| `04_unsupported_guard.app` | 2080 | `8d350af66f1bb61e0e08c40356f00580f54a43a906d057961d4732f2b4a6ceea` | PASS | PASS (promoted to Block 1 positive) |
| `05_dec_text.app` | 2576 | `fdc2b9de41a77e37a865f90ba11eead8fad9a2a05c7951eb94cfb175fe3468bb` | PASS | PASS |
| `06_list_group.app` | 1888 | `52e1e3049ed06c08e3daab8b67a4dbf93b637ae2a16bc331499ba82b5b09550d` | PASS | PASS |
| `07_scope_block.app` | 2048 | `f317024093a9d20643081a9f3572c1ab8d95a84dfcaf8992b915853a5ab07394` | PASS | PASS |
| `08_select_child.app` | 2632 | `d9796d7e370dac7e754d472d1eef2730203c837d2f0793fd075f57e71a22f8a2` | PASS | PASS |
| `09_repeat_child.app` | 4840 | `4e6cefab7defc31fd2388fb1727e97e0d2ea86221d410fd8416f4b83910d6fe0` | PASS | PASS |
| `10_block2_unsupported_guard.app` | 2040 | `a659eb1d81fa49d6fdac942a9c91feef390088dec52a141c01dfecb67f0cf606` | PASS | PASS (promoted to Block 2 capturing closure positive) |
| `11_nbl_math.nbl` | 888 | `070d1f06706e70f63719022a922adc36cc9ee4f7fd24704b491c1a9359b499d1` | PASS | PASS (`NNBL` library export `mathlib.f`) |
| `11_nbl_caller.app` | 1744 | `6064f31a952c34293ae5b3bf8ac798e819bba9a7e56d5c1379e3d942b0abf58c` | PASS | PASS (`CALL_IMPORT` linked to `11_nbl_math.nbl`) |
| `12_gc_stress.app` | 6848 | `cd476424c6f8d0026547644d037c2b43fa7c245fc4f24fde371a4aaba1d019cd` | PASS | PASS (250-iter `TEXT`/`LIST` GC churn under 64 KiB cap) |
| `13_block3_native_guard.app` | 1176 | `b06781a35fb6080fd0fc2d03f861134558a41f127b327360272ee3a591c5ff2f` | PASS | PASS (promoted to Block 3 positive via `libnopen_std_native.so`) |
| `14_e2e_session.app` | 5160 | `be03cf6466e604b8310b5ce02c679e094c8b48adc7a486e19f1d842306492384` | PASS | PASS (Block 3 E2E `.nbl` + `NPM2` native `.so` session demo) |
| `std_native.npm2` | 305 | `d432e31fcd26b5711adc39a869e78074a4824b74ec1636649c22efb33086188e` | PASS | PASS (`NPM2` manifest consumed by CP27 & C11 native loader) |

Every checked wire invariant matched NS-004 ABI 1.1 R2 §4, §5, §6, §8.1, and §8.3:
- 48-byte little-endian `NAPP`/`NNBL` header (`version = 1.1`, `headerSize = 48`, `sectionCount = 13`, exact `fileSize`, `sectionDirectoryOffset = 48`, zero `flags`/`reserved`).
- 13 canonical 32-byte section directory records (IDs `1..13`, strides `[0, 16, 0, 16, 24, 40, 16, 8, 32, 24, 8, 12, 16]`, zero `flags`/`reserved`, exact 8-byte alignment from offset 464, zero-filled canonical padding bytes, section 13 end == EOF).
- `STR` strictly sorted/unique unsigned bytewise valid UTF-8; `TYPE` strictly sorted by `(kind, owner, name)`; `CONST` canonical headers and scalar payloads; `PARAM`/`SIG` compliant with §8.1/§8.3; `FUNC` contiguous non-overlapping coverage of `CODE` with accurate `maxStack`; `MAP` 1:1 ascending per PC within `SOURCE` byte bounds; `IMPORT`/`EXPORT` canonical sorting and structural signature compliance; `NPM2` manifest layout and C11 ABI struct layouts (`np_call_v1`=48 B, `np_api_v1`=152 B, `np_export_v1`=16 B, `np_module_v1`=40 B, align 8).

## Observed CP27 Lowering & Coverage Notes (Not Wire-Format Violations)

These observations reflect open CP27 lowering coverage documented in Issue #39, Issue #41, and Blocks 1–3:

1. **`CALL_REF (0x42)` emitted instead of `CALL_STATIC (0x40)`**
   - **Location:** Section 7 (`CODE`, offset `0x02D0` / 720), `CODE[13]` at file offset `0x03A0..0x03AF` (decimal 928..943).
   - **Genuine bytes:**
     ```text
     03a0: 42 00 00 00 01 00 00 00 00 00 00 00 00 00 00 00
     ```
     (`op = 0x42 CALL_REF`, `flags = 0`, `reserved = 0`, `X = 1 [SIG[1]]`, `Y = 0`, `Z = 0`).
   - **Cause:** `Compiler/Emission/AppLowering.cs:910-912` always emits `IrOp.CallRef` for non-imported ordinary calls and never constructs `IrOp.CallStatic`, although `AppIr.cs`, `AppEmitter.cs:211`, and `IrVerifier.cs:231-235` support `CallStatic`.
   - **ABI status:** Valid per ABI 1.1 R2 §8.4 (live `CALL_REF` with Ref/route/binding/SIG/Call grant checks).

2. **`FUNC[1]` (`"f"`) carries `lexicalParentFunc = 0`, `captureSitePc = 5` despite zero outer lexical accesses**
   - **Location:** Section 6 (`FUNC`, offset `0x0280` / 640), `FUNC[1]` at file offset `0x02A8..0x02CF` (decimal 680..719).
   - **Genuine bytes:**
     ```text
     02a8: 01 00 00 00 01 00 00 00 10 00 00 00 03 00 00 00
     02b8: 00 00 00 00 01 00 00 00 00 00 00 00 00 00 00 00
     02c8: 05 00 00 00 00 00 00 00
     ```
     - `0x02C4..0x02C7`: `lexicalParentFunc = 0x00000000` (`FUNC[0] "main"`).
     - `0x02C8..0x02CB`: `captureSitePc = 0x00000005` (`CODE[5] NEW type=1(KOMUT), func=1`).
   - **Cause:** `Compiler/Emission/AppLowering.cs:252,315` attaches `parent = c.Function` and `captureSite = NEW_PC` to every callable declared inside `main`, and `AppEmitter.cs:243` always writes `GLOBAL` count `0`. Meanwhile `FUNC[1]`'s body (`CODE[16..18]`: `PARAM 1,2; EMIT; END`) performs zero `LOCAL` instructions (`depth >= 1`).
   - **ABI status:** Valid per ABI 1.1 R2 §4/§5 for a closure created by `NEW` inside `main` (and `IrVerifier.cs:233` itself checks `Parent is null` for `CALL_STATIC`), while ABI §5 notes *"Root/capture-free global Fiil parent NONE"*.

3. **Block 1 opcodes without CP27 `AppLowering.cs` source emitters:** `REPLACE (0x14)`, `DESTROY (0x15)`, `CLEAR_ROW (0x16)`, `APPEND (0x1D)`, `SET_PAYLOAD (0x1E)`, and `READ_ROW (0x2A)` have no producer in CP27 `AppLowering.cs` (`APPEND`/`SET_PAYLOAD` are trusted `.nbl` primitives per ABI §5); all six are implemented in C11 VM/Verifier and verified via targeted synthetic unit & negative tests in `test/test_mvp.c`.

4. **Block 2 opcodes/sections without CP27 `AppLowering.cs`/`AppEmitter.cs` source emitters:** `GLOBAL (0x05)` & `SEC 12 GLOBAL`, `SEC 13 POLICY_REQUEST`, `CALL_STATIC (0x40)`, `DESTINATION (0x0F)`, `PARAM_ROW (0x29)`, and pure-NopenScript `PREP_INNER (0x2B)`/`CALL_INNER (0x43)`/`SELF (0x0D)` without an external nominal manifest are not emitted by CP27 (`AppEmitter.cs:30` rejects nonempty `GLOBAL`/`POLICY_REQUEST`); all are implemented in C11 Loader/Verifier/VM and verified via targeted synthetic unit & negative tests in `test/test_mvp.c`.

5. **Block 3 opcodes without CP27 `AppEmitter.cs` source emitters:** `HOST_REF (0x0B)` requires a nonempty `SEC 13 POLICY_REQUEST` (not yet emitted by CP27 `AppEmitter.cs`); `HOST_REF (0x0B)`, `O(1)` revocation epochs, transactional `np_api_v1` callbacks, and `MAKE_ROW_ARG` native `demo.row` dispatch are implemented in C11 Loader/Verifier/VM and verified via `BLK3-HOST-REF` and `B3NEG-*` in `test/test_mvp.c`.

## NS-COMPILER-1.0 Block A Closure (`experiment/ns-compiler-1-001`)

All 5 CP27 emitter/lowering coverage gaps above are closed in `Compiler/` and live-verified end-to-end against `tools/runtime-mvp/build/napp_mvp` in `Tests/e2e-compiler-runtime.mjs` (7/7 suites PASS):
- **Closed:** `GLOBAL (0x05)` + `SEC 12 GLOBAL`, `HOST_REF (0x0B)` + `SEC 13 POLICY_REQUEST` (canonical sorting/uniqueness/type-const checks in `AppEmitter.cs` & `IrVerifier.cs`), `REPLACE (0x14)`, `DESTROY (0x15)`, `CLEAR_ROW (0x16)`, `READ_ROW (0x2A)`, `PARAM_ROW (0x29)`, `MAKE_ROW_ARG (0x27)`, `CALL_STATIC (0x40)` + capture-free `Parent=NONE` (`--optimize`), pure-NopenScript `PREP_INNER (0x2B)`/`CALL_INNER (0x43)`/`SELF (0x0D)`/`DESTINATION (0x0F)`, `.nbl` + `NPM2` `CALL_IMPORT (0x41)`, and trusted `.nbl`-only `APPEND (0x1D)`/`SET_PAYLOAD (0x1E)` (`--trusted-library`).
- **Fixed compiler ABI bugs:** `AppIr.IrSignature.Ordinal` now maps ordinal 1 to `Destination` on `Inner` frames per ABI §8.3; `AppLowering.Argument` unwraps `V6BoundKind.Group` before emitting `READ` (preventing double `READ` on `(X in)ın F`).
- **Remaining v6.0 syntax note (Block B):** Frozen v6.0 grammar has no inline source syntax for `GLOBAL`/`POLICY_REQUEST`/`ROW`-parameter declarations or native-inner child-closure manifest wiring (configured explicitly via `--global`/`--host-ref`/`--nominal-type`/`--primitive` until v0.7 frontend in Block B).

## Scope Boundary (No Universal ABI-Conformance Claim)

This isolated candidate covers all 13 `NAPP`/`NNBL` wire sections, all 53 ABI 1.1 opcodes (49 core + 4 prose extensions), Mark/Sweep GC, `.nbl` linking, and C11 `NPM2` native loading/execution as verified across the 14 CP27 fixtures, 51/51 standalone C11 tests, and live C# Compiler → C11 Runtime E2E suite. Production `Runtime/` promotion still requires independent ABI audit, SEC006 sign-off, and governance lift of `Runtime HOLD`.
