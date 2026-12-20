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
| `04_unsupported_guard.app` | 2080 | `8d350af66f1bb61e0e08c40356f00580f54a43a906d057961d4732f2b4a6ceea` | PASS | PASS (rejected in Pass 2 as `E_UNSUPPORTED_MVP`) |

Every checked wire invariant matched NS-004 ABI 1.1 R2 §4, §5, §8.1, and §8.3:
- 48-byte little-endian `NAPP` header (`version = 1.1`, `headerSize = 48`, `sectionCount = 13`, exact `fileSize`, `sectionDirectoryOffset = 48`, zero `flags`/`reserved`).
- 13 canonical 32-byte section directory records (IDs `1..13`, strides `[0, 16, 0, 16, 24, 40, 16, 8, 32, 24, 8, 12, 16]`, zero `flags`/`reserved`, exact 8-byte alignment from offset 464, zero-filled canonical padding bytes, section 13 end == EOF).
- `STR` strictly sorted/unique unsigned bytewise valid UTF-8; `TYPE` strictly sorted by `(kind, owner, name)`; `CONST` canonical headers and scalar payloads; `PARAM`/`SIG` compliant with §8.1/§8.3; `FUNC` contiguous non-overlapping coverage of `CODE` with accurate `maxStack`; `MAP` 1:1 ascending per PC within `SOURCE` byte bounds.

## Observed CP27 Lowering & Coverage Notes (Not Wire-Format Violations)

These two observations in `03_call_static.app` (1640 B, SHA-256 `7d3af57455d44f7e44c5ed677febd2e40160ecc4e7e94f0e5c2e4041f75061ec`) are valid under ABI 1.1 R2 wire encoding, but reflect open CP27 lowering coverage documented in Issue #39 and Issue #41:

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
   - **ABI status:** Valid per ABI 1.1 R2 §4/§5 for a closure created by `NEW` inside `main` (and `IrVerifier.cs:233` itself checks `Parent is null` for `CALL_STATIC`), while ABI §5 notes *"Root/capture-free global Fiil parent NONE"*. Because CP27 emits `parent=0, capSite=5`, our C verifier both validates the ABI §5 capture-site invariant (`CODE[5]` is `NEW Y=1`) AND independently proves zero outer lexical accesses (`LOCAL depth >= 1`) across `FUNC[1]` before admitting `CALL_REF`.

## Scope Boundary (No Universal ABI-Conformance Claim)

This comparison covers **only** the sections, record types, and opcodes present in the four CP27 `.app` fixtures above. The following ABI 1.1 R2 surfaces were **not** exercised by CP27 output here and are NOT claimed conformant:
- `NNBL` library format, `IMPORT` (sec 10), `EXPORT` (sec 11), `GLOBAL` (sec 12), `POLICY_REQUEST` (sec 13)
- `CONST` tags `0 (NULL)`, `2 (DEC)`, `3 (BYTE)`, `4 (CHAR)`, `5 (TEXT)`, `7 (LIST)`
- `PARAM` modes `REF`/`ROW`, nominal `TYPE` (`kind=9`), `external`/`inner` `SIG`
- Native `NPM2` manifest and C Native ABI (`nopen_native_v1`)
- Opcodes outside the admitted MVP subset (`CHILD`, `NEW_CHILD`, `HAS_CHILD`, `ENV_ENTER`, `ENV_EXIT`, `EXEC_BLOCK`, `SELECT`, `ROW_TARGET`, `REPLACE`, `DESTROY`, `CLEAR_ROW`, `LIST`, `GROUP`, `APPEND`, `SET_PAYLOAD`, `HOST_REF`, `GLOBAL`, `SELF`, `DESTINATION`, `PARAM_REF`, `PARAM_ROW`, `READ_ROW`, `MAKE_ROW_ARG`, `PREP_INNER`, `CALL_STATIC`, `CALL_IMPORT`, `CALL_INNER`).
