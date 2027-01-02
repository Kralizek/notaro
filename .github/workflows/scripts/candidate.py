#!/usr/bin/env python3
"""A release candidate: the files of one run of the Release workflow together with the proof that they were accepted.

candidate.py record FOLDER          after acceptance: writes FOLDER/candidate.json from the environment variables in FIELDS
candidate.py find RUN               checks the run, and prints the ID of its artifact 'release-candidate' for GITHUB_OUTPUT
candidate.py check FOLDER RUN       checks the downloaded candidate, and prints what it contains for GITHUB_OUTPUT
candidate.py eligible FOLDER        fails if the checked candidate must not be released now. Needs the whole history with all tags

The run that publishes either has produced the candidate itself or names the run that did. Both go through the same checks. The
branch may have advanced since: what was validated, and what gets the tag, is the commit of the candidate. It has to be part of the
history of the branch that publishes. The files and the results are then verified like those of any other run.
"""
import json
import os
import pathlib
import re
import subprocess
import sys
import urllib.error
import urllib.request

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import prior

WORKFLOW = ".github/workflows/publish.yml"
ARTIFACT, FILE = "release-candidate", "candidate.json"
WORKFLOWS = ".github/workflows"
CHANNELS = ("stable", "alpha", "beta", "rc")
FIELDS = {"run": r"\d+", "commit": r"[0-9a-f]{40}", "version": r"\d+\.\d+\.\d+(-(alpha|beta|rc)\.\d+)?", "tag": r"v.+", "bump": r"major|minor|patch", "channel": "|".join(CHANNELS),
          "release_notes_start_tag": r"(v[0-9A-Za-z.-]+)?", "files_artifact_id": r"\d+", "files_digest": r"[0-9a-f]{64}", "checksums_sha256": r"[0-9a-f]{64}"}


class Rejected(Exception):
    """This is no candidate for the release."""


def validated(document):
    """The fields, which reach shells and GITHUB_OUTPUT, so nothing but the expected text is allowed."""
    if document.get("format") != 1:
        raise Rejected(f"unknown format {document.get('format')} of {FILE}")
    for name, pattern in FIELDS.items():
        if not isinstance(document.get(name), str) or not re.fullmatch(pattern, document[name]):
            raise Rejected(f"{FILE} has no usable '{name}': {document.get(name)!r}")
    suffix = document["version"].partition("-")[2].partition(".")[0] or "stable"
    if document["tag"] != f"v{document['version']}" or suffix != document["channel"]:
        raise Rejected(f"version {document['version']}, tag {document['tag']} and channel {document['channel']} do not belong together")
    return document


def find(api, repository, run_id, current, branch):
    """The ID of the artifact with the candidate. The current run is still in progress; its jobs depend on each other instead."""
    if not re.fullmatch(r"\d+", run_id):
        raise Rejected(f"'{run_id}' is not the ID of a run, which is the number in its URL")
    run = api.json(f"repos/{repository}/actions/runs/{run_id}")
    expected = {"path": WORKFLOW, "event": "workflow_dispatch", "head_branch": branch}
    if run_id != current:
        expected |= {"status": "completed", "conclusion": "success"}
    for name, value in expected.items():
        if run[name] != value:
            raise Rejected(f"run {run_id} has the {name} {run[name]}, not {value}")
    if run["repository"]["full_name"] != repository or run["head_repository"]["full_name"] != repository:
        raise Rejected(f"run {run_id} belongs to another repository")
    return str(newest(api, repository, run_id, ARTIFACT)["id"])


def artifacts(api, repository, run_id, name):
    return [a for a in api.json(f"repos/{repository}/actions/runs/{run_id}/artifacts?name={name}&per_page=100")["artifacts"] if a["name"] == name and not a["expired"]]


def newest(api, repository, run_id, name):
    """A run that was started again has one of each attempt."""
    found = artifacts(api, repository, run_id, name)
    if not found:
        raise Rejected(f"run {run_id} has no artifact '{name}', or it has expired")
    return max(found, key=lambda a: a["id"])


def check(api, repository, run_id, document):
    candidate = validated(document)
    commit = api.json(f"repos/{repository}/actions/runs/{run_id}")["head_sha"]
    if candidate["run"] != run_id or candidate["commit"] != commit:
        raise Rejected(f"the candidate says that it is from run {candidate['run']} and commit {candidate['commit']}, not from run {run_id} and commit {commit}")
    files = [a for a in artifacts(api, repository, run_id, "release") if str(a["id"]) == candidate["files_artifact_id"]]
    if len(files) != 1:
        raise Rejected(f"the files of the candidate, artifact {candidate['files_artifact_id']}, do not exist in run {run_id}, or they have expired")
    if files[0]["digest"] != f"sha256:{candidate['files_digest']}":
        raise Rejected(f"artifact {files[0]['id']} has the digest {files[0]['digest']}, not sha256:{candidate['files_digest']}")
    return candidate


