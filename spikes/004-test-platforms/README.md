# Spike #4 — VSTest and Microsoft.Testing.Platform integration

Findings for [issue #4](https://github.com/Kralizek/notaro/issues/4). Everything here is throwaway: a stub engine without
fingerprints or a real store, integration packages that are only ever packed to a local folder, and fixtures. It is not a product
architecture, and its wire format is not a proposal.

## Recommendation

| | VSTest (`dotnet test`, MSBuild) | Native MTP (`dotnet test`, SDK 10+) |
| --- | --- | --- |
| Verdict | **GO WITH CONDITIONS** | **GO WITH CONDITIONS** |
| Skip a project successfully | Yes, tests are not started | Yes, the test assembly is not started |
| Definitive outcome per part | Yes (logger + target result) | Yes (in-process observer + exit code) |
| Complete composition | Solutions, solution filters, projects; `--no-build` too | Same, **except `--no-build`** |
| Interception seam | Ordinary MSBuild targets and `VSTest*` properties | `ComputeRunArguments`, the SDK's placeholder for overriding `RunCommand`/`RunArguments` |
| Main risk | Relies on how the SDK's `VSTest` target reads `IsTestProject` | Relies on SDK rules for zero-test runs. On SDK 11, reuse needs every test project in the run to use the integration |

Conditions common to both:

1. **A one-line root hook is committed to the repository** (`Directory.Solution.targets`). A package referenced by test projects
   cannot see its siblings. Without the hook, per-project reuse works but solution compositions are not recorded.
2. **Unrecognised options disable reuse.** Only an allow-list of options known not to select tests is reusable. (The first version
   of the spike did this only on MTP. VSTest blocked known filter options; it now has an allow-list too.)
3. **Unsupported entry points must not fall back to generic attestation** (see [Gaps](#gaps-that-need-a-decision)).

Supported minimum scope: `dotnet test` on a solution, solution filter or project, with SDK-style projects on .NET 10/11 SDKs.
Excluded: traversal projects whose root is not hooked, `--test-modules`, test assemblies passed directly, direct execution of test
executables, and MTP compositions under `--no-build`. On SDK 11, MTP reuse is also excluded with `--no-build`, without the root hook, or
when a test project in the run does not use the integration (see [Exit codes](#exit-codes-on-mtp)).

The table covers runs wrapped by a Notaro parent. Plain `dotnet test` without a parent is assessed separately in
[Standalone use](#standalone-use).

## How it works

Both integrations do nothing unless the parent's endpoint variable is present or the repository enables standalone use.

**Composition.** Before anything is built, the root hook runs `BeforeTargets="VSTest;_MTPBuild"` in the generated solution project and
asks every selected `ProjectReference` to describe itself, once per target framework. The describing target is injected into projects
that do not reference Notaro as well, so uninstrumented test projects are listed and non-test projects are explicitly excluded. If any
project cannot answer, the manifest says it is incomplete. An explicitly invoked project declares itself as the scope. On MTP the
manifest matched the module list in the SDK's own trace file.

**VSTest.** A target before `VSTest` has every effective option available as a property. On a miss it adds a logger and changes nothing
else. On a hit it builds the project as VSTest would have, then sets `IsTestProject=false`, the condition the SDK puts on running tests.

**Where code runs matters.** SDK 11 builds in the MSBuild server by default: a separate, long-lived process. SDK 10 builds inside the CLI
process unless told otherwise. MTP's `ComputeRunArguments` runs inside the CLI process on both.

**MTP.** A target after `ComputeRunArguments` replaces `RunCommand` with a launcher. The decision has to be made there, because the SDK
appends test options at launch and MSBuild never sees them. On a miss the launcher starts the original module. On a hit it is itself a
minimal MTP application that reports an empty session through MTP's public API, so the SDK's handshake is genuine.

## Evidence

[`evidence/MATRIX.md`](evidence/MATRIX.md) lists every experiment with exit codes; the JSON files hold markers, part outcomes,
compositions and commands; the `.log` files hold the output. Execution is judged by a file each test writes, not by exit codes.

| Issue experiment | VSTest | Native MTP | Notes |
| --- | --- | --- | --- |
| Cold / miss | PASS | PASS | Outcome and statistics per part |
| Warm / hit | PASS | PASS | No markers, exit 0, also when every part is reused |
| Mixed | PASS | PASS | Only the missing and opted-out parts run |
| Opt-out / all opted out | PASS | PASS | Always runs, stays in the composition, `verify` misses |
| Fresh failure | PASS | PASS | Only the failing part loses evidence; composition still recorded |
| Compile failure | PASS | PASS (no composition) | VSTest still tests the other projects; the broken one begins, never completes and stays in the composition. MTP launches nothing, so the effective options are never observed and the stub refuses the composition |
| Restore failure, project that cannot be evaluated | PASS | PASS | No composition, no evidence |
| Crash, `Exit(0)` in a test, Ctrl+C | PASS | PASS | Never definitive, existing evidence untouched |
| Zero tests | PASS | PASS | No evidence. VSTest exits 0, MTP exits 8 |
| Multi-targeting, configuration | PASS | PASS | One part per TFM and configuration |
| Filters | PASS | PASS | Bypass reuse, produce no evidence; a filter matching nothing keeps its normal exit code |
| Runsettings | PASS | NOT TESTED | Changes identity, or bypasses if it contains a filter. MTP `--config-file` is simply not on the allow-list |
| Solution filter, project excluded from build, uninstrumented project | PASS | PASS | |
| Traversal | PASS if hooked, **FAIL** otherwise | SDK 11: PASS if hooked. SDK 10: UNSUPPORTED by the SDK | See gap 2 |
| Module globs, assembly passed directly, direct executable | UNSUPPORTED | UNSUPPORTED | Runs normally, no reuse, no composition |
| Parallel runs | PASS | PASS | Five repetitions per SDK without lost or duplicated parts |
| `--force` | PASS | PASS | Identities unchanged |
| `--no-restore` | PASS | PASS | |
| `--no-build` | PASS | SDK 10: reuse PASS. SDK 11: reuse UNSUPPORTED. Composition UNSUPPORTED | The SDK starts no MSBuild build, so the hook has nothing to attach to |
| Standalone, not enabled | PASS | PASS | Same results, nothing written and no Notaro output |
| Reports and artifacts | Limitation | Limitation | A reused part writes no trx, coverage or HTML report |
| Windows, macOS, .NET Framework, `MSBuild.exe`, Visual Studio, .NET 8 SDK | NOT TESTED | NOT TESTED | Not available in this environment |

Versions: SDK 10.0.405 and 11.0.100 on Ubuntu 24.04 x64; Microsoft.NET.Test.Sdk 18.13.0; Microsoft.Testing.Platform 2.5.3;
xUnit 2.9.3 with runner 4.0.2 (VSTest) and xUnit v3 4.0.4 (MTP); MSTest 4.5.3; NUnit 5.1.0 with adapter 6.4.0; TUnit 1.96.0;
Microsoft.Build.Traversal 4.1.82. This is toolchain compatibility on the day of the spike, not a support commitment.

## Standalone use

[Follow-up request](https://github.com/Kralizek/notaro/issues/4#issuecomment-8244950243): can the integration reuse evidence in a plain
`dotnet test`, with no wrapper?

| | VSTest | Native MTP |
| --- | --- | --- |
| Verdict | **GO WITH CONDITIONS**, project evidence only | **GO WITH CONDITIONS**, project evidence only |
| Reuse, fresh outcomes, fail-open | Yes | Yes |
| Reuse is visible to the user | Yes, also in an interactive terminal | Yes, printed after the SDK's summary |
| Composition | Not recorded | Not recorded |

Conditions, in addition to those above:

1. The repository opts in and states its root. The spike uses three properties in a file imported by `Directory.Build.props`.
2. A parent endpoint always wins, even when the parent does not answer. The integration then runs the tests and never starts a second engine.
3. On VSTest, reuse happens only if it can be shown. In an interactive terminal that needs the root hook, or a single project as target.
4. Only project evidence is recorded. Standalone runs never create a composition, so `notaro verify` still needs one wrapped run.

### Hosting compared

Participants send the same begin and complete messages in every case. Only the destination differs.

| | Engine inside the participating processes | Local coordinator per workspace |
| --- | --- | --- |
| How it runs | The MSBuild task or MTP launcher decides and records; observers hand results over through a file per unfinished part | The first participant starts a process; the others find it by workspace path |
| Cold, warm, mixed, wrapped alternation | PASS | PASS |
| Lifecycle | Nothing outlives the command. Files left by a killed run are dropped by the next one | Outlives the command, exits after 3 idle seconds |
| Extra failure modes | None beyond storage | Cannot start, killed, stale socket, does not answer (delays each part by the timeout). All fail open |
| Knows the invocation | VSTest only | VSTest only. The SDK passes a correlation id to every MSBuild node, for its own purposes. MTP has no equivalent |

**Recommendation:** in-process hosting is enough for project evidence and has fewer ways to fail. In this spike the coordinator added no
capability. A real one could justify itself by sharing expensive fingerprint work, which the stub does not have and this spike did not
measure.

### Evidence

Groups `standalone`, `failures` (both in-process) and `local` (coordinator) in the matrix. All commands are plain `dotnet test`.

| Scenario | VSTest | Native MTP | Notes |
| --- | --- | --- | --- |
| Cold | PASS | PASS | Every project and TFM runs; outcomes and evidence per part |
| Warm, mixed, everything reused | PASS | PASS | No markers for reused parts, exit 0 |
| Reuse reporting | PASS | PASS | See [Visible reporting](#visible-reporting-on-vstest) |
| Opt-out | PASS | PASS | Runs even with planted evidence, which stays untouched; outcome is reported |
| Standalone then wrapped, and the reverse | PASS | PASS | Same identities; each uses the other's evidence |
| Parent present or unreachable | PASS | PASS | Standalone engine never runs |
| Persistent MSBuild nodes, routes alternating | PASS | PASS | No stale route or evidence |
| Two runs at once | PASS | PASS | Three repetitions per SDK; both may execute the same part |
| Fresh failure | PASS | PASS | Only that part's evidence is invalidated |
| Filter, option not on the allow-list | PASS | PASS | Run, record nothing |
| Compile failure, crash, `Exit(0)`, Ctrl+C, killed, zero tests | PASS | PASS | No evidence, existing evidence untouched |
| Engine unavailable or failing, before or after the tests | PASS | PASS | Tests run, exit code unchanged, warning shown |
| The same with `-warnaserror` | PASS | n/a | The warning is not an MSBuild warning |
| Damaged evidence file | PASS | PASS | Treated as a miss and replaced |
| `dotnet run`, test executable started directly | NOT TESTED | PASS | Never intercepted without a parent |
| `dotnet watch test`, IDE test runners | NOT TESTED | NOT TESTED | |

### Can a standalone run know its scope?

Partly, and not enough to record a composition. The `scope:` experiments observe it without recording anything.

- **With the root hook**, the observed parts matched the actual command for solutions, solution filters and projects.
- **The command line is often invisible.** A build in the MSBuild server sees only the server's. That is the default on SDK 11 for MTP, and
  for VSTest in an interactive terminal.
- **Not proven:** an unhooked traversal on VSTest again claims a complete scope with a project missing. Without the root hook, or on
  MTP with `--no-build`, nothing is observed.
- **The outer command is unknowable.** Inside a script, only the inner `dotnet test` is visible. On VSTest the same target also runs from
  `dotnet msbuild -t:VSTest`.
- **Participation is not checked against the declaration.** On VSTest the correlation id could tie parts to one invocation. The spike uses
  it only for reporting.

### Limits of the stub

- Evidence is a file per part identity, replaced atomically. There is no fingerprint, so source changes are not noticed.
- Concurrent runs do not coordinate. If the same part passes in one and fails in the other, the last to finish wins.
- On VSTest the decision happens before the build, on MTP after it. A real fingerprint has to account for that.
- Standalone uses the repository root from its properties; the parent uses its working directory. They agreed here because wrapped runs
  started at the root. The product needs one rule for both.
- After a kill, unfinished parts are recognised by a dead process ID. They linger while that ID still looks alive.

## Visible reporting on VSTest

[Second follow-up](https://github.com/Kralizek/notaro/issues/4#issuecomment-8245578608), part A. Group `terminal` in the matrix. Interactive
cases run in a real terminal (tmux), and the logs contain what was on screen.

**Result: PASS on SDK 10.0.405 and 11.0.100.** The original problem is reproduced: with an ordinary message, the screen says only "Build
succeeded". Now it shows, for example:

```text
Test summary: total: 4, failed: 0, succeeded: 4, skipped: 0, duration: 3.7s
Build succeeded in 10.7s
Notaro: reused attestation for Alpha [net10.0], Gamma [net10.0], Multi [net10.0], Multi [net9.0]; tests were not executed.
```

**How.** Each part leaves its line in a folder named after VSTest's correlation id. The entry point's hook promises to print them on the
console: at process exit in the CLI process, or when the build ends in the MSBuild server, which forwards its console to the client. These are
not MSBuild events, so no logger or verbosity hides them, `-warnaserror` does not see them, and the user's loggers are untouched.

**If nobody can print, nothing is reused.** Without the root hook, a solution in an interactive terminal runs its tests normally.
Redirected output still reuses there and shows an ordinary message per project.

| Alternative | Visible | Assessment |
| --- | --- | --- |
| Ordinary message | No | Hidden by the terminal logger and by quiet verbosity |
| MSBuild warning | Not run | `-warnaserror` turns it into a failure. Excluded by the request |
| Console output from the entry hook (**used**) | Yes | No extra repository file. Depends on where MSBuild runs, see below |
| Extra logger in `Directory.Build.rsp` | Yes | Only documented MSBuild features. But if the logger file is missing, for example before restore, **every** build fails |
| Message type `TLTESTOUTPUT` | Yes | Undocumented, and the terminal logger adds "Alpha test succeeded (0.0s)" for tests that never ran. Reject |
| Do not reuse in an interactive terminal | n/a | The fallback above. Safe, but removes the benefit for developers |

Fragile dependencies: the property `VSTestSessionCorrelationId`, the property `_MSBUILDTLENABLED` (which VSTest's own targets also read), the
server's `nodemode:8` argument, and the assumption that build-end cleanup runs while the server still forwards its console. If the
correlation id or the server argument changes, reuse in a terminal stops and tests run. If only the last assumption breaks, reuse would
become silent, so it needs a regression test per SDK. The line was never lost or overwritten in 15 consecutive runs per SDK.

| Scenario, interactive terminal unless stated | Result |
| --- | --- |
| Baseline without the integration, cold, warm, mixed, every part reused, opted-out only | PASS |
| `--tl:on`, `--tl:off`, redirected output, redirected with `--tl:on`, `-v:q` | PASS |
| MSBuild server on and off | PASS |
| Engine unavailable before the decision, or failing after the tests, with `-warnaserror` | PASS: tests run, exit 0, warning on screen |
| Failing tests, beside reuse or with the engine unavailable | PASS: the command still fails |

MTP needed no change for its reporting; the relevant cases pass in a terminal there. But the SDK's own summary cannot be changed: it lists
a reused module as "passed", and a fully reused run on SDK 11 says "Passed!" with `total: 0`. The Notaro line below it says that the tests
were not executed.

## Exit codes on MTP

Second follow-up, part B. Group `exitcodes` in the matrix. Every case first runs without the integration, then with it, and compares the two
exit codes.

**Result: PASS on both SDKs.** The divergence is fixed: a reused project beside an empty one now exits 0 on SDK 11, as without Notaro.

**What the SDKs do.** SDK 10 judges each module, so an empty one makes the run exit 8 with or without Notaro. SDK 11 treats an empty module
as success and judges the whole run: 8 if nothing executed, unless *every* module's arguments ignore 8. (Source: `dotnet/dotnet` at
`297acf930f`, `MicrosoftTestingPlatformTestCommand.cs` and `TestApplicationActionQueue.cs`.)

**The fix.** Evidence exists only for a part that executed tests successfully. So if any part of a run is reused, the same run without Notaro
would have executed tests, and "nothing executed" could not have been its verdict. In exactly that case, the integration adds
`--ignore-exit-code 8` to every module of the run. It is visible only to the SDK. Modules never receive it, so failures, crashes and their own
exit codes are unchanged. If nothing is reused, nothing is added, and an empty run still exits 8.

**What it needs.** The decision must be complete before the first module is planned, so the root hook writes the plan during the build. When
that is impossible, SDK 11 reuses nothing, runs the tests and says why:

- a test project in the run does not use the integration (opting out is fine);
- `--no-build`, or no root hook;
- the user sets `TESTINGPLATFORM_EXITCODE_IGNORE` to something without 8, which takes precedence over arguments;
- the same command runs twice at once and the two plans cannot be told apart.

| Alternative | Assessment |
| --- | --- |
| Ignore 8 only on reused modules (first version) | Wrong beside an empty project: this was the divergence |
| Ignore 8 on every module, always | Hides a genuinely empty run |
| Set `TESTINGPLATFORM_EXITCODE_IGNORE` in the CLI process | Not run. Would override the user's own arguments and reach every child process |
| Report a placeholder test | Not run. Fabricates a result |
| Rerun one reused part to have an executed test | Not run. Correct, but repeats unrelated work |
| Ignore 8 on every module, only if something is reused (**used**) | Exact, but needs the full module list first |

| Scenario | SDK 10.0.405 | SDK 11.0.100 |
| --- | --- | --- |
| Every part reused | PASS | PASS |
| Reused + empty, in either order | PASS (8) | PASS (0) |
| Reused + fresh success + empty | PASS | PASS |
| Reused + fresh failure, with and without empty | PASS | PASS |
| Empty only; opted-out + empty; reused + opted-out + empty | PASS | PASS |
| Reused + crash or Ctrl+C, with empty | PASS | PASS |
| Reused + engine unavailable at launch | PASS | PASS |
| User ignores 2 or 8 in the environment, or 2 in the project | PASS | PASS, not reused if the environment variable lacks 8 |
| Project without the integration; `--no-build`; no root hook | PASS | Reuse UNSUPPORTED, exit code correct |
| Two runs of the same command at once; plan left by a failed build | PASS | PASS |
| Wrapped by a parent, including the three cases above without a full plan | PASS | PASS |
| `testconfig.json` policies, launch profiles | NOT TESTED | NOT TESTED |

Fragile dependencies: the SDK's rule itself, that it reads the first `--ignore-exit-code`, and that `ComputeRunArguments` runs in the CLI
process. MTP has no correlation id, so the plan is matched by entry point, start directory and time.

## Findings worth knowing

- **A run in which everything is reused looks like an empty run to MTP.** SDK 11 would exit 8. See [Exit codes](#exit-codes-on-mtp).
- **Some options never reach the module.** `--minimum-expected-tests` is evaluated by the SDK and would fail a reused run with exit 9. The
  hook runs inside the CLI process and reads its command line to disable reuse in that case.
- **The SDK adds arguments of its own**, such as `--no-banner` when `DOTNET_NOLOGO` is set, so an allow-list needs maintenance.
- **MTP output does not say that a part was reused.** It prints `passed [+0/x0/?0]`, and on a multi-targeted project shows the launcher's
  framework rather than the module's. Notaro has to report reuse. The spike's standalone mode prints a line when the CLI process exits.
- **VSTest hides ordinary messages under the terminal logger.** See [Visible reporting](#visible-reporting-on-vstest).
- **`dotnet run` on an MTP test project is intercepted too** under a parent, because it uses the same target. Standalone mode checks for the
  `test` command and leaves `dotnet run` alone.
- **MTP needs the decision before launch.** Evidence that appears between planning and launch must be ignored, or SDK 11 may see an empty run.
- **xUnit v3 executables started directly use xUnit's own runner**, so MTP extensions do not load at all.
- **Do not read the `v11.0.100` tag of `dotnet/sdk`.** It is a preview tree. The shipped source is `dotnet/dotnet` at the commit shown by
  `dotnet --info` (`297acf930f`), which is where the zero-test rule is.

## Candidates compared

| Mechanism | Reuse | Composition | Assessment |
| --- | --- | --- | --- |
| VSTest: target + `IsTestProject` (**used**) | Yes | Via root hook | Small surface; leaves the real run untouched on a miss |
| VSTest: `VSTestConsolePath` | Yes, demonstrated | No | Sees the full command line, but must stand in for `vstest.console` on every miss. Reasonable fallback |
| VSTest: `VSTestTaskAssemblyFile` | Yes, demonstrated for both tasks | No | Must mirror about 25 parameters of a private task contract. Reject |
| VSTest: redefining the `VSTest` target | Not run | No | Package targets are imported after the SDK's, so it is possible, but it forks SDK code. Reject |
| VSTest: logger only | No | No | Observes; cannot skip. Used for outcomes |
| MTP: `ComputeRunArguments` + launcher (**used**) | Yes | Via root hook | Documented purpose, also used by MTP's own targets |
| MTP: `exit 0` inside the module | No | No | SDK reports a handshake failure, exit 1 |
| MTP: orchestrator middleware | Not run | No | Experimental, and documented as unable to short-circuit with success |
| MTP: data consumer and session handler | No | No | Observe only. Used for outcomes |
| Root hook in `Directory.Solution.targets` (**used**) | n/a | Yes | Documented MSBuild customisation, delivered as an MSBuild SDK package |

Private or fragile dependencies: the target name `_MTPBuild`, the global property `BuildingSolutionFile`, `CustomAfterMicrosoftCommonTargets`
(would override a repository that sets it), and `IsTestProject` being read when the `VSTest` target executes.

## Smallest contract this needs

The generic CLI needs no knowledge of either platform. It needs an endpoint passed through the environment and three messages:

| Message | Sent by | Meaning |
| --- | --- | --- |
| declare | Root or project hook, before execution | Every part in this scope, whether discovery was complete, and what was excluded |
| begin | Each part | Identity, opt-out and partial flags, and whether the platform can represent reuse in this run. Answered with execute or reuse, fixed for the invocation |
| complete | Observers of a part | Statistics, aborted flag, process result |

- No completion signal is needed. The manifest arrives before execution and the wrapped process's exit ends the invocation.
- Scopes nest (solution, project, TFM). Only a scope containing all others is the root; disjoint scopes mean no composition.
- A begun part without a definitive completion is an operational error, neither success nor failure.
- Part identity needs project path, TFM, configuration, platform and effective settings.

## Gaps that need a decision

1. **Silent entry points can defeat opt-out.** Passing a test assembly to VSTest, or starting an xUnit v3 executable, never contacts the
   parent. A generic attestation of that command would then cover an opted-out project. *Proposed:* document it, and consider requiring
   participation when a repository declares the integration.
2. **An unhooked traversal project produces a false complete composition on VSTest.** If one referenced project is instrumented and
   another is not, the first declares itself as the whole scope. The hook fixes it for files named `dirs.proj`. *Proposed:* record compositions only when a
   root hook declares them, or when the entry project is confirmed by other means.
3. **Builds still run on a hit.** This keeps outputs and compile errors intact, and limits savings to test time. *Proposed:* keep it.
4. **Requested reports are missing on a hit.** *Proposed:* treat an explicit report or coverage option as requiring execution. The spike
   deliberately reuses with `--logger trx` to show the effect.
5. **MTP compositions under `--no-build`.** *Proposed:* record individual evidence only.
6. **How VSTest reports reuse in a terminal.** *Proposed:* console output from the entry hook, and no reuse where nobody can print. The logger
   in `Directory.Build.rsp` is the alternative if only documented seams are acceptable.
7. **MTP reuse on SDK 11 needs every test project in the run to use the integration**, even if only to opt out. *Proposed:* accept, and say so
   in the output. The alternative is an exit code that sometimes differs from a run without Notaro.
8. **Standalone compositions.** *Proposed:* do not record them.
9. **One rule for the workspace root.** Standalone takes it from repository properties, the stub parent from its working directory.

## Corrections to earlier versions of this report

- **Test conditions.** The first two rounds disabled MSBuild node reuse in almost every run. On SDK 11 that also switches off the MSBuild
  server, which is on by default. All groups now run with the SDK's defaults, and all evidence has been regenerated.
- **"Nothing identifies the invocation to MSBuild nodes"** was wrong for VSTest, which has a correlation id.
- **The parent must honour the integration's limits.** The stub parent first ignored "may not reuse", so a wrapped SDK 11 run with
  `--no-build` could still get the wrong exit code. The full rerun caught it.
- **With a local coordinator, the root package must be able to start it**, because planning now happens before any test project's package
  runs. Until the root package carried it, warm MTP runs on SDK 11 executed everything. They were safe, but reused nothing.
- **"The command line matches"** holds only when the build runs inside the CLI process.

## Reproduce

Needs both SDKs, Python 3, Bash, tmux and access to nuget.org. The evidence comes from a cloud container with the SDKs above; the repository devcontainer was not used. `prepare.sh` pins the SDK of each workspace with `global.json`.

```sh
bash run-all.sh                       # everything, both SDKs, several minutes
bash run-all.sh 11.0.100              # one SDK
bash src/pack.sh && python3 experiments.py mtp 11.0.100 edges   # one group: reuse, edges, topology, standalone, failures, local, terminal, exitcodes
```

Workspaces are generated under `.work/`. `pack.sh` removes only its own `notaro.spike.*` packages from the NuGet cache.
