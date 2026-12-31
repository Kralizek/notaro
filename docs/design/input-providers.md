# Built-in input providers

Repository/filesystem snapshot inputs, platform defaults and executable output.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Scope and selection

Defaults: in a Git repository, the Git input provider covers the entire containing repository, not merely a nested workspace root or project. This includes shared source outside a workspace rooted below the Git root. Entry paths within the **provider contribution** are relative to the Git root, whereas portable validation descriptors remain relative to workspace root. Include the workspace's Git-root-relative path ('.' for the Git root) as the Git provider scope discriminator: otherwise two nested workspaces with the same repository snapshot and command `.` could collide. It is portable across checkouts/worktrees. Reject a workspace root above/outside the containing Git root when using kind: git; no multi-repository aggregation. Outside Git the filesystem input covers the resolved workspace root, with explicit exclusions and store/metadata outside fingerprinted scope.

Git uses the index to select tracked paths; include relevant non-ignored untracked paths, honoring repository .gitignore (not personal/global excludes or .git/info/exclude). Content/type/mode comes from actual working-tree state, not the staged blob, committed blob or commit ID. Tracked ignored entries remain included. Stage/commit transitions that preserve eligible path membership and materialized content produce identical contributions; force-adding an ignored file changes membership and can change the fingerprint. Canonical sorted provider-relative paths, entry type, normalized executable mode where relevant, digest of actual bytes; no timestamp or staging status in identity.

### Materialization and special entries

| Entry | MVP behavior |
| --- | --- |
| Regular file | Hash actual bytes, type, path and relevant normalized mode; include modifications and deletion/absence distinctly. |
| In-scope symbolic link | Hash link entry type and exact link text, not followed target bytes as a duplicate entry. Require resolution to a covered target wholly within provider scope; target file or directory contents must be independently covered. Reject dangling/cyclic, external or otherwise uncovered/ignored targets and unsupported link materialization; no traversal through a link outside scope. |
| LFS file | Hash actual working-tree bytes, whether hydrated content or pointer. Pointer and hydrated bytes normally differ. Do not fetch or infer content from LFS metadata. |
| Sparse checkout | Fingerprint actual materialized tracked and eligible untracked entries; explicitly encode absent tracked paths (including sparse absence) so they cannot match a materialized file. Never read staged or committed blob as a substitute. Where sparse/materialization state cannot be established reliably, reject. |
| Submodule | Reject in 0.1.0; do not claim its independent repository contents are covered. |
| Unreadable/uncertain special entry, case or normalization collision | Operational error; never omit silently or collapse entries. |

Filesystem walk deterministic with explicit exclusions; apply the same safe link/entry rules relative to its own input scope. Before implementation acceptance, fix exact entry schema, absence/type/mode encoding and cross-platform golden vectors. An input provider failure is an operational error: an explicit CLI command does not launch a validator when a required preflight input cannot be computed. A later native-part provider error appears as an operational wrapper error alongside actual child outcome; standalone native validator runs normally without evidence and reports why. Unsupported options that the integration recognizes are an ineligible route, not a generic provider error.

### Platform input

Built-in **kind: platform** (input only) contributes normalized OS and architecture, accounting for both host OS architecture and Notaro process architecture when emulated (e.g. `{"os":"linux","osArchitecture":"x64","processArchitecture":"x64"}`; stable vocabulary to be specified/tested across supported hosts). This does not claim the child runs at the same architecture as Notaro; declare materially relevant child toolchain/runtime explicitly. Both Git and filesystem presets include this named input. Explicit configuration entirely replaces presets: include platform explicitly to retain OS/architecture discrimination or deliberately omit it where cross-platform equality is appropriate; no implicit defaults in explicit configuration. This does not fingerprint every SDK, OS version or runtime/environment dependency.

Ignored build artifacts, arbitrary env/toolchain/settings are not comprehensively observed by default. Configure additional relevant values deliberately.

## Related specifications

- [Fingerprint format and equivalence](fingerprints.md)
- [Workspace and configuration](configuration.md)
- [Provider catalog and process contracts](external-providers.md)

Decision history: [8235284334](https://github.com/Kralizek/notaro/issues/2#issuecomment-8235284334), [8251076286](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