def started(api, repository, candidate):
    """Whether the files of exactly this candidate are public already. Then the publication may be completed, and no other files may take their place."""
    tag, commit = candidate["tag"], candidate["commit"]
    refs = [r for r in api.json(f"repos/{repository}/git/matching-refs/tags/{tag}") if r["ref"] == f"refs/tags/{tag}"]
    if not refs:
        return False
    if refs[0]["object"]["sha"] != commit:
        raise Rejected(f"the tag {tag} exists already, for {refs[0]['object']['sha']}")
    sums = [a for r in api.json(f"repos/{repository}/releases?per_page=100") if r["tag_name"] == tag for a in r["assets"] if a["name"] == "SHA256SUMS" and a["state"] == "uploaded"]
    if any(a["digest"] != f"sha256:{candidate['checksums_sha256']}" for a in sums):
        raise Rejected(f"{tag} was released already, with other files")
    return bool(sums)  # The tag alone proves nothing about files, so then the usual checks decide.


def eligible(api, repository, candidate, git, head, published):
    """The branch may have advanced, but the validated commit must belong to it, and be the next thing that is released."""
    commit, version = candidate["commit"], candidate["version"]
    if git("merge-base", "--is-ancestor", commit, head)[0]:
        raise Rejected(f"its commit {commit} is not part of the history of {head}")
    if started(api, repository, candidate):
        return f"the publication of {version} has begun with these files and can be completed"
    if version in published():
        raise Rejected(f"NuGet.org has Notaro.Cli {version} already")
    code, newer = git("tag", "--list", "v*", "--no-merged", commit)
    if code or newer:
        raise Rejected(f"{', '.join(newer.split()) or 'something unknown'} was released since from a commit that the candidate does not contain. Validate a new candidate")
    if git("diff", "--quiet", commit, head, "--", WORKFLOWS)[0]:
        raise Rejected(f"{WORKFLOWS} has changed since its commit {commit}. GitHub does not let a workflow tag such a commit, see docs/releasing.md. Validate a new candidate")
    return f"{version} is not released yet, and {commit} can be"


def nuget():
    try:
        with urllib.request.urlopen("https://api.nuget.org/v3-flatcontainer/notaro.cli/index.json", timeout=30) as response:
            return json.load(response)["versions"]
    except urllib.error.HTTPError as e:
        if e.code == 404:
            return []
        raise


def main():
    action, *arguments = sys.argv[1:]
    repository, commit, current = (os.environ[n] for n in ("GITHUB_REPOSITORY", "GITHUB_SHA", "GITHUB_RUN_ID"))
    try:
        if action == "record":
            document = {"format": 1, "run": current, "commit": commit} | {n: os.environ[n.upper()] for n in FIELDS if n not in ("run", "commit")}
            (pathlib.Path(arguments[0]) / FILE).write_text(json.dumps(validated(document), indent=1))
            return 0
        api = prior.GitHub(os.environ["GH_TOKEN"])
        if action == "find":
            output = {"artifact-id": find(api, repository, arguments[0], current, os.environ["GITHUB_REF_NAME"])}
        elif action == "check":
            candidate = check(api, repository, arguments[1], json.loads((pathlib.Path(arguments[0]) / FILE).read_text()))
            output = {name.replace("_", "-"): candidate[name] for name in FIELDS}
        elif action == "eligible":
            def git(*a):
                r = subprocess.run(["git", *a], capture_output=True, text=True)
                return r.returncode, r.stdout.strip()
            candidate = validated(json.loads((pathlib.Path(arguments[0]) / FILE).read_text()))
            # The branch as it is now. The checkout has it as it was when the run started.
            branch = os.environ["GITHUB_REF_NAME"]
            if git("fetch", "--quiet", "--tags", "origin", f"+refs/heads/{branch}:refs/remotes/origin/{branch}")[0]:
                raise Rejected(f"the present state of {branch} is unknown")
            print(eligible(api, repository, candidate, git, f"refs/remotes/origin/{branch}", nuget))
            output = {}
        else:
            raise SystemExit(__doc__)
    except (Rejected, OSError, ValueError, KeyError, TypeError) as e:  # Any surprise means that nothing is proven.
        print(f"Rejected: {e if isinstance(e, Rejected) else repr(e)}", file=sys.stderr)
        return 1
    for name, value in output.items():
        print(f"{name}={value}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
