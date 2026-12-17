#!/usr/bin/env python3
"""Verify every asset listed in LICENSE-EVIDENCE.md exists on disk and matches its recorded SHA-256."""

from __future__ import annotations

import argparse
import hashlib
import re
import sys
from pathlib import Path


SHA256_RE = re.compile(r"^[0-9a-fA-F]{64}$")


def compute_sha256(file_path: Path) -> str:
    digest = hashlib.sha256()
    with file_path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(65536), b""):
            digest.update(chunk)
    return digest.hexdigest().lower()


def parse_license_evidence(evidence_path: Path) -> list[tuple[int, str, str]]:
    entries: list[tuple[int, str, str]] = []
    for line_no, raw_line in enumerate(evidence_path.read_text(encoding="utf-8").splitlines(), start=1):
        line = raw_line.strip()
        if not line.startswith("|") or not line.endswith("|"):
            continue
        cells = [cell.strip() for cell in line.strip("|").split("|")]
        if len(cells) < 2:
            continue
        rel_path, expected_hash = cells[0], cells[1]
        if rel_path.lower() == "path" or set(rel_path) <= {"-", ":"}:
            continue
        if not SHA256_RE.match(expected_hash):
            raise ValueError(
                f"{evidence_path}:{line_no}: invalid SHA-256 '{expected_hash}' for '{rel_path}'"
            )
        entries.append((line_no, rel_path, expected_hash.lower()))
    return entries


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Verify that every file in LICENSE-EVIDENCE.md exists and matches its SHA-256."
    )
    parser.add_argument(
        "--repo-root",
        type=Path,
        default=Path(__file__).resolve().parent.parent,
        help="Repository root containing LICENSE-EVIDENCE.md (default: parent of scripts/).",
    )
    parser.add_argument(
        "--evidence",
        type=Path,
        default=None,
        help="Path to LICENSE-EVIDENCE.md (default: <repo-root>/LICENSE-EVIDENCE.md).",
    )
    parser.add_argument(
        "--quiet",
        action="store_true",
        help="Only print failures and the final summary line.",
    )
    args = parser.parse_args(argv)

    repo_root = args.repo_root.resolve()
    evidence_path = (args.evidence or (repo_root / "LICENSE-EVIDENCE.md")).resolve()

    if not evidence_path.is_file():
        print(f"ERROR: LICENSE-EVIDENCE file not found: {evidence_path}", file=sys.stderr)
        return 2

    try:
        entries = parse_license_evidence(evidence_path)
    except ValueError as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 2

    if not entries:
        print(f"ERROR: No asset entries parsed from {evidence_path}", file=sys.stderr)
        return 2

    passed = 0
    failed = 0

    for line_no, rel_path, expected_hash in entries:
        target = repo_root / rel_path
        if not target.is_file():
            failed += 1
            print(f"FAIL [MISSING]  {rel_path} (line {line_no})")
            continue

        actual_hash = compute_sha256(target)
        if actual_hash != expected_hash:
            failed += 1
            print(
                f"FAIL [MISMATCH] {rel_path} (line {line_no})\n"
                f"  expected: {expected_hash}\n"
                f"  actual:   {actual_hash}"
            )
            continue

        passed += 1
        if not args.quiet:
            print(f"PASS {rel_path} ({actual_hash[:12]}...)")

    total = len(entries)
    status = "PASS" if failed == 0 else "FAIL"
    print(f"\n[{status}] LICENSE-EVIDENCE SHA-256 verification: {passed}/{total} assets passed, {failed} failed.")
    return 0 if failed == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
