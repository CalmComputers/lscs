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
/// with p = 1/2, which behaves like a soft AND: an item about both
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
///
/// It is a keystroke's whole cost, so it is built for a hundred
/// thousand items (<c>OrganizerScaleTests</c> times it):
///
/// - Each s_q is a pure function of the concept and the item, so a
///   concept's scores are kept, one array per concept over the
///   candidates, until the filters or the stored vectors change. A
///   keystroke scores only the concept being typed; committed ones cost
///   nothing. An item written is followed from the store's log of
///   changes, and only a new or re-worded item is scored (Candidates).
/// - The scan reads memory in order: the candidates' letter triples end
///   to end, their vectors copied into pages (Flat, VectorTable). It
///   is spread over the processor's cores, and at a hundred thousand
///   items it is bounded by how fast memory can be read, about 65 MB
///   a keystroke; reading less would mean approximating.
/// - An item no concept touches (every s_q at the floor) has the same
///   score as every other such item in both rankings, the lowest, so
///   they all share the bottom rank and are left to the agenda. Only
///   touched items are ranked, and only the shown few are sorted.
/// - The agenda's order is a key made once per item, not worked out
///   inside each comparison.
/// </summary>
public sealed class Ranker
{
    private const double Floor = 0.01;
    private const int FusionK = 60;

    /// <summary>Below this many candidates a scan stays on one thread:
    /// handing out the work would cost more than it saves.</summary>
    private const int ParallelFrom = 4096;

    /// <summary>A similarity (after the model's baseline) below this is
    /// noise. Measured by <c>EmbeddingServiceTests.FragmentsTable</c>
    /// (26 October 2026): fragments reach 0.1 to 0.27 against unrelated
    /// texts, whole words' true matches 0.22 to 0.47, under both
    /// models.</summary>
    public const double Noise = 0.15;

    private Candidates? _candidates;
    private VectorTable _table = new();
    private Dictionary<(string Text, sbyte[]? Vector), Scores> _scores = new();

    // Arrays the size of the candidates go on the large object heap,
    // whose collections are the slow kind, so a concept's arrays are
    // handed to the next when it is let go: a keystroke allocates none.
    private readonly Stack<double[]> _spare = new();

    /// <summary>
    /// The items that pass a query's filters, one to a slot, with each
    /// one's agenda key and its concepts laid out for the scan. Kept
    /// while the day and the filters stay what they were, and brought up
    /// to date from the store's log of changes: an item whose concepts
    /// did not change keeps its slot with a new key (opened, completed
    /// into the next occurrence, rescheduled); one that left (archived,
    /// deleted, no longer passing) leaves its slot dead; a new one, or
    /// one whose concepts changed, takes a new slot at the end. Only a
    /// new slot is scored, so a change costs about one item's worth, not
    /// a hundred thousand.
    /// </summary>
    private sealed class Candidates(DateOnly today, IReadOnlyList<Meta> filters, bool archived)
    {
        public long Version { get; set; }
        public DateOnly Today { get; } = today;
        public IReadOnlyList<Meta> Filters { get; } = filters;
        public bool Archived { get; } = archived;
        public List<Item> Items { get; } = [];
        public OrderKey[] Agenda = new OrderKey[16];
        public bool[] Dead = new bool[16];
        public int DeadCount { get; private set; }
        public Flat Concepts { get; } = new();
        public long VectorVersion { get; set; } = -1;

        /// <summary>Each live item's slot.</summary>
        private readonly Dictionary<Item, int> _slot = new(ReferenceEqualityComparer.Instance);

        /// <summary>The agenda's first items, kept for the empty query.</summary>
        public List<Item>? Top { get; set; }
        public int TopCap { get; set; }

        public int Count => Items.Count;

        /// <summary>The length of every per-slot array, the scores'
        /// included.</summary>
        public int Capacity => Agenda.Length;

        public bool Wants(Item item) => (item.Archived is not null) == Archived && Passes(item, Filters, Today);

        private OrderKey KeyOf(Item item) => Archived ? OrderKey.Archive(item) : OrderKey.Agenda(item, Today);

