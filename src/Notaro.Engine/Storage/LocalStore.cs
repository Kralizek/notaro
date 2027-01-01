using System.Collections.Concurrent;
using System.Text.Json.Nodes;

using Notaro.Json;

namespace Notaro.Storage;

/// <summary>
/// One envelope file per fingerprint: <c>records/ab/ab….json</c>. Mutations lock one of 256 shards, so unrelated keys do not
/// wait for each other. Used directly by the filesystem store and as the local side of the Git store.
/// </summary>
/// <param name="directory">Private folder of this logical store.</param>
/// <param name="storeId">Stable name of the logical store. Observations of another store are rejected.</param>
internal class LocalStore(string directory, string storeId) : IValidationStore
{
    private const string Suffix = ".json";
    private readonly string _records = Path.Combine(directory, "records");
    private readonly string _locks = Path.Combine(directory, "locks");
    private readonly string _metadata = Path.Combine(directory, "store.json");

    public string Location => directory;

    public async Task<IReadOnlyDictionary<ValidationFingerprint, ValidationLookup>> FindAsync(IReadOnlyCollection<ValidationFingerprint> fingerprints, CancellationToken cancellationToken)
    {
        return await GuardAsync(async () =>
        {
            await EnsureUsableAsync(cancellationToken).ConfigureAwait(false);
            var lookups = new ConcurrentDictionary<ValidationFingerprint, ValidationLookup>();
            await Parallel.ForEachAsync(fingerprints.Distinct(), cancellationToken, async (fingerprint, token) =>
            {
                StoreEnvelope envelope = await ReadAsync(fingerprint, token).ConfigureAwait(false);
                lookups[fingerprint] = new ValidationLookup(envelope.Current?.Record, RevisionToken.Issue(storeId, envelope));
            }).ConfigureAwait(false);
            return lookups;
        }).ConfigureAwait(false);
    }

    public Task<StoreMutationResult> PutAsync(ValidationRecord record, StoreRevision observedRevision, CancellationToken cancellationToken)
    {
        string operation = NewId();
        return MutateAsync(record.Fingerprint, observedRevision, (state, observed) => state.Put(record, observed, operation), cancellationToken);
    }

    public Task<StoreMutationResult> RemoveAsync(ValidationFingerprint fingerprint, StoreRevision observedRevision, CancellationToken cancellationToken)
    {
        string operation = NewId();
        return MutateAsync(fingerprint, observedRevision, (state, observed) => state.Remove(observed, operation), cancellationToken);
    }

    public async Task<StoreEnvelope> ReadAsync(ValidationFingerprint fingerprint, CancellationToken cancellationToken)
        => await DurableFile.ReadAsync(PathOf(fingerprint), cancellationToken).ConfigureAwait(false) is { } bytes
            ? EnvelopeJson.Read(bytes, fingerprint)
            : StoreEnvelope.Empty(fingerprint);

    /// <summary>Applies one change atomically. Nothing is written when the state stays the same.</summary>
    public async Task<T> UpdateAsync<T>(ValidationFingerprint fingerprint, Func<StoreEnvelope, (StoreEnvelope State, T Result)> change, CancellationToken cancellationToken)
    {
        string path = PathOf(fingerprint);
        DurableFile.CreateDirectory(_locks);
        DurableFile.CreateDirectory(Path.GetDirectoryName(path)!);
        using IDisposable _ = await DurableFile.LockAsync(Path.Combine(_locks, LockName(fingerprint)), cancellationToken).ConfigureAwait(false);
        StoreEnvelope before = await ReadAsync(fingerprint, cancellationToken).ConfigureAwait(false);
        (StoreEnvelope after, T result) = change(before);
        if (!ReferenceEquals(before, after))
        {
            byte[] content = EnvelopeJson.Write(after);
            if (!content.AsSpan().SequenceEqual(EnvelopeJson.Write(before)))
            {
                // Once started, a write is finished: the caller must know whether it happened.
                await DurableFile.ReplaceAsync(path, content, CancellationToken.None).ConfigureAwait(false);
            }
        }

        return result;
    }

