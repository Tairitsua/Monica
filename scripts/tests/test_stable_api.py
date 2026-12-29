"""Release and comparison contracts for the Stable API snapshot."""

import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from eng import stable_api


class StableApiTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.target = self.root / "current.zip"
        self.catalog = self.root / "tiers.json"
        self.catalog.write_text(json.dumps({"tiers": [
            {"id": "stable", "packages": ["Monica.Core", "Monica.Templates", "Monica.Generators"]},
            {"id": "labs", "packages": ["Monica.Core.UI"]},
        ]}), encoding="utf-8")
        catalog = patch.object(stable_api, "CATALOG", self.catalog)
        catalog.start()
        self.addCleanup(catalog.stop)
        self.pack("Monica.Generators", "analyzers/dotnet/cs/Monica.Generators.dll")
        self.pack("Monica.Templates", "content/code.cs")

    def pack(self, package, *assets, version="1.0.0"):
        with ZipFile(self.root / f"{package}.{version}.nupkg", "w") as archive:
            for path in assets:
                archive.writestr(path, b"fixture")

    def test_only_stable_library_assets_are_archived(self):
        self.pack("Monica.Core", "lib/net10.0/Monica.Core.dll", "ref/net10.0/Monica.Core.dll",
                  "lib/net10.0/fr/Monica.Core.resources.dll", "lib/net10.0/Monica.Core.xml")
        self.pack("Monica.Core.UI", "lib/net10.0/Monica.Core.UI.dll")
        stable_api.snapshot(self.root, self.target)
        with ZipFile(self.target) as archive:
            self.assertEqual(archive.namelist(), ["Monica.Core/lib/net10.0/Monica.Core.dll",
                                                  "Monica.Core/ref/net10.0/Monica.Core.dll"])

    def test_missing_empty_or_ambiguous_package_is_an_error(self):
        with self.assertRaisesRegex(ValueError, "found 0"):
            stable_api.snapshot(self.root, self.target)
        self.pack("Monica.Core", "readme.md")
        with self.assertRaisesRegex(ValueError, "Missing Stable library"):
            stable_api.snapshot(self.root, self.target)
        self.pack("Monica.Core", "lib/net10.0/Monica.Core.dll", version="1.0.1")
        with self.assertRaisesRegex(ValueError, "found 2"):
            stable_api.snapshot(self.root, self.target)

    def test_rejects_unexpected_baseline_entries_before_extraction(self):
        with ZipFile(self.target, "w") as archive:
            archive.writestr("Monica.Core/lib/../escape.dll", b"fixture")
        with self.assertRaisesRegex(ValueError, "Invalid API asset"):
            stable_api.unpack(self.target, self.root / "files")

    def test_reports_both_sides_of_a_rename_and_removed_target_frameworks(self):
        before = self.root / "before.zip"
        self.pack("Monica.Core", "lib/net9.0/Monica.Core.dll", "lib/net10.0/Monica.Core.dll")
        stable_api.snapshot(self.root, before)
        self.pack("Monica.Core", "lib/net10.0/Monica.Core.dll", "lib/net11.0/Monica.Core.dll")
        stable_api.snapshot(self.root, self.target)
        with patch.object(subprocess, "run", side_effect=[
            subprocess.CompletedProcess([], 1, "CP0002: Member Old"),
            subprocess.CompletedProcess([], 1, "CP0002: Member New"),
        ]) as run:
            report = stable_api.compare(before, self.target)
        left, right = [call.args[0] for call in run.call_args_list]
        self.assertTrue(left[left.index("-l") + 1].startswith("baseline/"))
        self.assertTrue(right[right.index("-l") + 1].startswith("current/"))
        self.assertIn("Breaking changes (2)", report)
        self.assertIn("Removed asset Monica.Core/lib/net9.0", report)
        self.assertIn("CP0002: Member Old", report)
        self.assertIn("Added asset Monica.Core/lib/net11.0", report)
        self.assertIn("CP0002: Member New", report)

    def test_tool_failure_cannot_be_reported_as_a_clean_api(self):
        with patch.object(subprocess, "run", return_value=subprocess.CompletedProcess([], 1, "load failed")):
            with self.assertRaisesRegex(RuntimeError, "load failed"):
                stable_api.changes(self.root, "baseline", "current", ["Monica.Core.dll"])
