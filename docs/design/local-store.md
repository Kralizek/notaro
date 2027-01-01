# Local filesystem storage

Persistent per-fingerprint envelopes, namespaces, locking and crash recovery.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Layout and namespace

One sharded envelope per fingerprint (e.g. first two hex characters directory, complete digest filename), separate versioned metadata. Git store local data resides under Git common directory, partitioned by the configured remote **name**, branch and workspace path relative to the containing Git root ('.' for repository root), never by remote URL or absolute checkout path. Adding the configured remote later or switching its URL spelling preserves the local evidence and accepted-tip checkpoint. A changed remote name/branch intentionally selects a different local namespace; when reusing the same name for a different endpoint, validate the previously accepted ancestry before importing/publishing. The workspace path distinguishes local namespaces inside one repository; the built-in Git contribution also includes this relative workspace discriminator so shared remote branch records from distinct nested workspaces cannot collide accidentally. A deliberately configured store without the Git input must provide its own appropriate inputs or distinct remote branch if isolating validations. Fallback filesystem data resides outside input scope in an isolated namespace. Worktrees share the same logical store; distinct validated remote/store namespaces do not share local envelopes.

### Atomic mutation and crash recovery

Lock per key/shard, waiting at most 30 seconds for others before reporting `store.unavailable`, read latest state, apply join/mutation, flush temporary file, atomic replacement and durability semantics appropriate to advertised OS; never expose partial JSON. An import may make many envelopes durable together: those that do not exist locally are written to the folder `import`, which no reader knows, and all are flushed before the first one gets its name under the lock of its shard. An envelope that exists locally may hold unpublished events, so it is always joined and replaced by itself. What an interrupted import left in `import` is never used; the next import deletes it. Interrupted updates recover without reviving or losing acknowledged invalidations. Corrupt present envelopes or missing events that an observed token requires are operational errors. With no per-fingerprint index, a missing individual file alone is indistinguishable from a genuine miss; do not claim arbitrary external deletion detection or automatic repair. Process interruption/durable acknowledged mutation guarantees are scoped to the supported storage failure model, not manual deletion or media loss. Unpublished invalidations destroyed by external loss cannot be recovered from Git.

Local store metadata contains a persistent generation ID; accepted-tip bookkeeping records both accepted commit and corresponding local generation. A missing/mismatched generation while accepted history exists marks the store as requiring recovery: do not treat it as a new empty store or accept evidence until explicit full import has completed from an ancestry-validated remote snapshot. Preserve surviving local events when importing. Warn that unpublished local data might have been lost. The generation ID is local bookkeeping, not portable evidence or remote namespace; do not discard the accepted ancestry anchor on mismatch.

### Concurrency and deferrals

No local branch commits, global CAS, transparent mutation batch, daemon or dirty tracking. Independent files need no global snapshot.

## Related specifications

- [Store state and reconciliation](store-state.md)
- [Git synchronization](git-synchronization.md)
- [Workspace and configuration](configuration.md)

Decision history: [8251515186](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251515186), [8251700168](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
