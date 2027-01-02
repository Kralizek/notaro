<!-- Generated from docs/guide/ci.md by .github/workflows/scripts/skill-references.py. Do not edit. -->

# CI and sharing

For choosing when to reuse evidence and when to require fresh execution, see [Adopting Notaro](adoption.md).

`run`, `verify` and `dotnet test` work offline. Only `refresh` and `publish` use the network, with the Git credentials of the environment.

| Job | Commands |
| --- | --- |
| Trusted, for example on the default branch | `refresh`, `run`, `publish` |
| Untrusted, for example a pull request from a fork | `refresh`, `run`. No permission to write |
| Release, audit | `run --force`, `publish` |

```yaml
jobs:
  test:
    runs-on: ubuntu-latest
    permissions:
      contents: write        # Only in a job that runs trusted code. Otherwise: read, and no publish step.
    steps:
      - uses: actions/checkout@v6
      - uses: Kralizek/notaro/actions/setup@v1.0.0-alpha.1
        with:
          version: 1.0.0-alpha.1
      - run: dotnet restore -warnaserror    # Never wrapped: see "Checks that must run every time"
      - run: notaro refresh
      - run: notaro run -- dotnet test
      - run: notaro publish
        if: ${{ !cancelled() }}
```

If the repository has Notaro as a [.NET tool](https://github.com/Kralizek/notaro/blob/master/docs/installation.md#net-tool), replace the setup step with `dotnet tool restore`, and `notaro` with `dotnet notaro`.

- **Content counts, not commits.** Another clone reuses evidence as soon as its files are the same, including `notaro.yaml`. `publish` shares evidence only, never your commits.
- **Line endings are content.** Add `* text=auto eol=lf` to `.gitattributes` before sharing between machines.
- **Publish after a failure as well.** Only then does a failed validation invalidate an earlier success for everybody else. Do not decide by the exit code: a run that ends with 1, 2 or 3 may have created evidence for some projects and removed it for others, and nothing is rolled back. The report shows it in `evidence`, for the command and for each entry of `validation.parts[]`. `publish` shares exactly what was recorded, and does nothing if that is nothing.
- **The system does not count by default.** A success on a developer's Windows or macOS machine is reused on a Linux runner. If a check can behave differently there, add the input [`platform`](configuration.md#inputs): then each system needs its own run.
- **Pin the SDK** in `global.json` with `"rollForward": "disable"`, and install it in the job. Projects do not reuse evidence of another SDK, but a [whole command](configuration.md#reuse-of-whole-commands) that is skipped does not notice it.
- **Variables of the workflow** that change the result, such as `Configuration`, must be declared as an input or passed as arguments.
- **A skipped command leaves nothing behind**, no build, package, coverage or test report. Steps that need them must create them, or use `--force`. A skipped command does not restore or audit either: see [below](#checks-that-must-run-every-time).
- **A shallow checkout is enough.**
- `publish` never forces and never runs Git hooks. If others publish at the same time, it merges and tries again; after too much competition it exits with 2, and repeating it is safe.
- Protect the store branch against force pushes and deletion. Allow direct, unsigned pushes to it.

## Checks that must run every time

Evidence says nothing about data that changes outside the repository. An advisory published after a success changes no file: the success is reused, and `notaro run` exits with 0 without restoring or building. Give such a check a step of its own that runs **without Notaro** in every CI run and fails by itself, as your policy requires.

| What can change | What to do |
| --- | --- |
| Advisories, licence or vulnerability databases, remote scanners | A separate step without Notaro in every run |
| Floating container images such as `:latest` | Pin a digest in the repository, so that it is part of the source |
| Version of a tool or SDK that a command uses | Declare the installed version as an [input](configuration.md#inputs) (`executable`). A pin in the repository is enough only if every machine that shares evidence really uses it: a skipped command does not check |
| Environment variables that change the result | Declare them as an [`environment` input](configuration.md#inputs) |

### NuGet

```sh
dotnet restore -warnaserror      # Never wrapped
notaro run -- dotnet test
```

This works the same with VSTest and MTP, on the .NET 10 and 11 SDKs:

- A plain `dotnet restore` reports an advisory as a warning and **exits with 0**. With `-warnaserror` it exits with 1, also when there is nothing new to restore.
- `-warnaserror` fails on every restore warning. To fail on high and critical advisories only, use `-warnaserror:NU1903,NU1904` (`NU1901` is low, `NU1902` moderate).
- The audit settings of your projects and environment apply to this step. With `NuGetAudit=false` it reports nothing, `NuGetAuditLevel` hides lower severities, and `NuGetAuditMode=direct` hides transitive packages. Keep the audit enabled.
- Put `-warnaserror` on the restore, not on a wrapped command that may be skipped. With MTP, `dotnet test -warnaserror` does not work anyway: the test application rejects the option.
- `--no-restore` is optional after this step: `notaro run -- dotnet test --no-restore` records and reuses evidence. It is another command, though. Projects reuse the evidence of `dotnet test` without it, but the command starts and builds until it has succeeded once itself. Developers and CI should use the same command.
- To name the solution, `dotnet test App.slnx` works everywhere. `--solution App.slnx` works with MTP only.

The step makes no promise that the advisory data is complete, current or available, and it is not a security policy by itself.

## Trust

- Anyone who can write to the store can claim any success, under any name. Evidence is not signed.
- Every record names who made it: `NOTARO_ATTESTER`, otherwise the Git author name, otherwise the user name of the system. `publish` shares that name with everybody who can read the repository.
- Trusted configuration does not make a job safe that runs untrusted code: that code could publish.
- For an untrusted checkout, take the configuration from a trusted place: `notaro run --config /trusted/notaro.yaml --root "$PWD" -- COMMAND`.
- Where a real execution is required, use `--force`. A reused success is a statement about an earlier run.
- Leave the workspace alone during a validation. Notaro reads it file by file, not as an atomic snapshot, so concurrent changes, including deliberate ones, can mislead it. Validate in a trusted, suitably isolated environment. This is not a defense against a malicious local user or process.
