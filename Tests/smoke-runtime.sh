#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$repo_root"

cmake -S Runtime -B build/runtime -DCMAKE_BUILD_TYPE=Release
cmake --build build/runtime --config Release
ctest --test-dir build/runtime --output-on-failure -C Release

# CTest checks stdout and failure status independently.
echo 'Runtime smoke: PASS'
