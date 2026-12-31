# Regression and acceptance harness

Runs the scenarios of the [acceptance index](../docs/acceptance.md) with the packed packages and the published executable, in throwaway repositories with real NUnit, xUnit and MSTest projects.

```sh
python3 regression/run.py                      # everything; measurements run alone at the end
python3 regression/run.py E --sdk 11.0.101     # by scenario prefix and SDK
python3 regression/run.py C02 D --output r.json
```

It needs Python 3.11, Git, Deno, both .NET SDKs that `harness.py` pins, and Linux. `--tools FOLDER` keeps the built packages for the next run. Use a new folder after every change: MSBuild servers keep loaded assemblies.

- `--artifacts FOLDER` tests existing files, for example those of a release candidate. F03 needs Docker.
- The result lists every case by scenario ID with commit, operating system, architecture and SDK, and names the scenarios that were not tested.
- A test proves its execution with a marker file. No test report and no Notaro report is trusted for that.
- `demonstrated_by_named_tests` stands for repository tests that show a scenario, for example fault injection. The case fails if one of them is missing or did not pass.
- `providers/` holds an input and a store in Python and TypeScript, written against the published contracts only.
- F04 and F05 report measurements without thresholds. Their projects are trivial, so they show overhead and not savings.
