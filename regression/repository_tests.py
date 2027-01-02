#!/usr/bin/env python3
"""Runs the test suites of this repository and keeps their reports, so that acceptance can rely on them without a second run.

repository_tests.py FOLDER [--no-build]    every suite on each of its frameworks, one after the other. Fails if one fails,
                                           after all of them have run

A report counts only for the source, system and architecture that it was recorded on, if it is complete and nothing in it failed.

A report says that the tests were executed. Evidence of an earlier validation says something else: a project that is skipped because
of it writes no report, and this must never be taken for an execution. Whoever wants to accept it has to do that explicitly.
"""
import argparse, collections, datetime, hashlib, json, pathlib, platform, re, subprocess, sys, time
import xml.etree.ElementTree as ET

import system
from artifacts import REPOSITORY, source

CONFIGURATION, MANIFEST = "Release", "reports.json"
TRX = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
Suite = collections.namedtuple("Suite", "outcomes messages")


class Rejected(Exception):
    """This report is no evidence for what somebody wants to know."""


def suites():
    """Every test project with its frameworks."""
    for project in sorted((REPOSITORY / "tests").glob("*/*.csproj")):
        for framework in re.search(r"<TargetFrameworks?>([^<]+)</TargetFrameworks?>", project.read_text())[1].split(";"):
            yield project.stem, framework


def run_suite(suite, framework, folder, build=True):
    """Runs one suite and describes its report. The entry says what happened, and never that it is good."""
    name = f"{suite}.{framework}.trx"
    started, started_at = time.monotonic(), datetime.datetime.now(datetime.timezone.utc).isoformat(timespec="seconds")
    r = subprocess.run(["dotnet", "test", f"tests/{suite}", "-c", CONFIGURATION, "-f", framework, *([] if build else ["--no-build"]), "--logger", f"trx;LogFileName={name}", "--results-directory", str(folder)],
                       cwd=REPOSITORY, capture_output=True, text=True, stdin=subprocess.DEVNULL, timeout=1200)
    report = folder / name
    return {"suite": suite, "framework": framework, "file": name, "sha256": hashlib.sha256(report.read_bytes()).hexdigest() if report.exists() else None,
            "exitCode": r.returncode, "startedAt": started_at, "seconds": round(time.monotonic() - started, 1)}, r.stdout + r.stderr


def describe(entries):
    return {"format": 1, "source": source(), "system": system.NAME, "architecture": system.ARCHITECTURE, "os": platform.platform(), "configuration": CONFIGURATION, "reports": entries}