        public void Append(Item item, VectorTable table)
        {
            if (Count == Capacity)
            {
                var size = Capacity * 2;
                Array.Resize(ref Agenda, size);
                Array.Resize(ref Dead, size);
            }
            _slot[item] = Count;
            Agenda[Count] = KeyOf(item);
            Items.Add(item);
            Concepts.Append(item.Concepts, table);
        }

        /// <summary>Follow the store's changes. False when there are too
        /// many dead slots, and the candidates should be made again.</summary>
        public bool Follow(IReadOnlyList<(Item Item, bool Deleted)> changes, VectorTable table)
        {
            foreach (var (item, deleted) in changes)
            {
                var had = _slot.TryGetValue(item, out var slot);
                var wants = !deleted && Wants(item);
                if (had && wants && Concepts.Same(slot, item.Concepts))
                {
                    Agenda[slot] = KeyOf(item);
                    continue;
                }
                if (had)
                {
                    Dead[slot] = true;
                    DeadCount++;
                    _slot.Remove(item);
                }
                if (wants)
                    Append(item, table);
            }
            Top = null;
            return DeadCount <= 64 + Count / 4;
        }
    }

    /// <summary>
    /// The candidates' concepts laid end to end, so a scan reads memory
    /// in order rather than following each item to its list, its
    /// concepts, and their letters: slot i's concepts are
    /// [Start[i], Start[i + 1]), and concept j's triples are
    /// Grams[GramStart[j] .. GramStart[j + 1]). At a hundred thousand
    /// items the pointer-following was most of a keystroke.
    /// </summary>
    private sealed class Flat
    {
        private int _items;
        private int _grams;

        public int Count { get; private set; }
        public int[] Start = new int[17];
        public ItemConcept[] Concepts = new ItemConcept[16];
        public Trigrams.Prepared[] Letters = new Trigrams.Prepared[16];
        public int[] GramStart = new int[17];
        public int[] Grams = new int[256];
        public ulong[] Starts = new ulong[16];
        public ulong[] Pairs = new ulong[16];

        /// <summary>Each concept's vector's row in the table, or -1, and
        /// its scale.</summary>
        public int[] Rows = new int[16];
        public float[] Scales = new float[16];

        public void Append(List<ItemConcept> concepts, VectorTable table)
        {
            Grow(ref Start, _items + 2);
            var count = Count + concepts.Count;
            if (count > Concepts.Length)
            {
                var size = Math.Max(count, Concepts.Length * 2);
                Array.Resize(ref Concepts, size);
                Array.Resize(ref Letters, size);
                Array.Resize(ref GramStart, size + 1);
                Array.Resize(ref Starts, size);
                Array.Resize(ref Pairs, size);
                Array.Resize(ref Rows, size);
                Array.Resize(ref Scales, size);
            }
            Start[_items] = Count;
            foreach (var concept in concepts)
            {
                var j = Count++;
                var letters = Trigrams.Prepare(concept);
                Concepts[j] = concept;
                Letters[j] = letters;
                GramStart[j] = _grams;
                Grow(ref Grams, _grams + letters.Grams.Length);
                letters.Grams.CopyTo(Grams, _grams);
                _grams += letters.Grams.Length;
                Starts[j] = letters.Starts;
                Pairs[j] = letters.Pairs;
                Locate(j, table);
            }
            GramStart[Count] = _grams;
            Start[++_items] = Count;
        }

        private static void Grow<T>(ref T[] array, int length)
        {
            if (length > array.Length)
                Array.Resize(ref array, Math.Max(length, array.Length * 2));
        }

        /// <summary>Whether slot <paramref name="i"/> holds exactly these
        /// concepts, with the texts it was laid out from.</summary>
        public bool Same(int i, List<ItemConcept> concepts)
        {
            if (Start[i + 1] - Start[i] != concepts.Count)
                return false;
            for (var k = 0; k < concepts.Count; k++)
            {
                var j = Start[i] + k;
                if (!ReferenceEquals(Concepts[j], concepts[k]) || !ReferenceEquals(Letters[j].Text, concepts[k].Text))
                    return false;
            }
            return true;
        }

