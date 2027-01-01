#!/usr/bin/env python3
"""Exercise the CI scope classifier against real Git history."""

import importlib.util
import pathlib
import subprocess
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("scope", pathlib.Path(__file__).with_name("ci-scope.py"))
scope = importlib.util.module_from_spec(spec)
spec.loader.exec_module(scope)


class ScopeTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = pathlib.Path(self.temp.name)
        self.git("init", "-q")
        self.git("config", "user.name", "Test")
        self.git("config", "user.email", "test@example.invalid")
        self.write("src/code.cs", "initial")
        self.write("README.md", "initial")
        self.base = self.commit()
        self.addCleanup(patch.stopall)
        patch.object(scope, "git", side_effect=self.git).start()

    def git(self, *args):
        return subprocess.check_output(["git", *args], cwd=self.root, stderr=subprocess.DEVNULL)

    def write(self, name, content):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content)

    def commit(self):
        self.git("add", "-A")
        self.git("commit", "-qm", "change")
        return self.git("rev-parse", "HEAD").decode().strip()

    def classify(self, event="pull_request", base=None):
        sha = self.base if base is None else base
        return scope.needs_full_ci(event, {"pull_request": {"base": {"sha": sha}}, "before": sha})

    def test_docs_only_pr_and_push(self):
        self.write("README.md", "updated")
        self.write("docs/diagram.png", "new asset")
        self.write("src/Notaro.Engine/README.md", "package documentation")
        self.commit()
        self.assertFalse(self.classify())
        self.assertFalse(self.classify("push"))

    def test_mixed_change_and_workflow(self):
        self.write("README.md", "updated")
        self.write("src/code.cs", "changed")
        self.commit()
        self.assertTrue(self.classify())
        self.assertTrue(self.classify("push"))

    def test_workflow_only(self):
        self.write(".github/workflows/ci.yml", "changed")
        self.commit()
        self.assertTrue(self.classify())

    def test_rename_code_to_markdown(self):
        (self.root / "src/code.cs").rename(self.root / "docs.md")
        self.commit()
        self.assertTrue(self.classify())

    def test_unavailable_or_uncertain_history(self):
        self.assertTrue(self.classify(base="0" * 40))
        self.assertTrue(self.classify(base="not a sha"))
        self.assertTrue(scope.needs_full_ci("pull_request", {}))
        self.assertTrue(self.classify())  # Empty diff: conservative.

    def test_manual_run(self):
        self.write("README.md", "updated")
        self.commit()
        self.assertTrue(self.classify("workflow_dispatch"))


if __name__ == "__main__":
    unittest.main()
