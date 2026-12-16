from __future__ import annotations

import importlib.util
import json
import sys
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from io import StringIO
from pathlib import Path
from unittest import mock


REPOSITORY = Path(__file__).resolve().parents[2]


def load_script(name: str, relative_path: str):
    spec = importlib.util.spec_from_file_location(name, REPOSITORY / relative_path)
    assert spec and spec.loader
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


tiers = load_script("validate_package_tiers", "eng/validate-package-tiers.py")
ui_dependencies = load_script("check_ui_dependencies", "eng/check-ui-dependencies.py")
module_naming = load_script("normalize_module_naming", "scripts/normalize_module_naming.py")


class ProjectDiscoveryTests(unittest.TestCase):
    def setUp(self) -> None:
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)

    def project(self, relative_path: str, *, sdk="Microsoft.NET.Sdk", packages=(),
                project_references=(), razor_files=(), libraries=()) -> str:
        path = self.root / relative_path
        path.parent.mkdir(parents=True, exist_ok=True)
        package_references = "".join(f'<PackageReference Include="{name}" />' for name in packages)
        references = "".join(f'<ProjectReference Include="{name}" />' for name in project_references)
        path.write_text(f'<Project Sdk="{sdk}"><ItemGroup>{package_references}{references}</ItemGroup></Project>',
                        encoding="utf-8")
        for relative_file in razor_files:
            razor = path.parent / relative_file
            razor.parent.mkdir(parents=True, exist_ok=True)
            razor.write_text("<p>Fixture</p>", encoding="utf-8")
        if libraries is not None:
            assets = path.parent / "obj" / "project.assets.json"
            assets.parent.mkdir(exist_ok=True)
            assets.write_text(json.dumps({"libraries": {name: {} for name in libraries}}), encoding="utf-8")
        return relative_path

    def solution(self, *projects: str) -> None:
        entries = "".join(f'<Project Path="{path}" />' for path in projects)
        (self.root / "Monica.slnx").write_text(f"<Solution>{entries}</Solution>", encoding="utf-8")

    def check_discovery_failure(self, message: str) -> None:
        output = StringIO()
        with mock.patch.object(tiers, "ROOT", self.root), redirect_stderr(output):
            with self.assertRaises(SystemExit) as error:
                tiers.discover_library_projects()
        self.assertEqual(1, error.exception.code)
        self.assertIn(message, output.getvalue())

    def check_ui_dependencies(self) -> tuple[int, str]:
        output = StringIO()
        with mock.patch.object(ui_dependencies, "ROOT", self.root), redirect_stdout(output):
            result = ui_dependencies.main()
        return result, output.getvalue()

    def test_office_contracts_reject_references_even_before_restore(self) -> None:
        path = self.root / "Monica.Office.Contracts.csproj"
        for kind, name in (
            ("ProjectReference", "Monica.Office.csproj"),
            ("ProjectReference", "Monica.StateStore.csproj"),
            ("PackageReference", "EPPlus"),
            ("PackageReference", "NPOI"),
            ("FrameworkReference", "Microsoft.AspNetCore.App"),
        ):
            with self.subTest(name=name), redirect_stderr(StringIO()), self.assertRaises(SystemExit):
                path.write_text(f'<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><{kind} Include="{name}" />'
                                '</ItemGroup></Project>', encoding="utf-8")
                tiers.read_project(path)

    def test_office_contracts_allow_inherited_build_tools_but_not_runtime_assets(self) -> None:
        path = self.root / self.project("Monica.Office.Contracts.csproj")
        target = {"BuildTool/1": {"type": "package", "build": {"build/tool.targets": {}}}}
        assets = {"targets": {"net10.0": target}, "project": {"frameworks": {"net10.0": {}}}}
        assets_path = self.root / "obj/project.assets.json"
        assets_path.write_text(json.dumps(assets), encoding="utf-8")
        self.assertEqual(("Monica.Office.Contracts", True), tiers.read_project(path))
        target["Other/1"] = {"type": "package", "runtime": {"lib/net10.0/Other.dll": {}}}
        assets_path.write_text(json.dumps(assets), encoding="utf-8")
        with redirect_stderr(StringIO()), self.assertRaises(SystemExit):
            tiers.read_project(path)

    def test_package_discovery_accepts_mixed_layout_and_excludes_non_framework_paths(self) -> None:
        included = [
            self.project("Monica.Root/Monica.Root.csproj"),
            self.project("src/Runtime/Monica.Core/Monica.Core.csproj"),
            self.project("src/BuildingBlocks/Monica.BuildingBlocks/Monica.BuildingBlocks.csproj"),
            self.project("src/Tooling/Monica.Generators/Monica.Generators.csproj"),
            self.project("src/UI/Monica.Workbench.UI/Monica.Workbench.UI.csproj"),
        ]
        excluded = [
            self.project(f"src/{name}/Monica.Excluded/Monica.Excluded.csproj")
            for name in ("bin", "obj", "tests", "examples", "benchmarks", "Monica.Docs")
        ]
        excluded.append(self.project("experiments/Monica.Experimental/Monica.Experimental.csproj"))
        self.solution(*included, *excluded)

        with mock.patch.object(tiers, "ROOT", self.root):
            discovered = tiers.discover_library_projects()
        self.assertEqual(sorted(included), [path.relative_to(self.root).as_posix() for path in discovered])

    def test_framework_project_cannot_reference_an_experiment_outside_the_catalog(self) -> None:
        experiment = self.project("experiments/Monica.Probe/Monica.Probe.csproj")
        library = self.project(
            "src/Tooling/Monica.Sample/Monica.Sample.csproj",
            project_references=(f"../../../{experiment}".replace("/", "\\"),),
        )
        self.solution(library, experiment)
        catalog = self.root / "package-tiers.json"
        catalog.write_text(json.dumps({
            "schemaVersion": 1,
            "dependencyPolicy": tiers.EXPECTED_DEPENDENCY_POLICY,
            "tiers": [
                {"id": tier, "packages": ["Monica.Sample"] if tier == "labs" else []}
                for tier in tiers.VALID_TIER_IDS
            ],
            "unpublishedProjects": [],
        }), encoding="utf-8")

        output = StringIO()
        with (
            mock.patch.multiple(tiers, ROOT=self.root.resolve(), CATALOG_PATH=catalog),
            mock.patch.object(sys, "argv", ["validate-package-tiers.py"]),
            redirect_stderr(output),
        ):
            with self.assertRaises(SystemExit) as error:
                tiers.main()
        self.assertEqual(1, error.exception.code)
        self.assertIn(f"{library} must not reference {experiment}", output.getvalue())

    def test_package_discovery_rejects_projects_missing_from_solution(self) -> None:
        self.project("src/Runtime/Monica.Orphan/Monica.Orphan.csproj")
        self.solution()
        self.check_discovery_failure("missing from Monica.slnx")

    def test_package_discovery_rejects_solution_libraries_missing_from_discovery(self) -> None:
        root = self.project("Monica.Root/Monica.Root.csproj")
        undiscovered = self.project("src/Runtime/UnexpectedDirectory/Monica.Missing.csproj")
        self.solution(root, undiscovered)
        self.check_discovery_failure("solution library projects missing from discovery")

    def test_package_discovery_rejects_empty_tree(self) -> None:
        self.solution()
        self.check_discovery_failure("no framework library projects were discovered")

    def test_ui_dependency_check_covers_all_solution_projects(self) -> None:
        self.solution(
            self.project("Monica.Root/Monica.Root.csproj"),
            self.project("src/Runtime/Monica.Core/Monica.Core.csproj"),
            self.project("src/Testing/Monica.Testing/Monica.Testing.csproj"),
            self.project("tests/Test.Monica.Hosting/Test.Monica.Hosting.csproj"),
            self.project("Monica.Root.UI/Monica.Root.UI.csproj"),
            self.project("src/DevOps/Monica.Workbench.UI/Monica.Workbench.UI.csproj",
                         sdk="Microsoft.NET.Sdk.Razor"),
            self.project("src/Testing/Monica.Testing.UI/Monica.Testing.UI.csproj"),
            self.project("experiments/Monica.Experimental/Monica.Experimental.csproj"),
            self.project("tests/Test.Monica.UI/Test.Monica.UI.csproj"),
            self.project("tests/Test.Monica.Reference.Api/Test.Monica.Reference.Api.csproj"),
            self.project("tests/Fixtures/Application.CircuitInvocation/Application.CircuitInvocation.csproj"),
        )

        result, output = self.check_ui_dependencies()
        self.assertEqual(0, result, output)
        self.assertIn("11 restored projects", output)

    def test_ui_dependency_check_rejects_razor_and_ui_dependencies_in_non_ui_projects(self) -> None:
        self.solution(
            self.project("src/Runtime/Monica.Razor/Monica.Razor.csproj", sdk="Microsoft.NET.Sdk.Razor"),
            self.project("src/UI/Monica.Misplaced/Monica.Misplaced.csproj", razor_files=("Pages/View.razor",)),
            self.project("src/Runtime/Monica.Direct/Monica.Direct.csproj", packages=("Monica.UI",)),
            self.project("src/Runtime/Monica.DirectProject/Monica.DirectProject.csproj",
                         project_references=("../../DevOps/Monica.Workbench.UI/Monica.Workbench.UI.csproj",)),
            self.project("src/Runtime/Monica.Transitive/Monica.Transitive.csproj", libraries=("Monica.UI/1.0",)),
            self.project("tests/Test.Monica.Hosting/Test.Monica.Hosting.csproj", libraries=("MudBlazor/1.0",)),
            self.project("tests/Fixtures/RuntimeFixture/RuntimeFixture.csproj", libraries=("Monica.Workbench.UI/1.0",)),
        )

        result, output = self.check_ui_dependencies()
        self.assertEqual(1, result)
        self.assertIn("Monica.Misplaced.csproj: non-UI projects must not contain Razor files", output)
        self.assertIn("Monica.Razor.csproj: non-UI projects must not use the Razor SDK", output)
        self.assertIn("Monica.Direct.csproj: non-UI project references UI packages: Monica.UI", output)
        self.assertIn("Monica.DirectProject.csproj: non-UI project references UI projects", output)
        self.assertIn("Monica.Transitive.csproj: Monica.UI/1.0", output)
        self.assertIn("Test.Monica.Hosting.csproj: MudBlazor/1.0", output)
        self.assertIn("RuntimeFixture.csproj: Monica.Workbench.UI/1.0", output)

    def test_ui_layers_allow_their_own_razor_files_and_expected_restored_graph(self) -> None:
        self.solution(*(
            self.project(f"src/UI/{name}/{name}.csproj", sdk="Microsoft.NET.Sdk.Razor",
                         razor_files=("View.razor",), libraries=libraries)
            for name, libraries in (
                ("Monica.UI.Host", ("Monica.Core/1",)),
                ("Monica.Reference.UI", ("Monica.Application.UI/1", "Monica.UI.Host/1", "Monica.UI.Primitives/1")),
                ("Monica.UI.Primitives", ("Microsoft.AspNetCore.Components.Web/10",)),
                ("Monica.UI.Content", ("Markdig/1",)),
                ("Monica.UI.Console", ("Monica.UI.Host/1", "Monica.UI.Primitives/1", "Monica.Core/1")),
            )
        ))
        result, output = self.check_ui_dependencies()
        self.assertEqual(0, result, output)
        self.assertIn("5 restored projects", output)

    def test_ui_layers_reject_transitive_dependencies_across_boundaries(self) -> None:
        for name, dependency in (
            ("Monica.UI.Host", "Monica.UI.Primitives"),
            ("Monica.UI.Host", "MudBlazor.Extensions"),
            ("Monica.Core.UI", "MudBlazor"),
            ("Monica.Core.UI", "Monica.UI"),
            ("Test.Monica.UI", "MudBlazor.Extensions"),
            ("Monica.Core.UI", "Markdig"),
            ("Monica.Core.UI", "Monica.UI.Content"),
            ("Monica.UI.Host", "Markdig"),
            ("Monica.UI.Content", "Monica.Core"),
            ("Monica.UI.Primitives", "Monica.UI.Host"),
            ("Monica.Application.UI", "Monica.UI.Primitives"),
            ("Monica.Reference.UI", "Monica.UI.Console"),
            ("Monica.UI.Console", "Monica.WebApi.UI"),
            ("Monica.UI.Console", "Monica.UI.Content"),
            ("Monica.UI.Console", "Markdig"),
            ("Monica.Core", "Monica.UI.Host"),
            ("Test.Monica.Core", "Monica.UI.Console"),
        ):
            with self.subTest(name=name, dependency=dependency):
                folder = "tests" if name.startswith("Test.") else "src/UI"
                self.solution(self.project(f"{folder}/{name}/{name}.csproj", libraries=(f"{dependency}/1",)))
                result, output = self.check_ui_dependencies()
                self.assertEqual(1, result)
                self.assertIn(f"{name}.csproj: {dependency}/1", output)

    def test_ui_projects_reject_retired_controls_styles_and_static_paths(self) -> None:
        project = self.project("src/UI/Monica.Feature.UI/Monica.Feature.UI.csproj", packages=("Monica.UI",))
        self.solution(project)
        directory = (self.root / project).parent
        for name, text in (
            ("Menu.razor", "<MudMenu />"),
            ("Item.cs", "public MudColor Role { get; }"),
            ("Menu.razor.css", "a { color: var(--mud-palette-text-primary) }"),
            ("Menu.js", "document.querySelector('.mud-dialog')"),
            ("Page.html", '<link rel="stylesheet" href="_content/Monica.UI/style.css">'),
        ):
            (directory / name).write_text(text, encoding="utf-8")
        (directory / "obj" / "Previous.cs").write_text("using MudBlazor;", encoding="utf-8")

        result, output = self.check_ui_dependencies()
        self.assertEqual(1, result)
        self.assertIn("Monica.Feature.UI.csproj: retired UI dependency Monica.UI", output)
        for match in ("MudMenu", "MudColor", "--mud-", ".mud-", "_content/Monica.UI/"):
            self.assertIn(f":1: retired UI dependency {match}", output)
        self.assertNotIn("Previous.cs", output)

    def test_ui_dependency_check_rejects_reintroduced_legacy_project(self) -> None:
        self.solution(self.project("src/UI/Monica.UI/Monica.UI.csproj"))
        result, output = self.check_ui_dependencies()
        self.assertEqual(1, result)
        self.assertIn("Monica.UI.csproj: retired UI project", output)

    def test_partial_restore_does_not_certify_the_solution(self) -> None:
        self.solution(
            self.project("src/UI/Monica.UI.Host/Monica.UI.Host.csproj"),
            self.project("examples/App/App.csproj", libraries=None),
        )
        result, output = self.check_ui_dependencies()
        self.assertEqual(1, result)
        self.assertIn("App.csproj: missing restore output", output)

    def test_browser_libraries_reject_implicit_server_framework_references(self) -> None:
        assets = {"libraries": {}, "project": {"frameworks": {
            "net10.0": {"frameworkReferences": {"Microsoft.AspNetCore.App": {}}}
        }}}
        for name in ("Monica.UI.Content", "Monica.UI.Primitives"):
            self.assertEqual(["Microsoft.AspNetCore.App"], ui_dependencies.forbidden_dependencies(name, assets))

    def test_ui_dependency_check_rejects_zero_checked_projects(self) -> None:
        self.solution(self.project("src/UI/Monica.UI.Console/Monica.UI.Console.csproj", libraries=None))

        result, output = self.check_ui_dependencies()
        self.assertEqual(1, result)
        self.assertIn("No restored projects were checked", output)

    def test_module_naming_discovers_root_and_src_project_directories(self) -> None:
        paths = ["Monica.Root", "Monica.Root/Legacy", "src/Runtime/Monica.Core", "src/UI/Monica.UI.Console"]
        for relative_path in (*paths, "src/Runtime/obj/Monica.Generated", "experiments/Monica.Experimental"):
            (self.root / relative_path / "Modules").mkdir(parents=True)

        actual = module_naming.find_monica_projects(self.root)
        self.assertEqual(set(paths), {path.relative_to(self.root).as_posix() for path in actual})


if __name__ == "__main__":
    unittest.main()
