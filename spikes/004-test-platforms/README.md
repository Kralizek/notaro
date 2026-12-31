# Spike #4 — VSTest and Microsoft.Testing.Platform integration

Findings for [issue #4](https://github.com/Kralizek/notaro/issues/4). Everything here is throwaway: a stub coordinator without
fingerprints or a store, integration packages that are only ever packed to a local folder, and fixtures. It is not a product
architecture, and its wire format is not a proposal.

## Recommendation

| | VSTest (`dotnet test`, MSBuild) | Native MTP (`dotnet test`, SDK 10+) |
| --- | --- | --- |
| Verdict | **GO WITH CONDITIONS** | **GO WITH CONDITIONS** |
| Skip a project successfully | Yes, tests are not started | Yes, the test assembly is not started |
| Definitive outcome per part | Yes (logger + target result) | Yes (in-process observer + exit code) |
| Complete composition | Solutions, solution filters, projects; `--no-build` too | Same, **except `--no-build`** |
| Interception seam | Ordinary MSBuild targets and `VSTest*` properties | `ComputeRunArguments`, the SDK's placeholder for overriding `RunCommand`/`RunArguments` |
| Main risk | Relies on how the SDK's `VSTest` target reads `IsTestProject` | Relies on SDK rules for zero-test runs, which differ between SDK 10 and 11 |

Conditions common to both:

1. **A one-line root hook is committed to the repository** (`Directory.Solution.targets`). A package referenced by test projects
   cannot see its siblings. Without the hook, per-project reuse works but solution compositions are not recorded.
2. **Unrecognised options disable reuse.** Only an allow-list of options known not to select tests is reusable.
3. **Unsupported entry points must not fall back to generic attestation** (see [Gaps](#gaps-that-need-a-decision)).

Supported minimum scope: `dotnet test` on a solution, solution filter or project, with SDK-style projects on .NET 10/11 SDKs.
Excluded: traversal projects whose root is not hooked, `--test-modules`, test assemblies passed directly, direct execution of test
executables, and MTP compositions under `--no-build`.

## How it works

Both integrations do nothing unless the parent's endpoint variable is present.

**Composition.** Before anything is built, the root hook runs `BeforeTargets="VSTest;_MTPBuild"` in the generated solution project and
asks every selected `ProjectReference` to describe itself, once per target framework. The describing target is injected into projects
that do not reference Notaro as well, so uninstrumented test projects are listed and non-test projects are explicitly excluded. If any
project cannot answer, the manifest says it is incomplete. An explicitly invoked project declares itself as the scope. On MTP the
manifest matched the module list in the SDK's own trace file.

**VSTest.** A target before `VSTest` has every effective option available as a property. On a miss it adds a logger and changes nothing
else. On a hit it builds the project as VSTest would have, then sets `IsTestProject=false`, the condition the SDK puts on running tests.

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
| `--no-build` | PASS | Reuse PASS, composition UNSUPPORTED | The SDK starts no MSBuild build, so the hook has nothing to attach to |
| Standalone | PASS | PASS | Same results and no Notaro output |
| Reports and artifacts | Limitation | Limitation | A reused part writes no trx, coverage or HTML report |
| Windows, macOS, .NET Framework, `MSBuild.exe`, Visual Studio, .NET 8 SDK | NOT TESTED | NOT TESTED | Not available in this environment |

Versions: SDK 10.0.405 and 11.0.100 on Ubuntu 24.04 x64; Microsoft.NET.Test.Sdk 18.13.0; Microsoft.Testing.Platform 2.5.3;
xUnit 2.9.3 with runner 4.0.2 (VSTest) and xUnit v3 4.0.4 (MTP); MSTest 4.5.3; NUnit 5.1.0 with adapter 6.4.0; TUnit 1.96.0;
Microsoft.Build.Traversal 4.1.82. This is toolchain compatibility on the day of the spike, not a support commitment.

## Findings worth knowing

- **A run in which everything is reused looks like an empty run to MTP.** SDK 11 exits 8 when a whole run executes no tests, unless
  *every* module's visible arguments ignore exit code 8. The integration therefore adds `--ignore-exit-code 8` only to modules already
  pinned as reused. SDK 10 judges each module separately and exits 0, but its summary still says "Zero tests ran".
- **That leaves one visible divergence.** On SDK 11, a reused project next to a genuinely empty test project exits 8, where a normal run
  exits 0. It errs towards failure.
- **Some options never reach the module.** `--minimum-expected-tests` is evaluated by the SDK and would fail a reused run with exit 9. The
  hook runs inside the CLI process and reads its command line to disable reuse in that case.
- **The SDK adds arguments of its own**, such as `--no-banner` when `DOTNET_NOLOGO` is set, so an allow-list needs maintenance.
- **MTP output does not say that a part was reused.** It prints `passed [+0/x0/?0]`, and on a multi-targeted project shows the launcher's
  framework rather than the module's. The parent has to report reuse. VSTest prints a line per reused project.
- **`dotnet run` on an MTP test project is intercepted too**, because it uses the same target.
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
| begin | Each part | Identity, opt-out and partial flags. Answered with execute or reuse, fixed for the invocation |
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

## Reproduce

Needs both SDKs, Python 3, Bash and access to nuget.org. The evidence comes from a cloud container with the SDKs above; the repository devcontainer was not used. `prepare.sh` pins the SDK of each workspace with `global.json`.

```sh
bash run-all.sh                       # everything, both SDKs, several minutes
bash run-all.sh 11.0.100              # one SDK
bash src/pack.sh && python3 experiments.py mtp 11.0.100 edges   # one group
```

Workspaces are generated under `.work/`. `pack.sh` removes only its own `notaro.spike.*` packages from the NuGet cache.
