#!/usr/bin/env python3
"""Compare the manual performance measurements; fail for missing or incorrect results, not timings.

performance-report.py FOLDER COMMIT COVERAGE [PLATFORM]    PLATFORM is a target, such as 'linux x64', or 'all', the default

The measured revision may be older than the names of the scenarios. Its results and its list of required cases are translated.
"""

import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3] / "regression"))
import catalog

MEASUREMENTS = set(catalog.of_kind("measurement"))


def summarize(folder, commit, coverage, platform="all"):
    TARGETS = {t: label for t, label in catalog.TARGETS.items() if platform in ("all", t)}
    if not TARGETS:
        raise SystemExit(f"there is no platform '{platform}'")
    cases = {name: marks for name, marks in catalog.read_coverage(coverage.read_text(), former=True).items() if name.split()[0] in MEASUREMENTS}
    required = {target: set(catalog.applicable(cases, target.split()[0])) for target in TARGETS}
    results = {target: {} for target in TARGETS}
    environments, problems = {}, []
    if {case.split()[0] for case in cases} != MEASUREMENTS:
        problems.append(f"coverage does not define {' and '.join(sorted(MEASUREMENTS))}")
    for path in sorted(folder.rglob("result.json")):
        document = catalog.read_result(path.read_text(), former=True)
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
            name = catalog.case_name(r)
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
    if platform != "all":
        print(f"Only {TARGETS[platform]} was measured, on request.\n")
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
    print("\n## Measured operation wall time (medians of the routes of execution-overhead, operations of store-performance)")
    table("Operation", operations)
    print("\n## Store and runner facts")
    table("Fact", details)
    if problems:
        print("\n**Incomplete or invalid measurements:**\n\n" + "\n".join(f"- {p}" for p in problems))
    return bool(problems)


if __name__ == "__main__":
    sys.exit(summarize(pathlib.Path(sys.argv[1]), sys.argv[2], pathlib.Path(sys.argv[3]), *sys.argv[4:]))
