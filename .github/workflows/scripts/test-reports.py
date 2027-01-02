#!/usr/bin/env python3
"""A change or a release must not be reported as accepted when a result is missing, failed or belongs to another commit."""
import json, pathlib, subprocess, sys, tempfile, unittest

root = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(root / "regression"))
import catalog

TARGETS = (("linux", "x64"), ("linux", "arm64"), ("windows", "x64"), ("macos", "arm64"))
COVERAGE = catalog.read_coverage((root / "regression/coverage.txt").read_text())


def cases(system, kind):
    return [name.split() for name in catalog.applicable(COVERAGE, system) if catalog.KIND[name.split()[0]] == kind]


REQUIRED = {s: cases(s, "functional") for s, _ in TARGETS}


def report(change=lambda documents: None, profile="comprehensive"):
    documents = [{"format": catalog.RESULT_FORMAT, "environment": {"system": system, "architecture": a, "os": f"{system}-1", "commit": "c0", "modified": False, "artifacts": "a0"}, "results": [{"scenario": i, "case": c, "sdk": None if s == "-" else s, "platform": None if p == "-" else p, "passed": True} for i, c, s, p in REQUIRED[system]]} for system, a in TARGETS]
    change(documents)
    with tempfile.TemporaryDirectory() as folder:
        for i, document in enumerate(documents):
            path = pathlib.Path(folder) / str(i) / "result.json"
            path.parent.mkdir()
            path.write_text(json.dumps(document))
        return subprocess.run([sys.executable, pathlib.Path(__file__).with_name("acceptance-report.py"), folder, "c0", "a0", profile], capture_output=True, text=True)


class Report(unittest.TestCase):
    def test_complete_results_are_accepted(self):
        r = report()
        self.assertEqual((r.returncode, "Not accepted" in r.stdout), (0, False), r.stdout + r.stderr)

    def test_a_reduced_profile_is_never_mistaken_for_comprehensive_acceptance(self):
        def reduce(documents):
            for d in documents:
                wanted = set(catalog.required(COVERAGE, "pull-request", f"{d['environment']['system']} {d['environment']['architecture']}"))
                d["results"] = [r for r in d["results"] if catalog.case_name(r) in wanted]

        r = report(reduce, "pull-request")
        self.assertEqual((r.returncode, "no basis for a release" in r.stdout, "not required" in r.stdout), (0, True, True), r.stdout + r.stderr)
        r = report(reduce)
        self.assertEqual((r.returncode, "macOS arm64: no passing result" in r.stdout), (1, True), r.stdout[-600:])
        self.assertNotIn("no basis for a release", report().stdout)
        r = report(lambda d: (reduce(d), d[3]["results"].pop()), "pull-request")
        self.assertEqual(r.returncode, 1)
        self.assertNotEqual(report(profile="other").returncode, 0)

    def test_repository_tests_need_no_files(self):
        def split(documents):
            for d in list(documents):
                tests = [r for r in d["results"] if r["case"].startswith("demonstrated")]
                d["results"] = [r for r in d["results"] if r not in tests]
                documents.append({**d, "environment": {**d["environment"], "artifacts": None}, "results": tests})

        r = report(split)
        self.assertEqual(r.returncode, 0, r.stdout[-600:] + r.stderr)

    def test_measurements_are_reported_separately(self):
        r = report()
        self.assertIn("Distribution and installation", r.stdout)
        self.assertIn("execution-overhead and store-performance are measured separately", r.stdout)
        self.assertNotIn("| Performance |", r.stdout)

    def test_incomplete_results_are_not(self):
        for change, text in ((lambda d: d[0]["results"].pop(), "no passing result for "), (lambda d: d.pop(), "macOS arm64: no passing result"),
                             (lambda d: d[0]["results"][0].update(passed=False), f"Linux x64: failed {REQUIRED['linux'][0][0]} / "), (lambda d: d[1]["environment"].update(commit="c1"), "belong to c0, c1"),
                             (lambda d: [e["environment"].update(commit="c1") for e in d], "belong to c1, not to c0"), (lambda d: d.clear(), "no commit"), (lambda d: d[0].pop("format"), "former identifiers"), (lambda d: d[0]["environment"].update(modified=True), "working tree with changes"), (lambda d: d[0]["environment"].pop("modified"), "working tree with changes"), (lambda d: d[0]["environment"].update(artifacts="a1"), "tested other files"), (lambda d: d[0]["environment"].pop("artifacts"), "tested other files"),
                             (lambda d: d[0].update(results=[r for r in d[0]["results"] if r["case"].startswith("demonstrated")]), "Linux x64: no passing result for ")):
            r = report(change)
            self.assertEqual((r.returncode, text in r.stdout), (1, True), r.stdout[-600:] + r.stderr)


