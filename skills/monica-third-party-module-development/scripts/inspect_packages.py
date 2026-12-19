#!/usr/bin/env python3
"""Inspect a declared set of packed Monica ecosystem artifacts without executing them."""

from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
import zipfile
from dataclasses import asdict, dataclass
from pathlib import Path
from urllib.parse import unquote, urlsplit


ABSOLUTE_PATH_PATTERN = re.compile(
    rb"(?:[A-Za-z]:[\\/](?:Users|Code|src)[\\/]|/mnt/[a-z]/|file://)",
    re.IGNORECASE,
)
FORBIDDEN_SUFFIXES = {".csproj", ".sln", ".slnx", ".pfx", ".snk"}
FORBIDDEN_NAMES = {".env", "secrets.json"}
MARKDOWN_IMAGE_PATTERN = re.compile(rb"!\[[^\]]*\]\((?P<path>[^)\s]+)(?:\s+[^)]*)?\)")


@dataclass(frozen=True)
class Finding:
    code: str
    message: str
    artifact: str


@dataclass(frozen=True)
class SourceRepository:
    provider: str
    url: str

    def expected_mapping(self, package: ET.Element, symbols: ET.Element) -> str:
        repository = package.find("{*}repository")
        commit = repository.get("commit", "") if repository is not None else ""
        if not re.fullmatch(r"[0-9a-fA-F]{40}", commit):
            raise ValueError("The package must declare a full Git commit. Pack from a Git checkout.")
        for metadata in (package, symbols):
            repo = metadata.find("{*}repository")
            if repo is None or repo.get("type") != "git" or repo.get("url") != self.url or repo.get("commit") != commit:
                raise ValueError("Both nuspecs must declare the manifest repository URL and the same Git commit.")
        return source_link_url(self.provider, self.url, commit)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Inspect the exact manifest-declared .nupkg and .snupkg set.")
    parser.add_argument("--root", required=True, type=Path, help="Repository root.")
    parser.add_argument("--artifacts", required=True, type=Path, help="Artifact directory. Relative paths start at --root.")
    parser.add_argument("--package-version", help="Expected effective package version.")
    parser.add_argument("--json", action="store_true", help="Emit machine-readable JSON.")
    return parser.parse_args()


def local_name(tag: str) -> str:
    return tag.rsplit("}", 1)[-1]


def child_text(element: ET.Element, name: str) -> str:
    for child in element:
        if local_name(child.tag) == name:
            return (child.text or "").strip()
    return ""


def source_link_url(provider: str, repository: str, commit: str) -> str:
    url = urlsplit(repository)
    if url.scheme != "https" or not url.hostname or url.query or url.fragment or url.username is not None:
        raise ValueError("Source Link requires an HTTPS repository URL without credentials, query or fragment.")
    host = url.netloc.lower()
    path = unquote(url.path).rstrip("/").removesuffix(".git")
    if provider == "github" and host == "github.com" and re.fullmatch(r"/[^/]+/[^/]+", path):
        return f"https://raw.githubusercontent.com{path}/{commit}/*"
    if provider == "gitlab" and "gitlab" in host.split(".") and re.fullmatch(r"/[^/]+(?:/[^/]+)+", path):
        return f"https://{host}{path}/-/raw/{commit}/*"
    if provider == "azure-repos" and (host == "dev.azure.com" or host.endswith((".visualstudio.com", ".vsts.me"))):
        project, _, name = path.rpartition("/_git/")
        if project and name and "/" not in name:
            return (
                f"https://{host}{project}/_apis/git/repositories/{name}/items"
                f"?api-version=1.0&versionType=commit&version={commit}&path=/*"
            )
    raise ValueError("repositoryUrl does not match the declared source provider.")


