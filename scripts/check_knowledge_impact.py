#!/usr/bin/env python3
"""Require canonical skill knowledge to track catalog-owned infrastructure changes."""

from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
from dataclasses import dataclass
from pathlib import Path, PurePosixPath
from typing import Sequence


REPOSITORY_ROOT = Path(__file__).resolve().parents[1]
CATALOG_PATH = Path(".monica/agent-skill-catalog.json")
KNOWLEDGE_GROWTH_WARNING_WORDS = 80


@dataclass(frozen=True)
class KnowledgeOwner:
    name: str
    skill_path: str
    source_paths: tuple[str, ...]


@dataclass(frozen=True)
class KnowledgeImpact:
    source_changes: tuple[str, ...]
    knowledge_changes: tuple[str, ...]


def repository_path(value: str, root: Path) -> str:
    """Normalize one changed file path and reject paths outside the repository."""
    candidate = Path(value)
    if candidate.is_absolute():
        try:
            candidate = candidate.resolve().relative_to(root.resolve())
        except ValueError as exception:
            raise ValueError(f"Path is outside the repository: {value}") from exception
    parts = PurePosixPath(str(candidate).replace("\\", "/")).parts
    if not parts or any(part == ".." for part in parts):
        raise ValueError(f"Invalid repository path: {value}")
    return "/".join(part for part in parts if part != ".")


def catalog_owners(root: Path, catalog: dict) -> tuple[KnowledgeOwner, ...]:
    return tuple(
        KnowledgeOwner(
            name,
            repository_path(entry["path"], root),
            tuple(repository_path(path, root) for path in entry["publication"]["sourcePaths"]),
        )
        for name, entry in sorted(catalog["skills"].items())
        if entry.get("publication", {}).get("sourcePaths")
    )


def lost_source_coverage(root: Path, base: str, current: Sequence[KnowledgeOwner]) -> list[str]:
    """Compare surviving files from the base tree when publication ownership changes."""
    def git(*args: str) -> bytes:
        return subprocess.check_output(["git", "-C", str(root), *args])

    if not git("ls-tree", base, "--", CATALOG_PATH.as_posix()):
        return []
    previous = catalog_owners(root, json.loads(git("show", f"{base}:{CATALOG_PATH.as_posix()}")))
    prefixes = {p for owner in current for p in owner.source_paths}
    narrowed = sorted({p for owner in previous for p in owner.source_paths
                       if not any(_is_within(p, prefix) for prefix in prefixes)})
    if not narrowed:
        return []
    candidates = git("ls-tree", "-r", "-z", "--name-only", base, "--", *narrowed)
    lost = []
    for raw in candidates.split(b"\0"):
        if raw:
            path = raw.decode("utf-8", "surrogateescape")
            if not any(_is_within(path, prefix) for prefix in prefixes) and (root / path).is_file():
                lost.append(path)
    return sorted(lost)


def changed_paths_from_git(root: Path, base: str) -> tuple[str, ...]:
    """Include committed, staged, unstaged, and untracked changes since base."""
    if not base or base.startswith("-"):
        raise ValueError("--base must name a Git revision")

    def git(*arguments: str) -> set[str]:
        result = subprocess.run(
            ["git", "-C", str(root), *arguments],
            capture_output=True,
            check=True,
        )
        return {
            repository_path(item.decode("utf-8", "surrogateescape"), root)
            for item in result.stdout.split(b"\0")
            if item
        }

    tracked = git("diff", "--no-ext-diff", "--no-renames", "--name-only", "-z", base, "--")
    untracked = git("ls-files", "--others", "--exclude-standard", "-z")
    return tuple(sorted(tracked | untracked))


def _word_count_at_revision(root: Path, base: str, path: str) -> int:
    result = subprocess.run(
        ["git", "-C", str(root), "show", f"{base}:{path}"],
        capture_output=True,
        check=False,
    )
    if result.returncode != 0:
        return 0
    return len(result.stdout.decode("utf-8", "replace").split())


def _word_count_in_tree(root: Path, path: str) -> int:
    target = root / path
    if not target.is_file():
        return 0
    return len(target.read_text(encoding="utf-8-sig", errors="replace").split())


def knowledge_word_deltas(
    root: Path,
    base: str | None,
    knowledge_paths: Sequence[str],
) -> dict[str, tuple[int, int]]:
    """Measure before/after word counts for changed canonical Markdown files."""
    if base is None:
        return {}
    deltas: dict[str, tuple[int, int]] = {}
    for path in knowledge_paths:
        if not path.lower().endswith((".md", ".markdown")):
            continue
        deltas[path] = (
            _word_count_at_revision(root, base, path),
            _word_count_in_tree(root, path),
        )
    return deltas


