using System.Collections.Immutable;
using System.Text.Json;

namespace Notaro;

public interface IInputProvider
{
    Task<FingerprintContribution> GetContributionAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken);
}

public interface IValidationStore
{
    /// <summary>Returns one lookup per distinct fingerprint, including misses.</summary>
    Task<IReadOnlyDictionary<ValidationFingerprint, ValidationLookup>> FindAsync(IReadOnlyCollection<ValidationFingerprint> fingerprints, CancellationToken cancellationToken);

    Task<StoreMutationResult> PutAsync(ValidationRecord record, StoreRevision observedRevision, CancellationToken cancellationToken);

    Task<StoreMutationResult> RemoveAsync(ValidationFingerprint fingerprint, StoreRevision observedRevision, CancellationToken cancellationToken);
}

/// <summary>Optional capability of a store that shares its state.</summary>
public interface IValidationStoreSynchronization
{
    Task<SynchronizationResult> RefreshAsync(CancellationToken cancellationToken);

    Task<SynchronizationResult> PublishAsync(CancellationToken cancellationToken);
}

public enum SynchronizationResult
{
    Completed,
    NotSupported,
}

public interface INotaro
{
    Task<VerificationResult> VerifyAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken);

    Task<ReportingResult> ReportAsync(VerificationResult verification, ExecutionResult execution, CancellationToken cancellationToken);

    Task<CompositionRegistrationResult> RegisterCompositionAsync(VerificationResult verification, ImmutableArray<ValidationPart> parts, CancellationToken cancellationToken);
}

/// <param name="Record">Null on a miss.</param>
public sealed record ValidationLookup(ValidationRecord? Record, StoreRevision Revision);

public enum StoreMutationResult
{
    Applied,
    Superseded,
    Unchanged,
}

public static class ValidationStoreExtensions
{
    extension(IValidationStore store)
    {
        public async Task<ValidationLookup> FindAsync(ValidationFingerprint fingerprint, CancellationToken cancellationToken)
            => (await store.FindAsync([fingerprint], cancellationToken).ConfigureAwait(false))[fingerprint];
    }
}

public sealed record AttestationFound(Attestation Attestation);

public sealed record AttestationMissing;

/// <summary>Result of independently verifying every part of a complete structure.</summary>
public sealed record CompositeVerification(CompositeValidation Composition, ImmutableArray<PartVerification> Parts);

public union VerificationOutcome(AttestationFound, AttestationMissing, CompositeVerification);

public sealed record EvaluatedPart(ValidationPart Part, VerificationResult Result);

public sealed record DisabledPart(ValidationPart Part);

public union PartVerification(EvaluatedPart, DisabledPart);

public sealed record VerificationResult(
    Validation Validation, ValidationContext Context, ValidationFingerprint Fingerprint, ValidationLookup Lookup, VerificationOutcome Outcome)
{
    internal ImmutableSortedDictionary<string, ProviderProvenance> Providers { get; init; } = ImmutableSortedDictionary<string, ProviderProvenance>.Empty;

    /// <summary>True only when every constituent has its own evidence.</summary>
    public bool IsVerified => Outcome switch
    {
        AttestationFound => true,
        AttestationMissing => false,
        CompositeVerification c => c.Parts.All(static p => p switch
        {
            EvaluatedPart e => e.Result.IsVerified,
            DisabledPart => false,
        }),
    };
}

/// <param name="SuccessAttestationAllowed">False for a real success that policy does not accept as evidence.</param>
public sealed record Succeeded(JsonElement? Data, bool SuccessAttestationAllowed = true);

/// <summary>A definitive validation failure, not an operational error.</summary>
public sealed record Failed;

public union ExecutionResult(Succeeded, Failed);

public enum ReportingResult
{
    Attested,
    Invalidated,
    InputsChanged,
    Superseded,
    NotEligible,
    Unchanged,
}

public enum CompositionRegistrationResult
{
    Registered,
    InputsChanged,
    Superseded,
    Unchanged,
}