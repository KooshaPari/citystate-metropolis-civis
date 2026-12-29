#!/usr/bin/env python3
"""
Unified Local/CI Quality & Eval Gate for Civis Metropolis.

Runs:
  1. Static invariant checks across src/ (fail-closed, comment-aware)
  2. Built-in defect-injection self-tests for static checks & test output parser
  3. All 10 .NET test suites with -p:WsiiCoreProject=... (or -p:WsiiCoreDll=...)
  4. scripts/verify-modcheck-log.py --self-test (6 fixtures: 5 fail + 1 pass)

Outputs a clean Markdown scorecard + machine-readable JSON scorecard.
"""

import argparse
import json
import os
import re
import subprocess
import sys
import tempfile
import time
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple


TEST_SUITES: List[Tuple[str, str]] = [
    ("Tests", "tests/Civis.Metropolis.Tests/Civis.Metropolis.Tests.csproj"),
    ("EconomyTests", "tests/Civis.Metropolis.EconomyTests/Civis.Metropolis.EconomyTests.csproj"),
    ("WarfareTests", "tests/Civis.Metropolis.WarfareTests/Civis.Metropolis.WarfareTests.csproj"),
    ("UrbanDesignTests", "tests/Civis.Metropolis.UrbanDesignTests/Civis.Metropolis.UrbanDesignTests.csproj"),
    ("BorderIadsTests", "tests/Civis.Metropolis.BorderIadsTests/Civis.Metropolis.BorderIadsTests.csproj"),
    ("PatrolsTests", "tests/Civis.Metropolis.PatrolsTests/Civis.Metropolis.PatrolsTests.csproj"),
    ("ArsenalTests", "tests/Civis.Metropolis.ArsenalTests/Civis.Metropolis.ArsenalTests.csproj"),
    ("SoakHarness", "tests/Civis.Metropolis.SoakHarness/Civis.Metropolis.SoakHarness.csproj"),
    ("ThemePackTests", "tests/Civis.Metropolis.ThemePackTests/Civis.Metropolis.ThemePackTests.csproj"),
    ("ControlAndStrainTests", "tests/Civis.Metropolis.ControlAndStrainTests/Civis.Metropolis.ControlAndStrainTests.csproj"),
]

REQUIRED_BRIDGE_FILES = (
    "src/Civis.Metropolis.Mod/AiSettlementBuilder.cs",
    "src/Civis.Metropolis.Mod/TandemFacilityBridge.cs",
    "src/Civis.Metropolis.Mod/CitystateUrbanPlanBridge.cs",
)

EXTRA_BRIDGE_FILES = (
    "src/Civis.Metropolis.Mod/TandemWarfareBridge.cs",
    "src/Civis.Metropolis.Mod/TandemFullWarfareBridge.cs",
    "src/Civis.Metropolis.Mod/TandemEconomyTrafficBridge.cs",
)

SAFE_VPIG_SYMBOLS = (
    "VPIGPropManager",
    "VPIGBuildingManager",
    "VPIGGroundManager",
    "DetachedVpigLotSpawner",
    "VPIGCatalog",
)

SAFE_HARMONY_IDS = (
    '"sgiii.civis.metropolis"',
)

SUMMARY_PATTERNS = (
    re.compile(r"(?:SOAK\s+)?SUMMARY:\s*passed=(\d+),\s*failed=(\d+)(?:,\s*total=(\d+))?"),
    re.compile(r"(?:\[\w+\]\s*|\w+\s+)?[Ss]ummary:\s*(\d+)\s+passed,\s*(\d+)\s+failed\.?"),
)


