# Native .NET integrations

Supported entry points, capture before build, platform-safe reuse, skipping and opt-out.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Identity and scope

Same root/config/input and identity rules wrapped and standalone. Platform identity distinguishes project root-relative path, TFM, configuration, platform/RID, toolchain and effective settings; include skip opt-in; unknown partial/filter/option semantics ineligible; project-natural working directory portable, same across entry modes.

### Pre-build capture

All relevant observations before first relevant compilation; root hook for solution, entry-project before BuildProject AND VSTest. Wrapped coordinator may share pre-launch snapshot only for identical provider/context/observation semantics; early declarations/capture for target-dependent providers or forgo evidence. Recheck before reuse/execution and after actual validation; changed inputs no mutations for that part; parent registration prohibited when relevant parent inputs change. Unsupported no-build reliably detected → announce participation, Begin with evidence_eligible=false and bypass evidence lookup/mutations even under optional policy; no comprehensive detection claim. Standalone solution without root hook no evidence; standalone project with proven entry capture uses local runtime, no standalone composition/coordinator. Tests still execute normally. Transient restored edits and stale incremental outputs remain limits. No build provenance/forced rebuild/automatic dependency analysis.

### Platform-specific behavior

SDK 10/11 VSTest and MTP SDK-style solution, solution-filter or explicit project conditioned on supported hooks. VSTest visible reuse console summary without MSBuild warning/error events, otherwise execute fresh. MTP SDK 11 requires complete unambiguous module plan, safe SDK-only aggregate zero-test exit 8 handling only for actual safe reuse, not general normalization; SDK10 differs. If plan/correlation/user exit policy unsafe run fresh. No fake tests, no test count invention.

### Hooks and proof

| Package | Hook | When |
| --- | --- | --- |
| `Notaro.Build` | Imported from `Directory.Solution.targets` | Before `VSTest` or `_MTPBuild` of the solution |
| `Notaro.VSTest`, `Notaro.MTP` | Entry of a project | Before `BuildProject`, `VSTest` and `_MTPBuild`, only outside a solution |
| `Notaro.VSTest` | Decision, and a logger that only counts | After the project was built, before VSTest starts |
| `Notaro.MTP` | Launcher in place of the module, and an extension that only counts | After `ComputeRunArguments` |

