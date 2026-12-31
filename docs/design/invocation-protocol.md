# Native invocation coordinator protocol

Wrapped IPC, declaration, correlation, terminal outcomes and protobuf v1.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Hosting and invocation lifetime

Every instrumented invocation announces participation, even if it cannot verify or record evidence (e.g. detected no-build, unproven observations, unsupported options, or opt-out). Silence is not the mechanism for bypassing evidence. This prevents optional generic fallback. A known incompatible endpoint is an operational error, not silence.

Wrapped coordinator private invocation-scoped local IPC announced with compatible version, resolved root, config, working directory, runtime argv, force and attester; no persistent argv. Launch single coordinator before child, no second engine on known incompatible/failed endpoint (execute fresh if safe, explicit CLI surfaces operational error). Standalone fail-open diagnostics do not affect platform exit/warnaserror. Authoritative root only Declare once, complete topology may initially omit descriptors; Begin fills, contradictions/undeclared participant disqualify. Distinct part occurrence IDs, idempotent same request; contradictory duplicate protocol error. One execution ID per Begin; Complete mandatory for begun work incl reuse, abort/noTests; reuse only confirmed. Drain accepted work bounded after process exit; successful child with outstanding Begin or detected independent protocol failure error 2; explained incomplete parts on failed child preserve actual failure rather than new error. Do not synthesize outcomes for missing/disabled parts.

### Unary gRPC contract

Working unary v1 IPC (shared ValidationPart; version compatibility handshake/metadata and early input capture seam must be concretized and validated, not additional speculative public RPCs). Provider contract import filename illustrative until version-controlled schemas are generated:
```protobuf
syntax = "proto3";
package notaro.invocation.v1;
import "notaro/provider/v1/provider.proto";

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
  .notaro.provider.v1.ValidationPart part = 2; // existing shared portable descriptor; absent until known
}
message DeclareResponse {}
message BeginRequest {
  string part_id = 1;
  .notaro.provider.v1.ValidationPart part = 2;
  optional bool partial = 3;
  optional bool reuse_allowed = 4;
  optional bool evidence_eligible = 5; // inputs/provenance and scope proven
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
  NOT_ELIGIBLE = 7;
}
message CompleteRequest {
  string execution_id = 1;
  ExecutionOutcome outcome = 2;
  optional bytes data_json = 3; // opaque UTF-8 JSON, optional stats
  optional bool success_attestation_allowed = 4;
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
  EVIDENCE_NOT_ELIGIBLE = 6;
  UNCHANGED = 7;
}

```
### Reporting and decision semantics

Begin requires explicit partial/reuse_allowed/attestation_enabled/evidence_eligible. The coordinator must establish the required pre-build observation itself or through the trusted integration seam; an asserted true flag cannot substitute for a missing observation. Reason precedence: disabled, partial, not eligible, force, platform reuse unsupported, verification. Disabled/partial/not-eligible causes Execute without lookup, reusable evidence, or mutation (including on failure). In contrast, reuse_allowed=false only forbids reuse and still permits eligible fresh evidence when inputs/provenance are valid. A Begin that is not eligible prevents certifying the corresponding required part or registering a complete parent composition; explicitly opted-out parts remain structural.

Complete requires explicit success_attestation_allowed. Actual SUCCEEDED with that flag false (e.g. skipped tests without opt-in) remains a successful execution, returns EVIDENCE_NOT_ELIGIBLE, and does not create positive evidence; it does not invalidate a previously eligible leaf simply for skipping. Actual FAILED still invalidates if Begin was eligible and inputs remained consistent, even when success_attestation_allowed=false. NoTests/aborted/reused do not mutate; reuse requires the pinned permission and consistency. A required non-disabled part that is successful-but-ineligible, no-tests, aborted or incomplete prevents registering a new parent composition from that run. No evidence reported as applied on unchanged/superseded; no blind mutation. Complete may report fresh outcome following reuse permission; integration owns platform decisions. Explicit successful ineligibility is distinct from NO_TESTS or ABORTED. Map NOT_ELIGIBLE and EVIDENCE_NOT_ELIGIBLE to report notEligible (and unchanged when applicable) without claiming a new record.

## Related specifications

- [Native .NET integrations](native-integrations.md)
- [Command line and execution policy](cli.md)
- [Portable validation records](records.md)
- [Machine-readable results and exit status](reports.md)

Decision history: [8249925846](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249925846), [8251076286](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
