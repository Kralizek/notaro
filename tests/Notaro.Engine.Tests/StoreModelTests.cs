using System.Collections.Immutable;

using Notaro.Storage;

namespace Notaro.Engine.Tests;

/// <summary>
/// Compares the store algebra with an independent oracle over whole histories (store-state-model). The oracle never looks at an envelope: it
/// evaluates the agreed rules on the operations each clone has received. Ported from the spike in PR #6.
/// </summary>
[Parallelizable(ParallelScope.All)]
public class StoreModelTests
{
    private const int Pass = 0, Fail = 1, Comp = 2;
    private static readonly ValidationFingerprint s_key = new(new string('a', 64));
    private static readonly ImmutableArray<CompositeValidation> s_structures = [.. "XYZ".Select(Structure)];

    private sealed record Op(int Id, int Kind, int Structure, ImmutableHashSet<int> Seen);

    private abstract record Step;
    private sealed record Start(int At, int Slot) : Step;
    private sealed record End(int Slot, int Kind, int Structure) : Step;
    private sealed record Repeat(int Slot) : Step;
    private sealed record Sync(int To, int From) : Step;

    private delegate StoreEnvelope Join(StoreEnvelope a, StoreEnvelope b);

    [Test]
    public void Random_histories_match_the_oracle([Range(0, 9)] int chunk)
    {
        Parallel.For(chunk * 10_000, (chunk + 1) * 10_000, seed =>
        {
            (List<Step> steps, int[] ids, int clones) = RandomHistory(seed);
            if (Judge(steps, ids, clones, StoreEnvelope.Join) is { } problem)
            {
                Assert.Fail($"seed {seed}: {problem}: {string.Join("; ", steps)}");
            }
        });
    }

    [Test]
    public void All_short_histories_of_two_clones_match_the_oracle()
    {
        int count = 0;
        for (int length = 1; length <= 4; length++)
        {
            Parallel.ForEach(ShortHistories(length), history =>
            {
                (List<Step> steps, int operations) = history;
                foreach (int[] ids in (int[][])[[.. Enumerable.Range(1, operations)], [.. Enumerable.Range(1, operations).Reverse()]])
                {
                    Interlocked.Increment(ref count);
                    if (Judge(steps, ids, 2, StoreEnvelope.Join) is { } problem)
                    {
                        Assert.Fail($"{problem}: {string.Join("; ", steps)}");
                    }
                }
            });
        }

        Assert.That(count, Is.EqualTo(42_668));
    }

    [Test]
    public void The_oracle_detects_a_join_that_ignores_unseen_events()
    {
        // Control: last writer wins, the design that was rejected.
        static StoreEnvelope LastWriterWins(StoreEnvelope a, StoreEnvelope b)
        {
            StoreEnvelope joined = StoreEnvelope.Join(a with { Current = null }, b with { Current = null });
            return joined with { Current = string.CompareOrdinal(a.Current?.Selection, b.Current?.Selection) >= 0 ? a.Current : b.Current };
        }

        int wrong = Enumerable.Range(0, 2_000).Count(seed =>
        {
            (List<Step> steps, int[] ids, int clones) = RandomHistory(seed);
            return Judge(steps, ids, clones, LastWriterWins) is not null;
        });

        Assert.That(wrong, Is.GreaterThan(100));
    }

