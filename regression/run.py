#!/usr/bin/env python3
"""Runs acceptance scenarios with the real packages and executable, and reports each by its name.

run.py [--jobs N] [--sdk VERSION]... [--tools FOLDER] [--output FILE] [SCENARIO or DOMAIN]...
run.py --list              names and titles of the scenarios by domain
run.py --shard NAME [--profile NAME]    exactly the cases that coverage.txt requires of a shard, or those that a profile requires here
run.py --write-coverage    after adding, renaming or removing a case on purpose
"""
import argparse, concurrent.futures, datetime, importlib, json, os, pathlib, platform, re, subprocess, sys, tempfile, time, traceback

import catalog, harness, repository_tests, system
from harness import PLATFORMS, SDKS, Tools, run

BEGIN, BEGIN_AT = time.monotonic(), datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds")
SCENARIOS, EXCEPTIONS, MEASUREMENTS = [], {}, catalog.of_kind("measurement")
COVERAGE = pathlib.Path(__file__).with_name("coverage.txt")
KNOWN, DEFERRED = list(catalog.TITLES), catalog.of_kind("external")


class Failure(AssertionError):
    pass


def scenario(identity, *, sdks=SDKS, platforms=PLATFORMS, not_on=None):
    """
    Registers one case of an acceptance scenario, for every SDK and test platform that it depends on. It may return facts to
    report. What an operating system cannot show is listed in not_on with the reason, and in the reviewed coverage.
    """
    if identity not in catalog.TITLES:
        raise KeyError(f"scenarios.json does not contain '{identity}'")

    def register(function):
        EXCEPTIONS[function] = not_on or {}
        for sdk in sdks:
            for kind in platforms:
                SCENARIOS.append((identity, function, sdk, kind))
        return function
    return register


def generic(identity, **options):
    """A scenario without any .NET project."""
    return scenario(identity, sdks=(None,), platforms=(None,), **options)


def unit(identity, suite, *tests, frameworks=("net10.0", "net11.0"), about="", not_on=None):
    """
    Repository tests that show this scenario. They must exist and have passed; their number says nothing. A second group for
    the same scenario and suite, such as one that does not apply everywhere, needs to say what it is about.
    """
    def demonstrated_by_named_tests(tools, framework):
        found = harness.Unit.of(suite, framework)
        for test in tests:
            expect(set(found.outcomes.get(test, ["not executed"])), {"Passed"}, f"{suite}: {test}", found.messages.get(test, ""))
        return {"tests": list(tests)}
    demonstrated_by_named_tests.__name__ = catalog.REPOSITORY_TESTS + "_of_" + suite.replace(".", "_") + (f"_about_{about}" if about else "")
    scenario(identity, sdks=frameworks, platforms=(None,), not_on=not_on)(demonstrated_by_named_tests)


def expect(actual, expected, context, detail=""):
    if actual != expected:
        raise Failure(f"{context}: expected {expected!r}, got {actual!r}\n{detail}")


def describe(case):
    identity, function, sdk, kind = case
    return " ".join([identity, function.__name__, sdk or "-", kind or "-", *(f"not-on:{name}" for name in sorted(EXCEPTIONS.get(function, {})))])


def coverage_problems(registered, required, shards=catalog.SHARDS):
    """Why the registered cases are not what the reviewed list requires. A case that disappears must not look like a success."""
    names, missing = [describe(c) for c in registered], sorted(set(required))
    problems = [f"required, but not registered: {n}" for n in missing if n not in names]
    problems += [f"registered, but not in {COVERAGE.name}: {n}" for n in sorted(set(names)) if n not in required]
    problems += [f"registered twice: {n}" for n in sorted({n for n in names if names.count(n) > 1})]
    covered = {n.split()[0] for n in required}
    problems += [f"no case for {i}" for i in KNOWN if i not in covered and i not in DEFERRED]
    for case in registered:
        if catalog.shard(describe(case)) not in shards:
            problems.append(f"in no shard: {describe(case)}")
    return problems


