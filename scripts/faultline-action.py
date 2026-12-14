#!/usr/bin/env python3
"""Helper script for the Faultline DST GitHub Action (action.yml).

All GitHub Action inputs are read from environment variables to prevent
expression injection and shell-quoting bugs across Linux, macOS, and Windows.
"""

from __future__ import annotations

import html
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import uuid
from pathlib import Path
from typing import Any

MAX_WORKFLOW_ANNOTATIONS = 25
MAX_SUMMARY_ITEMS = 25
MAX_TRACE_TAIL_LINES = 60
TOOL_PACKAGE_ID = "Faultline.Tool"


def parse_bool(value: str | None, default: bool = False) -> bool:
    if value is None or value.strip() == "":
        return default
    return value.strip().lower() in ("1", "true", "yes", "on")


def normalize_exit_code(passed: bool, returncode: int) -> int:
    if passed:
        return 0
    if 1 <= returncode <= 125:
        return returncode
    return 1


def resolve_tool_binary(tool_dir: Path) -> str:
    for name in ("dotnet-fl.exe", "dotnet-fl"):
        candidate = tool_dir / name
        if candidate.is_file():
            return str(candidate)
    return str(tool_dir / ("dotnet-fl.exe" if os.name == "nt" else "dotnet-fl"))


def build_install_command(tool_dir: Path, tool_version: str, tool_source: str) -> list[str]:
    cmd = ["dotnet", "tool", "install", TOOL_PACKAGE_ID, "--tool-path", str(tool_dir)]
    if tool_version.strip():
        cmd.extend(["--version", tool_version.strip()])
    if tool_source.strip():
        cmd.extend(["--add-source", tool_source.strip()])
    return cmd


def install_tool(env: dict[str, str]) -> tuple[str, Path | None]:
    explicit_cmd = env.get("INPUT_TOOL_COMMAND", "").strip()
    if explicit_cmd:
        return explicit_cmd, None

    runner_temp = env.get("RUNNER_TEMP") or env.get("TMPDIR") or tempfile.gettempdir()
    Path(runner_temp).mkdir(parents=True, exist_ok=True)
    tool_dir = Path(tempfile.mkdtemp(prefix="faultline-tool-", dir=runner_temp))

    cmd = build_install_command(
        tool_dir=tool_dir,
        tool_version=env.get("INPUT_TOOL_VERSION", ""),
        tool_source=env.get("INPUT_TOOL_SOURCE", ""),
    )
    print(f"::group::Installing {TOOL_PACKAGE_ID}")
    result = subprocess.run(
        cmd, env=env, capture_output=True, text=True, encoding="utf-8", errors="replace", check=False
    )
    print_untrusted_text(result.stdout)
    if result.stderr:
        print_untrusted_text(result.stderr, stream=sys.stderr)
    print("::endgroup::")
    if result.returncode != 0:
        shutil.rmtree(tool_dir, ignore_errors=True)
        raise RuntimeError(f"Failed to install {TOOL_PACKAGE_ID} (exit code {result.returncode}).")

    binary = resolve_tool_binary(tool_dir)
    if not Path(binary).is_file():
        shutil.rmtree(tool_dir, ignore_errors=True)
        raise RuntimeError(f"Installed {TOOL_PACKAGE_ID}, but executable was not found at '{binary}'.")
    return binary, tool_dir


def build_audit_command(tool_binary: str, env: dict[str, str]) -> tuple[list[str], str]:
    target_path = env.get("INPUT_PATH", ".").strip() or "."
    sarif_file = env.get("INPUT_SARIF_FILE", "faultline.sarif").strip() or "faultline.sarif"
    cmd = [tool_binary, "audit", target_path, "--format", "json", "--sarif", sarif_file]

    assemblies = env.get("INPUT_ASSEMBLIES", "").strip()
    if assemblies:
        cmd.extend(["--assemblies", assemblies])
    baseline = env.get("INPUT_BASELINE", "").strip()
    if baseline:
        cmd.extend(["--baseline", baseline])
    rules = env.get("INPUT_RULES", "").strip()
    if rules:
        cmd.extend(["--rules", rules])
    if parse_bool(env.get("INPUT_WARN_ONLY"), default=False):
        cmd.append("--warn-only")
    return cmd, sarif_file


