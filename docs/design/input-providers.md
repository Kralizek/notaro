# Built-in input providers

Repository/filesystem snapshot inputs, platform, environment variables and executable output.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Scope and selection

Defaults: in a Git repository, the Git input provider covers the entire containing repository, not merely a nested workspace root or project. This includes shared source outside a workspace rooted below the Git root. Entry paths within the **provider contribution** are relative to the Git root, whereas portable validation descriptors remain relative to workspace root. Include the workspace's Git-root-relative path ('.' for the Git root) as the Git provider scope discriminator: otherwise two nested workspaces with the same repository snapshot and command `.` could collide. It is portable across checkouts/worktrees. Reject a workspace root above/outside the containing Git root when using kind: git; no multi-repository aggregation. The filesystem input, which is the default outside Git, covers the resolved workspace root, as [described below](#selection-of-the-filesystem-input).

Git uses the index to select tracked paths; include relevant non-ignored untracked paths, honoring repository .gitignore (not personal/global excludes or .git/info/exclude). Content/type/mode comes from actual working-tree state, not the staged blob, committed blob or commit ID. Tracked ignored entries remain included. Stage/commit transitions that preserve eligible path membership and materialized content produce identical contributions; force-adding an ignored file changes membership and can change the fingerprint. Canonical sorted provider-relative paths, entry type, normalized executable mode where relevant, digest of actual bytes; no timestamp or staging status in identity. A deleted or moved file therefore counts the same before it is staged, afterwards, once committed and in a new clone.

### Materialization and special entries

| Entry | MVP behavior |
| --- | --- |
| Regular file | Hash actual bytes, type, path and relevant normalized mode; include modifications. A tracked file that was deleted is no part of the contribution, whether or not that is staged. |
| In-scope symbolic link | Hash link entry type and exact link text, not followed target bytes as a duplicate entry. Require resolution to a covered target wholly within provider scope; target file or directory contents must be independently covered. Reject dangling/cyclic, external or otherwise uncovered/ignored targets and unsupported link materialization; no traversal through a link outside scope. |
| LFS file | Hash actual working-tree bytes, whether hydrated content or pointer. Pointer and hydrated bytes normally differ. Do not fetch or infer content from LFS metadata. |
| Sparse checkout | Fingerprint actual materialized tracked and eligible untracked entries; explicitly encode tracked paths that are missing because of sparseness (skip-worktree in the index) as absent, so they match neither a materialized file nor a commit that deletes it. Never read staged or committed blob as a substitute. Where sparse/materialization state cannot be established reliably, reject. |
| Submodule | Reject in 1.0.0; do not claim its independent repository contents are covered. |
| Unreadable/uncertain special entry, case or normalization collision | Operational error; never omit silently or collapse entries. |

Filesystem walk deterministic; apply the same safe link/entry rules relative to its own input scope. An input provider failure is an operational error: an explicit CLI command does not launch a validator when a required preflight input cannot be computed. A later native-part provider error appears as an operational wrapper error alongside actual child outcome; standalone native validator runs normally without evidence and reports why. Unsupported options that the integration recognizes are an ineligible route, not a generic provider error.

### Entry encoding

Both snapshot inputs contribute the SHA-256 of one canonical JSON array. It has one object per path, sorted by path in UTF-16 code unit order:

```json
[{"digest":"<sha256 of the bytes>","executable":false,"path":"src/a.cs","type":"file"},
 {"path":"src/link","target":"a.cs","type":"symlink"},
 {"path":"src/sparse.cs","type":"absent"}]
```

The contributions are `{"schema":"git/1","workspace":".","entries":"<sha256>"}` and `{"schema":"filesystem/1","entries":"<sha256>"}`. Golden vectors are in `protocols/vectors`.

