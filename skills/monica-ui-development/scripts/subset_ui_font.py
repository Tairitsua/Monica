#!/usr/bin/env python3
from __future__ import annotations

import argparse
import json
import subprocess
import sys
import tempfile
from pathlib import Path
from typing import Iterable


from skill_repository import find_repository_root


REPO_ROOT = find_repository_root(__file__)
DEFAULT_SOURCE_FONT = (
    REPO_ROOT / ".tmp" / "monica-ui-font-sources" / "zcool_qingke_huangyou.ttf"
    if REPO_ROOT else None
)
DEFAULT_TARGET_FONT = (
    REPO_ROOT / "src" / "UI" / "Monica.UI.Console" / "wwwroot" / "fonts" / "Komi-ZCOOL-QingKe-HuangYou.woff2"
    if REPO_ROOT else None
)
EXCLUDED_DEFAULT_LOCALIZATION_PROJECTS = {
    "Monica.Testing",
    "Monica.Testing.UI",
}

COMMON_UI_TEXT = (
    "ABCDEFGHIJKLMNOPQRSTUVWXYZ"
    "abcdefghijklmnopqrstuvwxyz"
    "0123456789"
    " .,;:!?()[]{}<>+-=*/\\|_@#$%^&~`'\""
    "，。！？、；：（）【】《》“”‘’…—-·"
)
CHARSETS = ("localization", "gb2312")

# GB2312 covers 6,763 hanzi but only part of the punctuation and symbol blocks that UI text relies on.
GB2312_EXTRA_RANGES = (
    (0x0020, 0x007E),
    (0x00A0, 0x00FF),
    (0x2000, 0x206F),
    (0x20A0, 0x20CF),
    (0x2100, 0x214F),
    (0x2150, 0x218F),
    (0x2190, 0x21FF),
    (0x2200, 0x22FF),
    (0x2460, 0x24FF),
    (0x2500, 0x257F),
    (0x25A0, 0x25FF),
    (0x2600, 0x26FF),
    (0x3000, 0x303F),
    (0xFE30, 0xFE4F),
    (0xFF00, 0xFFEF),
)


def gb2312_charset() -> str:
    """Return every character GB2312 encodes plus the ranges in ``GB2312_EXTRA_RANGES``."""

    chars = {chr(code) for start, end in GB2312_EXTRA_RANGES for code in range(start, end + 1)}

    for lead in range(0xA1, 0xF8):
        for trail in range(0xA1, 0xFF):
            try:
                chars.add(bytes((lead, trail)).decode("gb2312"))
            except UnicodeDecodeError:
                continue

    return "".join(sorted(chars))


def discover_default_localization_dirs() -> list[Path]:
    if REPO_ROOT is None:
        return []
    return [
        path
        for path in sorted(REPO_ROOT.glob("src/*/Monica*/Localization"))
        if path.is_dir() and path.parent.name not in EXCLUDED_DEFAULT_LOCALIZATION_PROJECTS
    ]


def display_path(path: Path) -> str:
    """Prefer repository-relative paths while supporting external inputs/outputs."""

    if REPO_ROOT is not None and path.is_relative_to(REPO_ROOT):
        return str(path.relative_to(REPO_ROOT))
    return str(path)


def walk_strings(value: object) -> Iterable[str]:
    if isinstance(value, str):
        yield value
    elif isinstance(value, dict):
        for item in value.values():
            yield from walk_strings(item)
    elif isinstance(value, list):
        for item in value:
            yield from walk_strings(item)


def collect_localized_text(localization_dirs: Iterable[Path]) -> str:
    chars: set[str] = set(COMMON_UI_TEXT)

    for directory in localization_dirs:
        if not directory.exists():
            continue

        for path in sorted(directory.rglob("*.json")):
            data = json.loads(path.read_text(encoding="utf-8"))
            for text in walk_strings(data):
                chars.update(text)

    return "".join(sorted(chars))


