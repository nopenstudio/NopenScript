#!/usr/bin/env python3
"""Fail-closed classification of the historical full-source .NET build.

This checks a *known historical build failure*, not Nopen Script functionality.
The full legacy sources must remain unchanged. Exit codes:
  0 = only the expected historical error was observed
 41 = unexpected or unverified failure
 42 = unexpected successful build
"""

import argparse
from pathlib import Path
import re
import sys

EXPECTED_MESSAGE = (
    "The type or namespace name 'Configuration' does not exist in the "
    "namespace 'System.Net' (are you missing an assembly reference?)"
)
EXPECTED_DIAGNOSTIC = re.compile(
    r"(?:^|[/\\])NopenCompilerConfig\.cs\(7,18\):\s+"
    r"error CS0234:\s+" + re.escape(EXPECTED_MESSAGE) +
    r"(?:\s+\[[^\r\n]*\])?\s*$",
    re.IGNORECASE,
)
ERROR_WORD = re.compile(r"\berror\b", re.IGNORECASE)
ERROR_COUNT = re.compile(r"^\s*(\d+)\s+Error\(s\)\s*$", re.IGNORECASE)
BUILD_FAILED = re.compile(r"^\s*Build FAILED\.\s*$", re.IGNORECASE)
BUILD_SUCCESS = re.compile(r"^\s*Build succeeded\.\s*$", re.IGNORECASE)

EXPECTED = "EXPECTED_HISTORICAL_COMPILE_FAILURE"
UNEXPECTED_FAILURE = "UNEXPECTED_BUILD_FAILURE"
UNEXPECTED_SUCCESS = "UNEXPECTED_BUILD_SUCCESS"


def classify(exit_code: int, stdout: str, stderr: str) -> tuple[str, int, str]:
    """Inspect BOTH streams, including summary duplicates of the same error."""
    if exit_code == 0:
        return UNEXPECTED_SUCCESS, 42, "dotnet build returned zero; audit requires a specific historical failure"
    if exit_code < 0:
        return UNEXPECTED_FAILURE, 41, "invalid or signal-terminated build exit status"

    lines = (stdout + "\n" + stderr).splitlines()
    # Actual .NET output may duplicate one diagnostic in the failed-build
    # summary. Count the reported build errors, and validate every occurrence.
    diagnostics = [
        line.strip() for line in lines
        if ERROR_WORD.search(line) and not ERROR_COUNT.fullmatch(line)
    ]
    expected_count = sum(bool(EXPECTED_DIAGNOSTIC.search(line)) for line in diagnostics)
    unexpected = [
        line for line in diagnostics
        if not EXPECTED_DIAGNOSTIC.search(line)
    ]
    counts = [int(m.group(1)) for line in lines if (m := ERROR_COUNT.fullmatch(line))]
    failed = any(BUILD_FAILED.fullmatch(line) for line in lines)
    succeeded = any(BUILD_SUCCESS.fullmatch(line) for line in lines)

    if unexpected:
        return UNEXPECTED_FAILURE, 41, (
            "unrelated error diagnostic(s): " + " | ".join(unexpected)
        )
    if expected_count == 0:
        return UNEXPECTED_FAILURE, 41, (
            "expected CS0234 at NopenCompilerConfig.cs(7,18) with its full message is missing"
        )
    if counts != [1]:
        return UNEXPECTED_FAILURE, 41, (
            "expected exactly one compiler error in build summary, got: " + repr(counts)
        )
    if not failed or succeeded:
        return UNEXPECTED_FAILURE, 41, (
            "Build FAILED summary missing or contradictory build success reported"
        )
    return EXPECTED, 0, (
        f"exact CS0234 at NopenCompilerConfig.cs(7,18); "
        f"summary=1 error; repeated diagnostic occurrences={expected_count}"
    )


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--exit-code", required=True, type=int)
    parser.add_argument("--stdout-file", required=True, type=Path)
    parser.add_argument("--stderr-file", required=True, type=Path)
    args = parser.parse_args()

    try:
        stdout = args.stdout_file.read_text(encoding="utf-8")
        stderr = args.stderr_file.read_text(encoding="utf-8")
    except (OSError, UnicodeError) as error:
        print(f"FULL_SOURCE_BUILD_CLASSIFICATION={UNEXPECTED_FAILURE}")
        print(f"FULL_SOURCE_BUILD_GUARD_REASON=unable to read build logs: {error}", file=sys.stderr)
        return 41

    classification, code, reason = classify(args.exit_code, stdout, stderr)
    print(f"FULL_SOURCE_BUILD_CLASSIFICATION={classification}")
    if code == 0:
        print("FULL_SOURCE_BUILD_GUARD_STATUS=PASS (expected historical failure only; full build FAILED)")
        print(f"FULL_SOURCE_BUILD_GUARD_EVIDENCE={reason}")
    else:
        print("FULL_SOURCE_BUILD_GUARD_STATUS=REJECTED")
        print(f"FULL_SOURCE_BUILD_GUARD_REASON={reason}", file=sys.stderr)
    return code


if __name__ == "__main__":
    sys.exit(main())
