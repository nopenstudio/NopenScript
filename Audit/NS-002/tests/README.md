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

## Observed result in CI

Evidence: [initial diagnostic action run](https://github.com/nopenstudio/NopenScript/actions/runs/42246366286), [job](https://github.com/nopenstudio/NopenScript/actions/runs/42246366286/job/127989515175).

- **Full-source build:** exit **1**; compiler diagnostic emitted to **stdout**, `NopenCompilerConfig.cs(7,18): error CS0234: The type or namespace name 'Configuration' does not exist in the namespace 'System.Net'`; **stderr empty**. **FAILED**, not green.
- **Six-source diagnostic compile:** exit **0**, `Build succeeded. 0 Warning(s), 0 Error(s)`.
- **Probe execution:** exit **0**, stdout exact final line `PROBE_ASSERTIONS=12 FAILURES=0`; stderr empty. Five positive assertions passed, six historical defects were reproduced, and one Macro Name incompatibility confirmed.
- **Harness/CI:** exit **0** because source integrity and the **diagnostics** matched expectations; this **does not certify the full compiler build**.

For all 12 test IDs, source line references, status semantics and coverage limits see [LEGACY-AUDIT.md](../LEGACY-AUDIT.md).

## Safety and limits

- The harness never executes the legacy `NopenInterpreter`, `NopenCompilerConfig` loader, or reflective external libraries.
- No legacy file is patched, and none of the existing `Compiler/` or `Runtime/` files is changed.
- Unrun legacy algorithms, full historical build on other frameworks, current eight-kind semantics and C Runtime behavior are explicitly **UNTESTED**.
- Run green means *the selected diagnostic checks were reproduced*, not that Nopen Script builds real programs.