def strip_csharp_comments(source: str) -> str:
    """Strip // and /* */ C# comments while preserving string literals and newlines."""
    out: List[str] = []
    n = len(source)
    i = 0
    while i < n:
        ch = source[i]
        nxt = source[i + 1] if i + 1 < n else ""

        # Verbatim string @"..."
        if ch == "@" and nxt == '"':
            out.append('@"')
            i += 2
            while i < n:
                c = source[i]
                out.append(c)
                if c == '"':
                    if i + 1 < n and source[i + 1] == '"':
                        out.append('"')
                        i += 2
                        continue
                    i += 1
                    break
                i += 1
            continue

        # Regular string "..."
        if ch == '"':
            out.append(ch)
            i += 1
            while i < n:
                c = source[i]
                out.append(c)
                if c == "\\" and i + 1 < n:
                    out.append(source[i + 1])
                    i += 2
                    continue
                if c == '"':
                    i += 1
                    break
                i += 1
            continue

        # Char literal '...'
        if ch == "'":
            out.append(ch)
            i += 1
            while i < n:
                c = source[i]
                out.append(c)
                if c == "\\" and i + 1 < n:
                    out.append(source[i + 1])
                    i += 2
                    continue
                if c == "'":
                    i += 1
                    break
                i += 1
            continue

        # Line comment //
        if ch == "/" and nxt == "/":
            i += 2
            while i < n and source[i] != "\n":
                i += 1
            continue

        # Block comment /* ... */
        if ch == "/" and nxt == "*":
            i += 2
            while i < n:
                if source[i] == "*" and i + 1 < n and source[i + 1] == "/":
                    i += 2
                    break
                if source[i] == "\n":
                    out.append("\n")
                i += 1
            continue

        out.append(ch)
        i += 1

    return "".join(out)


def strip_xml_comments(source: str) -> str:
    def _repl(match: re.Match) -> str:
        return "\n" * match.group(0).count("\n")

    return re.sub(r"<!--.*?-->", _repl, source, flags=re.DOTALL)


def _line_matches(text: str, pattern: re.Pattern) -> List[Tuple[int, str]]:
    hits: List[Tuple[int, str]] = []
    for idx, line in enumerate(text.splitlines(), start=1):
        if pattern.search(line):
            hits.append((idx, line.strip()))
    return hits


def check_core_adapter_zero_unity(repo_root: Path) -> Dict[str, Any]:
    adapter_dir = repo_root / "src" / "Civis.Metropolis.CoreAdapter"
    if not adapter_dir.is_dir():
        return {
            "id": "coreadapter_zero_unity",
            "name": "Zero using UnityEngine / Assembly-CSharp in CoreAdapter",
            "passed": False,
            "files_scanned": 0,
            "violations": [f"Missing directory: {adapter_dir}"],
        }

    cs_files = sorted(adapter_dir.rglob("*.cs"))
    proj_files = sorted(list(adapter_dir.rglob("*.csproj")) + list(adapter_dir.rglob("*.props")))
    if not cs_files:
        return {
            "id": "coreadapter_zero_unity",
            "name": "Zero using UnityEngine / Assembly-CSharp in CoreAdapter",
            "passed": False,
            "files_scanned": 0,
            "violations": [f"No .cs files found under {adapter_dir}"],
        }

    cs_pattern = re.compile(r"\busing\s+UnityEngine\b|\bUnityEngine\.|Assembly-CSharp")
    xml_pattern = re.compile(r"UnityEngine|Assembly-CSharp")
    violations: List[str] = []

    for path in cs_files:
        rel = path.relative_to(repo_root)
        stripped = strip_csharp_comments(path.read_text(encoding="utf-8"))
        for line_no, snippet in _line_matches(stripped, cs_pattern):
            violations.append(f"{rel}:{line_no}: {snippet}")

    for path in proj_files:
        rel = path.relative_to(repo_root)
        stripped = strip_xml_comments(path.read_text(encoding="utf-8"))
        for line_no, snippet in _line_matches(stripped, xml_pattern):
            violations.append(f"{rel}:{line_no}: {snippet}")

    return {
        "id": "coreadapter_zero_unity",
        "name": "Zero using UnityEngine / Assembly-CSharp in CoreAdapter",
        "passed": len(violations) == 0,
        "files_scanned": len(cs_files) + len(proj_files),
        "violations": violations,
    }