- `executable` is the owner's execute permission on disk, whatever `core.fileMode` says: that setting only tells Git to ignore the mode, and the system still decides by it. Windows has no such permission, so there it is the mode in the index, and false for untracked files.
- `absent` is a path that Git marks as skip-worktree and that certainly has no file on disk. Any other tracked path without a file was deleted and has no entry. The flag comes from the same read of the index as the paths. It matters only if there is no file: what is on disk always counts. `assume-unchanged` does not matter.
- If it cannot be established whether a file exists, for example without permission to look, the input fails. Empty directories have no entry.
- An untracked file that vanishes while the input is observed is `absent` too, so that such an observation matches no other.
- A tracked path below a folder that became a link counts as missing if the snapshot contains the link itself, which must then lead to covered content. Otherwise it is rejected.
- A tracked file that became a folder of which Git lists no content is rejected, until its deletion is staged. Something may have been put there that the snapshot does not show.
- A folder that Git cannot open is rejected, although Git only warns and leaves its content out.
- Link text uses `/` on every platform. Absolute links are rejected: their text and target depend on the checkout.
- A link to a directory requires at least one covered entry below it.
- Paths that differ only in case or Unicode normalization, untracked nested repositories, submodules, named pipes, sockets and paths that are not valid UTF-8 are rejected.

### Selection of the filesystem input

```yaml
inputs:
  source:
    kind: filesystem
    settings:
      includeGitMetadata: false   # Default
      ignore:                     # Default: []
        - "**/bin/"
        - "*.log"
        - "!important.log"
        - "/TestResults/"
```

Three steps decide about every path below the workspace root, in this order. A later one never brings back what an earlier one left out, and nothing below a folder that was left out is looked at.

1. **Data of Notaro** never counts, whatever the settings are. Its places are found, not guessed from names, so a folder `notaro` of the consumer counts. They are: `notaro`, `refs/notaro` and `logs/refs/notaro` in the common Git directory of the workspace's repository and of every repository whose `.git` entry the walk meets; the folders `notaro/stores` and `notaro/sessions` in the user's local application data; and the temporary endpoints of the running process. A configured filesystem store inside the scope remains an error.
2. **Git metadata** counts only with `includeGitMetadata: true`. It is every entry named `.git`, whether folder, file or link (also `.GIT` where the file system finds it under that name), and the Git directory of the workspace's repository if that is elsewhere below the root, for example after `git init --separate-git-dir`. A pointer that does not lead to a Git directory hides nothing but itself. A bare repository that is not the one of the workspace is ordinary content.
3. **`ignore`** has the rules of a `.gitignore` file in the workspace root. `.gitignore` files themselves are not read: they are ordinary files.

With `includeGitMetadata: true`, only what is below the root counts. The `.git` file of a linked worktree or submodule is hashed as the file that it is, and not followed. Most Git operations then change the fingerprint, and so can `notaro refresh` and `notaro publish`, which create shared objects and refs, and the maintenance that Git starts in the background after a commit or fetch. Two clones are normally not equal.

Selection is not part of the contribution, only its result is. The same selected entries give the same fingerprint, however they were selected.

#### Patterns

