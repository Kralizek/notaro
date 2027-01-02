#!/usr/bin/env python3
"""Runs acceptance scenarios with the real packages and executable, and reports each by its ID.

run.py [--jobs N] [--sdk VERSION]... [--tools FOLDER] [--output FILE] [SCENARIO-ID or prefix]...
run.py --shard NAME        one functional or measurement shard: exactly the cases that coverage.txt requires of it
run.py --write-coverage    after adding, renaming or removing a case on purpose
"""
import argparse, concurrent.futures, importlib, json, os, pathlib, platform, re, subprocess, sys, tempfile, time, traceback

import harness, system
from harness import PLATFORMS, SDKS, Tools, run

SCENARIOS, EXCEPTIONS, MEASUREMENTS = [], {}, ("F04", "F05")
COVERAGE = pathlib.Path(__file__).with_name("coverage.txt")
KNOWN = [f"{group}{i:02}" for group, count in {"A": 8, "B": 13, "C": 10, "D": 7, "E": 10, "F": 6}.items() for i in range(1, count + 1)]
DEFERRED = {"F06": "a separate trial in a real repository, see #34 and #35"}
# What each job of a gate must run. Pull requests and releases run functional shards; the manual Performance workflow runs measurements.
NATIVE = lambda sdk: lambda c: c[0][0] in "BE" and c[2] == sdk
SHARDS = {
    "engine": lambda c: c[0][0] in "ABCD" and c[2] not in SDKS or c[0] in ("F01", "F02", "F03"),
    "sdk10": NATIVE(SDKS[0]),
    "sdk11": NATIVE(SDKS[1]),
    "measurements": lambda c: c[0] in MEASUREMENTS,
}


class Failure(AssertionError):
    pass


def scenario(identity, *, sdks=SDKS, platforms=PLATFORMS, not_on=None):
    """
    Registers one case of an acceptance scenario, for every SDK and test platform that it depends on. It may return facts to
    report. What an operating system cannot show is listed in not_on with the reason, and in the reviewed coverage.
    """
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
            expect(set(found.get(test, ["not executed"])), {"Passed"}, f"{suite}: {test}", harness.Unit.messages.get((suite, framework, test), ""))
        return {"tests": list(tests)}
    demonstrated_by_named_tests.__name__ += "_of_" + suite.replace(".", "_") + (f"_about_{about}" if about else "")
    scenario(identity, sdks=frameworks, platforms=(None,), not_on=not_on)(demonstrated_by_named_tests)


def expect(actual, expected, context, detail=""):
    if actual != expected:
        raise Failure(f"{context}: expected {expected!r}, got {actual!r}\n{detail}")


def describe(case):
    identity, function, sdk, kind = case
    return " ".join([identity, function.__name__, sdk or "-", kind or "-", *(f"not-on:{name}" for name in sorted(EXCEPTIONS.get(function, {})))])


def coverage_problems(registered, required, shards=SHARDS):
    """Why the registered cases are not what the reviewed list requires. A case that disappears must not look like a success."""
    names, missing = [describe(c) for c in registered], sorted(set(required))
    problems = [f"required, but not registered: {n}" for n in missing if n not in names]
    problems += [f"registered, but not in {COVERAGE.name}: {n}" for n in sorted(set(names)) if n not in required]
    problems += [f"registered twice: {n}" for n in sorted({n for n in names if names.count(n) > 1})]
    covered = {n.split()[0] for n in required}
    problems += [f"no case for {i}" for i in KNOWN if i not in covered and i not in DEFERRED]
    for case in registered:
        jobs = [name for name, selects in shards.items() if selects(case)]
        if len(jobs) != 1:
            problems.append(f"in {len(jobs)} shards instead of one: {describe(case)}")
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
    except Failure as e:
        error = str(e)
    except Exception:
        error = traceback.format_exc()
    return {"scenario": identity, "case": function.__name__, "sdk": sdk, "platform": kind, "passed": error is None, "seconds": round(time.monotonic() - started, 1), "facts": facts, "error": error}