def check_bridges_zero_tryaddprop(repo_root: Path) -> Dict[str, Any]:
    violations: List[str] = []
    scanned = 0
    pattern = re.compile(r"\bSGModEdit\s*\.\s*TryAddProp\b")

    for rel_str in REQUIRED_BRIDGE_FILES:
        path = repo_root / rel_str
        if not path.is_file():
            violations.append(f"Required bridge file missing: {rel_str}")
            continue
        scanned += 1
        stripped = strip_csharp_comments(path.read_text(encoding="utf-8"))
        for line_no, snippet in _line_matches(stripped, pattern):
            violations.append(f"{rel_str}:{line_no}: {snippet}")

    for rel_str in EXTRA_BRIDGE_FILES:
        path = repo_root / rel_str
        if not path.is_file():
            continue
        scanned += 1
        stripped = strip_csharp_comments(path.read_text(encoding="utf-8"))
        for line_no, snippet in _line_matches(stripped, pattern):
            violations.append(f"{rel_str}:{line_no}: {snippet}")

    return {
        "id": "bridges_zero_tryaddprop",
        "name": "Zero SGModEdit.TryAddProp in AI/military bridges",
        "passed": len(violations) == 0,
        "files_scanned": scanned,
        "violations": violations,
    }


def _strip_safe_vpig_symbols(text: str) -> str:
    cleaned = text
    for sym in SAFE_VPIG_SYMBOLS:
        cleaned = re.sub(rf"\b{re.escape(sym)}\b", "__SAFE_GPU_INSTANCER__", cleaned)
    for hid in SAFE_HARMONY_IDS:
        cleaned = cleaned.replace(hid, '"__SAFE_HARMONY_ID__"' )
    return cleaned


def check_zero_raw_vpig_on_meshrenderer(repo_root: Path) -> Dict[str, Any]:
    src_dir = repo_root / "src"
    if not src_dir.is_dir():
        return {
            "id": "zero_raw_vpig_on_meshrenderer",
            "name": "Zero raw SGIII/VPIG/VertexPull on MeshRenderer",
            "passed": False,
            "files_scanned": 0,
            "violations": [f"Missing src directory: {src_dir}"],
        }

    cs_files = sorted(src_dir.rglob("*.cs"))
    raw_shader_pattern = re.compile(r"SGIII|VertexPull", re.IGNORECASE)
    shader_find_pattern = re.compile(r"Shader\s*\.\s*Find\s*\([^)]*(?:SGIII|VPIG|VertexPull)", re.IGNORECASE)
    meshrenderer_vpig_line = re.compile(r"MeshRenderer.*(?:SGIII|VPIG|VertexPull)|(?:SGIII|VPIG|VertexPull).*MeshRenderer", re.IGNORECASE)
    mat_assign_vpig = re.compile(r"\.(?:sharedMaterial|material|sharedMaterials|materials)\b[^;]*(?:SGIII|VPIG|VertexPull)", re.IGNORECASE)

    violations: List[str] = []
    for path in cs_files:
        rel = path.relative_to(repo_root)
        stripped = strip_csharp_comments(path.read_text(encoding="utf-8"))
        sanitized = _strip_safe_vpig_symbols(stripped)

        for line_no, snippet in _line_matches(sanitized, raw_shader_pattern):
            violations.append(f"{rel}:{line_no}: forbidden SGIII/VertexPull reference: {snippet}")

        for line_no, snippet in _line_matches(sanitized, shader_find_pattern):
            violations.append(f"{rel}:{line_no}: forbidden Shader.Find for VPIG/SGIII/VertexPull: {snippet}")

        for line_no, snippet in _line_matches(sanitized, meshrenderer_vpig_line):
            violations.append(f"{rel}:{line_no}: raw VPIG/SGIII/VertexPull on MeshRenderer: {snippet}")

        if "MeshRenderer" in sanitized:
            for line_no, snippet in _line_matches(sanitized, mat_assign_vpig):
                violations.append(f"{rel}:{line_no}: material assignment with raw VPIG/SGIII/VertexPull near MeshRenderer: {snippet}")

    return {
        "id": "zero_raw_vpig_on_meshrenderer",
        "name": "Zero raw SGIII/VPIG/VertexPull on MeshRenderer",
        "passed": len(violations) == 0,
        "files_scanned": len(cs_files),
        "violations": violations,
    }