def run_subset(source_font: Path, target_font: Path, text: str) -> None:
    target_font.parent.mkdir(parents=True, exist_ok=True)

    with tempfile.NamedTemporaryFile("w", encoding="utf-8", delete=False) as text_file:
        text_file.write(text)
        text_path = Path(text_file.name)

    try:
        subprocess.run(
            [
                sys.executable,
                "-m",
                "fontTools.subset",
                str(source_font),
                f"--text-file={text_path}",
                "--flavor=woff2",
                f"--output-file={target_font}",
                "--layout-features=*",
                "--name-IDs=*",
                "--name-legacy",
                "--name-languages=*",
                "--glyph-names",
                "--symbol-cmap",
                "--legacy-cmap",
                "--notdef-glyph",
                "--notdef-outline",
                "--recommended-glyphs",
            ],
            check=True,
        )
    finally:
        text_path.unlink(missing_ok=True)


def read_extra_text(args: argparse.Namespace) -> str:
    parts: list[str] = []

    if args.extra_text:
        parts.append(args.extra_text)

    for path in args.extra_text_file:
        parts.append(Path(path).read_text(encoding="utf-8"))

    return "".join(parts)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Generate or validate Monica UI WOFF2 font subsets from localization resources."
    )
    parser.add_argument(
        "--mode",
        choices=("generate", "check"),
        default="generate",
        help="generate writes the target font; check verifies the committed target is current.",
    )
    parser.add_argument("--source-font", type=Path, default=DEFAULT_SOURCE_FONT)
    parser.add_argument("--target-font", type=Path, default=DEFAULT_TARGET_FONT)
    parser.add_argument(
        "--localization-dir",
        type=Path,
        action="append",
        default=None,
        help=(
            "Localization directory to scan recursively. Can be provided multiple times. "
            "Defaults to all top-level Monica*/Localization directories except test projects."
        ),
    )
    parser.add_argument(
        "--charset",
        choices=CHARSETS,
        default="localization",
        help=(
            "localization keeps only text gathered from resources and extra text; gb2312 also keeps "
            "every GB2312 character plus common punctuation and symbol ranges, so CJK subsets stay "
            "stable across localization edits and render common Chinese data in the theme's own glyphs."
        ),
    )
    parser.add_argument("--extra-text", default="")
    parser.add_argument("--extra-text-file", type=Path, action="append", default=[])
    args = parser.parse_args()
    for option in ("source_font", "target_font"):
        if getattr(args, option) is None:
            parser.error(
                f"No Monica repository default; pass --{option.replace('_', '-')} <path>."
            )
    if args.localization_dir is None:
        if REPO_ROOT is None and not (args.extra_text or args.extra_text_file):
            parser.error(
                "No Monica repository resource default; pass --localization-dir <path> "
                "(repeatable), --extra-text, or --extra-text-file."
            )
        args.localization_dir = discover_default_localization_dirs()
    return args


def main() -> int:
    args = parse_args()
    source_font = args.source_font.expanduser().resolve()
    target_font = args.target_font.expanduser().resolve()

    if not source_font.exists():
        print(
            f"Source font not found: {display_path(source_font)}. "
            "Pass --source-font <existing-TTF-or-OTF-path>. "
            "Do not place source TTF/OTF files under Monica.UI.Console because they can be packed into NuGet.",
            file=sys.stderr,
        )
        return 2

    text = collect_localized_text(args.localization_dir) + read_extra_text(args)
    if args.charset == "gb2312":
        text += gb2312_charset()

    if args.mode == "generate":
        previous_size = target_font.stat().st_size if target_font.exists() else 0
        run_subset(source_font, target_font, text)
        print(
            f"Generated {display_path(target_font)} "
            f"from {len(set(text))} unique characters "
            f"({previous_size:,} -> {target_font.stat().st_size:,} bytes)."
        )
        return 0

    with tempfile.TemporaryDirectory() as temp_dir:
        generated = Path(temp_dir) / target_font.name
        run_subset(source_font, generated, text)

        if not target_font.exists():
            print(f"Target font is missing: {display_path(target_font)}", file=sys.stderr)
            return 1

        if generated.read_bytes() != target_font.read_bytes():
            print(
                f"Font subset is stale: {display_path(target_font)}. "
                "Run this script with the same flags and --mode generate.",
                file=sys.stderr,
            )
            return 1

    print(f"Font subset is current: {display_path(target_font)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
