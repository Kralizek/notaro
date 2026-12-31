using System.Collections.Concurrent;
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
internal sealed class InputSet : IAsyncDisposable
{
    private static readonly TimeSpan s_ending = TimeSpan.FromSeconds(5);
    private readonly ImmutableArray<NamedInput> _inputs;
    private readonly ImmutableDictionary<string, SharedObservation> _shared;
    private readonly CancellationTokenSource _ending = new();
    private readonly CancellationToken _lifetime;
    private readonly ConcurrentDictionary<Task, bool> _running = new();

    public InputSet(ImmutableArray<NamedInput> inputs)
    {
        _inputs = inputs;
        _lifetime = _ending.Token;
        _shared = inputs.Where(static i => !i.DependsOnValidation).ToImmutableDictionary(static i => i.Name, i => new SharedObservation(i.Name,
            () => TrackAsync(() => i.Provider.GetContributionAsync(SharedObservation.None, new ValidationContext(PortablePath.Root), _lifetime))));
    }

    /// <summary>True when an observation made before the validations are known is valid for each of them.</summary>
    public bool IsShareable => _inputs.All(static i => !i.DependsOnValidation);

    public Task<InputObservation> ObserveAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
        => ObserveAsync(validation, context, ObserveSharedAsync(cancellationToken), cancellationToken);

    /// <param name="snapshot">One observation of the shared inputs, for validations that must be judged at the same moment.</param>
    public async Task<InputObservation> ObserveAsync(Validation validation, ValidationContext context, Task<SharedInputs> snapshot, CancellationToken cancellationToken)
    {
        KeyValuePair<string, FingerprintContribution>[] contributions = await Task.WhenAll(_inputs.Select(async input => KeyValuePair.Create(input.Name, input.DependsOnValidation
            ? await GuardAsync(input.Name, () => GetAsync(input, validation, context, cancellationToken)).ConfigureAwait(false)
            : (await snapshot.ConfigureAwait(false))[input.Name]))).ConfigureAwait(false);
        return Combine(validation, contributions);
    }

    /// <summary>One observation of the shared inputs, to be combined with validations that become known later.</summary>
    public async Task<SharedInputs> ObserveSharedAsync(CancellationToken cancellationToken)
        => new(ImmutableDictionary.CreateRange(await Task.WhenAll(_shared.Values.Select(async s => KeyValuePair.Create(s.Name, await GuardAsync(s.Name, () => s.NextAsync(cancellationToken)).ConfigureAwait(false)))).ConfigureAwait(false)));

    /// <summary>
    /// Ends what is still being observed. Whoever waits for an observation can stop waiting, but a shared one runs for the
    /// others, so only the end of the invocation ends its processes.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _ending.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(_running.Keys).WaitAsync(s_ending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _ending.Dispose();
    }

    private static InputObservation Combine(Validation validation, IEnumerable<KeyValuePair<string, FingerprintContribution>> contributions) => new(
        Fingerprinting.Compute(validation.Identity, contributions.Select(static c => KeyValuePair.Create<string, JsonElement>(c.Key, c.Value.Value))),
        contributions.ToImmutableSortedDictionary(static c => c.Key, static c => c.Value.Provenance, StringComparer.Ordinal));

    private async Task<FingerprintContribution> GetAsync(NamedInput input, Validation validation, ValidationContext context, CancellationToken cancellationToken)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime);
        return await TrackAsync(() => input.Provider.GetContributionAsync(validation, context, either.Token)).ConfigureAwait(false);
    }

    /// <summary>It is known before it starts, so either the end of the invocation waits for it, or it sees that end and does not start.</summary>
    private async Task<FingerprintContribution> TrackAsync(Func<Task<FingerprintContribution>> observe)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _running.TryAdd(ended.Task, true);
        try
        {
            _lifetime.ThrowIfCancellationRequested();
            return await observe().ConfigureAwait(false);
        }
        finally
        {
            _running.TryRemove(ended.Task, out _);
            ended.SetResult();
        }
    }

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

    internal sealed class SharedInputs(ImmutableDictionary<string, FingerprintContribution> contributions)
    {
        public static readonly SharedInputs None = new(ImmutableDictionary<string, FingerprintContribution>.Empty);

        public FingerprintContribution this[string name] => contributions[name];

        public InputObservation For(Validation validation) => Combine(validation, contributions);
    }

    /// <summary>
    /// Requests that arrive while an observation is running share the next one. Every caller gets a value observed entirely
    /// after it asked, without hashing the repository once per test project.
    /// </summary>
    private sealed class SharedObservation(string name, Func<Task<FingerprintContribution>> observe)
    {
        public static readonly Validation None = new(new ValidationIdentity("shared"));
        private readonly Lock _lock = new();
        private Task _running = Task.CompletedTask;
        private Task<FingerprintContribution>? _next;

        public string Name => name;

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
                _running = current = Task.Run(observe);
            }

            return await current.ConfigureAwait(false);
        }
    }
}