    /// <summary>
    /// Joins many envelopes, which are durable when this returns. The caller makes sure that only one import runs at a time.
    /// New envelopes are written apart and made durable together before the first one gets its name, so no name ever refers to
    /// incomplete content. An envelope that exists may hold events that are nowhere else. It is joined and replaced by itself.
    /// </summary>
    protected async Task ImportAsync(IReadOnlyCollection<StoreEnvelope> incoming, Action<string> checkpoint, CancellationToken cancellationToken)
    {
        // Left behind by an import that was interrupted. Nobody reads it.
        string staging = Path.Combine(directory, "import");
        await DurableFile.DeleteDirectoryAsync(staging, cancellationToken).ConfigureAwait(false);
        if (incoming.Count == 0)
        {
            return;
        }

        IGrouping<string, StoreEnvelope>[] shards = [.. incoming.GroupBy(static e => LockName(e.Fingerprint))];
        DurableFile.CreateDirectory(_locks);
        DurableFile.CreateDirectory(_records);
        DurableFile.CreateDirectory(staging);
        foreach (IGrouping<string, StoreEnvelope> shard in shards)
        {
            _ = Directory.CreateDirectory(Path.Combine(staging, shard.Key));
        }

        HashSet<StoreEnvelope> absent = new(incoming.Where(e => !File.Exists(PathOf(e.Fingerprint))), ReferenceEqualityComparer.Instance);
        DurableFile.WriteNew([.. absent.Select(e => (Path.Combine(staging, LockName(e.Fingerprint), e.Fingerprint.Value + Suffix), EnvelopeJson.Write(e)))], cancellationToken);
        checkpoint("staged");

        // One worker for each shard, because its envelopes share a lock and a folder.
        await Parallel.ForEachAsync(shards, cancellationToken, async (shard, token) =>
        {
            StoreEnvelope[] added;
            using (await DurableFile.LockAsync(Path.Combine(_locks, shard.Key), token).ConfigureAwait(false))
            {
                // Somebody may have written one since.
                added = [.. shard.Where(e => absent.Contains(e) && !File.Exists(PathOf(e.Fingerprint)))];
                await DurableFile.MoveAsync(Path.Combine(staging, shard.Key), Path.Combine(_records, shard.Key), [.. added.Select(static e => e.Fingerprint.Value + Suffix)],
                    complete: added.Length == shard.Count(absent.Contains), token).ConfigureAwait(false);
            }

            checkpoint("importing");
            foreach (StoreEnvelope envelope in shard.Where(e => !added.Contains(e, ReferenceEqualityComparer.Instance)))
            {
                _ = await UpdateAsync(envelope.Fingerprint, local => (StoreEnvelope.Join(local, envelope), true), token).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
        DurableFile.FlushMoves(staging);
        await DurableFile.DeleteDirectoryAsync(staging, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>All stored fingerprints. Interrupted temporary files are not records.</summary>
    public IEnumerable<ValidationFingerprint> Enumerate()
    {
        if (!Directory.Exists(_records))
        {
            yield break;
        }

        foreach (string path in Directory.EnumerateFiles(_records, "*" + Suffix, SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(path);
            if (name.EndsWith(Suffix, StringComparison.Ordinal))
            {
                yield return new ValidationFingerprint(name[..^Suffix.Length]);
            }
        }
    }

    public string PathOf(ValidationFingerprint fingerprint) => Path.Combine(_records, LockName(fingerprint), fingerprint.Value + Suffix);

    /// <summary>The lock that mutations of this fingerprint share with others, and the folder of its envelope.</summary>
    private static string LockName(ValidationFingerprint fingerprint) => fingerprint.Value[..2];

    /// <summary>Null when this store has never been written, or when its metadata was lost.</summary>
    public async Task<string?> ReadGenerationAsync(CancellationToken cancellationToken)
    {
        if (await DurableFile.ReadAsync(_metadata, cancellationToken).ConfigureAwait(false) is not { } bytes)
        {
            return null;
        }

        var json = CanonicalJson.Parse(bytes);
        json.RequireVersion(1, DiagnosticCodes.StoreCorrupt);
        return json.RequiredString("generation", DiagnosticCodes.StoreCorrupt);
    }

    public async Task<string> EnsureGenerationAsync(CancellationToken cancellationToken)
    {
        if (await ReadGenerationAsync(cancellationToken).ConfigureAwait(false) is { } existing)
        {
            return existing;
        }

        DurableFile.CreateDirectory(directory);
        using IDisposable _ = await DurableFile.LockAsync(Path.Combine(directory, "store.lock"), cancellationToken).ConfigureAwait(false);
        if (await ReadGenerationAsync(cancellationToken).ConfigureAwait(false) is { } concurrent)
        {
            return concurrent;
        }

        string generation = NewId();
        byte[] content = CanonicalJson.Serialize(new JsonObject { ["version"] = 1, ["store"] = storeId, ["generation"] = generation });
        await DurableFile.ReplaceAsync(_metadata, content, CancellationToken.None).ConfigureAwait(false);
        return generation;
    }

    /// <summary>Fails when evidence must not be read or written. The Git store uses it to require recovery.</summary>
    protected virtual Task EnsureUsableAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    protected static string NewId() => Guid.CreateVersion7().ToString("D");

    protected static async Task<T> GuardAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new NotaroException(DiagnosticCodes.StoreUnavailable, $"The local store is not accessible: {e.Message}", e);
        }
    }

    private Task<StoreMutationResult> MutateAsync(ValidationFingerprint fingerprint, StoreRevision revision,
        Func<StoreEnvelope, IReadOnlyCollection<string>, (StoreEnvelope, StoreMutationResult)> mutation, CancellationToken cancellationToken)
        => GuardAsync(async () =>
        {
            IReadOnlyCollection<string> observed = RevisionToken.Resolve(storeId, fingerprint, revision);
            await EnsureUsableAsync(cancellationToken).ConfigureAwait(false);
            _ = await EnsureGenerationAsync(cancellationToken).ConfigureAwait(false);
            return await UpdateAsync(fingerprint, state => mutation(state, observed), cancellationToken).ConfigureAwait(false);
        });
}