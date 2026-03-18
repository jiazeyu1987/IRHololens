#!/usr/bin/env python3
import argparse
import json
import subprocess
import sys
from datetime import datetime
from pathlib import Path
from typing import Dict


def run_command(cmd, cwd: Path) -> Dict:
    proc = subprocess.run(
        cmd,
        cwd=str(cwd),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    return {
        "command": cmd,
        "exit_code": int(proc.returncode),
        "passed": proc.returncode == 0,
        "stdout": proc.stdout,
        "stderr": proc.stderr,
    }


def format_markdown(report: Dict) -> str:
    smoke_summary = report.get("smoke_test", {}).get("summary_json")
    lines = [
        "# Bridge Test Report",
        "",
        f"- generated_at: {report['generated_at_local']}",
        f"- overall_passed: {report['overall_passed']}",
        "",
        "## Config",
        f"- scene: `{report['config']['scene']}`",
        f"- host: `{report['config']['host']}`",
        f"- port: `{report['config']['port']}`",
        f"- duration_sec: `{report['config']['duration_sec']}`",
        f"- allow_no_client: `{report['config']['allow_no_client']}`",
        "",
        "## Stage Results",
        f"- scene_check_exit_code: `{report['scene_check']['exit_code']}`",
        f"- smoke_test_exit_code: `{report['smoke_test']['exit_code']}`",
    ]
    if smoke_summary and "counts" in smoke_summary:
        counts = smoke_summary["counts"]
        lines.extend(
            [
                "",
                "## Smoke Counters",
                f"- connections: `{counts.get('connections', 0)}`",
                f"- devicepose: `{counts.get('devicepose', 0)}`",
                f"- heartbeat: `{counts.get('heartbeat', 0)}`",
                f"- command: `{counts.get('command', 0)}`",
                f"- transform_sent: `{counts.get('transform_sent', 0)}`",
                f"- systemstate_sent: `{counts.get('systemstate_sent', 0)}`",
            ]
        )
    lines.extend(
        [
            "",
            "## Console Logs",
            "### scene_bridge_check.py",
            "```text",
            report["scene_check"]["stdout"].rstrip(),
            report["scene_check"]["stderr"].rstrip(),
            "```",
            "### mock_mrregister_server.py",
            "```text",
            report["smoke_test"]["stdout"].rstrip(),
            report["smoke_test"]["stderr"].rstrip(),
            "```",
        ]
    )
    return "\n".join(lines).strip() + "\n"


def main() -> int:
    parser = argparse.ArgumentParser(description="Run bridge auto tests and persist a test report.")
    parser.add_argument("--assets-root", default=".")
    parser.add_argument("--scene", default="Scenes\\TrackingSample.unity")
    parser.add_argument("--host", default="0.0.0.0")
    parser.add_argument("--port", type=int, default=18944)
    parser.add_argument("--duration-sec", type=float, default=10.0)
    parser.add_argument("--wait-client-timeout-sec", type=float, default=10.0)
    parser.add_argument("--allow-no-client", action="store_true")
    parser.add_argument("--report-dir", default="client\\bridge_tests\\reports")
    args = parser.parse_args()

    assets_root = Path(args.assets_root).resolve()
    tests_root = assets_root / "client" / "bridge_tests"
    scene_check_script = tests_root / "scene_bridge_check.py"
    smoke_script = tests_root / "mock_mrregister_server.py"
    if not scene_check_script.exists():
        print(f"[FAIL] missing file: {scene_check_script}")
        return 2
    if not smoke_script.exists():
        print(f"[FAIL] missing file: {smoke_script}")
        return 2

    report_dir = Path(args.report_dir)
    if not report_dir.is_absolute():
        report_dir = (assets_root / report_dir).resolve()
    report_dir.mkdir(parents=True, exist_ok=True)

    now = datetime.now().astimezone()
    stamp = now.strftime("%Y%m%d_%H%M%S")
    smoke_summary_path = report_dir / f"bridge_smoke_summary_{stamp}.json"
    report_json_path = report_dir / f"bridge_test_report_{stamp}.json"
    report_md_path = report_dir / f"bridge_test_report_{stamp}.md"

    scene_cmd = [
        sys.executable,
        str(scene_check_script),
        "--scene",
        args.scene,
        "--assets-root",
        ".",
    ]
    smoke_cmd = [
        sys.executable,
        str(smoke_script),
        "--host",
        str(args.host),
        "--port",
        str(args.port),
        "--duration",
        str(args.duration_sec),
        "--wait-client-timeout",
        str(args.wait_client_timeout_sec),
        "--summary-json",
        str(smoke_summary_path),
    ]
    if args.allow_no_client:
        smoke_cmd.append("--allow-no-client")

    print("== 1) Static scene wiring check ==")
    scene_result = run_command(scene_cmd, assets_root)
    if scene_result["stdout"]:
        print(scene_result["stdout"], end="" if scene_result["stdout"].endswith("\n") else "\n")
    if scene_result["stderr"]:
        print(scene_result["stderr"], file=sys.stderr, end="" if scene_result["stderr"].endswith("\n") else "\n")

    print("\n== 2) Bridge protocol smoke test ==")
    smoke_result = run_command(smoke_cmd, assets_root)
    if smoke_result["stdout"]:
        print(smoke_result["stdout"], end="" if smoke_result["stdout"].endswith("\n") else "\n")
    if smoke_result["stderr"]:
        print(smoke_result["stderr"], file=sys.stderr, end="" if smoke_result["stderr"].endswith("\n") else "\n")

    smoke_summary = None
    if smoke_summary_path.exists():
        try:
            smoke_summary = json.loads(smoke_summary_path.read_text(encoding="utf-8"))
        except json.JSONDecodeError:
            smoke_summary = {"error": "invalid summary json"}

    report = {
        "generated_at_local": now.isoformat(),
        "overall_passed": scene_result["passed"] and smoke_result["passed"],
        "config": {
            "scene": args.scene,
            "host": args.host,
            "port": args.port,
            "duration_sec": args.duration_sec,
            "wait_client_timeout_sec": args.wait_client_timeout_sec,
            "allow_no_client": bool(args.allow_no_client),
        },
        "scene_check": scene_result,
        "smoke_test": {
            **smoke_result,
            "summary_json_path": str(smoke_summary_path),
            "summary_json": smoke_summary,
        },
    }

    report_json_path.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    report_md_path.write_text(format_markdown(report), encoding="utf-8")

    print("")
    print(f"[INFO] report json: {report_json_path}")
    print(f"[INFO] report md:   {report_md_path}")
    if report["overall_passed"]:
        print("[PASS] bridge auto tests with report passed.")
        return 0

    print("[FAIL] bridge auto tests with report failed.")
    return 1


if __name__ == "__main__":
    sys.exit(main())
