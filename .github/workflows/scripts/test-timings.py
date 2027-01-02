#!/usr/bin/env python3
"""The timings stay comparable: waiting and work are separate, and unfinished and skipped jobs do not count."""

import pathlib
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import timings


def job(name, created, started, completed, conclusion="success", status="completed"):
    at = lambda s: s is not None and f"2027-01-02T10:{s // 60:02}:{s % 60:02}Z" or None
    return {"name": name, "labels": ["ubuntu-24.04"], "status": status, "conclusion": conclusion, "created_at": at(created), "started_at": at(started), "completed_at": at(completed),
            "steps": [{"name": "work", "conclusion": conclusion, "started_at": at(started), "completed_at": at(completed)}]}


class Timings(unittest.TestCase):
    def describe(self, jobs, results=()):
        run = {"id": 1, "run_attempt": 2, "path": "p", "event": "e", "head_branch": "b", "head_sha": "c"}
        return timings.describe(run, jobs, results, {"acceptance": "pull-request"})

    def test_waiting_is_separate_from_work(self):
        found = self.describe([job("a", 0, 5, 65), job("b", 70, 100, 160, "failure"), job("skipped", 0, 0, 0, "skipped"), job("this", 160, 161, None, None, "in_progress")])
        self.assertEqual(found["totals"], {"jobs": 2, "runnerSeconds": 120, "wallSeconds": 160, "longestWaitingSeconds": 30})
        self.assertEqual((found["jobs"][0]["steps"][0]["seconds"], found["attempt"]), (60, 2))

    def test_a_job_that_was_cancelled_while_waiting_took_no_time(self):
        found = self.describe([job("a", 0, 5, 65), job("b", 0, None, 70, "cancelled")])
        self.assertEqual(found["totals"], {"jobs": 2, "runnerSeconds": 60, "wallSeconds": 70, "longestWaitingSeconds": 5})

    def test_cases_keep_how_they_were_observed(self):
        case = {"scenario": "s", "case": "c", "sdk": None, "platform": None, "passed": True, "observed": "reports", "startedAfter": 1.0, "seconds": 2.0, "facts": {"large": "x"}}
        (job_,) = self.describe([], [("result engine", {"environment": {"commit": "c"}, "timing": {"parallelCases": 3}, "profile": "comprehensive", "shards": ["engine"], "results": [case]})])["acceptance"]
        self.assertEqual((job_["cases"][0]["observed"], job_["timing"]["parallelCases"], "facts" in job_["cases"][0]), ("reports", 3, False))


if __name__ == "__main__":
    unittest.main()