def build_fuzz_command(tool_binary: str, env: dict[str, str]) -> list[str]:
    target_path = env.get("INPUT_PATH", ".").strip() or "."
    seeds = env.get("INPUT_SEEDS", "25").strip() or "25"
    start_seed = env.get("INPUT_START_SEED", "1").strip() or "1"
    cmd = [tool_binary, "fuzz", target_path, "--seeds", seeds, "--start", start_seed, "--format", "json"]

    filter_expr = env.get("INPUT_FILTER", "").strip()
    if filter_expr:
        cmd.extend(["--filter", filter_expr])
    fault_case = env.get("INPUT_FAULT_CASE", "").strip()
    if fault_case:
        cmd.extend(["--fault-case", fault_case])
    return cmd


def build_replay_command(tool_binary: str, env: dict[str, str], failing_seed: int) -> list[str]:
    target_path = env.get("INPUT_PATH", ".").strip() or "."
    cmd = [tool_binary, "replay", target_path, "--seed", str(failing_seed)]
    fault_case = env.get("INPUT_FAULT_CASE", "").strip()
    if fault_case:
        cmd.extend(["--fault-case", fault_case])
    filter_expr = env.get("INPUT_FILTER", "").strip()
    if filter_expr:
        cmd.extend(["--filter", filter_expr])
    return cmd


def build_inspect_command(tool_binary: str, env: dict[str, str]) -> list[str]:
    target_path = env.get("INPUT_PATH", ".").strip() or "."
    cmd = [tool_binary, "inspect", target_path, "--format", "json"]
    if parse_bool(env.get("INPUT_UNCOVERED"), default=True):
        cmd.append("--uncovered")
    return cmd


def remove_stale_sarif(sarif_file: str, baseline_file: str) -> None:
    sarif_path = Path(sarif_file)
    if not sarif_path.is_file():
        return
    if baseline_file.strip():
        try:
            if sarif_path.resolve() == Path(baseline_file.strip()).resolve():
                return
        except OSError:
            pass
    try:
        sarif_path.unlink()
    except OSError:
        pass


def extract_json_object(stdout: str) -> dict[str, Any] | None:
    stripped = stdout.strip()
    if not stripped:
        return None
    try:
        parsed = json.loads(stripped)
        return parsed if isinstance(parsed, dict) else None
    except json.JSONDecodeError:
        for line in reversed(stripped.splitlines()):
            line = line.strip()
            if line.startswith("{") and line.endswith("}"):
                try:
                    parsed = json.loads(line)
                    if isinstance(parsed, dict):
                        return parsed
                except json.JSONDecodeError:
                    continue
        start = stripped.find("{")
        end = stripped.rfind("}")
        if start >= 0 and end > start:
            try:
                parsed = json.loads(stripped[start : end + 1])
                return parsed if isinstance(parsed, dict) else None
            except json.JSONDecodeError:
                return None
        return None


def sarif_has_runs(sarif_path: str) -> bool:
    path = Path(sarif_path)
    if not path.is_file():
        return False
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError):
        return False
    runs = data.get("runs")
    return isinstance(runs, list) and len(runs) > 0


def escape_markdown_cell(text: str) -> str:
    single_line = text.replace("\r", " ").replace("\n", " ")
    escaped_html = html.escape(single_line, quote=False)
    return escaped_html.replace("\\", "\\\\").replace("|", "\\|")


def format_code_span(text: str, in_table: bool = False) -> str:
    single_line = text.replace("\r", " ").replace("\n", " ")
    if in_table:
        single_line = single_line.replace("|", "\\|")
    runs = re.findall(r"`+", single_line)
    fence = "`" * (max((len(r) for r in runs), default=0) + 1)
    if single_line.startswith("`") or single_line.endswith("`") or (single_line.startswith(" ") and single_line.endswith(" ")):
        return f"{fence} {single_line} {fence}"
    return f"{fence}{single_line}{fence}"


