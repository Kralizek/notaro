# Command line and execution policy

CLI surface, hashed identities and aliases, participation, run/verify and force.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Command surface and identity

The formal definition is [notaro.json](../../protocols/opencli/notaro.json) (OpenCLI). Arguments are separated at the first `--` before any parsing, so the command is forwarded exactly, including empty arguments. Verbs run/verify -- EXECUTABLE ARG..., refresh, publish, help/version. --config, --root, --format text|json, --quiet, --events-output as applicable; run --force, --preserve-exit-code; run/verify --alias and --integration optional|expected|required. Reject meaningless options; exact parsed argv after --, direct process invocation. Generic identity command:sha256:<lowercase 64 hex> over JCS {args:[...],directory:"."}. No raw argv persisted in identity/reports/events. Golden vector: `{"args":["dotnet","test"],"directory":"."}` → `command:sha256:e999a349e95516483fff7cbb4a20a4fd5df77cda936314a408f95b1db89cf618`. Alias identity incorporates alias name plus canonical definition digest (command, directory, ordered optionalPrefixes semantics); exact automatic or explicit match, reject ambiguity, changed definition changes identity. An omitted alias directory is the resolved workspace root (not the declaring config directory); permitted ordered prefixes do not permit chained prefixes or extra arguments. Unchanged alias intentionally covers equivalent accepted invocations. Hash not encryption. Force via --force or NOTARO_FORCE=true; all reuse off, identity/opt-out unchanged. Force for artifacts; no automatic inference. Under `notaro run`, only the coordinator decides about force, from its own option or environment. `NOTARO_FORCE` set by the wrapped command for a process below it has no effect. The .NET integrations warn if it contradicts the decision of the coordinator.

### Integration participation

| Participation | run on miss/silence | generic evidence read/write |
| --- | --- | --- |
| optional | execute; silence allows generic reporting | yes, only if no observed native participation |
| expected | execute; silence warns | never |
| required | execute; silence operational error 2 | never |

"Never" means that generic evidence neither replaces an execution nor is created. A definitive failure with unchanged inputs still removes existing evidence for the command, under every policy: it was wrong for whoever reads it with `optional`.

### Signals

The first termination signal cancels: Notaro forwards it to the child, waits up to 10 seconds, kills what is left and exits 2 without changing evidence. A second signal ends the wait. A child that is terminated by a signal has no definitive result either.

### Reuse and execution

If required root/preflight inputs cannot be computed or config/root is invalid, explicit run/verify exits 2 before launching the validator (no partial fingerprint or silent fallback). A provider failure discovered later in a native part is an operational error in the explicit wrapper while its actual child outcome remains separately reported. Standalone native execution remains fail-open for the validator with evidence disabled; a wrapped integration announces participation even when ineligible. Verify never launches process; expected/required generic hit is miss; a fully verified composition short-circuits under any policy, without opt-in, and starts, builds and restores nothing. Otherwise run launches the command, and its native parts are reused one by one. Observed native participation prohibits fallback, including when evidence is bypassed. A previously observed direct parent record is replaced by eligible complete composition, otherwise conservatively cleaned up as a structural invalidation independent of execution outcome: re-read the originally observed fingerprint and remove only if it still has a direct record. This applies when inputs change (original key only), child aborts/cancels or becomes ineligible, where bounded shutdown permits. Do not invent a successful cleanup after abrupt interruption; report failed/unfinished cleanup as such. A concurrent new composition may be conservatively invalidated by a race; no false evidence results. Do not create failure evidence at the new fingerprint or treat this cleanup as a definitive failed execution. Complete parent registration needs authoritative full scope (inner test manifest is not outer script validation), successful outer exit and consistent inputs, and does not proceed when a required non-disabled part is unproven, partial, aborted, no-tests, incomplete or successful-but-ineligible. Explicitly disabled parts are still represented in complete structure. Definitive outer failure invalidates parent, independent eligible successful leaves persist; cancelled/infra/nondefinitive no parent failure-result mutation (distinct from the direct-record structural cleanup above). Disabled parts remain structural and block full verify; they still participate and report actual outcome, including when all parts opt out. Partial invocations never masquerade as full. Nested wrapper with active parent: safely reject/delegate with parent notified, no independent coordinator or generic fallback. Multiple actual occurrences require unique execution correlation even same validation identity; no conflating retries and real repeated runs.

## Related specifications

- [Workspace and configuration](configuration.md)
- [Portable validation records](records.md)
- [Native .NET integrations](native-integrations.md)
- [Machine-readable results and exit status](reports.md)

Decision history: [8249925846](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249925846), [8250115328](https://github.com/Kralizek/notaro/issues/2#issuecomment-8250115328), [8251076286](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
