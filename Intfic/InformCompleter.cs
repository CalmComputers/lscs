using System.Text;

namespace Lightspeed.Intfic;

/// <summary>What can be written at a place in an Inform 7 source: the
/// names of things, and phrases, which have places in them for other
/// names. It is what Inform itself knew at the last build that worked
/// (<see cref="GameIndex"/>), since only Inform can read Inform, and what
/// can be told of the source since (<see cref="InformSource"/>).
///
/// A name is of several words with nothing to mark its start, so what is
/// typed is everything since the last punctuation, and each name is
/// matched with as many of the last words of that as it can be.</summary>
internal sealed class InformCompleter : Completer
{
    protected override StringComparer Names => StringComparer.OrdinalIgnoreCase;

    // Inform has nothing for the shared parts to read.
    protected override FileSymbols Scan(string text) => FileSymbols.None;
    protected override string ReadFile(string path) => "";
    protected override IReadOnlyList<Symbol> BuiltIn => [];
    protected override (List<string> Files, List<string> Folders) Libraries(CompletionRequest request) => ([], []);
    protected override CompletionContext Context(CompletionRequest request, FileSymbols file, string text, int start, IReadOnlyDictionary<string, List<string>> supers) =>
        new(_ => null, null, [], []);
    protected override Func<Symbol, Call?> Calling(FileSymbols file, string text, int start) => _ => null;
    protected override IReadOnlyList<string> Parameters(string takes) => [];

    // A phrase has its places named in it as it goes in.
    public override string? Wanted(CompletionRequest request) => null;

    public override void Warm(CompletionRequest request)
    {
        _ = request.Index?.Items;
        SourceOf(request.Files, request.Index);
    }

    // ── What there is ──

    /// <summary>The last source read, since several things are asked of
    /// each.</summary>
    private static (string[] Texts, GameIndex? Index, InformSource Source)? _last;
    private static readonly Lock Reading = new();

    public static InformSource SourceOf(IReadOnlyList<GameText> files, GameIndex? index)
    {
        lock (Reading)
        {
            var texts = files.Select(f => f.Text).ToArray();
            if (_last is { } last && last.Index == index && last.Texts.SequenceEqual(texts)) return last.Source;
            var source = new InformSource([.. texts.SelectMany(InformExtension.Pieces)], index?.KindNames);
            _last = (texts, index, source);
            return source;
        }
    }

    /// <summary>The names the index can have: these are only in the
    /// source.</summary>
    public static bool Indexed(InformItem item) => item.What != "equation" && item.What.Split(',')[0] is not ("table column" or "action variable" or "rulebook variable" or "activity variable");

    /// <summary>Everything there is a name for at the cursor: those of the
    /// rule it is in first, and then those of the index, less what is no
    /// longer in the source, with what is new there.</summary>
    /// <param name="writing">Whether the sentence at the cursor is being
    /// written, and not only read, so that it gives no names yet.</param>
    private static List<InformItem> Items(CompletionRequest request, bool writing)
    {
        var source = SourceOf(request.Files, request.Index);
        var record = request.Index?.Record?.Names;
        // Phrases for different kinds of thing can have the same words.
        var known = (request.Index?.Items ?? []).GroupBy(i => i.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        if (record is not null)
            foreach (var (key, was) in record)
                if (!source.Names.ContainsKey(key) && known.TryGetValue(key, out var gone) && (was.Sure || gone[0].Rank == 0)) known.Remove(key);
        foreach (var declared in source.At(request.Current, request.Cursor, writing))
        {
            var was = record is not null && record.TryGetValue(declared.Key, out var had) ? had.What : null;
            // A build knew better: that it is no name, or what it is.
            if (was == declared.Item.What && Indexed(declared.Item)) continue;
            if (known.ContainsKey(declared.Key) && (was is null || !declared.Sure)) continue;
            known[declared.Key] = [declared.Item];
        }
        var text = request.Files[request.Current].Text;
        var locals = InformSource.Locals(text, 0, request.Cursor);
        foreach (var local in locals) known.Remove(local.Key);
        return [.. locals, .. known.Values.SelectMany(i => i).OrderBy(i => i.Rank).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)];
    }

