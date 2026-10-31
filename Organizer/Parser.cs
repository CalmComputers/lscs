using System.Text.RegularExpressions;

namespace Lightspeed.Organizer;

/// <summary>Where a concept was typed: the Add box, where metadata is
/// what the item carries, or the sort list, where it is a filter and a
/// few words mean something only there ("overdue", "archived").</summary>
public enum ParseMode
{
    Add,
    Query,
}

/// <summary>What one concept said about time and priority. Every part
/// is optional; the Add box merges a line's concepts into one item's
/// schedule (<see cref="Parser.Schedule"/>), and the sort list turns
/// them into filters.</summary>
public sealed class Meta
{
    public DateOnly? Date { get; set; }
    public TimeOnly? Time { get; set; }

    /// <summary>The time a date word implies when no time is given:
    /// "tonight" is today at 8 pm.</summary>
    public TimeOnly? DefaultTime { get; set; }

    public bool AllDay { get; set; }
    public Recurrence? Recurrence { get; set; }

    /// <summary>The first date the series no longer reaches.</summary>
    public DateOnly? Until { get; set; }

    public int? Count { get; set; }
    public TimeSpan? Duration { get; set; }
    public List<Reminder> Reminders { get; } = [];
    public Priority? Priority { get; set; }

    /// <summary>A span of days a query word names, start inclusive and
    /// end exclusive: "this week", "next month". In the Add box the
    /// item takes the span's first day that is not past.</summary>
    public (DateOnly From, DateOnly To)? Range { get; set; }

    public bool Overdue { get; set; }
    public bool Archived { get; set; }

    internal bool Meaningful =>
        Date is not null || Time is not null || AllDay || Recurrence is not null || Until is not null
        || Count is not null || Duration is not null || Reminders.Count > 0 || Priority is not null
        || Range is not null || Overdue || Archived;
}

/// <summary>
/// The organizer's language for time and priority: "tomorrow 2 pm",
/// "every other friday", "remind me 10 minutes before", "high
/// priority", forgiving of spelling. A concept becomes metadata only
/// when the grammar consumes every token in it; otherwise it is
/// content and is embedded (docs/organizer.md,
/// section 6). Parsing is a pure function of the text and the moment
/// it is read at.
/// </summary>
public static class Parser
{
    // ── Vocabulary ──

    private static readonly Dictionary<string, DayOfWeek> Weekdays = new()
    {
        ["monday"] = DayOfWeek.Monday, ["mon"] = DayOfWeek.Monday,
        ["tuesday"] = DayOfWeek.Tuesday, ["tue"] = DayOfWeek.Tuesday, ["tues"] = DayOfWeek.Tuesday,
        ["wednesday"] = DayOfWeek.Wednesday, ["wed"] = DayOfWeek.Wednesday,
        ["thursday"] = DayOfWeek.Thursday, ["thu"] = DayOfWeek.Thursday, ["thur"] = DayOfWeek.Thursday, ["thurs"] = DayOfWeek.Thursday,
        ["friday"] = DayOfWeek.Friday, ["fri"] = DayOfWeek.Friday,
        ["saturday"] = DayOfWeek.Saturday, ["sat"] = DayOfWeek.Saturday,
        ["sunday"] = DayOfWeek.Sunday, ["sun"] = DayOfWeek.Sunday,
    };

    private static readonly Dictionary<string, DayOfWeek> PluralWeekdays = new()
    {
        ["mondays"] = DayOfWeek.Monday, ["tuesdays"] = DayOfWeek.Tuesday,
        ["wednesdays"] = DayOfWeek.Wednesday, ["thursdays"] = DayOfWeek.Thursday,
        ["fridays"] = DayOfWeek.Friday, ["saturdays"] = DayOfWeek.Saturday, ["sundays"] = DayOfWeek.Sunday,
    };

    private static readonly Dictionary<string, int> Months = new()
    {
        ["january"] = 1, ["jan"] = 1, ["february"] = 2, ["feb"] = 2, ["march"] = 3, ["mar"] = 3,
        ["april"] = 4, ["apr"] = 4, ["may"] = 5, ["june"] = 6, ["jun"] = 6, ["july"] = 7, ["jul"] = 7,
        ["august"] = 8, ["aug"] = 8, ["september"] = 9, ["sep"] = 9, ["sept"] = 9,
        ["october"] = 10, ["oct"] = 10, ["november"] = 11, ["nov"] = 11, ["december"] = 12, ["dec"] = 12,
    };

    private static readonly Dictionary<string, int> NumberWords = new()
    {
        ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6,
        ["seven"] = 7, ["eight"] = 8, ["nine"] = 9, ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12,
        ["fifteen"] = 15, ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50,
    };

