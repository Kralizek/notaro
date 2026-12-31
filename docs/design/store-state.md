# Store state and reconciliation

Event algebra, opaque observation tokens, conflicts and mutation semantics.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Envelope and join

Per-fingerprint envelope: serialize version, key, set E of unique events (UUIDv7, invalidation or composition-claim digest), optional currently eligible record with selection UUIDv7. A stored record implicitly observed E except own equivalent composition claims. Record survives merge iff all events newly visible from other side are equivalent claims of its own composition; a direct record tolerates none. Join unions E, rejects duplicate IDs with different payload, filters each candidate, then deterministic max ID of surviving equivalent kinds/structures (direct attestations may differ in provenance). No survivor means null record; keep all events. UUID order does not establish causality. No synthetic conflict IDs, predecessor graph, LWW for conflicting structures, or event deletion. Logical merge commutative/associative/idempotent is required (spike tested, not proved). Metadata persists even if a record is absent.

### Conditional mutation table

| Operation with captured observation | State/effect | Result |
| --- | --- | --- |
| Direct put | Current composition or any unseen event | Superseded, no change |
| Direct put | Otherwise | Applied if selected, otherwise Superseded; eligible record selected deterministically |
| Composition put | Same eligible structure current | Unchanged; no event or revision change |
| Composition put | Otherwise | Add unique claim even if candidate loses; Applied or Superseded |
| Remove | Any state incl missing/stale | Add unique invalidation; Applied |
| Retry within same operation | Same operation ID and payload already applied; do not add event twice | Original operation result, not a new mutation |
| Import | Join | No fake execution |

### Eligibility and operation identity

A direct record cannot beat unseen claims even when already invalidated. Same-structure claim exception cannot clear unseen failures. Fresh consistent execution observing all events may restore evidence. Generate operation ID once across provider-internal retries; retain the original logical outcome, and return it once to the caller, including Applied for a successfully committed Remove after an ambiguous internal write. This produces one report/event for that logical operation, not an artificial Unchanged or a duplicate applied event. An independent no-op remains Unchanged; cross-call exactly-once is not promised. A registration that was a no-op then rerun after changed structure may create a new claim. Unknown mutation outcome after external transport failure is error, never blindly retry.

### StoreRevision

Token opaque to engine, binds fingerprint and store identity plus observed event IDs (or equivalent state). Empty observation on pristine miss. Reject malformed, foreign or unavailable observed event IDs, including on miss; resolve IDs against permanent event state. No retained historical token mapping. Tokens/events not serialized in portable reports. Structural cleanup of prior direct evidence re-reads the originally observed fingerprint's current kind, independent of failure-result mutations; racing conservative invalidation can cost fresh work, not create false positives. No retention/compaction or consumer history API.

## Related specifications

- [Portable validation records](records.md)
- [Local filesystem storage](local-store.md)
- [Git synchronization](git-synchronization.md)
- [Provider catalog and process contracts](external-providers.md)

Decision history: [8251515186](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251515186), [8251700168](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