def _has_positive_step_guard(lines: List[str], step_line_idx: int) -> bool:
    """
    Verify that a LivingPatrolEngine.Step(...) call at `step_line_idx` (0-based)
    is guarded by an explicit `> 0` check or `<= 0` early-exit in the enclosing block,
    and NOT an off-by-zero `>= 0`.
    """
    line = lines[step_line_idx]
    # Inline ternary or inline if on same line: `if (dt > 0) engine.Step(dt);`
    if re.search(r">\s*0\b", line) and not re.search(r">=\s*0\b", line):
        return True

    # Walk backwards within current enclosing block / method (stop at method boundary)
    window_start = max(0, step_line_idx - 25)
    preceding = lines[window_start : step_line_idx + 1]

    # Case A: immediately enclosing `if (... > 0)` (not `>= 0`)
    for k in range(len(preceding) - 1, -1, -1):
        candidate = preceding[k]
        # Stop if we hit another method signature above
        if k < len(preceding) - 1 and re.search(
            r"\b(?:public|private|protected|internal)\s+(?:static\s+)?(?:override\s+)?[\w<>\[\]]+\s+\w+\s*\(",
            candidate,
        ):
            break
        if re.search(r"\bif\s*\([^)]*>\s*0\b", candidate) and not re.search(r">=\s*0\b", candidate):
            # Ensure this `if` hasn't already closed before step_line_idx unless it's a single-line block
            between = "\n".join(preceding[k:]).strip()
            opens = between.count("{")
            closes = between.count("}")
            if opens > closes or (opens == 0 and closes == 0 and len(preceding) - 1 - k <= 2):
                return True

        # Case B: `if (... <= 0) { return ...; }` or `throw` or `continue` before step
        if re.search(r"\bif\s*\([^)]*<=\s*0\b", candidate):
            guard_block = "\n".join(preceding[k : min(len(preceding), k + 5)])
            if re.search(r"\b(?:return|throw|continue)\b", guard_block):
                return True

    return False


def check_guarded_patrol_steps(repo_root: Path) -> Dict[str, Any]:
    src_dir = repo_root / "src"
    if not src_dir.is_dir():
        return {
            "id": "guarded_patrol_steps",
            "name": "Zero unguarded LivingPatrolEngine.Step() calls",
            "passed": False,
            "files_scanned": 0,
            "violations": [f"Missing src directory: {src_dir}"],
        }

    cs_files = sorted(src_dir.rglob("*.cs"))
    all_patrol_idents = set()
    stripped_by_file: Dict[Path, str] = {}

    type_decl_pattern = re.compile(r"\bLivingPatrolEngine\??\s+([A-Za-z_]\w*)\b")
    for path in cs_files:
        stripped = strip_csharp_comments(path.read_text(encoding="utf-8"))
        stripped_by_file[path] = stripped
        for ident in type_decl_pattern.findall(stripped):
            if ident not in ("in", "out", "ref", "readonly"):
                all_patrol_idents.add(ident)

    violations: List[str] = []
    step_Call_targets = sorted(all_patrol_idents)

    for path, stripped in stripped_by_file.items():
        rel = path.relative_to(repo_root)
        lines = stripped.splitlines()
        file_local_idents = set(type_decl_pattern.findall(stripped))
        idents_to_check = file_local_idents if file_local_idents else (
            all_patrol_idents if "LivingPatrolEngine" in stripped else set()
        )

        for idx, line in enumerate(lines):
            # Direct `new LivingPatrolEngine(...).Step(`
            if re.search(r"new\s+LivingPatrolEngine\s*\([^)]*\)\s*\.\s*Step\s*\(", line):
                if not _has_positive_step_guard(lines, idx):
                    violations.append(f"{rel}:{idx + 1}: unguarded LivingPatrolEngine.Step(): {line.strip()}")
                continue

            for ident in idents_to_check:
                if re.search(rf"\b{re.escape(ident)}\s*\.\s*Step\s*\(", line):
                    if not _has_positive_step_guard(lines, idx):
                        violations.append(
                            f"{rel}:{idx + 1}: unguarded {ident}.Step() without > 0 / PatrolFrameGuard: {line.strip()}"
                        )

    return {
        "id": "guarded_patrol_steps",
        "name": "Zero unguarded LivingPatrolEngine.Step() calls",
        "passed": len(violations) == 0,
        "files_scanned": len(cs_files),
        "violations": violations,
    }


