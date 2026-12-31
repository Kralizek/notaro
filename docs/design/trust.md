# Trust and certifying CI

Cooperative scope, trusted config and publication boundaries.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Trust boundary

Cooperative store trust only.

### Certifying CI

Trusted CI recipe: checkout source subject; use trusted base-branch config/providers and explicit --config/--root (e.g. --config /trusted/notaro.yaml --root /checkout while executing within /checkout). Alias directories default to workspace root. Use root-mode for checkout-dependent provider subprocesses such as the SDK selected by global.json and include the platform input when the evidence should be platform-specific; config-mode remains appropriate for trusted config-local tools; restrict untrusted code to read-only store, do not expose publish credentials to untrusted jobs; verify with appropriate opt-in/required policy or force on trusted tasks. A trusted job executing untrusted code remains unsafe for publishing merely because config is trusted.

### Publication

Explicit publish on failure when trusted/not cancelled to propagate invalidations, no run --publish; never grant untrusted write access to achieve it. Full CI after merge mitigates but does not prevent bad PR acceptance. Signed commits not proof.

## Related specifications

- [Workspace and configuration](configuration.md)
- [Git synchronization](git-synchronization.md)
- [Command line and execution policy](cli.md)

Decision history: [8235284334](https://github.com/Kralizek/notaro/issues/2#issuecomment-8235284334), [8251076286](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
