import hashlib
import importlib.util
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("publication", Path(__file__).resolve().parents[1] / "check_publication.py")
guard = importlib.util.module_from_spec(spec)
spec.loader.exec_module(guard)


class PushLimitsTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.addCleanup(os.chdir, os.getcwd())
        os.chdir(folder.name)
        self.git("init", "-q", "-b", "dev")
        self.git("config", "user.name", "Test")
        self.git("config", "user.email", "test@example.invalid")
        self.base = self.commit("a.txt", b"base\n")
        env = patch.object(os, "environ", dict(os.environ, GITHUB_ACTIONS="true", MONICA_APPROVED_PUSH=""))
        env.start()
        self.addCleanup(env.stop)

    def git(self, *args):
        return subprocess.check_output(["git", *args], stderr=subprocess.DEVNULL).decode().strip()

    def commit(self, name, content):
        f = Path(name)
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_bytes(content)
        self.git("add", "-f", "--", name)
        self.git("commit", "-qm", "fixture")
        return self.git("rev-parse", "HEAD")

    def check(self, tip):
        guard.check([("refs/heads/dev", self.base, tip)], None)

    def test_intermediate_binary_is_checked_even_after_deletion(self):
        self.commit("plain.txt", b"valid header" * 900 + b"\0tail")
        self.git("rm", "plain.txt")
        self.git("commit", "-qm", "remove")
        with self.assertRaisesRegex(guard.Rejected, "binary content"):
            self.check(self.git("rev-parse", "HEAD"))

    def test_temporary_path_and_text_image(self):
        self.commit("tmp/report.txt", b"temporary")
        tip = self.commit("drawing.SVG", b"<svg/>")
        with self.assertRaisesRegex(guard.Rejected, "temporary or local-only path"):
            self.check(tip)
        with self.assertRaisesRegex(guard.Rejected, "media, binary"):
            self.check(tip)

    def test_reports_uncompressed_size_in_decimal_megabytes(self):
        tip = self.commit("large.txt", b"x" * 1_500_000)
        with self.assertRaisesRegex(guard.Rejected, r"Checked 1\.50 MB before compression"):
            self.check(tip)

    def test_size_exception_binds_exact_update(self):
        tip = self.commit("large.txt", b"0" * (guard.FILE_LIMIT + 1))
        with self.assertRaisesRegex(guard.Rejected, "individual file exceeds"):
            self.check(tip)
        ref = "refs/heads/dev"
        token = hashlib.sha256(f"{guard.PROJECT}\n{ref}\n{self.base}\n{tip}\n".encode()).hexdigest()
        with patch.dict(os.environ, {"MONICA_APPROVED_PUSH": token}):
            self.check(tip)
            with self.assertRaises(guard.Rejected):
                self.check(self.commit("source.txt", b"another change"))
            with self.assertRaises(guard.Rejected):
                guard.check([("refs/heads/other", self.base, tip)], None)

    def test_limit_applies_to_the_combined_refs(self):
        one = self.commit("one.txt", b"x" * 8000)
        self.git("switch", "-qc", "other", self.base)
        two = self.commit("two.txt", b"y" * 8000)
        with patch.object(guard, "PUSH_LIMIT", 12000):
            self.check(one)
            self.check(two)
            with self.assertRaisesRegex(guard.Rejected, "combined Git payload"):
                guard.check([("refs/heads/dev", self.base, one), ("refs/heads/other", self.base, two)], None)

    def test_rename_to_new_media_path_is_checked(self):
        self.base = self.commit("old.png", b"previously approved")
        self.git("mv", "old.png", "new.png")
        self.git("commit", "-qm", "rename")
        with self.assertRaisesRegex(guard.Rejected, r"Checked <0\.01 MB before compression"):
            self.check(self.git("rev-parse", "HEAD"))