    private static string? Judge(List<Step> steps, int[] ids, int clones, Join join)
    {
        var ops = new Dictionary<int, Op>();
        ImmutableHashSet<int>[] known = [.. Enumerable.Repeat(ImmutableHashSet<int>.Empty, clones)];
        StoreEnvelope[] states = [.. Enumerable.Repeat(StoreEnvelope.Empty(s_key), clones)];
        var open = new Dictionary<int, (int Clone, ImmutableHashSet<int> Seen, string[] Token)>();
        var done = new Dictionary<int, (int Clone, Op Op, string[] Token)>();
        int next = 0;
        foreach (Step step in steps)
        {
            int clone;
            switch (step)
            {
                case Start s:
                    open[s.Slot] = (s.At, known[s.At], [.. states[s.At].Events.Keys]);
                    continue;
                case End e:
                    (clone, ImmutableHashSet<int> seen, string[] token) = open[e.Slot];
                    var op = new Op(ids[next++], e.Kind, e.Structure, seen);
                    done[e.Slot] = (clone, op, token);
                    Apply(clone, op, token);
                    break;
                case Repeat r:
                    (clone, Op again, string[] old) = done[r.Slot];
                    Apply(clone, again, old);
                    break;
                case Sync y:
                    clone = y.To;
                    states[clone] = join(states[clone], states[y.From]);
                    known[clone] = known[clone].Union(known[y.From]);
                    break;
                default:
                    throw new InvalidOperationException();
            }

            if (Verdict(states[clone]) != Oracle(known[clone], ops))
            {
                return $"clone {clone} is wrong after '{step}'";
            }
        }

        ImmutableHashSet<int> all = known.Aggregate(static (a, b) => a.Union(b));
        int truth = Oracle(all, ops);
        StoreEnvelope? expected = null;
        foreach (int[] order in Permutations(clones))
        {
            StoreEnvelope left = order.Skip(1).Aggregate(states[order[0]], (a, k) => join(a, states[k]));
            StoreEnvelope right = join(states[order[0]], order.Skip(2).Aggregate(states[order[1]], (a, k) => join(a, states[k])));
            foreach (StoreEnvelope merged in (StoreEnvelope[])[left, right, join(left, states[order[0]]), join(left, left)])
            {
                expected ??= merged;
                if (Verdict(merged) != truth || merged.Current != expected.Current || !merged.Events.SequenceEqual(expected.Events))
                {
                    return $"merge order {string.Join(',', order)} changes the result";
                }
            }
        }

        return null;

        void Apply(int clone, Op op, string[] token)
        {
            int before = Oracle(known[clone], ops);
            string id = Id(op.Id);
            states[clone] = op.Kind switch
            {
                Fail => states[clone].Remove(token, id).State,
                Pass => states[clone].Put(Direct(op.Id), token, id).State,
                _ => states[clone].Put(s_structures[op.Structure], token, id).State,
            };
            // Registering the structure that is already current is a no-op, not an event.
            if (!ops.ContainsKey(op.Id) && !(op.Kind == Comp && before == 2 + op.Structure))
            {
                ops[op.Id] = op;
                known[clone] = known[clone].Add(op.Id);
            }
        }
    }

    /// <summary>0 is a miss, 1 a direct record, 2+n composition n.</summary>
    private static int Oracle(IReadOnlySet<int> known, Dictionary<int, Op> ops)
    {
        int[] good = [.. known.Where(id => Eligible(ops[id], known, ops)).Select(id => ops[id].Kind == Comp ? 2 + ops[id].Structure : 1).Distinct()];
        return good.Length == 0 ? 0 : good.Max();
    }

    private static bool Eligible(Op op, IReadOnlySet<int> known, Dictionary<int, Op> ops)
    {
        if (op.Kind == Fail)
        {
            return false;
        }

        foreach (int id in known)
        {
            Op other = ops[id];
            bool blocks = other.Kind == Fail || (other.Kind == Comp && !(op.Kind == Comp && op.Structure == other.Structure));
            if (blocks && id != op.Id && !op.Seen.Contains(id))
            {
                return false;
            }
        }

        // A direct record is void when it had observed a composition that was still eligible.
        return op.Kind == Comp || Oracle(op.Seen, ops) < 2;
    }

    private static int Verdict(StoreEnvelope state) => state.Current is not { } current ? 0 : current.Structure is not { } digest ? 1
        : 2 + s_structures.IndexOf(s_structures.First(s => s.StructureDigest == digest));

    private static string Id(int id) => $"00000000-0000-7000-8000-{id:D12}";

    private static Attestation Direct(int id) => new()
    {
        Validation = new ValidationIdentity("model"),
        Fingerprint = s_key,
        Attester = $"writer-{id}",
        ExecutedAt = DateTimeOffset.UnixEpoch,
        Providers = ImmutableSortedDictionary<string, ProviderProvenance>.Empty,
    };

