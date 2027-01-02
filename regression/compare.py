#!/usr/bin/env python3
"""cross-platform-portability between machines: compares what the same scenario observed on different architectures. compare.py RESULT-FILE RESULT-FILE..."""
import pathlib, sys

import catalog

documents = [catalog.read_result(pathlib.Path(p).read_text()) for p in sys.argv[1:]]
facts = {d["environment"]["system"] + " " + d["environment"]["architecture"]: r["facts"] for d in documents for r in d["results"] if r["case"] == "platform_is_an_explicit_input" and r["passed"]}
shared, own = {(f["repositoryPreset"], f["filesystemPreset"]) for f in facts.values()}, {f["withPlatform"] for f in facts.values()}
variables = [r["facts"]["environment"] for d in documents for r in d["results"] if r["case"] == "environment_is_an_explicit_input" and r["passed"]]
passed = len(facts) > 1 and len(shared) == 1 and len(own) == len(facts) == len(variables) and len(set(variables)) == 1
print(f"{'PASS' if passed else 'FAIL'} cross-platform-portability across {', '.join(sorted(facts))}: {len(shared)} pair(s) of fingerprints for the two presets, {len(own)} with the platform input, {len(set(variables))} for equal variables")
sys.exit(0 if passed else 1)
