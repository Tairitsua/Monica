"""Check the restored dependency graph of framework runtime libraries and their tests."""

import json
from pathlib import Path
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]


def is_ui_library(name: str) -> bool:
    name = name.casefold()
    return (
        name == "mudblazor"
        or name.startswith("mudblazor.")
        or name == "monica.ui"
        or name.startswith("monica.ui.")
        or (name.startswith("monica.") and name.endswith(".ui"))
    )


def uses_razor_sdk(root: ElementTree.Element) -> bool:
    sdk_names = root.get("Sdk", "").split(";") + [
        sdk.get("Name", "") for sdk in root.findall("Sdk")
    ] + [element.get("Sdk", "") for element in root.iter("Import")]
    return any(name.split("/", 1)[0].strip().casefold() == "microsoft.net.sdk.razor" for name in sdk_names)


def main() -> int:
    failures = []
    checked = 0
    for item in ElementTree.parse(ROOT / "Monica.slnx").iter("Project"):
        project = Path(item.attrib["Path"].replace("\\", "/"))
        is_src_project = project.parts[0] == "src"
        is_root_library = project.parts[0].startswith("Monica.") and project.stem.startswith("Monica.")
        is_test = project.parts[0] == "tests"
        is_ui_named = project.stem.casefold() == "monica.ui" or project.stem.casefold().endswith(".ui")
        if project.suffix != ".csproj" or not (is_src_project or is_root_library or is_test):
            continue

        if is_src_project or is_root_library:
            # UI project names, not their pillar directories, define the presentation boundary.
            if is_ui_named and project.stem.casefold().startswith("monica."):
                continue
            definition = ElementTree.parse(ROOT / project).getroot()
            if uses_razor_sdk(definition):
                failures.append(f"{project}: non-UI projects must not use the Razor SDK")
            razor_files = sorted(
                path.relative_to(ROOT) for path in (ROOT / project.parent).rglob("*.razor")
                if not any(part.casefold() in ("bin", "obj") for part in path.relative_to(ROOT / project.parent).parts)
            )
            if razor_files:
                failures.append(f"{project}: non-UI projects must not contain Razor files: {', '.join(str(path) for path in razor_files)}")
            direct_ui_packages = sorted(
                reference.get("Include", "") for reference in definition.iter("PackageReference")
                if is_ui_library(reference.get("Include", ""))
            )
            if direct_ui_packages:
                failures.append(f"{project}: non-UI project references UI packages: {', '.join(direct_ui_packages)}")
            direct_ui_projects = sorted(
                reference.get("Include", "") for reference in definition.iter("ProjectReference")
                if is_ui_library(Path(reference.get("Include", "").replace("\\", "/")).stem)
            )
            if direct_ui_projects:
                failures.append(f"{project}: non-UI project references UI projects: {', '.join(direct_ui_projects)}")
        elif is_ui_named:
            continue

        # This suite verifies the executable reference application, including its presentation layer.
        if is_test and project.stem == "Test.Monica.Reference.Api":
            continue
        assets = ROOT / project.parent / "obj" / "project.assets.json"
        if not assets.is_file():
            failures.append(f"{project}: missing restore output {assets}")
            continue
        checked += 1
        libraries = json.loads(assets.read_bytes())["libraries"]
        dependencies = sorted(name for name in libraries if is_ui_library(name.rsplit("/", 1)[0]))
        if dependencies:
            failures.append(f"{project}: {', '.join(dependencies)}")
    if checked == 0:
        failures.append("No restored runtime or non-UI test projects were checked.")
    for failure in failures:
        print(failure)
    print(f"Checked UI dependency boundaries for {checked} restored projects.")
    return int(bool(failures))


if __name__ == "__main__":
    raise SystemExit(main())
