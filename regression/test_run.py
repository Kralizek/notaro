#!/usr/bin/env python3
"""The gate itself: a case that is lost must fail it. Needs no packages."""
import importlib, json, os, pathlib, tempfile, unittest
from unittest import mock

import catalog, run
from harness import SDKS, Tools, Workspace

for module in sorted(pathlib.Path(__file__).parent.glob("scenarios_*.py")):
    importlib.import_module(module.stem)

REQUIRED = run.COVERAGE.read_text().splitlines()


def result(case, passed=True):
    return {"scenario": case[0], "case": case[1].__name__, "sdk": case[2], "platform": case[3], "passed": passed}


class Coverage(unittest.TestCase):
    def test_the_registered_cases_are_the_required_ones(self):
        self.assertEqual(run.coverage_problems(run.SCENARIOS, REQUIRED), [])

    def test_a_lost_registration_fails(self):
        for lost in (next(c for c in run.SCENARIOS if c[0] == "competing-publishers"), next(c for c in run.SCENARIOS if c[0] == "unbuilt-and-watched-runs" and c[2] == SDKS[1] and c[3] == "mtp")):
            problems = run.coverage_problems([c for c in run.SCENARIOS if c is not lost], REQUIRED)
            self.assertEqual(problems, [f"required, but not registered: {run.describe(lost)}"])

    def test_a_scenario_cannot_leave_the_list_with_its_cases(self):
        problems = run.coverage_problems([c for c in run.SCENARIOS if c[0] != "store-state-model"], [n for n in REQUIRED if not n.startswith("store-state-model ")])
        self.assertEqual(problems, ["no case for store-state-model"])

    def test_every_case_belongs_to_one_shard(self):
        self.assertTrue(run.coverage_problems(run.SCENARIOS, REQUIRED, {k: v for k, v in run.SHARDS.items() if k != "sdk11"}))

    def test_a_case_without_a_passing_result_is_unfinished(self):
        some = run.SCENARIOS[:3]
        self.assertEqual(run.unfinished(some, [result(c) for c in some]), [])
        self.assertEqual(run.unfinished(some, [result(some[0]), result(some[1], passed=False)]), [run.describe(c) for c in some[1:]])


class Names(unittest.TestCase):
    def test_every_former_identifier_has_exactly_one_successor(self):
        former = [f"{group}{i:02}" for group, count in {"A": 8, "B": 13, "C": 10, "D": 7, "E": 10, "F": 6}.items() for i in range(1, count + 1)]
        self.assertEqual(list(catalog.FORMER), former)
        self.assertEqual(len(set(catalog.FORMER.values())), len(former))
        self.assertLessEqual(set(catalog.FORMER.values()), set(catalog.TITLES))

    def test_names_describe_scenarios_and_are_not_those_of_cases(self):
        cases = {c[1].__name__.replace("_", "-") for c in run.SCENARIOS}
        for name in [*catalog.TITLES, *catalog.DOMAINS]:
            self.assertRegex(name, "^[a-z]+(-[a-z]+)*$")
            self.assertNotIn(name, cases)
        self.assertEqual(set(catalog.TITLES) & set(catalog.DOMAINS), set())

    def test_the_specification_has_every_scenario_in_its_document(self):
        for domain in catalog.DOMAINS.values():
            text = (run.harness.REPOSITORY / "docs/acceptance" / domain["specification"]).read_text()
            for name in domain["scenarios"]:
                self.assertEqual(text.count(f"| `{name}` |"), 1, name)

    def test_results_with_former_identifiers_are_not_mistaken_for_current_ones(self):
        former = json.dumps({"environment": {}, "results": [{"scenario": "F04", "case": "cost_and_savings"}]})
        with self.assertRaises(catalog.UnknownNames):
            catalog.read_result(former)
        self.assertEqual(catalog.read_result(former, former=True)["results"][0]["scenario"], "execution-overhead")
        for document in ({"format": 3, "results": []}, {"results": [{"scenario": "X01"}]}, {"format": 2, "results": [{"scenario": "F04"}]}):
            with self.assertRaises(catalog.UnknownNames):
                catalog.read_result(json.dumps(document), former=True)
        with self.assertRaises(catalog.UnknownNames):
            catalog.read_coverage("F04 cost_and_savings - -")


class Packages(unittest.TestCase):
    def test_a_machine_without_a_package_cache_can_run_the_scenarios(self):
        """The release accepts its files on machines that have never built anything."""
        with tempfile.TemporaryDirectory() as folder:
            for cache, expected in ((folder, True), (folder + "/missing", False)):
                with mock.patch.dict(os.environ, {"NUGET_PACKAGES": cache}):
                    w = Workspace(Tools(folder), SDKS[0], "vstest")
                try:
                    self.assertEqual("fallbackPackageFolders" in (w.base / "nuget.config").read_text(), expected)
                finally:
                    w.close()


if __name__ == "__main__":
    unittest.main()
