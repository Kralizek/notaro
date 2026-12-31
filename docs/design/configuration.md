# Workspace and configuration

Resolution, root, settings, aliases and composition policy.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Resolution and root

Explicit --config wins; otherwise upward from working directory until root:true notaro.yaml or filesystem root, remembering Git root for defaults. Encounter invalid/nested file → error; no merging, downward discovery, multi-root/repo, cross-root composition. Explicit --root independently identifies checkout/root when config is external. Without --root, an explicit root:true configuration establishes its declaring directory as root; validation working directory must reside inside the resolved root in either case, otherwise fail with exit 2 before executing any child. An external config outside the checkout therefore requires --root and never silently fingerprints the trusted configuration directory. Omitted alias directory means resolved workspace root. All physical path handling uses resolved root for portable descriptors; declared config origin retained for provider process modes. Validate version:1, root:true, nonempty named inputs, one store, mandatory kind; explicit config entirely replaces presets. No profiles, selectors or implicit environment inputs; NOTARO_ reserved.

### Configuration example

Example (illustrative setting names where schemas remain to be generated):

```yaml
version: 1
root: true
inputs:
  source:
    kind: git
  platform:
    kind: platform
  sdk:
    kind: executable
    settings:
      command: ["dotnet", "--version"]
      workingDirectory: root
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

Explicit declarations replace presets, including platform metadata. Include the built-in platform input to preserve OS/architecture discrimination; omit it only when deliberately accepting cross-platform equivalence and other inputs cover the relevant differences. Configuration-relative provider execution remains the default; inputs observing checkout-dependent state (such as SDK selection via global.json) must use `workingDirectory: root` or an appropriate current validation directory. Trusted provider scripts may still live outside the checkout; resolve their paths deliberately.

### Integration and composition policy

Workspace integration default optional; explicit CLI > matching alias > workspace > optional. Full composition reuse separate explicit workspace/alias opt-in (default off), not automatically implied by YAML or required integration; configure all relevant inputs including SDK/toolchain, platform, effective environment/build settings and topology. Cannot prove completeness of arbitrary environment. Generic commands can cache in zero config under cooperative assumptions.

## Related specifications

- [Built-in input providers](input-providers.md)
- [Provider catalog and process contracts](external-providers.md)
- [Command line and execution policy](cli.md)
- [Trust and certifying CI](trust.md)

Decision history: [8235282793](https://github.com/Kralizek/notaro/issues/2#issuecomment-8235282793), [8249568560](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249568560), [8251076286](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