def escape_annotation_property(value: str) -> str:
    return (
        value.replace("%", "%25")
        .replace("\r", "%0D")
        .replace("\n", "%0A")
        .replace(":", "%3A")
        .replace(",", "%2C")
    )


def escape_annotation_data(value: str) -> str:
    return value.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")


def print_untrusted_text(text: str, stream: Any = None) -> None:
    if not text:
        return
    target = stream if stream is not None else sys.stdout
    token = f"faultline-stop-{uuid.uuid4().hex}"
    print(f"::stop-commands::{token}", file=target)
    print(text.rstrip("\n"), file=target)
    print(f"::{token}::", file=target)


def format_workflow_annotations(
    findings: list[dict[str, Any]], max_count: int = MAX_WORKFLOW_ANNOTATIONS
) -> list[str]:
    annotations: list[str] = []
    for item in findings[:max_count]:
        level = str(item.get("Severity") or "warning").lower()
        command = "error" if level == "error" else ("notice" if level == "note" else "warning")
        rule_id = str(item.get("RuleId") or "FL")
        message = str(item.get("Message") or "")
        file_path = str(item.get("FilePath") or "")
        line = int(item.get("Line") or 0)
        col = int(item.get("Column") or 0)

        props = [f"title={escape_annotation_property(rule_id)}"]
        if file_path:
            props.append(f"file={escape_annotation_property(file_path)}")
        if line > 0:
            props.append(f"line={line}")
        if col > 0:
            props.append(f"col={col}")
        annotations.append(f"::{command} {','.join(props)}::{escape_annotation_data(message)}")
    return annotations


def should_emit_annotations(annotations_mode: str, upload_sarif: bool) -> bool:
    mode = annotations_mode.strip().lower() or "auto"
    if mode == "always":
        return True
    if mode == "never":
        return False
    return not upload_sarif


def write_github_outputs(output_path: str | None, outputs: dict[str, str]) -> None:
    if not output_path:
        return
    with open(output_path, "a", encoding="utf-8") as handle:
        for key, value in outputs.items():
            clean_key = re.sub(r"[^A-Za-z0-9_-]", "_", key)
            if "\n" in value or "\r" in value:
                delimiter = f"FAULTLINE_EOF_{uuid.uuid4().hex}"
                handle.write(f"{clean_key}<<{delimiter}\n{value}\n{delimiter}\n")
            else:
                handle.write(f"{clean_key}={value}\n")


def append_summary(env: dict[str, str], markdown: str) -> None:
    if not parse_bool(env.get("INPUT_WRITE_SUMMARY"), default=True):
        return
    summary_path = env.get("GITHUB_STEP_SUMMARY")
    if summary_path:
        with open(summary_path, "a", encoding="utf-8") as handle:
            handle.write(markdown)