        /// <summary>Find every concept's row again, for vectors that
        /// landed or changed since.</summary>
        public void Locate(VectorTable table)
        {
            for (var j = 0; j < Count; j++)
                Locate(j, table);
        }

        private void Locate(int j, VectorTable table)
        {
            var concept = Concepts[j];
            Rows[j] = concept.Vector is { } v ? table.RowOf(v) : -1;
            Scales[j] = concept.Scale;
        }

        public ReadOnlySpan<int> GramsOf(int j) => Grams.AsSpan(GramStart[j], GramStart[j + 1] - GramStart[j]);
    }

    /// <summary>
    /// The item concepts' vectors, copied end to end into pages as the
    /// scans meet them, a row each. Each concept's own array sits
    /// wherever the heap put it, and reaching a hundred thousand of them
    /// was most of a keystroke; rows in a page are read in order.
    /// Vectors are shared by text and never change, so a row is good for
    /// as long as its array lives; the table is let go and made again
    /// when it has grown to twice what is in use.
    /// </summary>
    private sealed class VectorTable
    {
        public const int PageRows = 4096;
        private readonly Dictionary<sbyte[], int> _rows = new(ReferenceEqualityComparer.Instance);
        private readonly List<sbyte[]> _pages = [];

        /// <summary>The length every row has: the first vector's. One of
        /// another length (another model's) gets no row.</summary>
        public int Dimensions { get; private set; }

        public int Count => _rows.Count;

        public int RowOf(sbyte[] vector)
        {
            if (_rows.TryGetValue(vector, out var row))
                return row;
            if (Dimensions == 0)
                Dimensions = vector.Length;
            if (vector.Length != Dimensions)
                return -1;
            row = _rows.Count;
            if (row % PageRows == 0)
                _pages.Add(new sbyte[PageRows * Dimensions]);
            vector.CopyTo(_pages[^1], row % PageRows * Dimensions);
            _rows[vector] = row;
            return row;
        }

        public ReadOnlySpan<sbyte> Row(int row) => _pages[row / PageRows].AsSpan(row % PageRows * Dimensions, Dimensions);
    }

    /// <summary>One query concept's s_q for every slot: by letters, and
    /// by meaning when the concept has a vector.</summary>
    private sealed class Scores(QueryConcept query, double[] letters, double[]? meaning)
    {
        public QueryConcept Query { get; } = query;
        public double[] Letters { get; private set; } = letters;
        public double[]? Meaning { get; private set; } = meaning;

        public void Resize(int size)
        {
            var letters = Letters;
            Array.Resize(ref letters, size);
            Letters = letters;
            if (Meaning is { } meaning)
            {
                Array.Resize(ref meaning, size);
                Meaning = meaning;
            }
        }
    }

