using System.Collections.Immutable;
using System.Diagnostics;

using Notaro.Storage;

namespace Notaro.Engine.IntegrationTests;

[Parallelizable(ParallelScope.All)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class LocalStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("notaro-store-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Test]
    public async Task Observations_work_across_store_instances()
    {
        ValidationFingerprint key = Key(1);
        ValidationLookup miss = await Open().FindAsync(key, default);
        Assert.That(miss.Record, Is.Null);
        Assert.That(Directory.EnumerateFileSystemEntries(_directory), Is.Empty, "reading must not write");

        Assert.That(await Open().PutAsync(Direct(key), miss.Revision, default), Is.EqualTo(StoreMutationResult.Applied));
        ValidationLookup hit = await Open().FindAsync(key, default);
        Assert.That(hit.Record is Attestation { Attester: "tester" }, Is.True);

        Assert.That(await Open().RemoveAsync(key, miss.Revision, default), Is.EqualTo(StoreMutationResult.Applied));
        Assert.That(await Open().PutAsync(Direct(key), hit.Revision, default), Is.EqualTo(StoreMutationResult.Superseded));
        Assert.That((await Open().FindAsync(key, default)).Record, Is.Null);
    }

    [Test]
    public async Task Find_returns_every_distinct_key_once()
    {
        var lookups = await Open().FindAsync([Key(1), Key(2), Key(1)], default);

        Assert.That(lookups.Keys, Is.EquivalentTo((ValidationFingerprint[])[Key(1), Key(2)]));
    }

    [Test]
    public async Task Damaged_envelopes_and_lost_events_are_errors_and_temporary_files_are_ignored()
    {
        ValidationFingerprint key = Key(1);
        LocalStore store = Open();
        await store.RemoveAsync(key, (await store.FindAsync(key, default)).Revision, default);
        StoreRevision seen = (await store.FindAsync(key, default)).Revision;
        string path = store.PathOf(key);
        await File.WriteAllTextAsync(path + ".tmp", "{\"version\":");
        Assert.That(store.Enumerate(), Is.EqualTo((ValidationFingerprint[])[key]));

        File.Delete(path);
        Assert.That((await store.FindAsync(key, default)).Record, Is.Null, "without an index a deleted file looks like a miss");
        Assert.That(async () => await store.PutAsync(Direct(key), seen, default), Throws.TypeOf<NotaroException>());

        await File.WriteAllTextAsync(path, "{\"version\":1");
        Assert.That(async () => await store.FindAsync(key, default), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.StoreCorrupt));
        Assert.That(async () => await store.RemoveAsync(key, seen, default), Throws.TypeOf<NotaroException>());
    }

    [Test]
    public async Task Contending_writers_lose_nothing([Values(8, 16, 32)] int writers, [Values] bool sameKey)
    {
        // The changes of one key happen one after the other, and a writer waits at most 30 seconds for its lock. Their number is
        // the same for all cases, so that a machine with a slow disk finishes in time.
        int rounds = 96 / writers;
        await Task.WhenAll(Enumerable.Range(0, writers).Select(w => Task.Run(async () =>
        {
            LocalStore store = Open();
            for (int i = 0; i < rounds; i++)
            {
                ValidationFingerprint key = Key(sameKey ? 0 : w);
                StoreRevision revision = (await store.FindAsync(key, default)).Revision;
                Assert.That(await store.RemoveAsync(key, revision, default), Is.EqualTo(StoreMutationResult.Applied));
            }
        })));

        int total = 0;
        foreach (ValidationFingerprint key in Open().Enumerate())
        {
            total += (await Open().ReadAsync(key, default)).Events.Count;
        }

        Assert.That(total, Is.EqualTo(writers * rounds));
    }

    [Test]
    public async Task Killed_writers_lose_no_acknowledged_invalidation()
    {
        ValidationFingerprint[] keys = [Key(1), Key(2)];
        var random = new Random(20261231);
        var acknowledged = new List<string>();
        for (int round = 0; round < 6; round++)
        {
            int[] delays = [.. Enumerable.Range(0, 2 * keys.Length).Select(_ => random.Next(20, 200))];
            string[] outputs = await Task.WhenAll(keys.Concat(keys).Zip(delays, async (key, delay) =>
            {
                using Process process = Start("store-writer", _directory, key.Value);
                // Killing it during startup would test nothing.
                string first = await process.StandardOutput.ReadLineAsync() + "\n";
                Task<string> rest = process.StandardOutput.ReadToEndAsync();
                await Task.Delay(delay);
                process.Kill();
                return first + await rest;
            }));
            foreach (string output in outputs)
            {
                // An unterminated last line was never fully acknowledged.
                acknowledged.AddRange(output.Split('\n')[..^1]);
            }
        }

        var stored = new HashSet<string>();
        foreach (ValidationFingerprint key in keys)
        {
            stored.UnionWith((await Open().ReadAsync(key, default)).Events.Keys);
        }

        Assert.That(acknowledged, Has.Count.GreaterThanOrEqualTo(24));
        Assert.That(acknowledged.Except(stored), Is.Empty);
        TestContext.Out.WriteLine($"{acknowledged.Count} acknowledged events, 24 kills");
    }

    /// <summary>Runs in the helper process: adds invalidations and acknowledges each one after it was stored.</summary>
    internal static async Task<int> WriteForeverAsync(string directory, ValidationFingerprint key)
    {
        var store = new LocalStore(directory, "test");
        while (true)
        {
            string id = Guid.CreateVersion7().ToString("D");
            await store.UpdateAsync(key, state => state.Remove([.. state.Events.Keys], id), default);
            Console.Out.Write(id + "\n");
            await Console.Out.FlushAsync();
        }
    }

    private static Process Start(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(typeof(LocalStoreTests).Assembly.Location);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start)!;
    }

    private LocalStore Open() => new(_directory, "test");

    private static ValidationFingerprint Key(int value) => new(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData([(byte)value])));

    private static Attestation Direct(ValidationFingerprint key) => new()
    {
        Validation = new ValidationIdentity("v"),
        Fingerprint = key,
        Attester = "tester",
        ExecutedAt = DateTimeOffset.UtcNow,
        Providers = ImmutableSortedDictionary<string, ProviderProvenance>.Empty,
    };
}