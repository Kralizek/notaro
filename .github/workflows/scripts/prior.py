#!/usr/bin/env python3
"""After a merge: has a pull request already validated exactly this source tree?

A green pull request proves nothing by itself, because its base may have changed. But each successful run of CI records the tree
that it checked out, which is the merge of the pull request with its base. If the tree of the pushed commit is the same, then
every file is the same: source, tests, workflows, scripts, versions of dependencies and of the SDK. What a tree does not contain,
such as the images of the runners, changes with time, so the record also must not be old.

A pull request runs its own version of the workflows and of the harness. If it changes them, its record only shows that the changed
version was content with itself, so it does not count. Then the validation of the base is the one that wrote the record.

Whatever is missing, different or unreadable means no: then the plan stays as it is.
"""
import datetime
import io
import json
import os
import subprocess
import sys
import urllib.request
import zipfile

WORKFLOW = ".github/workflows/ci.yml"
ARTIFACT, FILE = "validated-tree", "validation.json"
MAXIMUM_AGE = datetime.timedelta(days=7)
VALIDATION = (".github/", "regression/")
ACCEPTANCE = ("none", "installation", "pull-request", "comprehensive")


def record(tree, commit, plan):
    """What a successful run keeps. It is written only after everything else has passed."""
    return {"format": 1, "tree": tree, "commit": commit, "plan": {k: plan[k] for k in ("source", "tests", "acceptance")}}


def covers(done, needed):
    return all(done[k] == "true" or needed[k] != "true" for k in ("source", "tests")) and ACCEPTANCE.index(done["acceptance"]) >= ACCEPTANCE.index(needed["acceptance"])


def find(api, repository, commit, tree, needed, now, changed):
    """The run that validated this tree, and otherwise None, with the reason."""
    own = sorted(p for p in changed if p.startswith(VALIDATION))
    if own or not changed:
        return None, f"the change affects the validation itself: {', '.join(own[:3])}" if own else "the change is unknown"
    merged = [p for p in api.json(f"repos/{repository}/commits/{commit}/pulls") if p.get("merged_at") and p["merge_commit_sha"] == commit]
    if len(merged) != 1:
        return None, f"{len(merged)} merged pull requests belong to {commit}"
    pull_request = merged[0]
    if not pull_request["head"]["repo"] or pull_request["head"]["repo"]["full_name"] != repository:
        return None, "the pull request comes from another repository"
    head, reason = pull_request["head"]["sha"], "no successful run of CI for the last commit of the pull request"
    for run in api.json(f"repos/{repository}/actions/runs?event=pull_request&status=success&head_sha={head}&per_page=50")["workflow_runs"]:
        if run["path"] != WORKFLOW or run["head_sha"] != head or run["event"] != "pull_request" or run["conclusion"] != "success":
            continue
        name = f"run {run['id']}"
        if now - datetime.datetime.fromisoformat(run["created_at"].replace("Z", "+00:00")) > MAXIMUM_AGE:
            reason = f"{name} is older than {MAXIMUM_AGE.days} days"
            continue
        artifacts = [a for a in api.json(f"repos/{repository}/actions/runs/{run['id']}/artifacts?name={ARTIFACT}")["artifacts"] if a["name"] == ARTIFACT and not a["expired"]]
        if len(artifacts) != 1:
            reason = f"{name} has {len(artifacts)} records of a validated tree"
            continue
        with zipfile.ZipFile(io.BytesIO(api.bytes(f"repos/{repository}/actions/artifacts/{artifacts[0]['id']}/zip"))) as archive:
            validated = json.loads(archive.read(FILE))
        if validated["format"] != 1 or validated["tree"] != tree:
            reason = f"{name} validated the tree {validated['tree']}, not {tree}"
        elif not covers(validated["plan"], needed):
            reason = f"{name} validated only {validated['plan']}, not {needed}"
        else:
            return run["html_url"], f"#{pull_request['number']} validated the same tree in {run['html_url']}"
    return None, reason


def changed_since(before, folder=None):
    """Paths as they are: without -z, Git quotes unusual ones."""
    return [p for p in subprocess.check_output(["git", "diff", "--name-only", "--no-renames", "-z", before, "HEAD"], cwd=folder, text=True).split("\0") if p]


class GitHub:
    def __init__(self, token):
        self.token = token

    def bytes(self, path):
        request = urllib.request.Request(f"https://api.github.com/{path}", headers={"Accept": "application/vnd.github+json", "X-GitHub-Api-Version": "2022-11-28"})
        # Not a normal header: those are also sent to the storage that the download of an artifact redirects to.
        request.add_unredirected_header("Authorization", f"Bearer {self.token}")
        with urllib.request.urlopen(request, timeout=30) as response:
            return response.read(10_000_000)

    def json(self, path):
        return json.loads(self.bytes(path))


def main():
    git = lambda *a: subprocess.check_output(["git", *a], text=True).strip()
    commit, tree = git("rev-parse", "HEAD"), git("rev-parse", "HEAD^{tree}")
    plan = {k: os.environ[k.upper()] for k in ("source", "tests", "acceptance")}
    if sys.argv[1:2] == ["record"]:
        with open(FILE, "w", encoding="utf-8") as output:
            json.dump(record(tree, commit, plan), output)
        return
    try:
        changed = changed_since(os.environ["BEFORE"])
        run, reason = find(GitHub(os.environ["GH_TOKEN"]), os.environ["GITHUB_REPOSITORY"], commit, tree, plan, datetime.datetime.now(datetime.timezone.utc), changed)
    except Exception as e:  # Any surprise means that nothing is proven.
        run, reason = None, f"it cannot be determined: {e!r}"
    print(f"Validated before: {'yes' if run else 'no'}, {reason}")
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        print(f"run={run or ''}", file=output)


if __name__ == "__main__":
    main()
