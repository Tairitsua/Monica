"""Pack the current Release build and exercise a renamed, package-only Ordering application."""

from __future__ import annotations

import base64
import hashlib
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
from xml.etree import ElementTree as ET
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "examples/Monica.ReferenceApplication/src"
VERSION = "1.0.0-local.ui"
UI = "Storefront.UI"
HOST = "Storefront.Api"
FORBIDDEN = {"monica.ui", "monica.ui.console", "monica.ui.content", "markdig", "mudblazor"}


def run(*command: str | Path, cwd: Path) -> None:
    subprocess.run(command, cwd=cwd, check=True)


def pack_framework(work: Path, feed: Path) -> None:
    projects = subprocess.check_output(
        [sys.executable, "eng/validate-package-tiers.py", "--list-public-projects"], text=True, cwd=ROOT
    ).splitlines()
    solution = ET.Element("Solution")
    for project in projects:
        ET.SubElement(solution, "Project", Path=(ROOT / project).as_posix())
    manifest = work / "Packages.slnx"
    ET.ElementTree(solution).write(manifest)
    run("dotnet", "pack", manifest, "-m", "-c", "Release", "--no-build", "--no-restore",
        "-o", feed, f"-p:Version={VERSION}", "-warnaserror", "-v:q", cwd=ROOT)
    names = {Path(project).stem for project in projects}
    for name in names:
        with ZipFile(feed / f"{name}.{VERSION}.nupkg") as package:
            spec = ET.fromstring(package.read(f"{name}.nuspec"))
            if name.lower() in {"monica.ui", "mudblazor"} or any("mudblazor" in item.lower() for item in package.namelist()):
                raise RuntimeError(f"{name} ships a retired UI package or asset")
            for dep in spec.findall(".//{*}dependency"):
                key = dep.get("id")
                if key.lower() == "monica.ui" or key.lower().startswith("mudblazor"):
                    raise RuntimeError(f"{name} still ships {key}")
                if key.startswith("Monica.") and (key not in names or dep.get("version") != VERSION):
                    raise RuntimeError(f"{name} has an unexpected internal dependency: {dep.attrib}")
    print(f"Verified dependencies for {len(names)} local framework packages.", flush=True)


def renamed(text: str) -> str:
    return text.replace("Monica.Reference.UI", UI).replace("Monica.Reference.Api", HOST)


def customize(file: Path, before: str, after: str) -> None:
    text = file.read_text(encoding="utf-8")
    if before not in text:
        raise ValueError(f"Missing customization point in {file.name}: {before}")
    file.write_text(text.replace(before, after), encoding="utf-8")


def copy_application(work: Path) -> list[Path]:
    # Keep the actual application contracts, roles, generators and registration order.
    projects = []
    for name in ("Platform.Protocol", "Domains.Ordering", "Roles.Ordering", "Roles.Ordering.Reporting",
                 "Monica.Reference.UI", "Monica.Reference.Api"):
        source = next(SOURCE.rglob(f"{name}.csproj"))
        folder = work / renamed(name)
        folder.mkdir()
        for path in source.parent.rglob("*"):
            relative = path.relative_to(source.parent)
            if {"obj", "bin", "Properties"}.intersection(relative.parts):
                continue
            if path.suffix == ".json" and relative.as_posix() != "appsettings.json" and relative.parts[0] != "Localization":
                continue
            if path.suffix not in {".cs", ".razor", ".css", ".json"} or path.name == "_Imports.razor":
                continue
            text = renamed(path.read_text(encoding="utf-8-sig"))
            if path.suffix == ".razor":
                # No repository imports or inferred global Razor usings.
                text = ("@using Microsoft.AspNetCore.Components\n@using Microsoft.AspNetCore.Components.Routing\n"
                        "@using Microsoft.AspNetCore.Components.Web\n@using Microsoft.Extensions.Localization\n"
                        f"@using {UI}.Localization\n" + text)
            output = folder / relative
            output.parent.mkdir(parents=True, exist_ok=True)
            output.write_text(text, encoding="utf-8")
        template = ET.parse(source).getroot()
        project = ET.Element("Project", Sdk=template.get("Sdk"))
        props = ET.SubElement(project, "PropertyGroup")
        for key, value in (("TargetFramework", "net10.0"), ("Version", VERSION),
                           ("Nullable", "enable"), ("ImplicitUsings", "enable")):
            ET.SubElement(props, key).text = value
        if name == "Platform.Protocol":
            ET.SubElement(props, "GenerateDocumentationFile").text = "true"
        if folder.name == HOST:
            ET.SubElement(props, "RequiresAspNetWebAssets").text = "true"
            # The standalone build defaults to Product. Opt into the same diagnostics code as the reference host.
            props.append(template.find("PropertyGroup/DefineConstants"))
        for group in template.findall("ItemGroup"):
            items = ET.SubElement(project, "ItemGroup", group.attrib)
            for item in group:
                if item.tag == "ProjectReference":
                    package = renamed(Path(item.get("Include").replace("\\", "/")).stem)
                    ref = ET.SubElement(items, "PackageReference", Include=package, Version=VERSION)
                    if item.get("OutputItemType") == "Analyzer":
                        ref.set("PrivateAssets", "all")
                else:
                    items.append(item)
        target = folder / f"{folder.name}.csproj"
        ET.indent(project)
        ET.ElementTree(project).write(target)
        projects.append(target)

    orders = work / UI / "Features/Orders"
    customize(work / UI / "wwwroot/ordering-palette.css", "#00695d", "#713b8e")
    customize(orders / "Pages/OrdersPage.razor", "<h1>", "<h1><span>Storefront</span> ")
    drawer = orders / "Components/OrderReviewDrawer.razor"
    customize(drawer, "@attributes=\"picker.Toggle\"",
              '@attributes="picker.Toggle" @onclick="Track" data-tracked="@_clicks"')
    customize(drawer, "@code {", "@code {\n    private int _clicks;\n    private void Track() => _clicks++;")
    layout = work / UI / "Layout/OrderingLayout.razor"
    customize(layout, "@inject IPageCatalog Pages", "@inject IPageCatalog Pages\n@inject NavigationManager Navigation")
    customize(layout, '<a href="module-system-dashboard">',
              '<button type="button" data-api @onclick="OpenApi">API</button><a href="module-system-dashboard">')
    customize(layout, "@code {", '@code {\n    private void OpenApi() => Navigation.NavigateTo("swagger/v1?trip=orders#api");')
    return projects


