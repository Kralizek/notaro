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
        self.assertTrue(run.coverage_problems(run.SCENARIOS, REQUIRED, [s for s in catalog.SHARDS if s != "sdk11-mtp"]))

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


class Profiles(unittest.TestCase):
    CASES = catalog.read_coverage(run.COVERAGE.read_text())

    def test_the_comprehensive_profile_requires_every_functional_case(self):
        for target in catalog.TARGETS:
            every = [n for n in catalog.applicable(self.CASES, target.split()[0]) if catalog.KIND[n.split()[0]] == "functional"]
            self.assertEqual(catalog.required(self.CASES, "comprehensive", target), every)
            self.assertGreater(len(every), 230)

    def test_every_shard_of_a_profile_has_one_job_on_every_system(self):
        for name, profile in catalog.PROFILES["profiles"].items():
            self.assertEqual(list(profile["sdk"]), list(catalog.TARGETS))
            for target, amounts in profile["sdk"].items():
                shards = sorted(s for jobs in amounts.values() for job in jobs for s in job)
                self.assertEqual(shards, [] if name == "installation" else sorted(s for s in catalog.SHARDS if s.startswith("sdk")), f"{name}, {target}")
        self.assertEqual(list(catalog.PROFILES["runners"]), list(catalog.TARGETS))

    def test_pull_requests_have_the_agreed_coverage(self):
        amounts = {t: [catalog.coverage_of("pull-request", t)[s] for s in ("repository-tests", "engine", "sdk10-vstest", "sdk10-mtp", "sdk11-vstest", "sdk11-mtp")] for t in catalog.TARGETS}
        full, smoke = ["full"] * 2, ["smoke"] * 2
        self.assertEqual(amounts, {"linux x64": full * 3, "linux arm64": full + smoke * 2, "windows x64": full + smoke + full, "macos arm64": full + smoke * 2})

    def test_smoke_coverage_exists_for_every_sdk_and_platform(self):
        for s in (s for s in catalog.SHARDS if s.startswith("sdk")):
            cases = {n.split()[1] for n in catalog.required(self.CASES, "pull-request", "macos arm64") if catalog.shard(n) == s}
            self.assertLessEqual({"dotnet_tool", "cold_warm_mixed_and_forced", "a_verified_composition_replaces_its_command", "interrupted"}, cases, s)
        known = {n.split()[1] for n in self.CASES if catalog.shard(n).startswith("sdk")}
        self.assertLessEqual(set(catalog.PROFILES["smoke"]), known, "a smoke case was renamed or removed")

    def test_smoke_coverage_does_not_shrink_unnoticed(self):
        self.assertEqual(set(catalog.PROFILES["smoke"]), {"dotnet_tool", "cold_warm_mixed_and_forced", "a_verified_composition_replaces_its_command", "solution_source_edited_right_after_it_was_compiled", "variables_in_the_msbuild_server",
                                                          "reuse_is_visible_and_no_warning", "zero_test_exit_code_only_with_a_safe_plan", "incompatible_or_missing_coordinator", "interrupted"})

    def test_less_coverage_than_before_needs_a_reason(self):
        before = catalog.read_coverage("trust-boundary a - -\ntrust-boundary b - -\n".replace("trust-boundary", "cooperative-trust"))
        self.assertEqual(catalog.reductions(before, before, {}), [])
        fewer = catalog.read_coverage("cooperative-trust a - - not-on:windows\n")
        self.assertEqual(catalog.reductions(before, fewer, {}), ["cooperative-trust b - - on linux", "cooperative-trust b - - on macos", "cooperative-trust a - - on windows", "cooperative-trust b - - on windows"])
        self.assertEqual(catalog.reductions(before, fewer, {"cooperative-trust b - -": "it is part of a", "cooperative-trust a - -": " "}), ["cooperative-trust a - - on windows"])
        self.assertEqual(catalog.reductions(fewer, before, {}), [])
        # A whole scenario can be retired as well.
        older = catalog.read_coverage("gone a - - not-on:windows not-on:macos\n", retired=True)
        self.assertEqual((catalog.reductions(older, {}, {}), catalog.reductions(older, {}, {"gone a - -": "merged into another"})), (["gone a - - on linux"], []))

    def test_a_reduced_profile_never_requires_what_the_comprehensive_one_does_not(self):
        for target in catalog.TARGETS:
            sizes = [set(catalog.required(self.CASES, p, target)) for p in ("installation", "pull-request", "comprehensive")]
            self.assertTrue(sizes[0] < sizes[1] <= sizes[2], target)
            self.assertEqual(sizes[1] == sizes[2], target == "linux x64")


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
