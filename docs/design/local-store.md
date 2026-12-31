# Local filesystem storage

Persistent per-fingerprint envelopes, namespaces, locking and crash recovery.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Layout and namespace

One sharded envelope per fingerprint (e.g. first two hex characters directory, complete digest filename), separate versioned metadata. Git store local data resides under Git common directory, partitioned by workspace/effective remote+branch identity; fallback filesystem data outside input scope with isolated namespace. Worktrees share same logical store, separate stores cannot leak evidence.

### Atomic mutation and crash recovery

Lock per key/shard, read latest state, apply join/mutation, flush temporary file, atomic replacement and durability semantics appropriate to advertised OS; never expose partial JSON. Interrupted updates recover without reviving or losing acknowledged invalidations. Corrupt/missing expected data is operational error, not silent empty state.

### Concurrency and deferrals

No local branch commits, global CAS, transparent mutation batch, daemon or dirty tracking. Independent files need no global snapshot.

## Related specifications

- [Store state and reconciliation](store-state.md)
- [Git synchronization](git-synchronization.md)
- [Workspace and configuration](configuration.md)

Decision history: [8251515186](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251515186), [8251700168](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
