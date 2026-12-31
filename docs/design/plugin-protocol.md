# JSON/stdio plugin protocol

One-operation transport, input/store messages, discovery and optional sync.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Transport and input contribution

The message shapes are [plugin.schema.json](../../protocols/json/plugin.schema.json). Plugin reads one UTF-8 JSON request stdin, writes one strict JSON response stdout, stderr diagnostic; nonzero error, unknown required enum/op/version/missing required fields error, ignore additive optional response properties. Example contribution:
```json
{"version":1,"operation":"getContribution","validation":{"identity":"vstest:example","target":"tests/Api.Tests.csproj"},"context":{"workingDirectory":"/workspace/repo"}}
{"version":1,"value":{"schema":"abc","data":"def"},"provenance":{"identity":"database","version":"1.0.0"}}
```
Target optional (root-relative string, as in protobuf and portable records), explicit null contribution valid. `identity` and `version` of the provenance are nonempty strings, in both protocols: protobuf cannot tell an empty string from a missing one.

### Store operations

Store (schematic):
```json
{"version":1,"operation":"find","fingerprints":["<a>","<b>"]}
{"version":1,"lookups":{"<a>":{"revision":"opaque-a","record":null},"<b>":{"revision":"opaque-b","record":{}}}}
{"version":1,"operation":"put","observedRevision":"opaque-b","record":{}}
{"version":1,"operation":"remove","fingerprint":"<a>","observedRevision":"opaque-a"}
{"version":1,"result":"unchanged"}
```
Empty record objects above are placeholders for full portable union, not valid actual payloads. Mutation responses applied|superseded|unchanged. Describe request version/operation describe; response version, role input|store, capabilities list (open; synchronization means both operations). Optional refresh/publish result completed|notSupported; latter no-op. No mandatory describe before optional invocation. Mandatory notSupported is error. Roles separate, no generic remote/auth protocol.

## Related specifications

- [Provider catalog and process contracts](external-providers.md)
- [Managed service gRPC protocol](service-protocol.md)
- [Store state and reconciliation](store-state.md)

Decision history: [8235283549](https://github.com/Kralizek/notaro/issues/2#issuecomment-8235283549), [8236110866](https://github.com/Kralizek/notaro/issues/2#issuecomment-8236110866). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
