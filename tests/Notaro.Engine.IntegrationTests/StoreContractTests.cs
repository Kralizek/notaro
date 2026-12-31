using System.Collections.Immutable;

using Notaro.Inputs;
using Notaro.Json;
using Notaro.Providers;
using Notaro.Storage;

namespace Notaro.Engine.IntegrationTests;

/// <summary>The logical rules every store must follow, whatever its transport.</summary>
[Parallelizable(ParallelScope.All)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
[TestFixture("filesystem")]
[TestFixture("git")]
[TestFixture("plugin")]
[TestFixture("service")]
public sealed class StoreContractTests : IAsyncDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("notaro-contract-").FullName;
    private readonly ProviderScope _scope;
    private readonly IValidationStore _store;

    public StoreContractTests(string kind)
    {
        _scope = new ProviderScope(new ProviderPaths(_directory, _directory));
        _store = kind switch
        {
            "plugin" => new PluginStore(new PluginProcess("fixture", Fixtures.Command("plugin", "store", _directory), ProviderDirectory.Config, _scope.Paths)),
            "service" => new ServiceStore(_scope.Add(new ServiceProcess("fixture", Fixtures.Command("service", "store", _directory), ProviderDirectory.Config, _scope.Paths))),
            "git" => OpenGit(_directory),
            _ => new LocalStore(_directory, "filesystem"),
        };
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        GitSandbox.MakeWritable(_directory);
        Directory.Delete(_directory, recursive: true);
    }

    [Test]
    public async Task Records_survive_the_transport_unchanged()
    {
        Attestation attestation = Fixtures.Attestation(s_a) with { Data = CanonicalJson.Parse("""{"passed":3,"note":"é","nested":[null,true,0.5]}""") };
        CompositeValidation composition = Composition(s_b, "x", enabled: false);

        Assert.That(await Put(attestation), Is.EqualTo(StoreMutationResult.Applied));
        Assert.That(await Put(composition), Is.EqualTo(StoreMutationResult.Applied));

        var lookups = await _store.FindAsync([s_a, s_b, s_c, s_a], default);
        Assert.That(lookups.Keys, Is.EquivalentTo((ValidationFingerprint[])[s_a, s_b, s_c]));
        Assert.That(Text(lookups[s_a].Record), Is.EqualTo(Text(attestation)));
        Assert.That(Text(lookups[s_b].Record), Is.EqualTo(Text(composition)));
        Assert.That(lookups[s_c].Record, Is.Null);
    }

    [Test]
    public async Task A_success_that_missed_a_failure_is_superseded()
    {
        StoreRevision pristine = await Observe(s_a);
        await _store.RemoveAsync(s_a, pristine, default);
        StoreRevision first = await Observe(s_a);
        await _store.RemoveAsync(s_a, first, default);

        Assert.That(await _store.PutAsync(Fixtures.Attestation(s_a), pristine, default), Is.EqualTo(StoreMutationResult.Superseded));
        Assert.That(await _store.PutAsync(Fixtures.Attestation(s_a), first, default), Is.EqualTo(StoreMutationResult.Superseded));
        Assert.That(await Put(Fixtures.Attestation(s_a)), Is.EqualTo(StoreMutationResult.Applied));
        Assert.That(await _store.RemoveAsync(s_a, pristine, default), Is.EqualTo(StoreMutationResult.Applied), "a stale failure always counts");
        Assert.That((await _store.FindAsync(s_a, default)).Record, Is.Null);
    }

    [Test]
    public async Task Compositions_take_precedence_and_repeat_as_no_ops()
    {
        Assert.That(await Put(Composition(s_a, "x")), Is.EqualTo(StoreMutationResult.Applied));
        StoreRevision revision = await Observe(s_a);

        Assert.That(await Put(Fixtures.Attestation(s_a)), Is.EqualTo(StoreMutationResult.Superseded));
        Assert.That(await Put(Composition(s_a, "x")), Is.EqualTo(StoreMutationResult.Unchanged));
        Assert.That(await Observe(s_a), Is.EqualTo(revision));
        Assert.That(await Put(Composition(s_a, "y")), Is.EqualTo(StoreMutationResult.Applied));
        Assert.That(await _store.PutAsync(Composition(s_a, "x"), revision, default), Is.EqualTo(StoreMutationResult.Superseded));
        Assert.That((await _store.FindAsync(s_a, default)).Record, Is.Null, "the losing claim still blocks");
    }

    [Test]
    public async Task Foreign_and_malformed_revisions_are_errors()
    {
        StoreRevision other = await Observe(s_b);

        Assert.That(async () => await _store.PutAsync(Fixtures.Attestation(s_a), other, default), Throws.TypeOf<NotaroException>());
        Assert.That(async () => await _store.RemoveAsync(s_a, new StoreRevision("nonsense"), default), Throws.TypeOf<NotaroException>());
        Assert.That((await _store.FindAsync(s_a, default)).Record, Is.Null);
    }

    private static readonly ValidationFingerprint s_a = new(new string('a', 64)), s_b = new(new string('b', 64)), s_c = new(new string('c', 64));

    private static GitStore OpenGit(string directory)
    {
        GitSandbox.Git(directory, "init", "-q");
        return GitStore.OpenAsync(directory, "origin", "notaro/store", default).GetAwaiter().GetResult();
    }

    private async Task<StoreRevision> Observe(ValidationFingerprint key) => (await _store.FindAsync(key, default)).Revision;

    private async Task<StoreMutationResult> Put(ValidationRecord record) => await _store.PutAsync(record, await Observe(record.Fingerprint), default);

    private static string? Text(ValidationRecord? record) => record is { } value ? System.Text.Encoding.UTF8.GetString(CanonicalJson.Serialize(RecordJson.Write(value))) : null;

    private static CompositeValidation Composition(ValidationFingerprint key, string part, bool enabled = true) => new()
    {
        Validation = new ValidationIdentity("v"),
        Fingerprint = key,
        Parts =
        [
            new ValidationPart(new ValidationIdentity(part), new PortablePath("a/b.csproj"), new PortablePath("a"), enabled),
            new ValidationPart(new ValidationIdentity(part + "2"), null, PortablePath.Root, true),
        ],
    };
}

internal static class Fixtures
{
    public static ImmutableArray<string> Command(params string[] arguments) => ["dotnet", "exec", typeof(Fixtures).Assembly.Location, .. arguments];

    public static Attestation Attestation(ValidationFingerprint key) => new()
    {
        Validation = new ValidationIdentity("v"),
        Fingerprint = key,
        Attester = "tester",
        ExecutedAt = new DateTimeOffset(2026, 12, 30, 14, 0, 0, TimeSpan.Zero).AddTicks(1234567),
        Providers = ImmutableSortedDictionary<string, ProviderProvenance>.Empty.Add("source", new ProviderProvenance("git", "1.0.0")),
    };
}