def inspect_archive(
    path: Path,
    expected_version: str | None,
    expected_id: str | None = None,
    expected_internal_dependencies: set[str] | None = None,
    repository_package_ids: set[str] | None = None,
    source: SourceRepository | None = None,
) -> list[Finding]:
    findings: list[Finding] = []

    def add(code: str, message: str) -> None:
        findings.append(Finding(code, message, path.name))

    try:
        archive = zipfile.ZipFile(path)
    except (OSError, zipfile.BadZipFile) as exc:
        add("MTPA001", f"Artifact is not a readable ZIP archive: {exc}")
        return findings

    with archive:
        names = archive.namelist()
        nuspec_names = [name for name in names if name.casefold().endswith(".nuspec")]
        if len(nuspec_names) != 1:
            add("MTPA002", f"Expected exactly one nuspec, found {len(nuspec_names)}.")
            return findings
        try:
            nuspec_payload = archive.read(nuspec_names[0])
            nuspec_root = ET.fromstring(nuspec_payload)
        except (KeyError, ET.ParseError) as exc:
            add("MTPA003", f"Nuspec is unreadable: {exc}")
            return findings

        metadata = next((item for item in nuspec_root.iter() if local_name(item.tag) == "metadata"), None)
        if metadata is None:
            add("MTPA004", "Nuspec metadata element is missing.")
            return findings

        package_id = child_text(metadata, "id")
        version = child_text(metadata, "version")
        if not package_id or not version:
            add("MTPA005", "Nuspec id and version metadata are required.")
        if expected_version and version != expected_version:
            add("MTPA005", f"Nuspec version '{version}' does not match expected '{expected_version}'.")
        if expected_id and package_id != expected_id:
            add("MTPA005", f"Nuspec id '{package_id}' does not match expected '{expected_id}'.")

        if expected_internal_dependencies is not None and repository_package_ids is not None:
            actual_internal_dependencies = {
                (item.get("id") or "").casefold()
                for item in metadata.iter()
                if local_name(item.tag) == "dependency"
                and (item.get("id") or "").casefold() in repository_package_ids
            }
            if actual_internal_dependencies != expected_internal_dependencies:
                add(
                    "MTPA022",
                    "Internal package dependencies do not match monica.manifest.json: "
                    f"expected {sorted(expected_internal_dependencies)}, found {sorted(actual_internal_dependencies)}.",
                )

        expected_name = f"{package_id}.{version}.nupkg".casefold()
        if path.name.casefold() != expected_name:
            add("MTPA006", f"Artifact file name does not match nuspec identity {package_id} {version}.")

        readme_name = child_text(metadata, "readme")
        for metadata_name in ("readme", "icon"):
            artifact_name = child_text(metadata, metadata_name)
            if not artifact_name:
                add("MTPA007", f"Nuspec {metadata_name} metadata is missing.")
            elif artifact_name not in names:
                add("MTPA008", f"Nuspec {metadata_name} '{artifact_name}' is not packed.")
            elif "/" in artifact_name or "\\" in artifact_name:
                add("MTPA009", f"Packed README/icon must use a package-root path: {artifact_name}.")

        if readme_name in names:
            readme_payload = archive.read(readme_name)
            for match in MARKDOWN_IMAGE_PATTERN.finditer(readme_payload):
                image_path = match.group("path").decode("utf-8", errors="replace")
                if image_path.startswith(("https://", "http://", "data:")):
                    continue
                if "/" in image_path or "\\" in image_path:
                    add("MTPA016", f"Packed README image must use a package-root path: {image_path}.")
                elif image_path not in names:
                    add("MTPA017", f"Packed README image is missing from the package root: {image_path}.")

        license_element = next(
            (item for item in metadata if local_name(item.tag) == "license"),
            None,
        )
        if license_element is None:
            add("MTPA010", "Nuspec license metadata is missing.")
        elif license_element.get("type") == "file":
            license_name = (license_element.text or "").strip()
            if license_name not in names:
                add("MTPA011", f"License file '{license_name}' is not packed.")

        for name in names:
            normalized = name.replace("\\", "/")
            parts = [part.casefold() for part in normalized.split("/")]
            suffix = Path(normalized).suffix.casefold()
            if suffix in FORBIDDEN_SUFFIXES or Path(normalized).name.casefold() in FORBIDDEN_NAMES:
                add("MTPA012", f"Forbidden source or secret-bearing file is packed: {name}.")
            if "bin" in parts or "obj" in parts:
                add("MTPA013", f"Build output path is packed: {name}.")
            try:
                payload = archive.read(name)
            except KeyError:
                continue
            if len(payload) <= 2_000_000 and ABSOLUTE_PATH_PATTERN.search(payload):
                message = f"Machine-specific absolute path found in packed file: {name}."
                if suffix in {".dll", ".exe", ".pdb"}:
                    message += (
                        " Rebuild Release with -p:ContinuousIntegrationBuild=true --no-incremental,"
                        " then pack and inspect again. Packing with --no-build reuses existing binaries."
                    )
                add("MTPA014", message)
            if repository_package_ids is not None and normalized.casefold().endswith(".dll"):
                assembly_name = Path(normalized).stem.casefold()
                sibling_ids = repository_package_ids - {package_id.casefold()}
                if assembly_name in sibling_ids:
                    add("MTPA023", f"Sibling package assembly is embedded instead of declared as a dependency: {name}.")

    symbols = path.with_suffix(".snupkg")
    if not symbols.is_file():
        add("MTPA015", "Matching .snupkg is missing.")
    else:
        findings.extend(inspect_symbol_archive(symbols, metadata, source))
    return findings


