using Lightspeed.Core;

namespace Lightspeed.Organizer;

/// <summary>A concept the user committed in the sort list, with when
/// it was committed (host milliseconds, which tests can move), its
/// metadata when it is a filter, and its vector and the model that made
/// it when it is content and a model gave one. The vector is the
/// concept's own, not the store's: it goes when the concept does.</summary>
public sealed record BeltConcept(string Text, bool Raw, ulong CommittedMs, Meta? Filter, sbyte[]? Vector = null,
    float Scale = 0, string? Model = null);

/// <summary>
/// One open system and everything done to it that is not a widget:
/// adding an item from a typed line, completing, deleting, embedding,
/// and ranking. The instance builds its widgets over this; tests drive
/// it through them.
/// </summary>
public sealed class Session : IDisposable
{
    private readonly IEmbeddingService _embeddings;
    private readonly Func<DateTime> _clock;

    // Background embedding: one batch at a time, computed on a worker
    // from copied texts and applied on the app thread by Pump.
    private Task<List<(ItemConcept Concept, float[] Vector)>>? _batch;
    private string? _batchModel;
    private bool _preparedAsked;

    // The concept being typed is embedded on every keystroke that
    // changes it, and only then: a rerank that is not a keystroke
    // (vectors landing, an item added) reuses the last one.
    private (string Text, string Model, sbyte[] Vector, float Scale)? _typing;

    public Session(SystemStore store, IEmbeddingService embeddings, Func<DateTime> clock)
    {
        Store = store;
        _embeddings = embeddings;
        _clock = clock;
    }

    public SystemStore Store { get; }

    public DateTime Now => _clock();

    public DateOnly Today => DateOnly.FromDateTime(_clock());

    /// <summary>The model this system embeds with: its own, or the
    /// global default.</summary>
    public string Model => Store.Settings.Model is { Length: > 0 } own ? own : _embeddings.DefaultModel;

    public bool ModelReady => Model.Length > 0 && _embeddings.State(Model) == EmbeddingState.Ready;

    /// <summary>The name the system goes by: what the user saved it as,
    /// or the time it was made.</summary>
    public string Name => Store.Settings.Name is { Length: > 0 } name
        ? name
        : System.IO.Path.GetFileNameWithoutExtension(Store.Path);

    public string Line(Item item) => Reading.Line(item.ContentTexts, item.Schedule, item.Priority, Now);

    // ── Adding ──

    /// <summary>What a line typed into the Add box came to.</summary>
    public readonly record struct Added(Item? Item, string Speech);

    /// <summary>
    /// Add an item from a typed line: its concepts split at commas,
    /// each either metadata (parsed) or content (embedded). The speech
    /// confirms what was understood - "Added, tomorrow 2 pm, high
    /// priority" - which is how a misparse is caught at once. A line
    /// with no content adds nothing.
    /// </summary>
    public Added Add(string line)
    {
        var now = Now;
        var content = new List<string>();
        var metas = new List<Meta>();
        foreach (var concept in Concepts.Split(line))
        {
            if (!concept.Raw && Parser.Parse(concept.Text, now, ParseMode.Add) is { } meta)
                metas.Add(meta);
            else
                content.Add(concept.Text);
        }
        if (content.Count == 0)
            return new Added(null, metas.Count == 0 ? "Nothing to add" : "Nothing to add, only a date or priority");

        var item = new Item
        {
            Concepts = content.Select(text => new ItemConcept { Text = text }).ToList(),
            Schedule = Parser.Schedule(metas, now),
            Priority = metas.LastOrDefault(m => m.Priority is not null)?.Priority ?? Priority.None,
            Created = now,
            Touched = now,
            RemindedThrough = now,
        };
        Embed(item.Concepts);
        Store.Add(item);
        return new Added(item, Confirmation("Added", item));
    }

    /// <summary>Change an item as the item view does: its concepts,
    /// its schedule, its priority. Concepts whose text did not change
    /// keep their vectors.</summary>
    public void Edit(Item item, IReadOnlyList<string> content, Schedule schedule, Priority priority)
    {
        var now = Now;
        var old = new Dictionary<string, ItemConcept>(StringComparer.Ordinal);
        foreach (var concept in item.Concepts)
            old.TryAdd(concept.Text, concept);
        item.Concepts = content.Select(text => old.TryGetValue(text, out var kept) ? kept : new ItemConcept { Text = text }).ToList();
        Embed(item.Concepts.Where(c => c.Vector is null));
        // A new schedule's reminders count from now: one already past
        // is not fired late.
        if (!schedule.Equals(item.Schedule))
            item.RemindedThrough = now;
        item.Schedule = schedule;
        item.Priority = priority;
        item.Touched = now;
        Store.Update(item);
    }

