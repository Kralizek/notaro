# Provider catalog and process contracts

Provider kinds, process settings, concurrent calls, diagnostics and failure rules.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Provider kinds

Kinds Git/filesystem in both roles; platform and executable input only, plugin and service either role. Independent input/store declaration types with opaque settings; no dynamic third-party .NET loading.

### Adapter process options

settings.command argument vector, no implicit shell, inherited environment; settings.workingDirectory config (default), root, current (only executable and single-call input plugins); service and any store reject current. Runtime context is passed separately. For checkout-dependent executable inputs such as `dotnet --version` explicitly choose root or supported current mode rather than config, especially for trusted configuration outside the checkout. Providers control credentials, errors not misses; no raw secrets logged. Concurrent calls allowed; implementation upholds same mutation algebra. No user timeout config; cancellation and bounded lifecycle mandatory. Several requests may share one observation, so a caller that stops waiting does not end it; the end of the invocation ends every program that is still running for an input.

## Related specifications

- [Domain model and engine contracts](domain.md)
- [Workspace and configuration](configuration.md)
- [JSON/stdio plugin protocol](plugin-protocol.md)
- [Managed service gRPC protocol](service-protocol.md)

Decision history: [8235283199](https://github.com/Kralizek/notaro/issues/2#issuecomment-8235283199), [8236110866](https://github.com/Kralizek/notaro/issues/2#issuecomment-8236110866). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
