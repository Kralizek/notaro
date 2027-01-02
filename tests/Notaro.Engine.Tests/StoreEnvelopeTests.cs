using System.Collections.Immutable;
using System.Text;

using Notaro.Storage;

namespace Notaro.Engine.Tests;

public class StoreEnvelopeTests
{
    private static readonly ValidationFingerprint s_key = new(new string('a', 64));
    private int _next;

    [Test]
    public void A_delayed_success_does_not_revive_an_unseen_failure()
    {
        StoreEnvelope empty = StoreEnvelope.Empty(s_key);
        StoreEnvelope a = empty.Remove([], Id()).State, b = empty.Remove([], Id()).State;
        string[] sawOnlyA = [.. a.Events.Keys];
        StoreEnvelope both = StoreEnvelope.Join(a, b);

        (StoreEnvelope late, StoreMutationResult lateResult) = both.Put(Direct(), sawOnlyA, Id());
        (StoreEnvelope fresh, StoreMutationResult freshResult) = both.Put(Direct(), [.. both.Events.Keys], Id());

        Assert.That((late.Current, lateResult), Is.EqualTo(((SelectedRecord?)null, StoreMutationResult.Superseded)));
        Assert.That((fresh.Current is not null, freshResult), Is.EqualTo((true, StoreMutationResult.Applied)));
        Assert.That(StoreEnvelope.Join(fresh, a).Current, Is.EqualTo(fresh.Current));
        Assert.That(fresh.Events, Has.Count.EqualTo(2));
    }

    [Test]
    public void A_stale_removal_always_adds_its_event()
    {
        StoreEnvelope state = StoreEnvelope.Empty(s_key).Remove([], Id()).State;
        state = state.Put(Direct(), [.. state.Events.Keys], Id()).State;

        (StoreEnvelope removed, StoreMutationResult result) = state.Remove([], Id());

        Assert.That((removed.Current, removed.Events.Count, result), Is.EqualTo(((SelectedRecord?)null, 2, StoreMutationResult.Applied)));
    }

    [Test]
    public void Retrying_one_operation_keeps_its_result_and_adds_nothing()
    {
        StoreEnvelope empty = StoreEnvelope.Empty(s_key);
        string id = Id();

        foreach (Func<StoreEnvelope, (StoreEnvelope State, StoreMutationResult Result)> operation in
            (Func<StoreEnvelope, (StoreEnvelope, StoreMutationResult)>[])[s => s.Remove([], id), s => s.Put(Direct(), [], id), s => s.Put(Composition("x"), [], id)])
        {
            (StoreEnvelope once, StoreMutationResult first) = operation(empty);
            (StoreEnvelope twice, StoreMutationResult second) = operation(once);

            Assert.That((first, second), Is.EqualTo((StoreMutationResult.Applied, StoreMutationResult.Applied)));
            Assert.That(EnvelopeJson.Write(twice), Is.EqualTo(EnvelopeJson.Write(once)));
        }
    }

    [Test]
    public void A_direct_record_never_replaces_a_composition_nor_survives_its_retired_claim()
    {
        StoreEnvelope composed = StoreEnvelope.Empty(s_key).Put(Composition("x"), [], Id()).State;
        StoreEnvelope retired = composed.Remove([.. composed.Events.Keys], Id()).State;
        StoreEnvelope direct = StoreEnvelope.Empty(s_key).Put(Direct(), [], Id()).State;

        Assert.That(composed.Put(Direct(), [.. composed.Events.Keys], Id()).Result, Is.EqualTo(StoreMutationResult.Superseded));
        Assert.That(StoreEnvelope.Join(retired, direct).Current, Is.Null);
        Assert.That(StoreEnvelope.Join(composed, direct).Current?.Structure, Is.Not.Null);
    }

    [Test]
    public void Equivalent_concurrent_claims_keep_the_composition()
    {
        StoreEnvelope a = StoreEnvelope.Empty(s_key).Put(Composition("x"), [], Id()).State, b = StoreEnvelope.Empty(s_key).Put(Composition("x"), [], Id()).State;

        StoreEnvelope joined = StoreEnvelope.Join(a, b);

        Assert.That((joined.Events.Count, joined.Current?.Structure), Is.EqualTo((2, a.Current!.Structure)));
    }

    [Test]
    public void Registering_the_current_structure_again_changes_nothing_but_after_a_change_it_is_a_new_claim()
    {
        StoreEnvelope x = StoreEnvelope.Empty(s_key).Put(Composition("x"), [], Id()).State;

        (StoreEnvelope same, StoreMutationResult unchanged) = x.Put(Composition("x"), [], Id());
        StoreEnvelope y = x.Put(Composition("y"), [.. x.Events.Keys], Id()).State;
        (StoreEnvelope stale, StoreMutationResult superseded) = y.Put(Composition("x"), [.. x.Events.Keys], Id());

        Assert.That(same, Is.SameAs(x));
        Assert.That((unchanged, superseded), Is.EqualTo((StoreMutationResult.Unchanged, StoreMutationResult.Superseded)));
        Assert.That((stale.Events.Count, stale.Current), Is.EqualTo((3, (SelectedRecord?)null)));
    }

