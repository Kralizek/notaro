#!/usr/bin/env python3
"""A release must not be reported as accepted when a result is missing, failed or belongs to another commit."""
import json, pathlib, subprocess, sys, tempfile, unittest

root = pathlib.Path(__file__).resolve().parents[3]
TARGETS = (("linux", "x64"), ("linux", "arm64"), ("windows", "x64"), ("macos", "arm64"))
REQUIRED = {s: [line.split()[:4] for line in (root / "regression/coverage.txt").read_text().splitlines() if f"not-on:{s}" not in line] for s, _ in TARGETS}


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

    def test_incomplete_results_are_not(self):
        for change, text in ((lambda d: d[0]["results"].pop(), "no passing result for F05"), (lambda d: d.pop(), "macOS arm64: no passing result"),
                             (lambda d: d[0]["results"][0].update(passed=False), "Linux x64: failed A01"), (lambda d: d[1]["environment"].update(commit="c1"), "belong to c0, c1"),
                             (lambda d: [e["environment"].update(commit="c1") for e in d], "belong to c1, but the release to c0"), (lambda d: d.clear(), "no commit")):
            r = report(change)
            self.assertEqual((r.returncode, text in r.stdout), (1, True), r.stdout[-600:] + r.stderr)


if __name__ == "__main__":
    unittest.main()
