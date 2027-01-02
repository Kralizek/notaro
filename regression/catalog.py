#!/usr/bin/env python3
"""The names of the acceptance scenarios, which of their cases a validation profile requires, and how results refer to them.
Used by the harness and by the workflows.

catalog.py matrix PROFILE    the jobs of a profile for the SDKs, as the matrix of a workflow
catalog.py reduced COMMIT     fails if coverage.txt requires less than in that commit, unless retired-cases.json gives the reason
catalog.py runners PLATFORM  the runners of 'all' platforms or of one, such as 'linux x64'
"""
import json, pathlib, subprocess, sys

FOLDER = pathlib.Path(__file__).resolve().parent
DOMAINS = json.loads((FOLDER / "scenarios.json").read_text(encoding="utf-8"))
TITLES = {name: title for domain in DOMAINS.values() for name, title in domain["scenarios"].items()}
DOMAIN = {name: key for key, domain in DOMAINS.items() for name in domain["scenarios"]}
KIND = {name: DOMAINS[key].get("kind", "functional") for name, key in DOMAIN.items()}
# Until 1.0.0-alpha.2, scenarios had numbers. Only reports about older revisions need them.
FORMER = json.loads((FOLDER / "former-identifiers.json").read_text(encoding="utf-8"))
# The format of result.json. Files without a number are from the time of the former identifiers.
RESULT_FORMAT = 2
TARGETS = {"linux x64": "Linux x64", "linux arm64": "Linux arm64", "windows x64": "Windows x64", "macos arm64": "macOS arm64"}


PROFILES = json.loads((FOLDER / "profiles.json").read_text(encoding="utf-8"))
SHARDS = ("repository-tests", "engine", "sdk10-vstest", "sdk10-mtp", "sdk11-vstest", "sdk11-mtp", "measurements")
# Cases that stand for named tests of this repository. They test its source, and no files of a release.
REPOSITORY_TESTS = "demonstrated_by_named_tests"


class UnknownNames(ValueError):
    pass


def is_repository_test(case):
    return case.startswith(REPOSITORY_TESTS)


def of_kind(kind):
    return [name for name in TITLES if KIND[name] == kind]


def read_coverage(text, former=False, retired=False):
    """The marks of each required case by its name. The list of an older revision is translated only on request, and only for it may scenarios be unknown."""
    cases = {}
    for line in text.splitlines():
        scenario, *rest = line.split()
        if former and scenario in FORMER:
            scenario = FORMER[scenario]
        if scenario not in TITLES and not retired:
            raise UnknownNames(f"unknown scenario '{scenario}' in the required cases")
        cases[" ".join([scenario, *rest[:3]])] = rest[3:]
    return cases


def applicable(cases, system):
    """Names of the cases that an operating system can show."""
    return [name for name, marks in cases.items() if f"not-on:{system}" not in marks]


def read_result(text, former=False):
    """A result document. One with the former identifiers is never mistaken for a current one: it is refused, or translated on request."""
    document = json.loads(text)
    version = document.get("format")
    if version is None and former:
        for r in document["results"]:
            if r["scenario"] not in FORMER:
                raise UnknownNames(f"unknown scenario '{r['scenario']}' in a result without a format")
            r["scenario"] = FORMER[r["scenario"]]
    elif version != RESULT_FORMAT:
        raise UnknownNames(f"the result has the format {version or 'of the former identifiers'}, not {RESULT_FORMAT}")
    unknown = {r["scenario"] for r in document["results"]} - TITLES.keys()
    if unknown:
        raise UnknownNames(f"unknown scenarios in a result: {', '.join(sorted(unknown))}")
    return document


def case_name(r):
    """Like a line of coverage.txt without its marks."""
    return " ".join([r["scenario"], r["case"], r["sdk"] or "-", r["platform"] or "-"])


def explain(name):
    """A case for people who do not know the list: what it is about, and where it ran."""
    scenario, case, sdk, platform = name.split()[:4]
    where = [f".NET SDK {sdk}" if not sdk.startswith("net") else sdk] * (sdk != "-") + [{"vstest": "VSTest", "mtp": "MTP"}.get(platform, platform)] * (platform != "-")
    return f"{scenario} / {case}" + (f" ({', '.join(where)})" if where else "") + f": {TITLES[scenario]}"


def shard(name):
    """The only shard that a case belongs to. Its properties decide, never the name of its scenario."""
    scenario, case, sdk, platform = name.split()[:4]
    if KIND[scenario] == "measurement":
        return "measurements"
    if is_repository_test(case):
        return "repository-tests"
    return "engine" if platform == "-" else f"sdk{sdk.split('.')[0]}-{platform}"


def coverage_of(profile, target):
    """How much of each functional shard a profile requires of a target: full, smoke, distribution or none."""
    chosen = PROFILES["profiles"][profile]
    sdks = {s: amount for amount, jobs in chosen["sdk"][target].items() for job in jobs for s in job}
    return {"repository-tests": chosen["repository-tests"], "engine": chosen["engine"]} | {s: sdks.get(s, "none") for s in SHARDS if s.startswith("sdk")}


def required(cases, profile, target):
    """Names of the functional cases that a profile requires of a target."""
    amounts = coverage_of(profile, target)
    included = {"full": lambda n: True, "smoke": lambda n: n.split()[1] in PROFILES["smoke"], "distribution": lambda n: DOMAIN[n.split()[0]] == "distribution", "none": lambda n: False}
    return [n for n in applicable(cases, target.split()[0]) if shard(n) != "measurements" and included[amounts[shard(n)]](n)]


def matrix(profile):
    """One job for each group of shards, so that short ones share the preparation of a machine and long ones do not wait for each other."""
    return [{"os": PROFILES["runners"][target], "name": " and ".join(sorted({f"SDK {s[3:5]}" for s in job})) + (f" {job[0][6:].replace('vstest', 'VSTest').replace('mtp', 'MTP')}" if len(job) == 1 else "") + (", smoke" if amount == "smoke" else ""),
             "shards": " ".join(f"--shard {s}" for s in job)} for target, amounts in PROFILES["profiles"][profile]["sdk"].items() for amount, jobs in amounts.items() for job in jobs]


def runners(platform):
    return list(PROFILES["runners"].values()) if platform == "all" else [PROFILES["runners"][platform]]


def reductions(before, after, retired):
    """Cases that a system had to pass before and no longer has to, without a reason. A new name of a case is a reason too."""
    systems = ("linux", "windows", "macos")
    required = lambda coverage: {(system, case) for system in systems for case in applicable(coverage, system)}
    return [f"{case} on {system}" for system, case in sorted(required(before) - required(after)) if not retired.get(case, "").strip()]


def reduced(commit):
    """A required case may disappear on purpose, but never unnoticed. What a case checks is up to the review of its code."""
    before = subprocess.run(["git", "show", f"{commit}:regression/coverage.txt"], cwd=FOLDER, capture_output=True, text=True, check=True).stdout
    found = reductions(read_coverage(before, former=True, retired=True), read_coverage((FOLDER / "coverage.txt").read_text()), json.loads((FOLDER / "retired-cases.json").read_text()))
    if found:
        sys.exit(f"Required in {commit}, but not any more. If that is intended, give the reason in retired-cases.json:\n  " + "\n  ".join(found))
    return "every case that was required before still is, or has a documented reason"


if __name__ == "__main__":
    print(json.dumps({"matrix": matrix, "runners": runners, "reduced": reduced}[sys.argv[1]](sys.argv[2])))
