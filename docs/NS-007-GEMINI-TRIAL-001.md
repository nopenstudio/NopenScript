# NS-007-GEMINI-TRIAL-001 · Semantic Consolidation

Base: `af11399a7f858a6623d3a2b951f7d995e70abf8a` on `experiment/ns007-thinking-binder-r2`.
Work order: [ROOT work order](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7659652238) following [ROOT disposition](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7642391378).

This package preserves the existing B1 -> B2 -> B3 -> B4 Binder architecture while consolidating ordinary scalar evaluation (`SEM005`), restoring linear 1024-text-operand capacity (`RES002` ordinary regression), separating lexical slot rebinding from entity identity/payload mutation, and adding direct typed C# consumer conformance tests.

## Checkpoint lineage

1. `504386e041eab922cbd2e5d40a745d5a7d5c42b1` — Unify B2/B3 ordinary scalar evaluation (`SEM005`) and intern evaluated text ropes (`RES002` text/1024 capacity).
2. `f0c83e37a75fa1a061fddf6c9f43536ecec56a25` — Separate lexical slot rebinding (`:`) from entity identity and payload mutation across source callables, imported hosts, and nominal references.
3. Checkpoint 3 (this commit) — Add direct typed public API consumer conformance checks (`--binder-consumer-checks` / `Tests/Golden/v6-binder-consumer.mjs`) and update technical documentation.

## 1. Unified B2/B3 ordinary scalar evaluation (`SEM005`)

- `V6Arithmetic` is the single shared evaluator for checked signed 64-bit integer arithmetic (including `checked(long.MinValue / -1)` overflow), finite IEEE-754 `Decimal` promotion, `Byte` promotion, text concatenation, unary negation, logical negation (`değil`), conditional boolean validation (`ise`), and strict scalar equality (`=`).
- Removed the root-frame suppression path in `V6CaptureFlow` that previously discarded converged B3 witnesses whenever B2 had conservatively marked a root lexical read `Unknown` after nested RHS effects or branches. Root and callable scopes now enforce identical converged ordinary arithmetic, condition, and equality diagnostics (`X: 2. Y: ({ X: 0. }). 1/X tut.`, `N: 0. C ise { N: 0. } 1/N tut.`, `N: 2. C ise { N: 3. } N ise { 1 tut. }`).
- B2 `ProjectStatic` remains conservative after nested effects (`constant == null`) so stale pre-effect values are never folded; B3 validates only converged incoming states and preserves genuinely dynamic or mixed-outcome expressions (`N: 0. C ise { N: 1. } 1/N tut.`).
- Bounded scalar summarization (`SummarizeScalars`, capped at 16 distinct constants per value kind before widening to kind-only `Unknown`) ensures repeat/branch convergence without exponential pair growth.
- `StepKind.Branch` retains its condition witness through convergence, validates `V6Arithmetic.ValidateCondition` on `ise` spans in `Observe`, and drops the condition value from `State.Values` on branch arms.

## 2. Linear text concatenation and `RES002` capacity restoration

- Root cause on `af11399`: B2 `FoldUniqueChain` deferred string allocation until the outermost `+` node, leaving intermediate `Binary(PLUS)` nodes with `Constant == null`; B3 `EvaluateArithmetic` re-concatenated every intermediate prefix ($O(N^2)$ characters) and embedded the full text into witness keys (`$"arithmetic:text:{text}"`), reserving `key.Length / 8` materialization cells per node and exhausting `MaterializationLimit = 2_000_000` at `text/1024`.
- Solution: Added `Compiler/Binding/V6TextRope.cs` (`V6TextRope` + `V6TextTable`), a bounded, iterative, hash-consed binary rope interned per `V6CaptureFlow` run.
  - Concatenation is $O(1)$ work and constant materialization reserve with explicit `int.MaxValue` length overflow guard (`E_RESOURCE`).
  - Rolling polynomial hash plus iterative chunked `AreEqual` / `EqualsString` preserves exact scalar text equality without flattening ropes or risking stack overflow.
  - Witness keys use compact rope IDs (`$"arithmetic:text:#{rope.Id}"`) rather than embedding full text contents.
  - Added a direct scalar fast-path (`IsDirectScalarSingleton`) in `V6CarrierProjection.AdditionShape` to avoid unnecessary structural list projection work on ordinary scalar additions.