    /// <summary>
    /// The items to show, best first, at most <paramref name="cap"/>.
    /// <paramref name="similarity"/> turns a cosine into a similarity
    /// for the model the vectors came from, and must not decrease as the
    /// cosine grows. <paramref name="vectorVersion"/> must move whenever
    /// a vector is given to a concept already in the store: what the
    /// caches hold of vectors is trusted until it does.
    /// </summary>
    public List<Item> Rank(SystemStore store, Query query, DateTime now, int cap,
        Func<float, float> similarity, long vectorVersion)
    {
        var today = DateOnly.FromDateTime(now);
        var candidates = CandidatesFor(store, query, today, similarity);
        var n = candidates.Count;
        if (candidates.VectorVersion != vectorVersion)
        {
            // Every concept's row in the table, meeting any vector that
            // landed since; a table grown to twice what is in use (a
            // model changed, items went) starts again.
            if (_table.Count > 2 * candidates.Concepts.Count + VectorTable.PageRows)
                _table = new VectorTable();
            candidates.Concepts.Locate(_table);
            Release();
            candidates.VectorVersion = vectorVersion;
        }
        var dead = candidates.Dead;

        if (query.Content.Count == 0)
        {
            if (candidates.Top is null || candidates.TopCap != cap)
            {
                var live = Enumerable.Range(0, n).Where(i => !dead[i]).ToArray();
                candidates.Top = Select(live, cap, (a, b) => candidates.Agenda[a].CompareTo(candidates.Agenda[b]))
                    .Select(i => candidates.Items[i]).ToList();
                candidates.TopCap = cap;
            }
            return [.. candidates.Top];
        }

        // Every concept's scores, from the cache or made now; what this
        // query does not ask about is let go.
        var kept = new Dictionary<(string, sbyte[]?), Scores>();
        var scores = new Scores[query.Content.Count];
        for (var k = 0; k < scores.Length; k++)
        {
            var q = query.Content[k];
            var key = (q.Text, q.Vector);
            if (!kept.TryGetValue(key, out var s) && !_scores.Remove(key, out s))
            {
                s = new Scores(q, Take(candidates.Capacity), q.Vector is null ? null : Take(candidates.Capacity));
                Score(s, candidates.Concepts, _table, similarity, 0, n);
            }
            kept[key] = scores[k] = s;
        }
        Release();
        _scores = kept;

        var meaningAt = Enumerable.Range(0, scores.Length).Where(k => scores[k].Meaning is not null).ToArray();
        var letterWeights = query.Content.Select(q => (double)q.Weight).ToArray();
        var meaningWeights = meaningAt.Select(k => (double)query.Content[k].Weight).ToArray();

        // The untouched items' scores: every s_q at the floor.
        var lettersBottom = PowerMean(letterWeights, null, 0);
        var meaningBottom = meaningAt.Length == 0 ? 0 : PowerMean(meaningWeights, null, 0);

        var lettersOf = scores.Select(s => s.Letters).ToArray();
        var meaningOf = meaningAt.Select(k => scores[k].Meaning!).ToArray();
        var touched = new List<int>();
        var untouched = new List<int>();
        for (var i = 0; i < n; i++)
        {
            if (dead[i])
                continue;
            var hit = false;
            foreach (var s in lettersOf)
                hit |= s[i] > Floor;
            foreach (var s in meaningOf)
                hit |= s[i] > Floor;
            (hit ? touched : untouched).Add(i);
        }

        var letters = new double[touched.Count];
        var meaning = new double[touched.Count];
        for (var t = 0; t < touched.Count; t++)
        {
            letters[t] = PowerMean(letterWeights, lettersOf, touched[t]);
            meaning[t] = meaningAt.Length == 0 ? 0 : PowerMean(meaningWeights, meaningOf, touched[t]);
        }
        var bottom = untouched.Count > 0;
        var lettersRank = Ranks(letters, bottom ? lettersBottom : null);
        var meaningRank = Ranks(meaning, bottom ? meaningBottom : null);
        var fused = new double[touched.Count];
        for (var t = 0; t < touched.Count; t++)
            fused[t] = 1.0 / (FusionK + lettersRank.Of(letters[t])) + 1.0 / (FusionK + meaningRank.Of(meaning[t]));

        var agenda = candidates.Agenda;
        var order = new List<int>();
        var byIndex = new int[touched.Count];
        for (var t = 0; t < byIndex.Length; t++)
            byIndex[t] = t;
        foreach (var t in Select(byIndex, cap, (a, b) =>
                 {
                     var c = fused[b].CompareTo(fused[a]);
                     return c != 0 ? c : agenda[touched[a]].CompareTo(agenda[touched[b]]);
                 }))
            order.Add(touched[t]);
        if (cap <= 0 || order.Count < cap)
            order.AddRange(Select(untouched.ToArray(), cap <= 0 ? 0 : cap - order.Count,
                (a, b) => agenda[a].CompareTo(agenda[b])));
        return order.Select(i => candidates.Items[i]).ToList();
    }

    private double[] Take(int length)
    {
        while (_spare.TryPop(out var spare))
            if (spare.Length == length)
                return spare;
        return new double[length];
    }

    /// <summary>Let go of the kept scores, their arrays to the
    /// spares.</summary>
    private void Release()
    {
        foreach (var scores in _scores.Values)
        {
            _spare.Push(scores.Letters);
            if (scores.Meaning is { } meaning)
                _spare.Push(meaning);
        }
        _scores.Clear();
    }

