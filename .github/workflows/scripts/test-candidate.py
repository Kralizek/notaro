#!/usr/bin/env python3
"""Only a complete, successful and current candidate can be published, and nothing can be published without one."""

import pathlib
import re
import subprocess
import sys
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import candidate

COMMIT, DIGEST = "a" * 40, "b" * 64


class Api:
    def __init__(self):
        self.run = {"id": 7, "path": ".github/workflows/publish.yml", "event": "workflow_dispatch", "status": "completed", "conclusion": "success", "head_sha": COMMIT, "head_branch": "master",
                    "repository": {"full_name": "o/r"}, "head_repository": {"full_name": "o/r"}}
        self.artifacts = [{"id": 2, "name": "release-candidate", "expired": False, "digest": "sha256:x"}, {"id": 1, "name": "release", "expired": False, "digest": f"sha256:{DIGEST}"}]
        self.refs = [{"ref": "refs/tags/v1.0.0-alpha.30"}]
        self.document = {"format": 1, "run": "7", "commit": COMMIT, "version": "1.0.0-alpha.3", "tag": "v1.0.0-alpha.3", "bump": "minor", "channel": "alpha", "release_notes_start_tag": "v1.0.0-alpha.2",
                         "files_artifact_id": "1", "files_digest": DIGEST, "checksums_sha256": DIGEST}

    def json(self, path):
        return {"artifacts": self.artifacts} if "/artifacts" in path else self.refs if "/git/" in path else self.run


class Candidate(unittest.TestCase):
    def accept(self, change=lambda api: None, run="7", current="8"):
        api = Api()
        change(api)
        artifact = candidate.find(api, "o/r", run, current, "master")
        found = candidate.check(api, "o/r", run, api.document)
        candidate.available(api, "o/r", found["version"], found["tag"], ["1.0.0-alpha.2"])
        return artifact, found

    def test_a_validated_candidate_is_accepted(self):
        artifact, found = self.accept()
        self.assertEqual((artifact, found["version"], found["files_artifact_id"]), ("2", "1.0.0-alpha.3", "1"))
        self.accept(lambda a: (a.document.update(version="1.0.0", tag="v1.0.0", channel="stable", release_notes_start_tag=""),))

    def test_the_current_run_has_no_conclusion_yet(self):
        running = lambda a: a.run.update(status="in_progress", conclusion=None)
        self.accept(running, current="7")
        with self.assertRaisesRegex(candidate.Rejected, "has the status in_progress"):
            self.accept(running)

    def test_the_newest_attempt_counts(self):
        self.assertEqual(self.accept(lambda a: a.artifacts.append(a.artifacts[0] | {"id": 5}))[0], "5")

    def test_everything_else_is_rejected(self):
        for change, text in (
            (lambda a: a.run.update(head_sha="c" * 40), "not from run 7 and commit ccc"),
            (lambda a: a.run.update(head_branch="feature"), "head_branch feature"),
            (lambda a: a.run.update(path=".github/workflows/ci.yml"), "path"),
            (lambda a: a.run.update(event="push"), "event push"),
            (lambda a: a.run.update(conclusion="failure"), "conclusion failure"),
            (lambda a: a.run.update(conclusion="cancelled"), "conclusion cancelled"),
            (lambda a: a.run.update(head_repository={"full_name": "fork/r"}), "another repository"),
            (lambda a: a.artifacts.pop(0), "no artifact 'release-candidate'"),
            (lambda a: a.artifacts[0].update(expired=True), "no artifact 'release-candidate'"),
            (lambda a: a.artifacts.pop(1), "do not exist"),
            (lambda a: a.artifacts[1].update(expired=True), "have expired"),
            (lambda a: a.artifacts[1].update(id=9), "do not exist"),
            (lambda a: a.artifacts[1].update(digest="sha256:" + "c" * 64), "has the digest"),
            (lambda a: a.document.update(format=2), "unknown format"),
            (lambda a: a.document.update(run="6"), "from run 6"),
            (lambda a: a.document.update(commit="c" * 40), "commit ccc"),
            (lambda a: a.document.pop("checksums_sha256"), "no usable 'checksums_sha256'"),
            (lambda a: a.document.update(channel="stable"), "do not belong together"),
            (lambda a: a.document.update(tag="v1.0.0"), "do not belong together"),
            (lambda a: a.document.update(release_notes_start_tag="v1\nversion=2.0.0"), "no usable 'release_notes_start_tag'"),
            (lambda a: a.document.update(version="1.0.0-alpha.2", tag="v1.0.0-alpha.2"), "NuGet.org has"),
            (lambda a: a.refs.append({"ref": "refs/tags/v1.0.0-alpha.3"}), "the tag v1.0.0-alpha.3 exists"),
        ):
            with self.subTest(text), self.assertRaisesRegex(candidate.Rejected, text):
                self.accept(change)
        with self.assertRaisesRegex(candidate.Rejected, "not the ID of a run"):
            self.accept(run="7/../8")


