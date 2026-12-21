#!/usr/bin/env bash
# Compiler only. Never builds or executes Runtime or .hardapp.
set -uo pipefail
cd "$(dirname "$0")/.." || exit 2
ROOT="$(pwd)"
EXPECTED="$(git rev-parse HEAD)" || exit 2
ROUNDS=2
LOG_DIR=""
while [ "$#" -gt 0 ]; do
  case "$1" in
    --expected-head) [ "$#" -ge 2 ] || exit 2; EXPECTED="$2"; shift 2 ;;
    --rounds) [ "$#" -ge 2 ] || exit 2; ROUNDS="$2"; shift 2 ;;
    --logs) [ "$#" -ge 2 ] || exit 2; LOG_DIR="$2"; shift 2 ;;
    *) echo "Usage: bash Tests/compiler-full-termux.sh [--expected-head SHA] [--rounds 1|2] [--logs DIR]" >&2; exit 2 ;;
  esac
done
case "$ROUNDS" in 1|2) ;; *) echo "rounds must be 1 or 2" >&2; exit 2 ;; esac
HEAD="$(git rev-parse HEAD)" || exit 2
[ "$EXPECTED" = "$HEAD" ] || { echo "BLOCKED: HEAD $HEAD differs from $EXPECTED" >&2; exit 2; }
[ -z "$(git status --porcelain --untracked-files=no)" ] || { echo "BLOCKED: tracked worktree changes; test an exact commit" >&2; exit 2; }
for tool in dotnet node git; do
  command -v "$tool" >/dev/null || { echo "BLOCKED: missing $tool" >&2; exit 2; }