    /// <summary>The candidates for this query, followed from the store's
    /// changes where they can be, made again where they cannot; kept
    /// scores are carried into any new slots.</summary>
    private Candidates CandidatesFor(SystemStore store, Query query, DateOnly today, Func<float, float> similarity)
    {
        if (_candidates is { } c && c.Today == today && c.Archived == query.Archived && c.Filters.SequenceEqual(query.Filters))
        {
            if (c.Version == store.Version)
                return c;
            var before = (Count: c.Count, Capacity: c.Capacity);
            if (store.ChangedSince(c.Version) is { } changes && c.Follow(changes, _table))
            {
                c.Version = store.Version;
                if (c.Capacity != before.Capacity)
                {
                    _spare.Clear();
                    foreach (var scores in _scores.Values)
                        scores.Resize(c.Capacity);
                }
                foreach (var scores in _scores.Values)
                    Score(scores, c.Concepts, _table, similarity, before.Count, c.Count);
                return c;
            }
        }
        Release();
        _spare.Clear();
        var made = new Candidates(today, [.. query.Filters], query.Archived) { Version = store.Version };
        foreach (var item in store.Items)
            if (made.Wants(item))
                made.Append(item, _table);
        return _candidates = made;
    }

    /// <summary>One concept against the slots [from, to).</summary>
    private static void Score(Scores scores, Flat flat, VectorTable table, Func<float, float> similarity, int from, int to)
    {
        var q = scores.Query;
        var (letters, meaning) = (scores.Letters, scores.Meaning);
        // A vector of another length than the table's (another model's)
        // is no match by meaning, as it was when the cosine of two such
        // vectors was taken as zero.
        var comparable = q.Vector is { } qv && (table.Count == 0 || qv.Length == table.Dimensions);
        var query = Trigrams.Query(q.Text);
        void Range(int from, int to)
        {
            for (var i = from; i < to; i++)
            {
                var (first, end) = (flat.Start[i], flat.Start[i + 1]);
                var best = 0.0;
                for (var j = first; j < end; j++)
                    best = Math.Max(best, Trigrams.Score(query, flat.Letters[j], flat.Starts[j], flat.Pairs[j], flat.GramsOf(j)));
                letters[i] = best;
                if (meaning is null)
                    continue;
                // A concept the letters find outright is a full meaning
                // match; otherwise the nearest concept by cosine, and the
                // similarity is taken once, of the largest, since it
                // never falls as the cosine rises.
                if (best >= 1)
                {
                    meaning[i] = 1;
                    continue;
                }
                var cosine = float.NegativeInfinity;
                for (var j = first; comparable && j < end; j++)
                    if (flat.Rows[j] >= 0)
                        cosine = Math.Max(cosine, q.Scale * flat.Scales[j] * Vectors.Dot(q.Vector!, table.Row(flat.Rows[j])));
                var sim = float.IsNegativeInfinity(cosine) ? 0 : Math.Max(0, similarity(cosine));
                meaning[i] = sim < Noise ? 0 : sim;
            }
        }
        if (to - from < ParallelFrom)
            Range(from, to);
        else
        {
            const int chunk = 2048;
            Parallel.For(0, (to - from + chunk - 1) / chunk,
                b => Range(from + b * chunk, Math.Min(to, from + (b + 1) * chunk)));
        }
    }

    /// <summary>The weighted power mean with p = 1/2 of candidate
    /// <paramref name="i"/>'s scores, each held at the floor; every score
    /// at the floor when <paramref name="scores"/> is null.</summary>
    private static double PowerMean(double[] weights, double[][]? scores, int i)
    {
        double sum = 0, total = 0;
        for (var k = 0; k < weights.Length; k++)
        {
            sum += weights[k] * Math.Sqrt(Math.Max(Floor, scores is null ? Floor : scores[k][i]));
            total += weights[k];
        }
        if (total == 0)
            return 0;
        var mean = sum / total;
        return mean * mean;
    }

