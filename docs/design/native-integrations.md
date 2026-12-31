# Native .NET integrations

Supported entry points, capture before build, platform-safe reuse, skipping and opt-out.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Identity and scope

Same root/config/input and identity rules wrapped and standalone. Platform identity distinguishes project root-relative path, TFM, configuration, platform/RID, toolchain and effective settings; include skip opt-in; unknown partial/filter/option semantics ineligible; project-natural working directory portable, same across entry modes.

### Pre-build capture

All relevant observations before first relevant compilation; root hook for solution, entry-project before BuildProject AND VSTest. Wrapped coordinator may share pre-launch snapshot only for identical provider/context/observation semantics; early declarations/capture for target-dependent providers or forgo evidence. Recheck before reuse/execution and after actual validation; changed inputs no mutations for that part; parent registration prohibited when relevant parent inputs change. Unsupported no-build reliably detected → announce participation, Begin with evidence_eligible=false and bypass evidence lookup/mutations even under optional policy; no comprehensive detection claim. Standalone solution without root hook no evidence; standalone project with proven entry capture uses local runtime, no standalone composition/coordinator. Tests still execute normally. Transient restored edits and stale incremental outputs remain limits. No build provenance/forced rebuild/automatic dependency analysis.

### Platform-specific behavior

SDK 10/11 VSTest and MTP SDK-style solution, solution-filter or explicit project conditioned on supported hooks. VSTest visible reuse console summary without MSBuild warning/error events, otherwise execute fresh. MTP SDK 11 requires complete unambiguous module plan, safe SDK-only aggregate zero-test exit 8 handling only for actual safe reuse, not general normalization; SDK10 differs. If plan/correlation/user exit policy unsafe run fresh. No fake tests, no test count invention.

### Execution eligibility and opt-out

Fresh actual zero tests and skipped tests default ineligible (deliberate per-project skip opt-in affects identity/inputs); a fresh success with skips reports SUCCEEDED with success_attestation_allowed=false, not NO_TESTS/ABORTED. A definitive failed actual test invalidates even with skips, only when Begin was eligible and inputs remained consistent. No generic fallback on any of these instrumented paths. Persist actual passed/failed/skipped counts in integration data; reuse original counts. Build/restore failure not definitive failing leaf; aborted/unstarted/noTests don't mutate. Partial and disabled don't reuse or mutate. Project-native opt-out (working MSBuild property NotaroAttestationEnabled=false) is separate from force and workspace configuration. IDE/watch/direct executable/module glob/unhooked traversal unsupported absent evidence.

## Related specifications

- [Command line and execution policy](cli.md)
- [Native invocation coordinator protocol](invocation-protocol.md)
- [Portable validation records](records.md)
- [Fingerprint format and equivalence](fingerprints.md)

Decision history: [8249075769](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249075769), [8249880455](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249880455), [8251700168](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
