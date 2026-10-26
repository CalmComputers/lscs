namespace Lightspeed.Organizer;

/// <summary>One concept the user is thinking about: its text, its
/// weight (one when typed, halving with age), and its vector when it
/// has one.</summary>
public sealed record QueryConcept(string Text, float Weight, sbyte[]? Vector = null, float Scale = 0);

/// <summary>What the sort list asks: content concepts to rank by, and
/// the metadata concepts that filter (the knowledge base's
/// projects/organizer.md, section 4.5).</summary>
public sealed record Query(IReadOnlyList<QueryConcept> Content, IReadOnlyList<Meta> Filters)
{
    public static readonly Query Empty = new([], []);

    public bool Archived => Filters.Any(f => f.Archived);
}

/// <summary>
/// Ranking items against what the user is thinking about. Each query
/// concept finds its best match among an item's concepts, and the
/// matches are combined by a weighted power mean,
///
///     s_q        = max over the item's concepts c of sim(q, c)
///     score(item) = ( sum of w_q * s_q ^ p  /  sum of w_q ) ^ (1 / p)
///
/// with p below 1, which behaves like a soft AND: an item about both
/// concepts outranks one very much about only one of them. It is done
/// twice, once with the model's similarity and once with letter
/// triples, which catch what a small model misses ("CS201") and
/// misspellings; the two rankings are fused by reciprocal rank,
///
///     fused(item) = 1 / (60 + rank_meaning) + 1 / (60 + rank_letters)
///
/// which needs no calibration between their scales. Two rules keep
/// the meaning half honest while a word is half typed, when its vector
/// is mostly noise ("doct" sits nearest "CS201 coursework" under bge):
/// a concept the letters find outright, as the start of one of the
/// item's words, is a full meaning match too, so meaning never outvotes
/// typeahead; and a similarity under <see cref="Noise"/> counts as
/// none, so noise does not reorder what the concept does not touch.
/// Ties, and every
/// item when nothing is asked, fall into agenda order: overdue, today,
/// upcoming, then the undated by when they were last touched (section
/// 4 of the notes).
/// </summary>
public static class Ranker
{
    public const double Exponent = 0.5;
    private const double Floor = 0.01;
    private const int FusionK = 60;

    /// <summary>A similarity (after the model's baseline) below this is
    /// noise. Measured by <c>EmbeddingServiceTests.FragmentsTable</c>
    /// (26 October 2026): fragments reach 0.1 to 0.27 against unrelated
    /// texts, whole words' true matches 0.22 to 0.47, under both
    /// models.</summary>
    public const double Noise = 0.15;

    /// <summary>The items to show, best first, at most
    /// <paramref name="cap"/>. <paramref name="similarity"/> turns a
    /// cosine into a similarity for the model the vectors came from.</summary>
    public static List<Item> Rank(IReadOnlyList<Item> items, Query query, DateTime now, int cap,
        Func<float, float> similarity)
    {
        var today = DateOnly.FromDateTime(now);
        var candidates = new List<Item>();
        foreach (var item in items)
            if ((item.Archived is not null) == query.Archived && Passes(item, query.Filters, today))
                candidates.Add(item);

        var agenda = query.Archived ? ArchiveOrder : AgendaOrder(today);
        if (query.Content.Count == 0)
        {
            candidates.Sort(agenda);
            return Cap(candidates, cap);
        }

        var grams = query.Content.Select(q => Trigrams.Of(q.Text)).ToList();
        var meaningConcepts = query.Content.Where(q => q.Vector is not null).ToList();
        var meaningGrams = query.Content.Select((q, k) => (q, k)).Where(x => x.q.Vector is not null)
            .Select(x => grams[x.k]).ToList();
        var lexical = new double[candidates.Count];
        var meaning = new double[candidates.Count];
        for (var i = 0; i < candidates.Count; i++)
        {
            lexical[i] = PowerMean(query.Content, (q, k) => Letters(q, grams[k], candidates[i]));
            meaning[i] = meaningConcepts.Count == 0 ? 0 : PowerMean(meaningConcepts, (q, k) =>
                    Letters(q, meaningGrams[k], candidates[i]) >= 1 ? 1 : Meaning(q, candidates[i], similarity));
        }
        var lexicalRank = Ranks(lexical);
        var meaningRank = Ranks(meaning);
        var fused = new double[candidates.Count];
        for (var i = 0; i < candidates.Count; i++)
            fused[i] = 1.0 / (FusionK + lexicalRank[i]) + 1.0 / (FusionK + meaningRank[i]);

        var order = Enumerable.Range(0, candidates.Count).ToArray();
        Array.Sort(order, (a, b) =>
        {
            var c = fused[b].CompareTo(fused[a]);
            return c != 0 ? c : agenda.Compare(candidates[a], candidates[b]);
        });
        return Cap(order.Select(i => candidates[i]).ToList(), cap);
    }

    private static List<Item> Cap(List<Item> items, int cap)
    {
        if (cap > 0 && items.Count > cap)
            items.RemoveRange(cap, items.Count - cap);
        return items;
    }

    /// <summary>Dense ranks from one, best first: equal scores share a
    /// rank, so the items no concept touches are tied at the bottom and
    /// left to the agenda.</summary>
    private static int[] Ranks(double[] scores)
    {
        var distinct = scores.Distinct().OrderByDescending(s => s).ToList();
        var rankOf = new Dictionary<double, int>();
        for (var i = 0; i < distinct.Count; i++)
            rankOf[distinct[i]] = i + 1;
        return scores.Select(s => rankOf[s]).ToArray();
    }

