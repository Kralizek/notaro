#!/usr/bin/env python3
"""A release must not be reported as accepted when a result is missing, failed or belongs to another commit."""
import json, pathlib, subprocess, sys, tempfile, unittest

root = pathlib.Path(__file__).resolve().parents[3]
TARGETS = (("linux", "x64"), ("linux", "arm64"), ("windows", "x64"), ("macos", "arm64"))
REQUIRED = {s: [line.split()[:4] for line in (root / "regression/coverage.txt").read_text().splitlines() if f"not-on:{s}" not in line and line.split()[0] not in {"F04", "F05"}] for s, _ in TARGETS}


def report(change=lambda documents: None):
    documents = [{"environment": {"system": system, "architecture": a, "os": f"{system}-1", "commit": "c0"}, "results": [{"scenario": i, "case": c, "sdk": None if s == "-" else s, "platform": None if p == "-" else p, "passed": True} for i, c, s, p in REQUIRED[system]]} for system, a in TARGETS]
    change(documents)
    with tempfile.TemporaryDirectory() as folder:
        for i, document in enumerate(documents):
            path = pathlib.Path(folder) / str(i) / "result.json"
            path.parent.mkdir()
            path.write_text(json.dumps(document))
        return subprocess.run([sys.executable, pathlib.Path(__file__).with_name("release-report.py"), folder, "c0"], capture_output=True, text=True)


class Report(unittest.TestCase):
    def test_complete_results_are_accepted(self):
        r = report()
        self.assertEqual((r.returncode, "Not accepted" in r.stdout), (0, False), r.stdout + r.stderr)

    def test_measurements_are_reported_separately(self):
        r = report()
        self.assertIn("F01–F03", r.stdout)
        self.assertIn("F04 and F05 are measured separately", r.stdout)
        self.assertNotIn("F01–F05", r.stdout)

    def test_incomplete_results_are_not(self):
        for change, text in ((lambda d: d[0]["results"].pop(), "no passing result for F03"), (lambda d: d.pop(), "macOS arm64: no passing result"),
                             (lambda d: d[0]["results"][0].update(passed=False), "Linux x64: failed A01"), (lambda d: d[1]["environment"].update(commit="c1"), "belong to c0, c1"),
                             (lambda d: [e["environment"].update(commit="c1") for e in d], "belong to c1, but the release to c0"), (lambda d: d.clear(), "no commit")):
            r = report(change)
            self.assertEqual((r.returncode, text in r.stdout), (1, True), r.stdout[-600:] + r.stderr)


class PerformanceReport(unittest.TestCase):
    def measure(self, change=lambda documents: None):
        coverage = root / "regression/coverage.txt"
        required = {s: [line.split()[:4] for line in coverage.read_text().splitlines()
                        if line.split()[0] in {"F04", "F05"} and f"not-on:{s}" not in line] for s, _ in TARGETS}
        documents = [{"environment": {"system": system, "architecture": a, "os": system, "commit": "c0", "version": "0.0.0-regression", "sdks": ["10.0.405", "11.0.101"], "modified": False},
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
                                   folder, "c0", coverage], capture_output=True, text=True)

    def test_comparison_includes_timings(self):
        r = self.measure()
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("0.1 | 0.1 | 0.1 | 0.1", r.stdout)
        self.assertIn("F05 large_store", r.stdout)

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


if __name__ == "__main__":
    unittest.main()
