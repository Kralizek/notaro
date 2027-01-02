#!/usr/bin/env python3
"""A report of the test suites that is missing, incomplete, failed or about something else must not become evidence."""
import hashlib, json, pathlib, tempfile, unittest
from unittest import mock

import harness, repository_tests
from repository_tests import Rejected, Reports

SUITE, FRAMEWORK = "Notaro.Engine.Tests", "net10.0"
SOURCE = {"commit": "c0", "tree": "t0", "modified": False}


def trx(outcomes=("Passed", "Passed"), assembly=f"/repo/tests/{SUITE}/bin/Release/{FRAMEWORK}/{SUITE}.dll", summary="Completed", total=None, passed=None):
    results = "".join(f'<UnitTestResult testName="Name{i}(1)" outcome="{o}"><Output><ErrorInfo><Message>because</Message></ErrorInfo></Output></UnitTestResult>' for i, o in enumerate(outcomes))
    methods = "".join(f'<UnitTest><TestMethod codeBase="{assembly}" /></UnitTest>' for _ in outcomes)
    counters = f'total="{len(outcomes) if total is None else total}" passed="{outcomes.count("Passed") if passed is None else passed}"'
    return f'<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>{results}</Results><TestDefinitions>{methods}</TestDefinitions><ResultSummary outcome="{summary}"><Counters {counters} /></ResultSummary></TestRun>'


class Evidence(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.folder = pathlib.Path(temporary.name)
        self.addCleanup(mock.patch.stopall)
        mock.patch.object(repository_tests, "source", lambda: dict(SOURCE)).start()

    def write(self, text=None, entry=None, **manifest):
        text = trx() if text is None else text
        (self.folder / "r.trx").write_text(text)
        entries = [{"suite": SUITE, "framework": FRAMEWORK, "file": "r.trx", "sha256": hashlib.sha256(text.encode()).hexdigest(), "exitCode": 0} | (entry or {})]
        (self.folder / "reports.json").write_text(json.dumps(repository_tests.describe(entries) | manifest))

    def read(self, suite=SUITE, framework=FRAMEWORK):
        return Reports(self.folder).suite(suite, framework)

    def rejected(self, reason, *arguments):
        with self.assertRaisesRegex(Rejected, reason):
            self.read(*arguments)

    def test_a_complete_successful_report_is_evidence(self):
        self.write(trx(("Passed", "NotExecuted")))
        self.assertEqual(self.read().outcomes, {"Name0": ["Passed"], "Name1": ["NotExecuted"]})
        self.write(trx(assembly=rf"D:\a\tests\{SUITE}\bin\Release\{FRAMEWORK}\{SUITE}.dll"))
        self.read()

    def test_reports_about_something_else_are_refused(self):
        for change, reason in (({"source": SOURCE | {"commit": "c1"}}, "source is"), ({"source": SOURCE | {"modified": True}}, "source is"), ({"system": "plan9"}, "system is plan9"),
                               ({"architecture": "riscv"}, "architecture is riscv"), ({"configuration": "Debug"}, "configuration is Debug"), ({"format": 2}, "format is 2")):
            self.write(**change)
            self.rejected(reason)
        # The manifest may claim anything: the report names the tested file.
        for other in (f"/repo/tests/{SUITE}/bin/Debug/{FRAMEWORK}/{SUITE}.dll", f"/repo/tests/{SUITE}/bin/Release/net11.0/{SUITE}.dll", "/repo/tests/Other/bin/Release/net10.0/Other.dll"):
            self.write(trx(assembly=other))
            self.rejected("the report is about")

    def test_a_suite_that_was_skipped_successfully_was_not_executed(self):
        # Like a project that is skipped because of earlier evidence.
        self.write(entry={"sha256": None, "exitCode": 0})
        self.rejected("nothing shows that it was executed")
        (self.folder / "r.trx").unlink()
        self.rejected("nothing shows that it was executed")
        self.write(trx(()))
        self.rejected("the report is about nothing")

    def test_reports_of_a_changed_working_tree_are_not_used_later(self):
        with mock.patch.object(repository_tests, "source", lambda: SOURCE | {"modified": True}):
            self.write()
            self.rejected("working tree with changes")
            self.assertEqual(len(Reports(self.folder, fresh=True).suite(SUITE, FRAMEWORK).outcomes), 2)

    def test_missing_and_damaged_reports_are_refused(self):
        self.rejected("no usable test reports")
        self.write()
        self.rejected("there is no report", SUITE, "net11.0")
        self.rejected("there is no report", "Notaro.Cli.Tests")
        (self.folder / "r.trx").write_text(trx(("Passed",)))
        self.rejected("has changed")
        (self.folder / "r.trx").unlink()
        self.rejected("cannot be read")
        for text in ("", "<TestRun", "<TestRun />"):
            self.write(text)
            self.rejected("cannot be read")
        (self.folder / "reports.json").write_text("[]")
        self.rejected("no usable test reports")

    def test_failed_and_incomplete_runs_are_refused(self):
        self.write(trx(("Passed", "Failed")))
        self.rejected("Name1: Name1(.|\n)*because")
        self.write(entry={"exitCode": 1})
        self.rejected("exit code 1")
        for text in (trx(total=3), trx(passed=1), trx(summary="Aborted"), trx(("NotExecuted",))):
            self.write(text)
            self.rejected("incomplete")
        self.write(trx(()))
        self.rejected("about nothing")

    def test_the_harness_uses_given_reports_and_does_not_run_the_suite(self):
        self.write()
        with mock.patch.object(harness.Unit, "reports", Reports(self.folder)), mock.patch.object(harness.Unit, "known", {}), mock.patch.object(repository_tests, "run_suite", side_effect=AssertionError):
            self.assertEqual(harness.Unit.of(SUITE, FRAMEWORK).outcomes["Name0"], ["Passed"])
            with self.assertRaises(Rejected):
                harness.Unit.of(SUITE, "net11.0")

    def test_every_suite_of_the_repository_is_recorded(self):
        import run
        self.assertEqual({s for s, _ in repository_tests.suites()}, {p.name for p in (harness.REPOSITORY / "tests").iterdir() if (p / f"{p.name}.csproj").exists()})
        self.assertIn(("Notaro.Cli.Tests", "net11.0"), list(repository_tests.suites()))


if __name__ == "__main__":
    unittest.main()
