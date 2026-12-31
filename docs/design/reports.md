# Machine-readable results and exit status

JSON/text contract, dispositions, diagnostics and exit precedence.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Output contract

One version:1 JSON report stdout, child stdout/stderr to stderr; text from same model, quiet only suppresses informational text.

### Invocation and validation result

Fields operation, invocationId, outcome, exitCode, optional childExitCode, durationMs, integration {policy,participation}, optional validation tree and diagnostics. Node identity, root-relative workingDirectory/target, optional fingerprint, verification verified|missing|disabled|notEvaluated|error, execution notStarted|reused|succeeded|failed|aborted|noTests|incomplete, evidence unchanged|created|invalidated|superseded|inputsChanged|notEligible|notAttempted|error, optional composition status registered|unchanged|superseded|inputsChanged|incomplete|notAttempted|error, parts, optional original attestation/data. Deterministic order identity/target then occurrence ID; UTC timestamps, nonnegative duration. Diagnostics stable code/severity/message/optional partId. No revision, endpoint, raw inputs/args or env secrets. Verify no child exit/execution or mutation; sync reports completed|notSupported|error.

### Exit codes

0 success, 1 failure/miss, 2 operational error, 3 inputs changed if no higher-priority error or definitive execution failure. Preserve actual childExitCode separately; --preserve-exit-code maps actual child failure, never masks operational error. Superseded/unchanged/notEligible not execution failure; successful-but-ineligible retains execution=succeeded with evidence=notEligible, not noTests or aborted. Structural direct cleanup reports actual mutation independently of execution failure disposition; standalone preserves platform outcome. Explicit failure to persist after successful child remains Notaro error.

## Related specifications

- [Command line and execution policy](cli.md)
- [Native invocation coordinator protocol](invocation-protocol.md)
- [Hooksmith event stream](events.md)

Decision history: [8249925846](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249925846), [8250115328](https://github.com/Kralizek/notaro/issues/2#issuecomment-8250115328). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
