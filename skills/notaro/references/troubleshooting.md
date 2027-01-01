# Troubleshooting

Start with `notaro verify --format json -- COMMAND`. It is safe: it starts and changes nothing. Compare `validation.identity` and `validation.fingerprint` between the two situations that should be equal.

For .NET projects, compare `validation.parts[]` of two reports of `notaro run --format json` instead. `verify` does not start the build, so it only knows the projects that an earlier complete run registered. It lists none without one, for example after a failure or a skipped test, and does not notice another configuration that comes from the environment.

## It runs although nothing changed

| Observation | Cause |
| --- | --- |
| Another `identity` | Other arguments, directory or alias definition; for .NET also configuration, platform, SDK or build properties |
| Another `fingerprint`, same `identity` | An input differs. Look at `git status`: the command may write a file that is not ignored. Then check every configured input |
| `composition` is reported, and only some `parts` are `reused` | Normal with the .NET packages: the command starts if one project has no evidence, and each decides for itself. Look at the parts that ran |
| A part is `verified`, but was executed | MTP with SDK 11 and no solution hook. See [set up](dotnet.md#set-up) |
| Same `fingerprint`, no evidence | It never succeeded, or failed later, or was not published or refreshed |
| `evidence` is `notEligible` | A run that proves too little: skipped tests, a filter, `--no-build`, a missing solution hook, or for MTP with SDK 11 an `environment` input without `DOTNET_CLI_USE_MSBUILD_SERVER=0`. A plain `dotnet test` usually names the reason. For filters, skipped tests and wrapped runs, compare with [the list](dotnet.md#never-evidence) |
| `verify` misses, all diagnostics are empty, and a part is `disabled` | That project is opted out, so the whole command can never be verified. The other parts are still reused |

Files that a command generates belong into `.gitignore`.

Line endings count as well, and `git status` does not show such a difference. `git ls-files --eol` does. Add `* text=auto eol=lf` to `.gitattributes`. Files that are already checked out keep their old endings until Git writes them again, so use a new clone.

## Diagnostics

| Code | Meaning and remedy |
| --- | --- |
| `inputs.changed` | Files changed during the run, for example through a formatter or an editor. Run again; if the command itself writes them, ignore them or commit the result |
| `input.unsupported-entry` | A submodule, a nested repository, a link that is broken or leaves the repository, or a file or folder that cannot be read. Remove or repair it, or use a `filesystem` input that excludes it |
| `input.failed`, `provider.failed`, `provider.protocol` | An input or store program failed or answered wrongly. Its error output is shown before the report. For an `environment` input, several spellings of one variable have different values: remove one. If the message says that a part was not known before the build, the solution hook is missing, or the program failed before the build |
| `configuration.invalid`, `usage.invalid`, `alias.mismatch` | The message names the setting. `compositionReuse` existed only in release candidates: remove it |
| `store.recovery-required` | The local store was deleted. Run `notaro refresh`. Unpublished failures are lost, so use `--force` for important validations |
| `store.corrupt`, `sync.remote-corrupt` | Do not edit or delete files. Tell the user |
| `sync.no-remote`, `sync.remote-unavailable`, `sync.push-rejected` | Remote, credentials or branch rules. Local evidence is safe |
| `sync.history-rewritten` | The store branch was force-pushed or replaced. Only the user can decide which history is right |
| `sync.contention` | Many publishers. Repeat `notaro publish` |
| `composition.incomplete` | The command as a whole has no evidence: a project could not prove a success, the solution hook is missing, or a script contains the `dotnet test`. Projects with `created` or `reused` are not affected. Look at the others, if there are any |
| `process.start-failed` | The command does not exist or cannot be executed. It is started without a shell |
| `invocation.nested` | The command itself uses `notaro run`. Use only one of them |
| `integration.silent` | The command contained no instrumented tests, but the policy expects them. Check the packages |
| `integration.incompatible` | Different versions of `notaro` and the packages |
| `environment.unsupported` | OpenSSL is missing. Install `libssl3` |

## It was reused, but should not have been

Something relevant is not an input. Typical are another operating system, another SDK, an untracked file that Git ignores, and a variable such as `Configuration`, or one that only the tests read: see [whole commands](configuration.md#reuse-of-whole-commands). Run with `--force` now, then declare it in `notaro.yaml` ([configuration](configuration.md)). If the validator then fails with unchanged inputs, the wrong evidence is removed, and the report shows `invalidated` for the command or the project; publish it if the evidence was shared.