class PerformanceReport(unittest.TestCase):
    def measure(self, change=lambda documents: None, coverage=root / "regression/coverage.txt", platform=()):
        required = {s: cases(s, "measurement") for s, _ in TARGETS}
        documents = [{"format": catalog.RESULT_FORMAT, "environment": {"system": system, "architecture": a, "os": system, "commit": "c0", "version": "0.0.0-regression", "sdks": ["10.0.405", "11.0.101"], "modified": False},
                      "results": [{"scenario": i, "case": c, "sdk": None if s == "-" else s, "platform": None if p == "-" else p,
                                   "passed": True, "seconds": 2.5, "facts": {"lookup": {"wallSeconds": 0.1}}} for i, c, s, p in required[system]]}
                     for system, a in TARGETS]
        change(documents)
        with tempfile.TemporaryDirectory() as folder:
            for i, document in enumerate(documents):
                path = pathlib.Path(folder) / str(i) / "result.json"
                path.parent.mkdir()
                path.write_text(json.dumps(document))
            return subprocess.run([sys.executable, pathlib.Path(__file__).with_name("performance-report.py"),
                                   folder, "c0", coverage, *platform], capture_output=True, text=True)

    def test_comparison_includes_timings(self):
        r = self.measure()
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("0.1 | 0.1 | 0.1 | 0.1", r.stdout)
        self.assertIn("store-performance large_store", r.stdout)

    def test_one_platform_is_complete_without_the_others(self):
        only = lambda documents: documents.__delitem__(slice(1, None))
        target = " ".join(next(iter(TARGETS)))
        r = self.measure(only, platform=[target])
        self.assertEqual((r.returncode, "was measured, on request" in r.stdout), (0, True), r.stdout + r.stderr)
        for platform in ["all"], ["linux riscv"]:
            self.assertEqual(self.measure(only, platform=platform).returncode, 1)
        self.assertIn("unexpected target", self.measure(platform=[target]).stdout)

    def test_missing_failed_or_wrong_revision_is_not_accepted(self):
        for change, message in (
            (lambda d: d[0]["results"].pop(), "no result"),
            (lambda d: d.pop(), "macos arm64: no result"),
            (lambda d: d[0]["results"][0].update(passed=False), "failed"),
            (lambda d: d[0]["results"][0].update(facts={}), "no measurement facts"),
            (lambda d: d[0]["environment"].update(commit="c1"), "unmodified commit c0"),
            (lambda d: d[0]["environment"].update(modified=True), "unmodified commit c0"),
            (lambda d: d.append(d[0]), "duplicate result document"),
        ):
            r = self.measure(change)
            self.assertEqual((r.returncode, message in r.stdout), (1, True), r.stdout + r.stderr)

    def test_a_revision_with_former_identifiers_gives_the_same_report(self):
        former = {new: old for old, new in catalog.FORMER.items()}

        def older(documents):
            for d in documents:
                del d["format"]
                for r in d["results"]:
                    r["scenario"] = former[r["scenario"]]

        with tempfile.TemporaryDirectory() as folder:
            coverage = pathlib.Path(folder) / "coverage.txt"
            coverage.write_text("".join(" ".join([former[name.split()[0]], *name.split()[1:], *marks]) + "\n" for name, marks in COVERAGE.items()))
            r = self.measure(older, coverage)
        self.assertEqual((r.returncode, r.stdout), (0, self.measure().stdout), r.stderr)


if __name__ == "__main__":
    unittest.main()
