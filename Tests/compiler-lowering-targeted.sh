#!/usr/bin/env bash
# CP20–CP22 focused ordinary Compiler regression, not independent acceptance.
# No Runtime/.hardapp, no changed golden sources, no fabricated PASS.
set -uo pipefail
cd "$(dirname "$0")/.." || exit 2
HEAD="$(git rev-parse HEAD)" || exit 2
EXPECTED="$HEAD"
LOG_DIR=""
while [ "$#" -gt 0 ]; do
  case "$1" in
    --expected-head) [ "$#" -ge 2 ] || exit 2; EXPECTED="$2"; shift 2 ;;
    --logs) [ "$#" -ge 2 ] || exit 2; LOG_DIR="$2"; shift 2 ;;
    *) echo 'Usage: bash Tests/compiler-lowering-targeted.sh [--expected-head SHA] [--logs DIR]' >&2; exit 2 ;;
  esac
done
[ "$HEAD" = "$EXPECTED" ] || { echo "BLOCKED: HEAD $HEAD differs from $EXPECTED" >&2; exit 2; }
[ -z "$(git status --porcelain --untracked-files=no)" ] || {
  echo 'BLOCKED: tracked worktree is not clean' >&2; exit 2;
}
for command in git dotnet node; do
  command -v "$command" >/dev/null || { echo "BLOCKED: missing $command" >&2; exit 2; }
done
if [ -z "$LOG_DIR" ]; then
  LOG_DIR="$(mktemp -d)" || exit 2
fi
mkdir -p "$LOG_DIR" || exit 2
LOG_DIR="$(cd "$LOG_DIR" && pwd)" || exit 2
SUMMARY="$LOG_DIR/summary.tsv"
[ ! -e "$SUMMARY" ] || { echo 'BLOCKED: use a fresh log directory' >&2; exit 2; }
printf 'suite\tstatus\texit\tseconds\tlog\n' > "$SUMMARY"
{
  printf 'head=%s\nexpected=%s\n' "$HEAD" "$EXPECTED"
  dotnet --info
  node --version
  uname -a
} > "$LOG_DIR/environment.txt" 2>&1
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
failed=0
run() {
  local name="$1"; shift
  local log="$LOG_DIR/$name.log" start rc seconds state
  start="$(date +%s)"
  printf 'RUN %s\n' "$name"
  { printf 'argv:'; printf ' %q' "$@"; printf '\n'; "$@"; } > "$log" 2>&1
  rc=$?
  seconds=$(( $(date +%s) - start ))
  if [ "$rc" -eq 0 ]; then state=EXIT_0
  else state=FAIL; failed=$((failed + 1))
  fi
  printf '%s\t%s\t%s\t%s\t%s\n' "$name" "$state" "$rc" "$seconds" "$log" >> "$SUMMARY"
  printf '%s %s rc=%s\n' "$state" "$name" "$rc"
  return "$rc"
}
compiler=Compiler/bin/Release/net10.0/Nopen.Compiler.dll
frontend=Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll
built=1
run build-compiler dotnet build Compiler/Nopen.Compiler.csproj -c Release --disable-build-servers -m:1 --nologo || built=0
run build-frontend dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -m:1 --nologo || built=0
if [ "$built" -ne 1 ] || [ ! -s "$compiler" ] || [ ! -s "$frontend" ]; then
  printf 'production-suites\tBLOCKED\t-\t0\tbuild failed; no stale DLL used\n' >> "$SUMMARY"
  printf 'HEAD=%s LOGS=%s FAILED=%s BLOCKED=1\n' "$HEAD" "$LOG_DIR" "$failed"
  exit 1
fi
run emitter-row-graph node Tests/emitter-row-graph.mjs "$frontend" || :
run emitter-row-chain node Tests/emitter-row-chain.mjs "$compiler" || :
run emitter-child-place node Tests/emitter-child-place.mjs "$compiler" || :
run emitter-argument-roles node Tests/emitter-argument-roles.mjs "$compiler" || :
run emitter-lowering node Tests/emitter-lowering.mjs "$compiler" || :
run emitter-ir node Tests/emitter-ir.mjs "$compiler" || :
run emitter-scalar-capture node Tests/emitter-scalar-capture.mjs "$compiler" || :
run compiler-composite node Tests/compiler-composite.mjs "$compiler" || :
run compiler-project-v1 node Tests/compiler-project-v1.mjs "$compiler" || :
run binder-callable node Tests/Golden/v6-binder-callable.mjs "$frontend" || :
run binder-review-core node Tests/Golden/v6-binder-review.mjs --core || :
run binder-review-thinking-r2 node Tests/Golden/v6-binder-review.mjs --thinking-r2 || :
if [ "$(git rev-parse HEAD)" != "$HEAD" ] ||
   [ -n "$(git status --porcelain --untracked-files=no)" ]; then
  failed=$((failed + 1))
  printf 'exact-state\tFAIL\t-\t0\tHEAD or tracked worktree changed\n' >> "$SUMMARY"
fi
printf '\nHEAD=%s\nLOGS=%s\nFAIL=%s\n' "$HEAD" "$LOG_DIR" "$failed"
printf 'EXIT_0 records successful commands, not independent Compiler or ABI acceptance.\n'
[ "$failed" -eq 0 ]
