#!/usr/bin/env bash
set -euo pipefail

# Diagnostic harness only. NEVER modifies production Compiler/Runtime or archive.
root="$(git rev-parse --show-toplevel)"
cd "$root"

pinned="5cc687c0bc95c0519e6e9381057875f96c0f9e8b"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/legacy"
echo "AUDIT_PIN=$pinned"

# We use this fixed branch only to obtain the pinned commit; reject a changed ref.
git fetch --no-tags origin refs/heads/archive/legacy-v0.6.0
actual="$(git rev-parse FETCH_HEAD)"
if [[ "$actual" != "$pinned" ]]; then
    echo "BLOCKED: archive branch tip differs from the pinned commit ($actual)" >&2
    exit 1
fi

files=(ConfigInfo.cs DataInterface.cs Etken.cs NopenCompilerConfig.cs NopenInterpreter.cs NopenCompiler.cs NopenLexer.cs NopenNode.cs NopenParser.cs)
for name in "${files[@]}"; do
    path="Legacy/v0.6.0/$name"
    git show "$pinned:$path" > "$tmp/legacy/$name"
    expected="$(git rev-parse "$pinned:$path")"
    actual_blob="$(git hash-object "$tmp/legacy/$name")"
    if [[ "$expected" != "$actual_blob" ]]; then
        echo "BLOCKED: git blob mismatch $path" >&2
        exit 1
    fi
    echo "PINNED_BLOB_OK $name $actual_blob"
done

echo "FULL_SOURCE_BUILD_COMMAND: dotnet build Audit/NS-002/tests/FullAttempt/FullAttempt.csproj -c Release -p:LegacySources=<isolated path> --nologo"
set +e
dotnet build Audit/NS-002/tests/FullAttempt/FullAttempt.csproj -c Release -p:LegacySources="$tmp/legacy" -o "$tmp/full-out" --nologo > "$tmp/full.stdout" 2> "$tmp/full.stderr"
full_exit=$?
set -e
echo "FULL_SOURCE_BUILD_EXIT=$full_exit"
echo "FULL_SOURCE_BUILD_STDOUT_BEGIN"
cat "$tmp/full.stdout"
echo "FULL_SOURCE_BUILD_STDOUT_END"
echo "FULL_SOURCE_BUILD_STDERR_BEGIN"
cat "$tmp/full.stderr"
echo "FULL_SOURCE_BUILD_STDERR_END"
if [[ "$full_exit" -eq 0 ]]; then
    echo "FULL_SOURCE_BUILD_STATUS=SUCCESS (compile-only; not functional verification)"
else
    echo "FULL_SOURCE_BUILD_STATUS=FAILED (read diagnostics; do not report as a legacy PASS)"
fi

echo "ISOLATED_PROBE_BUILD_COMMAND: dotnet build Audit/NS-002/tests/Probe/Probe.csproj -c Release -p:LegacySources=<isolated path> --nologo"
dotnet build Audit/NS-002/tests/Probe/Probe.csproj -c Release -p:LegacySources="$tmp/legacy" -o "$tmp/probe-out" --nologo
echo "ISOLATED_PROBE_EXEC_COMMAND: dotnet $tmp/probe-out/Probe.dll"
dotnet "$tmp/probe-out/Probe.dll"
echo "ISOLATED_PROBE_STATUS=PASS (only selected original algorithms, plus explicit stub)"