The [rules of Git](https://git-scm.com/docs/gitignore#_pattern_format) apply:

- The last pattern that matches decides. `!` includes again, but not below a folder that is left out: use `logs/*` and `!logs/keep`, not `logs/` and `!logs/keep`.
- A pattern with a slash at the start or in the middle starts at the root. Any other matches the name in every folder.
- A slash at the end matches only folders. A link to a folder is not one.
- `*` and `?` match anything but a slash, `[a-z]`, `[!a]`, `[^a]` and classes such as `[[:digit:]]` one character of a set. `**/`, `/**/` and `/**` span folders.
- `\` makes the next character literal, as in `\#`, `\!`, `\*` and `\ ` at the end.

Two decisions of Git depend on the system there and not here: case always counts, and names are compared as their UTF-8 bytes. As in Git, `?` and a set match one byte, so `é` needs `*` or itself.

A pattern that Git would silently ignore, or that probably means something else than intended, is a configuration error:

| Rejected | Reason |
| --- | --- |
| Empty, `!`, `/`, an empty segment, `.` or `..` as a segment | Matches nothing |
| `#` at the start, a space at the end, a line break or null character | A comment or removed text in a file. Escape the `#` or space |
| `**` next to other characters, as in `a**` or `**.log` | Git's own reading depends on the rest of the pattern |
| `\` before a letter, a digit, a slash, a character outside ASCII, or nothing | `bin\Debug` would mean `binDebug` |
| `[` without `]` in the same segment, an empty range, an unknown class, characters outside ASCII in a set | Matches nothing, or single bytes |

#### Before 1.0.0-alpha.3

`settings.exclude` had root-relative patterns, and Git metadata counted. The name changed with the meaning, so that no pattern is reinterpreted: `exclude` is an error that names `ignore`. The encoding of entries and the schema `filesystem/1` did not change, and neither did the golden vectors. A record therefore stays valid exactly where the new selection has the same entries as the old one.

### Reads are not atomic

The Git and filesystem inputs observe the workspace as it is on disk, by path. For each entry they check that none of its parent folders is a link, and then open the file by its whole path. On Linux and macOS the open refuses a link as the final component (`O_NOFOLLOW`). On Windows the final component is checked beforehand, but the open does not refuse a link. Neither makes the traversal as a whole atomic: there is a time-of-check/time-of-use race. The filesystem walk that lists the files has it too.

If a parent folder (on Windows, also the file itself) is replaced by a link between the check and the open, the input hashes bytes from outside the workspace under a workspace path. The [recheck](native-integrations.md) is another read of the same kind. It notices a difference from the first observation, but not a replacement that misleads both reads alike. The result can then be evidence for content that the workspace never held, or a hit for it. [Trust](trust.md#changes-to-the-workspace-during-a-validation) says what this means for consumers. Closing the race is possible hardening for later, tracked in [#27](https://github.com/Kralizek/notaro/issues/27).

### Platform input

Built-in **kind: platform** (input only) contributes normalized OS and architecture, accounting for both host OS architecture and Notaro process architecture when emulated (e.g. `{"os":"linux","osArchitecture":"x64","processArchitecture":"x64"}`; `os` is `linux`, `windows` or `macos`, architectures are lowercase .NET names such as `x64` and `arm64`). This does not claim the child runs at the same architecture as Notaro; declare materially relevant child toolchain/runtime explicitly. No preset includes it: declare it where a success on one system does not count for another. This does not fingerprint every SDK, OS version or runtime/environment dependency.

### Environment input

Built-in **kind: environment** (input only) contributes the values of the variables that its configuration names. It adds no variable by itself, and knows nothing about the meaning of any.

```yaml
inputs:
  build:
    kind: environment
    settings:
      variables: [Configuration, DefineConstants]
      ignoreCase: true      # Default: false
```

The contribution is `{"schema":"environment/1","ignoreCase":true,"variables":{"configuration":"Debug","defineconstants":null}}`. Golden vectors are in `protocols/vectors`.

- **Values** are exact text. `null` means unset, which is different from empty. A value that is not valid Unicode fails the input, because different ones could look equal.
- **Names** have no order. An empty list, a name that is empty, repeated or reserved (`NOTARO_`, in any case), and one with `=`, a control character or surrounding space are configuration errors.
- **Exact names** (default) are looked up as the system does it, and contribute the configured spelling. On Linux and macOS `CONFIGURATION` is another variable than `Configuration`. On Windows it is the same one, so its value counts: to report it as unset would be false.
- **`ignoreCase: true`** treats all spellings as one variable on every system, and contributes the name in lowercase. Values stay exact. Names must be ASCII, so that the comparison does not depend on a language or a Unicode version, and must not differ only in case. Several present spellings with one value count as that value.
- **Conflicts:** several present spellings of one variable with different values fail the input. None is chosen.
- **Secrets:** no value is stored, reported or part of a message. Only the fingerprint contains it, as part of a digest. Who can read the evidence can confirm a guess, so a secret that is easy to guess does not belong here.
- **Whose environment:** that of the process that observes the inputs, which is `notaro`, or in a standalone native run the build. Both inherit it from the user's command. A variable that a wrapped script sets for its own commands is not seen. MTP tests that the MSBuild server of SDK 11 builds are not eligible with this input ([reason](native-integrations.md)).

Platform, ignored build artifacts, environment, toolchain and settings are not observed by default. Configure relevant values deliberately. That the source matches does not make a validation portable: different line endings or executable modes change the fingerprint, but a command that behaves differently on another system does not.

## Related specifications

- [Fingerprint format and equivalence](fingerprints.md)
- [Workspace and configuration](configuration.md)
- [Provider catalog and process contracts](external-providers.md)

Decision history: [8235284334](https://github.com/Kralizek/notaro/issues/2#issuecomment-8235284334), [8251076286](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
