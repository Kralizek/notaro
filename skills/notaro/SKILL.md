---
name: notaro
description: Avoid repeating validations (tests, lint, format checks, analyses) that already succeeded with the same inputs, using the notaro command and the Notaro packages for dotnet test. Use when a repository contains notaro.yaml or references Notaro packages, when asked to add Notaro, share validation evidence, write a Notaro provider, measure whether Notaro would pay off in the user's repository, or explain why a validation did or did not run.
---

# Using Notaro

Guidance for repositories that use Notaro 0.1, not for changing Notaro itself.

A successful validation leaves an **attestation** for a **fingerprint**: a digest of its identity and all configured inputs. Equal fingerprint means reuse, anything else means a fresh run. If the validator later fails with the same fingerprint, the evidence is removed. A validation that was cancelled or whose inputs changed proves nothing. This is decided for each .NET project on its own: one run can create, remove and keep evidence at the same time, whatever its exit code is.

Notaro is a platform, not a build system. You and the repository owner are responsible for configuring all relevant inputs, ensuring the validator does the intended work, and producing required artifacts. A match proves equivalence of the **declared** inputs, not that every dependency was declared. Native integrations can provide stronger observations of their own execution; do not rely on implicit workload-specific input discovery.

## Commands

| Goal | Command |
| --- | --- |
| Validate, reusing evidence | `notaro run -- COMMAND ARG...` |
| Check only, never execute | `notaro verify -- COMMAND ARG...` |
| Execute in any case | `notaro run --force -- COMMAND ARG...` |
| Get or share evidence | `notaro refresh`, `notaro publish` |

`--` is required, and everything after it is the exact command. It is started directly, without a shell: for pipes or `&&`, wrap a script. Another argument or directory is another validation.

Use `--format json` to decide something in a program; it is the only standard output then. Read `outcome`, `validation.execution` and `diagnostics[].code`, never the text. A diagnostic with a `partId` is about that part. For a command with .NET tests, `validation.parts[]` has the same fields per project. `evidence` says what happened to the record: `created`, `invalidated`, `unchanged`, `superseded`, `inputsChanged`, `notEligible`, `notAttempted` or `error`. With the .NET packages, the command itself shows `notAttempted` and `composition` says whether it can be skipped next time: `registered` or `unchanged` means yes, `incomplete` no. `invalidated` means that no earlier success for these inputs counts any more, whether or not there was one. `verification` is `verified`, `missing`, `disabled` (opted out), `notEvaluated` or `error`. `execution` is `reused`, `succeeded`, `failed`, `aborted`, `noTests`, `incomplete` or `notStarted`; parts of a command that was reused as a whole are `notStarted`.

| Exit code | Meaning | What to do |
| --- | --- | --- |
| 0 | Passed, executed or reused | Continue |
| 1 | The validator failed, or `verify` found no evidence | See `childExitCode`. After `verify`, use `run`. If `verify` still misses, look at `validation.parts[]`: one `disabled` project means that the whole command is never verified |
| 2 | Notaro could not do its job completely. This says nothing about the validated code, and evidence may have changed before the error | Read `diagnostics`; see [troubleshooting](references/troubleshooting.md) |
| 3 | The command passed, but the inputs changed meanwhile. Parts that finished earlier may have new evidence | Run it once more. If it repeats, the command writes a file that counts: see `git status` |

## Adding Notaro to a repository

1. Try `notaro run --format json -- COMMAND` twice without any configuration, and read the second report. `validation.execution` is `reused`: the command did not start. With the .NET packages, it starts again if a project has no evidence. Then look at `validation.parts[]`: each project is `reused` or has a reason not to be.
2. If something ran again, find out why before you change anything: [troubleshooting](references/troubleshooting.md). An opted-out project, skipped tests or a changing input are as likely as a generated file. Ignore generated files that are not relevant inputs, such as `TestResults/` when no validation reads them. `.gitignore` works only for files that Git does not track: a tracked one counts until you remove it from the index (`git rm --cached`). Do not exclude a file that a validation depends on just because another command generates it. A fresh run is correct whenever a source or relevant input changed, so never hide one to get a hit.
3. Ask what else can change the result: the operating system or architecture, the version of the SDK, interpreter or tool, environment variables (for .NET also those that MSBuild reads as properties, such as `Configuration`), an untracked file that Git ignores (such as local settings), a database, a network service. **None of these counts by default.** Declare each as an input in `notaro.yaml`; see [configuration](references/configuration.md). If you cannot, do not use Notaro for that validation.
4. If evidence is shared between machines, fix the line endings: `* text=auto eol=lf` in `.gitattributes`. Notaro compares the bytes on disk, and whether a file is executable.
5. For `dotnet test`, prefer the packages over wrapping alone: they reuse per project. See [.NET tests](references/dotnet.md).
6. Prove it: change a relevant input and confirm a fresh run, then undo it and confirm reuse, per project for .NET.

## Rules

- Never report a reused result as an execution. Say that evidence was reused.
- Never delete files below `.git/notaro`, edit the store branch or its refs, or force-push it to solve a problem.
- Never make an input less precise, or remove one, just to get a hit.
- Do not run `notaro publish` unless the user or the repository's rules allow sharing. Never give a job that runs untrusted code permission to publish.
- Use `--force` when you need files that the command creates, such as build outputs, packages or reports, or when the user asks for a real run. Reuse restores nothing, and a skipped `dotnet test` does not build either and exits with 0 without the report that `--logger` names.
- Do not wrap a command that already runs `notaro run`, and do not add `--no-build` or test filters to evidence runs. With the .NET packages they never give evidence. Without them they do, and after a reused build `--no-build` tests whatever was built last: the evidence can be **false**.

## Read when needed

- [Configuration](references/configuration.md): inputs, variables, aliases, reuse of whole commands
- [.NET tests](references/dotnet.md): packages, solution hook, opt-outs
- [CI and sharing](references/ci.md): publishing, read-only jobs, trust
- [Providers](references/providers.md): own inputs and stores
- [Measuring the impact](references/measuring.md): rehearse local run to CI, and replay the repository's own commits, to decide whether to adopt Notaro
- [Troubleshooting](references/troubleshooting.md): unexpected runs, diagnostics, recovery