def inspect_symbol_archive(
    path: Path, package: ET.Element, source: SourceRepository | None
) -> list[Finding]:
    findings: list[Finding] = []

    def add(code: str, message: str) -> None:
        findings.append(Finding(code, message, path.name))

    try:
        archive = zipfile.ZipFile(path)
    except (OSError, zipfile.BadZipFile) as exc:
        add("MTPA018", f"Symbol artifact is not a readable ZIP archive: {exc}")
        return findings

    with archive:
        names = archive.namelist()
        nuspecs = [name for name in names if name.casefold().endswith(".nuspec")]
        if len(nuspecs) != 1:
            add("MTPA019", "Symbol artifact must contain exactly one nuspec.")
            return findings
        try:
            metadata = ET.fromstring(archive.read(nuspecs[0])).find("{*}metadata")
        except ET.ParseError as exc:
            add("MTPA019", f"Symbol nuspec is unreadable: {exc}")
            return findings
        if metadata is None or any(child_text(metadata, key) != child_text(package, key) for key in ("id", "version")):
            add("MTPA019", "Symbol nuspec identity must match the package.")
            return findings

        pdbs = [entry for entry in archive.infolist() if entry.filename.casefold().endswith(".pdb")]
        if not pdbs:
            add("MTPA020", "Symbol artifact does not contain a PDB.")
        for name in names:
            normalized = name.replace("\\", "/")
            suffix = Path(normalized).suffix.casefold()
            if suffix in FORBIDDEN_SUFFIXES or Path(normalized).name.casefold() in FORBIDDEN_NAMES:
                add("MTPA021", f"Forbidden source or secret-bearing file is packed: {name}.")

        if source is None:
            if any(item.get("url") for root in (package, metadata) for item in root.findall("{*}repository")):
                add("MTP029", "Source-unavailable packages must omit the repository URL from both nuspecs.")
            return findings

        try:
            expected = source.expected_mapping(package, metadata)
            checker = Path(__file__).with_name("check_source_link.cs")
            for entry in pdbs:
                result = subprocess.run(
                    ["dotnet", "run", "--file", str(checker), "--", expected],
                    input=archive.read(entry), capture_output=True,
                )
                if result.returncode:
                    error = (result.stderr or result.stdout).decode("utf-8", errors="replace").strip()
                    add("MTP016", f"{entry.filename}: {error or 'Could not verify portable PDB Source Link.'}")
        except (OSError, ValueError, zipfile.BadZipFile) as exc:
            add("MTP016", str(exc))

    return findings


