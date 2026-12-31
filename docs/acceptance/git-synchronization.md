# Acceptance — Git synchronization

Scenarios D01–D07. Apply the shared [test method and release gates](../acceptance.md). These are required product scenarios, not tests already passed.

| ID | Setup/action | Required observation |
| --- | --- | --- |
| D01 | New clones/no remote/no store branch; configurable branch and prefix collision | Local works offline; explicit sync without configured remote exits 2 (not optional unsupported); deterministic genesis/descriptor for supported object format; collision error actionable, no consumer ref rename/delete. |
| D02 | Publish first, refresh another clone, verify; source history diverges/squashes; concurrent independent transports | Equivalent content reused with original attester; explicit sync only; store transport branch separate from source, no worktree/index effects. |
| D03 | Remote divergent non-fast-forward push, multiple clones competing and concurrent local update during scan, repeated refresh | Bounded retry validates new accepted ancestry; start from remote snapshot and join local; no event loss, no lost post-scan local updates, eventual convergence after repeated publish. No global snapshot promise. |
| D04 | Kill between remote records and accepted ref; kill after push before local bookkeeping; concurrent refresh/publish and worktree; remove/mismatch local generation while accepted ref survives; delete one local remote-backed envelope | Accepted ref/generation never leads durable incorporation or regresses; repeat converges and crash-acknowledged invalidations preserved. Generation mismatch requires explicit full ancestry-validated import even at same tip; no lookup/publish from unrecovered local state; import missing remote envelopes, preserve surviving events. Warn that externally destroyed unpublished events cannot be recovered. No accidental force or local source mutations. |
| D05 | Depth-1 source checkout, store depth-1 fetch then valid advance, force rewrite/squash/deletion/recreation, corruption/event deletion | Fetch sufficient store ancestry only, unrelated source depth unchanged; valid advance accepted, rewrite/unknown ancestry/corruption fail safely with diagnostic, accepted ref preserved; no automatic repair. |
| D06 | Pre-push hook marker, signed-commit policy rejection, no remote and authentication failure | Internal push always --no-verify; no hook recursion; remote policy remains enforced, actionable error; local remains durable. No implicit network. |
| D07 | Trusted job publishes initial success, fresh same-fingerprint failure, explicit publish even when run fails, fresh clone refresh/verify | Remote invalidation blocks prior success; trusted-only write policy, cancellation/inappropriate failure handled explicitly; never give untrusted job write just to propagate invalidation. |

## Normative design

- [Git synchronization](../design/git-synchronization.md)
- [Local filesystem storage](../design/local-store.md)
- [Store state and reconciliation](../design/store-state.md)