def parse_test_output(suite_name: str, exit_code: int, output: str) -> Dict[str, Any]:
    if exit_code != 0:
        return {
            "suite": suite_name,
            "passed": False,
            "passed_count": 0,
            "failed_count": None,
            "reason": f"Non-zero exit code {exit_code}",
        }

    if not output.strip():
        return {
            "suite": suite_name,
            "passed": False,
            "passed_count": 0,
            "failed_count": None,
            "reason": "Silent exit 0 with empty output (fail-closed)",
        }

    match = None
    matched_line = ""
    for line in reversed(output.splitlines()):
        for pat in SUMMARY_PATTERNS:
            m = pat.search(line)
            if m:
                match = m
                matched_line = line.strip()
                break
        if match:
            break

    if match is None:
        return {
            "suite": suite_name,
            "passed": False,
            "passed_count": 0,
            "failed_count": None,
            "reason": "Exit 0 without a verified passed/failed summary line (fail-closed)",
        }

    passed_count = int(match.group(1))
    failed_count = int(match.group(2))
    total_count = int(match.group(3)) if len(match.groups()) >= 3 and match.group(3) is not None else (passed_count + failed_count)

    if passed_count <= 0:
        return {
            "suite": suite_name,
            "passed": False,
            "passed_count": passed_count,
            "failed_count": failed_count,
            "summary_line": matched_line,
            "reason": f"Expected passed > 0, got {passed_count}",
        }

    if failed_count != 0:
        return {
            "suite": suite_name,
            "passed": False,
            "passed_count": passed_count,
            "failed_count": failed_count,
            "summary_line": matched_line,
            "reason": f"Suite reported failed={failed_count}",
        }

    if total_count != passed_count + failed_count:
        return {
            "suite": suite_name,
            "passed": False,
            "passed_count": passed_count,
            "failed_count": failed_count,
            "summary_line": matched_line,
            "reason": f"Summary total mismatch: total={total_count} != passed+failed={passed_count + failed_count}",
        }

    return {
        "suite": suite_name,
        "passed": True,
        "passed_count": passed_count,
        "failed_count": failed_count,
        "total_count": total_count,
        "summary_line": matched_line,
    }