    private static double PowerMean(IReadOnlyList<QueryConcept> concepts, Func<QueryConcept, int, double> score)
    {
        double sum = 0, weights = 0;
        for (var k = 0; k < concepts.Count; k++)
        {
            var q = concepts[k];
            var s = Math.Max(Floor, score(q, k));
            sum += q.Weight * Math.Pow(s, Exponent);
            weights += q.Weight;
        }
        return weights == 0 ? 0 : Math.Pow(sum / weights, 1 / Exponent);
    }

    private static double Meaning(QueryConcept q, Item item, Func<float, float> similarity)
    {
        var best = 0.0;
        foreach (var c in item.Concepts)
            if (c.Vector is { } v)
                best = Math.Max(best, similarity(Vectors.Cosine(q.Vector!, q.Scale, v, c.Scale)));
        return best < Noise ? 0 : best;
    }

    private static double Letters(QueryConcept q, HashSet<int> query, Item item)
    {
        var best = 0.0;
        foreach (var c in item.Concepts)
            best = Math.Max(best, Trigrams.Score(q.Text, query, c.Text, Trigrams.Cached(c)));
        return best;
    }

    // ── Filters ──

    private static bool Passes(Item item, IReadOnlyList<Meta> filters, DateOnly today)
    {
        foreach (var f in filters)
        {
            if (f.Priority is { } priority && item.Priority != priority)
                return false;
            if (f.Overdue && !(item.Schedule.Date is { } due && due < today))
                return false;
            if (f.Date is { } date && !Occurs(item, date, date.AddDays(1)))
                return false;
            if (f.Range is { } range && !Occurs(item, range.From, range.To))
                return false;
        }
        return true;
    }

    /// <summary>Whether the item falls on a day in [from, to): its date,
    /// or for a recurring item any occurrence from its date on.</summary>
    public static bool Occurs(Item item, DateOnly from, DateOnly to)
    {
        if (item.Schedule.Date is not { } date)
            return false;
        if (item.Schedule.Recurrence is not { } rule)
            return date >= from && date < to;
        var next = rule.Next(date > from ? date : from);
        return next is { } n && n < to;
    }

    // ── Orders ──

    private static int Group(Item item, DateOnly today) => item.Schedule.Date switch
    {
        null => 3,
        { } d when d < today => 0,
        { } d when d == today => 1,
        _ => 2,
    };

    public static IComparer<Item> AgendaOrder(DateOnly today) => Comparer<Item>.Create((a, b) =>
    {
        var ga = Group(a, today);
        var gb = Group(b, today);
        if (ga != gb)
            return ga.CompareTo(gb);
        if (ga < 3)
        {
            var c = Nullable.Compare(a.Schedule.Due, b.Schedule.Due);
            if (c != 0)
                return c;
            c = b.Priority.CompareTo(a.Priority);
            if (c != 0)
                return c;
        }
        var t = b.Touched.CompareTo(a.Touched);
        return t != 0 ? t : b.Id.CompareTo(a.Id);
    });

    private static readonly IComparer<Item> ArchiveOrder = Comparer<Item>.Create((a, b) =>
    {
        var c = Nullable.Compare(b.Archived, a.Archived);
        return c != 0 ? c : b.Id.CompareTo(a.Id);
    });
}

/// <summary>
/// Letter triples, the lexical half of ranking. A text's triples are
/// taken from each word with a space before it, so a word's start is a
/// triple of its own (" ph" begins "physics"). A query scores against a
/// concept by how much of it the concept holds, which behaves like
/// typeahead: a query that begins one of the concept's words scores one
/// outright, and "phisics" still finds most of "physics".
/// </summary>
internal static class Trigrams
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ItemConcept, Entry> Cache = new();

    private sealed record Entry(string Text, HashSet<int> Grams);

    public static HashSet<int> Cached(ItemConcept concept)
    {
        if (Cache.TryGetValue(concept, out var entry) && ReferenceEquals(entry.Text, concept.Text))
            return entry.Grams;
        var grams = Of(concept.Text);
        Cache.AddOrUpdate(concept, new Entry(concept.Text, grams));
        return grams;
    }

    public static HashSet<int> Of(string text)
    {
        var grams = new HashSet<int>();
        foreach (var word in Words(text))
        {
            var padded = " " + word;
            for (var i = 0; i + 3 <= padded.Length; i++)
                grams.Add(Hash(padded.AsSpan(i, 3)));
        }
        return grams;
    }

    public static double Score(string queryText, HashSet<int> query, string conceptText, HashSet<int> concept)
    {
        var q = queryText.ToLowerInvariant().Trim();
        if (q.Contains(' '))
        {
            if (conceptText.ToLowerInvariant().Contains(q, StringComparison.Ordinal))
                return 1;
        }
        else if (q.Length > 0 && Words(conceptText).Any(word => word.StartsWith(q, StringComparison.Ordinal)))
            return 1;
        if (query.Count == 0)
            return 0;
        var shared = 0;
        foreach (var g in query)
            if (concept.Contains(g))
                shared++;
        // How much of the query the concept holds, with a little for
        // how much of the concept the query is, so a closer match wins a
        // tie.
        var containment = (double)shared / query.Count;
        var dice = 2.0 * shared / (query.Count + concept.Count);
        return 0.9 * containment + 0.1 * dice;
    }

    private static IEnumerable<string> Words(string text) =>
        text.ToLowerInvariant().Split(Separators, StringSplitOptions.RemoveEmptyEntries);

    private static readonly char[] Separators = [' ', '\t', '-', '/', '.', ',', '(', ')', '"', ':', ';', '!', '?'];

    private static int Hash(ReadOnlySpan<char> s)
    {
        var hash = 17;
        foreach (var c in s)
            hash = hash * 31 + c;
        return hash;
    }
}
