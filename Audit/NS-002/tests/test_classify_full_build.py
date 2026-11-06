#!/usr/bin/env python3
"""End-to-end CLI negative self-tests for the NS-002 diagnostic guard.

The four mandatory cases are expected-error PASS, wrong-error REJECT,
additional-error REJECT, and unexpected-success REJECT. No legacy sources
or production files are modified.
"""

from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

CLASSIFIER = Path(__file__).with_name("classify_full_build.py")
EXPECTED = (
    "/tmp/pinned-legacy/NopenCompilerConfig.cs(7,18): error CS0234: "
    "The type or namespace name 'Configuration' does not exist in the namespace "
    "'System.Net' (are you missing an assembly reference?) "
    "[/tmp/FullAttempt.csproj]"
)
WRONG = (
    "/tmp/pinned-legacy/NopenCompilerConfig.cs(7,18): error CS1002: ; expected "
    "[/tmp/FullAttempt.csproj]"
)
EXTRA = (
    "/tmp/pinned-legacy/NopenLexer.cs(99,1): error CS1002: ; expected "
    "[/tmp/FullAttempt.csproj]"
)


def build_output(errors: list[str], count: int, *, success: bool = False) -> str:
    return (
        "  Determining projects to restore...\n"
        + "\n".join(errors)
        + "\n\n"
        + ("Build succeeded.\n" if success else "Build FAILED.\n")
        + "    0 Warning(s)\n"
        + f"    {count} Error(s)\n"
    )


def run_classifier(exit_code: int, stdout: str, stderr: str = "") -> subprocess.CompletedProcess[str]:
    with tempfile.TemporaryDirectory(prefix="ns002-classifier-") as directory:
        out = Path(directory) / "stdout.txt"
        err = Path(directory) / "stderr.txt"
        out.write_text(stdout, encoding="utf-8")
        err.write_text(stderr, encoding="utf-8")
        return subprocess.run(
            [sys.executable, str(CLASSIFIER), "--exit-code", str(exit_code),
             "--stdout-file", str(out), "--stderr-file", str(err)],
            capture_output=True, text=True, check=False,
        )


class DiagnosticGuardTests(unittest.TestCase):
    def verify(self, label: str, exit_code: int, stdout: str, stderr: str,
               expected_exit: int, expected_classification: str) -> None:
        result = run_classifier(exit_code, stdout, stderr)
        self.assertEqual(
            result.returncode, expected_exit,
            f"{label}: expected exit={expected_exit}, got {result.returncode}\n"
            f"stdout={result.stdout}\nstderr={result.stderr}",
        )
        self.assertIn(
            "FULL_SOURCE_BUILD_CLASSIFICATION=" + expected_classification,
            result.stdout, f"{label}: stdout={result.stdout}",
        )
        self.assertIn(
            "FULL_SOURCE_BUILD_GUARD_STATUS=" +
            ("PASS" if expected_exit == 0 else "REJECTED"), result.stdout,
        )
        print(
            f"GUARD_SELFTEST={label} INJECTED_BUILD_EXIT={exit_code} "
            f"CLASSIFIER_EXIT={result.returncode} "
            f"CLASSIFICATION={expected_classification} PASS",
            flush=True,
        )

    def test_01_expected_single_error(self) -> None:
        # .NET build repeats the same error before/after Build FAILED. The
        # summary still describes one distinct compiler error.
        stdout = build_output([EXPECTED, EXPECTED], 1)
        self.verify("POSITIVE_EXPECTED_SINGLE_CS0234", 1, stdout, "", 0,
                    "EXPECTED_HISTORICAL_COMPILE_FAILURE")

    def test_02_wrong_error_instead_of_expected(self) -> None:
        self.verify("NEGATIVE_WRONG_CS1002", 1, build_output([WRONG], 1), "",
                    41, "UNEXPECTED_BUILD_FAILURE")

    def test_03_expected_plus_unrelated_error(self) -> None:
        stdout = build_output([EXPECTED], 2)
        self.verify("NEGATIVE_EXTRA_CS1002_STDERR", 1, stdout, EXTRA + "\n",
                    41, "UNEXPECTED_BUILD_FAILURE")

    def test_04_unexpected_build_success(self) -> None:
        self.verify("NEGATIVE_UNEXPECTED_BUILD_SUCCESS", 0,
                    build_output([], 0, success=True), "",
                    42, "UNEXPECTED_BUILD_SUCCESS")

    def test_05_expected_diagnostic_with_false_success_exit(self) -> None:
        self.verify("NEGATIVE_ZERO_EXIT_WITH_ERROR_TEXT", 0,
                    build_output([EXPECTED], 1), "",
                    42, "UNEXPECTED_BUILD_SUCCESS")

    def test_06_tool_failure_without_compile_error(self) -> None:
        self.verify("NEGATIVE_DOTNET_TOOL_FAILURE", 127,
                    "dotnet: command not found\n", "",
                    41, "UNEXPECTED_BUILD_FAILURE")

    def test_07_mismatched_error_count(self) -> None:
        self.verify("NEGATIVE_WRONG_ERROR_SUMMARY", 1,
                    build_output([EXPECTED], 2), "",
                    41, "UNEXPECTED_BUILD_FAILURE")

    def test_08_error_only_on_stderr(self) -> None:
        self.verify("POSITIVE_STDERR_DIAGNOSTIC", 1,
                    build_output([], 1), EXPECTED + "\n",
                    0, "EXPECTED_HISTORICAL_COMPILE_FAILURE")


if __name__ == "__main__":
    unittest.main(verbosity=2)
