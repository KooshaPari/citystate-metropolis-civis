#!/usr/bin/env python3
"""
Strict fail-closed gate for Citystate Metropolis `-modcheck` (`build-report.json`)
and `Player.log` outputs.

Usage:
  python3 scripts/verify-modcheck-log.py --build-report <path> --player-log <path> [--json]
  python3 scripts/verify-modcheck-log.py <build-report.json> <Player.log> [--json]
  python3 scripts/verify-modcheck-log.py --self-test [--json]
"""

import argparse
import json
import os
import re
import sys
import tempfile
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple


REQUIRED_LOG_MARKERS = (
    "CoreSelfCheck PASS",
    "TerritoryBuildGateShim: HEALTHY",
    "NativeToolbarAndParcelShim: HEALTHY",
    "Clean-room assets loaded: 17/17 meshes",
)

FORBIDDEN_LOG_MARKERS = (
    "DEGRADED",
    "NullReferenceException",
    "Exception",
    "LateUpdate error",
    "deltaTimeMs must be positive",
)

FALLBACKS_PATTERN = re.compile(r"fallbacks=([^\s.,;\]]*)")


def _is_empty_field(value: Any) -> bool:
    if value is None:
        return True
    if isinstance(value, str):
        return value.strip() == ""
    if isinstance(value, (list, tuple, dict, set)):
        return len(value) == 0
    return False


def validate_build_report(path: Path) -> List[str]:
    violations: List[str] = []
    if not path.is_file():
        return [f"build-report.json missing or not a file: {path}"]

    try:
        raw = path.read_text(encoding="utf-8")
    except Exception as exc:
        return [f"build-report.json unreadable ({path}): {exc}"]

    if not raw.strip():
        return [f"build-report.json is empty: {path}"]

    try:
        data = json.loads(raw)
    except Exception as exc:
        return [f"build-report.json invalid JSON ({path}): {exc}"]

    if not isinstance(data, dict):
        return [f"build-report.json root must be a JSON object, got {type(data).__name__}"]

    if data.get("ok") is not True:
        violations.append(f"build-report.json root ok != true (got {data.get('ok')!r})")

    if "warnings" in data and not _is_empty_field(data["warnings"]):
        violations.append(f"build-report.json has non-empty warnings: {data['warnings']!r}")

    if "error" in data and not _is_empty_field(data["error"]):
        violations.append(f"build-report.json has non-empty error: {data['error']!r}")

    if "errors" in data and not _is_empty_field(data["errors"]):
        violations.append(f"build-report.json has non-empty errors: {data['errors']!r}")

    if "items" in data and data["items"] is not None:
        items = data["items"]
        if not isinstance(items, list):
            violations.append(f"build-report.json items must be a list, got {type(items).__name__}")
        else:
            for idx, item in enumerate(items):
                if not isinstance(item, dict):
                    violations.append(f"build-report.json items[{idx}] is not an object: {item!r}")
                    continue
                if item.get("ok") is not True:
                    label = item.get("category") or item.get("name") or f"index {idx}"
                    violations.append(
                        f"build-report.json item[{idx}] ({label}) ok != true (got {item.get('ok')!r})"
                    )
                if "warnings" in item and not _is_empty_field(item["warnings"]):
                    violations.append(
                        f"build-report.json item[{idx}] has non-empty warnings: {item['warnings']!r}"
                    )
                if "error" in item and not _is_empty_field(item["error"]):
                    violations.append(
                        f"build-report.json item[{idx}] has non-empty error: {item['error']!r}"
                    )

    return violations


def validate_player_log(path: Path) -> List[str]:
    violations: List[str] = []
    if not path.is_file():
        return [f"Player.log missing or not a file: {path}"]

    try:
        content = path.read_text(encoding="utf-8", errors="replace")
    except Exception as exc:
        return [f"Player.log unreadable ({path}): {exc}"]

    if not content.strip():
        return [f"Player.log is empty: {path}"]

    for forbidden in FORBIDDEN_LOG_MARKERS:
        if forbidden in content:
            violations.append(f"Player.log contains forbidden marker {forbidden!r}")

    fallback_matches = list(FALLBACKS_PATTERN.finditer(content))
    for match in fallback_matches:
        val = match.group(1)
        if val != "0":
            violations.append(f"Player.log has non-zero fallbacks={val!r} (expected '0')")

    for required in REQUIRED_LOG_MARKERS:
        if required not in content:
            violations.append(f"Player.log missing required marker {required!r}")

    return violations


def verify_modcheck_and_log(build_report_path: Path, player_log_path: Path) -> Dict[str, Any]:
    br_violations = validate_build_report(build_report_path)
    log_violations = validate_player_log(player_log_path)
    all_violations = br_violations + log_violations
    return {
        "passed": len(all_violations) == 0,
        "build_report": str(build_report_path),
        "player_log": str(player_log_path),
        "violation_count": len(all_violations),
        "violations": all_violations,
    }


