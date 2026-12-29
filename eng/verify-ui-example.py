"""Pack the current Release build and exercise a renamed, package-only Ordering application."""

from __future__ import annotations

import argparse
import base64
import hashlib
import json
from pathlib import Path
from shutil import copytree
import subprocess
import sys
from tempfile import TemporaryDirectory
from xml.etree import ElementTree as ET
from zipfile import ZipFile

from stable_api import snapshot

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
            props.append(template.find("PropertyGroup/RequiresAspNetWebAssets"))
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
    customize(layout, "@inject IPageAccess Access", "@inject IPageAccess Access\n@inject NavigationManager Navigation")
    customize(layout, '@if (_canViewModules)',
              '<button type="button" data-api @onclick="OpenApi">API</button>@if (_canViewModules)')
    customize(layout, "@code {", '@code {\n    private void OpenApi() => Navigation.NavigateTo("swagger?trip=orders#api");')
    customize(work / HOST / "Program.cs", "app.UseMonica();", 'app.UsePathBase("/store");\napp.UseMonica();')
    return projects


def verify_boot_script(output: Path) -> None:
    manifest = json.loads((output / f"{HOST}.staticwebassets.endpoints.json").read_bytes())
    scripts = [item for item in manifest["Endpoints"]
               if item["Route"].startswith("_framework/blazor.web.") and item["Route"].endswith(".js")
               and item["AssetFile"].endswith(".js")]
    if not scripts or not all((output / "wwwroot" / item["AssetFile"]).stat().st_size for item in scripts):
        raise RuntimeError(f"Missing Blazor startup script in {output.name}")


def publish_application(work: Path, feed: Path) -> None:
    cache = subprocess.check_output(
        ["dotnet", "nuget", "locals", "global-packages", "--list", "--force-english-output"], text=True
    ).strip().split(": ", 1)[1]
    *libraries, host = copy_application(work)
    sdk = json.loads(subprocess.check_output(
        ["dotnet", "msbuild", host, "-nologo", "-getProperty:NETCoreSdkRuntimeIdentifier,BundledNETCoreAppPackageVersion"],
        cwd=work
    ))["Properties"]
    rid = sdk["NETCoreSdkRuntimeIdentifier"]
    runtime_packs = [Path(cache) / f"microsoft.{pack}.app.runtime.{rid}" / sdk["BundledNETCoreAppPackageVersion"]
                     for pack in ("netcore", "aspnetcore")]

    def restore(project: Path, *props: str, mixed: bool = False) -> None:
        sources = ["--source", feed, "--source", cache]
        if "-r" in props and not all(pack.is_dir() for pack in runtime_packs):
            # A framework-dependent solution build need not have cached the RID runtime packs.
            sources.extend(["--source", "https://api.nuget.org/v3/index.json"])
        run("dotnet", "restore", project, *sources, *props,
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

    for library in libraries:
        restore(library)
        run("dotnet", "pack", library, "--no-restore", "-c", "Release", "-o", feed,
            "-warnaserror", "-v:q", cwd=work)

    # Give every variant a fresh project directory, including obj and the NuGet-generated imports.
    def variant(name: str, *, entry: bool = False, explicit: bool = True) -> Path:
        folder = copytree(host.parent, work / f"source-{name}")
        project = folder / host.name
        if not explicit:
            customize(project, "<RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>", "")
        if entry:
            (folder / "Banner.razor").write_text('@page "/banner"\n<aside data-banner>Storefront</aside>', encoding="utf-8")
            (folder / "Banner.razor.css").write_text("aside { --storefront-banner: 1; }", encoding="utf-8")
            customize(folder / "Composition/ReferenceApplicationComposition.cs",
                      "options.AddPageAssembly(typeof(OrderingLayout).Assembly);",
                      "options.AddPageAssembly(typeof(OrderingLayout).Assembly);\n"
                      f"            options.AddPageAssembly(typeof({HOST}.Banner).Assembly);")
        return project

    # Web SDK test hosts can exercise server composition without shipping a browser entry point.
    test_host = variant("test", explicit=False)
    restore(test_host, "-p:IsTestProject=true")
    run("dotnet", "build", test_host, "--no-restore", "-c", "Release", "-p:IsTestProject=true",
        "-warnaserror", "-v:q", cwd=work)

    for invalid, props in [("missing", []), ("disabled", ["-p:RequiresAspNetWebAssets=false"])]:
        project = variant(invalid, entry=invalid == "disabled", explicit=False)
        restore(project, *props)
        result = subprocess.run(["dotnet", "build", project, "--no-restore", "-c", "Release", *props, "-v:q"],
                                cwd=work, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        if result.returncode == 0 or "MONICAUI001" not in result.stdout or "RequiresAspNetWebAssets" not in result.stdout:
            raise RuntimeError(f"Expected a Web asset diagnostic for {invalid}: {result.stdout}")
        print(f"Verified Web asset diagnostic ({invalid}).", flush=True)

    for name in ("published", "mixed", "self-contained"):
        mixed = name != "published"
        # With local Razor content the SDK enables the assets itself. RCL-only hosts opt in explicitly.
        project = variant(name, entry=name == "mixed", explicit=name != "mixed")
        props = ["-p:IncludeDiagnostics=true"] if mixed else []
        if name == "self-contained":
            props.extend(["-r", rid, "-p:SelfContained=true"])
        restore(project, *props, mixed=mixed)
        output = work / name
        run("dotnet", "publish", project, "--no-restore", "-c", "Release", *props,
            "-o", output, "-warnaserror", "-v:q", cwd=work)
        verify_boot_script(output)
        print(f"Verified {project.name} ({name} {' '.join(props)})", flush=True)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--api-snapshot", type=Path, help="Archive Stable library assets from the same packages")
    args = parser.parse_args()
    with TemporaryDirectory(prefix="ordering-") as directory:
        work = Path(directory).resolve()
        if work.is_relative_to(ROOT):
            raise RuntimeError("Use an external temporary directory to avoid importing repository build settings.")
        feed = work / "feed"
        pack_framework(work, feed)
        if args.api_snapshot:
            snapshot(feed, args.api_snapshot)
        publish_application(work, feed)
        run("node", ROOT / "eng/ui-smoke/orders.cjs", work / "published", work / "mixed",
            work / "self-contained", cwd=work)


if __name__ == "__main__":
    main()
