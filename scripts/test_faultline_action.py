#!/usr/bin/env python3
"""Unit tests for scripts/faultline-action.py."""

from __future__ import annotations

import contextlib
import importlib.util
import io
import json
import os
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

SCRIPT_PATH = Path(__file__).resolve().parent / "faultline-action.py"
SPEC = importlib.util.spec_from_file_location("faultline_action", SCRIPT_PATH)
assert SPEC is not None and SPEC.loader is not None
fa = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(fa)


class FaultlineActionTests(unittest.TestCase):
    def test_parse_bool_and_exit_code_normalization(self) -> None:
        self.assertTrue(fa.parse_bool("true"))
        self.assertTrue(fa.parse_bool("YES"))
        self.assertFalse(fa.parse_bool("false"))
        self.assertTrue(fa.parse_bool("", default=True))
        self.assertEqual(0, fa.normalize_exit_code(True, 1))
        self.assertEqual(2, fa.normalize_exit_code(False, 2))
        self.assertEqual(1, fa.normalize_exit_code(False, 0))
        self.assertEqual(1, fa.normalize_exit_code(False, 255))

    def test_command_builders(self) -> None:
        audit_cmd, sarif = fa.build_audit_command(
            "dotnet-fl",
            {
                "INPUT_PATH": "./src",
                "INPUT_SARIF_FILE": "out.sarif",
                "INPUT_ASSEMBLIES": "./bin",
                "INPUT_BASELINE": "base.sarif",
                "INPUT_RULES": "FL0001,FL0010",
                "INPUT_WARN_ONLY": "true",
            },
        )
        self.assertEqual("out.sarif", sarif)
        self.assertEqual(
            [
                "dotnet-fl",
                "audit",
                "./src",
                "--format",
                "json",
                "--sarif",
                "out.sarif",
                "--assemblies",
                "./bin",
                "--baseline",
                "base.sarif",
                "--rules",
                "FL0001,FL0010",
                "--warn-only",
            ],
            audit_cmd,
        )

        fuzz_cmd = fa.build_fuzz_command(
            "dotnet-fl",
            {
                "INPUT_PATH": "App.Tests.csproj",
                "INPUT_SEEDS": "50",
                "INPUT_START_SEED": "auto",
                "INPUT_FILTER": "Raft",
                "INPUT_FAULT_CASE": "isolate:n2",
            },
        )
        self.assertEqual(
            [
                "dotnet-fl",
                "fuzz",
                "App.Tests.csproj",
                "--seeds",
                "50",
                "--start",
                "auto",
                "--format",
                "json",
                "--filter",
                "Raft",
                "--fault-case",
                "isolate:n2",
            ],
            fuzz_cmd,
        )

        replay_cmd = fa.build_replay_command(
            "dotnet-fl",
            {"INPUT_PATH": "App.Tests.csproj", "INPUT_FAULT_CASE": "isolate:n2", "INPUT_FILTER": "Raft"},
            42,
        )
        self.assertEqual(
            ["dotnet-fl", "replay", "App.Tests.csproj", "--seed", "42", "--fault-case", "isolate:n2", "--filter", "Raft"],
            replay_cmd,
        )

        inspect_cmd = fa.build_inspect_command("dotnet-fl", {"INPUT_PATH": "App.dll", "INPUT_UNCOVERED": "true"})
        self.assertEqual(["dotnet-fl", "inspect", "App.dll", "--format", "json", "--uncovered"], inspect_cmd)

    def test_remove_stale_sarif_preserves_matching_baseline(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            sarif = Path(tmp) / "shared.sarif"
            sarif.write_text("{}", encoding="utf-8")
            fa.remove_stale_sarif(str(sarif), str(sarif))
            self.assertTrue(sarif.exists())

            other = Path(tmp) / "stale.sarif"
            other.write_text("{}", encoding="utf-8")
            fa.remove_stale_sarif(str(other), str(sarif))
            self.assertFalse(other.exists())

    def test_escaping_and_annotations(self) -> None:
        self.assertEqual("a \\| &lt;b&gt; \\\\ c", fa.escape_markdown_cell("a | <b> \\ c"))
        self.assertEqual("``a\\|`b``", fa.format_code_span("a|`b", in_table=True))
        self.assertEqual("`` `edge` ``", fa.format_code_span("`edge`", in_table=True))
        self.assertTrue(fa.should_emit_annotations("auto", upload_sarif=False))
        self.assertFalse(fa.should_emit_annotations("auto", upload_sarif=True))
        self.assertTrue(fa.should_emit_annotations("always", upload_sarif=True))
        self.assertFalse(fa.should_emit_annotations("never", upload_sarif=False))

        annotations = fa.format_workflow_annotations(
            [
                {
                    "RuleId": "FL0001",
                    "Severity": "warning",
                    "FilePath": "src/A:B,C.cs",
                    "Line": 12,
                    "Column": 4,
                    "Message": "line1\nline2%100",
                },
                {"RuleId": "FL0011", "Severity": "note", "FilePath": "src/Dyn.cs", "Line": 7, "Column": 1, "Message": "dyn"},
            ]
        )
        self.assertEqual(2, len(annotations))
        self.assertIn("::warning title=FL0001,file=src/A%3AB%2CC.cs,line=12,col=4::line1%0Aline2%25100", annotations[0])
        self.assertTrue(annotations[1].startswith("::notice "))

        buf = io.StringIO()
        fa.print_untrusted_text("::error::injected", stream=buf)
        text = buf.getvalue()
        self.assertIn("::stop-commands::faultline-stop-", text)
        self.assertIn("::error::injected", text)

    def test_extract_json_object_handles_noise(self) -> None:
        self.assertEqual({"Passed": True}, fa.extract_json_object('{"Passed": true}'))
        self.assertEqual({"Passed": False}, fa.extract_json_object('Test run...\n{"Passed": false}\n'))
        self.assertIsNone(fa.extract_json_object("not json at all"))

    def test_run_action_audit_mode_writes_summary_and_outputs(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            sarif = Path(tmp) / "faultline.sarif"
            sarif.write_text(json.dumps({"version": "2.1.0", "runs": [{"results": []}]}), encoding="utf-8")
            gh_out = Path(tmp) / "gh_output.txt"
            gh_sum = Path(tmp) / "gh_summary.md"

            report = {
                "Target": "./src",
                "FilesScanned": 4,
                "Passed": False,
                "Warnings": 1,
                "Notes": 0,
                "Findings": [
                    {
                        "RuleId": "FL0003",
                        "FilePath": "src/Worker.cs",
                        "Line": 10,
                        "Column": 9,
                        "Severity": "warning",
                        "Message": "Thread.Sleep blocks simulation",
                    }
                ],
                "Baseline": {"NewCount": 1, "BaselinedCount": 2, "ResolvedCount": 1},
            }

            fake_proc = mock.Mock(returncode=1, stdout=json.dumps(report), stderr="")
            env = {
                "INPUT_MODE": "audit",
                "INPUT_PATH": "./src",
                "INPUT_SARIF_FILE": str(sarif),
                "INPUT_UPLOAD_SARIF": "false",
                "INPUT_FAIL_ON_ERROR": "true",
                "INPUT_TOOL_COMMAND": "/fake/dotnet-fl",
                "GITHUB_OUTPUT": str(gh_out),
                "GITHUB_STEP_SUMMARY": str(gh_sum),
            }

            with (
                mock.patch.object(fa, "remove_stale_sarif"),
                mock.patch.object(fa.subprocess, "run", return_value=fake_proc),
            ):
                rc = fa.run_action(env)

            self.assertEqual(0, rc)
            out_text = gh_out.read_text(encoding="utf-8")
            self.assertIn("passed=false", out_text)
            self.assertIn("should-fail=true", out_text)
            self.assertIn("new-count=1", out_text)
            self.assertIn("baselined-count=2", out_text)
            self.assertIn("resolved-count=1", out_text)

            sum_text = gh_sum.read_text(encoding="utf-8")
            self.assertIn("## Faultline Audit — Failed", sum_text)
            self.assertIn("FL0003", sum_text)

    def test_run_action_fuzz_mode_auto_replays_on_failure(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            gh_out = Path(tmp) / "gh_output.txt"
            gh_sum = Path(tmp) / "gh_summary.md"
            trace_file = Path(tmp) / "trace.log"

            fuzz_report = {
                "Target": "App.Tests.csproj",
                "Passed": False,
                "SeedsRequested": 10,
                "SeedsExecuted": 4,
                "StartSeed": 1,
                "FailingSeed": 4,
                "ExitCode": 1,
                "ReplayCommand": "dotnet fl replay App.Tests.csproj --seed 4",
                "FaultCase": "isolate:n2",
            }
            fuzz_proc = mock.Mock(returncode=1, stdout=json.dumps(fuzz_report), stderr="")
            replay_proc = mock.Mock(returncode=1, stdout="[t=00:00:01] n1 -> n2 DROP\nAssertion failed", stderr="")

            env = {
                "INPUT_MODE": "fuzz",
                "INPUT_PATH": "App.Tests.csproj",
                "INPUT_SEEDS": "10",
                "INPUT_FAULT_CASE": "isolate:n2",
                "INPUT_REPLAY_ON_FAILURE": "true",
                "INPUT_TRACE_FILE": str(trace_file),
                "INPUT_TOOL_COMMAND": "/fake/dotnet-fl",
                "GITHUB_OUTPUT": str(gh_out),
                "GITHUB_STEP_SUMMARY": str(gh_sum),
            }

            with mock.patch.object(fa.subprocess, "run", side_effect=[fuzz_proc, replay_proc]) as run_mock:
                rc = fa.run_action(env)

            self.assertEqual(0, rc)
            self.assertEqual(2, run_mock.call_count)
            self.assertTrue(trace_file.is_file())
            self.assertIn("n1 -> n2 DROP", trace_file.read_text(encoding="utf-8"))

            out_text = gh_out.read_text(encoding="utf-8")
            self.assertIn("mode=fuzz", out_text)
            self.assertIn("passed=false", out_text)
            self.assertIn("failing-seed=4", out_text)
            self.assertIn("replay-command=dotnet fl replay App.Tests.csproj --seed 4", out_text)

            sum_text = gh_sum.read_text(encoding="utf-8")
            self.assertIn("## Faultline Fuzz — Failed", sum_text)
            self.assertIn("dotnet fl replay App.Tests.csproj --seed 4", sum_text)
            self.assertIn("n1 -> n2 DROP", sum_text)

    def test_run_action_inspect_mode_and_invalid_mode(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            gh_out = Path(tmp) / "gh_output.txt"
            gh_sum = Path(tmp) / "gh_summary.md"

            inspect_report = {
                "Assembly": "MyService.dll",
                "InterceptableCount": 7,
                "Mode": "RuntimeAsync",
                "HasMixedAsyncModes": True,
                "RuntimeAsyncMethodCount": 5,
                "StateMachineMethodCount": 1,
                "CustomAsyncMethodBuilderCount": 1,
                "IsAotCompatible": True,
                "IsTrimmable": True,
                "Matches": [],
                "Uncovered": [
                    {"Signature": "System.Threading.Thread.Sleep(System.Int32)", "CallCount": 2, "SampleCallers": ["Svc.Run"]}
                ],
            }
            fake_proc = mock.Mock(returncode=0, stdout=json.dumps(inspect_report), stderr="")
            env = {
                "INPUT_MODE": "inspect",
                "INPUT_PATH": "MyService.dll",
                "INPUT_TOOL_COMMAND": "/fake/dotnet-fl",
                "GITHUB_OUTPUT": str(gh_out),
                "GITHUB_STEP_SUMMARY": str(gh_sum),
            }

            with mock.patch.object(fa.subprocess, "run", return_value=fake_proc):
                self.assertEqual(0, fa.run_action(env))

            out_text = gh_out.read_text(encoding="utf-8")
            self.assertIn("mode=inspect", out_text)
            self.assertIn("passed=true", out_text)
            self.assertIn("interceptable-count=7", out_text)
            self.assertIn("uncovered-count=2", out_text)
            self.assertIn("[mixed-mode]", gh_sum.read_text(encoding="utf-8"))

            with self.assertRaises(ValueError):
                fa.run_action({"INPUT_MODE": "bogus", "INPUT_TOOL_COMMAND": "/fake/dotnet-fl"})

    def test_run_fuzz_mode_handles_non_numeric_seeds_error_without_crashing(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            gh_out = Path(tmp) / "gh_output.txt"
            gh_sum = Path(tmp) / "gh_summary.md"
            fake_proc = mock.Mock(returncode=2, stdout="", stderr="Invalid --seeds 'abc'. Expected a positive integer.")
            env = {
                "INPUT_MODE": "fuzz",
                "INPUT_PATH": "App.Tests.csproj",
                "INPUT_SEEDS": "abc",
                "INPUT_TOOL_COMMAND": "/fake/dotnet-fl",
                "GITHUB_OUTPUT": str(gh_out),
                "GITHUB_STEP_SUMMARY": str(gh_sum),
            }

            with mock.patch.object(fa.subprocess, "run", return_value=fake_proc):
                self.assertEqual(0, fa.run_action(env))

            out_text = gh_out.read_text(encoding="utf-8")
            self.assertIn("passed=false", out_text)
            self.assertIn("exit-code=2", out_text)
            self.assertIn("should-fail=true", out_text)

    def test_run_fuzz_mode_emits_redirected_stderr_when_json_report_fails(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            gh_out = Path(tmp) / "gh_output.txt"
            gh_sum = Path(tmp) / "gh_summary.md"
            fuzz_report = {
                "Target": "App.Tests.csproj",
                "Passed": False,
                "SeedsRequested": 10,
                "SeedsExecuted": 1,
                "StartSeed": 1,
                "FailingSeed": 1,
                "ExitCode": 1,
                "ReplayCommand": "dotnet fl replay App.Tests.csproj --seed 1",
            }
            fuzz_proc = mock.Mock(
                returncode=1,
                stdout=json.dumps(fuzz_report),
                stderr="error CS1002: ; expected\n::error::spoofed",
            )
            env = {
                "INPUT_MODE": "fuzz",
                "INPUT_PATH": "App.Tests.csproj",
                "INPUT_SEEDS": "10",
                "INPUT_REPLAY_ON_FAILURE": "false",
                "INPUT_TOOL_COMMAND": "/fake/dotnet-fl",
                "GITHUB_OUTPUT": str(gh_out),
                "GITHUB_STEP_SUMMARY": str(gh_sum),
            }

            out_buf = io.StringIO()
            err_buf = io.StringIO()
            with (
                mock.patch.object(fa.subprocess, "run", return_value=fuzz_proc),
                contextlib.redirect_stdout(out_buf),
                contextlib.redirect_stderr(err_buf),
            ):
                self.assertEqual(0, fa.run_action(env))

            self.assertIn("::group::Failing fuzz run output", out_buf.getvalue())
            self.assertIn("::endgroup::", out_buf.getvalue())
            err_text = err_buf.getvalue()
            self.assertIn("::stop-commands::faultline-stop-", err_text)
            self.assertIn("error CS1002: ; expected", err_text)
            self.assertIn("::error::spoofed", err_text)

            # Passing runs should not emit a failing output group even if stderr has benign warnings.
            pass_report = dict(fuzz_report, Passed=True, SeedsExecuted=10, FailingSeed=None, ExitCode=0, ReplayCommand=None)
            pass_proc = mock.Mock(returncode=0, stdout=json.dumps(pass_report), stderr="warning CS0168: unused")
            pass_out_buf = io.StringIO()
            pass_err_buf = io.StringIO()
            with (
                mock.patch.object(fa.subprocess, "run", return_value=pass_proc),
                contextlib.redirect_stdout(pass_out_buf),
                contextlib.redirect_stderr(pass_err_buf),
            ):
                self.assertEqual(0, fa.run_action(env))

            self.assertNotIn("::group::Failing fuzz run output", pass_out_buf.getvalue())
            self.assertEqual("", pass_err_buf.getvalue())

    def test_action_yml_python_probe_skips_broken_python3_stub(self) -> None:
        action_yml = (SCRIPT_PATH.parent.parent / "action.yml").read_text(encoding="utf-8")
        marker = "      run: |\n"
        start = action_yml.index(marker) + len(marker)
        end = action_yml.index("\n    - name: Upload SARIF", start)
        snippet_lines = [line[8:] if line.startswith("        ") else line for line in action_yml[start:end].splitlines()]
        probe_script = "\n".join(snippet_lines)

        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            bin_dir = tmp_path / "bin"
            bin_dir.mkdir()
            action_dir = tmp_path / "action"
            (action_dir / "scripts").mkdir(parents=True)
            (action_dir / "scripts" / "faultline-action.py").write_text("print('PROBED_OK')\n", encoding="utf-8")

            bash_bin = shutil.which("bash") or "/bin/bash"

            # Simulate WindowsApps python3.exe stub returning exit code 49.
            bad_py3 = bin_dir / "python3"
            bad_py3.write_text(f"#!{bash_bin}\necho 'Python was not found' >&2\nexit 49\n", encoding="utf-8")
            bad_py3.chmod(bad_py3.stat().st_mode | stat.S_IEXEC)

            # Working python candidate forwarding to the real interpreter.
            good_py = bin_dir / "python"
            good_py.write_text(f"#!{bash_bin}\nexec \"{sys.executable}\" \"$@\"\n", encoding="utf-8")
            good_py.chmod(good_py.stat().st_mode | stat.S_IEXEC)

            env = {
                "PATH": f"{bin_dir}:{os.environ.get('PATH', '')}",
                "ACTION_PATH": str(action_dir),
            }
            proc = subprocess.run([bash_bin, "-c", probe_script], env=env, capture_output=True, text=True, check=False)
            self.assertEqual(0, proc.returncode, msg=proc.stderr)
            self.assertIn("PROBED_OK", proc.stdout)

            # When neither python3 nor python works, probe exits non-zero with an actionable error.
            good_py.write_text(f"#!{bash_bin}\nexit 49\n", encoding="utf-8")
            fail_env = {"PATH": str(bin_dir), "ACTION_PATH": str(action_dir)}
            fail_proc = subprocess.run([bash_bin, "-c", probe_script], env=fail_env, capture_output=True, text=True, check=False)
            self.assertNotEqual(0, fail_proc.returncode)
            self.assertIn("requires Python 3.9 or newer", fail_proc.stderr)


if __name__ == "__main__":
    unittest.main()