- No resource limit constants (`V6BindingWork.cs`: work cap `4096..16M`, `MaterializationLimit = 2_000_000`) were modified.
- Observed local capacity comparison (Linux x86-64, 2 vCPU, `.NET 10.0.115`, Release `--binder-core-measurements`; thread-allocated bytes, not RSS):
  - `text/256`: `af11399` `443,802` work / `32.21 MB` -> `504386e` `51,371` work / `15.39 MB`.
  - `text/512`: `af11399` `1,674,395` work / `97.25 MB` -> `504386e` `103,084` work / `30.07 MB`.
  - `text/1024`: `af11399` `FAIL` (`E_RESOURCE`, `Static binding materialization limit exceeded.`, harness exit `134`) -> `504386e` `OK`, `207,021` work / `60.21 MB`.
  - All 24 workloads in `--binder-core-measurements` complete `OK`.

## 3. Lexical slot rebinding vs entity identity and `SEM006` decision matrix

### Unambiguous normative repair implemented

Per [Language v6.0 §4](../Specifications/v6.0/NS-003-SOZ-DIZIMI-v6.0.md) and [ABI v1.1 §5 / §8.1](../Specifications/NS-004-ABI-v1.1.md), `:` rebinds a lexical slot and never mutates the previously bound entity; pre-existing aliases retain the prior entity identity and payload.

- Removed the `fixedSlots` in-place entity-mutation branch in `V6FlowState.ApplyBinding` and `V6CaptureFlow.Complete`. Rebinding a source-declared `Fiil` (`F: 9.`) or imported slot (`Panel: "abc".`) now allocates a fresh detached storage version on that lexical slot while leaving pre-existing aliases (`X: F.`, `X: Panel.`, `X: Ekran.`) bound to the original `(EntityId, 0)` storage.
- Added `FlowState.Rebound` and `IsOriginalHostBinding` in `V6FlowState` / `V6StaticCalls` / `V6StaticRoutes` so a rebound imported slot no longer inherits the original host's nominal type (`FitsReference`) or borrow tag, while aliases holding `(host.EntityId, 0)` retain them.
- In `V6CaptureFlow.Observe`, `Bind` operations check `V6Rights.Bind` on the target lexical slot itself without inheriting `SourceCeilings` from the slot's previous occupant.
- In `V6CaptureFlow.Invalidate`, `mayRebind` merges `UnknownEntry` rather than re-injecting `Default` (which would falsely restore a stale initial `Command` payload on a rebound source callable).

### Pending ROOT policy decision: `SEM006` callable dispatch after slot rebinding

This package intentionally leaves callable signature selection (`V6StaticCalls.Callable`) and source graph dispatch (`V6CaptureFlow.cs`) unchanged for bare/explicit calls on a rebound `Fiil` slot (`oluştur |F|: () { 1 tut. } F: 9. F.` and `F: G. F.`). ROOT must choose one of the following explicit policies before any dispatch change is implemented:

| Policy Option | `F: 9. F.` (rebind to non-callable, then call) | `F: G. F.` (rebind to another callable, then call) | Normative alignment & trade-offs |
| --- | --- | --- | --- |
| **Option A — Static declaration signature + mandatory runtime callable guard** | Static signature remains visible from `oluştur \|F\|` (§3); runtime `CALL` fails with `E_TYPE` per ABI §8.4 live callable/closure check; B3 must treat post-rebind call effects conservatively instead of assuming original `F` body executed. | Static signature checked against declared `F`; runtime verifies live closure/signature compatibility per ABI §8.4. | Preserves §3 syntactic/declaration visibility and §4 untyped lexical slots; requires B3 to avoid executing stale `graphs[F]` summary when `F` may be rebound. |
| **Option B — Static rejection on non-callable rebind of declared `Fiil` slot** | `F: 9.` rejected statically with `E_TYPE` (treating declared `Fiil` slot as typed callable-only storage). | Allowed only if `G`'s signature is compatible with `F`'s declared signature; otherwise `E_TYPE`. | Simplifies static dispatch, but conflicts with §4 / ABI §5 statement that lexical Bind slots are untyped unless a normative erratum narrows `Fiil` slots. |
| **Option C — Static call-site rejection when `Fiil` slot is provably rebound to non-callable** | `F: 9.` succeeds (untyped slot rebind per §4); subsequent `F.` rejected statically with `binder E_NOT_CALLABLE` (approved by ROOT in [NS-007-GEMINI-TRIAL-002.md](./NS-007-GEMINI-TRIAL-002.md); initially drafted here as `E_TYPE`) when converged flow proves `F` holds a non-callable value; conditional rebind stays dynamic with ABI §8.4 runtime guard. | If converged flow proves `F` holds `G`, dispatch/summary follows compatible live `G` without substituting visible signatures, rejecting incompatible live callables (`E_ARITY`/`E_TYPE`) and staying dynamic when mixed. | Closest to unified §4 untyped slot rebinding + §6.2 provable static error precedence + ABI §8.4 live callable checks. **Selected and implemented in [NS-007-GEMINI-TRIAL-002.md](./NS-007-GEMINI-TRIAL-002.md).** |