class Reports:
    """The reports in a folder, after checking that they were recorded here and for this source."""

    def __init__(self, folder, fresh=False):
        """Fresh reports were recorded a moment ago by this process. Others could be older than the last change."""
        self.folder = pathlib.Path(folder)
        try:
            manifest = json.loads((self.folder / MANIFEST).read_text())
            found = {k: manifest[k] for k in ("format", "source", "system", "architecture", "configuration")}
            self.entries = {(e["suite"], e["framework"]): e for e in manifest["reports"]}
            if len(self.entries) != len(manifest["reports"]):
                raise Rejected("a suite has two reports")
        except (OSError, ValueError, KeyError, TypeError) as e:
            raise Rejected(f"{self.folder} has no usable test reports: {e!r}")
        expected = {"format": 1, "source": source(), "system": system.NAME, "architecture": system.ARCHITECTURE, "configuration": CONFIGURATION}
        if found != expected:
            raise Rejected("the test reports are about something else: " + ", ".join(f"{k} is {found[k]}, not {expected[k]}" for k in expected if found[k] != expected[k]))
        if found["source"]["modified"] and not fresh:
            raise Rejected("the test reports belong to a working tree with changes, which could be others than now")

    def suite(self, suite, framework):
        """Outcomes by the name of the test, and messages of those that have one."""
        entry, context = self.entries.get((suite, framework)), f"{suite} on {framework}"
        if entry is None:
            raise Rejected(f"{context}: there is no report")
        if entry["sha256"] is None:
            raise Rejected(f"{context}: it wrote no report, so nothing shows that it was executed, although it ended with exit code {entry['exitCode']}")
        try:
            content = (self.folder / entry["file"]).read_bytes()
            if hashlib.sha256(content).hexdigest() != entry["sha256"]:
                raise Rejected(f"{context}: the report has changed")
            root = ET.fromstring(content)
            results, summary = list(root.iter(f"{TRX}UnitTestResult")), root.find(f"{TRX}ResultSummary")
            counters = {k: int(v) for k, v in summary.find(f"{TRX}Counters").attrib.items()}
            tested = {m.get("codeBase").replace("\\", "/") for m in root.iter(f"{TRX}TestMethod")}
            total, passed = counters["total"], counters["passed"]
        except (OSError, ET.ParseError, AttributeError, KeyError, ValueError, TypeError) as e:
            raise Rejected(f"{context}: the report cannot be read: {e!r}")
        # What the report itself says about the tested file, whatever the manifest claims.
        assembly = f"/tests/{suite}/bin/{CONFIGURATION}/{framework}/{suite}.dll"
        if not tested or not all(t.endswith(assembly) for t in tested):
            raise Rejected(f"{context}: the report is about {', '.join(sorted(tested)) or 'nothing'}")
        outcomes, messages = {}, {}
        for t in results:
            name = re.split(r"[(]", t.get("testName"))[0].split(".")[-1]
            outcomes.setdefault(name, []).append(t.get("outcome"))
            # Without it, a failure that does not repeat could not be explained.
            if error := "\n".join(m.text or "" for m in t.iter(f"{TRX}Message")).strip():
                messages[name] = f"{t.get('testName')} after {t.get('duration')}\n{error}"
        failed = sorted(n for n, o in outcomes.items() if set(o) - {"Passed", "NotExecuted"})
        if failed or entry["exitCode"] != 0:
            raise Rejected(f"{context}: the suite failed with exit code {entry['exitCode']}" + "".join(f"\n{n}: {messages.get(n, '')}" for n in failed))
        if summary.get("outcome") != "Completed" or total != len(results) or not passed or passed != sum(o.count("Passed") for o in outcomes.values()):
            raise Rejected(f"{context}: the report is incomplete: {summary.get('outcome')}, {len(results)} results, counters {counters}")
        return Suite(outcomes, messages)


def record(folder, chosen, build=True, report=print):
    folder.mkdir(parents=True, exist_ok=True)
    entries = []
    for suite, framework in chosen:
        entry, output = run_suite(suite, framework, folder, build)
        entries.append(entry)
        report(f"{'PASS' if entry['exitCode'] == 0 else 'FAIL'} {suite} {framework} {entry['seconds']}s" + ("" if entry["exitCode"] == 0 else f"\n{output[-20000:]}"))
    (folder / MANIFEST).write_text(json.dumps(describe(entries), indent=1))
    return entries


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("folder", type=lambda p: pathlib.Path(p).resolve())
    parser.add_argument("--no-build", action="store_true", help="only right after a build of the same source, as in CI: nothing checks what the existing files were built from")
    options = parser.parse_args()
    if options.folder.exists() and any(options.folder.iterdir()):
        parser.error(f"{options.folder} is not empty")  # Reports of another run must not get mixed in.
    chosen = list(suites())
    entries = record(options.folder, chosen, not options.no_build, lambda line: print(line, flush=True))
    try:
        reports = Reports(options.folder, fresh=True)
        for suite, framework in chosen:
            reports.suite(suite, framework)
    except Rejected as e:
        print(f"Rejected: {e}", file=sys.stderr)
        return 1
    return int(any(e["exitCode"] for e in entries))


if __name__ == "__main__":
    sys.exit(main())
