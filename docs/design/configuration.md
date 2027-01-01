# Workspace and configuration

Resolution, root, settings, aliases and reuse of whole commands.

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
  build:
    kind: environment
    settings:
      variables: [Configuration]
      ignoreCase: true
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

Explicit declarations replace presets. The presets contain the source alone: the Git repository, or outside one the files of the workspace. Neither they nor an explicit configuration ever add the platform, a variable or a tool version by themselves. Evidence therefore also counts on another operating system or architecture if everything else is equal. Add `kind: platform` where the validation depends on them. Configuration-relative provider execution remains the default; inputs observing checkout-dependent state (such as SDK selection via global.json) must use `workingDirectory: root` or an appropriate current validation directory. Trusted provider scripts may still live outside the checkout; resolve their paths deliberately.

**Responsibility:** the configured inputs are the consumer's explicit contract of equivalence. The engine is not responsible for discovering all dependencies or MSBuild properties, and the generic CLI must not infer or inject workload-specific settings. Consumers must include every materially relevant parameter or avoid reuse. Future opt-in workload presets may help consumers construct inspectable, overridable declarations; they must not introduce hidden inputs or workload logic into the core. No additional preset mechanism is specified for 0.1.0. See the [foundation](../foundation.md#responsibility-boundary) and the owner decisions [#29](https://github.com/Kralizek/notaro/issues/29) and [#43](https://github.com/Kralizek/notaro/issues/43).

### Integration policy and reuse of whole commands

The integration policy defaults to optional; explicit CLI > matching alias > workspace > optional.

A complete composition needs no opt-in. `run` may skip the command, and `verify` succeeds, if its fingerprint has a composition and every part of it is verified, under any integration policy. The inputs are the whole contract of equivalence, for a composition as for a generic command.

**Accepted trade-off:** when a command is skipped, nothing evaluates the projects. What only the integrations would notice then counts only if it is an input:

| Changed since the success | A launched command | A skipped command |
| --- | --- | --- |
| Arguments of the command, for example `-c Release` | Noticed | Noticed, another identity |
| A variable that changes the build, for example `Configuration` | Noticed for the configuration, platform and runtime identifier | Only if [declared](input-providers.md#environment-input) |
| The .NET SDK | Noticed | Only if declared, or selected by a `global.json` that allows no other version |
| Operating system or architecture | Only if declared | Only if declared |

The remedy is always to declare the input. There is no policy for compositions alone, and the engine has no knowledge of .NET variables.

**Migration:** the setting `compositionReuse` of the release candidates was removed, for workspaces and aliases. It is rejected like any unknown property: remove it, also when it was `false`. Evidence that was recorded with the former preset, which included the platform, has another fingerprint. It is never reinterpreted, so the next run is a miss and records new evidence.

## Related specifications

- [Built-in input providers](input-providers.md)
- [Provider catalog and process contracts](external-providers.md)
- [Command line and execution policy](cli.md)
- [Trust and certifying CI](trust.md)

The presets and the reuse of compositions follow [#42](https://github.com/Kralizek/notaro/issues/42), which supersedes decisions D2 and D3 of #2.

Decision history: [8235282793](https://github.com/Kralizek/notaro/issues/2#issuecomment-8235282793), [8249568560](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249568560), [8251076286](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
