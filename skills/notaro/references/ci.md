# CI and sharing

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
      - uses: Kralizek/notaro/actions/setup@v0.1.0
        with:
          version: 0.1.0
      - run: notaro refresh
      - run: notaro run -- dotnet test
      - run: notaro publish
        if: ${{ !cancelled() }}
```

- **Content counts, not commits.** Another clone reuses evidence as soon as its files are the same, including `notaro.yaml`. `publish` shares evidence only, never your commits.
- **Line endings are content.** Add `* text=auto eol=lf` to `.gitattributes` before sharing between machines.
- **Publish after a failure as well.** Only then does a failed validation invalidate an earlier success for everybody else. Do not decide by the exit code: a run that ends with 1, 2 or 3 may have created evidence for some projects and removed it for others, and nothing is rolled back. The report shows it in `evidence`, for the command and for each entry of `validation.parts[]`. `publish` shares exactly what was recorded, and does nothing if that is nothing.
- **The system does not count by default.** A success on a developer's Windows or macOS machine is reused on a Linux runner. If a check can behave differently there, add the input [`platform`](configuration.md#inputs): then each system needs its own run.
- **Pin the SDK** in `global.json` with `"rollForward": "disable"`, and install it in the job. Projects do not reuse evidence of another SDK, but a [whole command](configuration.md#reuse-of-whole-commands) that is skipped does not notice it.
- **Variables of the workflow** that change the result, such as `Configuration`, must be declared as an input or passed as arguments.
- **A skipped command leaves nothing behind**, no build, package, coverage or test report. Steps that need them must create them, or use `--force`. Restore and [audit](measuring.md#changing-external-data) in a step of its own, without Notaro: a skipped command does neither.
- **A shallow checkout is enough.**
- `publish` never forces and never runs Git hooks. If others publish at the same time, it merges and tries again; after too much competition it exits with 2, and repeating it is safe.
- Protect the store branch against force pushes and deletion. Allow direct, unsigned pushes to it.

## Trust

- Anyone who can write to the store can claim any success, under any name. Evidence is not signed.
- Every record names who made it: `NOTARO_ATTESTER`, otherwise the Git author name, otherwise the user name of the system. `publish` shares that name with everybody who can read the repository.
- Trusted configuration does not make a job safe that runs untrusted code: that code could publish.
- For an untrusted checkout, take the configuration from a trusted place: `notaro run --config /trusted/notaro.yaml --root "$PWD" -- COMMAND`.
- Where a real execution is required, use `--force`. A reused success is a statement about an earlier run.
