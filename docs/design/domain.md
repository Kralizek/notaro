# Domain model and engine contracts

Validation identity, context, engine and store interfaces, results and execution semantics.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

Opaque nonempty, case-sensitive validation identity; optional filesystem target; separate validation context (working directory). Paths in persisted descriptors use root-relative normalized slash separators, root '.', no absolute/escaping paths. Runtime directory is resolved against consumer workspace. Do not normalize opaque argument strings, names or provider values. Inputs must all contribute; failure is operational error, not partial key.

Working domain surface (C# 15 union case names, simplified supporting types):

```csharp
public interface IInputProvider
{
    Task<FingerprintContribution> GetContributionAsync(Validation validation,
        ValidationContext context, CancellationToken cancellationToken);
}
public interface IValidationStore
{
    Task<IReadOnlyDictionary<ValidationFingerprint, ValidationLookup>> FindAsync(
        IReadOnlyCollection<ValidationFingerprint> fingerprints, CancellationToken cancellationToken);
    Task<StoreMutationResult> PutAsync(ValidationRecord record, StoreRevision observedRevision,
        CancellationToken cancellationToken);
    Task<StoreMutationResult> RemoveAsync(ValidationFingerprint fingerprint,
        StoreRevision observedRevision, CancellationToken cancellationToken);
}
public interface IValidationStoreSynchronization
{
    Task<SynchronizationResult> RefreshAsync(CancellationToken cancellationToken);
    Task<SynchronizationResult> PublishAsync(CancellationToken cancellationToken);
}
public interface INotaro
{
    Task<VerificationResult> VerifyAsync(Validation validation, ValidationContext context,
        CancellationToken cancellationToken);
    Task<ReportingResult> ReportAsync(VerificationResult verification, ExecutionResult execution,
        CancellationToken cancellationToken);
    Task<CompositionRegistrationResult> RegisterCompositionAsync(VerificationResult verification,
        ImmutableArray<ValidationPart> parts, CancellationToken cancellationToken);
}
```

Use records for value objects/provenance/validation/lookup; immutable required init properties for attestations. ValidationRecord union Attestation|CompositeValidation; VerificationResult retains validation, context, lookup (record or miss plus revision), outcome (AttestationFound|AttestationMissing|CompositeVerification with EvaluatedPart|DisabledPart). ExecutionResult Succeeded(data, successAttestationAllowed)|Failed (the success policy is explicit and independent of opaque data); ReportingResult Attested|Invalidated|InputsChanged|Superseded|NotEligible|Unchanged; CompositionRegistrationResult Registered|InputsChanged|Superseded|Unchanged. StoreMutationResult Applied|Superseded|Unchanged. Single-key FindAsync extension overload, not separate interface method. Return each distinct requested key, including misses; no cross-key atomic snapshot. Operational errors exceptions, never normal misses. Engine verifies and records, integration/executor performs work. Definitive fresh outcome only after consistency recheck; changed inputs mutate neither key based on execution results. No result-based evidence mutation for reuse, cancellation, process launch failure, disabled/partial/unproven work or successful-but-ineligible outcome. An unproven Begin never calls the engine for lookup/report. The separate native participation cleanup of an obsolete direct parent record is a structural safety operation, not a result-based mutation; see [CLI](cli.md). Forced run still observes revision. No failed attestation; definitive failure with consistent inputs invalidates.

## Related specifications

- [Portable validation records](records.md)
- [Fingerprint format and equivalence](fingerprints.md)
- [Store state and reconciliation](store-state.md)
- [Command line and execution policy](cli.md)

Decision history: [8235281954](https://github.com/Kralizek/notaro/issues/2#issuecomment-8235281954), [8239250296](https://github.com/Kralizek/notaro/issues/2#issuecomment-8239250296), [8239367264](https://github.com/Kralizek/notaro/issues/2#issuecomment-8239367264). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