def publish_application(work: Path, feed: Path) -> None:
    cache = subprocess.check_output(
        ["dotnet", "nuget", "locals", "global-packages", "--list", "--force-english-output"], text=True
    ).strip().split(": ", 1)[1]
    projects = copy_application(work)
    host_project = next(p for p in projects if p.stem == HOST)
    profiles = [(project, False) for project in projects]
    profiles.append((host_project, True))
    for project, mixed in profiles:
        host = project == host_project
        props = ["-p:IncludeDiagnostics=true"] if mixed else []
        run("dotnet", "restore", project, "--source", feed, "--source", cache, *props,
            "--packages", work / "packages", "-warnaserror", "-v:q", cwd=work)
        assets = json.loads((project.parent / "obj/project.assets.json").read_bytes())
        for library, details in assets["libraries"].items():
            name, version = library.rsplit("/", 1)
            if (details["type"] != "package" or name.lower() in {"monica.ui", "mudblazor"} or
                    (not mixed and name.lower() in FORBIDDEN) or
                    (name.startswith("Monica.") and version != VERSION)):
                raise RuntimeError(f"Unexpected dependency in {project.name}: {library}")
            if version == VERSION:
                package = feed / f"{name}.{version}.nupkg"
                digest = base64.b64encode(hashlib.sha512(package.read_bytes()).digest()).decode("ascii")
                if details["sha512"] != digest:
                    raise RuntimeError(f"Different build of {library} restored from the machine cache")
        output = feed
        if host:
            output = work / ("mixed" if mixed else "published")
        run("dotnet", "publish" if host else "pack", project, "--no-restore", "-c", "Release", *props,
            "-o", output, "-warnaserror", "-v:q", cwd=work)
        print(f"Verified {project.name} ({output.name})", flush=True)

    # Leave diagnostics in the published graph but disable them at startup. The Web project's
    # isolated CSS must load without importing any of the inactive workbench bundles.
    (host_project.parent / "Banner.razor").write_text("<aside>Storefront</aside>", encoding="utf-8")
    (host_project.parent / "Banner.razor.css").write_text("aside { --storefront-banner: 1; }", encoding="utf-8")
    run("dotnet", "publish", host_project, "--no-restore", "-c", "Release", "-p:IncludeDiagnostics=true",
        "-o", work / "diagnostics-off", "-warnaserror", "-v:q", cwd=work)


def main() -> None:
    with TemporaryDirectory(prefix="ordering-") as directory:
        work = Path(directory).resolve()
        if work.is_relative_to(ROOT):
            raise RuntimeError("Use an external temporary directory to avoid importing repository build settings.")
        feed = work / "feed"
        pack_framework(work, feed)
        publish_application(work, feed)
        run("node", ROOT / "eng/ui-smoke/orders.cjs", work / "published", work / "mixed",
            work / "diagnostics-off", cwd=work)


if __name__ == "__main__":
    main()
