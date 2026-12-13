# NS-007-GEMINI-TRIAL-003 · Final Closure (incl. P2 Audit Follow-up & P0 SEC006 Fix)

Base: `f43340135092762b6e80ed827faa6544653bbd9a` on `experiment/ns007-thinking-binder-r2`.
Work order: [ROOT final closure order](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7667947688) following [ROOT final audit disposition](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7667916048), followed by Owner authorization to resolve the remaining open P0 `SEC006` and P2 audit counterexample findings.

## 1. P2 Ordinary Diagnostic Priority Consistency (`E_NOT_CALLABLE` across direct and nested spellings)

- Root cause on `f433401`: Direct rebinding (`F: 9. ("x")i F.`) established `F = Int(9)` inside B2 (`V6StaticCalls.Callable`) and threw `binder E_NOT_CALLABLE` at `F` before signature matching. Equivalent nested RHS (`Y: ({ F: 9. }). ("x")i F.`), block (`{ F: 9. }`), all-arm branch (`F: 9. C ise { F: "a". }`), or prior-call (`oluştur |R|: () { F: 9. } R.`) rebindings conservatively cleared B2 payload facts, causing `V6StaticCalls.CallWithTarget` / `BindOperands` to abort with `E_TYPE` or `E_ARITY` before B3 converged `F = Int(9)`.
- Permanent root-cause fix (integrated `V6Binder.Bind` only; `V6Binder.ProjectStatic` remains fail-fast and never publishes a partial/deferred graph; public API unchanged):
  - Added internal `DeferredCallFailure` / `FirstDeferredFailure` properties on `V6BoundNode`.
  - When integrated B2 encounters an `E_ARITY` or `E_TYPE` failure on an already structurally identified non-`BARE` call whose target is uncertain in B2 (`IsUncertainCallable`), it constructs a fallback deferred `Call` node (`DeferredCall`) only if no clean packed syntax/argument/signature candidate succeeds — preserving candidate selection, `PreferBare`, `E_AMBIG`, furthest-gate `Compare()`, evaluation order, and `E_RESOURCE`/`E_BINDER_UNSUPPORTED` propagation (`V6StaticCalls.cs` catch narrowed to exclude `E_RESOURCE` and `E_BINDER_UNSUPPORTED`).
  - `V6SourceEffectFlow.PropagateEffects` and `V6FlowState.ApplyEffects` skip signature-indexed slot accesses on deferred calls; `V6StaticBinder` stops binding later failing statements after a deferred failure so a subsequent statement cannot preempt an earlier call diagnostic.
  - `V6CaptureFlow.Solve` avoids invoking mismatched callees on deferred calls; `V6CaptureFlow.Observe` adjudicates every deferred call strictly via **selection-time** noncallability (`SelectionNonCallable` over pre-argument `Values(state, op.Inputs[^1])`):
    - If every reaching context proves the selected target was already noncallable at selection time (before argument evaluation), `binder E_NOT_CALLABLE` at the call target wins.
    - If the target was callable or genuinely unresolved at selection time (`C ise { F: 9. }`, `F: D.`, `Y: ({ F: G. }).`), even when a wrong-typed argument later rebinds the target slot during argument evaluation (`(({ F: 9. "x" tut. })_1_)i F.`), the proven B2 `E_TYPE` / `E_ARITY` diagnostic is preserved.
    - Non-deferred valid-argument calls that rebind the selected callable slot during argument evaluation continue to reject with `E_NOT_CALLABLE` per ABI §8.4.
- Regression suite: `Tests/Golden/v6-binder-callable-priority.mjs` (6 groups covering direct/nested/block/branch/prior-call/in-callable/external parity, unresolved dynamic controls, callable rebind controls, packed `E_AMBIG`, expired borrowed slot `Bind`, and post-argument target rebinding counterexamples).

## 2. P0 `SEC006` Multi-Tuple Permission Gate Fix & Defensive Compliance

- Root cause on `f433401` / `fb09810`: `V6CaptureFlow.EvaluateSelection` (when an axis had multiple known integer indices) and `V6CaptureFlow.EvaluatedTuple` collapsed distinct known tuples (such as `{[1], [2]}` in `N: 1. C ise { N: 2. } Panel_N_yı sil.`) to `null`. `V6PermissionGate` then evaluated only the base route policy and skipped exact tuple policies even when every reachable coordinate was statically denied.
- Permanent root-cause fix (public `V6PermissionRequest` / `V6PermissionFact` schema unchanged):
  - Added internal `TupleAlternatives` and `HasUnknownTuple` init properties to `V6PermissionRequest` (`V6BoundSyntax.cs`).
  - Updated `V6CaptureFlow.Witness`, `Located`, `EvaluateSelection`, `RewriteCarrier`, `EvaluatedTuples`, and `SameRequest` to track bounded (`MaxTrackedTuples = 64`), work-charged, deduplicated, path-sensitive per-leaf exact tuple sets across single-axis, multi-axis, ragged nested, aliased, captured, and loop-converged selections.
  - Updated `V6PermissionGate.Verify` / `CheckAll` / `EvaluateSingle` to evaluate every known exact tuple alternative (including all `SourceCeilings` and `BorrowActive` checks):
    - If every reachable tuple alternative is statically denied (missing rights, expired borrow, or `denyUnlisted` unresolved), the Binder rejects statically with `permission E_PERMISSION`, publishing all checked exact tuple facts in `Permission.Checked` and atomic empty output.
    - If alternatives are mixed (e.g., `[1]` denied and `[2]` allowed or unresolved under `!denyUnlisted`, or known tuple plus truly dynamic coordinate), the Binder succeeds without false rejection and publishes separate exact `V6PermissionFact` entries per known tuple plus dynamic controls where applicable, all carrying mandatory `V6RuntimeChecks.TupleBoundsAndGrant`.
  - Retained the `V6CaptureFlow.Observe` `Bind` hardening preserving `slotDefault.Borrowed` on `V6Rights.Bind` at both root (`direct`) and captured (`captureSets`) sites without inheriting prior-occupant `SourceCeilings`.
- Regression suite: `Tests/Golden/v6-binder-sec006.mjs` (5 groups covering exact `SEC006` multi-tuple all-deny, 2D multi-axis / ragged / expired / `denyUnlisted` all-deny, alias ceiling / callable capture / repeat-converged all-deny, mixed deny+allow / deny+unresolved / all-allowed exact fact publication, and truly dynamic coordinate controls).

## 3. Capacity, Per-Workload RSS, and Remaining External Acceptance Gates

- Existing resource cap constants (`V6BindingWork.cs`: work cap `4096..16M`, `MaterializationLimit = 2_000_000`) are unchanged.
- All 24 `--binder-core-measurements` workloads (including `text/1024`) pass `OK`; managed thread allocations, full-process peak RSS, and isolated per-workload peak RSS are reported separately in the delivery report.
- Remaining gates outside single-Worker / Linux-VM reach (require Owner / external action):
  1. Fresh, architecturally independent third-party final audit on exact final HEAD (including qualified independent defensive sign-off on the `SEC006` fix; unavailable Reviewer-02 artifact `567e4c84...` remains `NOT AVAILABLE / NOT RUN`).
  2. Owner target-hardware execution and resource acceptance (`RES002` on target environment).
  3. Remote GitHub Actions CI unblock (remote jobs fail in ~1s with `runner_name: ""`, `steps: []` due to GitHub Actions runner/billing restriction; all local workflow commands are executed and reported directly).