    private static readonly Dictionary<string, TimeOnly> TimesOfDay = new()
    {
        ["noon"] = new(12, 0), ["midday"] = new(12, 0), ["midnight"] = new(0, 0),
        ["morning"] = new(9, 0), ["afternoon"] = new(14, 0), ["evening"] = new(19, 0), ["night"] = new(20, 0),
    };

    private enum Unit { Minute, Hour, Day, Week, Month, Year }

    private static readonly Dictionary<string, Unit> Units = new()
    {
        ["minute"] = Unit.Minute, ["minutes"] = Unit.Minute, ["min"] = Unit.Minute, ["mins"] = Unit.Minute,
        ["hour"] = Unit.Hour, ["hours"] = Unit.Hour, ["hr"] = Unit.Hour, ["hrs"] = Unit.Hour,
        ["day"] = Unit.Day, ["days"] = Unit.Day, ["week"] = Unit.Week, ["weeks"] = Unit.Week,
        ["month"] = Unit.Month, ["months"] = Unit.Month, ["year"] = Unit.Year, ["years"] = Unit.Year,
    };

    private static readonly Dictionary<string, Priority> PriorityWords = new()
    {
        ["high"] = Organizer.Priority.High, ["urgent"] = Organizer.Priority.High,
        ["medium"] = Organizer.Priority.Medium, ["med"] = Organizer.Priority.Medium,
        ["low"] = Organizer.Priority.Low,
    };

    private static readonly string[] OtherWords =
    [
        "today", "tomorrow", "yesterday", "tonight", "this", "next", "week", "weekend", "weekends",
        "weekday", "weekdays", "every", "other", "daily", "weekly", "fortnightly", "monthly", "yearly",
        "annually", "until", "till", "til", "times", "for", "in", "at", "on", "the", "of", "by", "due",
        "from", "starting", "and", "remind", "reminder", "me", "before", "after", "early", "hourly", "a", "an",
        "half", "am", "pm",
        "all", "allday", "priority", "pri", "overdue", "archived", "archive", "done", "completed",
        "o'clock", "oclock", "p1", "p2", "p3",
    ];

