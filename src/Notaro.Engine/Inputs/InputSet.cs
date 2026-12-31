using System.Collections.Immutable;
using System.Text.Json;

namespace Notaro.Inputs;

/// <param name="DependsOnValidation">
/// False when every validation of an invocation gets the same value, so one observation can serve all of them.
/// </param>
internal sealed record NamedInput(string Name, IInputProvider Provider, bool DependsOnValidation);

/// <summary>What all inputs contributed for one validation at one moment.</summary>
internal sealed record InputObservation(ValidationFingerprint Fingerprint, ImmutableSortedDictionary<string, ProviderProvenance> Providers);

/// <summary>Computes fingerprints. All inputs contribute or the observation fails; there is no partial fingerprint.</summary>
internal sealed class InputSet(ImmutableArray<NamedInput> inputs)
{
    private readonly ImmutableDictionary<string, SharedObservation> _shared = inputs.Where(static i => !i.DependsOnValidation)
        .ToImmutableDictionary(static i => i.Name, static i => new SharedObservation(i));

    /// <summary>True when an observation made before the validations are known is valid for each of them.</summary>
    public bool IsShareable => inputs.All(static i => !i.DependsOnValidation);

    public async Task<InputObservation> ObserveAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
    {
        KeyValuePair<string, FingerprintContribution>[] contributions = await Task.WhenAll(inputs.Select(async input => KeyValuePair.Create(input.Name,
            await GetAsync(input, validation, context, cancellationToken).ConfigureAwait(false)))).ConfigureAwait(false);
        return Combine(validation, contributions);
    }

    /// <summary>One observation of the shared inputs, to be combined with validations that become known later.</summary>
    public async Task<SharedInputs> ObserveSharedAsync(CancellationToken cancellationToken)
        => new(await Task.WhenAll(_shared.Values.Select(async s => KeyValuePair.Create(s.Name, await GuardAsync(s.Name, () => s.NextAsync(cancellationToken)).ConfigureAwait(false)))).ConfigureAwait(false));

    private static InputObservation Combine(Validation validation, IReadOnlyCollection<KeyValuePair<string, FingerprintContribution>> contributions) => new(
        Fingerprinting.Compute(validation.Identity, contributions.Select(static c => KeyValuePair.Create<string, JsonElement>(c.Key, c.Value.Value))),
        contributions.ToImmutableSortedDictionary(static c => c.Key, static c => c.Value.Provenance, StringComparer.Ordinal));

    private Task<FingerprintContribution> GetAsync(NamedInput input, Validation validation, ValidationContext context, CancellationToken cancellationToken)
        => GuardAsync(input.Name, () => input.DependsOnValidation ? input.Provider.GetContributionAsync(validation, context, cancellationToken) : _shared[input.Name].NextAsync(cancellationToken));

    private static async Task<FingerprintContribution> GuardAsync(string name, Func<Task<FingerprintContribution>> observe)
    {
        try
        {
            return await observe().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not (NotaroException or OperationCanceledException))
        {
            throw new NotaroException(DiagnosticCodes.InputFailed, $"Input '{name}' failed: {e.Message}", e);
        }
    }

    internal sealed class SharedInputs(IReadOnlyCollection<KeyValuePair<string, FingerprintContribution>> contributions)
    {
        public InputObservation For(Validation validation) => Combine(validation, contributions);
    }

    /// <summary>
    /// Requests that arrive while an observation is running share the next one. Every caller gets a value observed entirely
    /// after it asked, without hashing the repository once per test project.
    /// </summary>
    private sealed class SharedObservation(NamedInput input)
    {
        private static readonly Validation s_none = new(new ValidationIdentity("shared"));
        private readonly Lock _lock = new();
        private Task _running = Task.CompletedTask;
        private Task<FingerprintContribution>? _next;

        public string Name => input.Name;

        public Task<FingerprintContribution> NextAsync(CancellationToken cancellationToken)
        {
            Task<FingerprintContribution> next;
            lock (_lock)
            {
                next = _next ??= StartAfterAsync(_running);
            }

            return next.WaitAsync(cancellationToken);
        }

        private async Task<FingerprintContribution> StartAfterAsync(Task previous)
        {
            await Task.Yield();
            await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Task<FingerprintContribution> current;
            lock (_lock)
            {
                // From here on, new requests need a later observation. Cancelling one caller must not fail the others.
                _next = null;
                _running = current = Task.Run(() => input.Provider.GetContributionAsync(s_none, new ValidationContext(PortablePath.Root), CancellationToken.None));
            }

            return await current.ConfigureAwait(false);
        }
    }
}