    /// <summary>Dense ranks from one, best first: equal scores share a
    /// rank. <paramref name="bottom"/> is the untouched items' score,
    /// when there are any, which takes its own place among the
    /// rest.</summary>
    private readonly struct DenseRanks(double[] distinct)
    {
        public int Of(double score)
        {
            // Descending, so search the negation's order by hand.
            int lo = 0, hi = distinct.Length - 1;
            while (lo < hi)
            {
                var mid = (lo + hi) >> 1;
                if (distinct[mid] > score)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo + 1;
        }
    }

    private static DenseRanks Ranks(double[] scores, double? bottom)
    {
        var set = new HashSet<double>(scores);
        if (bottom is { } b)
            set.Add(b);
        var distinct = set.ToArray();
        Array.Sort(distinct, (x, y) => y.CompareTo(x));
        return new DenseRanks(distinct);
    }

    /// <summary>The best <paramref name="count"/> of <paramref name="indices"/>
    /// by <paramref name="compare"/>, in order (all of them when count
    /// is zero or less): a heap of that many, so only what is shown is
    /// ever sorted.</summary>
    private static List<int> Select(int[] indices, int count, Comparison<int> compare)
    {
        if (count <= 0 || indices.Length <= count)
        {
            Array.Sort(indices, compare);
            return [.. indices];
        }
        // The worst of the kept on top, so it is the one to beat.
        var heap = new PriorityQueue<int, int>(count, Comparer<int>.Create((a, b) => compare(b, a)));
        foreach (var i in indices)
        {
            if (heap.Count < count)
                heap.Enqueue(i, i);
            else if (compare(i, heap.Peek()) < 0)
                heap.EnqueueDequeue(i, i);
        }
        var best = new int[heap.Count];
        for (var k = best.Length - 1; k >= 0; k--)
            best[k] = heap.Dequeue();
        return [.. best];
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

    /// <summary>
    /// An item's place in an order, as a key compared field by field,
    /// smallest first. The agenda: overdue, today, upcoming, undated
    /// (the group); the dated by when they are due, then highest
    /// priority; then the most recently touched, then the newest. The
    /// archive: the most recently archived, then the newest.
    /// </summary>
    private readonly record struct OrderKey(int Group, long Due, int Priority, long Touched, long Id)
        : IComparable<OrderKey>
    {
        public static OrderKey Agenda(Item item, DateOnly today)
        {
            var schedule = item.Schedule;
            var group = schedule.Date switch
            {
                null => 3,
                { } d when d < today => 0,
                { } d when d == today => 1,
                _ => 2,
            };
            return group < 3
                ? new(group, schedule.Due!.Value.Ticks, -(int)item.Priority, -item.Touched.Ticks, -item.Id)
                : new(group, 0, 0, -item.Touched.Ticks, -item.Id);
        }

        public static OrderKey Archive(Item item) => new(0, -(item.Archived?.Ticks ?? 0), 0, 0, -item.Id);

        public int CompareTo(OrderKey other)
        {
            var c = Group.CompareTo(other.Group);
            if (c != 0)
                return c;
            c = Due.CompareTo(other.Due);
            if (c != 0)
                return c;
            c = Priority.CompareTo(other.Priority);
            if (c != 0)
                return c;
            c = Touched.CompareTo(other.Touched);
            return c != 0 ? c : Id.CompareTo(other.Id);
        }
    }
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
    /// <summary>A text made ready to be matched: lower-cased, its words,
    /// its distinct triples in order, and a bit for the first letter of
    /// each word, so most concepts are passed over by one AND.</summary>
    internal sealed class Prepared
    {
        public Prepared(string text)
        {
            Text = text;
            Lower = text.ToLowerInvariant();
            Words = Split(text);
            Grams = Of(text);
            foreach (var word in Words)
            {
                Starts |= Bit(word[0]);
                if (word.Length >= 2)
                    Pairs |= PairBit(word[0], word[1]);
            }
        }

        public string Text { get; }
        public string Lower { get; }
        public string[] Words { get; }
        public int[] Grams { get; }
        public ulong Starts { get; }

        /// <summary>A bit for the first two letters of each word,
        /// hashed into 64, so a query of two letters or more passes over
        /// most concepts without reading their words.</summary>
        public ulong Pairs { get; }
    }

    /// <summary>A query concept made ready once for a whole scan.</summary>
    internal sealed class PreparedQuery
    {
        public PreparedQuery(string text)
        {
            Text = text.ToLowerInvariant().Trim();
            Phrase = Text.Contains(' ');
            Grams = Of(text);
            foreach (var g in Grams)
            {
                var h = Slot(g);
                Bitmap[h >> 6] |= 1UL << (int)(h & 63);
            }
        }

        public string Text { get; }
        public bool Phrase { get; }
        public int[] Grams { get; }

        /// <summary>The triples as 4096 bits, which a concept's triples
        /// are tested against: one load and a mask each, and only one
        /// that hits is looked for in <see cref="Grams"/>, so the count
        /// stays exact. With a dozen triples a miss is a false hit one
        /// time in three hundred.</summary>
        public ulong[] Bitmap { get; } = new ulong[64];

        public bool Has(int gram)
        {
            var h = Slot(gram);
            return (Bitmap[h >> 6] & (1UL << (int)(h & 63))) != 0 && Array.BinarySearch(Grams, gram) >= 0;
        }

        private static uint Slot(int gram) => (uint)gram * 0x9E3779B1u >> 20;
    }

    /// <summary>A concept's prepared text, made the first time it is
    /// asked for and again only when the text changes.</summary>
    public static Prepared Prepare(ItemConcept concept)
    {
        if (concept.Letters is { } letters && ReferenceEquals(letters.Text, concept.Text))
            return letters;
        return concept.Letters = new Prepared(concept.Text);
    }

    public static PreparedQuery Query(string text) => new(text);

    /// <summary>A text's distinct triples, in order.</summary>
    public static int[] Of(string text)
    {
        var grams = new HashSet<int>();
        foreach (var word in Split(text))
        {
            var padded = " " + word;
            for (var i = 0; i + 3 <= padded.Length; i++)
                grams.Add(Hash(padded.AsSpan(i, 3)));
        }
        var sorted = grams.ToArray();
        Array.Sort(sorted);
        return sorted;
    }

    /// <summary>The query against one concept, whose bits and triples
    /// the caller passes from where it keeps them.</summary>
    public static double Score(PreparedQuery query, Prepared concept, ulong starts, ulong pairs, ReadOnlySpan<int> conceptGrams)
    {
        var q = query.Text;
        if (query.Phrase)
        {
            if (concept.Lower.Contains(q, StringComparison.Ordinal))
                return 1;
        }
        else if (q.Length == 1 && q[0] is >= 'a' and <= 'z' or >= '0' and <= '9')
        {
            // The bit is the letter itself: set exactly when a word
            // starts with it.
            if ((starts & Bit(q[0])) != 0)
                return 1;
        }
        else if (q.Length > 0 && (starts & Bit(q[0])) != 0 && (q.Length == 1 || (pairs & PairBit(q[0], q[1])) != 0))
        {
            foreach (var word in concept.Words)
                if (word.StartsWith(q, StringComparison.Ordinal))
                    return 1;
        }
        var grams = query.Grams;
        if (grams.Length == 0)
            return 0;
        var shared = 0;
        foreach (var g in conceptGrams)
            if (query.Has(g))
                shared++;
        // How much of the query the concept holds, with a little for
        // how much of the concept the query is, so a closer match wins a
        // tie.
        var containment = (double)shared / grams.Length;
        var dice = 2.0 * shared / (grams.Length + conceptGrams.Length);
        return 0.9 * containment + 0.1 * dice;
    }

    /// <summary>A bit for a word's first letter: one each for a to z
    /// and 0 to 9, and one shared by everything else.</summary>
    private static ulong Bit(char c) => c switch
    {
        >= 'a' and <= 'z' => 1UL << (c - 'a'),
        >= '0' and <= '9' => 1UL << (26 + c - '0'),
        _ => 1UL << 63,
    };

    private static ulong PairBit(char a, char b) => 1UL << ((a * 31 + b) & 63);

    private static string[] Split(string text) =>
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
