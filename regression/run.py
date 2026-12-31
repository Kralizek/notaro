#!/usr/bin/env python3
"""Runs acceptance scenarios with the real packages and executable, and reports each by its ID.

run.py [--jobs N] [--sdk VERSION]... [--tools FOLDER] [--output FILE] [SCENARIO-ID or prefix]...
"""
import argparse, concurrent.futures, importlib, json, os, pathlib, platform, re, shutil, sys, tempfile, time, traceback

import harness
from harness import PLATFORMS, SDKS, Tools, run

SCENARIOS, MEASUREMENTS = [], ("F04", "F05")


class Failure(AssertionError):
    pass


def scenario(identity, *, sdks=SDKS, platforms=PLATFORMS):
    """Registers one case of an acceptance scenario, for every SDK and test platform that it depends on. It may return facts to report."""
    def register(function):
        for sdk in sdks:
            for kind in platforms:
                SCENARIOS.append((identity, function, sdk, kind))
        return function
    return register


def generic(identity):
    """A scenario without any .NET project."""
    return scenario(identity, sdks=(None,), platforms=(None,))


def unit(identity, suite, *tests, frameworks=("net10.0", "net11.0")):
    """Repository tests that show this scenario. They must exist and have passed; their number says nothing."""
    def demonstrated_by_named_tests(tools, framework):
        found = harness.Unit.of(suite, framework)
        for test in tests:
            expect(set(found.get(test, ["not executed"])), {"Passed"}, f"{suite}: {test}")
        return {"tests": list(tests)}
    scenario(identity, sdks=frameworks, platforms=(None,))(demonstrated_by_named_tests)


def expect(actual, expected, context, detail=""):
    if actual != expected:
        raise Failure(f"{context}: expected {expected!r}, got {actual!r}\n{detail}")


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
    options = options.parse_args()

    selected = [c for c in SCENARIOS if (not options.ids or any(c[0].startswith(i) for i in options.ids)) and (not options.sdk or c[2] not in SDKS or c[2] in options.sdk)
                and (not options.case or re.search(options.case, c[1].__name__))]
    folder = pathlib.Path(options.tools or tempfile.mkdtemp(prefix="notaro-tools-"))
    tools = Tools(folder, options.artifacts)
    if not tools.notaro.exists():
        tools.prepare()

    git = lambda *a: run(["git", *a], harness.REPOSITORY).stdout.strip()
    environment = {"commit": git("rev-parse", "HEAD"), "modified": bool(git("status", "--porcelain")), "os": platform.platform(), "architecture": platform.machine(),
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
    known = [f"{group}{i:02}" for group, count in {"A": 8, "B": 13, "C": 10, "D": 7, "E": 10, "F": 6}.items() for i in range(1, count + 1)]
    untested = [i for i in known if i not in {r["scenario"] for r in results}]
    print(f"Not tested here: {' '.join(untested) or 'none'}")
    if options.output:
        pathlib.Path(options.output).write_text(json.dumps({"environment": environment, "untested": untested, "results": results}, indent=1))
    if not options.tools:
        shutil.rmtree(folder, ignore_errors=True)
    return 1 if failed or not results else 0


if __name__ == "__main__":
    sys.exit(main())