def main():
    sys.modules["run"] = sys.modules["__main__"]
    for module in sorted(pathlib.Path(__file__).parent.glob("scenarios_*.py")):
        importlib.import_module(module.stem)
    options = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    options.add_argument("ids", nargs="*")
    options.add_argument("--jobs", type=int, default=max(2, (os.cpu_count() or 4) // 3))
    options.add_argument("--sdk", action="append")
    options.add_argument("--case")
    options.add_argument("--tools", help="reuse this folder with packages and executable, or build them into it when it is empty")
    options.add_argument("--artifacts", help="test the files in this folder, which package.sh or a release made")
    options.add_argument("--output")
    options.add_argument("--shard", action="append", choices=SHARDS, help="cannot be combined with another selection")
    options.add_argument("--write-coverage", action="store_true")
    parser, options = options, options.parse_args()
    if options.write_coverage:
        COVERAGE.write_text("".join(f"{line}\n" for line in sorted(map(describe, SCENARIOS))))
        return 0
    if options.shard and (options.ids or options.sdk or options.case):
        parser.error("--shard selects all of its cases")
    problems = coverage_problems(SCENARIOS, COVERAGE.read_text().splitlines())
    if problems:
        print("The registered cases differ from the required ones:\n  " + "\n  ".join(problems))
        return 1

    selected = [c for c in SCENARIOS if (not options.ids or any(c[0].startswith(i) for i in options.ids)) and (not options.sdk or c[2] not in SDKS or c[2] in options.sdk)
                and (not options.case or re.search(options.case, c[1].__name__)) and (not options.shard or any(SHARDS[s](c) for s in options.shard))]
    for c in [c for c in selected if system.NAME in EXCEPTIONS[c[1]]]:
        selected.remove(c)
        print(f"NOT APPLICABLE {describe(c)}: {EXCEPTIONS[c[1]][system.NAME]}", flush=True)
    folder = pathlib.Path(options.tools or tempfile.mkdtemp(prefix="notaro-tools-")).resolve()  # Scenarios run in other folders.
    tools = Tools(folder, options.artifacts)
    if not tools.notaro.exists():
        tools.prepare()

    git = lambda *a: run(["git", *a], harness.REPOSITORY).stdout.strip()
    environment = {"commit": git("rev-parse", "HEAD"), "modified": bool(git("status", "--porcelain")), "os": platform.platform(), "system": system.NAME, "architecture": system.ARCHITECTURE,
                   "version": harness.VERSION, "sdks": sorted({c[2] for c in selected if c[2] in SDKS})}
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
            print("    " + r["error"][-4000:].replace("\n", "\n    "), flush=True)

    results.sort(key=lambda r: (r["scenario"], r["case"], r["sdk"] or "", r["platform"] or ""))
    failed = [r for r in results if not r["passed"]]
    print(f"\n{len(results) - len(failed)} of {len(results)} cases passed, commit {environment['commit'][:12]}{' with changes' if environment['modified'] else ''}, {environment['os']}")
    untested = [i for i in KNOWN if i not in {r["scenario"] for r in results}]
    print(f"Not tested here: {' '.join(untested) or 'none'}")
    if options.output:
        pathlib.Path(options.output).write_text(json.dumps({"environment": environment, "shards": options.shard or [], "untested": untested, "results": results}, indent=1))
    if not options.tools:
        system.remove(folder)
    missing = unfinished(selected, results)
    if missing:
        print("Without a passing result:\n  " + "\n  ".join(missing))
    return 1 if missing or not results else 0


if __name__ == "__main__":
    if not sys.flags.utf8_mode:  # Everything here is UTF-8, whatever the language of the system.
        os.environ["PYTHONUTF8"] = "1"
        sys.exit(subprocess.run([sys.executable, *sys.argv]).returncode)
    sys.exit(main())
