#!/usr/bin/env python3
"""Synchronize Monica package versions embedded in the dotnet new template."""

from __future__ import annotations

import argparse
import json
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any, NoReturn


ROOT = Path(__file__).resolve().parents[1]
DIRECTORY_BUILD_PROPS = ROOT / "Directory.Build.props"
TEMPLATE_ROOT = ROOT / "src" / "Tooling" / "Monica.Templates"
ORDERS_ROOT = TEMPLATE_ROOT / "templates" / "monica-orders"
TEMPLATE_PROPS = ORDERS_ROOT / "Directory.Build.props"
TEMPLATE_CONFIG = ORDERS_ROOT / ".template.config" / "template.json"
TEMPLATE_README = TEMPLATE_ROOT / "README.md"
VERSION_PATTERN = re.compile(r"^[0-9A-Za-z][0-9A-Za-z.+-]*$")
PROJECT_VERSION_PATTERN = re.compile(r"(<MonicaVersion>)([^<]+)(</MonicaVersion>)")
TEMPLATE_INSTALL_VERSION_PATTERN = re.compile(
    r"(dotnet new install Monica\.Templates@)([^\s`]+)"
)


def fail(message: str) -> NoReturn:
    print(f"template version synchronization failed: {message}", file=sys.stderr)
    raise SystemExit(1)


def validate_version(version: str, source: str) -> str:
    normalized = version.strip()
    if normalized != version or not VERSION_PATTERN.fullmatch(normalized):
        fail(f"{source} contains invalid version '{version}'")
    return normalized


def read_directory_version() -> str:
    root = ET.parse(DIRECTORY_BUILD_PROPS).getroot()
    versions = [
        (element.text or "").strip()
        for element in root.iter()
        if element.tag.rsplit("}", 1)[-1] == "Version"
    ]
    if len(versions) != 1:
        fail(f"{DIRECTORY_BUILD_PROPS.relative_to(ROOT)} must contain exactly one Version element")
    return validate_version(versions[0], str(DIRECTORY_BUILD_PROPS.relative_to(ROOT)))


def read_project_version(contents: str) -> str:
    matches = list(PROJECT_VERSION_PATTERN.finditer(contents))
    if len(matches) != 1:
        fail(f"{TEMPLATE_PROPS.relative_to(ROOT)} must contain exactly one MonicaVersion element")
    return validate_version(matches[0].group(2), str(TEMPLATE_PROPS.relative_to(ROOT)))


def read_template_readme_version(contents: str) -> str:
    matches = list(TEMPLATE_INSTALL_VERSION_PATTERN.finditer(contents))
    if len(matches) != 1:
        fail(
            f"{TEMPLATE_README.relative_to(ROOT)} must contain exactly one "
            "versioned dotnet new install command"
        )
    return validate_version(matches[0].group(2), str(TEMPLATE_README.relative_to(ROOT)))


def read_template_configuration() -> tuple[dict[str, Any], str, str]:
    configuration: dict[str, Any] = json.loads(
        TEMPLATE_CONFIG.read_text(encoding="utf-8")
    )
    try:
        framework_version = configuration["symbols"]["frameworkVersion"]
        default_value = framework_version["defaultValue"]
        replaces = framework_version["replaces"]
    except (KeyError, TypeError):
        fail(
            f"{TEMPLATE_CONFIG.relative_to(ROOT)} must define "
            "symbols.frameworkVersion.defaultValue and replaces"
        )

    if not isinstance(default_value, str) or not isinstance(replaces, str):
        fail("frameworkVersion defaultValue and replaces must both be strings")

    return (
        configuration,
        validate_version(default_value, "frameworkVersion.defaultValue"),
        validate_version(replaces, "frameworkVersion.replaces"),
    )


def check_versions(expected_version: str, expected_source: str) -> None:
    _, default_value, replaces = read_template_configuration()
    actual_versions = {
        "Directory.Build.props Version": read_directory_version(),
        "Monica.Templates README install version": read_template_readme_version(
            TEMPLATE_README.read_text(encoding="utf-8")
        ),
        str(TEMPLATE_PROPS.relative_to(ROOT)): read_project_version(
            TEMPLATE_PROPS.read_text(encoding="utf-8")
        ),
        f"{TEMPLATE_CONFIG.relative_to(ROOT)} defaultValue": default_value,
        f"{TEMPLATE_CONFIG.relative_to(ROOT)} replaces": replaces,
    }
    mismatches = [
        f"{location} is {actual}, expected {expected_version}"
        for location, actual in actual_versions.items()
        if actual != expected_version
    ]
    if mismatches:
        fail("; ".join(mismatches))

    print(f"template version check passed against {expected_source}: {expected_version}")


def synchronize_version(version: str) -> None:
    updates: dict[Path, str] = {}
    readme = TEMPLATE_README.read_text(encoding="utf-8")
    read_template_readme_version(readme)
    updates[TEMPLATE_README] = TEMPLATE_INSTALL_VERSION_PATTERN.sub(
        lambda match: f"{match.group(1)}{version}", readme
    )
    props = TEMPLATE_PROPS.read_text(encoding="utf-8")
    read_project_version(props)
    updates[TEMPLATE_PROPS] = PROJECT_VERSION_PATTERN.sub(
        lambda match: f"{match.group(1)}{version}{match.group(3)}", props
    )
    configuration, _, _ = read_template_configuration()
    configuration["symbols"]["frameworkVersion"].update(defaultValue=version, replaces=version)
    updates[TEMPLATE_CONFIG] = json.dumps(configuration, ensure_ascii=False, indent=2) + "\n"

    changed_files: list[str] = []
    for path, updated in updates.items():
        if path.read_text(encoding="utf-8") != updated:
            path.write_text(updated, encoding="utf-8")
            changed_files.append(str(path.relative_to(ROOT)))

    changed_summary = ", ".join(changed_files) if changed_files else "no file changes required"
    print(f"synchronized Monica template version to {version}: {changed_summary}")


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Synchronize or validate the Monica version in the order API template."
    )
    parser.add_argument("--version", help="Expected Monica package version.")
    parser.add_argument(
        "--check",
        action="store_true",
        help="Validate without writing. Defaults to the version in Directory.Build.props.",
    )
    args = parser.parse_args()
    if not args.check and args.version is None:
        parser.error("--version is required unless --check is used")
    return args


def main() -> None:
    args = parse_args()
    if args.check:
        if args.version is None:
            check_versions(read_directory_version(), "Directory.Build.props")
        else:
            check_versions(validate_version(args.version, "--version"), "--version")
        return

    synchronize_version(validate_version(args.version, "--version"))


if __name__ == "__main__":
    main()
