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


def main() -> int:
    failures = []
    checked = 0
    for item in ElementTree.parse(ROOT / "Monica.slnx").iter("Project"):
        project = Path(item.attrib["Path"])
        is_runtime = project.parent.parent == Path(".") and project.stem.startswith("Monica.")
        is_test = project.parent.parent == Path("tests")
        if not (is_runtime or is_test) or project.stem.endswith(".UI"):
            continue
        # This suite verifies the executable reference application, including its presentation layer.
        if project.stem == "Test.Monica.Reference.Api":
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
    for failure in failures:
        print(failure)
    print(f"Checked UI dependency boundaries for {checked} restored projects.")
    return int(bool(failures))


if __name__ == "__main__":
    raise SystemExit(main())
