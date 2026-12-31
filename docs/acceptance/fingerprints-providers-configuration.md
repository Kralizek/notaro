# Acceptance — Fingerprint, providers and configuration

Scenarios A01–A08. Apply the shared [test method and release gates](../acceptance.md). These are required product scenarios, not tests already passed.

| ID | Setup/action | Required observation |
| --- | --- | --- |
| A01 | Golden JCS/digest vectors across providers/platforms, reordered keys/whitespace, Unicode, arrays, names and case-sensitive identities | Exact shared lowercase 64-hex digest for equivalent bytes; changed semantic value/order/name/identity differs. Null distinct from missing; duplicate keys, malformed JSON, unsafe integer (2^53), invalid Unicode error; no partial fingerprint. |
| A02 | Fresh Git tree content then modify tracked/untracked; stage, commit, clone, rebase/squash/reorder without changing contents | Equal eligible content yields equal source contribution, actual edits/path/mode changes differ. Repository ignores apply only to untracked; personal/global excludes cannot erase relevant files. Tracked ignored files included; store files outside hash. No reliance on index, branch or commit ID. |
| A03 | Unsupported symlinks/submodules/LFS/sparse/missing/unreadable case-colliding entries; filesystem exclusions/root | Canonical walk stable for supported entries; unsafe/ambiguous unsupported entries produce clear error/ineligibility rather than partial key; no symlink escape. Filesystem local evidence never fingerprints itself. |
| A04 | Same source across default OS/arch; explicit alternate input config; provider version upgrade identical value | Platform default differences prevent cross-platform hit; explicit providers replace presets, no invisible contribution; provenance version recorded on new evidence but doesn't change key with identical value. |
| A05 | Nested cwd, ancestor config across Git boundary, implicit Git root, non-Git cwd; invalid nested/root/version/empty input; explicit external config with --root | Shared resolver and portable paths; invalid config errors; external config origin distinct from checkout root; no downward/multi-root/repo aggregation. Provider process mode config/root/current validated, current forbidden for stores/services. |
| A06 | Executable stdout exact bytes vs newline, nonzero or cancellation; plugin missing/null value, malformed output, extra properties and version/role mismatches | Value/bytes and expected provenance only; cancellation/error not miss; unknown optional fields accepted; stdout/stderr separation. No secrets in reports. |
| A07 | Batch store Find with duplicate/missing keys, unknown union, mismatched key, required booleans; mutation and optional synchronization responses | One lookup per distinct key incl miss/revision; JSON/protobuf semantically aligned, operational errors not misses; applied/superseded/unchanged distinct. Optional unsupported no-op, mandatory unsupported error, no forced describe. |
| A08 | Service concurrent first operations, wrong role, slow startup, dead parent, IPC collision, cancellation and shutdown; cross-language fixture | One process per instance, concurrent calls, private endpoint actually isolated, compatible messages incl false/absence, terminate/cleanup; no blind mutation retry after lost response or duplicate service. No persistent daemon. |

## Normative design

- [Fingerprint format and equivalence](../design/fingerprints.md)
- [Built-in input providers](../design/input-providers.md)
- [Workspace and configuration](../design/configuration.md)
- [JSON/stdio plugin protocol](../design/plugin-protocol.md)
- [Managed service gRPC protocol](../design/service-protocol.md)
