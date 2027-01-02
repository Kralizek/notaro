#!/usr/bin/env python3
"""Keeps how long everything in a run of CI or Release took, as JSON, and prints a summary as Markdown.

timings.py RESULTS FILE    RESULTS is the folder with one result.json of regression/run.py per job, and may be missing

With it, two states of the pipeline can be compared later: by job, by step, by test suite and by acceptance case. Waiting for a
runner is separate, because it depends on what else runs at that time. The job that calls this is still running and is left out.
"""
import datetime
import json
import os
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))


def seconds(start, end):
    parse = lambda t: datetime.datetime.fromisoformat(t.replace("Z", "+00:00"))
    return round((parse(end) - parse(start)).total_seconds(), 1) if start and end else None


def describe(run, jobs, results, plan):
    done = [{"name": j["name"], "runner": (j.get("labels") or [None])[0], "conclusion": j["conclusion"], "createdAt": j["created_at"], "startedAt": j["started_at"], "completedAt": j["completed_at"],
             "waitingSeconds": seconds(j["created_at"], j["started_at"]), "seconds": seconds(j["started_at"], j["completed_at"]),
             "steps": [{"name": s["name"], "conclusion": s["conclusion"], "seconds": seconds(s.get("started_at"), s.get("completed_at"))} for s in j.get("steps") or []]}
            for j in jobs if j["status"] == "completed" and j["conclusion"] != "skipped"]
    return {"format": 1, "run": run["id"], "attempt": run["run_attempt"], "workflow": run["path"], "event": run["event"], "branch": run["head_branch"], "commit": run["head_sha"], "tested": os.environ.get("GITHUB_SHA"), "plan": plan,
            "candidate": os.environ.get("CANDIDATE") or None,  # The run that the acceptance below comes from, if it is not this one.
            "jobs": done, "acceptance": [{"job": name, **{k: d.get(k) for k in ("profile", "shards", "timing")}, "environment": d["environment"],
                                         "cases": [{k: r.get(k) for k in ("scenario", "case", "sdk", "platform", "passed", "observed", "startedAfter", "seconds")} for r in d["results"]]} for name, d in results],
            "totals": {"jobs": len(done), "runnerSeconds": round(sum(j["seconds"] or 0 for j in done), 1),
                       "wallSeconds": seconds(min(j["createdAt"] for j in done), max(j["completedAt"] for j in done)) if done else None,
                       "longestWaitingSeconds": max((j["waitingSeconds"] for j in done if j["waitingSeconds"] is not None), default=None)}}


def main():
    import prior
    api, repository, run = prior.GitHub(os.environ["GH_TOKEN"]), os.environ["GITHUB_REPOSITORY"], os.environ["GITHUB_RUN_ID"]
    jobs, page = [], 1
    while True:
        found = api.json(f"repos/{repository}/actions/runs/{run}/jobs?per_page=100&page={page}")["jobs"]
        jobs, page = jobs + found, page + 1
        if len(found) < 100:
            break
    results = [(p.parent.name, json.loads(p.read_text())) for p in sorted(pathlib.Path(sys.argv[1]).rglob("result.json"))]
    document = describe(api.json(f"repos/{repository}/actions/runs/{run}"), jobs, results, json.loads(os.environ.get("PLAN") or "null"))
    pathlib.Path(sys.argv[2]).write_text(json.dumps(document, indent=1))
    totals = document["totals"]
    print(f"\n## Timings\n\n{totals['jobs']} jobs, {totals['runnerSeconds'] / 60:.1f} runner minutes, {(totals['wallSeconds'] or 0) / 60:.1f} minutes from start to end. A job waited up to {(totals['longestWaitingSeconds'] or 0) / 60:.1f} minutes for a runner. Details are in the artifact `timings`.")


if __name__ == "__main__":
    main()