## 4. Typed IR consumer contract and verification

No breaking changes were made to the public `Nopen.Compiler.Binding` API. Direct C# consumer tests were added in `Tests/Golden/V6Frontend/BinderConsumerChecks.cs` (invoked via `--binder-consumer-checks` and `Tests/Golden/v6-binder-consumer.mjs`):

1. **Plan ID topology & `ProjectStatic` vs `Bind` boundary:** `ProjectStatic` publishes `Root` with zero `Operations`, `Obligations`, `Invocations`, `Callables`, and `EscapeObligations`; `Bind` publishes dense post-order `Operations` (`op.Id == index`, all `Inputs < op.Id`, `Operations[^1].Value == Root`, `PersistentOperandId` in `Inputs`).
2. **Semantic `Inputs` order:** Binary arithmetic preserves `[left, right]`; `Invocation` operations preserve `[receiver?, destination?, explicit..., callable]` across external and inner call conventions.
3. **Storage identity & version continuity:** Root scalar Binds carry `(-1, -1)` sentinel and `Source == null`; aliases record exact `(StorageEntityId, StorageVersion)` and retain pre-rebind identity across local (`X: 7. Y: X. X: 0. Z: Y.`), source `Fiil` (`X: F. F: 9. Y: X.`), and imported (`X: Panel. Panel: "abc". Y: X. Z: Panel.`) rebinds.
4. **B2 hints vs B3 `EvaluatedBindings`:** Dynamic multi-entity selectors (`X: [Panel, Other]_I_.`) and post-effect reads (`X: 9. Y: ({ X: Panel. }). Z: X.`) demonstrate that `V6BoundNode.Bind.Source` is a B2 structural hint while `V6SemanticOperation.EvaluatedBindings` is the authoritative consumer record.
5. **Invocation context keying:** Separate root call sites to the same callable produce distinct `(RootInvocationOperationId, InvocationOperationId)` entries alongside the symbolic template sentinel `(-1, -declarationId - 2)`; nested invocations (`F -> G`) record `RootInvocationOperationId == callF.Id` and `InvocationOperationId == callG.Id`.
6. **Checkpoints & ceilings:** `SelectionCheck` (`BeforeSelection`), `EscapeObligation` (`BeforePersistence`), and `CarrierExportCeiling` (`Access | Read` on `Contribution` only) remain connected by operation IDs.
7. **Atomic rejection:** `E_DIV_ZERO`, `E_RANGE`, `E_TYPE`, `E_PERMISSION`, and `E_RESOURCE` all publish `Root == null` and empty `Operations`, `Obligations`, `EscapeObligations`, `Callables`, and `Invocations`.

## 5. Open acceptance gates (unchanged by this package)

- **`SEC006` (P0):** Multi-tuple static denial collapse in `V6CaptureFlow` / `V6PermissionGate` remains open; authority enforcement was explicitly excluded from this work order.
- **Independent security review & unavailable Reviewer-02 artifact:** Original Reviewer-02 script (`567e4c84...`) remains unavailable / NOT RUN and was neither reconstructed nor substituted.
- **`SEM006` callable dispatch policy:** Pending explicit ROOT decision (see matrix above).
- **`RES002` full acceptance:** Local 24-workload capacity regression is resolved without raising caps; independent review and RSS/target-environment acceptance remain open.
- **CI / Runtime / IR:** GitHub CI remains `BLOCKED` (zero checks); IR emission and Runtime execution are out of scope.
