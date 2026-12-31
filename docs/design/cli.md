# Command line and execution policy

CLI surface, hashed identities and aliases, participation, run/verify and force.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Command surface and identity

Use OpenCLI as the formal definition. Verbs run/verify -- EXECUTABLE ARG..., refresh, publish, help/version. --config, --root, --format text|json, --quiet, --events-output as applicable; run --force, --preserve-exit-code; run/verify --alias and --integration optional|expected|required. Reject meaningless options; exact parsed argv after --, direct process invocation. Generic identity command:sha256:<lowercase 64 hex> over JCS {args:[...],directory:"."}. No raw argv persisted in identity/reports/events. Alias identity incorporates alias name plus canonical definition digest (command, directory, ordered optionalPrefixes semantics); exact automatic or explicit match, reject ambiguity, changed definition changes identity. An omitted directory is the declaring config directory; permitted ordered prefixes do not permit chained prefixes or extra arguments. Unchanged alias intentionally covers equivalent accepted invocations. Hash not encryption. Force via --force or NOTARO_FORCE=true; all reuse off, identity/opt-out unchanged. Force for artifacts; no automatic inference.

### Integration participation

| Participation | run on miss/silence | generic evidence read/write |
| --- | --- | --- |
| optional | execute; silence allows generic reporting | yes, only if no observed native participation |
| expected | execute; silence warns | never |
| required | execute; silence operational error 2 | never |

### Reuse and execution

Verify never launches process; expected/required generic hit is miss; admissible fully verified composition may short-circuit any policy only with explicit opt-in. Default run launches native to enable part-level reuse. Observed native participation prohibits fallback; old direct record replaced by eligible complete composition, otherwise invalidated conservatively. Complete parent registration needs authoritative full scope (inner test manifest is not outer script validation), successful outer exit and consistent inputs, regardless of successful leaves. Definitive outer failure invalidates parent, independent eligible successful leaves persist; cancelled/infra/nondefinitive no parent failure mutation. Disabled parts remain structural and block full verify; they still participate and report actual outcome, including when all parts opt out. Partial invocations never masquerade as full. Nested wrapper with active parent: safely reject/delegate with parent notified, no independent coordinator or generic fallback. Multiple actual occurrences require unique execution correlation even same validation identity; no conflating retries and real repeated runs.

## Related specifications

- [Workspace and configuration](configuration.md)
- [Portable validation records](records.md)
- [Native .NET integrations](native-integrations.md)
- [Machine-readable results and exit status](reports.md)

Decision history: [8249925846](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249925846), [8250115328](https://github.com/Kralizek/notaro/issues/2#issuecomment-8250115328), [8251076286](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
