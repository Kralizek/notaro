# Built-in input providers

Repository/filesystem snapshot inputs, platform defaults and executable output.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

Defaults: Git repository scope actual tracked and non-ignored untracked content (not index or commit), plus OS and architecture; outside Git workspace filesystem contents plus same platform metadata. Honor repository .gitignore for untracked rather than global excludes/.git/info/exclude. Tracked ignored files still included. Canonical sorted root-relative paths, entry type/normalized executable mode when relevant, digest of actual bytes; no timestamp/staging status in identity. Tracked→untracked→staged→committed equivalent content yields same contribution. Include pathname/type/mode changes; reject uncertain/special entries (e.g. unsupported submodule, symlink, LFS/sparse materialization) rather than silently omit; no following external symlink. Filesystem walk deterministic with explicit exclusions, metadata/store outside fingerprinted content; reject unreadable/unsupported paths, case/normalization collisions instead of collapsing them. Exact input entry schema and path/platform golden vectors must be fixed and tested before implementation acceptance. Ignored build artifacts, arbitrary env/toolchain/settings are not comprehensively observed by default. Configure additional relevant values deliberately.

## Related specifications

- [Fingerprint format and equivalence](fingerprints.md)
- [Workspace and configuration](configuration.md)
- [Provider catalog and process contracts](external-providers.md)

Decision history: [8235284334](https://github.com/Kralizek/notaro/issues/2#issuecomment-8235284334), [8251076286](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
