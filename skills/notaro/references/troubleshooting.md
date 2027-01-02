<!-- Generated from docs/guide/troubleshooting.md by .github/workflows/scripts/skill-references.py. Do not edit. -->

# Troubleshooting

Start with `notaro verify --format json -- COMMAND`. It is safe: it starts and changes nothing. Compare `validation.identity` and `validation.fingerprint` between the two situations that should be equal.

For .NET projects, compare `validation.parts[]` of two reports of `notaro run --format json` instead. `verify` does not start the build, so it only knows the projects that an earlier complete run registered. It lists none without one, for example after a failure or a skipped test, and does not notice another configuration that comes from the environment.

## It runs although nothing changed

| Observation | Cause |
| --- | --- |
| Another `identity` | Other arguments, directory or alias definition; for .NET also configuration, platform, SDK or build properties |
| Another `fingerprint`, same `identity` | An input differs. Look at `git status`: the command may write a file that is not ignored. Then check every configured input |
| `composition` is reported, and only some `parts` are `reused` | Normal with the .NET packages: the command starts if one project has no evidence, and each decides for itself. Look at the parts that ran |
| A part is `verified`, but was executed | MTP with SDK 11 must know every decision in advance. `dotnet.hook.missing` or `dotnet.reuse.unsafe` in `diagnostics` names what prevents that |
| Same `fingerprint`, no evidence | It never succeeded, or failed later, or was not published or refreshed |
| `evidence` is `notEligible` | A run that proves too little: skipped tests, a filter, `--no-build`, a missing solution hook, or for MTP with SDK 11 an `environment` input without `DOTNET_CLI_USE_MSBUILD_SERVER=0`. `diagnostics` has the reason with the same `partId`: see [.NET projects](#net-projects). A plain `dotnet test` prints it |
| `verify` misses, all diagnostics are empty, and a part is `disabled` | That project is opted out, so the whole command can never be verified. The other parts are still reused |

Files that a command generates belong into `.gitignore`, or for a `filesystem` input into its `ignore`.

## The command does not start

These are limits of the [.NET tool](https://github.com/Kralizek/notaro/blob/master/docs/installation.md#net-tool):

| Observation | Cause and remedy |
| --- | --- |
| `dotnet notaro` asks for `dotnet tool restore` | The tool is in the manifest, but not installed for this checkout. Run that command |
| On Windows, Git Bash, a Git hook or a program does not find a global `notaro`, or an argument with `%`, `^`, `&` or `\|` arrives changed | .NET made a batch file of it. Use `dotnet notaro` with a manifest, or the installer |
| `notaro: not found` on Alpine Linux, although it is installed | Alpine is not supported |
| `Format version is higher than supported` during the installation | The .NET SDK is older than 10 |

## Line endings

Line endings count as well, and `git status` does not show such a difference. `git ls-files --eol` does. Add `* text=auto eol=lf` to `.gitattributes`. Files that are already checked out keep their old endings until Git writes them again, so use a new clone.

## Diagnostics

| Code | Meaning and remedy |
| --- | --- |
| `inputs.changed` | Files changed during the run, for example through a formatter or an editor. Run again; if the command itself writes them, ignore them or commit the result |
| `input.unsupported-entry` | A submodule, a nested repository, a link that is broken or leaves the repository, or a file or folder that cannot be read. Remove or repair it, or use a `filesystem` input that leaves it out with `ignore`. A link into `.git` is such an entry too, unless `includeGitMetadata` is set |
| `input.failed`, `provider.failed`, `provider.protocol` | An input or store program failed or answered wrongly. Its error output is shown before the report. For an `environment` input, several spellings of one variable have different values: remove one. If the message says that a part was not known before the build, the solution hook is missing |
| `configuration.invalid`, `usage.invalid`, `alias.mismatch` | The message names the setting. `compositionReuse` existed only in release candidates: remove it. `exclude` of a `filesystem` input [became `ignore`](configuration.md#files-of-the-filesystem-input) |
| `store.recovery-required` | The local store was deleted. Run `notaro refresh`. Unpublished failures are lost, so use `--force` for important validations |
| `store.corrupt`, `sync.remote-corrupt` | Do not edit or delete files. Keep them as they are and report the problem |
| `sync.no-remote`, `sync.remote-unavailable`, `sync.push-rejected` | Remote, credentials or branch rules. Local evidence is safe |
| `sync.history-rewritten` | The store branch was force-pushed or replaced. Only the owner of the repository can decide which history is right |
| `sync.contention` | Many publishers. Repeat `notaro publish` |
| `composition.incomplete` | The command as a whole has no evidence: a project could not prove a success, the solution hook is missing, or a script contains the `dotnet test`. Projects with `created` or `reused` are not affected. Look at the others, if there are any |
| `store.unavailable` | The local store cannot be read or written, for example because of permissions or because another process held its lock too long. Repeat; do not delete files |
| `store.revision-invalid`, `record.invalid`, `record.cycle`, `json.invalid`, `identity.invalid`, `path.invalid` | A record or an answer of a provider breaks the [contracts](providers.md#contracts). The message says which value |
| `git.failed` | A Git command failed. The message contains its output |
| `sync.branch-collision` | Another remote branch is in the way of the store branch. Choose another name with the [store](configuration.md#store) setting `branch` |
| `sync.warning` | A synchronization worked, but there is something to check, for example unpublished events that a deleted local store may have lost |
| `sync.not-supported` | The store cannot be synchronized. Nothing was done, and that is not an error |
| `events.unavailable`, `events.delivery` | The file of `--events-output` cannot be opened, and then nothing runs, or some events were not written, which does not change the exit code |
| `child.aborted`, `invocation.cancelled` | The command was stopped by a signal or cancelled. No evidence changed for its result |
| `evidence.superseded` | Other evidence for the same inputs takes precedence. Nothing to do |
| `evidence.cleanup-failed` | Old evidence of the whole command could not be removed. The message says why |
| `internal.error` | A defect. Report it with the message |
| `process.start-failed` | The command does not exist or cannot be executed. It is started without a shell |
| `invocation.nested` | The command itself uses `notaro run`. Use only one of them |
| `integration.silent` | The command contained no instrumented tests, but the policy expects them. Check the packages |
| `integration.diagnostic`, `integration.diagnostics-dropped` | An integration reported something with an invalid code, or too much. Harmless |
| `integration.incompatible` | Different versions of `notaro` and the packages |
| `environment.unsupported` | OpenSSL is missing. Install `libssl3` |

### .NET projects

These explain why a project has no evidence or was executed although it has some. They never change the result or the exit code. `partId` names the project in `validation.parts[]`.

| Code | Meaning and remedy |
| --- | --- |
| `dotnet.hook.missing` | There is no solution hook: add it ([set up](dotnet.md#set-up), step 3). As `info`, only the command as a whole has no evidence |
| `dotnet.tests.skipped` | The message has the number of skipped tests. `NotaroAllowSkippedTests=true` is right **only if the inputs cover everything that decides whether these tests are skipped**, such as a variable or the operating system. Otherwise evidence from where they are skipped also counts where they would fail. Declare that input first, or accept that the project runs |
| `dotnet.run.partial` | A filter or an unknown option. Leave it out for runs that should give evidence |
| `dotnet.msbuild.environment-unproven` | Set `DOTNET_CLI_USE_MSBUILD_SERVER=0`, and add the solution hook if it is missing. Do not remove the `environment` input to get a hit |
| `dotnet.result.unavailable` | MTP: the test process ended normally, but Notaro saw no results. The execution is called `aborted`, although the tests may have passed. Typical causes are `--retry-failed-tests` in the project and a test that ends the process |
| `dotnet.run.aborted` | MTP: the tests crashed, were cancelled, or ended with an exit code that says nothing about them. Look at the output of the tests |
| `dotnet.build.skipped`, `dotnet.watch.unsupported` | `--no-build` and `dotnet watch` never give evidence |
| `dotnet.entry.unproven` | Something else may have been built before the observation. Test a solution with the hook, or one project directly. If the message says that the MSBuild server could not tell which command it built for, set `DOTNET_CLI_USE_MSBUILD_SERVER=0` |
| `dotnet.settings.changed` | A target of the build changes the test settings, so the tests did not run with the described ones. Set them as properties of the project instead. With VSTest, a failed project is then called `aborted` |
| `dotnet.reuse.unsafe` | MTP with SDK 11 cannot skip single projects here: a project does not use Notaro, or `TESTINGPLATFORM_EXITCODE_IGNORE` is set |
| `dotnet.preparation.failed` | The message contains the cause, for example packages of different versions |
| `dotnet.force.ignored` | A wrapped script sets `NOTARO_FORCE`. Set it for `notaro run` itself, or use `--force` |

## It was reused, but should not have been

Something relevant is not an input. Typical are another operating system, another SDK, an untracked file that Git ignores, and a variable such as `Configuration`, or one that only the tests read: see [whole commands](configuration.md#reuse-of-whole-commands). Run with `--force` now, then declare it in `notaro.yaml` ([configuration](configuration.md)). If the validator then fails with unchanged inputs, the wrong evidence is removed, and the report shows `invalidated` for the command or the project; publish it if the evidence was shared.
