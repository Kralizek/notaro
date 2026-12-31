# Native invocation coordinator protocol

Wrapped IPC, declaration, correlation, terminal outcomes and protobuf v1.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Hosting and invocation lifetime

Wrapped coordinator private invocation-scoped local IPC announced with compatible version, resolved root, config, working directory, runtime argv, force and attester; no persistent argv. Launch single coordinator before child, no second engine on known incompatible/failed endpoint (execute fresh if safe, explicit CLI surfaces operational error). Standalone fail-open diagnostics do not affect platform exit/warnaserror. Authoritative root only Declare once, complete topology may initially omit descriptors; Begin fills, contradictions/undeclared participant disqualify. Distinct part occurrence IDs, idempotent same request; contradictory duplicate protocol error. One execution ID per Begin; Complete mandatory for begun work incl reuse, abort/noTests; reuse only confirmed. Drain accepted work bounded after process exit; successful child with outstanding Begin or detected independent protocol failure error 2; explained incomplete parts on failed child preserve actual failure rather than new error. Do not synthesize outcomes for missing/disabled parts.

### Unary gRPC contract

Working unary v1 IPC (shared ValidationPart; version compatibility handshake/metadata and early input capture seam must be concretized and validated, not additional speculative public RPCs):
```protobuf
service InvocationCoordinator {
  rpc Declare(DeclareRequest) returns (DeclareResponse);
  rpc Begin(BeginRequest) returns (BeginResponse);
  rpc Complete(CompleteRequest) returns (CompleteResponse);
}
message DeclareRequest {
  optional bool complete = 1;
  repeated DeclaredPart parts = 2;
}
message DeclaredPart {
  string part_id = 1;
  ValidationPart part = 2; // existing shared portable descriptor; absent until known
}
message DeclareResponse {}
message BeginRequest {
  string part_id = 1;
  ValidationPart part = 2;
  optional bool partial = 3;
  optional bool reuse_allowed = 4;
}
message BeginResponse {
  string execution_id = 1;
  ExecutionDecision decision = 2;
  DecisionReason reason = 3;
}
enum ExecutionDecision {
  EXECUTION_DECISION_UNSPECIFIED = 0;
  EXECUTE = 1;
  REUSE = 2;
}
enum DecisionReason {
  DECISION_REASON_UNSPECIFIED = 0;
  VERIFIED = 1;
  NOT_VERIFIED = 2;
  FORCED = 3;
  ATTESTATION_DISABLED = 4;
  PARTIAL = 5;
  REUSE_NOT_SUPPORTED = 6;
}
message CompleteRequest {
  string execution_id = 1;
  ExecutionOutcome outcome = 2;
  optional bytes data_json = 3; // opaque UTF-8 JSON, optional stats
}
enum ExecutionOutcome {
  EXECUTION_OUTCOME_UNSPECIFIED = 0;
  SUCCEEDED = 1;
  FAILED = 2;
  REUSED = 3;
  ABORTED = 4;
  NO_TESTS = 5;
}
message CompleteResponse {
  EvidenceDisposition evidence = 1;
}
enum EvidenceDisposition {
  EVIDENCE_DISPOSITION_UNSPECIFIED = 0;
  NO_MUTATION = 1;
  ATTESTED = 2;
  INVALIDATED = 3;
  SUPERSEDED = 4;
  INPUTS_CHANGED = 5;
}

```
### Reporting and decision semantics

Begin requires explicit partial/reuse_allowed/attestation_enabled. Reason precedence disabled, partial, force, platform reuse unsupported, verification; reuse not supported still eligible fresh if provenance valid. No evidence reported as applied on unchanged/superseded; no blind mutation. Reused/aborted/no-tests no mutation. The implementation must provide explicit unchanged/not-eligible result mapping without pretending a new composition/attestation was created. Complete may report fresh outcome following reuse permission; integration owns platform decisions.

## Related specifications

- [Native .NET integrations](native-integrations.md)
- [Command line and execution policy](cli.md)
- [Portable validation records](records.md)
- [Machine-readable results and exit status](reports.md)

Decision history: [8249925846](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249925846), [8251076286](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
