# Native invocation coordinator protocol

Wrapped IPC, declaration, correlation, terminal outcomes and protobuf v1.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Hosting and invocation lifetime

Every instrumented invocation announces participation, even if it cannot verify or record evidence (e.g. detected no-build, unproven observations, unsupported options, or opt-out). Silence is not the mechanism for bypassing evidence. This prevents optional generic fallback. A known incompatible endpoint is an operational error, not silence.

Wrapped coordinator private invocation-scoped local IPC announced with compatible version, resolved root, config, working directory, runtime argv, force and attester; no persistent argv. Launch single coordinator before child, no second engine on known incompatible/failed endpoint (execute fresh if safe, explicit CLI surfaces operational error). Standalone fail-open diagnostics do not affect platform exit/warnaserror. Authoritative root only Declare once, complete topology may initially omit descriptors; Begin fills, contradictions/undeclared participant disqualify. Distinct part occurrence IDs, idempotent same request; contradictory duplicate protocol error. One execution ID per Begin; Complete mandatory for begun work incl reuse, abort/noTests; reuse only confirmed. Drain accepted work bounded after process exit; successful child with outstanding Begin or detected independent protocol failure error 2; explained incomplete parts on failed child preserve actual failure rather than new error. Do not synthesize outcomes for missing/disabled parts.

### Unary gRPC contract

The contract is [invocation.proto](../../protocols/proto/notaro/invocation/v1/invocation.proto).

- **Announcement:** the child environment contains `NOTARO_INVOCATION`, a JSON object with `version` (1), `endpoint`, `root`, `config`, `workingDirectory`, `arguments`, `force` and `attester`. The endpoint is `unix:` and the path of a Unix domain socket in a folder that only the current user can enter.
- **Compatibility:** every call carries the metadata `notaro-protocol: 1`. Any other value is rejected and makes the explicit invocation fail with exit code 2. An integration that does not support the announced version still makes one call, so that its presence is not mistaken for silence.
- **Early capture:** the coordinator observes shared inputs before it starts the child. If an input depends on the validation, only parts whose descriptor was declared before the build are captured. `Begin` of any other part is not eligible.
- **Plan:** `DeclareResponse` contains the expected decision per part, because one platform must know all of them before its first launch. It never replaces `Begin`.
- **Repeated declarations:** an identical request is a retry and gets the answer of the first one, for every declaration of the invocation. A new occurrence needs new part IDs. A second, different manifest means that there is no authoritative scope, so no composition is registered.
- **Nested wrapper:** `notaro run` below an active invocation declares an incomplete scope to its parent, starts nothing and exits 2.
- **Drain:** calls that are in progress when the child exits get 5 seconds.
### Reporting and decision semantics

Begin requires explicit partial/reuse_allowed/attestation_enabled/evidence_eligible. The coordinator must establish the required pre-build observation itself or through the trusted integration seam; an asserted true flag cannot substitute for a missing observation. Reason precedence: disabled, partial, not eligible, force, platform reuse unsupported, verification. Disabled/partial/not-eligible causes Execute without lookup, reusable evidence, or mutation (including on failure). In contrast, reuse_allowed=false only forbids reuse and still permits eligible fresh evidence when inputs/provenance are valid. A Begin that is not eligible prevents certifying the corresponding required part or registering a complete parent composition; explicitly opted-out parts remain structural.

Complete requires explicit success_attestation_allowed. Actual SUCCEEDED with that flag false (e.g. skipped tests without opt-in) remains a successful execution, returns EVIDENCE_NOT_ELIGIBLE, and does not create positive evidence; it does not invalidate a previously eligible leaf simply for skipping. Actual FAILED still invalidates if Begin was eligible and inputs remained consistent, even when success_attestation_allowed=false. NoTests/aborted/reused do not mutate; reuse requires the pinned permission and consistency. A required non-disabled part that is successful-but-ineligible, no-tests, aborted or incomplete prevents registering a new parent composition from that run. No evidence reported as applied on unchanged/superseded; no blind mutation. Complete may report fresh outcome following reuse permission; integration owns platform decisions. Explicit successful ineligibility is distinct from NO_TESTS or ABORTED. Map NOT_ELIGIBLE and EVIDENCE_NOT_ELIGIBLE to report notEligible (and unchanged when applicable) without claiming a new record.

## Related specifications

- [Native .NET integrations](native-integrations.md)
- [Command line and execution policy](cli.md)
- [Portable validation records](records.md)
- [Machine-readable results and exit status](reports.md)

Decision history: [8249925846](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249925846), [8251076286](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
