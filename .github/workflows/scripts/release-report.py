#!/usr/bin/env python3
"""Writes the acceptance results of a release as Markdown, and fails unless every target passed every required case.

release-report.py FOLDER COMMIT    the folder contains one result.json of regression/run.py per job
"""
import json, pathlib, sys

TARGETS = {"linux x64": "Linux x64", "linux arm64": "Linux arm64", "windows x64": "Windows x64", "macos arm64": "macOS arm64"}
regression = pathlib.Path(__file__).resolve().parents[3] / "regression"
# A case that says nothing about a system carries a mark after its name.
cases = {" ".join(line.split()[:4]): line.split()[4:] for line in (regression / "coverage.txt").read_text().splitlines()
         if line.split()[0] not in {"F04", "F05"}}
required = {t: [n for n, marks in cases.items() if f"not-on:{t.split()[0]}" not in marks] for t in TARGETS}
documents = [json.loads(p.read_text()) for p in sorted(pathlib.Path(sys.argv[1]).rglob("result.json"))]
passed, failed, commits, systems = {a: set() for a in TARGETS}, [], set(), {a: set() for a in TARGETS}
for document in documents:
    target = document["environment"]["system"] + " " + document["environment"]["architecture"]
    commits.add(document["environment"]["commit"])
    systems[target].add(document["environment"]["os"])
    for r in document["results"]:
        if r["scenario"] in {"F04", "F05"}:
            continue  # Performance measurements belong to a separate manual workflow.
        name = " ".join([r["scenario"], r["case"], r["sdk"] or "-", r["platform"] or "-"])
        if r["passed"]:
            passed[target].add(name)
        else:
            failed.append(f"{TARGETS[target]}: failed {name}")

problems = sorted(failed) + [f"{TARGETS[a]}: no passing result for {n}" for a in TARGETS for n in required[a] if n not in passed[a]]
if commits != {sys.argv[2]}:
    problems.append(f"the results belong to {', '.join(sorted(commits)) or 'no commit'}, but the release to {sys.argv[2]}")

print("## Acceptance\n")
print(f"Commit {', '.join(sorted(commits)) or 'unknown'}, tested with the published files.\n")
print("| Scenarios | " + " | ".join(TARGETS.values()) + " |\n| --- |" + " --- |" * len(TARGETS))
for group in "ABCDEF":
    names = [n for n in cases if n[0] == group]
    ids = sorted({n.split()[0] for n in names})
    print(f"| {ids[0]}–{ids[-1]} | " + " | ".join(f"{sum(n in passed[a] for n in names)} of {sum(n in required[a] for n in names)} cases" for a in TARGETS) + " |")
print("| Tested on | " + " | ".join(", ".join(sorted(systems[a])) or "nothing" for a in TARGETS) + " |")
print("\nOther versions of these systems were not tested, including the documented minimum versions. F04 and F05 are measured separately in the manually dispatched Performance workflow, not in this release. F06 is a separate trial in a real repository and no part of this run, see #34 and #35.")
if problems:
    print("\n**Not accepted:**\n\n" + "\n".join(f"- {p}" for p in problems))
sys.exit(1 if problems else 0)
