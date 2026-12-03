"""Exercise the packaged deployment skill with Helm 3 and Python's standard library."""

import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import unittest


SKILL = Path(__file__).resolve().parents[1]
CHART = SKILL / "assets" / "helm-chart"
DIGEST = "sha256:" + "a" * 64


class ChartAssetsTests(unittest.TestCase):
    def test_dockerfiles_use_published_entrypoints_as_non_root(self):
        for filename, entrypoint in (
            ("Host.dockerfile", "Monica.Reference.Api.dll"),
            ("MigrationRunner.dockerfile", "MigrationRunner.dll"),
        ):
            with self.subTest(filename=filename):
                source = (SKILL / "assets" / "docker" / filename).read_text()
                self.assertIn("USER $APP_UID", source)
                self.assertIn(f'ENTRYPOINT ["dotnet", "{entrypoint}"]', source)


class DeploymentChartTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        helm = shutil.which("helm")
        image = os.environ.get("MONICA_HELM_IMAGE")
        if not helm and not image:
            raise unittest.SkipTest("Install Helm or set MONICA_HELM_IMAGE to run chart tests")
        scratch = tempfile.TemporaryDirectory()
        cls.addClassCleanup(scratch.cleanup)
        cls.work = Path(scratch.name)
        cls.command = [helm] if helm else [
            "docker", "run", "--rm", "-v", f"{cls.work}:/work", "-w", "/work", image
        ]
        chart = cls.work / "chart"
        shutil.copytree(CHART, chart)
        images = {
            family: {"registry": "source.example", "repository": f"orders/{family}",
                     "tag": "1.2.3", "digest": DIGEST}
            for family in ("host", "migration")
        }
        (chart / "release-images.json").write_text(json.dumps(images), encoding="utf-8")
        cls.helm("package", "chart", "--version", "1.2.3")
        cls.package = "monica-app-1.2.3.tgz"

    @classmethod
    def helm(cls, *args, success=True):
        result = subprocess.run(cls.command + list(args), cwd=cls.work, text=True,
                                capture_output=True, timeout=90)
        if (result.returncode == 0) != success:
            raise AssertionError(f"Helm {args} exited {result.returncode}: {result.stderr}")
        return result.stdout if success else result.stderr

    def render(self, example, *args, success=True):
        return self.helm("template", "orders", self.package,
                         "-f", f"chart/examples/{example}.values.yaml", *args, success=success)

    def environment(self, manifests):
        line = re.search(r"monica-environment\.json: \|-\n +([^\n]+)", manifests)
        self.assertIsNotNone(line)
        return json.loads(line.group(1))

    def test_examples_and_pod_identities(self):
        for example, placements in (
            ("reference-combined", {"monica-ordering-reference": ["ordering", "ordering.reporting"]}),
            ("reference-split", {"monica-ordering-reference": ["ordering"],
                                 "monica-ordering-reports": ["ordering.reporting"]}),
        ):
            with self.subTest(example=example):
                self.helm("lint", "chart", "-f", f"chart/examples/{example}.values.yaml")
                output = self.render(example)
                deployment = self.environment(output)["Deployment"]
                self.assertEqual("reference", deployment["Scope"])
                self.assertEqual(placements, {k: v["Roles"] for k, v in deployment["Applications"].items()})
                pods = [doc for doc in output.split("\n---") if "kind: Deployment\n" in doc]
                self.assertEqual(len(placements), len(pods))
                for pod in pods:
                    current = re.search(r'Application__AppId\s+value: "([^"]+)"', pod).group(1)
                    self.assertIn(current, placements)
                    self.assertIn(f"name: orders-{current}\n", pod)
                    self.assertIn("checksum/environment:", pod)
                    self.assertIn(f"source.example/orders/host:1.2.3@{DIGEST}", pod)

    def test_site_registry_and_secret(self):
        args = ("template", "orders", self.package, "-f", "chart/examples/site.values.example.yaml")
        output = self.helm(*args)
        self.assertIn(f"registry.site.example:5000/orders/host:1.2.3@{DIGEST}", output)
        self.assertIn('name: "orders-startup"', output)
        self.assertNotIn("orders-startup", json.dumps(self.environment(output)))

    def test_handover_preserves_zero_and_empty_roles(self):
        output = self.render("reference-split", "--set", "workloads.monica-ordering-reports.replicas=0",
                             "--set-json", 'workloads.tools={"roles":[]}')
        reports = next(d for d in output.split("\n---") if
                       "kind: Deployment\n" in d and "name: orders-monica-ordering-reports\n" in d)
        self.assertIn("replicas: 0", reports)
        self.assertEqual([], self.environment(output)["Deployment"]["Applications"]["tools"]["Roles"])

    def test_startup_options_preserve_one_identity_source(self):
        output = self.render("reference-combined", "--set", "startup.Application.AutonomousWork=false")
        self.assertIs(False, self.environment(output)["Application"]["AutonomousWork"])
        error = self.render("reference-combined", "--set", "startup.Application.AppId=other", success=False)
        self.assertIn("Chart owns Application:AppId", error)

    def test_duplicate_roles_and_site_image_overrides_fail(self):
        error = self.render("reference-split", "--set-json", 'workloads.extra={"roles":["ordering"]}',
                            success=False)
        self.assertIn("assigned more than once", error)
        self.render("reference-split", "--set", "workloads.monica-ordering-reports.image=latest",
                    success=False)

    def test_migration_hook_requires_explicit_inputs(self):
        args = ("--set", "migration.hook.enabled=true", "--set-json", 'migration.args=["--apply"]')
        self.assertIn("existing migration Secret", self.render("reference-split", *args, success=False))
        output = self.render("reference-split", *args, "--set", "migration.existingSecret=orders-ddl")
        job = next(doc for doc in output.split("\n---") if "kind: Job\n" in doc)
        self.assertIn(f"source.example/orders/migration:1.2.3@{DIGEST}", job)
        self.assertIn("helm.sh/hook: pre-upgrade", job)
        self.assertIn('name: "orders-ddl"', job)
        self.assertNotIn("configMap:", job)


if __name__ == "__main__":
    unittest.main()
