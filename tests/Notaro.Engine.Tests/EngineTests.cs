using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Inputs;
using Notaro.Json;
using Notaro.Storage;

namespace Notaro.Engine.Tests;

[Parallelizable(ParallelScope.All)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class EngineTests
{
    private readonly MemoryStore _store = new();
    private readonly ChangingInput _input = new();
    private readonly NotaroEngine _engine;

    public EngineTests() => _engine = new NotaroEngine(new InputSet([new NamedInput("source", _input, true)]), _store, "tester");

    [Test]
    public async Task Success_creates_and_failure_removes_evidence()
    {
        Assert.That(await Report("a", new Succeeded(CanonicalJson.Parse("""{"passed":1}"""))), Is.EqualTo(ReportingResult.Attested));
        VerificationResult found = await Verify("a");
        Assert.That(found.IsVerified, Is.True);
        Assert.That(found.Outcome is AttestationFound { Attestation: { Attester: "tester", Providers.Count: 1, Data: not null } }, Is.True);
        Assert.That(await Report("a", new Failed()), Is.EqualTo(ReportingResult.Invalidated));
        Assert.That((await Verify("a")).IsVerified, Is.False);
    }

    [Test]
    public async Task Ineligible_success_and_changed_inputs_change_nothing()
    {
        await Report("a", new Succeeded(null));
        int mutations = _store.Mutations;
        Assert.That(await Report("a", new Succeeded(null, SuccessAttestationAllowed: false)), Is.EqualTo(ReportingResult.NotEligible));

        VerificationResult before = await Verify("a");
        _input.Value++;
        Assert.That(await _engine.ReportAsync(before, new Failed(), default), Is.EqualTo(ReportingResult.InputsChanged));
        Assert.That(await _engine.ReportAsync(before, new Succeeded(null), default), Is.EqualTo(ReportingResult.InputsChanged));
        Assert.That(await _engine.RegisterCompositionAsync(before, [Part("x")], default), Is.EqualTo(CompositionRegistrationResult.InputsChanged));
        Assert.That(_store.Mutations, Is.EqualTo(mutations));
    }

    [Test]
    public async Task A_composition_is_verified_only_through_all_of_its_parts()
    {
        Assert.That(await Register("root", Part("a"), Part("nested")), Is.EqualTo(CompositionRegistrationResult.Registered));
        Assert.That(await Register("nested", Part("b"), Part("c")), Is.EqualTo(CompositionRegistrationResult.Registered));
        foreach (string leaf in (string[])["a", "b"])
        {
            await Report(leaf, new Succeeded(null));
        }

        Assert.That((await Verify("root")).IsVerified, Is.False);
        await Report("c", new Succeeded(null));
        Assert.That((await Verify("root")).IsVerified, Is.True);
        Assert.That(await Register("root", Part("nested"), Part("a")), Is.EqualTo(CompositionRegistrationResult.Unchanged));

        await Report("b", new Failed());
        Assert.That((await Verify("root")).IsVerified, Is.False);
    }

    [Test]
    public async Task Disabled_parts_prevent_verification_without_being_looked_up()
    {
        await Report("a", new Succeeded(null));
        await Register("root", Part("a"), Part("off", enabled: false));
        _input.Seen.Clear();

        VerificationResult result = await Verify("root");
        Assert.That(result.IsVerified, Is.False);
        Assert.That(_input.Seen, Is.EquivalentTo(new[] { "root", "a" }));
    }

    [Test]
    public async Task Cycles_are_errors_and_can_be_replaced()
    {
        await Register("root", Part("child"));
        await Register("child", Part("root"));
        Assert.That(async () => await Verify("root"), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.RecordCycle));
        Assert.That(async () => await Register("self", Part("self")), Throws.TypeOf<NotaroException>());

        VerificationResult observed = await _engine.ObserveAsync(new Validation(new ValidationIdentity("child")), new ValidationContext(PortablePath.Root), default);
        Assert.That(observed.IsVerified, Is.False);
        Assert.That(await _engine.ReportAsync(observed, new Failed(), default), Is.EqualTo(ReportingResult.Invalidated));
        Assert.That((await Verify("root")).IsVerified, Is.False);
    }

    /// <summary>Evidence of the parts for a newer state says nothing about the structure of the older one.</summary>
    [Test]
    public async Task A_composition_and_its_parts_are_judged_for_the_same_state([Values] bool dependsOnValidation, [Values] bool captured)
    {
        var inputs = new InputSet([new NamedInput("source", _input, dependsOnValidation)]);
        var engine = new NotaroEngine(inputs, _store, "tester");
        (Validation root, var context) = (new Validation(new ValidationIdentity("root")), new ValidationContext(PortablePath.Root));
        await engine.RegisterCompositionAsync(await engine.ObserveAsync(root, context, default), [Part("a")], default);
        InputObservation before = await inputs.ObserveAsync(root, context, default);
        _input.Value++;
        var part = new Validation(new ValidationIdentity("a"));
        await engine.ReportAsync(await engine.VerifyAsync(part, context, default), new Succeeded(null), default);
        _input.Value--;

        _store.LookedUp = () => _input.Value = 1;
        VerificationResult result = captured ? await engine.VerifyAsync(root, context, before, recursive: true, default) : await engine.VerifyAsync(root, context, default);

        Assert.That(result.Lookup.Record is { } record && record is CompositeValidation, Is.True);
        Assert.That(result.IsVerified, Is.False);
    }

    [Test]
    public async Task Siblings_are_looked_up_together()
    {
        await Register("root", [.. Enumerable.Range(0, 20).Select(static i => Part($"p{i}"))]);
        _store.Lookups = 0;
        await Verify("root");
        Assert.That(_store.Lookups, Is.EqualTo(2));
    }

    [Test]
    public void A_failing_input_is_never_a_miss()
    {
        _input.Fails = true;
        Assert.That(async () => await Verify("a"), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.InputFailed));
    }

    private static ValidationPart Part(string name, bool enabled = true) => new(new ValidationIdentity(name), null, PortablePath.Root, enabled);

    private Task<VerificationResult> Verify(string name) => _engine.VerifyAsync(new Validation(new ValidationIdentity(name)), new ValidationContext(PortablePath.Root), default);

    private async Task<ReportingResult> Report(string name, ExecutionResult result) => await _engine.ReportAsync(await Verify(name), result, default);

    private async Task<CompositionRegistrationResult> Register(string name, params ValidationPart[] parts) => await _engine.RegisterCompositionAsync(
        await _engine.ObserveAsync(new Validation(new ValidationIdentity(name)), new ValidationContext(PortablePath.Root), default), [.. parts], default);

    private sealed class ChangingInput : IInputProvider
    {
        public int Value { get; set; }

        public bool Fails { get; set; }

        public ConcurrentBag<string> Seen { get; } = [];

        public Task<FingerprintContribution> GetContributionAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
        {
            Seen.Add(validation.Identity.Value);
            return Fails ? throw new InvalidOperationException("broken")
                : Task.FromResult(new FingerprintContribution(CanonicalJson.ToElement(JsonValue.Create(Value)), new ProviderProvenance("test", "1")));
        }
    }

    private sealed class MemoryStore : IValidationStore
    {
        private readonly ConcurrentDictionary<ValidationFingerprint, StoreEnvelope> _envelopes = new();

        public int Lookups { get; set; }

        /// <summary>Called after every lookup.</summary>
        public Action? LookedUp { get; set; }

        public int Mutations { get; private set; }

        public Task<IReadOnlyDictionary<ValidationFingerprint, ValidationLookup>> FindAsync(IReadOnlyCollection<ValidationFingerprint> fingerprints, CancellationToken cancellationToken)
        {
            Lookups++;
            var lookups = fingerprints.Distinct().ToDictionary(static f => f, f => new ValidationLookup(Get(f).Current?.Record, RevisionToken.Issue("memory", Get(f))));
            LookedUp?.Invoke();
            return Task.FromResult<IReadOnlyDictionary<ValidationFingerprint, ValidationLookup>>(lookups);
        }

        public Task<StoreMutationResult> PutAsync(ValidationRecord record, StoreRevision observedRevision, CancellationToken cancellationToken)
            => Mutate(record.Fingerprint, observedRevision, (e, o) => e.Put(record, o, Guid.NewGuid().ToString("D")));

        public Task<StoreMutationResult> RemoveAsync(ValidationFingerprint fingerprint, StoreRevision observedRevision, CancellationToken cancellationToken)
            => Mutate(fingerprint, observedRevision, static (e, o) => e.Remove(o, Guid.NewGuid().ToString("D")));

        private Task<StoreMutationResult> Mutate(ValidationFingerprint key, StoreRevision revision, Func<StoreEnvelope, IReadOnlyCollection<string>, (StoreEnvelope, StoreMutationResult)> change)
        {
            Mutations++;
            (_envelopes[key], StoreMutationResult result) = change(Get(key), RevisionToken.Resolve("memory", key, revision));
            return Task.FromResult(result);
        }

        private StoreEnvelope Get(ValidationFingerprint key) => _envelopes.GetValueOrDefault(key) ?? StoreEnvelope.Empty(key);
    }
}