def run_gate_defect_injection_self_tests() -> Dict[str, Any]:
    """Prove every static check and the test parser fail closed on injected defects."""
    cases: List[Dict[str, Any]] = []

    with tempfile.TemporaryDirectory(prefix="csm-q2-static-selftest-") as tmpdir:
        tmp = Path(tmpdir)

        # 1. CoreAdapter UnityEngine injection -> MUST FAIL
        ca_dir = tmp / "ca_bad" / "src" / "Civis.Metropolis.CoreAdapter"
        ca_dir.mkdir(parents=True)
        (ca_dir / "Bad.cs").write_text("using UnityEngine;\nclass Bad {}", encoding="utf-8")
        res = check_core_adapter_zero_unity(tmp / "ca_bad")
        cases.append({
            "case": "inject_unityengine_in_coreadapter",
            "expected_pass": False,
            "actual_pass": res["passed"],
            "matched": res["passed"] is False,
        })

        # 2. TryAddProp injection in AiSettlementBuilder -> MUST FAIL; comment-only -> MUST PASS
        br_bad = tmp / "br_bad"
        for rel in REQUIRED_BRIDGE_FILES:
            p = br_bad / rel
            p.parent.mkdir(parents=True, exist_ok=True)
            p.write_text("// NEVER SGModEdit.TryAddProp\nclass Clean {}", encoding="utf-8")
        res_comment = check_bridges_zero_tryaddprop(br_bad)
        cases.append({
            "case": "tryaddprop_comment_only_passes",
            "expected_pass": True,
            "actual_pass": res_comment["passed"],
            "matched": res_comment["passed"] is True,
        })
        (br_bad / REQUIRED_BRIDGE_FILES[0]).write_text("SGModEdit.TryAddProp(x);", encoding="utf-8")
        res_bad_bridge = check_bridges_zero_tryaddprop(br_bad)
        cases.append({
            "case": "inject_tryaddprop_in_bridge",
            "expected_pass": False,
            "actual_pass": res_bad_bridge["passed"],
            "matched": res_bad_bridge["passed"] is False,
        })

        # 3. Raw SGIII/VPIG/VertexPull on MeshRenderer -> MUST FAIL
        vpig_bad = tmp / "vpig_bad" / "src" / "Civis.Metropolis.Mod"
        vpig_bad.mkdir(parents=True)
        (vpig_bad / "BadMesh.cs").write_text(
            'var mr = go.AddComponent<MeshRenderer>();\nmr.sharedMaterial = Shader.Find("Shader Graphs/VPIG_VertexPull");',
            encoding="utf-8",
        )
        res_vpig = check_zero_raw_vpig_on_meshrenderer(tmp / "vpig_bad")
        cases.append({
            "case": "inject_raw_vpig_on_meshrenderer",
            "expected_pass": False,
            "actual_pass": res_vpig["passed"],
            "matched": res_vpig["passed"] is False,
        })

        # 4. Unguarded LivingPatrolEngine.Step( -> MUST FAIL
        patrol_bad = tmp / "patrol_bad" / "src" / "Civis.Metropolis.Mod"
        patrol_bad.mkdir(parents=True)
        (patrol_bad / "BadPatrol.cs").write_text(
            "class X { private readonly LivingPatrolEngine _p = new LivingPatrolEngine(); void Tick(int dt) { _p.Step(dt); } }",
            encoding="utf-8",
        )
        res_patrol = check_guarded_patrol_steps(tmp / "patrol_bad")
        cases.append({
            "case": "inject_unguarded_patrol_step",
            "expected_pass": False,
            "actual_pass": res_patrol["passed"],
            "matched": res_patrol["passed"] is False,
        })

    # 5. Silent exit 0 test parser -> MUST FAIL
    silent_parse = parse_test_output("SilentSuite", 0, "")
    cases.append({
        "case": "silent_exit0_test_output_fails_closed",
        "expected_pass": False,
        "actual_pass": silent_parse["passed"],
        "matched": silent_parse["passed"] is False,
    })

    mismatches = sum(1 for c in cases if not c["matched"])
    return {
        "passed": mismatches == 0,
        "total_cases": len(cases),
        "mismatches": mismatches,
        "cases": cases,
    }


def resolve_wsii_msbuild_prop(repo_root: Path, wsii_core_arg: Optional[str]) -> Tuple[str, str]:
    if wsii_core_arg:
        p = Path(wsii_core_arg).expanduser().resolve()
        if not p.exists():
            raise FileNotFoundError(f"--wsii-core path does not exist: {p}")
        if p.suffix.lower() == ".dll":
            return ("WsiiCoreDll", str(p))
        return ("WsiiCoreProject", str(p))

    env_proj = os.environ.get("WSII_CORE_PROJECT")
    if env_proj:
        p = Path(env_proj).expanduser().resolve()
        if not p.exists():
            raise FileNotFoundError(f"WSII_CORE_PROJECT path does not exist: {p}")
        return ("WsiiCoreProject", str(p))

    candidates = [
        repo_root.parent / "wsii-netstandard21-wt" / "src" / "Wsii.Civis.Core" / "Wsii.Civis.Core.csproj",
        repo_root.parent / "wsii-mac" / "src" / "Wsii.Civis.Core" / "Wsii.Civis.Core.csproj",
    ]
    for cand in candidates:
        if cand.is_file():
            return ("WsiiCoreProject", str(cand.resolve()))

    raise FileNotFoundError(
        "Wsii.Civis.Core reference not provided and no default sibling checkout found. "
        "Pass --wsii-core <path-to-Wsii.Civis.Core.csproj>."
    )