def _build_self_test_fixtures() -> List[Tuple[str, bool, Dict[str, Any], str]]:
    clean_report: Dict[str, Any] = {
        "ok": True,
        "warnings": [],
        "error": None,
        "items": [
            {"category": "code", "ok": True, "details": "Loaded"},
            {"category": "assets", "ok": True, "details": "Verified"},
        ],
    }

    clean_log = "\n".join(
        [
            "Initialize engine version: 2022.3.42f1",
            "[CivisMetropolis] TerritoryBuildGateShim: HEALTHY (8/8 targets active)",
            "[CivisMetropolis] NativeToolbarAndParcelShim: HEALTHY (5/5 patches)",
            "[CivisMetropolis] Clean-room assets loaded: 17/17 meshes, 51/51 textures, 17 per-asset materials, fallbacks=0.",
            "[CivisMetropolis] CoreSelfCheck PASS (32 units, 0 errors)",
        ]
    )

    degraded_log = clean_log.replace(
        "TerritoryBuildGateShim: HEALTHY (8/8 targets active)",
        "TerritoryBuildGateShim: DEGRADED (7/8 active; failed: FenceTool.BuildSegment)",
    )

    lateupdate_log = (
        clean_log
        + "\n[CivisMetropolis] CivisHotkeyController.LateUpdate error: Object reference not set to an instance of an object"
    )

    fallbacks_log = clean_log.replace("fallbacks=0.", "fallbacks=2.")

    warning_report: Dict[str, Any] = {
        "ok": True,
        "warnings": ["CS0168: Variable declared but never used"],
        "error": None,
        "items": [{"category": "code", "ok": True, "details": "Loaded"}],
    }

    missing_selfcheck_log = "\n".join(
        line for line in clean_log.splitlines() if "CoreSelfCheck PASS" not in line
    )

    return [
        ("degraded_shim", False, clean_report, degraded_log),
        ("lateupdate_error", False, clean_report, lateupdate_log),
        ("nonzero_fallbacks", False, clean_report, fallbacks_log),
        ("warning_in_build_report", False, warning_report, clean_log),
        ("missing_core_self_check", False, clean_report, missing_selfcheck_log),
        ("clean_pass", True, clean_report, clean_log),
    ]


def run_self_test() -> Dict[str, Any]:
    fixtures = _build_self_test_fixtures()
    results: List[Dict[str, Any]] = []
    mismatches = 0

    with tempfile.TemporaryDirectory(prefix="csm-modcheck-selftest-") as tmpdir:
        tmp_path = Path(tmpdir)
        for name, expected_pass, report_obj, log_text in fixtures:
            case_dir = tmp_path / name
            case_dir.mkdir(parents=True, exist_ok=True)
            report_path = case_dir / "build-report.json"
            log_path = case_dir / "Player.log"
            report_path.write_text(json.dumps(report_obj, indent=2), encoding="utf-8")
            log_path.write_text(log_text, encoding="utf-8")

            outcome = verify_modcheck_and_log(report_path, log_path)
            actual_pass = outcome["passed"]
            matched = actual_pass == expected_pass
            if not matched:
                mismatches += 1
            results.append(
                {
                    "fixture": name,
                    "expected_pass": expected_pass,
                    "actual_pass": actual_pass,
                    "matched": matched,
                    "violations": outcome["violations"],
                }
            )

    expected_fail_count = sum(1 for _, exp, _, _ in fixtures if not exp)
    expected_pass_count = sum(1 for _, exp, _, _ in fixtures if exp)
    return {
        "passed": mismatches == 0 and len(fixtures) == 6,
        "total_fixtures": len(fixtures),
        "expected_fail": expected_fail_count,
        "expected_pass": expected_pass_count,
        "mismatches": mismatches,
        "results": results,
    }


def main(argv: Optional[List[str]] = None) -> int:
    parser = argparse.ArgumentParser(
        description="Fail-closed -modcheck build-report.json + Player.log gate"
    )
    parser.add_argument("positional", nargs="*", help="Optional positional: <build-report.json> <Player.log>")
    parser.add_argument("--build-report", type=Path, help="Path to build-report.json")
    parser.add_argument("--player-log", type=Path, help="Path to Player.log")
    parser.add_argument("--self-test", action="store_true", help="Run 6 defect-injection fixtures (5 fail + 1 pass)")
    parser.add_argument("--json", action="store_true", help="Emit JSON output")
    args = parser.parse_args(argv)

    if args.self_test:
        summary = run_self_test()
        if args.json:
            print(json.dumps(summary, indent=2))
        else:
            print(
                f"verify-modcheck-log self-test: {summary['total_fixtures']} fixtures "
                f"(expected {summary['expected_fail']} fail + {summary['expected_pass']} pass), "
                f"mismatches={summary['mismatches']}"
            )
            for item in summary["results"]:
                status = "OK" if item["matched"] else "MISMATCH"
                verdict = "PASS" if item["actual_pass"] else "FAIL"
                exp = "PASS" if item["expected_pass"] else "FAIL"
                print(f"  [{status}] {item['fixture']}: actual={verdict} expected={exp}")
                if item["violations"]:
                    print(f"         reasons: {'; '.join(item['violations'])}")
        return 0 if summary["passed"] else 1

    build_report = args.build_report
    player_log = args.player_log
    if args.positional:
        if len(args.positional) != 2 or build_report is not None or player_log is not None:
            parser.error("Provide either --build-report and --player-log OR exactly 2 positional arguments.")
        build_report = Path(args.positional[0])
        player_log = Path(args.positional[1])

    if build_report is None or player_log is None:
        parser.error("Both --build-report and --player-log are required unless --self-test is specified.")

    result = verify_modcheck_and_log(build_report, player_log)
    if args.json:
        print(json.dumps(result, indent=2))
    else:
        if result["passed"]:
            print(f"[PASS] verify-modcheck-log: {build_report} + {player_log}")
        else:
            print(f"[FAIL] verify-modcheck-log: {result['violation_count']} violation(s):")
            for v in result["violations"]:
                print(f"  - {v}")
    return 0 if result["passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
