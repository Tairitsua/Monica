from __future__ import annotations

import errno
import importlib.util
import io
import json
import re
import shutil
import sys
import tempfile
import tracemalloc
import unittest
import zipfile
from contextlib import redirect_stdout
from datetime import datetime, timezone
from itertools import combinations
from pathlib import Path
from types import SimpleNamespace
from unittest import mock


REPOSITORY_ROOT = Path(__file__).resolve().parents[2]


def load_script(name: str):
    script_path = REPOSITORY_ROOT / "scripts" / f"{name}.py"
    spec = importlib.util.spec_from_file_location(name, script_path)
    assert spec and spec.loader
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


knowledge = load_script("check_knowledge_impact")
sync = load_script("sync_agent_skills")
validator = load_script("validate_agent_skills")
release = load_script("build_agent_skill_release")
installed_verifier = load_script("verify_installed_agent_skill")


class AgentSkillInfrastructureTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.catalog = json.loads(
            (REPOSITORY_ROOT / ".monica" / "agent-skill-catalog.json").read_text(
                encoding="utf-8"
            )
        )

    def test_catalog_manages_every_canonical_directory(self) -> None:
        directories = {
            path.name
            for path in (REPOSITORY_ROOT / "skills").iterdir()
            if path.is_dir()
        }
        self.assertEqual(directories, set(self.catalog["skills"]))
        self.assertTrue(all(name.startswith("monica-") for name in directories))

    def test_required_profile_lists_are_closed(self) -> None:
        for profile_name, profile in self.catalog["profiles"].items():
            declared = set(profile["skills"]["required"])
            closure = validator.required_closure(self.catalog["skills"], declared)
            self.assertEqual(
                declared,
                closure,
                f"{profile_name} omits {sorted(closure - declared)}",
            )

    def test_building_block_entrypoint_budget_counts_only_body_words(self) -> None:
        name = "monica-application-building-blocks"
        with tempfile.TemporaryDirectory() as temporary:
            entrypoint = Path(temporary) / "SKILL.md"
            for count in (600, 601):
                with self.subTest(body_words=count):
                    entrypoint.write_text(
                        f"---\nname: {name}\ndescription: Select a template.\n---\n\n" + "word " * count,
                        encoding="utf-8",
                    )
                    errors = validator.validate_skill_entrypoint_budget(name, entrypoint, published=False)
                    if count == 600:
                        self.assertEqual([], errors)
                    else:
                        self.assertEqual(1, len(errors))
                        self.assertIn("601 body words (limit 600)", errors[0])

    def test_building_block_budget_does_not_cap_other_application_skills(self) -> None:
        with tempfile.TemporaryDirectory() as temporary:
            entrypoint = Path(temporary) / "SKILL.md"
            entrypoint.write_text("word " * 601, encoding="utf-8")
            for name in ("monica-application", "monica-application-unit-testing", "monica-application-ui"):
                with self.subTest(skill=name):
                    self.assertEqual([], validator.validate_skill_entrypoint_budget(name, entrypoint, published=False))

    def test_direct_application_skill_installations_include_specification_router_without_cycles(self) -> None:
        granular_skills = {
            "monica-application-deployment",
            "monica-application-ui",
            "monica-application-building-blocks",
            "monica-application-unit-testing",
        }
        self.assertEqual([], validator.find_required_cycles(self.catalog["skills"]))
        for skill in granular_skills:
            closure = validator.required_closure(self.catalog["skills"], [skill])
            self.assertIn("monica-application", closure, skill)
        router_closure = validator.required_closure(self.catalog["skills"], ["monica-application"])
        self.assertFalse(router_closure & granular_skills)
        blocks = self.catalog["skills"]["monica-application-building-blocks"]["dependencies"]
        self.assertEqual(["monica-application"], blocks["required"])
        self.assertEqual(["monica-application-unit-testing"], blocks["recommended"])

    def test_profile_closure_uses_explicit_buckets_and_required_edges_only(self) -> None:
        framework = self.catalog["profiles"]["framework-contributor"]
        framework_default = validator.profile_selection_closure(
            self.catalog["skills"], framework
        )
        self.assertNotIn("monica-docs-authoring", framework_default)
        framework_recommended = validator.profile_selection_closure(
            self.catalog["skills"], framework, include_recommended=True
        )
        self.assertIn("monica-docs-authoring", framework_recommended)
        self.assertNotIn(
            "monica-application",
            framework_recommended,
            "skill-level recommendations must not recursively widen a profile",
        )

        application = self.catalog["profiles"]["application"]
        application_default = validator.profile_selection_closure(
            self.catalog["skills"], application
        )
        self.assertIn("monica-application", application_default)
        self.assertNotIn("monica-application-deployment", application_default)
        self.assertIn(
            "monica-application-deployment",
            validator.profile_selection_closure(self.catalog["skills"], application, include_recommended=True),
        )
        self.assertIn("monica-application-building-blocks", application_default)
        self.assertEqual(
            ["ui"], [entry["capability"] for entry in application["skills"]["conditional"]]
        )

        application_ui = validator.profile_selection_closure(
            self.catalog["skills"], application, capabilities=["ui"]
        )
        self.assertIn("monica-ui-development", application_ui)
        self.assertIn("monica-application-ui", application_ui)
        self.assertEqual(
            {"monica-application-ui", "monica-infra-ui", "monica-ui-components", "monica-ui-development",
             "monica-ui-localization", "monica-ui-audit"},
            application_ui - application_default,
        )
        self.assertIn("monica-application-unit-testing", application_default)
        self.assertIn("monica-infra-execution", application_default)
        self.assertTrue(application_default.isdisjoint(application["skills"]["recommended"]))
        self.assertNotIn("monica-development", application_ui)
        self.assertNotIn("monica-architecture", application_ui)
        self.assertNotIn("monica-infra-ui", application_default)
        self.assertNotIn("monica-application-ui", application_default)
        self.assertNotIn("monica-framework", application_ui)

    def test_troubleshooting_is_installed_without_forcing_optional_ui(self) -> None:
        skills = self.catalog["skills"]
        for profile_name, profile in self.catalog["profiles"].items():
            with self.subTest(profile=profile_name):
                selected = validator.profile_selection_closure(skills, profile)
                self.assertIn("monica-troubleshooting", selected)

        application = self.catalog["profiles"]["application"]
        backend = validator.profile_selection_closure(skills, application)
        with_ui = validator.profile_selection_closure(skills, application, capabilities=["ui"])
        self.assertNotIn("monica-infra-ui", backend)
        self.assertIn("monica-infra-ui", with_ui)
        self.assertNotIn("monica-architecture", with_ui)
        self.assertEqual(
            {"monica-troubleshooting"},
            validator.required_closure(skills, ["monica-troubleshooting"]),
            "Symptom routing must not install every optional capability it can diagnose.",
        )

    def test_troubleshooting_router_can_be_read_without_optional_skill_files(self) -> None:
        with tempfile.TemporaryDirectory(prefix="monica-troubleshooting-install-") as temporary:
            workspace = Path(temporary)
            installed = workspace / "skills" / "monica-troubleshooting"
            shutil.copytree(REPOSITORY_ROOT / "skills" / "monica-troubleshooting", installed)

            errors = validator.validate_reference_navigation(installed, workspace)

        self.assertEqual([], errors, "Optional capability routing must not leave broken Markdown links.")

    def test_all_installed_skill_links_resolve_for_every_profile_selection(self) -> None:
        skills = self.catalog["skills"]
        for profile_name, profile in self.catalog["profiles"].items():
            capabilities = [item["capability"] for item in profile["skills"]["conditional"]]
            selections = [
                subset for size in range(len(capabilities) + 1)
                for subset in combinations(capabilities, size)
            ]
            for recommended in (False, True):
                for active in selections:
                    with self.subTest(profile=profile_name, recommended=recommended, capabilities=active):
                        selected = validator.profile_selection_closure(
                            skills, profile, include_recommended=recommended, capabilities=active
                        )
                        with tempfile.TemporaryDirectory(prefix="monica-profile-links-") as temporary:
                            workspace = Path(temporary)
                            for skill in selected:
                                shutil.copytree(
                                    REPOSITORY_ROOT / skills[skill]["path"],
                                    workspace / "skills" / skill,
                                )
                            errors = [
                                error
                                for skill in selected
                                for error in validator.validate_reference_navigation(
                                    workspace / "skills" / skill, workspace
                                )
                            ]
                        self.assertEqual([], errors)

    def test_publication_paths_have_one_expected_knowledge_owner(self) -> None:
        owners = knowledge.catalog_owners(REPOSITORY_ROOT, self.catalog)
        boundaries = {
            "monica-infra-execution": [
                "src/Foundation/Monica.Core/Results/Models/Result.cs",
                "src/Foundation/Monica.Core/Execution/",
                "src/Application/Monica.Application/Invocation/",
                "src/Foundation/Monica.Core/Identity/CallerPrincipalResolver.cs",
                "src/Application/Monica.ApplicationModel/Models/OperationCatalog.cs",
                "src/Foundation/Monica.Core/ExceptionHandling/",
                "src/Application/Monica.ApplicationModel/Abstractions/IApplicationClient.cs",
                "src/Foundation/Monica.Core.UI/ExecutionPipeline/",
                "src/Foundation/Monica.Core.UI/Localization/ExecutionPipelineResource/en-US.json",
            ],
            "monica-infra-observability": [
                "src/Foundation/Monica.Core/ObservableInstance/",
                "src/Foundation/Monica.Core.UI/ObservableInstance/",
                "src/Foundation/Monica.Core.UI/wwwroot/js/observable-instance.js",
            ],
            "monica-infra-hosting": [
                "src/Foundation/Monica.Core.UI/SystemInfo/",
                "src/Foundation/Monica.Core.UI/ModuleSystem/",
                "src/Foundation/Monica.Core.UI/DependencyInjection/",
                "src/Application/Monica.ApplicationModel/Annotations/ApplicationRoleAttribute.cs",
            ],
            "monica-infra-coordination": [
                "src/Hosting/Monica.Locker/", "src/Hosting/Monica.StateStore/",
                "src/Hosting/Monica.ServiceDiscovery/", "src/Hosting/Monica.Locker.UI/",
            ],
            "monica-infra-persistence": [
                "src/Application/Monica.ApplicationModel/ChangeTracking/",
                "src/Application/Monica.ApplicationModel/Repository/Persistence/",
            ],
            "monica-infra-ui": [
                "src/UI/Monica.UI.Host/Hosting/CircuitPrincipalAccessor.cs",
                "src/UI/Monica.UI.Host/Authorization/MoAuthorize.razor",
                "src/UI/Monica.UI.Console/wwwroot/css/components/mo-navigation-search.css",
            ],
            "monica-infra-web": [
                "src/Foundation/Monica.Core/Authorization/",
                "src/Foundation/Monica.Core/Modules/ModuleAuthorization.cs",
                "src/Application/Monica.Application/FileDownload.cs",
                "src/Application/Monica.ApplicationModel/Annotations/BuildingBlockMetadataAttribute.cs",
                "src/Application/Monica.Authority/Authentication/Abstractions/IAccessTokenIssuer.cs",
                "src/Application/Monica.ApplicationModel/Annotations/CollectionResponseAttribute.cs",
                "src/Application/Monica.ApplicationModel/ModelQuery/", "src/Application/Monica.ModelQuery/",
                "src/Web/Monica.WebApi/ApplicationEndpoints/",
                "src/BuildingBlocks/Monica.BuildingBlocks/", "src/BuildingBlocks/Monica.BuildingBlocks.UI/",
            ],
            "monica-infra-devops": [
                "src/DevOps/Monica.DevOps/Git/",
                "src/DevOps/Monica.DevOps.UI/Modules/ModuleFileOpsUI.cs",
            ],
            "monica-ui-components": [
                "src/UI/Monica.UI.Console/Diff/",
                "src/UI/Monica.UI.Console/Shared/",
            ],
        }
        for expected, paths in boundaries.items():
            for path in paths:
                with self.subTest(path=path):
                    self.assertTrue((REPOSITORY_ROOT / path).exists())
                    source = path + "Example.cs" if path.endswith("/") else path
                    self.assertEqual({expected}, set(knowledge.assess_impacts([source], owners)))

    def test_bootstrap_prompt_manifest_has_one_universal_prompt_per_locale(self) -> None:
        bootstrap = json.loads(
            (
                REPOSITORY_ROOT
                / "skills"
                / "monica-guide"
                / "assets"
                / "bootstrap-prompts.json"
            ).read_text(encoding="utf-8")
        )
        schema_path = (
            REPOSITORY_ROOT
            / "skills"
            / "monica-guide"
            / "assets"
            / "bootstrap-prompts.schema.json"
        )
        validation = validator.Validation()
        validator.validate_bootstrap_prompts(
            validation,
            self.catalog,
            bootstrap,
            schema_path,
        )
        self.assertEqual([], validation.errors)
        self.assertEqual(
            {"en-US", "zh-CN"},
            {locale for locale, _ in validator.bootstrap_prompt_entries(bootstrap)},
        )
        self.assertNotIn("hosts", bootstrap)
        self.assertNotIn("goals", bootstrap)

    def test_bootstrap_prompt_manifest_rejects_fixed_host_or_init_path(self) -> None:
        bootstrap = json.loads(
            (
                REPOSITORY_ROOT
                / "skills"
                / "monica-guide"
                / "assets"
                / "bootstrap-prompts.json"
            ).read_text(encoding="utf-8")
        )
        prompt = bootstrap["locales"]["en-US"]
        prompt["prompt"] += " Run `init --profile application --agent codex` immediately."
        validation = validator.Validation()
        validator.validate_bootstrap_prompts(
            validation,
            self.catalog,
            bootstrap,
            REPOSITORY_ROOT
            / "skills"
            / "monica-guide"
            / "assets"
            / "bootstrap-prompts.schema.json",
        )
        self.assertTrue(
            any("must not select a host or concrete profile" in error for error in validation.errors),
            validation.errors,
        )

    def test_bootstrap_prompt_requires_the_project_pin_and_no_bundle_override(self) -> None:
        directory = REPOSITORY_ROOT / "skills" / "monica-guide" / "assets"
        for obsolete in ("--bundle", "$monica-guide configure", "$monica-guide init", "missing_pin"):
            with self.subTest(obsolete=obsolete):
                manifest = json.loads((directory / "bootstrap-prompts.json").read_text(encoding="utf-8"))
                entry = manifest["locales"]["en-US"]
                if obsolete == "missing_pin":
                    entry["prompt"] = entry["prompt"].replace('versions["Tairitsua.Monica"]', "version")
                else:
                    entry["prompt"] += f" {obsolete}"
                validation = validator.Validation()
                validator.validate_bootstrap_prompts(
                    validation, self.catalog, manifest, directory / "bootstrap-prompts.schema.json"
                )
                self.assertTrue(validation.errors)

    def test_bootstrap_prompt_manifest_requires_user_skill_directory_disclosure(self) -> None:
        bootstrap = json.loads(
            (
                REPOSITORY_ROOT
                / "skills"
                / "monica-guide"
                / "assets"
                / "bootstrap-prompts.json"
            ).read_text(encoding="utf-8")
        )
        prompt = bootstrap["locales"]["en-US"]
        prompt["prompt"] = prompt["prompt"].replace(
            "The installation stays inside this repository. ",
            "",
        )
        validation = validator.Validation()
        validator.validate_bootstrap_prompts(
            validation,
            self.catalog,
            bootstrap,
            REPOSITORY_ROOT
            / "skills"
            / "monica-guide"
            / "assets"
            / "bootstrap-prompts.schema.json",
        )
        self.assertTrue(
            any("toolbox safety or discovery guidance" in error for error in validation.errors),
            validation.errors,
        )

    def test_bootstrap_prompt_manifest_scopes_file_restrictions_after_installation(self) -> None:
        bootstrap = json.loads(
            (
                REPOSITORY_ROOT
                / "skills"
                / "monica-guide"
                / "assets"
                / "bootstrap-prompts.json"
            ).read_text(encoding="utf-8")
        )
        bootstrap["locales"]["en-US"]["prompt"] = bootstrap["locales"]["en-US"]["prompt"].replace(
            "After that installation, these restrictions apply until I choose an operation and approve its preview. ",
            "",
        )
        bootstrap["locales"]["zh-CN"]["prompt"] = bootstrap["locales"]["zh-CN"]["prompt"].replace(
            "完成这次安装后，",
            "",
        )
        validation = validator.Validation()
        validator.validate_bootstrap_prompts(
            validation,
            self.catalog,
            bootstrap,
            REPOSITORY_ROOT
            / "skills"
            / "monica-guide"
            / "assets"
            / "bootstrap-prompts.schema.json",
        )
        self.assertTrue(
            any("toolbox safety or discovery guidance" in error for error in validation.errors),
            validation.errors,
        )

    def test_source_registry_and_profile_minimums_are_global_and_authority_free(self) -> None:
        self.assertEqual(
            {"Tairitsua/Monica"},
            set(self.catalog["sourceRepositories"]),
        )
        self.assertEqual(
            {"monica"},
            {
                alias
                for entry in self.catalog["sourceRepositories"].values()
                for alias in entry["aliases"]
            },
        )
        application = self.catalog["profiles"]["application"]
        self.assertEqual([], application["sourceRequirements"])

        extension = self.catalog["profiles"]["extension-author"]["sourceRequirements"]
        self.assertEqual(
            [{
                "repository": "Tairitsua/Monica",
                "requirement": "conditional",
                "compatibility": "framework-version",
                "condition": "framework-internal-work",
            }],
            extension,
        )

        self.assertNotIn("docs-contributor", self.catalog["profiles"])
        self.assertNotIn("docs-contributor", self.catalog["managedInstructions"]["templates"])
        for profile in self.catalog["profiles"].values():
            for requirement in profile["sourceRequirements"]:
                self.assertNotIn("access", requirement)

    def test_managed_instruction_rules_are_switchable_and_route_source_lookup_through_guide(self) -> None:
        instructions = self.catalog["managedInstructions"]
        self.assertEqual(7, instructions["version"])
        for profile_name, template in instructions["templates"].items():
            rules = [rule["text"] for rule in template["rules"]]
            rule_ids = [rule["id"] for rule in template["rules"]]
            self.assertTrue(all(rule_ids), profile_name)
            self.assertEqual(len(rule_ids), len(set(rule_ids)), profile_name)
            joined = "\n".join(rules)
            self.assertIn("monica guide source resolve", joined, profile_name)
            self.assertIn("not write permission", joined, profile_name)
            contexts = {rule["context"]: rule["id"] for rule in template["rules"] if "context" in rule}
            self.assertEqual({"source-bindings": "resolve-pinned-source", "issue-policy": "issue-reporting-policy"}, contexts)
            self.assertEqual(1, sum(rule.get("context") == "source-bindings" for rule in template["rules"]))
            self.assertEqual(1, sum(rule.get("context") == "issue-policy" for rule in template["rules"]))

    def test_router_skill_references_exactly_match_catalog_routes(self) -> None:
        for skill_name, entry in self.catalog["skills"].items():
            if entry["role"] != "router":
                continue
            skill_file = REPOSITORY_ROOT / entry["path"] / "SKILL.md"
            references = {
                match.group(1)
                for match in validator.SKILL_REFERENCE_PATTERN.finditer(
                    skill_file.read_text(encoding="utf-8")
                )
                if match.group(1) in self.catalog["skills"]
                and match.group(1) != skill_name
            }
            self.assertEqual(
                set(entry["routes"]),
                references,
                f"{skill_name} router documentation and catalog routes differ",
            )

    def test_retired_alias_scan_allows_only_explicit_diagnostic_locations(self) -> None:
        alias = next(iter(self.catalog["aliases"]))
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            source = root / "AGENTS.md"
            source.write_text(f"Use `{alias}`.\n", encoding="utf-8")
            self.assertEqual(
                [f"AGENTS.md:1:{alias}"],
                validator.find_retired_alias_occurrences(root, [alias]),
            )
            self.assertEqual(
                [],
                validator.find_retired_alias_occurrences(
                    root,
                    [alias],
                    allowed_files=(source,),
                ),
            )

    def test_retired_alias_stream_preserves_boundaries_and_splitlines(self) -> None:
        alias = next(iter(self.catalog["aliases"]))
        suffix_alias = alias[-4:]
        aliases = [alias, suffix_alias]
        pattern = re.compile(
            rf"(?<![a-z0-9-])({'|'.join(map(re.escape, aliases))})(?![a-z0-9-])"
        )
        text = (
            f"{alias} {suffix_alias} x{alias} {alias}x {alias}-extra\r\n"
            f"-{alias} {alias}9 X{alias} {alias}X\r"
            + "".join(f"{alias}{separator}" for separator in
                      ["\n", "\v", "\f", "\x1c", "\x1d", "\x1e", "\x85", "\u2028", "\u2029"])
            + f"{alias} {suffix_alias}"
        )
        expected = [
            f"source.txt:{line_number}:{match.group(1)}"
            for line_number, line in enumerate(text.splitlines(), start=1)
            for match in pattern.finditer(line)
        ]
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            source = root / "source.txt"
            source.write_bytes(text.encode("utf-8"))
            for chunk_size in range(1, len(alias) * 2 + 2):
                with self.subTest(chunk_size=chunk_size), mock.patch.object(
                    validator, "SOURCE_SCAN_CHUNK_SIZE", chunk_size
                ), mock.patch.object(validator, "repository_source_files", return_value=[source]):
                    self.assertEqual(expected, validator.find_retired_alias_occurrences(root, aliases))

    def test_retired_alias_stream_replaces_invalid_utf8_and_checks_paths(self) -> None:
        alias = next(iter(self.catalog["aliases"]))
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            source = root / alias / "source.txt"
            source.parent.mkdir()
            source.write_bytes(b"\xff" + alias.encode("utf-8") + b"\r\n" + alias.encode("utf-8"))
            with mock.patch.object(validator, "SOURCE_SCAN_CHUNK_SIZE", 2), mock.patch.object(
                validator, "repository_source_files", return_value=[source]
            ):
                self.assertEqual(
                    [f"{alias}/source.txt:path:{alias}",
                     f"{alias}/source.txt:1:{alias}", f"{alias}/source.txt:2:{alias}"],
                    validator.find_retired_alias_occurrences(root, [alias]),
                )
                self.assertEqual([], validator.find_retired_alias_occurrences(
                    root, [alias], allowed_roots=(source.parent,)
                ))

    def test_retired_alias_scan_bounds_memory_for_one_giant_line(self) -> None:
        alias = next(iter(self.catalog["aliases"]))
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            source = root / "source.json"
            with source.open("wb") as output:
                for _ in range(64):
                    output.write(b"x" * validator.SOURCE_SCAN_CHUNK_SIZE)
                output.write(f" {alias}".encode("utf-8"))
            with mock.patch.object(validator, "repository_source_files", return_value=[source]), mock.patch.object(
                Path, "read_text", side_effect=AssertionError("source scanning must use bounded reads")
            ):
                tracemalloc.start()
                try:
                    occurrences = validator.find_retired_alias_occurrences(root, [alias])
                    _, peak = tracemalloc.get_traced_memory()
                finally:
                    tracemalloc.stop()
            self.assertEqual([f"source.json:1:{alias}"], occurrences)
            self.assertLess(peak, 2 * 1024 * 1024, "scan memory must not scale with line length")

    def test_required_dependency_graph_is_acyclic(self) -> None:
        self.assertEqual([], validator.find_required_cycles(self.catalog["skills"]))

    def test_release_and_validator_skill_tree_digests_match(self) -> None:
        self.assertEqual(
            validator.tree_digest(self.catalog),
            release.skill_tree_digest(release.skill_files(self.catalog)),
        )

    def test_file_manifest_digest_sorts_normalized_relative_paths(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            application = root / "skills" / "monica-application" / "SKILL.md"
            presentation = (
                root
                / "skills"
                / "monica-application-ui"
                / "SKILL.md"
            )
            application.parent.mkdir(parents=True)
            presentation.parent.mkdir(parents=True)
            application.write_bytes(b"application\n")
            presentation.write_bytes(b"presentation\n")

            paths = [application, presentation]
            self.assertEqual(application, sorted(paths)[0])
            expected_manifest = "".join(
                (
                    f"{release.sha256_bytes(path.read_bytes()).removeprefix('sha256:')}  "
                    f"{path.relative_to(root).as_posix()}\n"
                )
                for path in (presentation, application)
            )
            expected_digest = release.sha256_bytes(expected_manifest.encode("utf-8"))
            self.assertEqual(
                expected_digest,
                release.file_manifest_digest(paths, relative_to=root),
            )
            self.assertEqual(
                expected_digest,
                release.file_manifest_digest(list(reversed(paths)), relative_to=root),
            )

    def test_release_parity_rejects_invalid_aggregate_tree_digest(self) -> None:
        archived_files = {
            "skills/monica-application/SKILL.md": b"application\n",
            "skills/monica-application-ui/SKILL.md": b"presentation\n",
        }
        release_entry = {
            "skillDigests": {
                skill_name: release.digest_file_manifest(
                    [("SKILL.md", archived_files[f"skills/{skill_name}/SKILL.md"])]
                )
                for skill_name in (
                    "monica-application",
                    "monica-application-ui",
                )
            },
            "skillTreeDigest": release.digest_file_manifest(archived_files.items()),
        }
        release.verify_archived_skill_digests(archived_files, release_entry)

        release_entry["skillTreeDigest"] = "sha256:" + "0" * 64
        with self.assertRaisesRegex(release.ReleaseError, "Aggregate skill-tree digest"):
            release.verify_archived_skill_digests(archived_files, release_entry)

    def test_projection_diff_reports_missing_unexpected_and_changed(self) -> None:
        expected = {"a": "1", "b": "2"}
        actual = {"b": "3", "c": "4"}
        self.assertEqual(
            ["missing a", "unexpected c", "changed b"],
            sync._describe_diff(expected, actual),
        )

    def test_projection_recognizes_only_retired_managed_names(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            index = Path(directory) / "index.json"
            index.write_text(json.dumps({"releases": {
                "v1": {"skillDigests": {"monica-removed": "digest", "monica-current": "digest"}}
            }}), encoding="utf-8")
            catalog = {"skills": {"monica-current": {}}, "aliases": {"mo-alias": {}}}
            with mock.patch.object(sync, "INDEX_PATH", index):
                self.assertEqual({"monica-removed", "mo-alias"}, sync._load_retired_skills(catalog))

    def test_projection_write_preserves_external_content_and_removes_exact_aliases(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            canonical = root / "canonical" / "monica-alpha"
            canonical.mkdir(parents=True)
            (canonical / "SKILL.md").write_text("canonical\n", encoding="utf-8")
            skill_roots = {"monica-alpha": canonical}
            expected = sync.build_manifest(skill_roots)

            projection = root / "projection"
            (projection / "monica-alpha").mkdir(parents=True)
            (projection / "monica-alpha" / "SKILL.md").write_text(
                "stale\n", encoding="utf-8"
            )
            external_cache = projection / "external-skill" / "__pycache__" / "cache.pyc"
            external_cache.parent.mkdir(parents=True)
            external_cache.write_bytes(b"external-cache")
            external_file = projection / "external-settings.json"
            external_file.write_text("external\n", encoding="utf-8")
            reserved_file = projection / "monica-notes.txt"
            reserved_file.write_text("not a skill directory\n", encoding="utf-8")
            (projection / "mo-alpha").mkdir()
            personal_skill = projection / "monica-personal" / "state.json"
            personal_skill.parent.mkdir()
            personal_skill.write_text("user-owned\n", encoding="utf-8")

            sync.write_projections(
                skill_roots,
                expected,
                {"mo-alpha"},
                projection_paths=(projection,),
            )

            self.assertEqual("canonical\n", (projection / "monica-alpha" / "SKILL.md").read_text())
            self.assertEqual(b"external-cache", external_cache.read_bytes())
            self.assertEqual("external\n", external_file.read_text())
            self.assertEqual("not a skill directory\n", reserved_file.read_text())
            self.assertEqual("user-owned\n", personal_skill.read_text())
            self.assertFalse((projection / "mo-alpha").exists())

    def test_projection_check_ignores_external_trees_but_diagnoses_owned_drift(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            canonical = root / "canonical" / "monica-alpha"
            canonical.mkdir(parents=True)
            (canonical / "SKILL.md").write_text("canonical\n", encoding="utf-8")
            skill_roots = {"monica-alpha": canonical}
            expected = sync.build_manifest(skill_roots)
            projection = root / "projection"
            sync.write_projections(
                skill_roots,
                expected,
                {"mo-alpha"},
                projection_paths=(projection,),
            )

            external_cache = projection / "external-skill" / "__pycache__" / "cache.pyc"
            external_cache.parent.mkdir(parents=True)
            external_cache.write_bytes(b"ignored")
            (projection / "external-file").write_text("ignored\n", encoding="utf-8")
            self.assertTrue(
                sync.check_projections(
                    expected,
                    set(skill_roots),
                    {"mo-alpha"},
                    projection_paths=(projection,),
                )
            )

            (projection / "mo-alpha").mkdir()
            personal_cache = projection / "monica-personal" / "__pycache__" / "cache.pyc"
            personal_cache.parent.mkdir(parents=True)
            personal_cache.write_bytes(b"ignored")
            differences = sync._projection_differences(
                projection, expected, set(skill_roots), {"mo-alpha"}
            )
            self.assertIn("retired skill directory mo-alpha", differences)
            self.assertFalse(any("monica-personal" in item for item in differences))

            managed_cache = projection / "monica-alpha" / "__pycache__" / "cache.pyc"
            managed_cache.parent.mkdir()
            managed_cache.write_bytes(b"invalid")
            managed_differences = sync._projection_differences(
                projection, expected, set(skill_roots), {"mo-alpha"}
            )
            self.assertTrue(
                any("invalid managed skill directory monica-alpha" in item for item in managed_differences)
            )

    def test_projection_write_rolls_back_all_owned_directories_on_failure(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            skill_roots: dict[str, Path] = {}
            projection = root / "projection"
            projection.mkdir()
            for name in ("monica-alpha", "monica-beta"):
                canonical = root / "canonical" / name
                canonical.mkdir(parents=True)
                (canonical / "SKILL.md").write_text(f"new-{name}\n", encoding="utf-8")
                skill_roots[name] = canonical
                projected = projection / name
                projected.mkdir()
                (projected / "SKILL.md").write_text(f"old-{name}\n", encoding="utf-8")
            (projection / "mo-alpha").mkdir()
            external = projection / "external-skill" / "state.json"
            external.parent.mkdir()
            external.write_text("preserved\n", encoding="utf-8")

            real_replace = sync.os.replace

            def fail_second_install(source, destination):
                source_path = Path(source)
                if source_path.parent.name == "staging" and source_path.name == "monica-beta":
                    raise OSError("simulated replacement failure")
                return real_replace(source, destination)

            with mock.patch.object(sync.os, "replace", side_effect=fail_second_install):
                with self.assertRaises(sync.ProjectionError):
                    sync._replace_projection(projection, skill_roots, {"mo-alpha"})

            for name in skill_roots:
                self.assertEqual(
                    f"old-{name}\n",
                    (projection / name / "SKILL.md").read_text(encoding="utf-8"),
                )
            self.assertTrue((projection / "mo-alpha").is_dir())
            self.assertEqual("preserved\n", external.read_text(encoding="utf-8"))

    def test_projection_write_retries_transient_windows_sharing_failure(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            canonical = root / "canonical" / "monica-alpha"
            canonical.mkdir(parents=True)
            (canonical / "SKILL.md").write_text("new\n", encoding="utf-8")
            projection = root / "projection"
            (projection / "monica-alpha").mkdir(parents=True)
            (projection / "monica-alpha" / "SKILL.md").write_text("old\n", encoding="utf-8")
            real_replace = sync.os.replace
            attempts = 0

            def fail_once(source, destination):
                nonlocal attempts
                source_path = Path(source)
                if source_path.parent.name == "staging" and attempts == 0:
                    attempts += 1
                    raise PermissionError(errno.EACCES, "simulated sharing violation")
                return real_replace(source, destination)

            with mock.patch.object(sync.os, "replace", side_effect=fail_once):
                with mock.patch.object(sync.time, "sleep"):
                    sync._replace_projection(projection, {"monica-alpha": canonical}, set())

            self.assertEqual(1, attempts)
            self.assertEqual("new\n", (projection / "monica-alpha" / "SKILL.md").read_text(encoding="utf-8"))

    def test_release_index_materialization_is_immutable(self) -> None:
        base = {
            "$schema": "./schemas/agent-skill-index.schema.json",
            "schemaVersion": 2,
            "channels": {"stable": None, "preview": None},
            "versions": {},
            "releases": {},
        }
        release_index = release.materialized_index(
            base,
            version="1.2.3-rc.1",
            tag="v1.2.3-rc.1",
            commit="a" * 40,
            channel="preview",
            catalog_digest="sha256:" + "b" * 64,
            tree_digest="sha256:" + "c" * 64,
            skill_digests={"monica-guide": "sha256:" + "d" * 64},
            previous_tag=None,
            manifest_digest="sha256:" + "e" * 64,
            published_at="2026-08-05T00:00:00Z",
        )
        self.assertEqual("v1.2.3-rc.1", release_index["channels"]["preview"])
        self.assertIsNone(release_index["channels"]["stable"])
        self.assertEqual("a" * 40, release_index["releases"]["v1.2.3-rc.1"]["commit"])
        self.assertEqual(
            {"monica-guide": 1},
            release_index["releases"]["v1.2.3-rc.1"]["skillRevisions"],
        )
        self.assertEqual(
            {"monica-guide": "v1.2.3-rc.1"},
            release_index["releases"]["v1.2.3-rc.1"]["skillLastChangedIn"],
        )
        self.assertEqual(
            "https://github.com/Tairitsua/Monica/releases/download/v1.2.3-rc.1",
            release_index["releases"]["v1.2.3-rc.1"]["assetBaseUrl"],
        )
        self.assertEqual({}, base["releases"], "the checked-in base index must remain unchanged")

        merged = release.merge_verified_history(
            base,
            release_index,
            expected_previous_tag="v1.2.3-rc.1",
        )
        self.assertEqual(release_index, merged)

        rewritten = json.loads(json.dumps(release_index))
        rewritten["releases"]["v1.2.3-rc.1"]["commit"] = "e" * 40
        checked_with_history = json.loads(json.dumps(release_index))
        with self.assertRaises(release.ReleaseError):
            release.merge_verified_history(
                checked_with_history,
                rewritten,
                expected_previous_tag="v1.2.3-rc.1",
            )

        with self.assertRaises(release.ReleaseError):
            release.materialized_index(
                release_index,
                version="1.2.3-rc.1",
                tag="v1.2.3-rc.1",
                commit="d" * 40,
                channel="preview",
                catalog_digest="sha256:" + "b" * 64,
                tree_digest="sha256:" + "c" * 64,
                skill_digests={"monica-guide": "sha256:" + "d" * 64},
                previous_tag="v1.2.3-rc.1",
                manifest_digest="sha256:" + "e" * 64,
                published_at="2026-08-05T00:00:00Z",
            )

    def test_release_build_requires_published_index_to_match_checked_in_trust_anchor(self) -> None:
        empty_index = {
            "$schema": "./schemas/agent-skill-index.schema.json",
            "schemaVersion": 2,
            "channels": {"stable": None, "preview": None},
            "versions": {},
            "releases": {},
        }
        rc8_tag = "v1.0.0-rc.8"
        rc8_index = release.materialized_index(
            empty_index,
            version="1.0.0-rc.8",
            tag=rc8_tag,
            commit="8" * 40,
            channel="preview",
            catalog_digest="sha256:" + "a" * 64,
            tree_digest="sha256:" + "b" * 64,
            skill_digests={"monica-guide": "sha256:" + "c" * 64},
            previous_tag=None,
            manifest_digest="sha256:" + "d" * 64,
            published_at="2026-08-05T00:00:00Z",
        )
        published_rc8_index = {
            key: rc8_index[key]
            for key in reversed(rc8_index)
        }
        self.assertNotEqual(json.dumps(rc8_index), json.dumps(published_rc8_index))

        verified_rc8_index = release.verified_build_history(
            rc8_index,
            published_rc8_index,
            expected_previous_tag=rc8_tag,
        )
        rc12_tag = "v1.0.0-rc.12"
        rc12_index = release.materialized_index(
            verified_rc8_index,
            version="1.0.0-rc.12",
            tag=rc12_tag,
            commit="b" * 40,
            channel="preview",
            catalog_digest="sha256:" + "a" * 64,
            tree_digest="sha256:" + "b" * 64,
            skill_digests={"monica-guide": "sha256:" + "c" * 64},
            previous_tag=rc8_tag,
            manifest_digest="sha256:" + "e" * 64,
            published_at="2026-08-05T00:01:00Z",
        )
        release.validate_index_payload(rc12_index, label="rc12 release fixture")

        with self.assertRaisesRegex(
            release.ReleaseError,
            "trust anchor for channels, versions, releases",
        ):
            release.verified_build_history(
                rc8_index,
                rc12_index,
                expected_previous_tag=rc12_tag,
            )

    def test_skill_revisions_follow_one_global_sequential_release_lineage(self) -> None:
        base = {
            "$schema": "./schemas/agent-skill-index.schema.json",
            "schemaVersion": 2,
            "channels": {"stable": None, "preview": None},
            "versions": {},
            "releases": {},
        }

        def materialize(
            index: dict,
            *,
            version: str,
            digests: dict[str, str],
            previous_tag: str | None,
            published_at: str,
        ) -> dict:
            return release.materialized_index(
                index,
                version=version,
                tag=f"v{version}",
                commit=version[-1] * 40,
                channel=release.release_channel_for_version(version),
                catalog_digest="sha256:" + "a" * 64,
                tree_digest="sha256:" + "b" * 64,
                skill_digests=digests,
                previous_tag=previous_tag,
                manifest_digest="sha256:" + "c" * 64,
                published_at=published_at,
            )

        first_tag = "v2.0.0-rc.1"
        first = materialize(
            base,
            version="2.0.0-rc.1",
            digests={"monica-guide": "sha256:" + "1" * 64},
            previous_tag=None,
            published_at="2026-08-05T00:00:00Z",
        )
        second_tag = "v2.0.0"
        second = materialize(
            first,
            version="2.0.0",
            digests={
                "monica-guide": "sha256:" + "1" * 64,
                "monica-new": "sha256:" + "2" * 64,
            },
            previous_tag=first_tag,
            published_at="2026-08-05T00:01:00Z",
        )
        third_tag = "v2.1.0-rc.1"
        third = materialize(
            second,
            version="2.1.0-rc.1",
            digests={
                "monica-guide": "sha256:" + "3" * 64,
                "monica-new": "sha256:" + "2" * 64,
            },
            previous_tag=second_tag,
            published_at="2026-08-05T00:02:00Z",
        )

        self.assertEqual(
            {"monica-guide": 1, "monica-new": 1},
            second["releases"][second_tag]["skillRevisions"],
        )
        self.assertEqual(
            {"monica-guide": first_tag, "monica-new": second_tag},
            second["releases"][second_tag]["skillLastChangedIn"],
        )
        self.assertEqual(
            {"monica-guide": 2, "monica-new": 1},
            third["releases"][third_tag]["skillRevisions"],
        )
        self.assertEqual(
            {"monica-guide": third_tag, "monica-new": second_tag},
            third["releases"][third_tag]["skillLastChangedIn"],
        )
        release.validate_index_payload(third, label="sequential fixture")

        skipped_revision = json.loads(json.dumps(third))
        skipped_revision["releases"][third_tag]["skillRevisions"]["monica-guide"] = 3
        with self.assertRaises(release.ReleaseError):
            release.validate_index_payload(skipped_revision, label="skipped revision fixture")
        with self.assertRaises(installed_verifier.ReleaseContractError):
            installed_verifier.validate_revision_history(
                skipped_revision,
                label="installed verifier fixture",
            )

        mismatched_keys = json.loads(json.dumps(third))
        del mismatched_keys["releases"][third_tag]["skillRevisions"]["monica-new"]
        with self.assertRaises(release.ReleaseError):
            release.validate_index_payload(mismatched_keys, label="key mismatch fixture")

        with self.assertRaises(release.ReleaseError):
            materialize(
                third,
                version="2.1.0-rc.2",
                digests={"monica-guide": "sha256:" + "3" * 64},
                previous_tag=second_tag,
                published_at="2026-08-05T00:03:00Z",
            )
        with self.assertRaises(release.ReleaseError):
            materialize(
                third,
                version="2.1.0-rc.2",
                digests={"monica-guide": "sha256:" + "3" * 64},
                previous_tag=third_tag,
                published_at="2026-08-05T00:02:00Z",
            )
        with self.assertRaises(release.ReleaseError):
            release.merge_verified_history(
                base,
                third,
                expected_previous_tag=second_tag,
            )

    def test_installed_verifier_reports_malformed_manifest_revision_maps(self) -> None:
        tag = "v1.0.0"
        digest = "sha256:" + "d" * 64
        release_entry = {
            "publishedAt": "2026-08-05T00:00:00Z",
            "skillDigestAlgorithm": release.SKILL_DIGEST_ALGORITHM,
            "skillDigests": {"monica-guide": digest},
            "skillRevisions": {"monica-guide": 1},
            "skillLastChangedIn": {"monica-guide": tag},
        }
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            index_path = root / "index.json"
            manifest_path = root / "manifest.json"
            catalog_path = root / "catalog.json"
            index_path.write_text(
                json.dumps({"schemaVersion": 2, "releases": {tag: release_entry}}),
                encoding="utf-8",
            )
            manifest_path.write_text(
                json.dumps(
                    {
                        "schemaVersion": 2,
                        "fileManifestScope": "release-payload-except-index-v1",
                        "skillDigests": {"monica-guide": digest},
                        "skillRevisions": [],
                        "skillLastChangedIn": {"monica-guide": tag},
                    }
                ),
                encoding="utf-8",
            )
            catalog_path.write_text("{}", encoding="utf-8")
            args = SimpleNamespace(
                index=index_path,
                manifest=manifest_path,
                catalog=catalog_path,
                tag=tag,
                skill="monica-guide",
                path=root,
                json=True,
            )

            with self.assertRaises(installed_verifier.ReleaseContractError):
                installed_verifier.verify(args)
            output = io.StringIO()
            with mock.patch.object(installed_verifier, "parse_args", return_value=args):
                with redirect_stdout(output):
                    self.assertEqual(1, installed_verifier.main())
            result = json.loads(output.getvalue())
            self.assertFalse(result["ok"])
            self.assertIn("invalid skill revision metadata", result["error"])

    def test_manifest_digest_is_path_sensitive_and_deterministic(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            first = root / "first"
            second = root / "second"
            first.write_text("same", encoding="utf-8")
            second.write_text("same", encoding="utf-8")
            manifest = sync.build_manifest({"example": root})
            self.assertEqual(manifest, sync.build_manifest({"example": root}))
            self.assertNotEqual(manifest["example/first"], "")
            self.assertEqual(manifest["example/first"], manifest["example/second"])

    def test_release_catalog_and_index_bytes_match_archive_and_digests(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            staging = Path(temporary_directory)
            empty_index = staging / "empty-index.json"
            empty_index.write_text(
                json.dumps(
                    {
                        "$schema": "./schemas/agent-skill-index.schema.json",
                        "schemaVersion": 2,
                        "channels": {"stable": None, "preview": None},
                        "versions": {},
                        "releases": {},
                    }
                ),
                encoding="utf-8",
            )
            args = SimpleNamespace(
                version="9.9.9-rc.1",
                tag="v9.9.9-rc.1",
                commit="a" * 40,
                channel="preview",
                published_at="2026-08-05T00:00:00Z",
                previous_index=None,
                previous_tag=None,
            )
            with mock.patch.object(release, "INDEX_PATH", empty_index):
                release.build_payload(
                    staging,
                    args,
                    datetime(2026, 8, 5, tzinfo=timezone.utc),
                )
            index = json.loads((staging / "agent-skill-index.json").read_text(encoding="utf-8"))
            manifest = json.loads((staging / "agent-skill-manifest.json").read_text(encoding="utf-8"))
            self.assertEqual(2, index["schemaVersion"])
            self.assertEqual(2, manifest["schemaVersion"])
            catalog_bytes = (staging / "agent-skill-catalog.json").read_bytes()
            self.assertEqual(release.sha256_bytes(catalog_bytes), manifest["catalogDigest"])
            self.assertEqual(
                manifest["catalogDigest"],
                index["releases"]["v9.9.9-rc.1"]["catalogDigest"],
            )
            manifest_bytes = (staging / "agent-skill-manifest.json").read_bytes()
            self.assertEqual(
                release.sha256_bytes(manifest_bytes),
                index["releases"]["v9.9.9-rc.1"]["manifestDigest"],
            )
            self.assertEqual(
                manifest["skillDigests"],
                index["releases"]["v9.9.9-rc.1"]["skillDigests"],
            )
            self.assertEqual(
                manifest["skillRevisions"],
                index["releases"]["v9.9.9-rc.1"]["skillRevisions"],
            )
            self.assertEqual(
                manifest["skillLastChangedIn"],
                index["releases"]["v9.9.9-rc.1"]["skillLastChangedIn"],
            )
            self.assertEqual(
                set(manifest["skillDigests"]),
                set(manifest["skillRevisions"]),
            )
            self.assertEqual(
                set(manifest["skillDigests"]),
                set(manifest["skillLastChangedIn"]),
            )
            self.assertEqual(
                release.per_skill_digests(self.catalog),
                manifest["skillDigests"],
            )
            with zipfile.ZipFile(staging / "monica-agent-skills-v9.9.9-rc.1.zip") as archive:
                archive_paths = [
                    name for name in archive.namelist() if not name.endswith("/")
                ]
                self.assertEqual(
                    sorted(archive_paths, key=release.utf8_path_key),
                    archive_paths,
                )
                self.assertLess(
                    archive_paths.index(
                        "skills/monica-application-ui/SKILL.md"
                    ),
                    archive_paths.index("skills/monica-application/SKILL.md"),
                )
                self.assertEqual(catalog_bytes, archive.read(".monica/agent-skill-catalog.json"))
                for name in ("LICENSE.txt", "TEMPLATE-OUTPUT-LICENSE.md"):
                    content = (REPOSITORY_ROOT / name).read_bytes()
                    self.assertEqual(content, archive.read(name))
                    self.assertEqual(release.sha256_bytes(content), manifest["files"][name])
                self.assertEqual(
                    (staging / "agent-skill-index.json").read_bytes(),
                    archive.read(".monica/agent-skill-index.json"),
                )
                managed_tree = [
                    (path, archive.read(path))
                    for path in manifest["files"]
                    if path.startswith("skills/")
                ]
                self.assertEqual(
                    release.digest_file_manifest(managed_tree),
                    manifest["skillTreeDigest"],
                )
            verification = installed_verifier.verify(
                SimpleNamespace(
                    index=staging / "agent-skill-index.json",
                    manifest=staging / "agent-skill-manifest.json",
                    catalog=staging / "agent-skill-catalog.json",
                    tag="v9.9.9-rc.1",
                    skill="monica-guide",
                    path=REPOSITORY_ROOT / "skills" / "monica-guide",
                )
            )
            self.assertTrue(verification["ok"])
            self.assertEqual(
                manifest["skillDigests"]["monica-guide"],
                verification["skillDigest"],
            )
            self.assertEqual(1, verification["skillRevision"])
            self.assertEqual("v9.9.9-rc.1", verification["skillLastChangedIn"])
            application_verification = installed_verifier.verify(
                SimpleNamespace(
                    index=staging / "agent-skill-index.json",
                    manifest=staging / "agent-skill-manifest.json",
                    catalog=staging / "agent-skill-catalog.json",
                    tag="v9.9.9-rc.1",
                    skill="monica-application",
                    path=REPOSITORY_ROOT / "skills" / "monica-application",
                )
            )
            self.assertTrue(application_verification["ok"])
            self.assertEqual(
                manifest["skillDigests"]["monica-application"],
                application_verification["skillDigest"],
            )

    def test_release_inputs_support_full_semver_and_prerelease_channels(self) -> None:
        common = {
            "commit": "a" * 40,
            "published_at": "2026-08-05T00:00:00Z",
            "previous_index": None,
            "previous_tag": None,
            "output": REPOSITORY_ROOT / ".tmp" / "semver-contract-test",
        }
        stable = SimpleNamespace(
            **common,
            version="1.2.3+build-7",
            tag="v1.2.3+build-7",
            channel="stable",
        )
        release.validate_inputs(stable)
        stable_index = release.materialized_index(
            {
                "$schema": "./schemas/agent-skill-index.schema.json",
                "schemaVersion": 2,
                "channels": {"stable": None, "preview": None},
                "versions": {},
                "releases": {},
            },
            version=stable.version,
            tag=stable.tag,
            commit=stable.commit,
            channel=stable.channel,
            catalog_digest="sha256:" + "b" * 64,
            tree_digest="sha256:" + "c" * 64,
            skill_digests={"monica-guide": "sha256:" + "d" * 64},
            previous_tag=None,
            manifest_digest="sha256:" + "e" * 64,
            published_at=stable.published_at,
        )
        release.validate_index_payload(stable_index, label="build-metadata fixture")
        preview = SimpleNamespace(
            **common,
            version="1.2.3-rc.1+build-7",
            tag="v1.2.3-rc.1+build-7",
            channel="preview",
        )
        release.validate_inputs(preview)
        wrong_channel = SimpleNamespace(
            **common,
            version="1.2.3+build-7",
            tag="v1.2.3+build-7",
            channel="preview",
        )
        with self.assertRaises(release.ReleaseError):
            release.validate_inputs(wrong_channel)
        with self.assertRaises(release.ReleaseError):
            release.release_channel_for_version("01.2.3")


if __name__ == "__main__":
    unittest.main()