def _is_within(path: str, prefix: str) -> bool:
    return path == prefix or path.startswith(f"{prefix}/")


def _is_knowledge(path: str, skill_path: str) -> bool:
    if not _is_within(path, skill_path):
        return False
    relative = path[len(skill_path) + 1 :]
    return relative == "SKILL.md" or relative.startswith("references/")


def assess_impacts(paths: Sequence[str], owners: Sequence[KnowledgeOwner]) -> dict[str, KnowledgeImpact]:
    """Assign each source path to its longest catalog prefix; ties have shared owners."""
    source_changes: dict[str, set[str]] = {owner.name: set() for owner in owners}
    knowledge_changes: dict[str, set[str]] = {owner.name: set() for owner in owners}

    for path in paths:
        matches = [
            (len(prefix), owner.name)
            for owner in owners
            for prefix in owner.source_paths
            if _is_within(path, prefix)
        ]
        if matches:
            longest = max(length for length, _ in matches)
            for length, owner_name in matches:
                if length == longest:
                    source_changes[owner_name].add(path)

        for owner in owners:
            if _is_knowledge(path, owner.skill_path):
                knowledge_changes[owner.name].add(path)

    return {
        owner.name: KnowledgeImpact(
            tuple(sorted(source_changes[owner.name])),
            tuple(sorted(knowledge_changes[owner.name])),
        )
        for owner in owners
        if source_changes[owner.name]
    }


def main(argv: Sequence[str] | None = None, *, root: Path = REPOSITORY_ROOT) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    inputs = parser.add_mutually_exclusive_group(required=True)
    inputs.add_argument(
        "--base",
        metavar="REVISION",
        help="compare Git revision to the current tree, including untracked files",
    )
    inputs.add_argument(
        "--paths",
        nargs="+",
        metavar="PATH",
        help="check an explicit list of repository-relative changed files",
    )
    parser.add_argument(
        "--no-impact",
        metavar="REASON",
        help="explain why affected source changes require no knowledge update",
    )
    args = parser.parse_args(argv)

    if args.no_impact is not None and not args.no_impact.strip():
        parser.error("--no-impact requires a nonempty reason")

    try:
        owners = catalog_owners(root, json.loads((root / CATALOG_PATH).read_bytes()))
        paths = (
            changed_paths_from_git(root, args.base)
            if args.base is not None
            else tuple(sorted({repository_path(path, root) for path in args.paths}))
        )
        lost = []
        if args.base and CATALOG_PATH.as_posix() in paths:
            lost = lost_source_coverage(root, args.base, owners)
    except (OSError, ValueError, KeyError, json.JSONDecodeError, subprocess.CalledProcessError) as exception:
        print(f"[error] Cannot check knowledge impact: {exception}", file=sys.stderr)
        return 2

    impacts = assess_impacts(paths, owners)
    if not impacts:
        print("[ok] No catalog-owned infrastructure source paths changed.")
    for path in lost:
        print(f"[missing] Previously owned source has no publication owner: {path}")

    missing = []
    for name, impact in sorted(impacts.items()):
        updated = bool(impact.knowledge_changes)
        print(f"[{ 'ok' if updated else 'missing' }] {name}: {len(impact.source_changes)} source file(s); "
              f"canonical knowledge {'updated' if updated else 'unchanged'}")
        for path in impact.source_changes:
            print(f"  source: {path}")
        for path in impact.knowledge_changes:
            print(f"  knowledge: {path}")
        if not updated:
            missing.append(name)

    # The previous owner may itself have been removed or renamed in this change.
    knowledge_paths = [path for path in paths
                       if re.fullmatch(r"skills/[^/]+/(?:SKILL\.md|references/.+)", path)]
    for path, (before, after) in knowledge_word_deltas(root, args.base, knowledge_paths).items():
        delta = after - before
        print(f"  {path} (net {delta:+d} words: {before} -> {after})")
        if delta >= KNOWLEDGE_GROWTH_WARNING_WORDS:
            print(f"[warn] {path}: net +{delta} words; review the change for duplicated guidance")

    if lost and args.no_impact is None:
        print("[error] Restore publication coverage for the listed files or explain its retirement "
              "with --no-impact REASON.", file=sys.stderr)
        return 1
    if missing and args.no_impact is None:
        print(f"[error] Update canonical knowledge for {', '.join(missing)}, or pass "
              "--no-impact REASON explaining why no update is needed.", file=sys.stderr)
        return 1
    if missing or lost:
        print(f"[no-impact] {args.no_impact.strip()}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
