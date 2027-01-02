#!/usr/bin/env python3
"""Writes acceptance results as Markdown, and fails unless every target passed every case that the profile requires.

acceptance-report.py FOLDER COMMIT CHECKSUMS PROFILE    the folder contains one result.json of regression/run.py per job. CHECKSUMS is
                                                        the SHA-256 of SHA256SUMS, which says what was tested. A release needs the
                                                        profile 'comprehensive'
"""
import pathlib, sys

regression = pathlib.Path(__file__).resolve().parents[3] / "regression"
sys.path.insert(0, str(regression))
import catalog
from catalog import TARGETS

folder, commit, checksums, profile = sys.argv[1:]
functional = catalog.of_kind("functional")
# A case that says nothing about a system carries a mark after its name.
cases = {name: marks for name, marks in catalog.read_coverage((regression / "coverage.txt").read_text()).items() if name.split()[0] in functional}
every = {t: catalog.applicable(cases, t.split()[0]) for t in TARGETS}
required = {t: catalog.required(cases, profile, t) for t in TARGETS}
passed, failed, commits, systems, reported = {t: set() for t in TARGETS}, [], set(), {t: set() for t in TARGETS}, {t: 0 for t in TARGETS}
for path in sorted(pathlib.Path(folder).rglob("result.json")):
    try:
        document = catalog.read_result(path.read_text())
    except (ValueError, KeyError) as e:
        failed.append(f"{path.parent.name}: {e}")
        continue
    if document["environment"].get("artifacts") != checksums and not all(catalog.is_repository_test(r["case"]) for r in document["results"]):
        failed.append(f"{path.parent.name}: it tested other files than those with the checksums {checksums}")
        continue
    if document["environment"].get("modified") is not False:
        failed.append(f"{path.parent.name}: it tested a working tree with changes")
        continue
    target = document["environment"]["system"] + " " + document["environment"]["architecture"]
    commits.add(document["environment"]["commit"])
    systems[target].add(document["environment"]["os"])
    for r in document["results"]:
        if r["scenario"] not in functional:
            continue  # Performance measurements belong to a separate manual workflow.
        name = catalog.case_name(r)
        if r["passed"]:
            passed[target].add(name)
            reported[target] += r.get("observed") == "reports"
        else:
            failed.append(f"{TARGETS[target]}: failed {catalog.explain(name)}")

problems = sorted(failed) + [f"{TARGETS[t]}: no passing result for {catalog.explain(n)}" for t in TARGETS for n in required[t] if n not in passed[t]]
if commits != {commit}:
    problems.append(f"the results belong to {', '.join(sorted(commits)) or 'no commit'}, not to {commit}")

reduced = required != every
print("## Acceptance" + (f" for the profile {profile}" if reduced else "") + "\n")
print(f"Commit {', '.join(sorted(commits)) or 'unknown'}, tested with the files that have the checksums {checksums}.\n")
if reduced:
    print(f"**This is not comprehensive acceptance and no basis for a release.** {catalog.PROFILES['profiles'][profile]['title']}\n")
print("| Scenarios | " + " | ".join(TARGETS.values()) + " |\n| --- |" + " --- |" * len(TARGETS))
for key, domain in catalog.DOMAINS.items():
    names = [n for n in cases if catalog.DOMAIN[n.split()[0]] == key]
    if names:
        print(f"| {domain['title']} | " + " | ".join(f"{sum(n in passed[t] for n in required[t] if n in names)} of {sum(n in required[t] for n in names)} cases" + (f", {len(set(names) & set(every[t]) - set(required[t]))} not required" if set(names) & set(every[t]) - set(required[t]) else "") for t in TARGETS) + " |")
print("| Of these, shown by reports of test suites | " + " | ".join(f"{reported[t]} cases" for t in TARGETS) + " |")
print("| Tested on | " + " | ".join(", ".join(sorted(systems[t])) or "nothing" for t in TARGETS) + " |")
print("\nThe reports come from executions of the repository test suites on the same commit and system, in the same workflow run. All other cases were executed by the harness. Nothing was accepted because of earlier evidence.")
print(f"\nOther versions of these systems were not tested, including the documented minimum versions. {' and '.join(catalog.of_kind('measurement'))} are measured separately in the manually dispatched Performance workflow, not here. {' and '.join(catalog.of_kind('external'))} is a separate trial and no part of this run, see #34 and #35.")
if problems:
    print("\n**Not accepted:**\n\n" + "\n".join(f"- {p}" for p in problems))
sys.exit(1 if problems else 0)