    /// <summary>
    /// An item's schedule in the parser's own words, every part of it,
    /// so the item view's When box can be edited and parsed back:
    /// "every weekday 9 am, for 30 minutes, remind me 5 minutes before".
    /// </summary>
    public string When(Schedule schedule)
    {
        var parts = new List<string>();
        var when = Reading.Metadata(schedule, Priority.None, Now);
        if (when.Length > 0)
            parts.Add(when);
        if (schedule.Duration is { } duration)
            parts.Add("for " + Span(duration));
        foreach (var reminder in schedule.Reminders)
        {
            if (reminder.At is { } at)
                parts.Add(reminder.On is { } on
                    ? $"remind me {Reading.Date(on, Today)} at {Reading.Time(at)}"
                    : $"remind me at {Reading.Time(at)}");
            else if (reminder.Before is { } before && before > TimeSpan.Zero)
                parts.Add($"remind me {Span(before)} before");
            else
                parts.Add("remind me");
        }
        return string.Join(", ", parts);
    }

    /// <summary>The When box's text as a schedule, or what in it is not
    /// a date, a time, or a reminder.</summary>
    public (Schedule? Schedule, string? Problem) ParseWhen(string text)
    {
        var metas = new List<Meta>();
        foreach (var concept in Concepts.Split(text))
        {
            if (concept.Raw || Parser.Parse(concept.Text, Now, ParseMode.Add) is not { } meta)
                return (null, $"{concept.Text} is not a date, a time, or a reminder");
            metas.Add(meta);
        }
        return (Parser.Schedule(metas, Now), null);
    }

    /// <summary>"Added, tomorrow 2 pm, for 2 hours, reminder 10 minutes
    /// before, high priority": every part of the item's metadata, so
    /// what the parser understood is heard.</summary>
    public string Confirmation(string verb, Item item)
    {
        var parts = new List<string> { verb };
        var when = Reading.Metadata(item.Schedule, Priority.None, Now);
        if (when.Length > 0)
            parts.Add(when);
        if (item.Schedule.Duration is { } duration)
            parts.Add("for " + Span(duration));
        foreach (var reminder in item.Schedule.Reminders)
            parts.Add(Reminder(reminder));
        if (item.Priority != Priority.None)
            parts.Add($"{Reading.Priority(item.Priority)} priority");
        return string.Join(", ", parts);
    }

    public string Reminder(Reminder reminder)
    {
        if (reminder.At is { } at)
            return reminder.On is { } on
                ? $"reminder {Reading.Date(on, Today)} {Reading.Time(at)}"
                : $"reminder at {Reading.Time(at)}";
        return reminder.Before is { } before && before > TimeSpan.Zero
            ? $"reminder {Span(before)} before"
            : "reminder at the time";
    }

    public static string Span(TimeSpan span)
    {
        static string Unit(double n, string unit) => n == 1 ? $"1 {unit}" : $"{n:0.#} {unit}s";
        if (span.TotalDays >= 1 && span.TotalDays % 7 == 0)
            return Unit(span.TotalDays / 7, "week");
        if (span.TotalDays >= 1 && span.TotalHours % 24 == 0)
            return Unit(span.TotalDays, "day");
        // Whole hours only: "90 minutes" reads back, "1.5 hours" would not.
        if (span.TotalHours >= 1 && span.TotalMinutes % 60 == 0)
            return Unit(span.TotalHours, "hour");
        return Unit(span.TotalMinutes, "minute");
    }

    // ── Completing, restoring, deleting ──

    /// <summary>Complete an item: a recurring one moves to its next
    /// occurrence and stays; anything else goes to the archive. What
    /// happened, to speak.</summary>
    public string Complete(Item item)
    {
        var now = Now;
        item.Touched = now;
        if (item.Schedule.Advance(Today) is { } next)
        {
            item.Schedule = next;
            item.RemindedThrough = now;
            Store.Update(item);
            var when = Reading.Date(next.Date!.Value, Today);
            return next.Time is { } time ? $"Done, next {when} {Reading.Time(time)}" : $"Done, next {when}";
        }
        item.Archived = now;
        Store.Update(item);
        return "Done";
    }

    public string Restore(Item item)
    {
        item.Archived = null;
        item.Touched = Now;
        Store.Update(item);
        return "Restored";
    }

    public void Delete(Item item) => Store.Delete(item);

    // ── Embedding ──

    /// <summary>Give concepts vectors inline when the model is ready:
    /// a few milliseconds each, so an add is one tick. Otherwise they
    /// wait for <see cref="Pump"/>.</summary>
    private void Embed(IEnumerable<ItemConcept> concepts)
    {
        if (!ModelReady)
            return;
        foreach (var concept in concepts)
            Set(concept, _embeddings.Embed(Model, concept.Text), Model);
    }

    private static void Set(ItemConcept concept, float[]? vector, string model)
    {
        if (vector is null)
            return;
        (concept.Vector, concept.Scale) = Vectors.Quantize(vector);
        concept.Model = model;
    }

