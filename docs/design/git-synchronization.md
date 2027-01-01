# Git synchronization

Branch layout, remote policy, accepted tip, shallow clones, refresh and publish.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Branch and initialization

Default remote origin, configurable branch `notaro/store` under refs/heads (orphan, deterministic genesis/version descriptor, dedicated machine author/committer). Use Git CLI without any index; no checkout/index/worktree/source ref writes. Git itself may update the remote-tracking ref of the store branch, as an ordinary `git fetch` does.

Local bookkeeping lives in `refs/notaro/<store>/`: `accepted/<generation>` is the accepted tip together with the local generation that incorporated it, in one ref so that both always change atomically. `incoming` and `outgoing` keep the fetched tip and the new commit alive during one synchronization, which deletes them at its end. Nothing reads what an interrupted one left. `<store>` is the SHA-256 of the canonical JSON object with the remote name, branch and workspace-relative path. The envelopes are in the folder `notaro/<store>` of the Git common directory.

### Offline use and remote policy

No network activity for ordinary run/verify. No configured remote: local operation remains useful, but explicit refresh/publish fail operationally (exit 2); this differs from a provider without optional sync capability, which reports notSupported. Preserve append-only accepted remote ref in store namespace (keyed by remote name, branch, workspace-relative path; companion local generation ID), reject non-descendant/deleted/recreated previously accepted remote (judged by the real objects: local replacement refs and grafts are ignored), malformed layout, incompatible version, ref prefix collision; no forced push, repair or bypass of remote security. Git author metadata is not evidence identity; signing deferred; protected/signed-commit-only branch failure is actionable. A distinct store branch ruleset should allow direct unsigned store updates while protecting against force push/deletion; never change source branch rules.

### Shallow clones

A shallow source checkout can fetch only store ref and sufficient needed ancestry to establish accepted-tip continuity without deepening unrelated branches. No historical per-record/merge-base traversal.

### Refresh

Acquire/coordinate per-store sync, fetch/validate remote tip and descriptor, join every remote per-key state durably under local lock, only then advance accepted tip and record its local generation. No accepted-tip-only delta scan may omit a record missing locally. On a missing/mismatched local generation, retain the accepted ancestry anchor, require ancestry-validated full import even if the remote tip is unchanged, and only clear recovery status after durable completion; use surviving local envelopes in joins. A detected local loss may have destroyed unpublished events, so no recovery can claim those invalidations were restored; emit an actionable warning and recommend fresh execution before certifying evidence when local integrity was lost. Interrupted refresh repeatable; monotonic event union. Detect remote corruption (including vanished permanent events/keys inconsistent with append-only state).

### Publish

Refresh accepted snapshot, build candidate tree from it plus merged local envelopes, commit only changed snapshot; non-force fast-forward push `--no-verify`, bounded retry after remote advance by re-fetch/join/rebuild. Concurrency cannot lose local updates made after scan; they can await next publish. Advance accepted reference and associated generation only once all remote state durably folded in; never publish from an unrecovered/mismatched local generation. Serialize sync or equivalent CAS so bookkeeping never regresses; unrelated local writes remain concurrent.

### Hooks and deferrals

Optional Git hook can invoke explicit publish; no automatic install. Publish failure does not roll back local evidence. No implicit network, archival, automatic compaction or forced remote history rewrite.

## Related specifications

- [Local filesystem storage](local-store.md)
- [Store state and reconciliation](store-state.md)
- [Trust and certifying CI](trust.md)

Decision history: [8244793941](https://github.com/Kralizek/notaro/issues/2#issuecomment-8244793941), [8244742023](https://github.com/Kralizek/notaro/issues/2#issuecomment-8244742023), [8251700168](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
