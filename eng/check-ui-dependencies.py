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
        is_test = project.parts[0] == "tests" and project.stem.startswith("Test.")
        is_ui_named = project.stem.casefold().endswith(".ui")
        if project.suffix != ".csproj" or not (is_src_project or is_root_library or is_test):
            continue

        if is_src_project:
            if project.is_relative_to("src/UI") or project.is_relative_to("src/Testing/Monica.Testing.UI"):
                continue
            definition = ElementTree.parse(ROOT / project).getroot()
            if is_ui_named or uses_razor_sdk(definition):
                failures.append(f"{project}: UI projects must be placed under src/UI")
            direct_ui_packages = sorted(
                reference.get("Include", "") for reference in definition.iter("PackageReference")
                if is_ui_library(reference.get("Include", ""))
            )
            if direct_ui_packages:
                failures.append(f"{project}: UI package references outside src/UI: {', '.join(direct_ui_packages)}")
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