    private static CompositeValidation Structure(char name) => new()
    {
        Validation = new ValidationIdentity("model"),
        Fingerprint = s_key,
        Parts = [new ValidationPart(new ValidationIdentity(name.ToString()), null, PortablePath.Root, true)],
    };

    private static (List<Step> Steps, int[] Ids, int Clones) RandomHistory(int seed)
    {
        var random = new Random(seed);
        int clones = random.Next(2, 5), slots = 0;
        var steps = new List<Step>();
        var open = new List<int>();
        var finished = new List<int>();
        for (int n = random.Next(4, 19); n > 0; n--)
        {
            double x = random.NextDouble();
            if (x < .35 && open.Count < 3)
            {
                open.Add(slots);
                steps.Add(new Start(random.Next(clones), slots++));
            }
            else if (x < .7 && open.Count > 0)
            {
                int slot = open[random.Next(open.Count)];
                open.Remove(slot);
                finished.Add(slot);
                steps.Add(new End(slot, Math.Min(random.Next(4), Comp), random.Next(3)));
            }
            else if (x < .75 && finished.Count > 0)
            {
                steps.Add(new Repeat(finished[random.Next(finished.Count)]));
            }
            else
            {
                int to = random.Next(clones);
                steps.Add(new Sync(to, (to + random.Next(1, clones)) % clones));
            }
        }

        // Random IDs are clock skew: their order says nothing about causality.
        int[] ids = [.. Enumerable.Range(1, 999)];
        random.Shuffle(ids);
        return (steps, ids[..(slots + 1)], clones);
    }

    private static IEnumerable<(List<Step>, int)> ShortHistories(int length)
    {
        (string Name, int Clone, int Kind, int Structure)[] actions =
        [
            .. from c in (int[])[0, 1] from k in ((int, int)[])[(Pass, 0), (Fail, 0), (Comp, 0), (Comp, 1)] select ("run", c, k.Item1, k.Item2),
            ("open", 0, 0, 0), ("open", 1, 0, 0),
            .. from c in (int[])[0, 1] from k in ((int, int)[])[(Pass, 0), (Fail, 0), (Comp, 0)] select ("close", c, k.Item1, k.Item2),
            ("sync", 0, 0, 0), ("sync", 1, 0, 0),
        ];
        return Walk([], []).Select(Expand);

        IEnumerable<ImmutableList<(string Name, int Clone, int Kind, int Structure)>> Walk(
            ImmutableList<(string Name, int Clone, int Kind, int Structure)> prefix, ImmutableHashSet<int> opened)
        {
            if (prefix.Count == length)
            {
                yield return prefix;
                yield break;
            }

            foreach (var action in actions)
            {
                if ((action.Name == "open" && opened.Contains(action.Clone)) || (action.Name == "close" && !opened.Contains(action.Clone))
                    || (action.Name == "sync" && (prefix.Count == 0 || prefix[^1] == action)))
                {
                    continue;
                }

                ImmutableHashSet<int> now = action.Name switch { "open" => opened.Add(action.Clone), "close" => opened.Remove(action.Clone), _ => opened };
                foreach (var history in Walk(prefix.Add(action), now))
                {
                    yield return history;
                }
            }
        }

        static (List<Step>, int) Expand(ImmutableList<(string Name, int Clone, int Kind, int Structure)> history)
        {
            var steps = new List<Step>();
            var current = new Dictionary<int, int>();
            int slots = 0;
            foreach ((string name, int clone, int kind, int structure) in history)
            {
                switch (name)
                {
                    case "run":
                        steps.AddRange([new Start(clone, slots), new End(slots++, kind, structure)]);
                        break;
                    case "open":
                        steps.Add(new Start(clone, slots));
                        current[clone] = slots++;
                        break;
                    case "close":
                        steps.Add(new End(current[clone], kind, structure));
                        break;
                    default:
                        steps.Add(new Sync(clone, 1 - clone));
                        break;
                }
            }

            return (steps, slots);
        }
    }

    private static IEnumerable<int[]> Permutations(int count) => count == 1 ? [[0]]
        : from rest in Permutations(count - 1) from i in Enumerable.Range(0, count) select (int[])[.. rest[..i], count - 1, .. rest[i..]];
}