    [Test]
    public void Three_clones_with_incompatible_structures_leave_no_record_in_any_order()
    {
        // conflicting-structures-across-clones: A registers Y, B copies it; A replaces Y with Z; C independently registers X.
        StoreEnvelope b = StoreEnvelope.Empty(s_key).Put(Composition("y"), [], Id()).State;
        StoreEnvelope a = b.Put(Composition("z"), [.. b.Events.Keys], Id()).State;
        StoreEnvelope c = StoreEnvelope.Empty(s_key).Put(Composition("x"), [], Id()).State;

        foreach (StoreEnvelope[] order in (StoreEnvelope[][])[[a, b, c], [a, c, b], [b, a, c], [b, c, a], [c, a, b], [c, b, a]])
        {
            Assert.That(StoreEnvelope.Join(StoreEnvelope.Join(order[0], order[1]), order[2]).Current, Is.Null);
        }

        StoreEnvelope all = StoreEnvelope.Join(StoreEnvelope.Join(a, b), c);
        Assert.That(all.Put(Composition("x"), [.. all.Events.Keys], Id()).Result, Is.EqualTo(StoreMutationResult.Applied));
    }

    [Test]
    public void One_event_ID_with_two_payloads_is_corruption()
    {
        string id = Id();
        StoreEnvelope a = StoreEnvelope.Empty(s_key).Remove([], id).State, b = StoreEnvelope.Empty(s_key).Put(Composition("x"), [], id).State;

        Assert.That(() => StoreEnvelope.Join(a, b), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.StoreCorrupt));
    }

    [Test]
    public void Observing_an_unknown_event_is_an_error()
        => Assert.That(() => StoreEnvelope.Empty(s_key).Put(Direct(), [Id()], Id()), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.StoreRevisionInvalid));

    [Test]
    public void Envelopes_round_trip_and_damage_is_detected()
    {
        StoreEnvelope state = StoreEnvelope.Empty(s_key).Remove([], Id()).State;
        state = state.Put(Composition("x"), [.. state.Events.Keys], Id()).State;
        byte[] bytes = EnvelopeJson.Write(state);

        Assert.That(EnvelopeJson.Write(EnvelopeJson.Read(bytes, s_key)), Is.EqualTo(bytes));
        string text = Encoding.UTF8.GetString(bytes);
        foreach (string damaged in (string[])[text[..^5], "", text.Replace("invalidation", "other"), text.Replace("\"version\":1}\n", "\"version\":2}\n"),
            text.Replace($"\"selection\":\"{state.Current!.Selection}", $"\"selection\":\"{Id()}"), text.Replace("\"events\"", "\"evens\""),
            text.Replace(state.Current.Selection, Guid.NewGuid().ToString("D")),
            text.Replace(state.Current.Selection, state.Current.Selection[..19] + "0" + state.Current.Selection[20..])])
        {
            Assert.That(damaged, Is.Not.EqualTo(text));
            Assert.That(() => EnvelopeJson.Read(Encoding.UTF8.GetBytes(damaged), s_key), Throws.TypeOf<NotaroException>(), damaged);
        }

        Assert.That(() => EnvelopeJson.Read(bytes, new ValidationFingerprint(new string('b', 64))), Throws.TypeOf<NotaroException>());
    }

    [Test]
    public void Revisions_are_bound_to_their_store_and_fingerprint()
    {
        StoreEnvelope state = StoreEnvelope.Empty(s_key).Remove([], Id()).State;
        StoreRevision revision = RevisionToken.Issue("store", state);

        Assert.That(RevisionToken.Resolve("store", s_key, revision), Is.EqualTo(state.Events.Keys));
        Assert.That(() => RevisionToken.Resolve("other", s_key, revision), Throws.TypeOf<NotaroException>());
        Assert.That(() => RevisionToken.Resolve("store", new ValidationFingerprint(new string('b', 64)), revision), Throws.TypeOf<NotaroException>());
        Assert.That(() => RevisionToken.Resolve("store", s_key, new StoreRevision("%%")), Throws.TypeOf<NotaroException>());
        Assert.That(() => RevisionToken.Resolve("store", s_key, new StoreRevision("")), Throws.TypeOf<NotaroException>());
    }

    private string Id() => $"00000000-0000-7000-8000-{++_next:D12}";

    internal static Attestation Direct() => new()
    {
        Validation = new ValidationIdentity("v"),
        Fingerprint = s_key,
        Attester = "a",
        ExecutedAt = DateTimeOffset.UnixEpoch,
        Providers = ImmutableSortedDictionary<string, ProviderProvenance>.Empty,
    };

    private static CompositeValidation Composition(string part) => new()
    {
        Validation = new ValidationIdentity("v"),
        Fingerprint = s_key,
        Parts = [new ValidationPart(new ValidationIdentity(part), null, PortablePath.Root, true)],
    };
}