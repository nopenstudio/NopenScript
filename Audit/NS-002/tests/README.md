# NS-002 diagnostic harness (not production)

Historical sources are taken at exact commit `5cc687c0bc95c0519e6e9381057875f96c0f9e8b`, **never** by importing the entire archive into `main`.

## Run

Requirements: Git remote `origin` with access to the private repo, .NET 10 SDK, Bash.

```sh
git checkout audit/ns-002-legacy
bash Audit/NS-002/tests/run.sh
```

The runner fetches the archive branch, checks it equals the pinned commit, `git show`-extracts **nine unchanged original C# files** to a temporary directory, and validates each Git blob hash. The branch is never modified. The runner then attempts:

```sh
dotnet build Audit/NS-002/tests/FullAttempt/FullAttempt.csproj -c Release -p:LegacySources="<temp>/legacy" --nologo
dotnet build Audit/NS-002/tests/Probe/Probe.csproj -c Release -p:LegacySources="<temp>/legacy" --nologo
dotnet "<temp>/probe-out/Probe.dll"
```

The first project is an **attempted all-source build** with only an empty `Main` supplied. The second compiles *six* original files, with `MinimalConfigStub.cs` as a **transparently labeled non-production stand-in** for the parser dependency. The original full config is *not* substituted in the full build.

## F1 fail-closed diagnostic guard and negative self-tests

The runner first executes `python3 Audit/NS-002/tests/test_classify_full_build.py` **in CI**, before the full build. The self-tests call `classify_full_build.py` through its CLI using controlled stdout/stderr fixtures; they do **not** modify the pinned archive. The guard requires: **nonzero** full-build exit, **exact** `NopenCompilerConfig.cs(7,18): error CS0234` with the expected `System.Net.Configuration` namespace diagnostic, **exactly one** error in `Build FAILED.` summary, and **no unrelated compiler/tool error** in either stream. The same compiler diagnostic can appear twice because dotnet repeats it in the failure summary; these identical repetitions do not count as a second error.

```sh
python3 Audit/NS-002/tests/test_classify_full_build.py
# Run the full pinned archive audit as usual:
bash Audit/NS-002/tests/run.sh
```

Outcomes are named and machine-checked:

- `EXPECTED_HISTORICAL_COMPILE_FAILURE` (**classifier exit 0**): the exact *known, failed* historical build; audit may proceed to selected probes.
- `UNEXPECTED_BUILD_FAILURE` (**classifier exit 41**): missing or wrong `CS0234`, additional unrelated error, wrong error count, tool failure, or missing `Build FAILED.` summary.
- `UNEXPECTED_BUILD_SUCCESS` (**classifier exit 42**): build returned zero, even if logs contain a stale expected diagnostic; **not** proof of a working legacy compiler.

Negative regression fixtures include wrong `CS1002` **instead of** `CS0234`, extra `CS1002` **alongside** `CS0234` in stderr, unexpected successful build, tool failure and summary mismatch. Positive fixtures cover repeated expected compiler errors and stderr-only expected diagnostics. Every self-test checks the **actual subprocess exit code** and classification; the outer test job reports green only when negative scenarios are **rejected**. The full `run.sh` invokes the classifier under `set -e` so any rejection exits nonzero and the probe is not run.

## Observed result in CI

Evidence: [initial diagnostic action run](https://github.com/nopenstudio/NopenScript/actions/runs/42246366286), [job](https://github.com/nopenstudio/NopenScript/actions/runs/42246366286/job/127989515175).

- **Full-source build:** exit **1**; compiler diagnostic emitted to **stdout**, `NopenCompilerConfig.cs(7,18): error CS0234: The type or namespace name 'Configuration' does not exist in the namespace 'System.Net'`; **stderr empty**. **FAILED**, not green.
- **Six-source diagnostic compile:** exit **0**, `Build succeeded. 0 Warning(s), 0 Error(s)`.
- **Probe execution:** exit **0**, stdout exact final line `PROBE_ASSERTIONS=12 FAILURES=0`; stderr empty. Five positive assertions passed, six historical defects were reproduced, and one Macro Name incompatibility confirmed.
- **Harness/CI:** exits **0 only when** archive pin/hash checks, fail-closed known `CS0234` classification, guard self-tests and selected probes all pass. Any unexpected build failure or success now **fails CI**; this **does not certify the full compiler build**.

For all 12 test IDs, source line references, status semantics and coverage limits see [LEGACY-AUDIT.md](../LEGACY-AUDIT.md).

## Safety and limits

- The harness never executes the legacy `NopenInterpreter`, `NopenCompilerConfig` loader, or reflective external libraries.
- No legacy file is patched, and none of the existing `Compiler/` or `Runtime/` files is changed.
- Unrun legacy algorithms, full historical build on other frameworks, current eight-kind semantics and C Runtime behavior are explicitly **UNTESTED**.
- Run green means *the selected diagnostic checks were reproduced*, not that Nopen Script builds real programs.