def main() -> int:
    args = parse_args()
    root = args.root.resolve()
    artifacts = args.artifacts if args.artifacts.is_absolute() else root / args.artifacts
    if not artifacts.is_dir():
        print(f"Artifact directory does not exist: {artifacts}", file=sys.stderr)
        if not args.artifacts.is_absolute():
            print("Relative --artifacts paths start at --root. For the default output use --artifacts artifacts.", file=sys.stderr)
        return 2

    manifest_path = root / "monica.manifest.json"
    try:
        manifest = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
    except (OSError, json.JSONDecodeError) as exc:
        print(f"Could not read monica.manifest.json: {exc}", file=sys.stderr)
        return 2
    if not isinstance(manifest, dict) or manifest.get("schemaVersion") != 2:
        print("monica.manifest.json must use schemaVersion 2.", file=sys.stderr)
        return 2
    source = manifest.get("source")
    if not isinstance(source, dict) or not isinstance(source.get("available"), bool):
        print("Manifest source.available must be a boolean.", file=sys.stderr)
        return 2
    repository = None
    if source["available"]:
        provider = source.get("provider")
        url = manifest.get("repositoryUrl")
        if not isinstance(provider, str) or not isinstance(url, str):
            print("Source-available packages require source.provider and repositoryUrl.", file=sys.stderr)
            return 2
        repository = SourceRepository(provider.casefold(), url)
    raw_packages = manifest.get("packages")
    if not isinstance(raw_packages, list) or not raw_packages:
        print("monica.manifest.json packages must contain at least one package.", file=sys.stderr)
        return 2
    declared: dict[str, set[str]] = {}
    for raw in raw_packages:
        if not isinstance(raw, dict) or not isinstance(raw.get("packageId"), str):
            print("Every manifest package requires packageId.", file=sys.stderr)
            return 2
        package_id = raw["packageId"]
        dependencies = raw.get("packageDependencies", [])
        if not isinstance(dependencies, list) or not all(isinstance(item, str) for item in dependencies):
            print(f"Invalid packageDependencies for {package_id}.", file=sys.stderr)
            return 2
        declared[package_id] = {item.casefold() for item in dependencies}

    expected_version = args.package_version or manifest.get("version")
    if not isinstance(expected_version, str) or not expected_version:
        print("An expected package version is required.", file=sys.stderr)
        return 2

    packages = sorted(path for path in artifacts.glob("*.nupkg") if not path.name.endswith(".snupkg"))

    findings: list[Finding] = []
    expected_names = {
        f"{package_id}.{expected_version}.nupkg".casefold(): package_id
        for package_id in declared
    }
    actual_names = {package.name.casefold(): package for package in packages}
    expected_symbol_names = {
        f"{package_id}.{expected_version}.snupkg".casefold()
        for package_id in declared
    }
    actual_symbol_names = {
        package.name.casefold()
        for package in artifacts.glob("*.snupkg")
    }
    for missing in sorted(set(expected_names) - set(actual_names)):
        findings.append(Finding("MTPA024", "Declared package artifact is missing.", missing))
    for extra in sorted(set(actual_names) - set(expected_names)):
        findings.append(Finding("MTPA025", "Undeclared package artifact was produced.", actual_names[extra].name))
    for extra in sorted(actual_symbol_names - expected_symbol_names):
        findings.append(Finding("MTPA026", "Undeclared symbol artifact was produced.", extra))

    repository_ids = {package_id.casefold() for package_id in declared}
    inspected_count = 0
    for expected_name, expected_id in expected_names.items():
        package = actual_names.get(expected_name)
        if package is None:
            continue
        inspected_count += 1
        findings.extend(
            inspect_archive(
                package,
                expected_version,
                expected_id,
                declared[expected_id],
                repository_ids,
                source=repository,
            )
        )

    if args.json:
        print(json.dumps({"status": "failed" if findings else "passed", "findings": [asdict(item) for item in findings]}, indent=2))
    elif findings:
        for finding in findings:
            print(f"[ERROR] {finding.code} {finding.artifact}: {finding.message}")
        print(f"\nInspected {inspected_count} declared package(s): {len(findings)} error(s).")
    else:
        print(f"[PASS] Inspected {inspected_count} declared package(s) and matching symbol artifacts.")

    return 1 if findings else 0


if __name__ == "__main__":
    raise SystemExit(main())