def render_audit_summary(report: dict[str, Any], sarif_file: str, sarif_exists: bool) -> str:
    passed = bool(report.get("Passed", False))
    findings = report.get("Findings") or []
    vendor_hints = report.get("VendorAssemblyHints") or []
    baseline = report.get("Baseline")
    status = "Passed" if passed else "Failed"
    lines = [f"## Faultline Audit — {status}", ""]

    if isinstance(baseline, dict):
        lines.extend(
            [
                "| Metric | Count |",
                "| :--- | ---: |",
                f"| Files scanned | {int(report.get('FilesScanned') or 0)} |",
                f"| New findings | {int(baseline.get('NewCount') or 0)} |",
                f"| Baselined findings | {int(baseline.get('BaselinedCount') or 0)} |",
                f"| Resolved findings | {int(baseline.get('ResolvedCount') or 0)} |",
                f"| Active warnings / notes | {int(report.get('Warnings') or 0)} / {int(report.get('Notes') or 0)} |",
                "",
            ]
        )
    else:
        lines.extend(
            [
                "| Metric | Count |",
                "| :--- | ---: |",
                f"| Files scanned | {int(report.get('FilesScanned') or 0)} |",
                f"| Total findings | {len(findings)} |",
                f"| Warnings | {int(report.get('Warnings') or 0)} |",
                f"| Notes | {int(report.get('Notes') or 0)} |",
                "",
            ]
        )

    if sarif_exists:
        lines.extend([f"**SARIF output:** {format_code_span(sarif_file)}", ""])

    if findings:
        heading = "### New Findings" if isinstance(baseline, dict) else "### Findings"
        lines.extend([heading, "", "| Rule | Level | Location | Message |", "| :--- | :--- | :--- | :--- |"])
        for item in findings[:MAX_SUMMARY_ITEMS]:
            rule = format_code_span(str(item.get("RuleId") or ""), in_table=True)
            level = escape_markdown_cell(str(item.get("Severity") or "warning"))
            loc = format_code_span(f"{item.get('FilePath') or '<unknown>'}:{int(item.get('Line') or 0)}", in_table=True)
            msg = escape_markdown_cell(str(item.get("Message") or ""))
            lines.append(f"| {rule} | {level} | {loc} | {msg} |")
        remaining = len(findings) - MAX_SUMMARY_ITEMS
        if remaining > 0:
            lines.extend(["", f"_...and {remaining} more finding(s) in {format_code_span(sarif_file)}._"])
        lines.append("")

    if vendor_hints:
        lines.extend(["### Referenced Assembly Hints", "", "| Assembly | Wall-Time Calls | Seeded Random | APIs |", "| :--- | ---: | ---: | :--- |"])
        for hint in vendor_hints[:MAX_SUMMARY_ITEMS]:
            asm = format_code_span(str(hint.get("FileName") or ""), in_table=True)
            apis = ", ".join(str(a) for a in (hint.get("DistinctApis") or []))
            lines.append(
                f"| {asm} | {int(hint.get('WallTimeCallCount') or 0)} | {int(hint.get('SeededRandomCallCount') or 0)} | {escape_markdown_cell(apis)} |"
            )
        lines.append("")

    return "\n".join(lines).rstrip() + "\n"


def render_fuzz_summary(report: dict[str, Any], trace_file: str, trace_tail: str) -> str:
    passed = bool(report.get("Passed", False))
    status = "Passed" if passed else "Failed"
    lines = [
        f"## Faultline Fuzz — {status}",
        "",
        "| Metric | Value |",
        "| :--- | :--- |",
        f"| Target | {format_code_span(str(report.get('Target') or ''), in_table=True)} |",
        f"| Seeds explored | {int(report.get('SeedsExecuted') or 0)} / {int(report.get('SeedsRequested') or 0)} |",
        f"| Start seed | `{int(report.get('StartSeed') or 1)}` |",
    ]
    if report.get("FaultCase"):
        lines.append(f"| Fault case | {format_code_span(str(report['FaultCase']), in_table=True)} |")
    if report.get("FailingSeed") is not None:
        lines.append(f"| Failing seed | `{report['FailingSeed']}` |")
    lines.append("")

    if report.get("ReplayCommand"):
        lines.extend(["### Reproduce Locally", "", f"```bash\n{report['ReplayCommand']}\n```", ""])

    if trace_tail:
        lines.extend(
            [
                f"### Replay Trace Tail ({format_code_span(trace_file)})",
                "",
                "```text",
                trace_tail.rstrip("\n"),
                "```",
                "",
            ]
        )

    return "\n".join(lines).rstrip() + "\n"