def run_dotnet_suite(
    repo_root: Path,
    suite_name: str,
    rel_csproj: str,
    configuration: str,
    wsii_prop_name: str,
    wsii_prop_val: str,
) -> Dict[str, Any]:
    csproj_path = repo_root / rel_csproj
    if not csproj_path.is_file():
        return {
            "suite": suite_name,
            "csproj": rel_csproj,
            "passed": False,
            "passed_count": 0,
            "failed_count": None,
            "duration_sec": 0.0,
            "reason": f"Test project file missing: {csproj_path}",
        }

    env = os.environ.copy()
    env.setdefault("DOTNET_ROLL_FORWARD", "Major")

    cmd = [
        "dotnet",
        "run",
        "--project",
        str(csproj_path),
        "-c",
        configuration,
        f"-p:{wsii_prop_name}={wsii_prop_val}",
    ]
    t0 = time.monotonic()
    proc = subprocess.run(
        cmd,
        cwd=str(repo_root),
        env=env,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
    )
    elapsed = round(time.monotonic() - t0, 2)
    parsed = parse_test_output(suite_name, proc.returncode, proc.stdout or "")
    parsed["csproj"] = rel_csproj
    parsed["exit_code"] = proc.returncode
    parsed["duration_sec"] = elapsed
    if not parsed["passed"]:
        tail = "\n".join((proc.stdout or "").splitlines()[-20:])
        parsed["output_tail"] = tail
    return parsed


def run_verify_modcheck_selftest(repo_root: Path) -> Dict[str, Any]:
    script_path = repo_root / "scripts" / "verify-modcheck-log.py"
    if not script_path.is_file():
        return {
            "passed": False,
            "reason": f"Missing script: {script_path}",
        }

    proc = subprocess.run(
        [sys.executable, str(script_path), "--self-test", "--json"],
        cwd=str(repo_root),
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
    )
    if proc.returncode != 0:
        return {
            "passed": False,
            "exit_code": proc.returncode,
            "stderr": proc.stderr.strip(),
            "stdout": proc.stdout.strip(),
        }
    try:
        data = json.loads(proc.stdout)
    except Exception as exc:
        return {
            "passed": False,
            "reason": f"Invalid JSON from verify-modcheck-log.py --self-test: {exc}",
        }
    ok = (
        data.get("passed") is True
        and data.get("total_fixtures") == 6
        and data.get("expected_fail") == 5
        and data.get("expected_pass") == 1
        and data.get("mismatches") == 0
    )
    data["passed"] = ok
    return data


def format_markdown_scorecard(report: Dict[str, Any]) -> str:
    lines: List[str] = []
    overall = "PASS" if report["passed"] else "FAIL"
    lines.append(f"# Civis Metropolis CI Quality Gate Scorecard — **{overall}**")
    lines.append("")
    lines.append(f"- Configuration: `{report['configuration']}`")
    lines.append(f"- WsiiCore: `{report['wsii_core']['property']}={report['wsii_core']['value']}`")
    lines.append(f"- Total Tests Passed: `{report['tests_summary']['total_passed']}` / Failed: `{report['tests_summary']['total_failed']}` across `{report['tests_summary']['suites_passed']}/{report['tests_summary']['suites_total']}` suites")
    lines.append("")

    lines.append("## 1. Static Invariants (`src/`)")
    lines.append("| Check | Status | Scanned | Details |")
    lines.append("|---|---|---:|---|")
    for chk in report["static_invariants"]:
        st = "PASS" if chk["passed"] else "FAIL"
        detail = "0 violations" if chk["passed"] else f"{len(chk['violations'])} violation(s): {chk['violations'][0]}"
        lines.append(f"| {chk['name']} | {st} | {chk['files_scanned']} | {detail} |")
    lines.append("")

    lines.append("## 2. Defect-Injection Self-Tests (Gate + Log Verifier)")
    lines.append("| Gate Self-Test | Status | Summary |")
    lines.append("|---|---|---|")
    gsi = report["gate_self_test"]
    lines.append(f"| Static & Parser Defect Injection | {'PASS' if gsi['passed'] else 'FAIL'} | {gsi['total_cases']} cases, mismatches={gsi['mismatches']} |")
    ml = report["modcheck_log_self_test"]
    lines.append(
        f"| verify-modcheck-log.py --self-test | {'PASS' if ml.get('passed') else 'FAIL'} | "
        f"{ml.get('total_fixtures', 0)} fixtures ({ml.get('expected_fail', 0)} fail + {ml.get('expected_pass', 0)} pass), mismatches={ml.get('mismatches', '?')} |"
    )
    lines.append("")

    lines.append("## 3. .NET Test Suites (8/8)")
    lines.append("| Suite | Status | Passed | Failed | Time (s) |")
    lines.append("|---|---|---:|---:|---:|")
    for t in report["test_suites"]:
        st = "PASS" if t["passed"] else "FAIL"
        lines.append(f"| {t['suite']} | {st} | {t['passed_count']} | {t['failed_count']} | {t['duration_sec']} |")
    lines.append("")
    return "\n".join(lines)


