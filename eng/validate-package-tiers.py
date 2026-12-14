#!/usr/bin/env python3
"""Validate Monica's public package maturity catalog against the project tree."""

from __future__ import annotations

import argparse
import json
import sys
import xml.etree.ElementTree as ET
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
CATALOG_PATH = ROOT / "eng" / "package-tiers.json"
EXCLUDED_PROJECT_DIRECTORIES = {"bin", "obj", "tests", "examples", "benchmarks", "experiments", "monica.docs"}
VALID_TIER_IDS = ("stable", "integrations", "labs")
EXPECTED_DEPENDENCY_POLICY = {
    "stable": ["stable"],
    "integrations": ["stable", "integrations"],
    "labs": ["stable", "integrations", "labs"],
}


def fail(message: str) -> None:
    print(f"package tier validation failed: {message}", file=sys.stderr)
    raise SystemExit(1)


def normalize_package_id(package_id: str) -> str:
    return package_id.casefold()


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Validate Monica's public package maturity catalog."
    )
    parser.add_argument(
        "--list-public-projects",
        action="store_true",
        help="Print validated public package project paths instead of the summary.",
    )
    return parser.parse_args()


def read_project(project_path: Path) -> tuple[str, bool]:
    project = ET.parse(project_path).getroot()
    if project_path.stem == "Monica.Office.Contracts":
        validate_office_contracts(project_path, project)
    properties = {
        child.tag: (child.text or "").strip()
        for group in project.findall("PropertyGroup")
        for child in group
    }
    package_id = properties.get("PackageId") or project_path.stem
    is_packable = properties.get("IsPackable", "true").lower() != "false"
    return package_id, is_packable


def validate_office_contracts(project_path: Path, project: ET.Element) -> None:
    if project.get("Sdk") != "Microsoft.NET.Sdk":
        fail("Monica.Office.Contracts must use Microsoft.NET.Sdk")
    for item in project.iter():
        if item.tag in {"ProjectReference", "PackageReference", "FrameworkReference", "Reference"} and not item.get("Remove"):
            fail(f"Monica.Office.Contracts cannot declare {item.tag}: {item.get('Include')}")

    assets_path = project_path.parent / "obj" / "project.assets.json"
    if not assets_path.exists():
        return
    assets = json.loads(assets_path.read_text(encoding="utf-8-sig"))
    allowed_build_roots: set[str] = set()
    for framework in assets["project"]["frameworks"].values():
        for name in framework.get("frameworkReferences", {}):
            if name != "Microsoft.NETCore.App":
                fail(f"Monica.Office.Contracts cannot use framework {name}")
        for name, dep in framework.get("dependencies", {}).items():
            if name == "Microsoft.SourceLink.GitHub" and dep.get("suppressParent") == "All":
                allowed_build_roots.add(name.lower())
            else:
                fail(f"Monica.Office.Contracts cannot depend on package {name}")

    for target in assets["targets"].values():
        by_lower = {key.split("/", 1)[0].lower(): (key, node) for key, node in target.items()}
        excluded: set[str] = set()
        stack = [name for name in allowed_build_roots if name in by_lower]
        while stack:
            current = stack.pop()
            if current in excluded:
                continue
            excluded.add(current)
            _, node = by_lower[current]
            for child in node.get("dependencies", {}):
                child_lower = child.lower()
                if child_lower in by_lower and child_lower not in excluded:
                    stack.append(child_lower)

        for name, node in target.items():
            if name.split("/", 1)[0].lower() in excluded:
                continue
            if node["type"] == "project" or any(
                not path.endswith("/_._")
                for group in ("runtime", "runtimeTargets", "native")
                for path in node.get(group, {})
            ):
                fail(f"Monica.Office.Contracts has a restored runtime dependency: {name}")


def read_project_references(project_path: Path) -> list[Path]:
    project = ET.parse(project_path).getroot()
    references: list[Path] = []
    for reference in project.findall(".//ProjectReference"):
        include = reference.get("Include")
        if not include:
            continue
        references.append((project_path.parent / include.replace("\\", "/")).resolve())
    return references


def is_library_project(path: Path) -> bool:
    return path.suffix == ".csproj" and not any(
        part.casefold() in EXCLUDED_PROJECT_DIRECTORIES for part in path.parts[:-1]
    )


def discover_library_projects() -> list[Path]:
    discovered = {
        path.relative_to(ROOT)
        for pattern in ("Monica.*/*.csproj", "src/**/Monica.*/*.csproj")
        for path in ROOT.glob(pattern)
        if path.is_file() and is_library_project(path.relative_to(ROOT))
    }
    if not discovered:
        fail("no framework library projects were discovered")

    solution_projects = {
        Path(item.attrib["Path"].replace("\\", "/"))
        for item in ET.parse(ROOT / "Monica.slnx").iter("Project")
    }
    solution_libraries = {path for path in solution_projects if is_library_project(path)}

    missing_from_discovery = solution_libraries - discovered
    missing_from_solution = discovered - solution_libraries
    if missing_from_discovery:
        fail("solution library projects missing from discovery: " + ", ".join(
            path.as_posix() for path in sorted(missing_from_discovery)
        ))
    if missing_from_solution:
        fail("discovered library projects missing from Monica.slnx: " + ", ".join(
            path.as_posix() for path in sorted(missing_from_solution)
        ))

    return [ROOT / path for path in sorted(discovered)]