def render_inspect_summary(report: dict[str, Any]) -> str:
    mixed = " `[mixed-mode]`" if report.get("HasMixedAsyncModes") else ""
    uncovered = report.get("Uncovered") or []
    uncovered_total = sum(int(u.get("CallCount") or 0) for u in uncovered)
    lines = [
        f"## Faultline Inspect — {format_code_span(str(report.get('Assembly') or ''))}",
        "",
        "| Metric | Value |",
        "| :--- | :--- |",
        f"| Async mode | `{report.get('Mode')}`{mixed} (runtime-async={int(report.get('RuntimeAsyncMethodCount') or 0)}, state-machine={int(report.get('StateMachineMethodCount') or 0)}, custom-builders={int(report.get('CustomAsyncMethodBuilderCount') or 0)}) |",
        f"| AOT / Trimming | `IsAotCompatible={report.get('IsAotCompatible')}`, `IsTrimmable={report.get('IsTrimmable')}` |",
        f"| Interceptable call sites | {int(report.get('InterceptableCount') or 0)} |",
        f"| Uncovered escape candidates | {uncovered_total} call site(s) across {len(uncovered)} signature(s) |",
        "",
    ]
    if uncovered:
        lines.extend(["### Uncovered Escape Candidates", "", "| Count | Signature | Sample Callers |", "| ---: | :--- | :--- |"])
        for item in uncovered[:MAX_SUMMARY_ITEMS]:
            sig = format_code_span(str(item.get("Signature") or ""), in_table=True)
            callers = ", ".join(str(c) for c in (item.get("SampleCallers") or []))
            lines.append(f"| {int(item.get('CallCount') or 0)} | {sig} | {escape_markdown_cell(callers)} |")
        lines.append("")

    return "\n".join(lines).rstrip() + "\n"


def build_subprocess_env(env: dict[str, str]) -> dict[str, str]:
    sub_env = dict(env)
    if not sub_env.get("DOTNET_ROOT"):
        dotnet_bin = shutil.which("dotnet", path=sub_env.get("PATH"))
        if dotnet_bin:
            sub_env["DOTNET_ROOT"] = str(Path(dotnet_bin).resolve().parent)
    return sub_env


def run_audit_mode(tool_binary: str, env: dict[str, str]) -> dict[str, str]:
    cmd, sarif_file = build_audit_command(tool_binary, env)
    remove_stale_sarif(sarif_file, env.get("INPUT_BASELINE", ""))
    print_untrusted_text(f"Running: {' '.join(cmd)}")

    proc = subprocess.run(cmd, env=env, capture_output=True, text=True, encoding="utf-8", errors="replace", check=False)
    report = extract_json_object(proc.stdout)
    sarif_exists = sarif_has_runs(sarif_file)

    if report is None:
        print_untrusted_text(proc.stdout)
        if proc.stderr:
            print_untrusted_text(proc.stderr, stream=sys.stderr)
        report = {
            "Passed": proc.returncode == 0,
            "FilesScanned": 0,
            "Findings": [],
            "Warnings": 0,
            "Notes": 0,
        }

    findings = report.get("Findings") or []
    baseline = report.get("Baseline")
    passed = bool(report.get("Passed", False)) and proc.returncode == 0
    exit_code = normalize_exit_code(passed, proc.returncode)
    upload_sarif = parse_bool(env.get("INPUT_UPLOAD_SARIF"), default=True)
    fail_on_error = parse_bool(env.get("INPUT_FAIL_ON_ERROR"), default=True)

    print(
        f"Faultline Audit {'PASSED' if passed else 'FAILED'}: "
        f"{len(findings)} active finding(s) ({int(report.get('Warnings') or 0)} warnings, "
        f"{int(report.get('Notes') or 0)} notes) across {int(report.get('FilesScanned') or 0)} file(s)."
    )
    if should_emit_annotations(env.get("INPUT_ANNOTATIONS", "auto"), upload_sarif):
        for line in format_workflow_annotations(findings):
            print(line)

    append_summary(env, render_audit_summary(report, sarif_file, sarif_exists))

    return {
        "mode": "audit",
        "passed": "true" if passed else "false",
        "exit-code": str(exit_code),
        "sarif-file": sarif_file,
        "should-upload-sarif": "true" if (upload_sarif and sarif_exists) else "false",
        "should-fail": "true" if (fail_on_error and not passed) else "false",
        "total": str(len(findings)),
        "warnings": str(int(report.get("Warnings") or 0)),
        "notes": str(int(report.get("Notes") or 0)),
        "new-count": str(int(baseline.get("NewCount") or 0) if isinstance(baseline, dict) else len(findings)),
        "baselined-count": str(int(baseline.get("BaselinedCount") or 0) if isinstance(baseline, dict) else 0),
        "resolved-count": str(int(baseline.get("ResolvedCount") or 0) if isinstance(baseline, dict) else 0),
        "failing-seed": "",
        "replay-command": "",
        "trace-file": "",
        "interceptable-count": "0",
        "uncovered-count": "0",
    }