done
if [ -z "$LOG_DIR" ]; then LOG_DIR="$(mktemp -d "${TMPDIR:-$HOME}/nopen-compiler-XXXXXX")" || exit 2; fi
mkdir -p "$LOG_DIR" || exit 2
LOG_DIR="$(cd "$LOG_DIR" && pwd)" || exit 2
SUMMARY="$LOG_DIR/summary.tsv"
[ ! -e "$SUMMARY" ] || { echo "Use a new log directory" >&2; exit 2; }
printf 'round\tsuite\tstatus\texit\tseconds\tlog\n' > "$SUMMARY"
{
  printf 'head=%s\nexpected=%s\nrounds=%s\nroot=%s\n' "$HEAD" "$EXPECTED" "$ROUNDS" "$ROOT"
  dotnet --info
  node --version
  uname -a
} > "$LOG_DIR/environment.txt" 2>&1
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
failed=0
blocked=0
round=0
record() { printf '%s\t%s\t%s\t%s\t%s\t%s\n' "$round" "$1" "$2" "$3" "$4" "$5" >> "$SUMMARY"; }
run() {
  local name="$1"; shift
  local log="$LOG_DIR/r$round-$name.log" start rc elapsed result
  start="$(date +%s)"
  printf 'RUN %s / %s\n' "$round" "$name"
  { printf 'argv:'; printf ' %q' "$@"; printf '\n'; "$@"; } > "$log" 2>&1
  rc=$?
  elapsed=$(( $(date +%s) - start ))
  if [ "$rc" -eq 0 ]; then result=EXIT_0; else result=FAIL; failed=$((failed+1)); fi
  # EXIT_0 is a command status, not a claim every contained vector passed.
  record "$name" "$result" "$rc" "$elapsed" "$log"
  printf '%s %s rc=%s (%ss)\n' "$result" "$name" "$rc" "$elapsed"
  return "$rc"
}
skip() { record "$1" BLOCKED - 0 "$2"; blocked=$((blocked+1)); }
notrun() { record "$1" NOT_RUN - 0 "$2"; }
compiler=Compiler/Nopen.Compiler.csproj
frontend=Tests/Golden/V6Frontend/Nopen.Golden.V6Frontend.csproj
lexer=Tests/Golden/LexerAdapter/Nopen.Golden.LexerAdapter.csproj
parser=Tests/Golden/ParserAdapter/Nopen.Golden.ParserAdapter.csproj
lexertests=Tests/Lexer/Nopen.Lexer.Tests.csproj
warm=Tests/CompilerWarm/CompilerWarm.csproj
dll=Tests/Golden/V6Frontend/bin/Release/net10.0/Nopen.Golden.V6Frontend.dll
cdll=Compiler/bin/Release/net10.0/Nopen.Compiler.dll
for ((round=1; round<=ROUNDS; round++)); do
  if [ "$(git rev-parse HEAD)" != "$HEAD" ]; then skip round-head "HEAD changed"; break; fi
  built=1
  for p in "$compiler" "$frontend" "$lexer" "$parser" "$lexertests" "$warm"; do
    name="$(basename "$p" .csproj)"
    run "clean-$name" dotnet clean "$p" -c Release --nologo || built=0
  done
  for p in "$compiler" "$frontend" "$lexer" "$parser" "$lexertests" "$warm"; do
    name="$(basename "$p" .csproj)"
    run "build-$name" dotnet build "$p" -c Release --disable-build-servers -m:1 --nologo || built=0
  done
  run grammar-check node scripts/generate_v6_grammar.mjs --check
  run corpus-check node Tests/Golden/run.mjs check
  run corpus-controls node Tests/Golden/run.mjs controls
  run corpus-matrix node Tests/Golden/run.mjs matrix
  if [ "$built" -ne 1 ] || [ ! -f "$dll" ] || [ ! -f "$cdll" ]; then
    skip production-suites "clean/build gate failed; no stale DLL execution"
    continue
  fi
  run smoke-compiler bash Tests/smoke-compiler.sh
  run lexer-tests dotnet run --project "$lexertests" -c Release --no-build
  run legacy-lexer node Tests/Golden/run.mjs run Tests/Golden/lexer.config.json
  run legacy-parser node Tests/Golden/run.mjs run Tests/Golden/parser.config.json
  run legacy-parser-r1 node Tests/Golden/run.mjs run Tests/Golden/parser-r1.config.json
  run frontend node Tests/Golden/v6-frontend.mjs
  run frontend-r2 node Tests/Golden/v6-frontend.mjs --r2
  run frontend-self-bind node Tests/Golden/v6-frontend.mjs --self-bind
  run frontend-self-test dotnet "$dll" --self-test
  run frontend-resource dotnet "$dll" --r2-resource
  run declaration node Tests/Golden/v6-declaration.mjs
  run declaration-probes dotnet "$dll" --declaration-probes
  run declaration-metadata dotnet "$dll" --declaration-metadata-probes
  run binder-ledger node Tests/Golden/v6-binder.mjs --ledger
  run binder-resolution node Tests/Golden/v6-binder.mjs --resolution
  run binder-vectors node Tests/Golden/v6-binder.mjs --vectors
  run binder-review node Tests/Golden/v6-binder-review.mjs
  run binder-review-core node Tests/Golden/v6-binder-review.mjs --core
  run binder-review-continuation node Tests/Golden/v6-binder-review.mjs --continuation
  run binder-review-thinking-r2 node Tests/Golden/v6-binder-review.mjs --thinking-r2
  for suite in komut-eq callable callable-priority consumer ordinary-arithmetic; do
    run "binder-$suite" node "Tests/Golden/v6-binder-$suite.mjs" "$dll"
  done
  run binder-trial003 node Tests/Golden/v6-binder-trial003.mjs --candidate "$HEAD" --functional-only "$dll"
  run binder-probes dotnet "$dll" --binder-probes
  run binder-consumer-probes dotnet "$dll" --binder-consumer-checks
  run binder-core-measurements dotnet "$dll" --binder-core-measurements
  run binder-r2-measurements dotnet "$dll" --binder-r2-measurements
  run emitter-s1-successor node Tests/emitter-s1-successor.mjs
  run emitter-values-successor node Tests/emitter-values-successor.mjs
  run emitter-ir node Tests/emitter-ir.mjs
  run emitter-scalar-capture node Tests/emitter-scalar-capture.mjs "$cdll"
  run compiler-composite node Tests/compiler-composite.mjs "$cdll"
  run compiler-project node Tests/compiler-project.mjs "$cdll"
  run compiler-project-v1 node Tests/compiler-project-v1.mjs "$cdll"
  run compiler-project-v1-examples node Tests/compiler-project-v1-examples.mjs "$cdll"
  run compiler-plan node Tests/compiler-plan.mjs "$cdll"
  run compiler-multisource node Tests/compiler-multisource.mjs "$cdll"
  run compiler-module-tooling node Tests/compiler-module-tooling.mjs "$cdll"
  run compiler-format-complex node Tests/compiler-format-complex.mjs "$cdll"
  run compiler-format-roles node Tests/compiler-format-roles.mjs "$cdll"
  run emitter-lowering node Tests/emitter-lowering.mjs "$cdll"
  run emitter-row-graph node Tests/emitter-row-graph.mjs "$dll"
  run emitter-row-chain node Tests/emitter-row-chain.mjs "$cdll"
  run emitter-child-place node Tests/emitter-child-place.mjs "$cdll"
  run emitter-argument-roles node Tests/emitter-argument-roles.mjs "$cdll"
  run compiler-scale node Tests/compiler-scale.mjs "$cdll"
  run compiler-exams-measurements node Tests/compiler-exams-measurements.mjs "$cdll"
  run compiler-rounds node Tests/compiler-rounds.mjs "$cdll"
  run compiler-warm dotnet Tests/CompilerWarm/bin/Release/net10.0/CompilerWarm.dll "$cdll"
  notrun emitter-s1-original "historical unsupported Bind/Conditional; unchanged original, run successor"
  notrun emitter-values-original "historical unsupported Bind/Conditional; unchanged original, run successor"
  notrun independent-sec006 "independent reviewer gate; not delegated to ordinary compiler worker"
  notrun runtime "outside scope; no execution evidence"
done
if [ "$(git rev-parse HEAD)" != "$HEAD" ] || [ -n "$(git status --porcelain --untracked-files=no)" ]; then
  skip final-head "tracked state changed"
fi
printf '\nHEAD=%s\nLOGS=%s\nFAIL=%s BLOCKED=%s\n' "$HEAD" "$LOG_DIR" "$failed" "$blocked"
printf 'Inspect per-vector PASS/FAIL/BLOCKED/PENDING and historical ROOT_RESOLVED in the logs. EXIT_0 alone is not acceptance.\n'
[ "$failed" -eq 0 ] && [ "$blocked" -eq 0 ]