def main() -> None:
    args = parse_args()
    catalog = json.loads(CATALOG_PATH.read_text(encoding="utf-8"))
    if catalog.get("schemaVersion") != 1:
        fail("schemaVersion must be 1")

    tiers = catalog.get("tiers")
    if not isinstance(tiers, list) or [tier.get("id") for tier in tiers] != list(VALID_TIER_IDS):
        fail(f"tiers must appear exactly in this order: {', '.join(VALID_TIER_IDS)}")

    dependency_policy = catalog.get("dependencyPolicy")
    if dependency_policy != EXPECTED_DEPENDENCY_POLICY:
        fail("dependencyPolicy must preserve Stable -> Stable, Integrations -> Stable/Integrations, and Labs -> any tier")

    catalog_packages: dict[str, tuple[str, str]] = {}
    for tier in tiers:
        packages = tier.get("packages")
        if not isinstance(packages, list) or not all(isinstance(package, str) for package in packages):
            fail(f"tier {tier['id']} must contain a string package list")
        if packages != sorted(packages):
            fail(f"packages in tier {tier['id']} must be alphabetically sorted")
        for package in packages:
            package_key = normalize_package_id(package)
            if package_key in catalog_packages:
                previous_package_id, previous_tier = catalog_packages[package_key]
                fail(
                    f"package IDs are case-insensitive: {package} in {tier['id']} conflicts with "
                    f"{previous_package_id} in {previous_tier}"
                )
            catalog_packages[package_key] = (package, tier["id"])

    unpublished = catalog.get("unpublishedProjects")
    if not isinstance(unpublished, list):
        fail("unpublishedProjects must be a list")
    unpublished_to_tier = {entry["project"]: entry["tier"] for entry in unpublished}
    if len(unpublished_to_tier) != len(unpublished):
        fail("unpublishedProjects contains duplicate project names")
    if any(tier not in VALID_TIER_IDS for tier in unpublished_to_tier.values()):
        fail("every unpublished project must use a known tier")

    project_paths = discover_library_projects()
    project_packages: dict[str, tuple[str, Path]] = {}
    non_packable_projects: set[str] = set()
    for project_path in project_paths:
        package_id, is_packable = read_project(project_path)
        if is_packable:
            package_key = normalize_package_id(package_id)
            if package_key in project_packages:
                previous_package_id, previous_project_path = project_packages[package_key]
                fail(
                    f"package IDs are case-insensitive: {package_id} in "
                    f"{project_path.relative_to(ROOT).as_posix()} conflicts with {previous_package_id} in "
                    f"{previous_project_path.relative_to(ROOT).as_posix()}"
                )
            project_packages[package_key] = (package_id, project_path)
        else:
            non_packable_projects.add(project_path.stem)

    missing = sorted(
        project_packages[package_key][0]
        for package_key in set(project_packages) - set(catalog_packages)
    )
    extra = sorted(
        catalog_packages[package_key][0]
        for package_key in set(catalog_packages) - set(project_packages)
    )
    if missing:
        fail(f"packable projects missing from the catalog: {', '.join(missing)}")
    if extra:
        fail(f"catalog packages without a packable project: {', '.join(extra)}")

    missing_unpublished = sorted(non_packable_projects - set(unpublished_to_tier))
    extra_unpublished = sorted(set(unpublished_to_tier) - non_packable_projects)
    if missing_unpublished:
        fail(f"non-packable projects missing from unpublishedProjects: {', '.join(missing_unpublished)}")
    if extra_unpublished:
        fail(f"unpublishedProjects entries that are packable or absent: {', '.join(extra_unpublished)}")

    project_tiers: dict[Path, str] = {
        path.resolve(): catalog_packages[package_key][1]
        for package_key, (_, path) in project_packages.items()
    }
    project_tiers.update(
        {
            path.resolve(): unpublished_to_tier[path.stem]
            for path in project_paths
            if path.stem in non_packable_projects
        }
    )

    experiments = ROOT / "experiments"
    invalid_edges: list[str] = []
    for project_path in project_paths:
        source_tier = project_tiers[project_path.resolve()]
        for dependency_path in read_project_references(project_path):
            if dependency_path.is_relative_to(experiments):
                fail(
                    f"framework project {project_path.relative_to(ROOT).as_posix()} must not reference "
                    f"{dependency_path.relative_to(ROOT).as_posix()}"
                )
            dependency_tier = project_tiers.get(dependency_path)
            if dependency_tier is None:
                continue
            if dependency_tier not in dependency_policy[source_tier]:
                invalid_edges.append(
                    f"{project_path.stem} ({source_tier}) -> "
                    f"{dependency_path.stem} ({dependency_tier})"
                )

    if invalid_edges:
        fail(
            "package dependency maturity flows in the wrong direction: "
            + "; ".join(sorted(invalid_edges))
        )

    if args.list_public_projects:
        for package_key in sorted(project_packages):
            _, project_path = project_packages[package_key]
            print(project_path.relative_to(ROOT).as_posix())
        return

    print(
        "package tier validation passed: "
        f"{len(project_packages)} public packages; unpublished projects: {len(non_packable_projects)}"
    )


if __name__ == "__main__":
    main()