def unfinished(selected, results):
    """Selected cases without a passing result."""
    passed = {(r["scenario"], r["case"], r["sdk"], r["platform"]) for r in results if r["passed"]}
    return [describe(c) for c in selected if (c[0], c[1].__name__, c[2], c[3]) not in passed]


def execute(case, tools):
    identity, function, sdk, kind = case
    started, facts = time.monotonic(), None
    try:
        arguments = [a for a in (sdk, kind) if a is not None]
        facts = function(tools, *arguments)
        error = None
    except (Failure, repository_tests.Rejected) as e:
        error = str(e)
    except Exception:
        error = traceback.format_exc()
    return {"scenario": identity, "case": function.__name__, "sdk": sdk, "platform": kind, "passed": error is None,
            "observed": "reports" if harness.Unit.reports and catalog.is_repository_test(function.__name__) else "execution", "startedAfter": round(started - BEGIN, 1), "seconds": round(time.monotonic() - started, 1), "facts": facts, "error": error}


def main():
    sys.modules["run"] = sys.modules["__main__"]
    for module in sorted(pathlib.Path(__file__).parent.glob("scenarios_*.py")):
        importlib.import_module(module.stem)
    options = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    options.add_argument("names", nargs="*", metavar="SCENARIO or DOMAIN")
    options.add_argument("--list", action="store_true")
    options.add_argument("--jobs", type=int, default=max(2, (os.cpu_count() or 4) // 3))
    options.add_argument("--sdk", action="append")
    options.add_argument("--case", help="a regular expression for names of cases")
    options.add_argument("--tools", help="reuse this folder with packages and executable, or build them into it when it is empty")
    options.add_argument("--artifacts", help="test the sealed files in this folder, which package.sh or the workflows made from this commit")
    options.add_argument("--test-reports", help="use the reports that repository_tests.py wrote into this folder, instead of running the suites")
    options.add_argument("--output")
    options.add_argument("--shard", action="append", choices=catalog.SHARDS, help="cannot be combined with another selection")
    options.add_argument("--profile", choices=catalog.PROFILES["profiles"], help="only what this validation profile requires of this system")
    options.add_argument("--write-coverage", action="store_true")
    parser, options = options, options.parse_args()
    if options.list:
        for key, domain in catalog.DOMAINS.items():
            print(f"{key}: {domain['title']}\n" + "\n".join(f"  {name}: {title}" for name, title in domain["scenarios"].items()))
        return 0
    unknown = [n for n in options.names if n not in catalog.DOMAINS and n not in catalog.TITLES]
    if unknown:
        parser.error("; ".join(f"'{n}' is now called '{catalog.FORMER[n]}'" if n in catalog.FORMER else f"there is no scenario or domain '{n}', see --list" for n in unknown))
    if options.write_coverage:
        COVERAGE.write_text("".join(f"{line}\n" for line in sorted(map(describe, SCENARIOS))))
        return 0
    if options.shard and (options.names or options.sdk or options.case):
        parser.error("--shard selects all of its cases")
    problems = coverage_problems(SCENARIOS, COVERAGE.read_text().splitlines())
    if problems:
        print("The registered cases differ from the required ones:\n  " + "\n  ".join(problems))
        return 1

    selected = [c for c in SCENARIOS if (not options.names or c[0] in options.names or catalog.DOMAIN[c[0]] in options.names) and (not options.sdk or c[2] not in SDKS or c[2] in options.sdk)
                and (not options.case or re.search(options.case, c[1].__name__)) and (not options.shard or catalog.shard(describe(c)) in options.shard)]
    if options.profile:
        wanted = set(catalog.required(catalog.read_coverage(COVERAGE.read_text()), options.profile, f"{system.NAME} {system.ARCHITECTURE}"))
        selected = [c for c in selected if " ".join(describe(c).split()[:4]) in wanted]
    for c in [c for c in selected if system.NAME in EXCEPTIONS[c[1]]]:
        selected.remove(c)
        print(f"NOT APPLICABLE {describe(c)}: {EXCEPTIONS[c[1]][system.NAME]}", flush=True)
    folder = pathlib.Path(options.tools or tempfile.mkdtemp(prefix="notaro-tools-")).resolve()  # Scenarios run in other folders.
    if options.test_reports:
        harness.Unit.reports = repository_tests.Reports(options.test_reports)
    tools = None
    if not all(catalog.is_repository_test(c[1].__name__) for c in selected):  # Those need no packages and no executable.
        tools = Tools(folder, options.artifacts)
        if not tools.notaro.exists():
            tools.prepare()
    if tools and any(c[0] == "managed-provider-services" for c in selected) and not (folder / "deno").exists():
        tools.prepare_services()

    git = lambda *a: run(["git", *a], harness.REPOSITORY).stdout.strip()
    environment = {"commit": git("rev-parse", "HEAD"), "modified": bool(git("status", "--porcelain")), "os": platform.platform(), "system": system.NAME, "architecture": system.ARCHITECTURE,
                   "version": harness.VERSION, "sdks": sorted({c[2] for c in selected if c[2] in SDKS}), "artifacts": (tools.provenance or tools.check())["checksums"] if tools else None}
    suites = harness.Unit.reports.entries.values() if harness.Unit.reports else []
    timing = {"startedAt": BEGIN_AT, "preparationSeconds": round(time.monotonic() - BEGIN, 1), "parallelCases": options.jobs, "suites": [{k: e.get(k) for k in ("suite", "framework", "startedAt", "seconds")} for e in suites]}
    # Measurements run alone at the end.
    measured = [c for c in selected if c[0] in MEASUREMENTS]
    results = []

    def outcomes():
        with concurrent.futures.ThreadPoolExecutor(options.jobs) as pool:
            for future in concurrent.futures.as_completed([pool.submit(execute, c, tools) for c in selected if c not in measured]):
                yield future.result()
        for c in measured:
            yield execute(c, tools)

    for r in outcomes():
        results.append(r)
        print(f"{'PASS' if r['passed'] else 'FAIL'} {r['scenario']} {r['case']} {r['sdk'] or ''} {r['platform'] or ''} {r['seconds']}s", flush=True)
        if r["error"]:
            print(f"    {catalog.explain(catalog.case_name(r))}\n    on {environment['os']}\n    " + r["error"][-4000:].replace("\n", "\n    "), flush=True)

    results.sort(key=lambda r: (r["scenario"], r["case"], r["sdk"] or "", r["platform"] or ""))
    failed = [r for r in results if not r["passed"]]
    print(f"\n{len(results) - len(failed)} of {len(results)} cases passed, commit {environment['commit'][:12]}{' with changes' if environment['modified'] else ''}, {environment['os']}")
    untested = [i for i in KNOWN if i not in {r["scenario"] for r in results}]
    print(f"Not tested here: {', '.join(untested) if len(untested) < 9 else f'{len(untested)} of {len(KNOWN)} scenarios, which the result file lists' if untested else 'none'}")
    timing["totalSeconds"] = round(time.monotonic() - BEGIN, 1)
    if options.output:
        pathlib.Path(options.output).write_text(json.dumps({"format": catalog.RESULT_FORMAT, "environment": environment, "timing": timing, "profile": options.profile, "shards": options.shard or [], "untested": untested, "results": results}, indent=1))
    if not options.tools:
        system.remove(folder)
    missing = unfinished(selected, results)
    if missing:
        print("Without a passing result:\n  " + "\n  ".join(map(catalog.explain, missing)))
    return 1 if missing or not results else 0


if __name__ == "__main__":
    if not sys.flags.utf8_mode:  # Everything here is UTF-8, whatever the language of the system.
        os.environ["PYTHONUTF8"] = "1"
        sys.exit(subprocess.run([sys.executable, *sys.argv]).returncode)
    sys.exit(main())
