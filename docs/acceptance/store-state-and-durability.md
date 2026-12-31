# Acceptance — Store state and durability

Scenarios C01–C10. Apply the shared [test method and release gates](../acceptance.md). These are required product scenarios, not tests already passed.

Run common logical cases against every implemented store, including both built-in local configurations, external plugin and managed service reference fixture. Use captured opaque lookup tokens, distinct deterministic IDs for the model, UUIDv7 for implementation. Assert permanent events and current record eligibility, not just status.

| ID | Setup/action | Required observation |
| --- | --- | --- |
| C01 | Pristine missing token, two independent failures then delayed success observed first failure only, arbitrary merge order and clock skew | Both invalidations permanent; delayed success cannot revive; fresh observing both may restore. Stale remove always adds its event, even missing/advanced state. |
| C02 | Concurrent success/failure, delayed failure, duplicate event retry, multiple stale writers, same-key and different-key concurrency | Every unobserved invalidation blocks candidate, retry same ID idempotent; if fresh publication observes all events it can restore. Failure not a tombstone selected by UUID winner. |
| C03 | Direct attestation vs composition, stale direct never observed earlier now-invalidated claim, equivalent concurrent composition claims | Composition takes precedence; direct cannot survive unseen claims even retired. Equivalent claims can coexist and preserve eligible composition; no false invalidation from same structure alone. |
| C04 | Three clones: A registers Y, B copies; A replaces Y with Z; C independently X; merge in all orders. Repeat structure X following conflict resolution | All incompatible unseen claims block candidates regardless of discarded record/order; no synthetic reused conflict ID or best-clock winner; repeat claim unique. Fresh observing all can resolve. |
| C05 | Equivalent current composition registration/no-op; same request after changed structure; stale composition conflicting with unseen event | No-op keeps record/selection and token, no new event/commit/report of created evidence; later actual re-registration new claim; claim stored even if superseded. No-op must never hide an event needed for reconciliation. |
| C06 | Token from different fingerprint/store, malformed or missing observed event IDs; duplicate event ID with differing payload | Operational errors, no silent empty state; pristine missing token works; no in-memory mapping needed across processes. Ambiguous external call never blindly retried. |
| C07 | Property/exhaustive model of 2–4 clones, criss-cross, repeated/import orders, unique claims/invalidations/noops/stale/remove and arbitrary revision order | Join commutative/associative/idempotent; no eligible record with unseen event except equivalent composition claim. Compare with independent oracle; include counterexample controls and deterministic seed, at least spike's 100k random / 42,668 bounded exhaustive histories or demonstrably equivalent coverage. |
| C08 | 8/16/32 writers same and different shards/keys; contended lock and temporary rename; injected process kills before/after flush, replace, acknowledgement | No truncated reads, acknowledged invalidations retained; accurate errors if bounded contention fails, no silent lost writes; no global Git ref transaction per local write. Validate Windows and Linux (macOS if advertised); examine durable file vs directory flush behavior, distinguish process crash from power-loss guarantees. |
| C09 | Same repo separate worktrees, distinct store remote/branch, non-Git namespace | Shared logical store consistent, unrelated namespace isolated; independent keys concurrent; local read/write offline and no source tree/index modification. |
| C10 | 100+ repeat invalidations/claims and thousands of records; corrupted envelope, interrupted temp file | No compaction/deletion/resurrection; measure metadata growth; malformed authoritative envelope error, orphan temporary file not accepted; recovery documented. |

## Normative design

- [Store state and reconciliation](../design/store-state.md)
- [Local filesystem storage](../design/local-store.md)
- [Provider catalog and process contracts](../design/external-providers.md)
