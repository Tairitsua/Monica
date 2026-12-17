import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from scripts.check_operation_manifest import contracts, differences


class OperationManifestTests(unittest.TestCase):
    def setUp(self):
        self.baseline = Path(__file__).resolve().parents[2] / "tests/Test.Monica.Reference.Api/operation-contracts.json"
        self.original = contracts(self.baseline)
        self.data = json.loads(self.baseline.read_text(encoding="utf-8"))
        self.entry = self.data["operations"][0]

    def read_candidate(self):
        with TemporaryDirectory() as folder:
            path = Path(folder) / "candidate.json"
            path.write_text(json.dumps(self.data), encoding="utf-8")
            return contracts(path)

    def test_detects_renamed_ids_and_policy_drift(self):
        operation = self.entry["operationId"]
        self.entry["placement"] = "ActiveOwner"
        self.entry["httpBinding"]["route"] = "v2"
        self.assertEqual([f"~ {operation} (placement, httpBinding)"],
                         list(differences(self.original, self.read_candidate())))
        self.entry["operationId"] = "New.Name"
        self.assertCountEqual([f"- {operation}", "+ New.Name"],
                              differences(self.original, self.read_candidate()))

    def test_detects_parameter_source_changes(self):
        self.entry["parameters"][0]["source"] = "QueryObject"
        self.assertEqual([f"~ {self.entry['operationId']} (parameters)"],
                         list(differences(self.original, self.read_candidate())))
        self.entry["parameters"][0].pop("source")
        with self.assertRaisesRegex(ValueError, "parameter source"):
            self.read_candidate()

    def test_rejects_legacy_manifests_and_ambiguous_bindings(self):
        self.data["schemaVersion"] = 1
        with self.assertRaisesRegex(ValueError, "schemaVersion 2"):
            self.read_candidate()
        self.data["schemaVersion"] = 2
        self.entry["httpBinding"] = [self.entry["httpBinding"]]
        with self.assertRaisesRegex(ValueError, "single httpBinding"):
            self.read_candidate()

    def test_ignores_call_sites_implementation_and_order(self):
        self.entry.update(implementation="Renamed", callers=[])
        self.data["operations"].reverse()
        self.assertEqual([], list(differences(self.original, self.read_candidate())))

    def test_rejects_duplicate_or_incomplete_evidence(self):
        self.data["operations"].append(self.entry)
        with self.assertRaisesRegex(ValueError, "duplicate"):
            self.read_candidate()
        self.entry.pop("authorization")
        with self.assertRaisesRegex(ValueError, "authorization"):
            self.read_candidate()
