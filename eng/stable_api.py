"""Archive Stable NuGet library assets and compare two releases with .NET ApiCompat."""

from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import re
import subprocess
from tempfile import TemporaryDirectory
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

CATALOG = Path(__file__).with_name("package-tiers.json")
NON_LIBRARY_PACKAGES = {"Monica.Generators", "Monica.Templates"}
LIBRARY = re.compile(r"(?:lib|ref)/[\w.-]+/[\w.-]+\.dll")


def snapshot(feed: Path, target: Path) -> None:
    tiers = json.loads(CATALOG.read_text(encoding="utf-8"))["tiers"]
    packages = next(tier["packages"] for tier in tiers if tier["id"] == "stable")
    target.parent.mkdir(parents=True, exist_ok=True)
    with ZipFile(target, "w") as archive:
        for name in sorted(packages):
            matches = list(feed.glob(f"{name}.[0-9]*.nupkg"))
            if len(matches) != 1:
                raise ValueError(f"Expected one package for {name} in {feed}, found {len(matches)}")
            with ZipFile(matches[0]) as package:
                assets = sorted(path for path in package.namelist() if LIBRARY.fullmatch(path))
                if not assets and name not in NON_LIBRARY_PACKAGES:
                    raise ValueError(f"Missing Stable library assets in {matches[0]}")
                for path in assets:
                    archive.writestr(ZipInfo(f"{name}/{path}"), package.read(path), compress_type=ZIP_DEFLATED)
        if not archive.namelist():
            raise ValueError("No Stable library assets found")


def unpack(source: Path, folder: Path) -> set[str]:
    with ZipFile(source) as archive:
        names = set(archive.namelist())
        if not names or len(names) != len(archive.infolist()):
            raise ValueError(f"Empty or duplicate API assets in {source}")
        for name in names:
            package, _, asset = name.partition("/")
            if not re.fullmatch(r"Monica\.[\w.-]+", package) or not LIBRARY.fullmatch(asset) or ".." in name:
                raise ValueError(f"Invalid API asset {name}")
            archive.extract(name, folder)
        return names


def changes(root: Path, left: str, right: str, common: list[str]) -> list[str]:
    if not common:
        return []
    result = subprocess.run(
        ["apicompat", "--create-work-item-per-assembly", "--enable-rule-cannot-change-parameter-name",
         "-l", *(f"{left}/{name}" for name in common), "-r", *(f"{right}/{name}" for name in common)],
        cwd=root, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
        env={**os.environ, "DOTNET_CLI_UI_LANGUAGE": "en"},
    )
    diagnostics = [line for line in result.stdout.splitlines() if re.match(r"CP\d+: ", line)]
    if result.returncode != 0 and (result.returncode != 1 or not diagnostics):
        raise RuntimeError(f"ApiCompat failed with exit code {result.returncode}\n{result.stdout}")
    return sorted(re.sub(r" exists on \S+ but not on \S+$", "", line) for line in diagnostics)


def compare(baseline: Path, current: Path) -> str:
    with TemporaryDirectory(dir=current.parent) as directory:
        root = Path(directory)
        old = unpack(baseline, root / "baseline")
        new = unpack(current, root / "current")
        common = sorted(old & new)
        breaking = [f"Removed asset {name}" for name in sorted(old - new)]
        breaking.extend(changes(root, "baseline", "current", common))
        additions = [f"Added asset {name}" for name in sorted(new - old)]
        additions.extend(changes(root, "current", "baseline", common))

    lines = ["## Stable API review", "", f"Compared {len(common)} library assets with {baseline.name}."]
    for title, items in [("Breaking changes", breaking), ("Additions and reverse differences", additions)]:
        lines.extend(["", f"### {title} ({len(items)})", ""])
        lines.extend(f"- `{item}`" for item in items)
    return "\n".join(lines) + "\n"


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--packages", type=Path, help="Create a snapshot from this local NuGet feed")
    source.add_argument("--baseline", type=Path, help="Compare with this released snapshot")
    parser.add_argument("snapshot", type=Path, help="Current Stable API archive")
    args = parser.parse_args()
    if args.packages:
        snapshot(args.packages, args.snapshot)
    else:
        print(compare(args.baseline, args.snapshot), end="")
