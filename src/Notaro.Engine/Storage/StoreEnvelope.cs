using System.Collections.Immutable;

namespace Notaro.Storage;

/// <summary>A permanent fact about one fingerprint: an invalidation, or the claim of one composition's structure.</summary>
/// <param name="Structure">The structure digest of a claim, null for an invalidation.</param>
internal sealed record StoreEvent(string Id, string? Structure);

/// <param name="Selection">Orders equivalent candidates deterministically. For a composition it is also the ID of its claim.</param>
internal sealed record SelectedRecord(string Selection, ValidationRecord Record)
{
    public string? Structure => Record is CompositeValidation c ? c.StructureDigest : null;
}

/// <summary>
/// The state of one fingerprint. Events are only ever added. A record is present only while it has observed every event,
/// except claims of its own structure, so what it observed does not need to be stored. See docs/design/store-state.md.
/// </summary>
internal sealed record StoreEnvelope(ValidationFingerprint Fingerprint, ImmutableSortedDictionary<string, StoreEvent> Events, SelectedRecord? Current)
{
    public static StoreEnvelope Empty(ValidationFingerprint fingerprint)
        => new(fingerprint, ImmutableSortedDictionary.Create<string, StoreEvent>(StringComparer.Ordinal), null);

    /// <summary>Commutative, associative and idempotent.</summary>
    public static StoreEnvelope Join(StoreEnvelope a, StoreEnvelope b)
    {
        if (a.Fingerprint != b.Fingerprint)
        {
            throw Corrupt("Two different fingerprints cannot be joined.");
        }

        ImmutableSortedDictionary<string, StoreEvent> events = a.Events;
        foreach (StoreEvent e in b.Events.Values)
        {
            events = events.TryGetValue(e.Id, out StoreEvent? known)
                ? known == e ? events : throw Corrupt("The same event ID has two different payloads.")
                : events.Add(e.Id, e);
        }

        SelectedRecord? fromA = Survives(a.Current, a.Events, b.Events) ? a.Current : null;
        SelectedRecord? fromB = Survives(b.Current, b.Events, a.Events) ? b.Current : null;
        return new StoreEnvelope(a.Fingerprint, events, Select(fromA, fromB));
    }

    public (StoreEnvelope State, StoreMutationResult Result) Put(ValidationRecord record, IReadOnlyCollection<string> observed, string operationId)
    {
        if (record.Fingerprint != Fingerprint)
        {
            throw Corrupt("A record was stored under a different fingerprint.");
        }

        var candidate = new SelectedRecord(operationId, record);
        StoreEnvelope seen = Observed(observed);
        if (candidate.Structure is not { } structure)
        {
            if (Current?.Structure is not null)
            {
                return (this, StoreMutationResult.Superseded);
            }

            StoreEnvelope joined = Join(this, seen with { Current = candidate });
            return (joined, joined.Current?.Selection == operationId ? StoreMutationResult.Applied : StoreMutationResult.Superseded);
        }

        if (Current?.Structure == structure && !Events.ContainsKey(operationId))
        {
            return (this, StoreMutationResult.Unchanged);
        }

        // The claim is recorded even when the candidate loses, because it must keep blocking incompatible records.
        StoreEnvelope claimed = Join(this, seen with { Events = seen.Events.SetItem(operationId, new StoreEvent(operationId, structure)), Current = candidate });
        return (claimed, claimed.Current?.Selection == operationId ? StoreMutationResult.Applied : StoreMutationResult.Superseded);
    }

    public (StoreEnvelope State, StoreMutationResult Result) Remove(IReadOnlyCollection<string> observed, string operationId)
    {
        StoreEnvelope seen = Observed(observed);
        return (Join(this, seen with { Events = seen.Events.SetItem(operationId, new StoreEvent(operationId, null)) }), StoreMutationResult.Applied);
    }

    /// <summary>What a caller saw. Events are permanent, so an unknown ID can only come from another store or from data loss.</summary>
    private StoreEnvelope Observed(IReadOnlyCollection<string> ids)
    {
        StoreEnvelope seen = Empty(Fingerprint);
        return seen with
        {
            Events = seen.Events.AddRange(ids.Select(id => Events.TryGetValue(id, out StoreEvent? e)
                ? KeyValuePair.Create(id, e)
                : throw new NotaroException(DiagnosticCodes.StoreRevisionInvalid, "The store revision refers to an event that the store does not have."))),
        };
    }

    private static bool Survives(SelectedRecord? record, ImmutableSortedDictionary<string, StoreEvent> own, ImmutableSortedDictionary<string, StoreEvent> other)
        => record is not null && other.Values.All(e => own.ContainsKey(e.Id) || (e.Structure is not null && e.Structure == record.Structure));

    private static SelectedRecord? Select(SelectedRecord? a, SelectedRecord? b)
    {
        if (a is null || b is null)
        {
            return a ?? b;
        }

        // Incompatible records can never both have seen each other's claims.
        return a.Structure != b.Structure
            ? throw Corrupt("Two incompatible records claim to have observed the same events.")
            : string.CompareOrdinal(a.Selection, b.Selection) >= 0 ? a : b;
    }

    private static NotaroException Corrupt(string message) => new(DiagnosticCodes.StoreCorrupt, message);
}