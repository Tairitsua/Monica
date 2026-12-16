"""Check the restored dependency graph of framework runtime libraries and their tests."""

import json
from pathlib import Path
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]


# Allowed UI dependencies in the restored graph, including transitive dependencies.
UI_LAYERS = {
    "Monica.UI.Host": set(),
    "Monica.Application.UI": {"Monica.UI.Host"},
    "Monica.Reference.UI": {"Monica.UI.Host", "Monica.Application.UI"},
    "Monica.UI.Primitives": set(),
    "Monica.UI.Content": set(),
    "Monica.UI.Console": {"Monica.UI.Host", "Monica.UI.Primitives"},
}
CLIENT_LIBRARIES = {"Monica.UI.Primitives", "Monica.UI.Content"}


def is_ui_project(name: str) -> bool:
    name = name.casefold()
    return name == "monica.ui" or name.startswith("monica.ui.") or (
        name.startswith("monica.") and name.endswith(".ui")
    )


def is_ui_library(name: str) -> bool:
    name = name.casefold()
    return (
        name == "mudblazor"
        or name.startswith("mudblazor.")
        or is_ui_project(name)
    )


def uses_razor_sdk(root: ElementTree.Element) -> bool:
    sdk_names = root.get("Sdk", "").split(";") + [
        sdk.get("Name", "") for sdk in root.findall("Sdk")
    ] + [element.get("Sdk", "") for element in root.iter("Import")]
    return any(name.split("/", 1)[0].strip().casefold() == "microsoft.net.sdk.razor" for name in sdk_names)


def forbidden_dependencies(project: str, assets: dict) -> list[str]:
    allowed = {name.casefold() for name in UI_LAYERS.get(project, ())}
    forbidden = []
    for dependency in assets["libraries"]:
        name = dependency.rsplit("/", 1)[0].casefold()
        if is_ui_library(name) and name not in allowed:
            forbidden.append(dependency)
        elif project in UI_LAYERS and project != "Monica.UI.Content" and name == "markdig":
            forbidden.append(dependency)
        elif project in CLIENT_LIBRARIES and name.startswith("monica."):
            forbidden.append(dependency)
    if project in CLIENT_LIBRARIES:
        for framework in assets.get("project", {}).get("frameworks", {}).values():
            if "Microsoft.AspNetCore.App" in framework.get("frameworkReferences", {}):
                forbidden.append("Microsoft.AspNetCore.App")
    return sorted(set(forbidden))


def main() -> int:
    failures = []
    checked = 0
    for item in ElementTree.parse(ROOT / "Monica.slnx").iter("Project"):
        project = Path(item.attrib["Path"].replace("\\", "/"))
        is_src_project = project.parts[0] == "src" or project.stem == "Monica.Reference.UI"
        is_root_library = project.parts[0].startswith("Monica.") and project.stem.startswith("Monica.")
        is_test = project.parts[0] == "tests"
        if project.suffix != ".csproj" or not (is_src_project or is_root_library or is_test):
            continue

        if is_test:
            # This suite verifies the executable reference application, including its presentation layer.
            if project.stem.endswith(".UI") or project.stem == "Test.Monica.Reference.Api":
                continue
        elif is_ui_project(project.stem):
            if project.stem not in UI_LAYERS:
                continue
        else:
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

        assets = ROOT / project.parent / "obj" / "project.assets.json"
        if not assets.is_file():
            failures.append(f"{project}: missing restore output {assets}")
            continue
        checked += 1
        dependencies = forbidden_dependencies(project.stem, json.loads(assets.read_bytes()))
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
