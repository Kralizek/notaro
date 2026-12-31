# Hooksmith event stream

EventDocument catalog, sequence, delivery semantics and privacy.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Envelope

Optional --events-output NDJSON Hooksmith EventDocument type,timestamp,source{kind:notaro,id:invocationId}, subject (validation identity/non-secret store id), metadata{version:1,invocationId,sequence}, data (same machine outcomes, no secrets/argv/revision).

### Catalog

Catalog validation.verified, validation.executed, validation.reused, attestation.created, attestation.invalidated, composition.recorded, store.refreshed, store.published, invocation.completed. Emit applied mutations once per logical operation, even if the provider had an internal retry; genuine unchanged/superseded operations do not emit applied mutations. Structural direct-record cleanup may emit attestation.invalidated without a failed validation outcome. No fake execution/reuse on permission or sync on notSupported.

### Ordering and delivery

Sequence local causal order (verified before execute/reuse, result before mutation, completed last); no global order/durable delivery. Destination init failure code 2 before execution; later delivery failure warns not changing exit; standalone no wrapper event stream. No Hooksmith runtime dependency.

## Related specifications

- [Machine-readable results and exit status](reports.md)
- [Command line and execution policy](cli.md)

Decision history: [8249925846](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249925846), [8250115328](https://github.com/Kralizek/notaro/issues/2#issuecomment-8250115328). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