def run_fuzz_mode(tool_binary: str, env: dict[str, str]) -> dict[str, str]:
    cmd = build_fuzz_command(tool_binary, env)
    print_untrusted_text(f"Running: {' '.join(cmd)}")

    proc = subprocess.run(cmd, env=env, capture_output=True, text=True, encoding="utf-8", errors="replace", check=False)
    report = extract_json_object(proc.stdout)
    report_parsed = report is not None
    if report is None:
        print_untrusted_text(proc.stdout)
        if proc.stderr:
            print_untrusted_text(proc.stderr, stream=sys.stderr)
        try:
            seeds_requested = int((env.get("INPUT_SEEDS") or "25").strip())
        except ValueError:
            seeds_requested = 0
        report = {
            "Target": env.get("INPUT_PATH", "."),
            "Passed": proc.returncode == 0,
            "SeedsRequested": seeds_requested,
            "SeedsExecuted": 0,
            "StartSeed": 1,
            "FailingSeed": None,
            "ExitCode": proc.returncode,
            "ReplayCommand": None,
        }

    passed = bool(report.get("Passed", False)) and proc.returncode == 0
    if not passed and report_parsed and proc.stderr:
        print("::group::Failing fuzz run output", flush=True)
        print_untrusted_text(proc.stderr, stream=sys.stderr)
        sys.stderr.flush()
        print("::endgroup::", flush=True)
    exit_code = normalize_exit_code(passed, proc.returncode)
    failing_seed = report.get("FailingSeed")
    replay_cmd_str = str(report.get("ReplayCommand") or "")
    trace_file = env.get("INPUT_TRACE_FILE", "faultline-replay-trace.log").strip() or "faultline-replay-trace.log"
    saved_trace_file = ""
    trace_tail = ""

    if not passed and failing_seed is not None and parse_bool(env.get("INPUT_REPLAY_ON_FAILURE"), default=True):
        replay_cmd = build_replay_command(tool_binary, env, int(failing_seed))
        print(f"::group::Auto-replaying failing seed {failing_seed} with FAULTLINE_TRACE=1")
        replay_proc = subprocess.run(
            replay_cmd, env=env, capture_output=True, text=True, encoding="utf-8", errors="replace", check=False
        )
        combined_trace = (replay_proc.stdout or "") + ("\n" + replay_proc.stderr if replay_proc.stderr else "")
        trace_path = Path(trace_file)
        if trace_path.parent:
            trace_path.parent.mkdir(parents=True, exist_ok=True)
        trace_path.write_text(combined_trace, encoding="utf-8")
        saved_trace_file = trace_file
        trace_lines = combined_trace.splitlines()
        trace_tail = "\n".join(trace_lines[-MAX_TRACE_TAIL_LINES:])
        print_untrusted_text(trace_tail)
        print("::endgroup::")

    print(
        f"Faultline Fuzz {'PASSED' if passed else 'FAILED'}: "
        f"explored {int(report.get('SeedsExecuted') or 0)}/{int(report.get('SeedsRequested') or 0)} seed(s)."
    )
    append_summary(env, render_fuzz_summary(report, saved_trace_file or trace_file, trace_tail))

    fail_on_error = parse_bool(env.get("INPUT_FAIL_ON_ERROR"), default=True)
    return {
        "mode": "fuzz",
        "passed": "true" if passed else "false",
        "exit-code": str(exit_code),
        "sarif-file": "",
        "should-upload-sarif": "false",
        "should-fail": "true" if (fail_on_error and not passed) else "false",
        "total": "0",
        "warnings": "0",
        "notes": "0",
        "new-count": "0",
        "baselined-count": "0",
        "resolved-count": "0",
        "failing-seed": "" if failing_seed is None else str(failing_seed),
        "replay-command": replay_cmd_str,
        "trace-file": saved_trace_file,
        "interceptable-count": "0",
        "uncovered-count": "0",
    }


