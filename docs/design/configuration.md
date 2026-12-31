# Workspace and configuration

Resolution, root, settings, aliases and composition policy.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Resolution and root

Explicit --config wins; otherwise upward from working directory until root:true notaro.yaml or filesystem root, remembering Git root for defaults. Encounter invalid/nested file → error; no merging, downward discovery, multi-root/repo, cross-root composition. Explicit --root independently identifies checkout/root when config is external. All physical path handling uses resolved root for portable descriptors; declared config origin retained for provider process modes. Validate version:1, root:true, nonempty named inputs, one store, mandatory kind; explicit config entirely replaces presets. No profiles, selectors or implicit environment inputs; NOTARO_ reserved.

### Configuration example

Example (illustrative setting names where schemas remain to be generated):

```yaml
version: 1
root: true
inputs:
  source:
    kind: git
  sdk:
    kind: executable
    settings:
      command: ["dotnet", "--version"]
  database:
    kind: plugin
    settings:
      command: ["deno", "run", "database.ts"]
store:
  kind: git
  settings:
    remote: origin
    branch: notaro/store
```

### Integration and composition policy

Workspace integration default optional; explicit CLI > matching alias > workspace > optional. Full composition reuse separate explicit workspace/alias opt-in (default off), not automatically implied by YAML or required integration; configure all relevant inputs including SDK/toolchain, platform, effective environment/build settings and topology. Cannot prove completeness of arbitrary environment. Generic commands can cache in zero config under cooperative assumptions.

## Related specifications

- [Built-in input providers](input-providers.md)
- [Provider catalog and process contracts](external-providers.md)
- [Command line and execution policy](cli.md)
- [Trust and certifying CI](trust.md)

Decision history: [8235282793](https://github.com/Kralizek/notaro/issues/2#issuecomment-8235282793), [8249568560](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249568560), [8251076286](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
