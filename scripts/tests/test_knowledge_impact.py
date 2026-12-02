from __future__ import annotations

import importlib.util
import json
import subprocess
import sys
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from io import StringIO
from pathlib import Path


REPOSITORY_ROOT = Path(__file__).resolve().parents[2]
SCRIPT_PATH = REPOSITORY_ROOT / "scripts" / "check_knowledge_impact.py"
SPEC = importlib.util.spec_from_file_location("check_knowledge_impact", SCRIPT_PATH)
assert SPEC and SPEC.loader
checker = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = checker
SPEC.loader.exec_module(checker)


class KnowledgeImpactTests(unittest.TestCase):
    def test_specific_source_path_wins_and_equal_prefixes_share_ownership(self) -> None:
        owners = (
            checker.KnowledgeOwner("hosting", "skills/hosting", ("Monica.Framework",)),
            checker.KnowledgeOwner("jobs", "skills/jobs", ("Monica.Framework/Seeder",)),
            checker.KnowledgeOwner("seeding", "skills/seeding", ("Monica.Framework/Seeder",)),
        )
        impacts = checker.assess_impacts(
            ["Monica.Framework/Seeder/SeedRunner.cs", "Monica.Framework/Other.cs"], owners
        )

        self.assertEqual(("Monica.Framework/Other.cs",), impacts["hosting"].source_changes)
        self.assertEqual(
            ("Monica.Framework/Seeder/SeedRunner.cs",), impacts["jobs"].source_changes
        )
        self.assertEqual(impacts["jobs"].source_changes, impacts["seeding"].source_changes)

    def test_knowledge_requires_entrypoint_or_reference_in_matching_owner(self) -> None:
        owners = (
            checker.KnowledgeOwner("persistence", "skills/persistence", ("Monica.Repository",)),
        )
        source = "Monica.Repository/Modules/ModuleRepository.cs"
        metadata = "skills/persistence/agents/openai.yaml"
        other = "skills/hosting/SKILL.md"

        impact = checker.assess_impacts([source, metadata, other], owners)["persistence"]
        self.assertEqual((), impact.knowledge_changes)

        impact = checker.assess_impacts(
            [source, "skills/persistence/references/usage.md"], owners
        )["persistence"]
        self.assertEqual(("skills/persistence/references/usage.md",), impact.knowledge_changes)

    def test_cli_requires_update_or_explicit_reason(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            catalog_path = root / checker.CATALOG_PATH
            catalog_path.parent.mkdir(parents=True)
            catalog_path.write_text(
                json.dumps(
                    {
                        "skills": {
                            "monica-infra-persistence": {
                                "path": "skills/monica-infra-persistence",
                                "publication": {"sourcePaths": ["Monica.Repository"]},
                            }
                        }
                    }
                ),
                encoding="utf-8",
            )
            source = "Monica.Repository/Persistence/Save.cs"
            with redirect_stdout(StringIO()), redirect_stderr(StringIO()) as errors:
                self.assertEqual(1, checker.main(["--paths", source], root=root))
            self.assertIn("monica-infra-persistence", errors.getvalue())

            output = StringIO()
            with redirect_stdout(output), redirect_stderr(StringIO()):
                self.assertEqual(
                    0,
                    checker.main(
                        ["--paths", source, "--no-impact", "Internal refactor; public save semantics unchanged."],
                        root=root,
                    ),
                )
            self.assertIn("[no-impact] Internal refactor", output.getvalue())

            with redirect_stdout(StringIO()), redirect_stderr(StringIO()):
                self.assertEqual(
                    0,
                    checker.main(
                        ["--paths", source, "skills/monica-infra-persistence/SKILL.md"], root=root
                    ),
                )

    def test_base_includes_tracked_worktree_and_untracked_files(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)

            def git(*arguments: str) -> None:
                subprocess.run(
                    ["git", "-C", str(root), *arguments],
                    check=True,
                    capture_output=True,
                )

            git("init", "-q")
            git("config", "user.name", "Guide Test")
            git("config", "user.email", "guide@example.test")
            (root / "Monica.Repository").mkdir()
            tracked = root / "Monica.Repository" / "Context.cs"
            tracked.write_text("old\n", encoding="utf-8")
            git("add", ".")
            git("commit", "-qm", "initial")

            tracked.write_text("new\n", encoding="utf-8")
            untracked = root / "Monica.Repository" / "New.cs"
            untracked.write_text("new\n", encoding="utf-8")

            self.assertEqual(
                ("Monica.Repository/Context.cs", "Monica.Repository/New.cs"),
                checker.changed_paths_from_git(root, "HEAD"),
            )

    def test_base_reports_net_word_delta_and_warns_on_large_growth(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)

            def git(*arguments: str) -> None:
                subprocess.run(
                    ["git", "-C", str(root), *arguments],
                    check=True,
                    capture_output=True,
                )

            git("init", "-q")
            git("config", "user.name", "Guide Test")
            git("config", "user.email", "guide@example.test")
            catalog_path = root / checker.CATALOG_PATH
            catalog_path.parent.mkdir(parents=True)
            catalog_path.write_text(
                json.dumps(
                    {
                        "skills": {
                            "monica-infra-persistence": {
                                "path": "skills/monica-infra-persistence",
                                "publication": {"sourcePaths": ["Monica.Repository"]},
                            }
                        }
                    }
                ),
                encoding="utf-8",
            )
            (root / "Monica.Repository").mkdir()
            (root / "Monica.Repository" / "Save.cs").write_text("old\n", encoding="utf-8")
            ref_path = root / "skills/monica-infra-persistence/references/usage.md"
            ref_path.parent.mkdir(parents=True)
            ref_path.write_text("# Usage\n\nInitial guidance.\n", encoding="utf-8")
            git("add", ".")
            git("commit", "-qm", "initial")

            (root / "Monica.Repository" / "Save.cs").write_text("new\n", encoding="utf-8")
            added = " ".join(["extra"] * (checker.KNOWLEDGE_GROWTH_WARNING_WORDS + 5))
            ref_path.write_text(f"# Usage\n\nInitial guidance.\n\n{added}\n", encoding="utf-8")

            output = StringIO()
            with redirect_stdout(output), redirect_stderr(StringIO()):
                self.assertEqual(0, checker.main(["--base", "HEAD"], root=root))
            text = output.getvalue()
            self.assertIn("net +85 words", text)
            self.assertIn("[warn] skills/monica-infra-persistence/references/usage.md", text)


            # A pure skill update still reports growth, including skills with no source ownership.
            git("restore", "Monica.Repository/Save.cs")
            extra_ref = root / "skills/monica-ui-development/references/guide.md"
            extra_ref.parent.mkdir(parents=True)
            extra_ref.write_text("Short guidance.", encoding="utf-8")
            ref_path.unlink()
            output = StringIO()
            with redirect_stdout(output), redirect_stderr(StringIO()):
                self.assertEqual(0, checker.main(["--base", "HEAD"], root=root))
            self.assertIn("guide.md (net +2 words: 0 -> 2)", output.getvalue())
            self.assertIn("usage.md (net -4 words: 4 -> 0)", output.getvalue())
            self.assertIn("No catalog-owned infrastructure source paths changed", output.getvalue())

    def test_catalog_split_checks_surviving_files_and_accepts_reassignment(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            def git(*args: str) -> None:
                subprocess.run(["git", "-C", str(root), *args], capture_output=True, check=True)

            git("init", "-q")
            catalog = root / checker.CATALOG_PATH
            catalog.parent.mkdir()
            original = {"path": "skills/host", "publication": {"sourcePaths": ["UI"]}}
            split = {"path": "skills/components", "publication": {"sourcePaths": ["UI/Shared"]}}
            catalog.write_text(json.dumps({"skills": {"host": original}}), encoding="utf-8")
            for name in ["Shared/widget.cs", "wwwroot/widget.css", "obsolete.cs"]:
                file = root / "UI" / name
                file.parent.mkdir(parents=True, exist_ok=True)
                file.write_text("content", encoding="utf-8")
            git("add", ".")
            git("-c", "user.name=Tester", "-c", "user.email=test@example.org", "commit", "-qm", "base")
            (root / "UI/obsolete.cs").unlink()
            catalog.write_text(json.dumps({"skills": {"components": split}}), encoding="utf-8")
            output = StringIO()
            with redirect_stdout(output), redirect_stderr(StringIO()):
                self.assertEqual(1, checker.main(["--base", "HEAD"], root=root))
            self.assertIn("Previously owned source has no publication owner: UI/wwwroot/widget.css", output.getvalue())
            self.assertNotIn("no publication owner: UI/obsolete.cs", output.getvalue())
            split["publication"]["sourcePaths"].append("UI/wwwroot")
            catalog.write_text(json.dumps({"skills": {"components": split}}), encoding="utf-8")
            with redirect_stdout(StringIO()), redirect_stderr(StringIO()):
                self.assertEqual(0, checker.main(["--base", "HEAD"], root=root))


if __name__ == "__main__":
    unittest.main()