def main(argv: Optional[List[str]] = None) -> int:
    parser = argparse.ArgumentParser(description="Civis Metropolis unified CI/local quality gate")
    parser.add_argument("--wsii-core", help="Path to Wsii.Civis.Core.csproj or Wsii.Civis.Core.dll")
    parser.add_argument("--configuration", default="Release", help="Build configuration (default: Release)")
    parser.add_argument("--repo-root", type=Path, help="Repository root (defaults to parent of scripts/)")
    parser.add_argument("--json-out", type=Path, help="Optional path to write JSON scorecard")
    parser.add_argument("--md-out", type=Path, help="Optional path to write Markdown scorecard")
    args = parser.parse_args(argv)

    repo_root = (args.repo_root or Path(__file__).resolve().parent.parent).resolve()

    try:
        wsii_prop_name, wsii_prop_val = resolve_wsii_msbuild_prop(repo_root, args.wsii_core)
    except FileNotFoundError as exc:
        print(f"[FAIL] {exc}", file=sys.stderr)
        return 2

    static_checks = [
        check_core_adapter_zero_unity(repo_root),
        check_bridges_zero_tryaddprop(repo_root),
        check_zero_raw_vpig_on_meshrenderer(repo_root),
        check_guarded_patrol_steps(repo_root),
    ]
    gate_self_test = run_gate_defect_injection_self_tests()
    modcheck_self_test = run_verify_modcheck_selftest(repo_root)

    test_results = [
        run_dotnet_suite(repo_root, name, csproj, args.configuration, wsii_prop_name, wsii_prop_val)
        for name, csproj in TEST_SUITES
    ]

    total_passed = sum(t["passed_count"] for t in test_results)
    total_failed = sum((t["failed_count"] or 0) for t in test_results)
    suites_passed = sum(1 for t in test_results if t["passed"])

    all_passed = (
        all(c["passed"] for c in static_checks)
        and gate_self_test["passed"]
        and bool(modcheck_self_test.get("passed"))
        and all(t["passed"] for t in test_results)
        and total_passed > 0
        and total_failed == 0
    )

    report: Dict[str, Any] = {
        "passed": all_passed,
        "configuration": args.configuration,
        "wsii_core": {"property": wsii_prop_name, "value": wsii_prop_val},
        "static_invariants": static_checks,
        "gate_self_test": gate_self_test,
        "modcheck_log_self_test": modcheck_self_test,
        "test_suites": test_results,
        "tests_summary": {
            "suites_passed": suites_passed,
            "suites_total": len(TEST_SUITES),
            "total_passed": total_passed,
            "total_failed": total_failed,
        },
    }

    md_text = format_markdown_scorecard(report)
    json_text = json.dumps(report, indent=2)

    if args.json_out:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json_text + "\n", encoding="utf-8")
    if args.md_out:
        args.md_out.parent.mkdir(parents=True, exist_ok=True)
        args.md_out.write_text(md_text + "\n", encoding="utf-8")

    print(md_text)
    print("## 4. Machine-Readable JSON Scorecard")
    print("```json")
    print(json_text)
    print("```")

    return 0 if all_passed else 1


if __name__ == "__main__":
    sys.exit(main())
