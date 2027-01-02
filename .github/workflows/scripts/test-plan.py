#!/usr/bin/env python3
"""Exercises the plan against real Git history, and the gate that checks whether it was carried out."""

import importlib.util
import pathlib
import re
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "regression"))
import catalog


def load(name):
    spec = importlib.util.spec_from_file_location(name, pathlib.Path(__file__).with_name(f"{name}.py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


plan, gate = load("plan"), load("gate")


class PlanTests(unittest.TestCase):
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
        patch.object(plan, "git", side_effect=self.git).start()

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

    def decide(self, event="pull_request", base=None, labels=()):
        sha = self.base if base is None else base
        return plan.decide(event, {"pull_request": {"base": {"sha": sha}, "labels": [{"name": n} for n in labels]}, "before": sha})[0]

    def changed(self, *paths):
        """The plan for a change of exactly these paths."""
        self.git("reset", "-q", "--hard", self.base)
        for path in paths:
            self.write(path, "changed")
        self.commit()
        return self.decide()

    def test_documentation_only(self):
        self.assertEqual(self.changed("README.md", "docs/diagram.png", "tests/notes.md", "skills/notaro/SKILL.md"), plan.LIGHT)
        self.assertEqual(self.decide("push"), plan.LIGHT)

    def test_each_area_needs_its_own_validation(self):
        ordinary, tests = plan.EVERYTHING | {"acceptance": "pull-request"}, plan.EVERYTHING | {"acceptance": "none"}
        for paths, expected in {("src/Notaro.Engine/A.cs", "protocols/vectors/a.json"): ordinary, ("tests/Notaro.Cli.Tests/A.cs",): tests, (".devcontainer/devcontainer.json", ".github/workflows/devcontainer.yml"): plan.LIGHT,
                                (".github/workflows/performance.yml",): plan.LIGHT, (".github/workflows/feature.yml",): plan.LIGHT, ("features/notaro/install.sh",): plan.LIGHT | {"acceptance": "installation"},
                                ("LICENSE",): plan.LIGHT | {"acceptance": "installation"}, ("src/Notaro.Cli/README.md", "README.md"): plan.LIGHT | {"acceptance": "installation"},
                                ("actions/setup/action.yml",): plan.LIGHT | {"acceptance": "installation"}}.items():
            self.assertEqual(self.changed(*paths), expected, paths)

    def test_whatever_decides_about_validation_or_releases_needs_everything(self):
        for path in (".github/workflows/scripts/plan.py", ".github/workflows/scripts/gate.py", ".github/workflows/ci.yml", ".github/workflows/acceptance.yml", ".github/workflows/publish.yml", ".github/workflows/artifacts.yml",
                     ".github/workflows/scripts/executable.sh", ".github/actions/acceptance-machine/action.yml", "regression/run.py", "regression/profiles.json", "regression/coverage.txt", "Directory.Packages.props", "global.json", "Notaro.slnx"):
            self.assertEqual(self.changed(path), plan.EVERYTHING, path)

    def test_unknown_paths_need_everything(self):
        for path in ("something.new", "scripts/build.sh", ".gitignore", "src.txt", ".github/dependabot.yml"):
            self.assertEqual(self.changed(path), plan.EVERYTHING, path)

    def test_several_areas_are_combined(self):
        self.assertEqual(self.changed("README.md", "src/code.cs")["acceptance"], "pull-request")
        self.assertEqual(self.changed("features/notaro/install.sh", "tests/A.cs"), {"source": True, "tests": True, "acceptance": "installation"})
        self.assertEqual(self.changed("src/code.cs", "features/notaro/install.sh")["acceptance"], "pull-request")
        self.assertEqual(self.changed("src/code.cs", "docs/a.md", "global.json"), plan.EVERYTHING)

    def test_moving_code_into_documentation_is_a_change_of_code(self):
        (self.root / "src/code.cs").rename(self.root / "docs.md")
        self.commit()
        self.assertEqual(self.decide()["acceptance"], "pull-request")

    def test_uncertain_history_needs_everything(self):
        self.write("README.md", "updated")
        self.commit()
        for base in ("0" * 40, "not a sha", "", 7):
            self.assertEqual(self.decide(base=base), plan.EVERYTHING)
        for name, event in (("pull_request", {}), ("pull_request", []), ("push", {}), ("schedule", {})):
            self.assertEqual(plan.decide(name, event)[0], plan.EVERYTHING)
        self.git("reset", "-q", "--hard", self.base)
        self.assertEqual(self.decide(), plan.EVERYTHING)  # An empty change.

    def test_people_can_ask_for_more_but_not_for_less(self):
        self.write("README.md", "updated")
        self.commit()
        self.assertEqual(self.decide(labels=["bug"]), plan.LIGHT)
        self.assertEqual(self.decide(labels=[plan.LABEL]), plan.EVERYTHING)
        for inputs, acceptance in ((None, "comprehensive"), ({"profile": "pull-request"}, "pull-request"), ({"profile": "none"}, "comprehensive"), ({"profile": "installation"}, "comprehensive"), ({"profile": "typo"}, "comprehensive")):
            self.assertEqual(plan.decide("workflow_dispatch", {"inputs": inputs})[0], plan.EVERYTHING | {"acceptance": acceptance})

    def test_every_file_of_the_repository_belongs_to_a_known_area(self):
        paths = subprocess.check_output(["git", "ls-files", "-z"], cwd=ROOT, text=True).split("\0")[:-1]
        self.assertEqual([p for p in paths if plan.area_of(p)[0] == "unknown"], [".gitignore"])
        # A pattern without a file would hide a renamed one.
        for name, patterns, _ in [plan.AREAS[0], *plan.AREAS[2:5]]:
            for pattern in patterns:
                self.assertTrue(any(plan.fnmatch.fnmatchcase(p, pattern) for p in paths), pattern)

    def test_the_profiles_exist(self):
        self.assertEqual(set(plan.ACCEPTANCE), {"none", *catalog.PROFILES["profiles"]})


class GateTests(unittest.TestCase):
    def needs(self, tests="true", amount="pull-request", **results):
        states = {"plan": "success", "source": "success", "test": "success", "artifacts": "success", "acceptance": "success"} | results
        return {job: {"result": r, "outputs": {"tests": tests, "acceptance": amount} if job == "plan" else {}} for job, r in states.items() if r}

    def test_only_what_was_planned_has_to_run(self):
        self.assertEqual(gate.problems(self.needs()), [])
        self.assertEqual(gate.problems(self.needs("false", "none", test="skipped", artifacts="skipped", acceptance="skipped")), [])
        self.assertEqual(gate.problems(self.needs("true", "none", artifacts="skipped", acceptance="skipped")), [])

    def test_anything_else_fails(self):
        for changes in ({"test": "skipped"}, {"acceptance": "skipped"}, {"artifacts": "failure", "acceptance": "skipped"}, {"test": "cancelled"}, {"source": "skipped"}, {"source": "failure"}, {"plan": "failure"}, {"plan": "skipped"}):
            needs = self.needs()
            for job, result in changes.items():
                needs[job]["result"] = result
            self.assertNotEqual(gate.problems(needs), [], changes)
        self.assertNotEqual(gate.problems(self.needs("false", "none", test="failure", artifacts="skipped", acceptance="skipped")), [])
        for job in ("plan", "source", "test", "artifacts", "acceptance"):
            self.assertNotEqual(gate.problems({j: s for j, s in self.needs().items() if j != job}), [], job)
        for tests, acceptance in (("", "none"), ("true", ""), ("true", "other")):
            self.assertEqual(gate.problems(self.needs(tests, acceptance)), ["there is no valid plan"])


class WorkflowTests(unittest.TestCase):
    CI = (ROOT / ".github/workflows/ci.yml").read_text()

    def test_the_plan_of_the_base_decides(self):
        self.assertIn('git show "$BASE:.github/workflows/scripts/plan.py"', self.CI)
        self.assertRegex(self.CI, r'(?s)else\n[^\n]*No plan in the base[^\n]*\n.*?source=true.*?tests=true.*?acceptance=comprehensive')

    def test_the_gate_always_reports_and_knows_every_job(self):
        jobs = re.findall(r"^  ([a-z]+):\n    name:", self.CI, re.M)
        block = self.CI[self.CI.index("\n  result:\n"):]
        self.assertIn("if: ${{ always() }}", block)
        self.assertEqual(set(re.search(r"needs: \[([^]]+)\]", block)[1].split(", ")), set(jobs) - {"result"})
        self.assertNotIn("paths", self.CI[:self.CI.index("jobs:")])  # A workflow that does not start never reports.


if __name__ == "__main__":
    unittest.main()