    /// <summary>Forms neither spelling key reaches, and shorthands.</summary>
    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["tmr"] = "tomorrow", ["tmrw"] = "tomorrow", ["tmw"] = "tomorrow", ["tomoz"] = "tomorrow",
        ["tonite"] = "tonight", ["nite"] = "night", ["weds"] = "wednesday",
    };

    /// <summary>The words a misspelling may become: full words, not the
    /// abbreviations, so "mone" is never corrected to "mon".</summary>
    private static readonly string[] Abbreviations =
    [
        "mon", "tue", "tues", "wed", "thu", "thur", "thurs", "fri", "sat", "sun", "jan", "feb", "mar",
        "apr", "jun", "jul", "aug", "sep", "sept", "oct", "nov", "dec", "min", "mins", "hr", "hrs",
        "med", "pri", "til", "a", "an", "am", "pm", "me", "at", "on", "in", "of", "by", "p1", "p2", "p3",
    ];

    internal static readonly Spelling Speller = BuildSpelling();

    private static Spelling BuildSpelling()
    {
        var all = Weekdays.Keys.Concat(PluralWeekdays.Keys).Concat(Months.Keys).Concat(NumberWords.Keys)
            .Concat(TimesOfDay.Keys).Concat(Units.Keys).Concat(PriorityWords.Keys).Concat(OtherWords)
            .ToHashSet();
        var targets = all.Where(w => !Abbreviations.Contains(w));
        return new Spelling(all, targets, Aliases);
    }

    // ── Tokens ──

    internal readonly record struct Token(string Word, int? Number = null, bool Ordinal = false,
        (int Hour, int Minute)? Clock = null, (int A, int B, int? C)? Slash = null)
    {
        public bool Is(string word) => Number is null && Clock is null && Slash is null && Word == word;
        public bool IsWord => Number is null && Clock is null && Slash is null;
    }

    private static readonly Regex Piece = new(
        @"(?<clock>\d{1,2}:\d{2})|(?<slash>\d{1,2}/\d{1,2}(?:/\d{2,4})?)|(?<ord>\d{1,2})(?:st|nd|rd|th)(?![a-z])|(?<num>\d+)|(?<word>[a-z][a-z']*)",
        RegexOptions.CultureInvariant);

    internal static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var lower = text.ToLowerInvariant().Replace("a.m.", "am").Replace("p.m.", "pm");
        foreach (var raw in lower.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw is "p1" or "p2" or "p3")
            {
                tokens.Add(new Token(raw));
                continue;
            }
            foreach (Match m in Piece.Matches(raw))
            {
                if (m.Groups["clock"].Success)
                {
                    var parts = m.Value.Split(':');
                    tokens.Add(new Token(m.Value, Clock: (int.Parse(parts[0]), int.Parse(parts[1]))));
                }
                else if (m.Groups["slash"].Success)
                {
                    var parts = m.Value.Split('/');
                    tokens.Add(new Token(m.Value, Slash: (int.Parse(parts[0]), int.Parse(parts[1]),
                        parts.Length > 2 ? int.Parse(parts[2]) : null)));
                }
                else if (m.Groups["ord"].Success)
                    tokens.Add(new Token(m.Value, Number: int.Parse(m.Groups["ord"].Value), Ordinal: true));
                else if (m.Groups["num"].Success)
                    tokens.Add(int.TryParse(m.Value, out var n) ? new Token(m.Value, Number: n) : new Token(m.Value));
                else
                    tokens.Add(new Token(m.Value));
            }
        }
        return tokens;
    }

    // ── Entry points ──

    /// <summary>Parse one concept: its metadata, or null when it is
    /// content. A raw concept (typed inside double quotes) is always
    /// content and never reaches here.</summary>
    public static Meta? Parse(string concept, DateTime now, ParseMode mode)
    {
        var tokens = Tokenize(concept);
        if (tokens.Count == 0)
            return null;
        // Correct every word first; a word nothing in the vocabulary
        // stands for cannot be consumed, so the concept is content.
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (!token.IsWord)
                continue;
            if (Speller.Correct(token.Word) is not { } word)
                return null;
            tokens[i] = NumberWords.TryGetValue(word, out var n) ? new Token(word, Number: n) : new Token(word);
        }
        // An abbreviation alone is too likely to be content: "sun" is
        // a star before it is a Sunday. Said with something else
        // ("sun 2 pm") it is grammar.
        if (tokens.Count == 1 && tokens[0].IsWord && Abbreviations.Contains(tokens[0].Word)
            && tokens[0].Word is not ("p1" or "p2" or "p3"))
            return null;
        var state = new State(tokens, now, mode);
        return state.Run() ? state.Meta : null;
    }

    /// <summary>
    /// One item's schedule from the metadata of its concepts, at
    /// <paramref name="now"/>. Later concepts override earlier ones;
    /// reminders accumulate. The rules that fill what was not said: a
    /// time with no date is today if still ahead, else tomorrow; a
    /// recurrence with no date starts at its first occurrence from
    /// today, and one with a date at its first occurrence from that
    /// date; a span ("next week") gives its first day not yet past; a
    /// reminder at a moment of its own gives that moment. Reminders
    /// that count from the item's time are kept even when nothing
    /// gives it one: the caller refuses those (<see cref="Session.Add"/>).
    /// </summary>
    public static Schedule Schedule(IEnumerable<Meta> metas, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        DateOnly? date = null;
        TimeOnly? time = null, defaultTime = null;
        var allDay = false;
        Recurrence? rule = null;
        DateOnly? until = null;
        int? count = null;
        TimeSpan? duration = null;
        var reminders = new List<Reminder>();
        foreach (var meta in metas)
        {
            if (meta.Range is { } range)
                date = range.From > today ? range.From : today;
            if (meta.Date is not null)
                date = meta.Date;
            if (meta.Time is not null)
            {
                time = meta.Time;
                allDay = false;
            }
            if (meta.DefaultTime is not null)
                defaultTime = meta.DefaultTime;
            if (meta.AllDay)
            {
                allDay = true;
                time = null;
            }
            rule = meta.Recurrence ?? rule;
            until = meta.Until ?? until;
            count = meta.Count ?? count;
            duration = meta.Duration ?? duration;
            reminders.AddRange(meta.Reminders);
        }
        if (time is null && !allDay)
            time = defaultTime;

        if (rule is not null)
        {
            rule = rule with { Until = until ?? rule.Until, Count = count ?? rule.Count };
            var start = date ?? today;
            // An anchor from the start, so the first occurrence is found
            // from it; then the anchor moves to that occurrence, which is
            // what intervals count from.
            var anchored = rule with { Anchor = start, Until = null };
            var first = anchored.Next(start) ?? start;
            if (date is null && time is { } t && first == today && t <= TimeOnly.FromDateTime(now))
                first = anchored.Next(today.AddDays(1)) ?? first;
            rule = rule with { Anchor = first };
            date = first;
        }
        else if (date is null && time is { } t)
            date = t > TimeOnly.FromDateTime(now) ? today : today.AddDays(1);
        else if (date is null && reminders.FirstOrDefault(r => r.At is not null) is { At: { } at } own)
        {
            // A reminder at a moment of its own, on an item with no
            // when, is the item's when: "remind me in 10 minutes" is due
            // in 10 minutes and reminded then. An all-day item takes
            // only the day.
            date = own.On ?? (at > TimeOnly.FromDateTime(now) ? today : today.AddDays(1));
            if (!allDay)
            {
                time = at;
                reminders[reminders.IndexOf(own)] = new Reminder(Before: TimeSpan.Zero);
            }
        }

        if (date is null)
            return new Schedule { Duration = duration, Reminders = reminders };
        return new Schedule
        {
            Date = date,
            Time = time,
            Recurrence = rule,
            Duration = duration,
            Reminders = reminders,
        };
    }

    // ── The grammar ──

    private sealed class State
    {
        private readonly List<Token> _t;
        private readonly DateTime _now;
        private readonly DateOnly _today;
        private readonly ParseMode _mode;
        private int _p;

        public Meta Meta { get; } = new();

        public State(List<Token> tokens, DateTime now, ParseMode mode)
        {
            _t = tokens;
            _now = now;
            _today = DateOnly.FromDateTime(now);
            _mode = mode;
        }

        public bool Run()
        {
            while (_p < _t.Count)
            {
                var at = _p;
                if (!(Filler() || PriorityPhrase() || Remind() || Every() || UntilPhrase() || TimesPhrase()
                      || ForDuration() || AllDayPhrase() || QueryWord() || DatePhrase() || TimePhrase()))
                {
                    _p = at;
                    return false;
                }
            }
            return Meta.Meaningful;
        }

        private Token? Peek(int ahead = 0) => _p + ahead < _t.Count ? _t[_p + ahead] : null;

        private bool Accept(string word)
        {
            if (Peek() is { } t && t.Is(word))
            {
                _p++;
                return true;
            }
            return false;
        }

        private bool AcceptAny(out string word, params string[] words)
        {
            if (Peek() is { } t && t.IsWord && words.Contains(t.Word))
            {
                word = t.Word;
                _p++;
                return true;
            }
            word = "";
            return false;
        }

        private bool Try(Func<bool> rule)
        {
            var at = _p;
            if (rule())
                return true;
            _p = at;
            return false;
        }

        /// <summary>A slot may be said once per concept: "tomorrow
        /// friday" is not a date.</summary>
        private static bool Once<T>(T? current) where T : struct => current is null;

        // Words that carry nothing but read naturally: "due on the 4th".
        private bool Filler()
        {
            if (Peek() is not { } t || !t.IsWord || t.Word is not ("on" or "the" or "of" or "by" or "due" or "from" or "starting"))
                return false;
            // A filler must lead somewhere; one at the end is not grammar.
            if (_p + 1 >= _t.Count)
                return false;
            _p++;
            return true;
        }

        private bool PriorityPhrase() => Try(() =>
        {
            if (Peek() is not { } t || !t.IsWord || Meta.Priority is not null)
                return false;
            if (t.Word is "p1" or "p2" or "p3")
            {
                _p++;
                Meta.Priority = t.Word switch { "p1" => Priority.High, "p2" => Priority.Medium, _ => Priority.Low };
                return true;
            }
            if (PriorityWords.TryGetValue(t.Word, out var level))
            {
                _p++;
                _ = Accept("priority") || Accept("pri");
                Meta.Priority = level;
                return true;
            }
            if (t.Word is "priority" or "pri")
            {
                _p++;
                if (Peek() is { } next && next.IsWord && PriorityWords.TryGetValue(next.Word, out level))
                {
                    _p++;
                    Meta.Priority = level;
                    return true;
                }
            }
            return false;
        });

        private bool Remind() => Try(() =>
        {
            // "overdue", "overdue 2 hours", "overdue every day", "overdue
            // by an hour every 2 hours": from when the item falls
            // overdue. In a query "overdue" is the filter instead.
            if (_mode == ParseMode.Add && Accept("overdue"))
            {
                Accept("by");
                var after = Amount(out var late) ? late : TimeSpan.Zero;
                Meta.Reminders.Add(new Reminder(After: after, Every: Repeat(out var step) ? step : null));
                return true;
            }
            if (!(Accept("remind") || Accept("reminder")))
                return false;
            Accept("me");
            // "remind me 10 minutes before", "remind me 2 hours after"
            var at = _p;
            if (Amount(out var span) && (Accept("before") || Accept("early")))
            {
                Meta.Reminders.Add(new Reminder(Before: span));
                return true;
            }
            _p = at;
            if (Amount(out span) && Accept("after"))
            {
                Meta.Reminders.Add(new Reminder(After: span, Every: Repeat(out var step) ? step : null));
                return true;
            }
            _p = at;
            // "remind me in 10 minutes": a moment from now.
            if (Accept("in") && Amount(out span))
            {
                var when = _now + span;
                Meta.Reminders.Add(new Reminder(At: new TimeOnly(when.Hour, when.Minute), On: DateOnly.FromDateTime(when)));
                return true;
            }
            _p = at;
            // "remind me tomorrow at 9", "remind me at 9", "remind me friday"
            DateOnly? on = null;
            Accept("on");
            if (DateValue(out var date, out _))
                on = date;
            if (Clock(out var time))
            {
                if (on is null && DateValue(out date, out _))
                    on = date;
                Meta.Reminders.Add(new Reminder(At: time, On: on));
                return true;
            }
            if (on is { } day)
            {
                Meta.Reminders.Add(new Reminder(At: Reminder.AllDayBase, On: day));
                return true;
            }
            _p = at;
            Meta.Reminders.Add(new Reminder(Before: TimeSpan.Zero));
            return true;
        });

        /// <summary>How often a reminder repeats: "every day", "every 2
        /// hours", "every other day", "daily", "hourly".</summary>
        private bool Repeat(out TimeSpan span)
        {
            span = default;
            var at = _p;
            if (Accept("daily"))
            {
                span = TimeSpan.FromDays(1);
                return true;
            }
            if (Accept("hourly"))
            {
                span = TimeSpan.FromHours(1);
                return true;
            }
            if (!Accept("every"))
                return false;
            var n = 1;
            if (Accept("other"))
                n = 2;
            else if (Peek() is { Number: { } k } && !Peek()!.Value.Ordinal && k > 0)
            {
                n = k;
                _p++;
            }
            if (Peek() is not { } t || !t.IsWord || !Units.TryGetValue(t.Word, out var unit) || unit > Unit.Week)
            {
                _p = at;
                return false;
            }
            _p++;
            span = unit switch
            {
                Unit.Minute => TimeSpan.FromMinutes(n),
                Unit.Hour => TimeSpan.FromHours(n),
                Unit.Day => TimeSpan.FromDays(n),
                _ => TimeSpan.FromDays(7 * n),
            };
            return true;
        }

        private bool Every() => Try(() =>
        {
            if (Meta.Recurrence is not null || Peek() is not { } t || !t.IsWord)
                return false;
            switch (t.Word)
            {
                case "daily":
                    _p++;
                    Meta.Recurrence = new Recurrence(Frequency.Daily);
                    return true;
                case "weekly":
                    _p++;
                    Meta.Recurrence = new Recurrence(Frequency.Weekly);
                    return true;
                case "fortnightly":
                    _p++;
                    Meta.Recurrence = new Recurrence(Frequency.Weekly, 2);
                    return true;
                case "monthly":
                    _p++;
                    Meta.Recurrence = new Recurrence(Frequency.Monthly);
                    return true;
                case "yearly" or "annually":
                    _p++;
                    Meta.Recurrence = new Recurrence(Frequency.Yearly);
                    return true;
                case "weekdays":
                    _p++;
                    Meta.Recurrence = Weekly(1, WorkWeek);
                    return true;
                case "weekends":
                    _p++;
                    Meta.Recurrence = Weekly(1, [DayOfWeek.Saturday, DayOfWeek.Sunday]);
                    return true;
            }
            if (PluralWeekdays.ContainsKey(t.Word))
            {
                Meta.Recurrence = Weekly(1, DayList(plural: true));
                return true;
            }
            if (!Accept("every"))
                return false;
            var interval = 1;
            if (Accept("other"))
                interval = 2;
            else if (Peek() is { Number: { } n } && !Peek()!.Value.Ordinal && n > 0)
            {
                interval = n;
                _p++;
            }
            if (Peek() is not { } what || !what.IsWord)
                return false;
            if (Units.TryGetValue(what.Word, out var unit) && unit >= Unit.Day)
            {
                _p++;
                Meta.Recurrence = unit switch
                {
                    Unit.Day => new Recurrence(Frequency.Daily, interval),
                    Unit.Week => new Recurrence(Frequency.Weekly, interval),
                    Unit.Month => new Recurrence(Frequency.Monthly, interval),
                    _ => new Recurrence(Frequency.Yearly, interval),
                };
                return true;
            }
            if (what.Word is "weekday" or "weekdays")
            {
                _p++;
                Meta.Recurrence = Weekly(interval, WorkWeek);
                return true;
            }
            if (what.Word is "weekend" or "weekends")
            {
                _p++;
                Meta.Recurrence = Weekly(interval, [DayOfWeek.Saturday, DayOfWeek.Sunday]);
                return true;
            }
            var days = DayList(plural: false);
            if (days.Count == 0)
                return false;
            Meta.Recurrence = Weekly(interval, days);
            return true;
        });

        private static readonly DayOfWeek[] WorkWeek =
            [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

        private static Recurrence Weekly(int interval, IReadOnlyList<DayOfWeek> days) =>
            new(Frequency.Weekly, interval) { Days = days.Distinct().OrderBy(d => ((int)d + 6) % 7).ToArray() };

        /// <summary>"monday and friday", "mon wed fri", "mondays".</summary>
        private List<DayOfWeek> DayList(bool plural)
        {
            var days = new List<DayOfWeek>();
            var table = plural ? PluralWeekdays : Weekdays;
            while (Peek() is { } t && t.IsWord)
            {
                if (table.TryGetValue(t.Word, out var day) || PluralWeekdays.TryGetValue(t.Word, out day))
                {
                    days.Add(day);
                    _p++;
                }
                else if (t.Word == "and" && days.Count > 0 && Peek(1) is { } n && n.IsWord
                         && (Weekdays.ContainsKey(n.Word) || PluralWeekdays.ContainsKey(n.Word)))
                    _p++;
                else
                    break;
            }
            return days;
        }

        private bool UntilPhrase() => Try(() =>
        {
            if (Meta.Until is not null || !(Accept("until") || Accept("till") || Accept("til")))
                return false;
            // A month alone is until its first day: "until december"
            // stops before December.
            if (Peek() is { } t && t.IsWord && Months.TryGetValue(t.Word, out var month)
                && !(Peek(1) is { Number: <= 31 }))
            {
                _p++;
                var year = month > _today.Month ? _today.Year : _today.Year + 1;
                if (Peek() is { Number: { } y } && y >= 1900)
                {
                    year = y;
                    _p++;
                }
                Meta.Until = new DateOnly(year, month, 1);
                return true;
            }
            if (!DateValue(out var date, out _))
                return false;
            // A day is until the end of it.
            Meta.Until = date.AddDays(1);
            return true;
        });

        private bool TimesPhrase() => Try(() =>
        {
            Accept("for");
            if (Peek() is not { Number: { } n } || Peek()!.Value.Ordinal || Meta.Count is not null)
                return false;
            _p++;
            if (!Accept("times"))
                return false;
            Meta.Count = n;
            return true;
        });

        private bool ForDuration() => Try(() =>
        {
            if (Meta.Duration is not null || !Accept("for"))
                return false;
            if (!Amount(out var span))
                return false;
            Meta.Duration = span;
            return true;
        });

        /// <summary>"10 minutes", "an hour", "half an hour", "2 days".</summary>
        private bool Amount(out TimeSpan span)
        {
            span = default;
            var at = _p;
            double n;
            if (Accept("half"))
            {
                if (!(Accept("an") || Accept("a")))
                {
                    _p = at;
                    return false;
                }
                n = 0.5;
            }
            else if (Accept("a") || Accept("an"))
                n = 1;
            else if (Peek() is { Number: { } k } && !Peek()!.Value.Ordinal)
            {
                n = k;
                _p++;
            }
            else
                return false;
            if (Peek() is not { } t || !t.IsWord || !Units.TryGetValue(t.Word, out var unit) || unit > Unit.Week)
            {
                _p = at;
                return false;
            }
            _p++;
            span = unit switch
            {
                Unit.Minute => TimeSpan.FromMinutes(n),
                Unit.Hour => TimeSpan.FromHours(n),
                Unit.Day => TimeSpan.FromDays(n),
                _ => TimeSpan.FromDays(7 * n),
            };
            return true;
        }

        private bool AllDayPhrase() => Try(() =>
        {
            if (Accept("allday") || (Accept("all") && Accept("day")))
            {
                Meta.AllDay = true;
                return true;
            }
            return false;
        });

        private bool QueryWord()
        {
            if (_mode != ParseMode.Query || Peek() is not { } t || !t.IsWord)
                return false;
            switch (t.Word)
            {
                case "overdue":
                    _p++;
                    Meta.Overdue = true;
                    return true;
                case "archived" or "archive" or "done" or "completed":
                    _p++;
                    Meta.Archived = true;
                    return true;
                default:
                    return false;
            }
        }

        private bool DatePhrase() => Try(() =>
        {
            if (Meta.Date is not null || Meta.Range is not null)
                return false;
            // "in 3 days", "in 2 hours": from now.
            if (Accept("in"))
            {
                if (Accept("the"))
                {
                    // "in the morning"
                    if (Peek() is { } tod && tod.IsWord && TimesOfDay.TryGetValue(tod.Word, out var time)
                        && Meta.Time is null)
                    {
                        _p++;
                        Meta.Time = time;
                        return true;
                    }
                    return false;
                }
                if (!InAmount())
                    return false;
                return true;
            }
            // "2 hours", "3 days": an amount alone is from now, as if
            // "in" were said.
            if (Try(InAmount))
                return true;
            if (Try(SpanWord))
                return true;
            if (!DateValue(out var date, out var defaultTime))
                return false;
            Meta.Date = date;
            Meta.DefaultTime = defaultTime;
            // A time may follow directly: "tomorrow 2 pm".
            if (Meta.Time is null && Clock(out var clock))
                Meta.Time = clock;
            return true;
        });

        private bool InAmount()
        {
            double n;
            if (Accept("a") || Accept("an"))
                n = 1;
            else if (Peek() is { Number: { } k } && !Peek()!.Value.Ordinal)
            {
                n = k;
                _p++;
            }
            else
                return false;
            if (Peek() is not { } t || !t.IsWord || !Units.TryGetValue(t.Word, out var unit))
                return false;
            _p++;
            var whole = (int)n;
            switch (unit)
            {
                case Unit.Minute or Unit.Hour:
                    if (Meta.Time is not null)
                        return false;
                    var when = _now + (unit == Unit.Minute ? TimeSpan.FromMinutes(n) : TimeSpan.FromHours(n));
                    Meta.Date = DateOnly.FromDateTime(when);
                    Meta.Time = new TimeOnly(when.Hour, when.Minute);
                    return true;
                case Unit.Day:
                    Meta.Date = _today.AddDays(whole);
                    return true;
                case Unit.Week:
                    Meta.Date = _today.AddDays(7 * whole);
                    return true;
                case Unit.Month:
                    Meta.Date = _today.AddMonths(whole);
                    return true;
                default:
                    Meta.Date = _today.AddYears(whole);
                    return true;
            }
        }

        /// <summary>"this week", "next week", "this month", "next
        /// month", "this weekend", "weekend", "next weekend".</summary>
        private bool SpanWord()
        {
            var next = false;
            var said = true;
            if (Accept("next"))
                next = true;
            else
                said = Accept("this");
            if (Peek() is not { } t || !t.IsWord)
                return false;
            // "week" and "month" alone are words, not spans.
            if (!said && t.Word is "week" or "month")
                return false;
            switch (t.Word)
            {
                case "week":
                {
                    _p++;
                    var monday = Recurrence.MondayOf(_today).AddDays(next ? 7 : 0);
                    Meta.Range = (monday, monday.AddDays(7));
                    return true;
                }
                case "month":
                {
                    _p++;
                    var first = new DateOnly(_today.Year, _today.Month, 1).AddMonths(next ? 1 : 0);
                    Meta.Range = (first, first.AddMonths(1));
                    return true;
                }
                case "weekend":
                {
                    _p++;
                    var saturday = Coming(DayOfWeek.Saturday).AddDays(next ? 7 : 0);
                    // On a Sunday, "this weekend" is the one under way.
                    if (!next && _today.DayOfWeek == DayOfWeek.Sunday)
                        saturday = _today.AddDays(-1);
                    Meta.Range = (saturday, saturday.AddDays(2));
                    return true;
                }
                default:
                    return false;
            }
        }

        /// <summary>The coming such weekday: today when today is one,
        /// so 0 to 6 days ahead.</summary>
        private DateOnly Coming(DayOfWeek day) => _today.AddDays(((int)day - (int)_today.DayOfWeek + 7) % 7);

        /// <summary>
        /// A date: today, tomorrow, yesterday, tonight; a weekday, the
        /// coming one, "this" the same, "next" seven days after it; a
        /// month and day in either order, with or without a year; the
        /// 4th; a day/month/year in British order. A date with no year
        /// that has passed is next year's, except in a query, which
        /// means what it says.
        /// </summary>
        private bool DateValue(out DateOnly date, out TimeOnly? defaultTime)
        {
            date = default;
            defaultTime = null;
            var at = _p;
            if (Peek() is not { } t)
                return false;
            if (t.IsWord)
            {
                switch (t.Word)
                {
                    case "today":
                        _p++;
                        date = _today;
                        return true;
                    case "tomorrow":
                        _p++;
                        date = _today.AddDays(1);
                        return true;
                    case "yesterday":
                        _p++;
                        date = _today.AddDays(-1);
                        return true;
                    case "tonight":
                        _p++;
                        date = _today;
                        defaultTime = TimesOfDay["night"];
                        return true;
                }
                var next = false;
                if (Accept("next"))
                    next = true;
                else
                    Accept("this");
                if (Peek() is { } w && w.IsWord && Weekdays.TryGetValue(w.Word, out var day))
                {
                    _p++;
                    date = Coming(day).AddDays(next ? 7 : 0);
                    return true;
                }
                _p = at;
                if (Months.TryGetValue(t.Word, out var month))
                {
                    _p++;
                    Accept("the");
                    if (Peek() is { Number: { } d } && d is >= 1 and <= 31)
                    {
                        _p++;
                        return Finish(month, d, out date);
                    }
                    _p = at;
                    return false;
                }
                return false;
            }
            if (t.Slash is { } slash)
            {
                _p++;
                var year = slash.C is { } y ? (y < 100 ? 2000 + y : y) : (int?)null;
                if (!Valid(year ?? _today.Year, slash.B, slash.A))
                {
                    _p = at;
                    return false;
                }
                if (year is { } explicitYear)
                {
                    date = new DateOnly(explicitYear, slash.B, slash.A);
                    return true;
                }
                return Finish(slash.B, slash.A, out date, yearAllowed: false);
            }
            if (t.Number is { } dayNumber && dayNumber is >= 1 and <= 31)
            {
                _p++;
                Accept("of");
                if (Peek() is { } m && m.IsWord && Months.TryGetValue(m.Word, out var month))
                {
                    _p++;
                    return Finish(month, dayNumber, out date);
                }
                // "the 4th": this month's, or next month's once past.
                if (t.Ordinal)
                {
                    var candidate = new DateOnly(_today.Year, _today.Month, 1);
                    for (var i = 0; i < 13; i++, candidate = candidate.AddMonths(1))
                    {
                        if (dayNumber > DateTime.DaysInMonth(candidate.Year, candidate.Month))
                            continue;
                        date = new DateOnly(candidate.Year, candidate.Month, dayNumber);
                        if (date >= _today || _mode == ParseMode.Query)
                            return true;
                    }
                }
                _p = at;
                return false;
            }
            return false;
        }

        private bool Finish(int month, int day, out DateOnly date, bool yearAllowed = true)
        {
            date = default;
            if (yearAllowed && Peek() is { Number: { } y } && y >= 1900 && y <= 9999 && !Peek()!.Value.Ordinal)
            {
                _p++;
                if (!Valid(y, month, day))
                    return false;
                date = new DateOnly(y, month, day);
                return true;
            }
            if (!Valid(_today.Year, month, day) && !Valid(_today.Year + 1, month, day))
                return false;
            var year = _today.Year;
            if (!Valid(year, month, day) || (_mode == ParseMode.Add && new DateOnly(year, month, day) < _today))
                year++;
            while (!Valid(year, month, day))
                year++;
            date = new DateOnly(year, month, day);
            return true;
        }

        private static bool Valid(int year, int month, int day) =>
            month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month);

        private bool TimePhrase() => Try(() =>
        {
            if (Meta.Time is not null)
                return false;
            if (!Clock(out var time))
                return false;
            Meta.Time = time;
            // A date may follow: "2 pm tomorrow".
            if (Meta.Date is null && Meta.Range is null && DateValue(out var date, out _))
                Meta.Date = date;
            return true;
        });

        /// <summary>
        /// A clock time: "2 pm", "2:30pm", "14:00", noon, midnight,
        /// morning, afternoon, evening, night; "at 5" with no am or pm is
        /// afternoon for 1 to 7 and morning from 8, as people mean it.
        /// </summary>
        private bool Clock(out TimeOnly time)
        {
            time = default;
            var at = _p;
            var sawAt = Accept("at");
            if (Peek() is not { } t)
            {
                _p = at;
                return false;
            }
            if (t.IsWord && TimesOfDay.TryGetValue(t.Word, out time))
            {
                _p++;
                return true;
            }
            int hour, minute = 0;
            if (t.Clock is { } clock)
            {
                (hour, minute) = clock;
                _p++;
            }
            else if (t.Number is { } n && !t.Ordinal)
            {
                hour = n;
                _p++;
            }
            else
            {
                _p = at;
                return false;
            }
            if (minute > 59)
            {
                _p = at;
                return false;
            }
            if (Accept("am"))
            {
                if (hour is < 1 or > 12)
                {
                    _p = at;
                    return false;
                }
                hour %= 12;
            }
            else if (Accept("pm"))
            {
                if (hour is < 1 or > 12)
                {
                    _p = at;
                    return false;
                }
                hour = hour % 12 + 12;
            }
            else if (t.Clock is null && !sawAt && !(Accept("o'clock") || Accept("oclock")))
            {
                // A bare number is not a time without "at": "5" is content.
                _p = at;
                return false;
            }
            else if (t.Clock is null || (sawAt && hour <= 12))
            {
                Accept("o'clock");
                Accept("oclock");
                if (hour is >= 1 and <= 7)
                    hour += 12;
            }
            if (hour is < 0 or > 23)
            {
                _p = at;
                return false;
            }
            time = new TimeOnly(hour, minute);
            return true;
        }
    }
}
