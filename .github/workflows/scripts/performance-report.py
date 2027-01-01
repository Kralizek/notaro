#!/usr/bin/env python3
"""Compare the manual F04/F05 measurements; fail for missing or incorrect results, not timings."""

import json
import pathlib
import sys

TARGETS = {"linux x64": "Linux x64", "linux arm64": "Linux arm64", "windows x64": "Windows x64", "macos arm64": "macOS arm64"}
MEASUREMENTS = {"F04", "F05"}


def summarize(folder, commit, coverage):
    cases = {" ".join(line.split()[:4]): line.split()[4:] for line in coverage.read_text().splitlines()
             if line.split()[0] in MEASUREMENTS}
    required = {target: {case for case, marks in cases.items() if f"not-on:{target.split()[0]}" not in marks} for target in TARGETS}
    results = {target: {} for target in TARGETS}
    environments, problems = {}, []
    if {case.split()[0] for case in cases} != MEASUREMENTS:
        problems.append("coverage does not define both F04 and F05")
    for path in sorted(folder.rglob("result.json")):
        document = json.loads(path.read_text())
        env = document["environment"]
        target = env["system"] + " " + env["architecture"]
        if target not in TARGETS:
            problems.append(f"unexpected target: {target}")
            continue
        if target in environments:
            problems.append(f"{target}: duplicate result document")
        environments[target] = env
        if env["commit"] != commit or env.get("modified"):
            problems.append(f"{target}: results must be from unmodified commit {commit}, got {env['commit']}")
        for r in document["results"]:
            name = " ".join([r["scenario"], r["case"], r["sdk"] or "-", r["platform"] or "-"])
            if name in results[target]:
                problems.append(f"{target}: duplicate result for {name}")
            if name not in required[target]:
                problems.append(f"{target}: unexpected case {name}")
            if not r["passed"]:
                problems.append(f"{target}: failed {name}")
            elif not r.get("facts"):
                problems.append(f"{target}: no measurement facts for {name}")
            results[target][name] = r
    for target in TARGETS:
        for name in sorted(required[target] - results[target].keys()):
            problems.append(f"{target}: no result for {name}")

    print("# Notaro performance measurements\n")
    print(f"Commit: `{commit}`. All times in seconds; timings are informational, not release thresholds. These are isolated synthetic scenarios, not a forecast of savings.\n")
    print("| Platform | System | Version | SDKs |\n| --- | --- | --- | --- |")
    for target, label in TARGETS.items():
        env = environments.get(target, {})
        print(f"| {label} | {env.get('os', 'not measured')} | {env.get('version', '—')} | {', '.join(env.get('sdks', [])) or '—'} |")

    def table(labels, values):
        print("\n| " + labels + " | " + " | ".join(TARGETS.values()) + " |\n| --- |" + " ---: |" * len(TARGETS))
        for name, row in sorted(values.items()):
            print("| " + name.replace("|", "\\|") + " | " + " | ".join(str(row.get(t, "—")) for t in TARGETS) + " |")

    duration, operations, details = {}, {}, {}
    for target, rows in results.items():
        for name, r in rows.items():
            if not r["passed"]:
                continue
            duration.setdefault(name, {})[target] = r["seconds"]
            for fact, value in (r.get("facts") or {}).items():
                label = f"{name}: {fact}"
                if isinstance(value, dict) and "wallSeconds" in value:
                    operations.setdefault(label, {})[target] = value["wallSeconds"]
                elif isinstance(value, (int, float)):
                    details.setdefault(label, {})[target] = value
    print("\n## Scenario wall time")
    table("Case", duration)
    print("\n## Measured operation wall time (F04 route medians, F05 operations)")
    table("Operation", operations)
    print("\n## Store and runner facts")
    table("Fact", details)
    if problems:
        print("\n**Incomplete or invalid measurements:**\n\n" + "\n".join(f"- {p}" for p in problems))
    return bool(problems)


if __name__ == "__main__":
    sys.exit(summarize(pathlib.Path(sys.argv[1]), sys.argv[2], pathlib.Path(sys.argv[3])))
