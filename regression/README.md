# Regression and acceptance harness

Runs the scenarios of the [acceptance index](../docs/acceptance.md) with the packed packages and the published executable, in throwaway repositories with real NUnit, xUnit and MSTest projects.

```sh
python3 regression/run.py                      # everything; measurements run alone at the end
python3 regression/run.py E --sdk 11.0.101     # by scenario prefix and SDK
python3 regression/run.py C02 D --output r.json
```

It needs Python 3.11, Git, Deno, both .NET SDKs that `harness.py` pins, Docker, and Linux. Building the files needs x64; on arm64, use `--artifacts`. `--tools FOLDER` keeps the built packages for the next run. Use a new folder after every change: MSBuild servers keep loaded assemblies.

- `--artifacts FOLDER` tests existing files, for example those of a release candidate.
- The result lists every case by scenario ID with commit, operating system, architecture and SDK, and names the scenarios that were not tested.
- A test proves its execution with a marker file. No test report and no Notaro report is trusted for that.
- `coverage.txt` lists every required case. A run fails if the registered cases differ from it, so a lost one cannot look like a success. After an intended change, run `run.py --write-coverage` and review the difference.
- `--shard NAME` runs one part of a gate. CI and the release run all of them; only a release includes `measurements`. `test_run.py` tests the gate itself.
- `demonstrated_by_named_tests_of_...` stands for repository tests that show a scenario, for example fault injection. The case fails if one of them is missing or did not pass.
- `providers/` holds an input and a store in Python and TypeScript, written against the published contracts only.
- F04 and F05 report measurements without thresholds. F04 has the median of three runs per route: without Notaro, and with every combination of generic, native, wrapped, cold, warm, mixed, forced and `--no-build`. Their projects are trivial, so they show overhead and not savings.
