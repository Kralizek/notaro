# Managed service gRPC protocol

Lifecycle, isolation, unary RPC contracts and protobuf v1.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Lifecycle and isolation

Service started lazily once per configured instance/invocation; concurrent startup shared. Notaro allocates unique private local IPC (prefer Unix-domain socket with validated actual platform/user permissions), passes transport-qualified descriptor via NOTARO_SERVICE_ENDPOINT; bounded startup/readiness and Describe role check. Stdin EOF lifetime signal, bounded shutdown/termination and endpoint cleanup even on cancellation/parent exit. Concurrent unary calls via persistent connection; diagnostics stdout/stderr. No TCP public endpoint, independent remote service or daemon in MVP. Adapter may mediate remote backend. gRPC version in package; opaque JSON bytes not protobuf numeric coercion. Unspecified/missing mandatory values invalid, explicit false required where optional boolean used. Optional sync UNIMPLEMENTED/NOT_SUPPORTED successful no-op; mandatory non-OK error. No blind retries after ambiguous mutation.

### Protobuf v1

Working merged protobuf:
```protobuf
syntax = "proto3";

package notaro.provider.v1;

import "google/protobuf/timestamp.proto";

service ProviderDiscovery {
  rpc Describe (DescribeRequest) returns (DescribeResponse);
}

service InputProvider {
  rpc GetContribution (ContributionRequest) returns (ContributionResponse);
}

service ValidationStore {
  rpc Find (FindRequest) returns (FindResponse);
  rpc Put (PutRequest) returns (MutationResponse);
  rpc Remove (RemoveRequest) returns (MutationResponse);
}

service StoreSynchronization {
  rpc Refresh (RefreshRequest) returns (SynchronizationResponse);
  rpc Publish (PublishRequest) returns (SynchronizationResponse);
}

message DescribeRequest {}

enum ProviderRole {
  PROVIDER_ROLE_UNSPECIFIED = 0;
  PROVIDER_ROLE_INPUT = 1;
  PROVIDER_ROLE_STORE = 2;
}

message DescribeResponse {
  ProviderRole role = 1;
  repeated string capabilities = 2;
}

message Validation {
  string identity = 1;
  optional string target = 2;
}

message ValidationContext {
  string working_directory = 1;
}

message ContributionRequest {
  Validation validation = 1;
  ValidationContext context = 2;
}

message ContributionResponse {
  bytes value = 1;
  ProviderProvenance provenance = 2;
}

message ProviderProvenance {
  string identity = 1;
  string version = 2;
}

message Attestation {
  string validation = 1;
  string fingerprint = 2;
  string attester = 3;
  google.protobuf.Timestamp executed_at = 4;
  map<string, ProviderProvenance> providers = 5;
  optional bytes data = 6;
}

message FindRequest {
  repeated string fingerprints = 1;
}
message FindResponse {
  map<string, ValidationLookup> lookups = 1;
}
message ValidationLookup {
  string revision = 1;
  ValidationRecord record = 2;
}
message ValidationRecord {
  oneof record {
    Attestation attestation = 1;
    CompositeValidation composite = 2;
  }
}
message CompositeValidation {
  string validation = 1;
  string fingerprint = 2;
  repeated ValidationPart parts = 3;
}
message ValidationPart {
  string validation = 1;
  optional string target = 2;
  string working_directory = 3;
  optional bool attestation_enabled = 4;
}
message PutRequest {
  ValidationRecord record = 1;
  string observed_revision = 2;
}
message RemoveRequest {
  string fingerprint = 1;
  string observed_revision = 2;
}


enum MutationResult {
  MUTATION_RESULT_UNSPECIFIED = 0;
  MUTATION_RESULT_APPLIED = 1;
  MUTATION_RESULT_SUPERSEDED = 2;
  MUTATION_RESULT_UNCHANGED = 3;
}

message MutationResponse {
  MutationResult result = 1;
}

message RefreshRequest {}

message PublishRequest {}

enum SynchronizationResult {
  SYNCHRONIZATION_RESULT_UNSPECIFIED = 0;
  SYNCHRONIZATION_RESULT_COMPLETED = 1;
  SYNCHRONIZATION_RESULT_NOT_SUPPORTED = 2;
}

message SynchronizationResponse {
  SynchronizationResult result = 1;
}

```

## Related specifications

- [Provider catalog and process contracts](external-providers.md)
- [JSON/stdio plugin protocol](plugin-protocol.md)
- [Store state and reconciliation](store-state.md)

Decision history: [8235283927](https://github.com/Kralizek/notaro/issues/2#issuecomment-8235283927), [8236110866](https://github.com/Kralizek/notaro/issues/2#issuecomment-8236110866). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
