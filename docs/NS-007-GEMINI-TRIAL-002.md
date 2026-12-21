# NS-007-GEMINI-TRIAL-002 · Binder Finalization (`SEM006` Option C)

Base: `1af8de5ae68112c28bf7ef8f4d1d862d8e135e97` on `experiment/ns007-thinking-binder-r2`.
Work order: [ROOT finalization order](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7667094111) following [ROOT delivery receipt](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7667012305).

This package finalizes the ordinary Binder semantics under ROOT's approved **`SEM006` Option C** decision while preserving the existing B1 -> B2 -> B3 -> B4 architecture, existing resource caps, all 24 capacity workloads, and the typed public Binder API.

## 1. `SEM006` Option C — Live callable identity and compatibility

Grounded in frozen [Language v6.0 §3 / §4 / §6.2](../Specifications/v6.0/NS-003-SOZ-DIZIMI-v6.0.md) and [ABI v1.1 §5 / §8.3 / §8.4](../Specifications/NS-004-ABI-v1.1.md):

- **Untyped lexical slots & preserved identity:** Rebinding a declared `Fiil` slot (`F: 9.`, `F: G.`) remains valid and never mutates or destroys pre-existing aliases (`X: F.`).
- **Static candidate surface preserved (no visible signature substitution):** `V6StaticCalls.CallWithTarget` continues to select static call candidates strictly from the target's visible declaration (`symbolById[route.SymbolId]`). Rebinding `F: H.` never substitutes `H`'s visible signature to admit an incompatible call (`F: H. (1)ın F.` when `F` is `()` remains `E_ARITY`; `F: H. F.` when `F` is `Tam Sayı` remains ordinary object access).
- **Definitely noncallable target (`E_NOT_CALLABLE`):**
  - Explicit calls (`target.Category != "BARE"`) whose target has a valid non-`Command`, non-`Unknown` binding reject with `binder E_NOT_CALLABLE` at the call target span before `E_ARITY`/`E_TYPE` (preserving §6.2 gate priority).
  - Bare 0-arity calls (`F.` where `F` has a visible `()` signature) win `PreferBare` over ordinary access and reject with `binder E_NOT_CALLABLE` at `F` in `V6StaticBinder.ValidateSelectedCalls` (B2) and `V6CaptureFlow.Observe` (B3, covering nested effects, branches, loops, and callable bodies).
- **Argument-evaluation rebind check (ABI §8.4):** `V6CaptureFlow` fixes the selected callable operand (`op.Inputs[^1]`) before evaluating arguments and verifies against the live binding (`Get(state, call.Callable)`) at invocation. If argument evaluation definitely rebound the selected callable slot (e.g., `(({ F: G. 2 tut. })_1_)ın F.` or `(({ F: 9. 2 tut. })_1_)ın F.`), B3 rejects with `binder E_NOT_CALLABLE` at the call target span. Rebinding an unrelated alias (`X: F.`) leaves the selected binding intact.
- **Compatible live callable summary (`V6SignatureCompatibility`):**
  - Structural signature compatibility matches `Convention`, `Result`, `Receiver`, `Destination`, and all `Explicit` parameters (`Mode`, `Type`, `Required`, `NominalModule`, canonical `NominalName`, `ExactOwnerSymbolId`), aligned with `V6StaticCalls.ShapeKey` and ABI §8.3.
  - When the live storage `(EntityId, 0)` identifies a compatible source callable `G`, B3 dispatches to `graphsByEntity[G.EntityId]`, propagates `G`'s actual arithmetic/result/capture/binding/escape summary, keys `contexts` by `(Root, Site, DeclarationId)`, and records `G`'s `DeclarationId` and `ResultOperations` in `V6InvocationCaptures`. B2 `Call.ListCount` resolves the live target's known result length instead of stale `F`.
  - Source callables that invoke any slot rebound elsewhere in the plan are marked non-pure in `V6CaptureFlow.Compile` so outer effects from a live replacement callee propagate cleanly through wrapper callables.
  - When the live storage identifies a compatible host callable `H`, B3 executes the external invalidation path (`externalCall: true`) rather than stale `F` and retains `SourceCeilings` for `V6Rights.Call` enforcement.
- **Incompatible live callable identity:** If every live target is a known callable whose signature(s) are structurally incompatible with the call's selected signature, B2/B3 reject at the call target span with `binder E_ARITY` (arity/convention mismatch) or `binder E_TYPE` (parameter mode/type/nominal/required-role mismatch).
- **Mixed or unresolved live callable identity:** Conditional/dynamic callable targets (`C ise { F: 9. }`, `C ise { F: G. }`, `F: D.`, `F: K.`) remain statically valid when at least one viable path exists, aggregate multi-target summaries when multiple compatible source callables can run, mark `AllContributionsProvenSafe = false` whenever an external/unresolved path exists, and retain `V6RuntimeChecks.CallableShape`.

## 2. Audit of prior core oracle amendment and typed consumer suite

- **Single ROOT-approved oracle amendment (`Tests/Golden/v6-binder-review.mjs` lines 227–245):** Only the core group `'nested RHS effects invalidate prior facts and grouped local reads agree'` was amended from `af11399`: `staticOnly: true` preserves both original conservative `constant === null` checks, integrated `'X: 2. Y: ({ X: 0. }). 1/X tut.'` asserts `binder E_DIV_ZERO` on `'/'` per §6.2, and the original nonzero control `'X: 0. Y: ({ X: 2. }). 1/X tut.'` remains `ok` with `constant === null`. No other historical or review oracle was modified.
- **New regressions:**
  - `Tests/Golden/v6-binder-callable.mjs` (7 groups) covers definite `E_NOT_CALLABLE`, priority preservation and non-substitution, compatible live source/host callable dispatch, incompatible live callable `E_ARITY`/`E_TYPE`, ABI §8.4 argument-evaluation rebind, and conservative mixed/unresolved targets.
  - `Tests/Golden/V6Frontend/BinderConsumerChecks.cs` + `Tests/Golden/v6-binder-consumer.mjs` expanded to 8 groups, adding `E_NOT_CALLABLE` atomic empty-output verification and direct typed API checks for live rebound `V6InvocationCaptures.DeclarationId`, captures, multi-callee contributions, `SourceCeilings`, and `V6RuntimeChecks.CallableShape`.

## 3. Remaining open acceptance gates (not waived)

- **`SEC006` (P0):** Multi-tuple static denial collapse in `V6CaptureFlow` / `V6PermissionGate` remains open; `V6PermissionGate.cs` was not modified.
- **Defensive conformance review:** Independent review is required for `SEC006` and for permission-metadata producer paths touched during slot-rebind / live-callable consolidation (`Observe` `Bind` slot handling, `IsOriginalHostBinding`, live callable `SourceCeilings`).
- **Unavailable Reviewer-02 artifact (`567e4c84...`):** Remains `NOT AVAILABLE / NOT RUN`; neither reconstructed nor substituted.
- **`RES002` acceptance:** All 24 local `--binder-core-measurements` workloads pass under unchanged caps (`4096..16M` work, `2_000_000` materialization); independent verification and target-environment RSS acceptance remain open.
- **CI / Independent acceptance / Next phase:** GitHub CI remains `BLOCKED`; fresh independent reviewer execution, owner verification, and ROOT disposition are required before technical Binder acceptance or NS-008 authorization.

## Follow-up closure

P2 direct-vs-nested `E_NOT_CALLABLE` diagnostic priority consistency and `Bind` borrowed-slot metadata tightening are documented in [NS-007-GEMINI-TRIAL-003.md](./NS-007-GEMINI-TRIAL-003.md).

