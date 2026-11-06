#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$repo_root"

dotnet build Compiler/Nopen.Compiler.csproj --configuration Release --nologo
actual="$(dotnet run --project Compiler/Nopen.Compiler.csproj --configuration Release --no-build -- --version)"
expected="Nopen Compiler 0.0.0-foundation"
if [[ "$actual" != "$expected" ]]; then
    printf 'Compiler version mismatch: expected <%s>, got <%s>\n' "$expected" "$actual" >&2
    exit 1
fi

if dotnet run --project Compiler/Nopen.Compiler.csproj --configuration Release --no-build -- --unsupported > /dev/null 2>&1; then
    echo 'Compiler incorrectly accepted an unsupported argument.' >&2
    exit 1
fi

echo 'Compiler smoke: PASS'
