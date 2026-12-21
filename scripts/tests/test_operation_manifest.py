import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from scripts.check_operation_manifest import contracts, differences


class OperationManifestTests(unittest.TestCase):
    def setUp(self):
        baseline = Path(__file__).resolve().parents[2] / "tests/Test.Monica.Reference.Api/operation-contracts.json"
        self.original = contracts(baseline)
        self.data = json.loads(baseline.read_text(encoding="utf-8"))
        self.entry = next(op for op in self.data["operations"] if op["operationId"] == "Ordering.Command.ApproveOrder")
        self.operation = self.entry["operationId"]

    def read_candidate(self):
        with TemporaryDirectory() as folder:
            path = Path(folder) / "candidate.json"
            path.write_text(json.dumps(self.data), encoding="utf-8")
            return contracts(path)

    def changes(self):
        return list(differences(self.original, self.read_candidate()))

    def test_detects_renamed_ids_and_placement_drift(self):
        self.entry["placement"] = "ActiveOwner"
        self.entry["publicHttpBinding"]["route"] = "v2"
        self.assertEqual([f"~ {self.operation} (placement, publicHttpBinding)"], self.changes())
        self.entry["operationId"] = "New.Name"
        self.entry["internalRpcBinding"]["route"] = "_monica/internal/v1/New.Name"
        self.assertCountEqual([f"- {self.operation}", "+ New.Name"], self.changes())

    def test_reports_binding_changes_separately_from_argument_names_and_types(self):
        self.entry["publicHttpBinding"].update(binding="Query", parameterSources=["QueryObject"])
        self.assertEqual([f"~ {self.operation} (publicHttpBinding)"], self.changes())
        self.entry["internalRpcBinding"]["transportBindingId"] += ".changed"
        self.entry["parameters"][0]["name"] = "order"
        self.assertEqual([f"~ {self.operation} (parameters, publicHttpBinding, internalRpcBinding)"], self.changes())

    def test_detects_visibility_and_policy_drift(self):
        self.entry.update(publicHttpBinding=None, exposure="Internal")
        self.assertEqual([f"~ {self.operation} (exposure, publicHttpBinding)"], self.changes())
        self.entry.update(internalRpcBinding=None, exposure="LocalOnly")
        self.assertEqual([f"~ {self.operation} (exposure, publicHttpBinding, internalRpcBinding)"], self.changes())
        self.entry["transaction"]["mode"] = "Inherit"
        self.entry["authorization"]["allowAnonymous"] = True
        protected = next(op for op in self.data["operations"] if op["authorization"]["policies"])
        protected["authorization"]["policies"][0]["permission"] = "Ordering.Other"
        self.assertCountEqual([
            f"~ {self.operation} (exposure, publicHttpBinding, internalRpcBinding, transaction, authorization)",
            f"~ {protected['operationId']} (authorization)",
        ], self.changes())

    def test_rejects_obsolete_transaction_mode(self):
        self.entry["transaction"]["mode"] = "None"
        with self.assertRaisesRegex(ValueError, "invalid transaction"):
            self.read_candidate()

    def test_rejects_legacy_or_incomplete_binding_shapes(self):
        self.data["schemaVersion"] = 2
        with self.assertRaisesRegex(ValueError, "schemaVersion 3"):
            self.read_candidate()
        self.data["schemaVersion"] = 3
        self.entry["parameters"][0]["source"] = "Body"
        with self.assertRaisesRegex(ValueError, "invalid parameter"):
            self.read_candidate()
        del self.entry["parameters"][0]["source"]
        for field in ("publicHttpBinding", "internalRpcBinding"):
            original = self.entry[field]
            for invalid in ([original], {}, {**original, "parameterSources": []},
                            {**original, "parameterSources": ["Body", "CancellationToken"]}):
                with self.subTest(field=field, invalid=invalid), self.assertRaisesRegex(ValueError, field):
                    self.entry[field] = invalid
                    self.read_candidate()
            self.entry[field] = original

    def test_rejects_inconsistent_exposure_or_misassigned_transports(self):
        original = self.entry.copy()
        for change in ({"exposure": "LocalOnly"}, {"contract": None}, {"httpBinding": None},
                       {"internalRpcBinding": None, "exposure": "PublicHttp"}):
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, "exposure"):
                self.entry.update(change)
                self.read_candidate()
            self.entry.clear()
            self.entry.update(original)
        self.entry["publicHttpBinding"]["route"] = "_monica/internal/v1/resource"
        with self.assertRaisesRegex(ValueError, "public HTTP"):
            self.read_candidate()

    def test_rejects_invalid_rpc_routes_and_raw_body_or_rest_sources(self):
        rpc = self.entry["internalRpcBinding"]
        for change in ({"method": "GET"}, {"binding": "Query"}, {"parameterSources": ["Body"]},
                       {"route": "_monica/internal/v1/{operationId}"}, {"route": "api/orders"}):
            self.entry["internalRpcBinding"] = {**rpc, **change}
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, "internalRpcBinding"):
                self.read_candidate()

    def test_ignores_call_sites_implementation_requirements_and_order(self):
        self.entry.update(implementation="Renamed", callers=[], requirements=["Req-1"])
        self.data["operations"].reverse()
        self.assertEqual([], self.changes())

    def test_rejects_duplicate_or_incomplete_evidence(self):
        self.data["operations"].append({**self.entry, "operationId": self.operation.upper()})
        with self.assertRaisesRegex(ValueError, "duplicate operation ID"):
            self.read_candidate()
        self.data["operations"].pop()
        self.entry["internalRpcBinding"]["transportBindingId"] = self.entry["publicHttpBinding"]["transportBindingId"]
        with self.assertRaisesRegex(ValueError, "duplicate transportBindingId"):
            self.read_candidate()
        self.entry["internalRpcBinding"]["transportBindingId"] = "rpc"
        self.entry["authorization"]["policies"] = [{"roles": "unknown"}]
        with self.assertRaisesRegex(ValueError, "authorization policy"):
            self.read_candidate()
        self.entry.pop("authorization")
        with self.assertRaisesRegex(ValueError, "authorization"):
            self.read_candidate()

    def test_rejects_unsafe_operation_ids_and_nonfinal_cancellation(self):
        self.entry["operationId"] = "Sales/Order"
        with self.assertRaisesRegex(ValueError, "operation ID"):
            self.read_candidate()
        self.entry["operationId"] = self.operation
        self.entry["parameters"].reverse()
        with self.assertRaisesRegex(ValueError, "cancellation last"):
            self.read_candidate()