def run_inspect_mode(tool_binary: str, env: dict[str, str]) -> dict[str, str]:
    cmd = build_inspect_command(tool_binary, env)
    print_untrusted_text(f"Running: {' '.join(cmd)}")

    proc = subprocess.run(cmd, env=env, capture_output=True, text=True, encoding="utf-8", errors="replace", check=False)
    report = extract_json_object(proc.stdout)
    passed = proc.returncode == 0 and report is not None
    exit_code = normalize_exit_code(passed, proc.returncode)

    if report is None:
        print_untrusted_text(proc.stdout)
        if proc.stderr:
            print_untrusted_text(proc.stderr, stream=sys.stderr)
        report = {"Assembly": env.get("INPUT_PATH", ""), "InterceptableCount": 0, "Uncovered": []}

    uncovered = report.get("Uncovered") or []
    uncovered_total = sum(int(u.get("CallCount") or 0) for u in uncovered)
    interceptable = int(report.get("InterceptableCount") or 0)

    print(
        f"Faultline Inspect {'PASSED' if passed else 'FAILED'}: "
        f"{interceptable} interceptable call site(s), {uncovered_total} uncovered escape candidate(s)."
    )
    append_summary(env, render_inspect_summary(report))

    fail_on_error = parse_bool(env.get("INPUT_FAIL_ON_ERROR"), default=True)
    return {
        "mode": "inspect",
        "passed": "true" if passed else "false",
        "exit-code": str(exit_code),
        "sarif-file": "",
        "should-upload-sarif": "false",
        "should-fail": "true" if (fail_on_error and not passed) else "false",
        "total": "0",
        "warnings": "0",
        "notes": "0",
        "new-count": "0",
        "baselined-count": "0",
        "resolved-count": "0",
        "failing-seed": "",
        "replay-command": "",
        "trace-file": "",
        "interceptable-count": str(interceptable),
        "uncovered-count": str(uncovered_total),
    }


def run_action(env: dict[str, str]) -> int:
    sub_env = build_subprocess_env(env)
    mode = (sub_env.get("INPUT_MODE") or "audit").strip().lower()
    if mode not in ("audit", "fuzz", "inspect"):
        raise ValueError(f"Unsupported mode '{mode}'. Expected 'audit', 'fuzz', or 'inspect'.")

    tool_binary, temp_tool_dir = install_tool(sub_env)
    try:
        if mode == "audit":
            outputs = run_audit_mode(tool_binary, sub_env)
        elif mode == "fuzz":
            outputs = run_fuzz_mode(tool_binary, sub_env)
        else:
            outputs = run_inspect_mode(tool_binary, sub_env)

        write_github_outputs(env.get("GITHUB_OUTPUT"), outputs)
        return 0
    finally:
        if temp_tool_dir is not None:
            shutil.rmtree(temp_tool_dir, ignore_errors=True)


def main() -> int:
    try:
        return run_action(dict(os.environ))
    except Exception as exc:  # noqa: BLE001
        print(f"::error::{escape_annotation_data(f'Faultline action failed: {exc}')}", file=sys.stderr)
        try:
            write_github_outputs(
                os.environ.get("GITHUB_OUTPUT"),
                {
                    "passed": "false",
                    "exit-code": "1",
                    "should-upload-sarif": "false",
                    "should-fail": "true",
                },
            )
        except OSError:
            pass
        return 1


if __name__ == "__main__":
    sys.exit(main())
