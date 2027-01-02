#!/usr/bin/env python3
"""The only check that has to be required: every planned job has succeeded, and only jobs without a plan were skipped.

gate.py    reads the results of the jobs from NEEDS, which is toJSON(needs), with the plan among the outputs of the job 'plan'
"""
import json
import os
import sys

# The plan decides about these. All other jobs always have to succeed.
PLANNED = {"test": lambda p: p["tests"] == "true", "artifacts": lambda p: p["acceptance"] != "none", "acceptance": lambda p: p["acceptance"] != "none"}


def problems(needs):
    plan = needs.get("plan", {})
    outputs = plan.get("outputs") or {}
    if plan.get("result") != "success" or outputs.get("tests") not in ("true", "false") or outputs.get("acceptance") not in ("none", "installation", "pull-request", "comprehensive"):
        return ["there is no valid plan"]
    found = [f"{job} is not among the results" for job in ("source", *PLANNED) if job not in needs]
    for job, state in needs.items():
        wanted = PLANNED.get(job, lambda _: True)(outputs)
        if state["result"] != "success" and (wanted or state["result"] != "skipped"):
            found.append(f"{job}: {state['result']}" + ("" if wanted else ", although it was not planned"))
    return found


if __name__ == "__main__":
    found = problems(json.loads(os.environ["NEEDS"]))
    print("\n".join(found) or "Every planned job has succeeded")
    sys.exit(1 if found else 0)
