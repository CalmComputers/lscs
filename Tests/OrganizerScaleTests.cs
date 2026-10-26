using System.Diagnostics;
using Lightspeed.Core;
using Lightspeed.Embeddings;
using Lightspeed.Organizer;
using Xunit;
using Xunit.Abstractions;

namespace Lightspeed.Tests;

/// <summary>
/// The Organizer at scale: a synthetic system of as many items as the
/// ORGANIZER_BENCH environment variable says (unset, the test returns at
/// once, so the suite stays fast), opened, ranked keystroke by
/// keystroke, and timed. Run it in Release, where the JIT optimizes:
///
///     $env:ORGANIZER_BENCH = 100000
///     dotnet test Tests -c Release --filter OrganizerScaleTests --logger "console;verbosity=detailed"
///
/// Item texts are words made of syllables, drawn by Zipf's law as real
/// words are, so letter triples behave as they would on real text. The
/// vectors are random but the size of bge's: a dot product costs the
/// same whatever is in it. With bge on this machine the query side is
/// the real model, so a keystroke's time includes its inference.
/// </summary>
public sealed class OrganizerScaleTests(ITestOutputHelper output)
{
    private const int Dimensions = 384;
    private const string Typed = "physics lecture";
    private static readonly DateTime Now = new(2026, 10, 28, 10, 0, 0);

    /// <summary>Random unit vectors, the same for the same text, under
    /// whatever model name the store's vectors carry.</summary>
    private sealed class RandomEmbeddings(string model) : IEmbeddingService
    {
        public IReadOnlyList<EmbeddingModel> Models { get; } = [new(model, model, Dimensions, 0.53f)];
        public string DefaultModel => model;
        public EmbeddingState State(string m) => EmbeddingState.Ready;
        public string? Problem(string m) => null;

        public void Prepare(string m)
        {
        }

        public float[] Embed(string m, string text) => Vector(text);
        float[]? IEmbeddingService.Embed(string m, string text) => Embed(m, text);
        public float Similarity(string m, float cosine) => Math.Max(0, (cosine - 0.53f) / 0.47f);

        public static float[] Vector(string text)
        {
            var random = new Random(StableHash(text));
            var v = new float[Dimensions];
            var norm = 0.0;
            for (var i = 0; i < v.Length; i++)
            {
                v[i] = (float)(random.NextDouble() * 2 - 1);
                norm += v[i] * v[i];
            }
            var scale = (float)(1 / Math.Sqrt(norm));
            for (var i = 0; i < v.Length; i++)
                v[i] *= scale;
            return v;
        }
    }

    private static int StableHash(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
            hash = (hash ^ c) * 16777619u;
        return (int)hash;
    }

