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

echo "GUARD_SELFTEST_COMMAND: python3 Audit/NS-002/tests/test_classify_full_build.py"
python3 Audit/NS-002/tests/test_classify_full_build.py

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
# F1 fail-closed gate: a failing build alone does NOT validate the known failure.
# The classifier requires precisely the expected CS0234 at (7,18), one
# reported compiler error, a failed-build summary and a nonzero exit.
# Unexpected failure or success exits nonzero, stopping run.sh under set -e.
echo "FULL_SOURCE_GUARD_COMMAND: python3 Audit/NS-002/tests/classify_full_build.py --exit-code $full_exit --stdout-file <captured> --stderr-file <captured>"
python3 Audit/NS-002/tests/classify_full_build.py \
    --exit-code "$full_exit" \
    --stdout-file "$tmp/full.stdout" \
    --stderr-file "$tmp/full.stderr"
echo "FULL_SOURCE_BUILD_STATUS=FAILED (expected historical CS0234 ONLY; validated, not functional success)"

echo "ISOLATED_PROBE_BUILD_COMMAND: dotnet build Audit/NS-002/tests/Probe/Probe.csproj -c Release -p:LegacySources=<isolated path> --nologo"
dotnet build Audit/NS-002/tests/Probe/Probe.csproj -c Release -p:LegacySources="$tmp/legacy" -o "$tmp/probe-out" --nologo
echo "ISOLATED_PROBE_EXEC_COMMAND: dotnet $tmp/probe-out/Probe.dll"
dotnet "$tmp/probe-out/Probe.dll"
echo "ISOLATED_PROBE_STATUS=PASS (only selected original algorithms, plus explicit stub)"
