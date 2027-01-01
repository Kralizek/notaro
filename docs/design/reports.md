# Machine-readable results and exit status

JSON/text contract, dispositions, diagnostics and exit precedence.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Output contract

One version:1 JSON report stdout, child stdout/stderr to stderr; text from same model, quiet only suppresses informational text.

The shape is [report.schema.json](../../protocols/json/report.schema.json).

- The text report of `run` goes to standard error, because standard output belongs to the wrapped command. With `--format json`, the command's standard output goes to standard error instead.
- The JSON report contains ASCII only and escapes everything else (`\u00fc`). Redirected output on Windows has the code page of the console, which readers do not know and which cannot show every character.
- Redirected output has no styling, progress or line wrapping.
- Diagnostics of an integration appear in the same `diagnostics` array as those of Notaro, with the `partId` of their part or without one for the whole invocation. They only explain, also with severity `error`: the exit code never depends on them. Their codes belong to the integration ([rules](invocation-protocol.md#diagnostics-of-integrations)).
- The text report prints equal diagnostics of several parts once, followed by the targets of these parts in brackets.
- Invalid arguments exit 2, with a JSON report if `--format json` was among them.

### Invocation and validation result

`outcome` is `passed`, `failed`, `missing` or `inputsChanged` for run and verify, `completed` or `notSupported` for synchronization, and `error` for exit code 2. `notSupported` exits 0.

Fields operation, invocationId, outcome, exitCode, optional childExitCode, durationMs, integration {policy,participation}, optional validation tree and diagnostics. Node identity, root-relative workingDirectory/target, optional fingerprint, verification verified|missing|disabled|notEvaluated|error, execution notStarted|reused|succeeded|failed|aborted|noTests|incomplete, evidence unchanged|created|invalidated|superseded|inputsChanged|notEligible|notAttempted|error, optional composition status registered|unchanged|superseded|inputsChanged|incomplete|notAttempted|error, parts, optional original attestation/data. Deterministic order identity/target then occurrence ID; UTC timestamps, nonnegative duration. Diagnostics stable code/severity/message/optional partId. No revision, endpoint, raw inputs/args or env secrets. Verify no child exit/execution or mutation; sync reports completed|notSupported|error.

### Exit codes

0 success, 1 failure/miss, 2 operational error, 3 inputs changed if no higher-priority error or definitive execution failure. Preserve actual childExitCode separately; --preserve-exit-code maps actual child failure, never masks operational error. Superseded/unchanged/notEligible not execution failure; successful-but-ineligible retains execution=succeeded with evidence=notEligible, not noTests or aborted. Structural direct cleanup reports actual mutation independently of execution failure disposition; standalone preserves platform outcome. Explicit failure to persist after successful child remains Notaro error.

## Related specifications

- [Command line and execution policy](cli.md)
- [Native invocation coordinator protocol](invocation-protocol.md)
- [Hooksmith event stream](events.md)

Decision history: [8249925846](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249925846), [8250115328](https://github.com/Kralizek/notaro/issues/2#issuecomment-8250115328). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
