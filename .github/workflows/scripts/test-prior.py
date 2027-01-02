#!/usr/bin/env python3
"""An earlier validation counts only for exactly the same source tree."""

import datetime
import importlib.util
import io
import json
import pathlib
import re
import subprocess
import tempfile
import unittest
import zipfile

ROOT = pathlib.Path(__file__).resolve().parents[3]
spec = importlib.util.spec_from_file_location("prior", pathlib.Path(__file__).with_name("prior.py"))
prior = importlib.util.module_from_spec(spec)
spec.loader.exec_module(prior)

NOW = datetime.datetime(2027, 1, 10, tzinfo=datetime.timezone.utc)
ORDINARY = {"source": "true", "tests": "true", "acceptance": "pull-request"}


class Api:
    """What GitHub answers for one squashed pull request with one successful run."""

    def __init__(self):
        self.pulls = [{"number": 5, "merged_at": "2027-01-09T00:00:00Z", "merge_commit_sha": "pushed", "head": {"sha": "head", "repo": {"full_name": "o/r"}}}]
        self.runs = [{"id": 1, "path": ".github/workflows/ci.yml", "head_sha": "head", "event": "pull_request", "conclusion": "success", "created_at": "2027-01-08T00:00:00Z", "html_url": "https://run/1"}]
        self.artifacts = [{"id": 2, "name": "validated-tree", "expired": False}]
        self.changed = ["src/A.cs", "docs/a.md"]
        self.record = prior.record("tree", "merge", ORDINARY)

    def json(self, path):
        return self.pulls if path.endswith("/pulls") else {"artifacts": self.artifacts} if "/artifacts" in path else {"workflow_runs": self.runs}

    def bytes(self, path):
        buffer = io.BytesIO()
        with zipfile.ZipFile(buffer, "w") as archive:
            archive.writestr("validation.json", json.dumps(self.record))
        return buffer.getvalue()


class Prior(unittest.TestCase):
    def find(self, change=lambda api: None, needed=ORDINARY):
        api = Api()
        change(api)
        return prior.find(api, "o/r", "pushed", "tree", needed, NOW, api.changed)

    def test_the_same_tree_counts(self):
        run, reason = self.find()
        self.assertEqual(run, "https://run/1", reason)
        self.assertEqual(self.find(needed=ORDINARY | {"acceptance": "none"})[0], "https://run/1")

    def test_anything_else_does_not(self):
        for change, text in (
            (lambda a: a.record.update(tree="other"), "validated the tree other"),  # The base changed in between.
            (lambda a: a.record.update(format=2), "validated the tree"),
            (lambda a: a.changed.append(".github/workflows/scripts/gate.py"), "the validation itself: .github/workflows/scripts/gate.py"),
            (lambda a: a.changed.append("regression/run.py"), "the validation itself"),
            (lambda a: a.changed.clear(), "the change is unknown"),
            (lambda a: a.pulls.clear(), "0 merged"),
            (lambda a: a.pulls[0].update(merged_at=None), "0 merged"),
            (lambda a: a.pulls[0].update(merge_commit_sha="another"), "0 merged"),
            (lambda a: a.pulls[0]["head"].update(repo={"full_name": "fork/r"}), "another repository"),
            (lambda a: a.pulls[0]["head"].update(repo=None), "another repository"),
            (lambda a: a.runs.clear(), "no successful run"),
            (lambda a: a.runs[0].update(path=".github/workflows/other.yml"), "no successful run"),
            (lambda a: a.runs[0].update(head_sha="older"), "no successful run"),
            (lambda a: a.runs[0].update(event="workflow_dispatch"), "no successful run"),
            (lambda a: a.runs[0].update(conclusion="failure"), "no successful run"),
            (lambda a: a.runs[0].update(created_at="2027-01-02T00:00:00Z"), "older than 7 days"),
            (lambda a: a.artifacts.clear(), "0 records"),
            (lambda a: a.artifacts[0].update(expired=True), "0 records"),
            (lambda a: a.record["plan"].update(acceptance="installation"), "validated only"),
            (lambda a: a.record["plan"].update(tests="false"), "validated only"),
        ):
            run, reason = self.find(change)
            self.assertEqual((run, text in reason), (None, True), reason)
        self.assertIsNone(self.find(needed=ORDINARY | {"acceptance": "comprehensive"})[0])

    def test_unusual_names_do_not_hide_a_change_of_the_validation(self):
        with tempfile.TemporaryDirectory() as folder:
            git = lambda *a: subprocess.run(["git", "-c", "user.name=t", "-c", "user.email=t@example.invalid", *a], cwd=folder, check=True, capture_output=True)
            git("init", "-q")
            git("commit", "-qm", "base", "--allow-empty")
            (pathlib.Path(folder) / "regression").mkdir()
            (pathlib.Path(folder) / "regression/ü.py").write_text("x")
            git("add", "-A")
            git("commit", "-qm", "change")
            changed = prior.changed_since("HEAD~1", folder)
        self.assertEqual(changed, ["regression/ü.py"])
        self.assertIn("the validation itself", self.find(lambda a: setattr(a, "changed", changed))[1])

    def test_a_run_with_the_right_tree_is_found_among_others(self):
        def more(api):
            api.runs.insert(0, api.runs[0] | {"id": 9, "conclusion": "failure"})

        self.assertEqual(self.find(more)[0], "https://run/1")

    def test_the_workflow_records_only_after_every_check_and_uses_the_script_of_the_base(self):
        ci = (ROOT / ".github/workflows/ci.yml").read_text()
        result = ci[ci.index("\n  result:\n"):]
        self.assertLess(result.index("gate.py"), result.index("prior.py record"))
        # The condition of a step has an implicit success() unless it uses another status function.
        self.assertRegex(result, r"if: github\.event_name == 'pull_request'\n[^\n]*\n(?:[^\n]*\n)*?[^\n]*prior\.py record")
        self.assertNotRegex(result[result.index("gate.py"):result.index("name: validated-tree")], r"always\(\)|cancelled\(\)|failure\(\)")
        self.assertIn('git show "$BASE:.github/workflows/scripts/prior.py"', ci)


if __name__ == "__main__":
    unittest.main()
