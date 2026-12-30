from __future__ import annotations

import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile


ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("guide_bundle_profiles", ROOT / "scripts" / "build_framework_bundle.py")
assert SPEC is not None and SPEC.loader is not None
BUNDLE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(BUNDLE)


class GuideBundleProfileSelectionTests(unittest.TestCase):
    def test_bundle_manifest_covers_both_license_files_outside_the_skill_tree(self) -> None:
        work = ROOT / ".tmp"
        work.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=work) as output:
            self.assertEqual(0, BUNDLE.main([
                "build", "--tag", "v9.9.9-rc.1", "--rid", "linux-x64",
                "--output-dir", output, "--dotnet-sdk", "10.0.100", "--allow-dirty",
            ]))
            with ZipFile(next(Path(output).glob("*.zip"))) as archive:
                manifest = json.loads(archive.read("release-manifest.json"))
                hashes = {entry["relativePath"]: entry["sha256"] for entry in manifest["files"]}
                for name in ("LICENSE.txt", "TEMPLATE-OUTPUT-LICENSE.md"):
                    content = (ROOT / name).read_bytes()
                    self.assertEqual(content, archive.read(name))
                    self.assertEqual(BUNDLE.sha256_bytes(content), hashes[name])

    def test_release_notes_include_only_the_exact_tag_and_explicit_breaking_changes(self) -> None:
        with tempfile.TemporaryDirectory() as directory, patch.object(BUNDLE, "REPOSITORY_ROOT", Path(directory)):
            (Path(directory) / "CHANGELOG.md").write_text(
                "# Releases\n\n## [2.0.0] - Unreleased\n### Breaking Changes\n- New API\n"
                "## [1.0.0-rc.2] - Previous\n### Added\n- Old API\n",
                encoding="utf-8",
            )
            self.assertEqual({}, BUNDLE.release_notes("1.0.0-rc.20"))
            self.assertEqual({"releaseNotes": "### Added\n- Old API"}, BUNDLE.release_notes("1.0.0-rc.2"))
            self.assertEqual(
                {"releaseNotes": "### Breaking Changes\n- New API", "breakingChanges": True},
                BUNDLE.release_notes("2.0.0"),
            )

    def test_projection_preserves_canonical_profile_conditions(self) -> None:
        catalog = json.loads((ROOT / ".monica" / "agent-skill-catalog.json").read_text(encoding="utf-8"))

        projected = BUNDLE.workspace_projection(catalog)

        self.assertEqual(
            projected["profileSelections"],
            {name: profile["skills"] for name, profile in catalog["profiles"].items()},
        )
        application = projected["profileSelections"]["application"]
        self.assertIn("monica-application", application["required"])
        self.assertIn("monica-application-building-blocks", application["required"])
        self.assertIn("monica-application-unit-testing", application["required"])
        self.assertIn("monica-infra-execution", application["required"])
        for name in ("coordination", "messaging", "jobs", "ai", "devops"):
            self.assertIn(f"monica-infra-{name}", application["recommended"])
            self.assertNotIn(f"monica-infra-{name}", application["required"])
        self.assertNotIn("monica-infra-ui", application["required"])
        self.assertEqual(
            [{"capability": "ui", "skills": ["monica-application-ui"]}],
            application["conditional"],
        )

    def test_projection_keeps_required_dependencies_separate_from_recommendations(self) -> None:
        catalog = {
            "skills": {
                "base": {"role": "router", "dependencies": {"required": ["dependency"], "recommended": ["recommended"]}},
                "dependency": {"role": "capability", "dependencies": {"required": [], "recommended": []}},
                "recommended": {"role": "capability", "dependencies": {"required": [], "recommended": []}},
            },
            "profiles": {
                "application": {"skills": {"required": ["base"], "recommended": [], "conditional": []}},
            },
        }
        with tempfile.TemporaryDirectory(prefix="guide-profile-projection-") as temporary:
            skills = Path(temporary)
            for name in catalog["skills"]:
                root = skills / name
                root.mkdir()
                (root / "SKILL.md").write_text(f"---\nname: {name}\n---\n", encoding="utf-8")

            projected, _ = BUNDLE.project_catalog(catalog, skills)

        base = next(entry for entry in projected["skills"] if entry["name"] == "base")
        self.assertEqual(base["dependencies"], ["dependency"])
        self.assertEqual(projected["profileSelections"]["application"]["required"], ["base"])


if __name__ == "__main__":
    unittest.main()
