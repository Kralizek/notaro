# Managed service gRPC protocol

Lifecycle, isolation, unary RPC contracts and protobuf v1.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Lifecycle and isolation

Service started lazily once per configured instance/invocation; concurrent startup shared. Notaro allocates unique private local IPC (prefer Unix-domain socket with validated actual platform/user permissions), passes transport-qualified descriptor via NOTARO_SERVICE_ENDPOINT; bounded startup/readiness and Describe role check. Stdin EOF lifetime signal, bounded shutdown/termination and endpoint cleanup even on cancellation/parent exit. Concurrent unary calls via persistent connection; diagnostics stdout/stderr. No TCP public endpoint, independent remote service or daemon in MVP. Adapter may mediate remote backend. gRPC version in package; opaque JSON bytes not protobuf numeric coercion. Unspecified/missing mandatory values invalid, explicit false required where optional boolean used. Optional sync UNIMPLEMENTED/NOT_SUPPORTED successful no-op; mandatory non-OK error. No blind retries after ambiguous mutation.

### Protobuf v1

The contract is [provider.proto](../../protocols/proto/notaro/provider/v1/provider.proto).

- `NOTARO_SERVICE_ENDPOINT` is `unix:` followed by the absolute path of a Unix domain socket that the service must create and listen on with HTTP/2 without TLS. Its folder is only accessible to the current user.
- That includes Windows, where not every runtime can listen on such a socket. .NET and Go can; Node.js and Deno cannot. A provider for them can use the [plugin protocol](plugin-protocol.md) there.
- A service must tolerate a slow client. Kestrel, for example, resets a request whose body pauses for 5 seconds unless its minimum data rates are disabled.
- The service answers `Describe` within 30 seconds of its start. It exits when its standard input ends and is terminated 5 seconds later.
- A revision is a nonempty string, and so are `identity` and `version` of the provenance.

## Related specifications

- [Provider catalog and process contracts](external-providers.md)
- [JSON/stdio plugin protocol](plugin-protocol.md)
- [Store state and reconciliation](store-state.md)

Decision history: [8235283927](https://github.com/Kralizek/notaro/issues/2#issuecomment-8235283927), [8236110866](https://github.com/Kralizek/notaro/issues/2#issuecomment-8236110866). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