    [Fact]
    public void Benchmark()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("ORGANIZER_BENCH"), out var count) || count <= 0)
            return;
        var folder = Path.Combine(Path.GetTempPath(), "lightspeed-organizer-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Run(count, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private void Run(int count, string folder)
    {
        var real = RealBge(folder);
        var model = real is null ? "random" : "bge-small-en-v1.5";
        var path = Path.Combine(folder, "bench" + SystemStore.Extension);
        Say($"{count} items, {(real is null ? "random query vectors (bge is not on this machine)" : "queries embedded by bge")}");

        var clock = Stopwatch.StartNew();
        var texts = Build(path, count, model);
        Say($"Built in {clock.Elapsed.TotalSeconds:0.0} s: {texts} distinct concept texts");

        GC.Collect();
        var before = GC.GetTotalMemory(true);
        clock.Restart();
        var store = SystemStore.Open(path);
        var opened = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        var random = new RandomEmbeddings(model);
        using var session = new Session(store, random, () => Now);
        var attached = clock.Elapsed.TotalMilliseconds;
        GC.Collect();
        var memory = GC.GetTotalMemory(true) - before;
        Say($"Open: {opened:0} ms to load, {attached:0} ms to attach vectors, {memory / 1048576.0:0} MB held");
        Say($"File: {new FileInfo(path).Length / 1048576.0:0} MB");

        clock.Restart();
        session.Pump();
        Say($"The first background tick, finding everything embedded: {clock.Elapsed.TotalMilliseconds:0.0} ms");
        clock.Restart();
        session.Pump();
        Say($"Every tick after it: {clock.Elapsed.TotalMilliseconds:0.00} ms");
        clock.Restart();
        _ = Organizer.Reminders.Next(store.Items);
        Say($"Next reminder over the whole system (after every change): {clock.Elapsed.TotalMilliseconds:0.0} ms");

        var milk = new BeltConcept("milk", false, 0, null);
        var tomorrow = new BeltConcept("tomorrow", false, 0, Parser.Parse("tomorrow", Now, ParseMode.Query));
        var flu = new BeltConcept("flu", false, 0, null);
        var scenarios = new (string Name, BeltConcept[] Committed)[]
        {
            ("typing, nothing committed", []),
            ("typing, two concepts committed", [milk, flu]),
            ("typing, filtered to tomorrow", [tomorrow]),
        };

        Say("");
        Say("Ranking alone, query vectors free:");
        Time("the agenda, nothing typed", session, [], [""]);
        foreach (var (name, committed) in scenarios)
            Time(name, session, committed.Select(session.Vectorize).ToArray(), Prefixes());
        // An item written between keystrokes empties the caches: the
        // next keystroke pays for every committed concept again.
        var changed = new List<double>();
        var two = new[] { milk, flu }.Select(session.Vectorize).ToArray();
        for (var pass = 0; pass < 11; pass++)
        {
            store.Update(store.Items[pass]);
            clock.Restart();
            session.Rank(two, "phys", 0);
            if (pass > 0)
                changed.Add(clock.Elapsed.TotalMilliseconds);
        }
        Say(Summary("ranking again after an item is written, as Ctrl+D does, two committed", changed));
        var added = new List<double>();
        var written = new List<double>();
        for (var pass = 0; pass < 11; pass++)
        {
            clock.Restart();
            session.Add($"new thing {pass}, tomorrow 3 pm");
            var write = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            session.Rank(two, "phys", 0);
            if (pass > 0)
            {
                written.Add(write);
                added.Add(clock.Elapsed.TotalMilliseconds);
            }
        }
        Say(Summary("adding an item from the Add box, embedding and writing it", written));
        Say(Summary("ranking again after the add", added));

        if (real is null)
            return;
        using (real)
        {
            Say("");
            Say("bge inference, one keystroke's text each:");
            var each = new List<double>();
            for (var pass = 0; pass < 6; pass++)
                foreach (var text in Prefixes())
                {
                    clock.Restart();
                    real.Embed(model, text);
                    if (pass > 0)
                        each.Add(clock.Elapsed.TotalMilliseconds);
                }
            Say(Summary("embedding", each));

            Say("");
            Say("A keystroke as the sort list makes it, inference and ranking:");

            using var live = new Session(store, real, () => Now);
            foreach (var (name, committed) in scenarios)
                Time(name, live, committed.Select(live.Vectorize).ToArray(), Prefixes());
        }
    }

    private static IEnumerable<string> Prefixes() =>
        Enumerable.Range(1, Typed.Length).Select(n => Typed[..n]).Where(p => !p.EndsWith(' '));

    /// <summary>Rank once per prefix, a pass to warm up and five timed,
    /// as the belt does on each keystroke.</summary>
    private void Time(string name, Session session, BeltConcept[] committed, IEnumerable<string> prefixes)
    {
        var times = new List<double>();
        var clock = new Stopwatch();
        for (var pass = 0; pass < 6; pass++)
            foreach (var prefix in prefixes)
            {
                clock.Restart();
                var results = session.Rank(committed, prefix, 0);
                clock.Stop();
                if (pass > 0)
                    times.Add(clock.Elapsed.TotalMilliseconds);
                GC.KeepAlive(results);
            }
        Say(Summary(name, times));
    }

    private static string Summary(string name, List<double> times)
    {
        times.Sort();
        double At(double q) => times[Math.Min(times.Count - 1, (int)(q * times.Count))];
        return $"{name}: median {At(0.5):0.0} ms, 95th percentile {At(0.95):0.0} ms, worst {times[^1]:0.0} ms";
    }

    private void Say(string line) => output.WriteLine(line);

    private static OnnxEmbeddingService? RealBge(string folder)
    {
        const string model = "bge-small-en-v1.5";
        if (!File.Exists(Path.Combine(Profile.User.Models, model, "model.onnx")))
            return null;
        var service = new OnnxEmbeddingService(Profile.User.Models,
            new SettingsService(new SettingsStore(Path.Combine(folder, "settings"))), new HttpClient());
        var until = Environment.TickCount64 + 60_000;
        while (service.State(model) is not (EmbeddingState.Ready or EmbeddingState.Failed) && Environment.TickCount64 < until)
            Thread.Sleep(50);
        return service.State(model) == EmbeddingState.Ready ? service : null;
    }

    // ── The synthetic system ──

    /// <summary>Write the system: one to three concepts an item, one to
    /// four words a concept, a third of items dated within two months
    /// either side of today, a tenth archived, a few dozen saying the
    /// words the benchmark types. Returns how many distinct texts.</summary>
    private static int Build(string path, int count, string model)
    {
        var random = new Random(7);
        var words = Vocabulary(random, 5000);
        // Zipf: the word of rank r is drawn with weight 1 / r.
        var cumulative = new double[words.Length];
        var total = 0.0;
        for (var r = 0; r < words.Length; r++)
            cumulative[r] = total += 1.0 / (r + 1);
        string Word()
        {
            var at = Array.BinarySearch(cumulative, random.NextDouble() * total);
            return words[Math.Min(words.Length - 1, at < 0 ? ~at : at)];
        }

        var items = new List<Item>(count);
        for (var i = 0; i < count; i++)
        {
            var concepts = new List<ItemConcept>();
            var n = 1 + random.Next(3);
            for (var c = 0; c < n; c++)
                concepts.Add(new ItemConcept
                {
                    Text = string.Join(' ', Enumerable.Range(0, 1 + random.Next(4)).Select(_ => Word())),
                });
            if (i % 2000 == 0)
                concepts[0].Text = i % 4000 == 0 ? "physics lecture" : "buy milk";
            var dated = random.NextDouble() < 1 / 3.0;
            var created = Now.AddDays(-random.Next(1000));
            items.Add(new Item
            {
                Concepts = concepts,
                Schedule = dated
                    ? new Schedule
                    {
                        Date = DateOnly.FromDateTime(Now).AddDays(random.Next(-60, 61)),
                        Time = random.NextDouble() < 0.5 ? new TimeOnly(9 + random.Next(9), 0) : null,
                        Reminders = random.NextDouble() < 0.3 ? [new Reminder(TimeSpan.FromMinutes(10))] : [],
                    }
                    : Schedule.None,
                Priority = (Priority)random.Next(4),
                Created = created,
                Touched = created,
                RemindedThrough = created,
                Archived = random.NextDouble() < 0.1 ? created.AddDays(1) : null,
            });
        }
        using var store = SystemStore.Open(path);
        store.Add(items);
        var texts = items.SelectMany(i => i.ContentTexts).Distinct().ToList();
        store.PutVectors(model, texts.Select(text =>
        {
            var (vector, scale) = Vectors.Quantize(RandomEmbeddings.Vector(text));
            return (text, vector, scale);
        }));
        return texts.Count;
    }

    /// <summary>Distinct pronounceable words of two to four syllables.</summary>
    private static string[] Vocabulary(Random random, int size)
    {
        string[] onsets = ["b", "c", "d", "f", "g", "h", "j", "k", "l", "m", "n", "p", "r", "s", "t", "v", "w", "br", "ch", "cl", "dr", "gr", "pl", "pr", "sh", "st", "th", "tr"];
        string[] vowels = ["a", "e", "i", "o", "u", "ai", "ea", "ee", "oo", "ou"];
        string[] codas = ["", "", "", "n", "r", "s", "t", "l", "m", "nd", "st", "ck"];
        var words = new HashSet<string>();
        while (words.Count < size)
        {
            var syllables = 2 + random.Next(3);
            var word = string.Concat(Enumerable.Range(0, syllables).Select(_ =>
                onsets[random.Next(onsets.Length)] + vowels[random.Next(vowels.Length)] + codas[random.Next(codas.Length)]));
            words.Add(word);
        }
        return words.ToArray();
    }
}
