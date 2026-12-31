#!/usr/bin/env python3
"""Writes the acceptance results of a release as Markdown, and fails unless every architecture passed every required case.

release-report.py FOLDER COMMIT    the folder contains one result.json of regression/run.py per job
"""
import json, pathlib, sys

ARCHITECTURES = {"x86_64": "Linux x64", "aarch64": "Linux arm64"}
regression = pathlib.Path(__file__).resolve().parents[3] / "regression"
required = (regression / "coverage.txt").read_text().splitlines()
documents = [json.loads(p.read_text()) for p in sorted(pathlib.Path(sys.argv[1]).rglob("result.json"))]
passed, failed, commits = {a: set() for a in ARCHITECTURES}, [], set()
for document in documents:
    architecture = document["environment"]["architecture"]
    commits.add(document["environment"]["commit"])
    for r in document["results"]:
        name = " ".join([r["scenario"], r["case"], r["sdk"] or "-", r["platform"] or "-"])
        if r["passed"]:
            passed[architecture].add(name)
        else:
            failed.append(f"{ARCHITECTURES[architecture]}: failed {name}")

problems = sorted(failed) + [f"{ARCHITECTURES[a]}: no passing result for {n}" for a in ARCHITECTURES for n in required if n not in passed[a]]
if commits != {sys.argv[2]}:
    problems.append(f"the results belong to {', '.join(sorted(commits)) or 'no commit'}, but the release to {sys.argv[2]}")

print("## Acceptance\n")
print(f"Commit {', '.join(sorted(commits)) or 'unknown'}, tested with the published files.\n")
print("| Scenarios | " + " | ".join(ARCHITECTURES.values()) + " |\n| --- |" + " --- |" * len(ARCHITECTURES))
for group in "ABCDEF":
    names = [n for n in required if n[0] == group]
    ids = sorted({n.split()[0] for n in names})
    print(f"| {ids[0]}–{ids[-1]} | " + " | ".join(f"{sum(n in passed[a] for n in names)} of {len(names)} cases" for a in ARCHITECTURES) + " |")
print("\nNot tested: F06 (needs a trial in another repository), and every other operating system.")
if problems:
    print("\n**Not accepted:**\n\n" + "\n".join(f"- {p}" for p in problems))
sys.exit(1 if problems else 0)
