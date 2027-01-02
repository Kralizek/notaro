<!-- Generated from docs/guide/commands.md by .github/workflows/scripts/skill-references.py. Do not edit. -->

# Commands and results

## Commands

| Goal | Command |
| --- | --- |
| Validate, reusing evidence | `notaro run -- COMMAND ARG...` |
| Check only, never execute | `notaro verify -- COMMAND ARG...` |
| Execute in any case | `notaro run --force -- COMMAND ARG...` |
| Get or share evidence | `notaro refresh`, `notaro publish` |

`--` is required, and everything after it is the exact command. It is started directly, without a shell: for pipes or `&&`, wrap a script. Another argument or directory is another validation. `notaro help` and `notaro --version` print help and the version.

If a tool manifest of the repository lists `notaro.cli`, run `dotnet tool restore` once and write `dotnet notaro` instead of `notaro`: see the [.NET tool](https://github.com/Kralizek/notaro/blob/master/docs/installation.md#net-tool). Commands, reports and evidence are the same.

A validation that was cancelled or whose inputs changed proves nothing. The [.NET packages](dotnet.md) decide for each project on its own: one run can create, remove and keep evidence at the same time, whatever its exit code is.

The first termination signal is forwarded to the command. Notaro waits up to 10 seconds, ends what is left, and exits with 2 without changing evidence for the result. A second signal ends the wait.

## Options

| Option | Commands | Effect |
| --- | --- | --- |
| `--config FILE` | all | Use this [configuration](configuration.md) instead of searching for `notaro.yaml` |
| `--root DIRECTORY` | all | Use this workspace root. Needed if the configuration is outside the checkout |
| `--format text\|json` | all | Format of the report, `text` by default |
| `--quiet` | all | Leave out informational text. Warnings and errors are still printed |
| `--events-output FILE` | all | Append [events](#events) to this file or pipe |
| `--alias NAME` | `run`, `verify` | The command must match this [alias](configuration.md#aliases) |
| `--integration POLICY` | `run`, `verify` | `optional`, `expected` or `required`: see [whole commands](configuration.md#reuse-of-whole-commands) |
| `--force` | `run` | Execute although evidence exists. `NOTARO_FORCE=true` does the same |
| `--preserve-exit-code` | `run` | Exit with the code of a failed validator instead of 1. It never hides an error of Notaro |

## Exit codes

| Exit code | Meaning | What to do |
| --- | --- | --- |
| 0 | Passed, executed or reused. Also a synchronization that the store does not support | Continue |
| 1 | The validator failed, or `verify` found no evidence | See `childExitCode`. After `verify`, use `run`. If `verify` still misses, look at `validation.parts[]`: one `disabled` project means that the whole command is never verified |
| 2 | Notaro could not do its job completely. This says nothing about the validated code, and evidence may have changed before the error | Read `diagnostics`; see [troubleshooting](troubleshooting.md) |
| 3 | The command passed, but the inputs changed meanwhile. Parts that finished earlier may have new evidence | Run it once more. If it repeats, the command writes a file that counts: see `git status` |

## Reports

The text report of `run` goes to standard error, because standard output belongs to the command. With `--format json`, the report is the only standard output, and the standard output of the command goes to standard error. To decide something in a program, use it, and read `outcome`, `validation.execution` and `diagnostics[].code`, never the text of a message. The format is described by [report.schema.json](https://github.com/Kralizek/notaro/blob/master/protocols/json/report.schema.json).

A diagnostic with a `partId` is about that part. For a command with .NET tests, `validation.parts[]` has the same fields per project.

| Field | Values |
| --- | --- |
| `verification` | `verified`, `missing`, `disabled` (opted out), `notEvaluated`, `error` |
| `execution` | `reused`, `succeeded`, `failed`, `aborted`, `noTests`, `incomplete`, `notStarted`. Parts of a command that was reused as a whole are `notStarted` |
| `evidence` (what happened to the record) | `created`, `invalidated`, `unchanged`, `superseded`, `inputsChanged`, `notEligible`, `notAttempted`, `error` |
| `composition` (the command as a whole) | `registered` or `unchanged`: it can be skipped next time. `incomplete`: it cannot. Also `superseded`, `inputsChanged`, `notAttempted`, `error` |

With the .NET packages, the command itself shows `evidence` as `notAttempted`, and `composition` says whether it can be skipped next time. `invalidated` means that no earlier success for these inputs counts any more, whether or not there was one.

## Events

`--events-output` appends one JSON event per line, for example when a validation is executed or reused, an attestation is created, the store is published or the invocation is completed. The format is [event.schema.json](https://github.com/Kralizek/notaro/blob/master/protocols/json/event.schema.json). Several invocations may append to one file; `metadata.invocationId` separates them. Delivery is not guaranteed.
