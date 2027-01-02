#!/usr/bin/env python3
"""Only a complete, successful and current candidate can be published, and nothing can be published without one."""

import contextlib
import io
import json
import os
import pathlib
import re
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import candidate

COMMIT, DIGEST = "a" * 40, "b" * 64


class Api:
    def __init__(self):
        self.run = {"id": 7, "path": ".github/workflows/publish.yml", "event": "workflow_dispatch", "status": "completed", "conclusion": "success", "head_sha": COMMIT, "head_branch": "master",
                    "repository": {"full_name": "o/r"}, "head_repository": {"full_name": "o/r"}}
        self.artifacts = [{"id": 2, "name": "release-candidate", "expired": False, "digest": "sha256:x"}, {"id": 1, "name": "release", "expired": False, "digest": f"sha256:{DIGEST}"}]
        self.refs, self.releases = [{"ref": "refs/tags/v1.0.0-alpha.30", "object": {"sha": "other"}}], []
        self.document = {"format": 1, "run": "7", "commit": COMMIT, "version": "1.0.0-alpha.3", "tag": "v1.0.0-alpha.3", "bump": "minor", "channel": "alpha", "release_notes_start_tag": "v1.0.0-alpha.2",
                         "files_artifact_id": "1", "files_digest": DIGEST, "checksums_sha256": DIGEST}

    def json(self, path):
        return {"artifacts": self.artifacts} if "/artifacts" in path else self.refs if "/git/" in path else self.releases if "/releases" in path else self.run


class Candidate(unittest.TestCase):
    def accept(self, change=lambda api: None, run="7", current="8"):
        api = Api()
        change(api)
        artifact = candidate.find(api, "o/r", run, current, "master")
        found = candidate.check(api, "o/r", run, api.document)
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

    def judge(self, commit=None, version="1.0.0-alpha.3", change=lambda api: None, published=("1.0.0-alpha.2",)):
        api = Api()
        api.document.update(commit=commit or self.candidate, version=version, tag=f"v{version}")
        change(api)

        def git(*a):
            r = subprocess.run(["git", *a], cwd=self.root, capture_output=True, text=True)
            return r.returncode, r.stdout.strip()

        return candidate.eligible(api, "o/r", api.document, git, "master", lambda: list(published))

    def rejected(self, reason, **arguments):
        with self.assertRaisesRegex(candidate.Rejected, reason):
            self.judge(**arguments)

    def test_master_may_advance(self):
        self.git("tag", "v1.0.0-alpha.2")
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
            self.rejected("not part of the history", commit=commit)

    def test_a_newer_release_of_any_channel_makes_it_stale(self):
        # The version of a stable candidate does not depend on prereleases, so calculating it again would not notice them.
        self.commit("src/a", "fixed")
        self.git("tag", "v1.0.0-rc.2")
        for version in "1.0.0", "1.0.0-rc.1", "1.0.0-alpha.3":
            self.rejected("v1.0.0-rc.2 was released since", version=version)

    def test_github_would_refuse_the_tag_after_a_change_of_the_workflows(self):
        self.commit(".github/workflows/ci.yml", "x")
        self.rejected("does not let a workflow tag")

    def test_a_released_version_is_rejected(self):
        self.rejected("NuGet.org has", published=["1.0.0-alpha.3"])
        self.rejected("exists already, for other", change=lambda a: a.refs.append({"ref": "refs/tags/v1.0.0-alpha.3", "object": {"sha": "other"}}))

    def test_an_interrupted_publication_can_be_completed_only_with_the_same_files(self):
        def begun(api, digest=DIGEST, assets=True, state="uploaded"):
            api.refs.append({"ref": "refs/tags/v1.0.0-alpha.3", "object": {"sha": self.candidate}})
            api.releases.append({"tag_name": "v1.0.0-alpha.3", "assets": [{"name": "SHA256SUMS", "digest": f"sha256:{digest}", "state": state}] if assets else []})

        # Without published files, the tag alone gives no exemption.
        unproven = lambda a: begun(a, assets=False), lambda a: begun(a, digest=None, state="starter")
        for change in unproven:
            self.assertIn("is not released yet", self.judge(change=change))
            self.rejected("NuGet.org has", change=change, published=["1.0.0-alpha.3"])
        # Whatever happened since, a version whose files are public has to be completed.
        self.commit(".github/workflows/ci.yml", "x")
        self.git("tag", "v1.0.0-beta.1")
        self.assertIn("can be completed", self.judge(change=begun, published=["1.0.0-alpha.3"]))
        for change in unproven:
            self.rejected("v1.0.0-beta.1 was released since", change=change)
        self.rejected("with other files", change=lambda a: begun(a, digest="c" * 64))


