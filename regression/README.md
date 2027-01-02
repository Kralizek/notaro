# Regression and acceptance harness

Runs the scenarios of the [acceptance index](../docs/acceptance.md) with the packed packages and the published executable, in throwaway repositories with real NUnit, xUnit and MSTest projects.

```sh
python3 regression/run.py                      # everything; measurements run alone at the end
python3 regression/run.py native --sdk 11.0.101   # by domain and SDK
python3 regression/run.py whole-command-reuse store --output r.json   # by scenario and domain
python3 regression/run.py --list   # all names
```

It needs Python 3.11, Git, Deno, Docker and both .NET SDKs that `harness.py` pins. It runs on Linux, Windows and macOS. Docker is not needed on macOS. Windows also needs Go, the Python package `pywinpty`, and Docker with Windows containers. `--tools FOLDER` keeps the built packages for the next run. Use a new folder after every change: MSBuild servers keep loaded assemblies.

- `--artifacts FOLDER` tests existing files instead of building them. They must be sealed and built from the checked-out commit, see `artifacts.py`. All jobs of CI and Release test the same files in this way, which are built once.
- `scenarios.json` names every scenario. Its domain only groups it. A name is not the name of a case, and it does not change when others are added or removed. `former-identifiers.json` maps the numbers that scenarios had until 1.0.0-alpha.2. Results with them are refused; only the performance report translates them.
- The result lists every case by its scenario with commit, operating system, architecture and SDK, and names the scenarios that were not tested.
- A test proves its execution with a marker file. No test report and no Notaro report is trusted for that.
- What differs between operating systems is in `system.py`. A case that one of them cannot show names it in `not_on` with the reason. That is part of `coverage.txt`, and the run prints it.
- `coverage.txt` lists every required case. A run fails if the registered cases differ from it, so a lost one cannot look like a success. After an intended change, run `run.py --write-coverage` and review the difference.
- `coverage.txt` lists every required case. A case that leaves it, or that no longer applies to a system, needs its line (without marks) and the reason in `retired-cases.json`, for example `{"trust x - -": "covered by y"}`. CI compares with the base. It cannot see that a case itself checks less than before, for example because a named test was taken out of it. That is up to the review.
- `--shard NAME` runs one part of a gate. Its functional shards are `repository-tests`, `engine`, and `sdk10` and `sdk11` with `-vstest` or `-mtp`. `--profile NAME` reduces it to what a [validation profile](../docs/development.md#what-ci-runs) requires of this system. Every release needs the profile `comprehensive`, which is everything. Measurements run separately via `--shard measurements` (Actions → Performance). `test_run.py` tests the gate itself.
- `demonstrated_by_named_tests_of_...` stands for repository tests that show a scenario, for example fault injection. The case fails if one of them is missing or did not pass. Without further options, the harness runs each suite itself. `repository_tests.py FOLDER` runs all suites and keeps their reports, and `--test-reports FOLDER` uses them. A report counts only for the same commit without changes, system, architecture, configuration, suite and framework, and only if it is complete and nothing in it failed. A suite that succeeded without writing a report was not executed, and is refused. Results say for each case whether it comes from `execution` or `reports`.
- `providers/` holds an input and a store in Python, TypeScript and, for Windows, Go, written against the published contracts only.
- `handoff.py` records evidence on one system and lets the executables of the others decide about it. `acceptance.yml` does that for all four; on one machine, `record` and `accept` only show that the check itself works.
- The domain `performance` reports measurements without thresholds. `execution-overhead` has the median of three runs per route: without Notaro, and with every combination of generic, native, wrapped, cold, warm, mixed, forced and `--no-build`. Their projects are trivial, so they show overhead and not savings.
