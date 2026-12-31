#!/usr/bin/env python3
"""The gate itself: a case that is lost must fail it. Needs no packages."""
import importlib, pathlib, unittest

import run
from harness import SDKS

for module in sorted(pathlib.Path(__file__).parent.glob("scenarios_*.py")):
    importlib.import_module(module.stem)

REQUIRED = run.COVERAGE.read_text().splitlines()


def result(case, passed=True):
    return {"scenario": case[0], "case": case[1].__name__, "sdk": case[2], "platform": case[3], "passed": passed}


class Coverage(unittest.TestCase):
    def test_the_registered_cases_are_the_required_ones(self):
        self.assertEqual(run.coverage_problems(run.SCENARIOS, REQUIRED), [])

    def test_a_lost_registration_fails(self):
        for lost in (next(c for c in run.SCENARIOS if c[0] == "D03"), next(c for c in run.SCENARIOS if c[0] == "E05" and c[2] == SDKS[1] and c[3] == "mtp")):
            problems = run.coverage_problems([c for c in run.SCENARIOS if c is not lost], REQUIRED)
            self.assertEqual(problems, [f"required, but not registered: {run.describe(lost)}"])

    def test_a_scenario_cannot_leave_the_list_with_its_cases(self):
        problems = run.coverage_problems([c for c in run.SCENARIOS if c[0] != "C07"], [n for n in REQUIRED if not n.startswith("C07 ")])
        self.assertEqual(problems, ["no case for C07"])

    def test_every_case_belongs_to_one_shard(self):
        self.assertTrue(run.coverage_problems(run.SCENARIOS, REQUIRED, {k: v for k, v in run.SHARDS.items() if k != "sdk11"}))

    def test_a_case_without_a_passing_result_is_unfinished(self):
        some = run.SCENARIOS[:3]
        self.assertEqual(run.unfinished(some, [result(c) for c in some]), [])
        self.assertEqual(run.unfinished(some, [result(some[0]), result(some[1], passed=False)]), [run.describe(c) for c in some[1:]])


if __name__ == "__main__":
    unittest.main()
