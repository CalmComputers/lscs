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
    private Task<List<(string Text, float[] Vector)>>? _batch;
    private string? _batchModel;
    private bool _preparedAsked;

    // The concept being typed is embedded on every keystroke that
    // changes it, and only then: a rerank that is not a keystroke
    // (vectors landing, an item added) reuses the last one.
    private (string Text, string Model, sbyte[] Vector, float Scale)? _typing;

    private readonly Ranker _ranker = new();

    // Moves whenever a concept already in the store gains a vector: the
    // ranker's scores are kept until it does. One being added or edited
    // in is not in the store yet, and the store's change tells the
    // ranker about it.
    private long _vectorVersion;

    // The store version and model at which every concept had a vector,
    // so the background tick has nothing to look for until one moves.
    private (long Version, string Model)? _settled;

    public Session(SystemStore store, IEmbeddingService embeddings, Func<DateTime> clock)
    {
        Store = store;
        _embeddings = embeddings;
        _clock = clock;
        var model = Model;
        foreach (var concept in store.Items.SelectMany(i => i.Concepts))
            Attach(concept, model);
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

    public string Line(Item item)
    {
        var now = Now;
        return Reading.Line(item.ContentTexts, item.Schedule, item.Priority, now,
            overdue: item.Archived is null && item.Schedule.IsOverdue(now));
    }

    // ── Adding ──

    /// <summary>What a line typed into the Add box came to; with
    /// <paramref name="Keep"/>, the line was refused and goes back in
    /// the box to be finished.</summary>
    public readonly record struct Added(Item? Item, string Speech, bool Keep = false);

    /// <summary>Said when a reminder has nothing to count from.</summary>
    public const string NeedsWhen = "A reminder needs a date or time";

    /// <summary>
    /// Add an item from a typed line: its concepts split at commas,
    /// each either metadata (parsed) or content (embedded). The speech
    /// confirms what was understood - "Added, tomorrow 2 pm, high
    /// priority" - which is how a misparse is caught at once. A line
    /// with no content adds nothing, and one whose reminder has no date
    /// or time to count from is refused. The system's default
    /// reminders join any the line did not give.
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

        var schedule = Parser.Schedule(metas, now);
        if (!Reachable(schedule))
            return new Added(null, NeedsWhen, Keep: true);
        var item = new Item
        {
            Concepts = content.Select(text => new ItemConcept { Text = text }).ToList(),
            Schedule = WithDefaults(schedule, Schedule.None),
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
        schedule = WithDefaults(schedule, item.Schedule);
        var old = new Dictionary<string, ItemConcept>(StringComparer.Ordinal);
        foreach (var concept in item.Concepts)
            old.TryAdd(concept.Text, concept);
        item.Concepts = content.Select(text => old.TryGetValue(text, out var kept) ? kept : new ItemConcept { Text = text }).ToList();
        Embed(item.Concepts);
        // A new schedule's reminders count from now: one already past
        // is not fired late.
        if (!schedule.Equals(item.Schedule))
            item.RemindedThrough = now;
        item.Schedule = schedule;
        item.Priority = priority;
        item.Touched = now;
        Store.Update(item);
    }

    /// <summary>Whether every reminder has something to count from: a
    /// relative one ("remind me", "10 minutes before", "overdue") needs
    /// the item to have a date.</summary>
    private static bool Reachable(Schedule schedule) =>
        schedule.Date is not null || !schedule.Reminders.Any(r => r.Relative);

    /// <summary>
    /// The system's default reminders, added to a schedule that has
    /// none of their kind: the reminder before, when the item gains a
    /// time it did not have in <paramref name="was"/>; the overdue one,
    /// when it gains a date. So a default the user took off an item is
    /// not put back by the next edit.
    /// </summary>
    public Schedule WithDefaults(Schedule schedule, Schedule was)
    {
        var settings = Store.Settings;
        var reminders = schedule.Reminders.ToList();
        if (settings.DefaultReminder is { } before && schedule.Time is not null && was.Time is null
            && !reminders.Any(r => !r.Overdue))
            reminders.Insert(0, before);
        if (settings.DefaultOverdue is { } after && schedule.Date is not null && was.Date is null
            && !reminders.Any(r => r.Overdue))
            reminders.Add(after);
        return reminders.Count == schedule.Reminders.Count ? schedule : schedule with { Reminders = reminders };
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
            parts.Add(ReminderWords(reminder));
        return string.Join(", ", parts);
    }

    /// <summary>A reminder in the When box's words, which parse back to
    /// it: "remind me 5 minutes before", "overdue 2 hours every day".</summary>
    public string ReminderWords(Reminder reminder)
    {
        if (reminder.At is { } at)
            return reminder.On is { } on
                ? $"remind me {Reading.Date(on, Today)} at {Reading.Time(at)}"
                : $"remind me at {Reading.Time(at)}";
        if (reminder.After is { } after)
            return Overdue(after, reminder.Every);
        return reminder.Before is { } before && before > TimeSpan.Zero
            ? $"remind me {Span(before)} before"
            : "remind me";
    }

    /// <summary>"overdue", "overdue 2 hours", "overdue every day".</summary>
    private static string Overdue(TimeSpan after, TimeSpan? every)
    {
        var words = after > TimeSpan.Zero ? $"overdue {Span(after)}" : "overdue";
        return every is { } step ? $"{words} {Every(step)}" : words;
    }

    /// <summary>"every day", "every 2 hours".</summary>
    public static string Every(TimeSpan step)
    {
        var span = Span(step);
        return span.StartsWith("1 ", StringComparison.Ordinal) ? "every " + span[2..] : "every " + span;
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
        var schedule = Parser.Schedule(metas, Now);
        return Reachable(schedule) ? (schedule, null) : (null, NeedsWhen);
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
        if (reminder.After is { } after)
            return Overdue(after, reminder.Every);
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

    /// <summary>Give concepts vectors without waiting: the system's own
    /// for the text when it has one, otherwise inline from the model when
    /// it is ready, a few milliseconds each, so an add is one tick. What
    /// neither can give waits for <see cref="Pump"/>.</summary>
    private void Embed(IEnumerable<ItemConcept> concepts)
    {
        var model = Model;
        foreach (var concept in concepts)
        {
            if (Attach(concept, model, stored: false) || !ModelReady)
                continue;
            if (_embeddings.Embed(model, concept.Text) is not { } v)
                continue;
            var (vector, scale) = Vectors.Quantize(v);
            Store.PutVectors(model, [(concept.Text, vector, scale)]);
            Attach(concept, model, stored: false);
        }
    }

    /// <summary>Point a concept at the system's vector for its text
    /// under <paramref name="model"/>. False when there is none.
    /// <paramref name="stored"/> is whether the concept is in the store
    /// already, where the ranker may have it without this vector.</summary>
    private bool Attach(ItemConcept concept, string model, bool stored = true)
    {
        if (concept.Vector is not null && concept.Model == model)
            return true;
        if (!Store.TryGetVector(model, concept.Text, out var vector, out var scale))
            return false;
        (concept.Vector, concept.Scale, concept.Model) = (vector, scale, model);
        if (stored)
            _vectorVersion++;
        return true;
    }

    /// <summary>A query concept's vector under this system's model: the
    /// system's own when an item says the same thing, otherwise the
    /// model's, which is the query's alone and is not kept.</summary>
    private (sbyte[] Vector, float Scale)? QueryVector(string text, string model)
    {
        if (Store.TryGetVector(model, text, out var vector, out var scale))
            return (vector, scale);
        if (ModelReady && _embeddings.Embed(model, text) is { } v)
            return Vectors.Quantize(v);
        return null;
    }

    /// <summary>A content concept with a vector from this system's
    /// model: itself when it has one, a copy with one when there is one
    /// to give - so a concept committed before the model was ready, or
    /// under another model, gets one at the next rank.</summary>
    public BeltConcept Vectorize(BeltConcept concept)
    {
        var model = Model;
        if (concept.Filter is not null || concept.Vector is not null && concept.Model == model)
            return concept;
        if (QueryVector(concept.Text, model) is not { } found)
            return concept;
        return concept with { Vector = found.Vector, Scale = found.Scale, Model = model };
    }

    private QueryConcept Typing(string text)
    {
        var model = Model;
        if (_typing is not { } last || last.Text != text || last.Model != model)
            _typing = QueryVector(text, model) is { } found ? (text, model, found.Vector, found.Scale) : null;
        return _typing is { } now ? new QueryConcept(text, 1, now.Vector, now.Scale) : new QueryConcept(text, 1);
    }

    /// <summary>
    /// Background work, called from the instance's ticker: ask for the
    /// model once, point concepts at vectors the system already has, and
    /// embed the texts it lacks, a batch at a time on a worker, each text
    /// once however many items say it. The texts are copied before the
    /// worker starts and the vectors applied here, on the app thread, so
    /// the store is touched from one thread only. True when vectors
    /// landed, so the list's order may have changed.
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
        var landed = false;
        if (_batch is { IsCompleted: true } done)
        {
            _batch = null;
            if (done.IsCompletedSuccessfully && _batchModel == model && done.Result.Count > 0)
            {
                Store.PutVectors(model, done.Result.Select(r =>
                {
                    var (vector, scale) = Vectors.Quantize(r.Vector);
                    return (r.Text, vector, scale);
                }));
                landed = true;
            }
        }
        if (!landed && _batch is null && _settled == (Store.Version, model))
            return false;
        var waiting = new List<string>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var concept in Store.Items.SelectMany(i => i.Concepts))
        {
            if (concept.Vector is not null && concept.Model == model)
                continue;
            if (Attach(concept, model))
                landed = true;
            else if (waiting.Count < 64 && keys.Add(SystemStore.VectorKey(concept.Text)))
                waiting.Add(concept.Text);
        }
        _settled = waiting.Count == 0 ? (Store.Version, model) : null;
        if (_batch is null && state == EmbeddingState.Ready && waiting.Count > 0)
        {
            var embeddings = _embeddings;
            _batchModel = model;
            _batch = Task.Run(() =>
            {
                var results = new List<(string, float[])>();
                foreach (var text in waiting)
                    if (embeddings.Embed(model, text) is { } v)
                        results.Add((text, v));
                return results;
            });
        }
        return landed;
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
        return _ranker.Rank(Store, new Query(content, filters), Now, Store.Settings.MaxResults,
            cosine => _embeddings.Similarity(model, cosine), _vectorVersion);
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
