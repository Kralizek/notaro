#!/usr/bin/env python3
"""Classify the checked-out event diff; only proven documentation-only changes skip builds."""

import json
import os
import pathlib
import subprocess


def git(*args):
    return subprocess.check_output(["git", *args], stderr=subprocess.DEVNULL)


def needs_full_ci(event_name, event):
    try:
        if event_name == "pull_request":
            base = event["pull_request"]["base"]["sha"]
        elif event_name == "push":
            base = event["before"]
        else:
            return True  # Manual runs and unknown events always validate everything.
        if not isinstance(base, str) or len(base) != 40 or not all(c in "0123456789abcdef" for c in base):
            return True
        # The checkout is the actual push/PR merge commit, not a moving branch name.
        # Missing history, a new branch or a force-push must not silently skip validation.
        git("merge-base", "--is-ancestor", base, "HEAD")
        # Disable rename detection so moving code to a docs path still counts as code.
        paths = git("diff", "--name-only", "--no-renames", "-z", base, "HEAD", "--").split(b"\0")
        changed = [p for p in paths if p]
        return not changed or any(not (p.startswith(b"docs/") or p.endswith(b".md")) for p in changed)
    except (KeyError, TypeError, OSError, subprocess.SubprocessError):
        return True


def main():
    try:
        event = json.loads(pathlib.Path(os.environ["GITHUB_EVENT_PATH"]).read_text())
        full = needs_full_ci(os.environ["GITHUB_EVENT_NAME"], event)
    except (KeyError, ValueError, OSError):
        full = True
    print("Full CI required" if full else "Documentation-only change: guidance checks only")
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        print(f"full={'true' if full else 'false'}", file=output)


if __name__ == "__main__":
    main()