    /// <summary>A content concept with a vector from this system's
    /// model: itself when it has one, a copy with one when the model can
    /// give it - so a concept committed before the model was ready, or
    /// under another model, gets one at the next rank.</summary>
    public BeltConcept Vectorize(BeltConcept concept)
    {
        if (concept.Filter is not null || concept.Vector is not null && concept.Model == Model)
            return concept;
        if (!ModelReady || _embeddings.Embed(Model, concept.Text) is not { } v)
            return concept;
        var (vector, scale) = Vectors.Quantize(v);
        return concept with { Vector = vector, Scale = scale, Model = Model };
    }

    private QueryConcept Typing(string text)
    {
        var model = Model;
        if (_typing is not { } last || last.Text != text || last.Model != model)
        {
            _typing = null;
            if (ModelReady && _embeddings.Embed(model, text) is { } v)
            {
                var (vector, scale) = Vectors.Quantize(v);
                _typing = (text, model, vector, scale);
            }
        }
        return _typing is { } now ? new QueryConcept(text, 1, now.Vector, now.Scale) : new QueryConcept(text, 1);
    }

    /// <summary>
    /// Background work, called from the instance's ticker: ask for the
    /// model once, and give vectors to concepts that have none or have
    /// another model's, a batch at a time on a worker. The texts are
    /// copied before the worker starts and the vectors applied here, on
    /// the app thread, so the store is touched from one thread only.
    /// True when vectors landed, so the list's order may have changed.
    /// </summary>
    public bool Pump()
    {
        var model = Model;
        if (model.Length == 0)
            return false;
        var state = _embeddings.State(model);
        if (state is EmbeddingState.Missing && !_preparedAsked)
        {
            _preparedAsked = true;
            _embeddings.Prepare(model);
        }
        if (_batch is { IsCompleted: true } done)
        {
            _batch = null;
            if (done.IsCompletedSuccessfully && _batchModel == model)
            {
                var landed = new List<ItemConcept>();
                foreach (var (concept, vector) in done.Result)
                {
                    Set(concept, vector, model);
                    landed.Add(concept);
                }
                if (landed.Count > 0)
                {
                    Store.WriteVectors(landed);
                    return true;
                }
            }
        }
        if (_batch is null && state == EmbeddingState.Ready)
        {
            var waiting = Store.Items.SelectMany(i => i.Concepts)
                .Where(c => c.Vector is null || c.Model != model)
                .Take(64)
                .Select(c => (c, c.Text))
                .ToList();
            if (waiting.Count > 0)
            {
                var embeddings = _embeddings;
                _batchModel = model;
                _batch = Task.Run(() =>
                {
                    var results = new List<(ItemConcept, float[])>();
                    foreach (var (concept, text) in waiting)
                        if (embeddings.Embed(model, text) is { } v)
                            results.Add((concept, v));
                    return results;
                });
            }
        }
        return false;
    }

    /// <summary>Whether background embedding still has work.</summary>
    public bool Embedding => _batch is not null;

    // ── Ranking ──

    /// <summary>The items for what the user is thinking about, at host
    /// time <paramref name="nowMs"/>: committed concepts weighted by
    /// age, the one being typed at full weight.</summary>
    public List<Item> Rank(IReadOnlyList<BeltConcept> committed, string pending, ulong nowMs)
    {
        var content = new List<QueryConcept>();
        var filters = new List<Meta>();
        foreach (var concept in committed)
        {
            if (concept.Filter is { } filter)
                filters.Add(filter);
            else
                content.Add(new QueryConcept(concept.Text, Weight(concept, nowMs), concept.Vector, concept.Scale));
        }
        if (Concepts.Collapse(pending) is { Length: > 0 } typing)
            content.Add(Typing(typing));
        var model = Model;
        return Ranker.Rank(Store.Items, new Query(content, filters), Now, Store.Settings.MaxResults,
            cosine => _embeddings.Similarity(model, cosine));
    }

    /// <summary>A concept's weight: one when committed, halving every
    /// half-life.</summary>
    public double WeightOf(BeltConcept concept, ulong nowMs) => Weight(concept, nowMs);

    private float Weight(BeltConcept concept, ulong nowMs)
    {
        var halfLife = Math.Max(1, Store.Settings.HalfLifeSeconds) * 1000;
        var age = nowMs > concept.CommittedMs ? nowMs - concept.CommittedMs : 0;
        return (float)Math.Pow(0.5, age / halfLife);
    }

    /// <summary>Below this weight a concept is dropped.</summary>
    public const double DropBelow = 0.1;

    public void Dispose()
    {
        try
        {
            _batch?.Wait(2000);
        }
        catch (AggregateException)
        {
        }
        Store.Dispose();
    }
}