- **Entry:** a hook announces all test projects, observes the inputs and writes both to a private folder below the user's local application data. Later processes find it there: VSTest's by its correlation ID, MTP's by the process of the `dotnet test` command (ID and start time). A concurrent run of the same command is another process, so its observation is never used.
- **MTP and the MSBuild server:** SDK 11 builds in a server that works for one command after another. The server learns the process of the command from the connection between them: a socket on Linux and macOS, a named pipe on Windows. When that is not certain, the observation has no owner. Then the run is treated like one without the hook, but `dotnet.entry.unproven` names the real reason. The CLI process recognizes this case by an observation without an owner for the same command line entry, made since the command started.
- **Settings:** they are described again before the tests start, and compared with [what really starts](#observed-settings). If a target changed them after the observation, the part runs and gets no evidence.
- **Environment variables and the MSBuild server:** the worker processes of the server can keep the variables of an earlier command, so a project may be built with other values than those observed. A build in the server therefore gives no evidence when an input of `kind: environment` is configured. Nor does a wrapped MTP run without the solution hook, because only the hook sees who builds. `DOTNET_CLI_USE_MSBUILD_SERVER=0` turns the server off. VSTest builds without it.
- **Proof of an early observation:** a project is a proven entry only if the `dotnet test` command names it. The MSBuild server does not see that command. It is read from the client process; for MTP, the CLI process checks it again before launch. Otherwise a standalone run of a project under VSTest on SDK 11 may find no proof, so it runs its tests and records nothing. A solution with the root hook always has one.
- **Complete scope:** the whole command gets a composition only if the explicit invocation wraps `dotnet test` itself, all of its options are known, and it names the declaring solution, filter or project.
- **Identity:** `PLATFORM:PROJECT;framework=...;configuration=...;platform=...;sdk=...;settings=DIGEST`. The digest covers the runtime identifier, the content of the run settings, arguments for the platform, the skip opt-in, and every build property that was given on the command line.
- **Whole command:** an explicit invocation with a fully verified composition does not start `dotnet test`, so no hook runs. It notices neither another SDK nor a variable such as `Configuration`, unless they are [inputs](configuration.md#integration-policy-and-reuse-of-whole-commands), and creates no build output. A plain `dotnet test` always builds and decides per project.
- **Options:** output, logging, blame and coverage options of `dotnet test` are known to select no tests. For MTP, these are also `--report-trx` and `--crashdump` with their companions for file name and type: they write files, and a crash is never a success. Any other option makes the run partial. Among them are `--hangdump`, whose timeout can end a run that would pass, and `--retry-failed-tests`, which makes a success of a failure. A reused project writes no report or coverage and does not notice that an option is unknown to it; use `NOTARO_FORCE=true` when these files are needed.
- **Results of MTP:** the extension in the test module counts and writes the result to a private file, whose path it gets in a variable from the launcher. With `--report-trx`, `--crashdump` or `--hangdump`, the module runs no tests. It starts itself again as the test host and only watches it. So the module binds the file to its own process ID, and a child uses it only if MTP named that process as its controller (`--internal-testhostcontroller-pid`). The process that runs the tests removes the variable before the first one starts, so nothing that a test starts can find the file. The launcher reads only the file that is bound to the process it started. The attempts of `--retry-failed-tests` have another relation to the module, so none of them reports for it.
- **No result:** when there is no readable result, the part has no evidence, whatever the exit code is. That holds for a test that ends the process, for a retry, and for a test host that MTP starts in a way that is not known.
- **User interface:** a standalone run prints one line after the build for reused projects and one for each problem. These are no MSBuild events. If no process can print, VSTest runs the tests.
- **MSBuild properties:** `NotaroAttestationEnabled=false` opts out. `NotaroAllowSkippedTests=true` accepts a success with skipped tests, if at least one passed.
- **Limits:** passing a test assembly to `dotnet test`, starting a test executable or using `vstest.console` never loads the integrations, so an explicit invocation sees silence. Use `--integration required` where that matters.

### Observed settings

Evidence names the settings in the [identity](#hooks-and-proof) of the part. Each integration checks at its own boundary that the tests really started with them. Both platforms tell enough for that on SDK 10 and 11, but not the same.

| | `Notaro.MTP` | `Notaro.VSTest` |
| --- | --- | --- |
| Who observes | The launcher, which gets the final command line | The logger, which reads the command line of `vstest.console`, in a terminal and elsewhere |
| When | Before the decision | When the tests start, after the decision |
| Compared | The program and all its arguments. Arguments that were added behind them count as options: unknown ones make the run partial, and harmless ones are accepted | The content of the run settings file, the inline settings, and whether there is a filter or `--list-tests` |
| Late change, tests are executed | No lookup, no evidence. The report has the real outcome | No evidence. A success is reported as `succeeded`. A failure is reported as `aborted`, because it must not invalidate evidence of other settings |
| Late change, evidence of the described settings exists | It is not used, and the tests run | **Not seen:** the tests are skipped, because VSTest does not start |

The outcome and the exit code of `dotnet test` and `notaro run` do not depend on this check.

What neither of them compares, so a target that changes it after the description is not seen:

- the working directory and environment variables of the tests, and for MTP the run settings that a variable names
- other options of `vstest.console`, such as the test assembly, framework, platform, adapters, collectors and a hang timeout
- files that the tests read, including one that the module gets as an argument: these are [inputs](configuration.md)
- MSBuild properties that have no effect on what starts, for example `Configuration` after the build

A target that replaces the command of an MTP module as a whole also removes the launcher. Then there is no evidence, and no reason is given. Projects that do such things should do them during evaluation, or opt out with `NotaroAttestationEnabled=false`.

Time limits differ between the platforms. `--blame-hang-timeout` of VSTest is accepted as harmless, together with the other blame options, and is not part of the identity. `--hangdump` of MTP makes the run partial. Both can end a slow run that would pass without them, but never make a success of a failure, so evidence of a success is true in both cases. The difference is reuse: with VSTest, evidence of a run without the limit also answers a run with it, although the tests might have exceeded it. With MTP, that run always executes. MTP gives evidence with `--hangdump` only if the project sets it, because then it is part of the identity. Use `NOTARO_FORCE=true` to check a time limit of VSTest.

### Reasons

Whenever a project that is not opted out gives no evidence, or cannot use it, because of a decision of the integration, it says why. A plain `dotnet test` prints a line after the build, which is no MSBuild event. Under `notaro run`, the same message is a [diagnostic](invocation-protocol.md#diagnostics-of-integrations) of the part. The code names the cause:

| Code | Cause | Severity |
| --- | --- | --- |
| `dotnet.hook.missing` | No solution hook. Standalone: no evidence. Wrapped with MTP on SDK 11: new evidence is recorded, but even verified evidence cannot replace the execution. Wrapped otherwise: only the command as a whole has no evidence | warning; info if only the whole command is affected |
| `dotnet.entry.unproven` | The project is not proven to be all that the command builds, or was declared twice or not at all. Also when the MSBuild server cannot tell which command it builds for | warning; info if only the whole command is affected |
| `dotnet.msbuild.environment-unproven` | An `environment` input, and a build in the MSBuild server or by a process that is not known | warning |
| `dotnet.build.skipped` | `--no-build` | warning |
| `dotnet.watch.unsupported` | `dotnet watch` | warning |
| `dotnet.settings.changed` | A target changed the settings after the observation, or the tests [started with others](#observed-settings) | warning |
| `dotnet.preparation.failed` | Something failed in the integration before the build. The message contains the cause | warning |
| `dotnet.run.partial` | A filter or any option that is not known to be harmless. The message names the option, not its value | info |
| `dotnet.reuse.unsafe` | MTP on SDK 11: evidence exists, but the exit code of the run could not be represented | warning |
| `dotnet.tests.skipped` | Skipped tests without the opt-in, with their number, or no passed test. Known only from the result | warning |
| `dotnet.result.unavailable` | MTP: the test process ended normally, but there is no readable result of its tests. The report calls the execution `aborted`, because nothing proves that it was complete | warning |
| `dotnet.run.aborted` | MTP: the test process ended with an exit code that says nothing about the tests, for example after a crash, or the run was cancelled | warning |
| `dotnet.force.ignored` | `NOTARO_FORCE` contradicts the enclosing `notaro run`. About the invocation, or about each project without the hook | warning |

- The codes are defined in `DotnetDiagnostics.cs` of `Notaro.Build`, which the MTP launcher contains as well. The engine and the CLI do not know them.
- If an input provider fails, its own error is the reason, standalone and wrapped. The process that begins the part later gets the failure together with the observations. Under `notaro run` this is an operational error as before.
- A run that `notaro run` skips as a whole starts no integration, so there are no such reasons.
- The reasons change nothing else: neither outcome, evidence nor exit code.

### Execution eligibility and opt-out

Fresh actual zero tests and skipped tests default ineligible (deliberate per-project skip opt-in affects identity/inputs); a fresh success with skips reports SUCCEEDED with success_attestation_allowed=false, not NO_TESTS/ABORTED. A definitive failed actual test invalidates even with skips, only when Begin was eligible and inputs remained consistent. No generic fallback on any of these instrumented paths. Persist actual passed/failed/skipped counts in integration data; reuse original counts. Build/restore failure not definitive failing leaf; aborted/unstarted/noTests don't mutate. Partial and disabled don't reuse or mutate. Project-native opt-out (working MSBuild property NotaroAttestationEnabled=false) is separate from force and workspace configuration. IDE/watch/direct executable/module glob/unhooked traversal unsupported absent evidence.

## Related specifications

- [Command line and execution policy](cli.md)
- [Native invocation coordinator protocol](invocation-protocol.md)
- [Portable validation records](records.md)
- [Fingerprint format and equivalence](fingerprints.md)

Decision history: [8249075769](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249075769), [8249880455](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249880455), [8251700168](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
