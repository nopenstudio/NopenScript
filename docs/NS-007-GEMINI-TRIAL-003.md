# NS-007-GEMINI-TRIAL-003 · Final Closure

Base: `f43340135092762b6e80ed827faa6544653bbd9a` on `experiment/ns007-thinking-binder-r2`.
Work order: [ROOT final closure order](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7667947688) following [ROOT final audit disposition](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7667916048).

## 1. P2 Ordinary Diagnostic Priority Consistency (`E_NOT_CALLABLE` across direct and nested spellings)

- Root cause on `f433401`: Direct rebinding (`F: 9. ("x")i F.`) established `F = Int(9)` inside B2 (`V6StaticCalls.Callable`) and threw `binder E_NOT_CALLABLE` at `F` before signature matching. Equivalent nested RHS (`Y: ({ F: 9. }). ("x")i F.`), block (`{ F: 9. }`), all-arm branch (`F: 9. C ise { F: "a". }`), or prior-call (`oluştur |R|: () { F: 9. } R.`) rebindings conservatively cleared B2 payload facts, causing `V6StaticCalls.CallWithTarget` / `BindOperands` to abort with `E_TYPE` or `E_ARITY` before B3 converged `F = Int(9)`.
- Permanent root-cause fix (integrated `V6Binder.Bind` only; `V6Binder.ProjectStatic` remains fail-fast and never publishes a partial/deferred graph; public API unchanged):
  - Added internal `DeferredCallFailure` / `FirstDeferredFailure` properties on `V6BoundNode`.
  - When integrated B2 encounters an `E_ARITY` or `E_TYPE` failure on an already structurally identified non-`BARE` call whose target is uncertain in B2 (`IsUncertainCallable`), it constructs a fallback deferred `Call` node (`DeferredCall`) only if no clean packed syntax/argument/signature candidate succeeds — preserving candidate selection, `PreferBare`, `E_AMBIG`, furthest-gate `Compare()`, and evaluation order.
  - `V6SourceEffectFlow.PropagateEffects` and `V6FlowState.ApplyEffects` skip signature-indexed slot accesses on deferred calls; `V6StaticBinder` stops binding later failing statements after a deferred failure so a subsequent statement cannot preempt an earlier call diagnostic.
  - `V6CaptureFlow.Solve` avoids invoking mismatched callees on deferred calls; `V6CaptureFlow.Observe` adjudicates every deferred call against all converged reaching contexts: if every reaching context proves `E_NOT_CALLABLE` at the call target, `binder E_NOT_CALLABLE` wins; if any context remains callable or genuinely unresolved (`C ise { F: 9. }`, `F: D.`, `Y: ({ F: G. }).`), the proven B2 `E_TYPE` / `E_ARITY` diagnostic is preserved.
- Added separately named ordinary regression suite `Tests/Golden/v6-binder-callable-priority.mjs` (5 groups covering direct/nested/block/branch/prior-call/in-callable/external parity, unresolved dynamic controls, callable rebind controls, packed `E_AMBIG`, and expired borrowed slot `Bind`).

## 2. Defensive Contract Compliance Audit

- Tightened `V6CaptureFlow.Observe` `Bind` slot handling so an imported borrowed slot's `slotDefault.Borrowed` flag is preserved on `V6Rights.Bind` permission requests at both root (`direct`) and captured (`captureSets`) sites while still never inheriting `SourceCeilings` from a slot's prior occupant.
- Verified existing authorization, identity, lifetime, borrow, ceiling, `CallableShape`, and atomic empty-output rejection invariants across all existing suites (`v6-binder.mjs --ledger`, `v6-binder-review.mjs` 4 modes, `v6-binder-komut-eq.mjs`, `v6-binder-trial003.mjs`, `--binder-probes`, `v6-binder-consumer.mjs`).
- **`SEC006` (P0) remains an open mandatory defensive acceptance gate.** `V6PermissionGate.cs` was not modified; no reconstruction of the unavailable Reviewer-02 artifact (`567e4c84...`) and no security-specific reproductions were produced.

## 3. Capacity, Peak RSS, and Open Acceptance Gates

- Existing resource cap constants (`V6BindingWork.cs`: work cap `4096..16M`, `MaterializationLimit = 2_000_000`) are unchanged.
- All 24 `--binder-core-measurements` workloads (including `text/1024`) pass `OK`; managed thread allocations (`GC.GetAllocatedBytesForCurrentThread()`) and measurement process peak RSS (`VmHWM` / `maxrss`) are reported separately in the delivery report and do not substitute for target-hardware or universal resource acceptance.
- Remaining mandatory gates before technical Binder acceptance / NS-008 authorization:
  1. `SEC006` (P0) defensive closure and qualified independent defensive conformance review.
  2. Fresh architecturally independent reviewer execution and Owner target-environment verification on exact final HEAD.
  3. Unavailable Reviewer-02 artifact (`567e4c84...`) remains `NOT AVAILABLE / NOT RUN`.
  4. `RES002` target-hardware RSS / full resource acceptance.
  5. GitHub CI remains `BLOCKED` (no remote CI runs).
