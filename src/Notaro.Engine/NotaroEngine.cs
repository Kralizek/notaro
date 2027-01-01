using System.Collections.Immutable;

using Notaro.Inputs;

namespace Notaro;

/// <summary>Verifies and records evidence. It never executes a validator.</summary>
/// <param name="attester">Asked only for new evidence, because finding the name can take a process.</param>
internal sealed class NotaroEngine(InputSet inputs, IValidationStore store, Func<CancellationToken, Task<string>> attester, TimeProvider? time = null) : INotaro
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public NotaroEngine(InputSet inputs, IValidationStore store, string attester)
        : this(inputs, store, _ => Task.FromResult(attester))
    {
    }

    public Task<VerificationResult> VerifyAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
        => VerifyAsync(validation, context, inputs.ObserveSharedAsync(cancellationToken), cancellationToken);

    /// <param name="snapshot">An observation that was started for this verification. The caller also needs it for something else.</param>
    public async Task<VerificationResult> VerifyAsync(Validation validation, ValidationContext context, Task<InputSet.SharedInputs> snapshot, CancellationToken cancellationToken)
        => await ConfirmAsync((await VerifyAsync([(validation, context)], [], snapshot, recursive: true, cancellationToken).ConfigureAwait(false))[0], cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Observes the inputs and the store revision without evaluating a composition. A forced execution needs no more, and
    /// must be able to replace a composition that cannot be evaluated.
    /// </summary>
    public Task<VerificationResult> ObserveAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
        => ObserveAsync(validation, context, inputs.ObserveSharedAsync(cancellationToken), cancellationToken);

    public async Task<VerificationResult> ObserveAsync(Validation validation, ValidationContext context, Task<InputSet.SharedInputs> snapshot, CancellationToken cancellationToken)
        => (await VerifyAsync([(validation, context)], [], snapshot, recursive: false, cancellationToken).ConfigureAwait(false))[0];

    /// <summary>Verifies against inputs that were observed earlier, before a build could change them.</summary>
    public async Task<VerificationResult> VerifyAsync(Validation validation, ValidationContext context, InputObservation captured, bool recursive, CancellationToken cancellationToken)
    {
        ValidationLookup lookup = await store.FindAsync(captured.Fingerprint, cancellationToken).ConfigureAwait(false);
        Task<InputSet.SharedInputs> snapshot = Task.FromResult(InputSet.SharedInputs.None);
        if (recursive && lookup.Record is { } record && record is CompositeValidation)
        {
            // The parts are observed now, so the structure must still be the one of this moment.
            snapshot = inputs.ObserveSharedAsync(cancellationToken);
            if ((await inputs.ObserveAsync(validation, context, snapshot, cancellationToken).ConfigureAwait(false)).Fingerprint != captured.Fingerprint)
            {
                return new VerificationResult(validation, context, captured.Fingerprint, lookup, new AttestationMissing()) { Providers = captured.Providers };
            }
        }

        return await ConfirmAsync(await EvaluateAsync(validation, context, captured, lookup, [], snapshot, recursive, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes a direct record of a validation that turned out to consist of parts. This is a structural correction, not a
    /// failure, so it is not affected by changed inputs. Returns false when there was nothing left to remove.
    /// </summary>
    public async Task<bool> RemoveDirectRecordAsync(ValidationFingerprint fingerprint, CancellationToken cancellationToken)
    {
        ValidationLookup lookup = await store.FindAsync(fingerprint, cancellationToken).ConfigureAwait(false);
        return lookup.Record is { } record && record is Attestation
            && await store.RemoveAsync(fingerprint, lookup.Revision, cancellationToken).ConfigureAwait(false) == StoreMutationResult.Applied;
    }

    /// <summary>True when the inputs still are what they were when the verification observed them.</summary>
    public async Task<bool> IsUnchangedAsync(VerificationResult verification, CancellationToken cancellationToken)
        => (await inputs.ObserveAsync(verification.Validation, verification.Context, cancellationToken).ConfigureAwait(false)).Fingerprint == verification.Fingerprint;

    public async Task<ReportingResult> ReportAsync(VerificationResult verification, ExecutionResult execution, CancellationToken cancellationToken)
    {
        if (execution is Succeeded { SuccessAttestationAllowed: false })
        {
            return ReportingResult.NotEligible;
        }

        if (!await IsUnchangedAsync(verification, cancellationToken).ConfigureAwait(false))
        {
            return ReportingResult.InputsChanged;
        }

        StoreRevision observed = verification.Lookup.Revision;
        if (execution is not Succeeded success)
        {
            return await store.RemoveAsync(verification.Fingerprint, observed, cancellationToken).ConfigureAwait(false) switch
            {
                StoreMutationResult.Applied => ReportingResult.Invalidated,
                StoreMutationResult.Superseded => ReportingResult.Superseded,
                _ => ReportingResult.Unchanged,
            };
        }

        var attestation = new Attestation
        {
            Validation = verification.Validation.Identity,
            Fingerprint = verification.Fingerprint,
            Attester = await attester(cancellationToken).ConfigureAwait(false),
            ExecutedAt = _time.GetUtcNow(),
            Providers = verification.Providers,
            Data = success.Data,
        };
        return await store.PutAsync(attestation, observed, cancellationToken).ConfigureAwait(false) switch
        {
            StoreMutationResult.Applied => ReportingResult.Attested,
            StoreMutationResult.Superseded => ReportingResult.Superseded,
            _ => ReportingResult.Unchanged,
        };
    }

    public async Task<CompositionRegistrationResult> RegisterCompositionAsync(VerificationResult verification, ImmutableArray<ValidationPart> parts, CancellationToken cancellationToken)
    {
        var composition = new CompositeValidation { Validation = verification.Validation.Identity, Fingerprint = verification.Fingerprint, Parts = parts };
        if (parts.Any(p => p.Validation == verification.Validation.Identity))
        {
            throw Cycle(verification.Validation.Identity);
        }

        return !await IsUnchangedAsync(verification, cancellationToken).ConfigureAwait(false)
            ? CompositionRegistrationResult.InputsChanged
            : await store.PutAsync(composition, verification.Lookup.Revision, cancellationToken).ConfigureAwait(false) switch
            {
                StoreMutationResult.Applied => CompositionRegistrationResult.Registered,
                StoreMutationResult.Superseded => CompositionRegistrationResult.Superseded,
                _ => CompositionRegistrationResult.Unchanged,
            };
    }

    /// <summary>
    /// All levels share one observation of the shared inputs. Inputs that depend on the validation are observed level by level,
    /// so evidence of the parts may belong to a newer state than the structure. Then nothing is verified.
    /// </summary>
    private async Task<VerificationResult> ConfirmAsync(VerificationResult result, CancellationToken cancellationToken)
        => inputs.IsShareable || !result.IsVerified || result.Outcome is not CompositeVerification || await IsUnchangedAsync(result, cancellationToken).ConfigureAwait(false)
            ? result
            : result with { Outcome = new AttestationMissing() };

    /// <summary>Verifies siblings together, so that a store is asked once per level and not once per part.</summary>
    private async Task<ImmutableArray<VerificationResult>> VerifyAsync(
        ImmutableArray<(Validation Validation, ValidationContext Context)> requests, ImmutableArray<ValidationIdentity> ancestors, Task<InputSet.SharedInputs> snapshot, bool recursive, CancellationToken cancellationToken)
    {
        InputObservation[] observations = await Task.WhenAll(requests.Select(r => inputs.ObserveAsync(r.Validation, r.Context, snapshot, cancellationToken))).ConfigureAwait(false);
        IReadOnlyDictionary<ValidationFingerprint, ValidationLookup> lookups = await store.FindAsync([.. observations.Select(static o => o.Fingerprint)], cancellationToken).ConfigureAwait(false);
        return [.. await Task.WhenAll(requests.Select((request, i) =>
            EvaluateAsync(request.Validation, request.Context, observations[i], lookups[observations[i].Fingerprint], ancestors, snapshot, recursive, cancellationToken))).ConfigureAwait(false)];
    }

    private async Task<VerificationResult> EvaluateAsync(Validation validation, ValidationContext context, InputObservation observation, ValidationLookup lookup,
        ImmutableArray<ValidationIdentity> ancestors, Task<InputSet.SharedInputs> snapshot, bool recursive, CancellationToken cancellationToken)
    {
        VerificationOutcome outcome = lookup.Record switch
        {
            null => new AttestationMissing(),
            { } record => record switch
            {
                Attestation a => new AttestationFound(a),
                CompositeValidation c when recursive => await VerifyPartsAsync(c, ancestors.Add(validation.Identity), snapshot, cancellationToken).ConfigureAwait(false),
                CompositeValidation => new AttestationMissing(),
            },
        };
        return new VerificationResult(validation, context, observation.Fingerprint, lookup, outcome) { Providers = observation.Providers };
    }

    private async Task<CompositeVerification> VerifyPartsAsync(CompositeValidation composition, ImmutableArray<ValidationIdentity> ancestors, Task<InputSet.SharedInputs> snapshot, CancellationToken cancellationToken)
    {
        if (composition.Parts.FirstOrDefault(p => ancestors.Contains(p.Validation)) is { } repeated)
        {
            throw Cycle(repeated.Validation);
        }

        // A disabled part gets no input contribution and no lookup.
        ImmutableArray<ValidationPart> enabled = [.. composition.Parts.Where(static p => p.AttestationEnabled)];
        ImmutableArray<VerificationResult> results = enabled.IsEmpty ? []
            : await VerifyAsync([.. enabled.Select(static p => (new Validation(p.Validation, p.Target), new ValidationContext(p.WorkingDirectory)))], ancestors, snapshot, true, cancellationToken).ConfigureAwait(false);
        return new CompositeVerification(composition,
            [.. composition.Parts.Select(p => p.AttestationEnabled ? (PartVerification)new EvaluatedPart(p, results[enabled.IndexOf(p)]) : new DisabledPart(p))]);
    }

    private static NotaroException Cycle(ValidationIdentity identity) => new(DiagnosticCodes.RecordCycle,
        $"The composition contains '{identity.Value}' within itself, so it can never be verified. Run the validation with --force to replace it.");
}