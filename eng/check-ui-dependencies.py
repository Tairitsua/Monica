"""Check UI ownership in source and in the restored dependency graph of every solution project."""

import json
import os
from pathlib import Path
import re
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]


# The restored graph includes transitive dependencies. Other workbenches can compose UI modules.
UI_LAYERS = {
    "Monica.UI.Host": set(),
    "Monica.AI.Assistant.UI": {"Monica.UI.Host", "Monica.UI.Content"},
    "Monica.Reference.UI": {"Monica.UI.Host", "Monica.UI.Primitives"},
    "Monica.UI.Primitives": set(),
    "Monica.UI.Content": set(),
    "Monica.UI.Console": {"Monica.UI.Host", "Monica.UI.Primitives"},
}
CLIENT_LIBRARIES = {"Monica.UI.Primitives", "Monica.UI.Content"}
PRESENTATION_HOSTS = {"Monica.Reference.Api", "Test.Monica.Reference.Api", "JobSchedulerMinimal"}
MARKDOWN_PROJECTS = {
    "Monica.UI.Content", "Monica.Markdown.UI", "Monica.WebApi.UI", "Monica.AI.Assistant.UI", "Monica.AI.UI",
    "Monica.Reference.Api", "Test.Monica.Reference.Api", "Test.Monica.UI",
}
SOURCE_EXTENSIONS = {".css", ".razor", ".cs", ".cshtml", ".html", ".js", ".mjs", ".ts"}
RETIRED_REFERENCE = re.compile(
    rb"\b(?:I?Mud[A-Z]\w*|AddMudServices)\b|(?i:mudblazor|--mud-|\.mud-|['\x22]mud-|_content/Monica\.UI/)"
)


def is_ui_project(name: str) -> bool:
    name = name.casefold()
    return name == "monica.ui" or name.startswith("monica.ui.") or (
        name.startswith("monica.") and name.endswith(".ui")
    )


def retired_library(name: str) -> bool:
    return name in {"mudblazor", "monica.ui"} or name.startswith("mudblazor.")


def uses_razor_sdk(root: ElementTree.Element) -> bool:
    sdk_names = root.get("Sdk", "").split(";") + [
        sdk.get("Name", "") for sdk in root.findall("Sdk")
    ] + [element.get("Sdk", "") for element in root.iter("Import")]
    return any(name.split("/", 1)[0].strip().casefold() == "microsoft.net.sdk.razor" for name in sdk_names)


def presentation_project(project: str) -> bool:
    return is_ui_project(project) or project.endswith(".UI") or project in PRESENTATION_HOSTS


def forbidden_dependencies(project: str, assets: dict) -> list[str]:
    allowed = {name.casefold() for name in UI_LAYERS.get(project, ())}
    constrained = project in UI_LAYERS or not presentation_project(project)
    forbidden = []
    for dependency in assets["libraries"]:
        name = dependency.rsplit("/", 1)[0].casefold()
        if retired_library(name) or (constrained and is_ui_project(name) and name not in allowed):
            forbidden.append(dependency)
        elif name in {"markdig", "monica.ui.content"} and project not in MARKDOWN_PROJECTS:
            forbidden.append(dependency)
        elif project in CLIENT_LIBRARIES and name.startswith("monica."):
            forbidden.append(dependency)
    if project in CLIENT_LIBRARIES:
        for framework in assets.get("project", {}).get("frameworks", {}).values():
            if "Microsoft.AspNetCore.App" in framework.get("frameworkReferences", {}):
                forbidden.append("Microsoft.AspNetCore.App")
    return sorted(set(forbidden))


def source_issues(project: Path, headless: bool) -> list[str]:
    failures = []
    for directory, folders, files in os.walk(ROOT / project.parent):
        folders[:] = [folder for folder in folders if folder.lower() not in {"bin", "obj", "node_modules"}]
        for filename in files:
            path = Path(directory, filename)
            if path.suffix.lower() not in SOURCE_EXTENSIONS:
                continue
            if headless and path.suffix.lower() == ".razor":
                failures.append(f"{project}: non-UI projects must not contain Razor files: {path.relative_to(ROOT)}")
            data = path.read_bytes()
            match = RETIRED_REFERENCE.search(data)
            if match:
                line = data.count(b"\n", 0, match.start()) + 1
                failures.append(f"{path.relative_to(ROOT)}:{line}: retired UI dependency {match[0].decode()}")
    return failures


def main() -> int:
    failures = []
    checked = 0
    for item in ElementTree.parse(ROOT / "Monica.slnx").iter("Project"):
        project = Path(item.attrib["Path"].replace("\\", "/"))
        if project.suffix != ".csproj":
            continue

        if retired_library(project.stem.casefold()):
            failures.append(f"{project}: retired UI project")
        definition = ElementTree.parse(ROOT / project).getroot()
        headless = not presentation_project(project.stem) and project.parts[0] != "tests"
        if headless and uses_razor_sdk(definition):
            failures.append(f"{project}: non-UI projects must not use the Razor SDK")
        for kind, label in (("PackageReference", "packages"), ("ProjectReference", "projects")):
            for reference in definition.iter(kind):
                target = reference.get("Include", "")
                name = target if kind == "PackageReference" else Path(target.replace("\\", "/")).stem
                if headless and (is_ui_project(name) or retired_library(name.casefold())):
                    failures.append(f"{project}: non-UI project references UI {label}: {target}")
                elif retired_library(name.casefold()):
                    failures.append(f"{project}: retired UI dependency {target}")
        failures.extend(source_issues(project, headless))

        assets = ROOT / project.parent / "obj" / "project.assets.json"
        if not assets.is_file():
            failures.append(f"{project}: missing restore output {assets}")
            continue
        checked += 1
        dependencies = forbidden_dependencies(project.stem, json.loads(assets.read_bytes()))
        if dependencies:
            failures.append(f"{project}: {', '.join(dependencies)}")
    if checked == 0:
        failures.append("No restored projects were checked.")
    for failure in failures:
        print(failure)
    print(f"Checked UI dependency boundaries for {checked} restored projects.")
    return int(bool(failures))


if __name__ == "__main__":
    raise SystemExit(main())
