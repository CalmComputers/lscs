using Lightspeed.Organizer;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>
/// The ranker against a reference written straight from its formulas
/// (the knowledge base's projects/organizer.md, section 4, and the
/// ranker's own summary): every item scored, dense ranks over all of
/// them, fused, sorted whole. The ranker keeps scores, follows the
/// store's changes rather than starting again, ranks only touched items,
/// lays concepts and vectors out flat, and scans on several threads; none
/// of that may change a single place in the list.
/// </summary>
public sealed class OrganizerRankerTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 10, 28, 10, 0, 0);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now);
    private const int Dimensions = 16;

    private static readonly string[] Words =
        ["physics", "lecture", "milk", "buy", "exam", "doctor", "dentist", "cs201", "travel", "book", "flights", "notes", "chem", "lab", "phone", "mum"];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lightspeed-ranker-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private SystemStore Store() => SystemStore.Open(Path.Combine(_folder, "test" + SystemStore.Extension));

    /// <summary>Wide enough that a fair share of pairs clear the noise
    /// floor.</summary>
    private static float Similarity(float cosine) => Math.Max(0, (cosine - 0.1f) / 0.9f);

    private static (sbyte[] Vector, float Scale) VectorOf(string text)
    {
        var random = new Random(text.GetHashCode(StringComparison.Ordinal));
        var v = new float[Dimensions];
        for (var i = 0; i < v.Length; i++)
            v[i] = (float)(random.NextDouble() * 2 - 1);
        var norm = MathF.Sqrt(v.Sum(x => x * x));
        return Vectors.Quantize(v.Select(x => x / norm).ToArray());
    }

    private static string Text(Random random) =>
        string.Join(' ', Enumerable.Range(0, 1 + random.Next(2)).Select(_ => Words[random.Next(Words.Length)]));

    private static Item NewItem(Random random, long touched)
    {
        var item = new Item
        {
            Concepts = Enumerable.Range(0, 1 + random.Next(3)).Select(_ => new ItemConcept { Text = Text(random) }).ToList(),
            Priority = (Priority)random.Next(4),
            Created = Now.AddMinutes(-touched),
            Touched = Now.AddMinutes(-touched),
            Schedule = random.Next(3) == 0
                ? new Schedule { Date = Today.AddDays(random.Next(-3, 4)), Time = random.Next(2) == 0 ? new TimeOnly(9, 0) : null }
                : Schedule.None,
        };
        foreach (var concept in item.Concepts)
            if (random.Next(5) > 0)
                (concept.Vector, concept.Scale) = VectorOf(concept.Text);
        return item;
    }

    private static Query RandomQuery(Random random, Meta[] filters)
    {
        var content = new List<QueryConcept>();
        for (var k = random.Next(4); k > 0; k--)
        {
            var text = Text(random);
            // A word cut short, as one being typed.
            if (random.Next(3) == 0)
                text = text[..(1 + random.Next(text.Length))].Trim();
            var weight = k == 1 ? 1 : (float)(0.1 + random.NextDouble() * 0.9);
            var (vector, scale) = VectorOf(text);
            content.Add(random.Next(4) == 0 ? new QueryConcept(text, weight) : new QueryConcept(text, weight, vector, scale));
        }
        var chosen = filters.Where(_ => random.Next(4) == 0).ToList();
        return new Query(content, chosen);
    }

    [Fact]
    public void FollowingChangesRanksAsStartingAgain()
    {
        var random = new Random(5);
        using var store = Store();
        var clock = 0L;
        store.Add(Enumerable.Range(0, 150).Select(_ => NewItem(random, clock++)).ToList());
        var vectors = 0L;
        Meta[] filters = [new() { Priority = Priority.High }, new() { Archived = true }, new() { Overdue = true }];
        // The same few queries across every step, each with a ranker of
        // its own, as the sort list asks while the user types: what the
        // ranker kept and followed is what is being checked. Then a new
        // query each step, on a ranker of its own, that keeps changing
        // filters.
        var standing = Enumerable.Range(0, 6).Select(_ => (Query: RandomQuery(random, filters), Ranker: new Ranker())).ToList();
        var roaming = new Ranker();

        for (var step = 0; step < 300; step++)
        {
            var items = store.Items;
            var item = items[random.Next(items.Count)];
            switch (random.Next(8))
            {
                case 0:
                    store.Add(NewItem(random, clock++));
                    break;
                case 1:
                    // The item view: new concepts beside kept ones.
                    item.Concepts = [.. item.Concepts.Take(1), new ItemConcept { Text = Text(random) }];
                    item.Touched = Now.AddMinutes(clock++);
                    store.Update(item);
                    break;
                case 2:
                    item.Archived = item.Archived is null ? Now.AddMinutes(clock++) : null;
                    store.Update(item);
                    break;
                case 3:
                    store.Delete(item);
                    break;
                case 4:
                    item.Touched = Now.AddMinutes(clock++);
                    store.Update(item);
                    break;
                case 5:
                    item.Priority = (Priority)random.Next(4);
                    item.Schedule = new Schedule { Date = Today.AddDays(random.Next(-3, 4)) };
                    store.Update(item);
                    break;
                case 6:
                    // A vector landing on a concept already stored.
                    if (item.Concepts.FirstOrDefault(c => c.Vector is null) is { } bare)
                    {
                        (bare.Vector, bare.Scale) = VectorOf(bare.Text);
                        vectors++;
                    }
                    break;
                default:
                    break;
            }
            foreach (var (query, ranker) in standing.Append((RandomQuery(random, filters), roaming)))
                foreach (var cap in new[] { 10, 0 })
                    Assert.Equal(
                        Reference(store.Items, query, cap).Select(i => i.Id),
                        ranker.Rank(store, query, Now, cap, Similarity, vectors).Select(i => i.Id));
        }
    }

    [Fact]
    public void ALargeSystemScannedOnManyThreadsRanksAsTheReference()
    {
        var random = new Random(9);
        using var store = Store();
        store.Add(Enumerable.Range(0, 6000).Select(i => NewItem(random, i)).ToList());
        var ranker = new Ranker();
        for (var k = 0; k < 20; k++)
        {
            var query = RandomQuery(random, []);
            Assert.Equal(
                Reference(store.Items, query, 200).Select(i => i.Id),
                ranker.Rank(store, query, Now, 200, Similarity, 0).Select(i => i.Id));
        }
    }

    // ── The reference ──

    private const double Floor = 0.01;

    private static List<Item> Reference(IReadOnlyList<Item> items, Query query, int cap)
    {
        var candidates = items
            .Where(i => (i.Archived is not null) == query.Archived && query.Filters.All(f => Passes(i, f)))
            .ToList();
        IComparer<Item> agenda = query.Archived ? ArchiveOrder : AgendaOrder;
        if (query.Content.Count == 0)
            return Cap(candidates.Order(agenda).ToList(), cap);

        var meaningConcepts = query.Content.Where(q => q.Vector is not null).ToList();
        var lexical = candidates.Select(item => PowerMean(query.Content, q => Letters(q, item))).ToArray();
        var meaning = candidates.Select(item => meaningConcepts.Count == 0
            ? 0
            : PowerMean(meaningConcepts, q => Letters(q, item) >= 1 ? 1 : Meaning(q, item))).ToArray();
        var lexicalRank = DenseRanks(lexical);
        var meaningRank = DenseRanks(meaning);
        var fused = candidates.Select((_, i) => 1.0 / (60 + lexicalRank[i]) + 1.0 / (60 + meaningRank[i])).ToArray();
        var order = Enumerable.Range(0, candidates.Count).ToList();
        order.Sort((a, b) =>
        {
            var c = fused[b].CompareTo(fused[a]);
            return c != 0 ? c : agenda.Compare(candidates[a], candidates[b]);
        });
        return Cap(order.Select(i => candidates[i]).ToList(), cap);
    }

    private static List<Item> Cap(List<Item> items, int cap) => cap > 0 ? items.Take(cap).ToList() : items;

    private static int[] DenseRanks(double[] scores)
    {
        var distinct = scores.Distinct().OrderByDescending(s => s).ToList();
        return scores.Select(s => distinct.IndexOf(s) + 1).ToArray();
    }

    /// <summary>The weighted power mean with p = 1/2.</summary>
    private static double PowerMean(IReadOnlyList<QueryConcept> concepts, Func<QueryConcept, double> score)
    {
        double sum = 0, weights = 0;
        foreach (var q in concepts)
        {
            sum += q.Weight * Math.Sqrt(Math.Max(Floor, score(q)));
            weights += q.Weight;
        }
        var mean = sum / weights;
        return mean * mean;
    }

    private static double Meaning(QueryConcept q, Item item)
    {
        var best = 0.0;
        foreach (var c in item.Concepts)
            if (c.Vector is { } v)
                best = Math.Max(best, Similarity(Vectors.Cosine(q.Vector!, q.Scale, v, c.Scale)));
        return best < Ranker.Noise ? 0 : best;
    }

    private static readonly char[] Separators = [' ', '\t', '-', '/', '.', ',', '(', ')', '"', ':', ';', '!', '?'];

    /// <summary>Letter triples as the ranker's summary states them:
    /// typeahead scores one, a phrase found whole scores one, otherwise
    /// how much of the query the concept holds.</summary>
    private static double Letters(QueryConcept q, Item item)
    {
        var text = q.Text.ToLowerInvariant().Trim();
        var query = Trigrams.Of(q.Text).ToHashSet();
        var best = 0.0;
        foreach (var c in item.Concepts)
        {
            var lower = c.Text.ToLowerInvariant();
            var words = lower.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
            double score;
            if (text.Contains(' ') ? lower.Contains(text, StringComparison.Ordinal)
                : text.Length > 0 && words.Any(w => w.StartsWith(text, StringComparison.Ordinal)))
                score = 1;
            else if (query.Count == 0)
                score = 0;
            else
            {
                var concept = Trigrams.Of(c.Text);
                var shared = concept.Count(query.Contains);
                var containment = (double)shared / query.Count;
                var dice = 2.0 * shared / (query.Count + concept.Length);
                score = 0.9 * containment + 0.1 * dice;
            }
            best = Math.Max(best, score);
        }
        return best;
    }

    private static bool Passes(Item item, Meta f) =>
        (f.Priority is not { } p || item.Priority == p)
        && (!f.Overdue || item.Schedule.Date is { } due && due < Today);

    private static int Group(Item item) => item.Schedule.Date switch
    {
        null => 3,
        { } d when d < Today => 0,
        { } d when d == Today => 1,
        _ => 2,
    };

    private static readonly IComparer<Item> AgendaOrder = Comparer<Item>.Create((a, b) =>
    {
        var c = Group(a).CompareTo(Group(b));
        if (c != 0)
            return c;
        if (Group(a) < 3)
        {
            c = Nullable.Compare(a.Schedule.Due, b.Schedule.Due);
            if (c != 0)
                return c;
            c = b.Priority.CompareTo(a.Priority);
            if (c != 0)
                return c;
        }
        c = b.Touched.CompareTo(a.Touched);
        return c != 0 ? c : b.Id.CompareTo(a.Id);
    });

    private static readonly IComparer<Item> ArchiveOrder = Comparer<Item>.Create((a, b) =>
    {
        var c = Nullable.Compare(b.Archived, a.Archived);
        return c != 0 ? c : b.Id.CompareTo(a.Id);
    });
}