class History(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = pathlib.Path(folder.name)
        self.git("init", "-q", "-b", "master")
        self.candidate = self.commit("src/a", "1")

    def git(self, *arguments):
        return subprocess.run(["git", "-c", "user.name=t", "-c", "user.email=t@example.invalid", *arguments], cwd=self.root, capture_output=True, text=True, check=True).stdout.strip()

    def commit(self, path, text):
        (self.root / path).parent.mkdir(parents=True, exist_ok=True)
        (self.root / path).write_text(text)
        self.git("add", "-A")
        self.git("commit", "-qm", path)
        return self.git("rev-parse", "HEAD")

    def judge(self, commit=None):
        candidate.in_history(lambda *a: subprocess.run(["git", *a], cwd=self.root, capture_output=True).returncode, commit or self.candidate, self.git("rev-parse", "HEAD"))

    def test_master_may_advance(self):
        self.judge()
        self.commit("src/a", "2")
        self.commit("regression/coverage.txt", "3")
        self.judge()

    def test_a_commit_of_another_history_is_rejected(self):
        self.git("checkout", "-qb", "other")
        other = self.commit("src/a", "other")
        self.git("checkout", "-q", "master")
        self.commit("src/b", "2")
        for commit in other, "c" * 40:
            with self.assertRaisesRegex(candidate.Rejected, "not part of the history"):
                self.judge(commit)

    def test_github_would_refuse_the_tag_after_a_change_of_the_workflows(self):
        self.commit(".github/workflows/ci.yml", "x")
        with self.assertRaisesRegex(candidate.Rejected, "does not let a workflow tag"):
            self.judge()


def jobs():
    text = (ROOT / ".github/workflows/publish.yml").read_text()
    names = list(re.finditer(r"^  (\w+):\n", text[text.index("\njobs:\n"):], re.M))
    body = text[text.index("\njobs:\n"):]
    return {m[1]: body[m.start():n.start() if n else None] for m, n in zip(names, names[1:] + [None])}


class Workflow(unittest.TestCase):
    def test_publication_needs_a_verified_candidate_and_builds_nothing(self):
        publish = jobs()["publish"]
        self.assertIn("    needs: candidate\n", publish)
        self.assertIn("if: ${{ !cancelled() && !inputs.dry_run && needs.candidate.result == 'success' }}", publish)
        self.assertNotRegex(publish, r"dotnet (build|pack|publish|test)|run\.py|executable\.sh|packages\.sh")
        self.assertLess(publish.index("artifacts.py verify"), publish.index("nuget/login"))
        self.assertLess(publish.index("nuget/login"), publish.index("ensure-github-release"))

    def test_the_validated_commit_gets_the_tag(self):
        publish, job = jobs()["publish"], jobs()["candidate"]
        self.assertIn("target: ${{ needs.candidate.outputs.commit }}", publish)
        self.assertNotRegex(publish, r"GITHUB_SHA|github\.sha")
        # The policy is the one of the branch. The results and the version are those of the commit.
        switch = job.index('git checkout --quiet --detach "$COMMIT"')
        for policy in ("candidate.py check", "candidate.py available", "artifacts.py verify"):
            self.assertLess(job.index(policy), switch)
        for own in ("acceptance-report.py", "calculate-next-version"):
            self.assertGreater(job.index(own), switch)

    def test_only_the_publishing_job_may_write(self):
        for name, job in jobs().items():
            self.assertEqual(": write" in job, name == "publish", name)

    def test_without_a_candidate_everything_must_have_succeeded_in_this_run(self):
        job = jobs()["candidate"]
        needs = re.search(r"needs: \[(.+)\]", job)[1].split(", ")
        self.assertEqual(set(needs), {"version", "source", "test", "artifacts", "acceptance", "report"})
        for name in needs:
            self.assertIn(f"needs.{name}.result == 'success'", job)

    def test_a_candidate_is_judged_by_its_raw_results(self):
        job = jobs()["candidate"]
        for text in ("candidate.py find", "candidate.py check", "candidate.py available", "artifacts.py verify artifacts --complete", "comprehensive"):
            self.assertIn(text, job)
        self.assertRegex(job, r"acceptance-report\.py candidate/results \"\$COMMIT\" .* comprehensive")


if __name__ == "__main__":
    unittest.main()
