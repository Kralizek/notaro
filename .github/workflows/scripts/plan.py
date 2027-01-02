#!/usr/bin/env python3
"""Decides which validation a change needs, from the paths that it changes.

Every path belongs to one area, and the needs of all areas are combined. Whatever is unknown, uncertain or decides about the
validation itself needs everything. CI runs the version of this file in the base of a change, so that a change of it cannot
exempt itself. It therefore uses no other file of the repository.
"""
import fnmatch
import json
import os
import pathlib
import subprocess

# Amounts of acceptance, from the least to the most. The names are those of regression/profiles.json.
ACCEPTANCE = ("none", "installation", "pull-request", "comprehensive")
LABEL = "comprehensive-acceptance"
EVERYTHING = {"source": True, "tests": True, "acceptance": "comprehensive"}
LIGHT = {"source": False, "tests": False, "acceptance": "none"}

# The first area with a matching pattern counts. '*' also matches '/'. Checks that take seconds always run: guidance, the tests
# of the scripts and of the harness, and the version of the Dev Container Feature.
AREAS = [
    # The packages and archives contain these, and cannot be built without them.
    ("shipped documents", ["LICENSE", "src/*/README.md"], LIGHT | {"acceptance": "installation"}),
    ("documentation", ["docs/*", "*.md"], LIGHT),
    ("devcontainer", [".devcontainer/*", ".github/workflows/devcontainer.yml", ".github/workflows/copilot-setup-steps.yml"], LIGHT),
    ("performance", [".github/workflows/performance.yml", ".github/workflows/scripts/performance-report.py"], LIGHT),
    ("feature workflow", [".github/workflows/feature.yml", ".github/workflows/scripts/feature-version.py", ".github/workflows/scripts/test-feature-version.py"], LIGHT),
    # The scenarios install with these files, and nothing else uses them.
    ("installers", ["features/*", "actions/*"], LIGHT | {"acceptance": "installation"}),
    ("product", ["src/*", "protocols/*"], EVERYTHING | {"acceptance": "pull-request"}),
    # Acceptance uses the suites only through their reports, which the job of the tests evaluates.
    ("repository tests", ["tests/*"], EVERYTHING | {"acceptance": "none"}),
    ("acceptance", ["regression/*"], EVERYTHING),
    ("release and validation", [".github/workflows/*", ".github/actions/*"], EVERYTHING),
    ("shared configuration", ["Directory.*", "global.json", "*.slnx", ".editorconfig", ".gitattributes", "nuget.config", "NuGet.config"], EVERYTHING),
]


def area_of(path):
    return next(((name, needs) for name, patterns, needs in AREAS if any(fnmatch.fnmatchcase(path, p) for p in patterns)), ("unknown", EVERYTHING))


def combine(needs):
    needs = list(needs)
    return {"source": any(n["source"] for n in needs), "tests": any(n["tests"] for n in needs), "acceptance": max((n["acceptance"] for n in needs), key=ACCEPTANCE.index)}


def git(*args):
    return subprocess.check_output(["git", *args], stderr=subprocess.DEVNULL)


def changed_paths(base):
    """Paths between the base and the checked-out commit, or None if that is uncertain."""
    if not isinstance(base, str) or len(base) != 40 or not all(c in "0123456789abcdef" for c in base):
        return None
    try:
        # The checkout is the actual push or merge commit, not a moving branch name.
        # Missing history, a new branch or a force-push must not silently skip validation.
        git("merge-base", "--is-ancestor", base, "HEAD")
        # Without the detection of renames, moving code to a path of documents still counts as code.
        return [os.fsdecode(p) for p in git("diff", "--name-only", "--no-renames", "-z", base, "HEAD", "--").split(b"\0") if p]
    except (OSError, subprocess.SubprocessError):
        return None


def decide(event_name, event):
    """What has to run, and why."""
    try:
        if event_name == "workflow_dispatch":
            profile = (event.get("inputs") or {}).get("profile", "comprehensive")
            return EVERYTHING | {"acceptance": profile if profile in ACCEPTANCE[2:] else "comprehensive"}, ["started manually"]
        if event_name == "pull_request":
            pull_request = event["pull_request"]
            base, labels = pull_request["base"]["sha"], {label["name"] for label in pull_request.get("labels", [])}
        elif event_name == "push":
            base, labels = event["before"], set()
        else:
            return EVERYTHING, [f"unknown event '{event_name}'"]
    except (KeyError, TypeError, AttributeError) as e:
        return EVERYTHING, [f"unreadable event: {e!r}"]
    if LABEL in labels:
        return EVERYTHING, [f"label '{LABEL}'"]
    paths = changed_paths(base)
    if not paths:
        return EVERYTHING, ["the change cannot be determined" if paths is None else "no changed paths"]
    found = {}
    for path in paths:
        name, needs = area_of(path)
        found.setdefault(name, (needs, []))[1].append(path)
    return combine(needs for needs, _ in found.values()), [f"{name}: {len(p)} changed, such as {p[0]}" for name, (_, p) in found.items()]


def main():
    try:
        event = json.loads(pathlib.Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
        needs, reasons = decide(os.environ["GITHUB_EVENT_NAME"], event)
    except (KeyError, ValueError, OSError) as e:
        needs, reasons = EVERYTHING, [f"no event: {e!r}"]
    print("\n".join([f"Source checks: {needs['source']}, repository tests: {needs['tests']}, acceptance: {needs['acceptance']}", *(f"  {r}" for r in reasons)]))
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        for name, value in needs.items():
            print(f"{name}={json.dumps(value).strip(chr(34))}", file=output)


if __name__ == "__main__":
    main()