    // ── The place ──

    private enum Within { Code, Text, Substitution, Comment }

    /// <param name="Body">Whether it is in what a rule does, and not in
    /// when it applies, or in a sentence about the world.</param>
    private readonly record struct Spot(Within Within, bool Body);

    /// <summary>The words that start a rule which may have a comma where
    /// others have a colon: Instead of jumping, say "No."</summary>
    private static readonly HashSet<string> Starters = new(StringComparer.OrdinalIgnoreCase)
        { "instead", "before", "after", "check", "carry", "report", "every", "when", "at", "rule", "this", "first", "last", "for", "does", "persuasion", "unsuccessful", "visibility", "reaching", "setting" };

    private static readonly HashSet<string> Headings = new(StringComparer.OrdinalIgnoreCase) { "volume", "book", "part", "chapter", "section" };

    private static string FirstWord(string text, int at)
    {
        while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
        var end = at;
        while (end < text.Length && char.IsLetter(text[end])) end++;
        return text[at..end];
    }

    private static Spot SpotAt(string text, int at)
    {
        var within = Within.Code;
        var (depth, sentence) = (0, 0);
        var (colon, comma, manual) = (false, false, false);
        void Begin(int i) => (sentence, colon, comma) = (i, false, false);
        for (var i = 0; i < at; i++)
        {
            var c = text[i];
            if (c == '\n' || i == 0)
            {
                var line = i == 0 && c != '\n' ? 0 : i + 1;
                if (text.AsSpan(line).StartsWith("---- DOCUMENTATION ----", StringComparison.OrdinalIgnoreCase)) manual = true;
                // An extension's documentation is prose, but for what is indented.
                if (manual && line <= at)
                {
                    within = line < text.Length && text[line] == '\t' ? Within.Code : Within.Comment;
                    depth = 1;
                    if (within == Within.Comment) { i = text.IndexOf('\n', line) is >= 0 and var next ? next - 1 : text.Length; continue; }
                }
            }
            switch (within)
            {
                case Within.Text when c == '"': within = Within.Code; break;
                case Within.Text when c == '[': within = Within.Substitution; break;
                case Within.Substitution when c == ']': within = Within.Text; break;
                case Within.Substitution when c == '"': within = Within.Code; break;
                case Within.Comment when c == '[': depth++; break;
                case Within.Comment when c == ']' && --depth == 0: within = Within.Code; break;
                case Within.Code when c == '"': within = Within.Text; break;
                case Within.Code when c == '[': (within, depth) = (Within.Comment, 1); break;
                case Within.Code when c == '(' && i + 1 < text.Length && text[i + 1] == '-':
                    // Inform 6, which is another language.
                    var close = text.IndexOf("-)", i + 2, StringComparison.Ordinal);
                    if (close < 0 || close + 2 > at) return new(Within.Comment, false);
                    i = close + 1;
                    break;
                case Within.Code when c == ':': colon = true; break;
                case Within.Code when c == ',': comma = true; break;
                case Within.Code when c == '.' && i + 1 < text.Length && char.IsWhiteSpace(text[i + 1]): Begin(i + 1); break;
                case Within.Code when c == '\n' && Blank(text, i + 1): Begin(i + 1); break;
            }
        }
        var first = FirstWord(text, sentence);
        // A heading is a line of its own.
        if (within == Within.Code && Headings.Contains(first) && !colon) return new(Within.Comment, false);
        return new(within, colon || (comma && Starters.Contains(first)));
    }

    /// <summary>Whether the line that starts at a place is empty.</summary>
    private static bool Blank(string text, int at)
    {
        while (at < text.Length && text[at] is ' ' or '\t' or '\r') at++;
        return at < text.Length && text[at] == '\n';
    }