class Command(unittest.TestCase):
    def test_it_sees_what_changed_after_the_run_started(self):
        with tempfile.TemporaryDirectory() as folder:
            origin, clone = pathlib.Path(folder, "origin"), pathlib.Path(folder, "clone")
            git = lambda where, *a: subprocess.run(["git", "-c", "user.name=t", "-c", "user.email=t@example.invalid", *a], cwd=where, check=True, capture_output=True, text=True).stdout.strip()
            origin.mkdir()
            git(origin, "init", "-qb", "master")
            git(origin, "commit", "-qm", "1", "--allow-empty")
            git(folder, "clone", "-q", str(origin), str(clone))
            document = Api().document | {"commit": git(origin, "rev-parse", "HEAD")}
            (clone / "candidate.json").write_text(json.dumps(document))
            (origin / ".github/workflows").mkdir(parents=True)
            (origin / ".github/workflows/new.yml").write_text("x")
            git(origin, "add", "-A")
            git(origin, "commit", "-qm", "2")
            environment = {"GITHUB_REPOSITORY": "o/r", "GITHUB_SHA": document["commit"], "GITHUB_RUN_ID": "1", "GITHUB_REF_NAME": "master", "GH_TOKEN": "x"}
            here = os.getcwd()
            self.addCleanup(os.chdir, here)
            os.chdir(clone)
            for reason, branch in (("does not let a workflow tag", "master"), ("present state of gone is unknown", "gone")):
                errors = io.StringIO()
                with mock.patch.dict(os.environ, environment | {"GITHUB_REF_NAME": branch}), mock.patch.object(candidate.prior, "GitHub", lambda *a: Api()), mock.patch.object(candidate, "nuget", lambda: []), mock.patch.object(sys, "argv", ["candidate.py", "eligible", "."]), contextlib.redirect_stderr(errors):
                    self.assertEqual(candidate.main(), 1)
                self.assertIn(reason, errors.getvalue())
            os.chdir(here)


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
        # Again, because a failed job can be started again much later.
        for check in ("artifacts.py verify artifacts --complete", "candidate.py eligible candidate"):
            self.assertLess(publish.index(check), publish.index("nuget/login"))
        for job in publish, jobs()["candidate"]:
            self.assertIn("fetch-depth: 0", job)
        self.assertLess(publish.index("nuget/login"), publish.index("ensure-github-release"))

    def test_the_validated_commit_gets_the_tag(self):
        publish, job = jobs()["publish"], jobs()["candidate"]
        self.assertIn("target: ${{ needs.candidate.outputs.commit }}", publish)
        self.assertNotRegex(publish, r"GITHUB_SHA|github\.sha")
        # The policy is the one of the branch. The results and the version are those of the commit.
        switch = job.index('git checkout --quiet --detach "$COMMIT"')
        for policy in ("candidate.py check", "candidate.py eligible", "artifacts.py verify"):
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
        for text in ("candidate.py find", "candidate.py check", "candidate.py eligible candidate", "artifacts.py verify artifacts --complete", "comprehensive"):
            self.assertIn(text, job)
        self.assertRegex(job, r"acceptance-report\.py candidate/results \"\$COMMIT\" .* comprehensive")


if __name__ == "__main__":
    unittest.main()
