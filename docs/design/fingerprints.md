# Fingerprint format and equivalence

Canonical JSON, digest, numeric and provenance rules.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

Fingerprint document:

```json
{"version":1,"validation":"vstest:example","inputs":{"sdk":"11.0.100","source":"abc123"}}
```

RFC 8785 JCS UTF-8 bytes → SHA-256 lowercase 64 hex. Object member order irrelevant, arrays ordered, names/identity/value significant. JSON null valid, missing required value invalid; reject duplicate properties, invalid Unicode, non-interoperable numeric values and integers outside ±(2^53−1); exact higher precision values encoded as strings. Provider identity/version, paths as such, attester, execution time, raw args and reporting data are not separate hashed fields. Provider contributions may include scope-relative paths where semantically relevant; the Git provider contributes the workspace's repository-relative path to distinguish nested workspace identities. Providers must reflect context-dependent state in contributions. Ordinary executable contribution hashes exact stdout bytes (including newlines; lowercase SHA-256 string); stderr not input. Never log raw input values by default.

## Related specifications

- [Domain model and engine contracts](domain.md)
- [Built-in input providers](input-providers.md)
- [Portable validation records](records.md)

Decision history: [8235284334](https://github.com/Kralizek/notaro/issues/2#issuecomment-8235284334). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