    private static bool Ends(string text, int i) => text[i] is ',' or ';' or ':' or '"' or '[' or ']' or '(' or ')' or '{' or '}' or '\t' or '\n'
        || (text[i] == '.' && (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1])));

    private static int StartOf(string text, int at)
    {
        while (at > 0 && !Ends(text, at - 1)) at--;
        while (at < text.Length && text[at] == ' ') at++;
        return at;
    }

    /// <summary>All since the last punctuation, to the end of the word the
    /// place is in.</summary>
    public override (int Start, int End) Target(string text, int at)
    {
        var start = Math.Min(StartOf(text, at), at);
        var end = at;
        if (at > start && text[at - 1] != ' ') while (end < text.Length && text[end] != ' ' && !Ends(text, end)) end++;
        return (start, end);
    }

    public override bool InText(string text, int at) => SpotAt(text, at).Within is Within.Text or Within.Comment;

    // ── Matching ──

    private readonly record struct Word(string Text, int Start, int End);

    private static List<Word> Words(string text)
    {
        var words = new List<Word>();
        for (var i = 0; i < text.Length;)
        {
            if (char.IsWhiteSpace(text[i])) { i++; continue; }
            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
            words.Add(new(text[start..i], start, i));
        }
        return words;
    }

    /// <summary>How some words are a name, or the start of one.</summary>
    /// <param name="From">The first of the words that is of it.</param>
    /// <param name="Taken">Each part of it that they have, and which words
    /// that is.</param>
    /// <param name="Next">The first part they don't have.</param>
    private sealed record Fitted(int From, List<(int Part, int Start, int End)> Taken, int Next);

    /// <summary>Fit words to a name from one of them on. A place takes as
    /// few as will do.</summary>
    /// <param name="open">Whether the last word may be only part of one.</param>
    /// <param name="done">Whether it will do as it is: the part that is
    /// next, the word that is next, and whether the last was in a place.</param>
    private static Fitted? FitFrom(InformItem item, List<Word> words, int from, bool open, Func<int, int, bool, bool> done)
    {
        var parts = item.Parts;
        var taken = new List<(int Part, int Start, int End)>();
        int? Go(int part, int word, bool slot)
        {
            if (taken.Count > 0 && done(part, word, slot)) return part;
            if (part == parts.Count || word == words.Count) return null;
            var want = parts[part];
            if (want.Slot)
            {
                for (var end = word + 1; end <= words.Count; end++)
                {
                    taken.Add((part, word, end));
                    if (Go(part + 1, end, true) is { } next) return next;
                    taken.RemoveAt(taken.Count - 1);
                }
                return null;
            }
            var got = words[word].Text;
            foreach (var one in want.Words)
            {
                if (!(open && word == words.Count - 1 ? one.StartsWith(got, StringComparison.OrdinalIgnoreCase) : one.Equals(got, StringComparison.OrdinalIgnoreCase))) continue;
                taken.Add((part, word, word + 1));
                if (Go(part + 1, word + 1, false) is { } next) return next;
                taken.RemoveAt(taken.Count - 1);
                break;
            }
            return want.Optional ? Go(part + 1, word, slot) : null;
        }
        // What goes in a place at the very start is before all this.
        return Go(parts[0].Slot ? 1 : 0, from, false) is { } at ? new Fitted(from, taken, at) : null;
    }

    /// <summary>The most of the last words that are the start of a name, or
    /// null. A phrase that is a line of its own has to have them all.</summary>
    private static Fitted? Fit(InformItem item, List<Word> words, bool open)
    {
        for (var from = 0; from < words.Count; from++)
        {
            if (FitFrom(item, words, from, open, (_, word, slot) => word == words.Count && !slot) is { } fitted) return fitted;
            if (item.Use == InformUse.Statement) break;
        }
        return null;
    }

    /// <summary>Words that are in most sentences, and so ask for nothing.</summary>
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
        { "the", "and", "are", "was", "were", "has", "had", "have", "not", "its", "his", "her", "with", "that", "which", "from", "for", "but", "some", "called" };

    /// <summary>Three letters of the last word, or of it with the one
    /// before.</summary>
    public override bool Worth(string typed)
    {
        if (typed.Length == 0 || !char.IsLetterOrDigit(typed[^1])) return false;
        var words = Words(typed);
        return words[^1].Text.Length >= 3 || (words.Count > 1 && words[^1].Text.Length + words[^2].Text.Length >= 3);
    }

    public override bool Matches(CompletionItem item, string typed)
    {
        if (item is not InformItem name || typed.EndsWith(' ')) return false;
        var words = Words(typed);
        if (Fit(name, words, open: true) is not { } fitted || Whole(name, words, fitted)) return false;
        // A sentence that starts "Ins" is not about the Instead rulebook,
        // or about inserting something.
        if (fitted.From == 0 && name.Kind is SymbolKind.Handler or SymbolKind.Action) return false;
        if (words[^1].Text.Length >= 3) return fitted.Taken.Count > 1 || !Common.Contains(words[^1].Text);
        // Fewer are enough when they go on from another word of the name.
        return fitted.Taken is [.., var before, var last] && !name.Parts[before.Part].Slot
            && words[^1].Text.Length + words[^2].Text.Length >= 3 && last.Part > before.Part;
    }

    /// <summary>Whether every word of a name is there, whatever is still to
    /// go in it.</summary>
    private static bool Whole(InformItem item, List<Word> words, Fitted fitted)
    {
        var (part, start, _) = fitted.Taken[^1];
        return item.Parts[part].Words.Contains(words[start].Text, StringComparer.OrdinalIgnoreCase)
            && !item.Parts.Skip(fitted.Next).Any(p => !p.Slot && !p.Optional);
    }

    public override bool Whole(CompletionItem item, string typed)
    {
        if (item is not InformItem name || typed.EndsWith(' ')) return false;
        var words = Words(typed);
        return Fit(name, words, open: false) is { } fitted && Whole(name, words, fitted);
    }

    /// <summary>The name that more of what is typed goes to is first.</summary>
    public override int Distance(CompletionItem item, string typed) => Fit((InformItem)item, Words(typed), open: true)?.From ?? int.MaxValue;

    public override string Query(string typed) => typed.EndsWith(' ') || Words(typed) is not [.., var last] ? "" : last.Text;

    /// <summary>A phrase is said whole, and of a name, what is left.</summary>
    public override string Hint(CompletionItem item, string typed)
    {
        if (item.Head is not null) return item.Name;
        var words = Words(typed);
        var fitted = Fit((InformItem)item, words, open: true)!;
        return item.Name[(typed.Length - words[fitted.From].Start)..];
    }

    // ── Putting one in ──

    /// <summary>A name goes in after what is typed of it, which stays as it
    /// is typed. The first place there is nothing in yet is selected.</summary>
    public override Insertion Insert(CompletionItem chosen, string line, int start, int cursor)
    {
        var item = (InformItem)chosen;
        var typed = line[start..cursor];
        var words = Words(typed);
        var open = !typed.EndsWith(' ');
        var fitted = Fit(item, words, open);
        // One from the list may be nothing like the word it is for.
        var from = fitted is not null ? start + words[fitted.From].Start : open && words.Count > 0 ? start + words[^1].Start : cursor;
        var before = fitted?.From ?? words.Count - (open ? 1 : 0);

        var text = new StringBuilder();
        (int From, int To)? empty = null;
        for (var i = 0; i < item.Parts.Count; i++)
        {
            var part = item.Parts[i];
            var had = fitted is not null && fitted.Taken.FindIndex(t => t.Part == i) is >= 0 and var k ? fitted.Taken[k] : ((int Part, int Start, int End)?)null;
            // What is before the first word may be what goes in the place there.
            if (part.Slot && i == 0 && before > 0) continue;
            if (part.Optional && had is null && i < fitted?.Next) continue;
            if (text.Length > 0) text.Append(' ');
            var at = from + text.Length;
            if (had is not var (_, first, end))
            {
                text.Append(part.Slot ? $"({part.Text})" : part.Text);
                if (part.Slot) empty ??= (at, from + text.Length);
            }
            else if (part.Slot) text.Append(typed[words[first].Start..words[end - 1].End]);
            else
            {
                var got = words[first].Text;
                text.Append(got).Append(part.Words.First(w => w.StartsWith(got, StringComparison.OrdinalIgnoreCase))[got.Length..]);
            }
        }
        var rest = line.AsSpan(cursor);
        string? closer = null;
        if (item.Block && !rest.TrimStart().StartsWith(":")) { text.Append(':'); closer = "autocolon"; }
        if (item.Use == InformUse.Say && !(rest.IndexOf(']') is >= 0 and var close && rest[..close].IndexOfAny('[', '"') < 0)) { text.Append(']'); closer = "autobracket"; }
        var after = from + text.Length;
        // Nothing is inside a colon.
        if (closer == "autocolon" && empty is not null) closer = null;
        return new(from, cursor, text.ToString(), empty?.From ?? after, empty?.To ?? after, closer);
    }

    // ── Names ──

    public override List<CompletionItem> Complete(CompletionRequest request)
    {
        var text = request.Files[request.Current].Text;
        var spot = SpotAt(text, request.Cursor);
        var start = Target(text, request.Cursor).Start;
        while (start > 0 && text[start - 1] == ' ') start--;
        var line = spot.Body && (start == 0 || text[start - 1] is ':' or ';' or ',' or '\t' or '\n');
        // Actions are first after what is followed by one, and otherwise,
        // with the rules, last.
        var before = Words(text[start..request.Cursor]);
        var acts = before.Exists(w => Starters.Contains(w.Text) || w.Text.StartsWith("try", StringComparison.OrdinalIgnoreCase));
        int Last(InformItem i) => i.Kind == SymbolKind.Local ? -2 : i.Kind == SymbolKind.Handler || (i.Kind == SymbolKind.Action && !acts) ? 1 : i.Kind == SymbolKind.Action ? -1 : 0;
        return [.. Items(request, writing: true).Where(i => i.Use switch
        {
            InformUse.Statement => line && spot.Within == Within.Code,
            InformUse.Say => spot.Within == Within.Substitution,
            // Outside a rule there is nothing to decide.
            _ => i.Head is null || spot.Body || spot.Within == Within.Substitution || i.Kind == SymbolKind.Action,
        }).OrderBy(Last)];
    }

    public override List<CompletionItem> Offer(CompletionRequest request) =>
        InText(request.Files[request.Current].Text, request.Cursor) ? [] : Complete(request);

    /// <summary>What the word at a place is of: the name with the most
    /// words, or else the phrase it is in a place of.</summary>
    public override string? Explain(CompletionRequest request)
    {
        var text = request.Files[request.Current].Text;
        if (InText(text, request.Cursor)) return null;
        var start = Math.Min(StartOf(text, request.Cursor), request.Cursor);
        var end = request.Cursor;
        while (end < text.Length && !Ends(text, end)) end++;
        var words = Words(text[start..end]);
        var here = words.FindLastIndex(w => w.Start <= request.Cursor - start);
        if (here < 0) return null;

        var inside = SpotAt(text, request.Cursor).Within == Within.Substitution;
        (InformItem Item, (bool On, int Words, bool All, int Less) Fit)? best = null;
        foreach (var item in Items(request, writing: false))
        {
            if (item.Use == (inside ? InformUse.Statement : InformUse.Say)) continue;
            for (var from = 0; from <= (item.Use == InformUse.Statement ? 0 : here); from++)
            {
                // To the end of it, or as far as the punctuation.
                if (FitFrom(item, words, from, open: false, (part, word, _) => word > here && (part == item.Parts.Count || word == words.Count)) is not { } fitted) continue;
                var on = fitted.Taken.Exists(t => !item.Parts[t.Part].Slot && t.Start == here);
                var fit = (on, fitted.Taken.Count(t => !item.Parts[t.Part].Slot), fitted.Next == item.Parts.Count, -item.Parts.Count);
                if (best is null || fit.CompareTo(best.Value.Fit) > 0) best = (item, fit);
            }
        }
        return best?.Item.Explained();
    }
}
