using System.Collections.Concurrent;
using Srui;
using Srui.Core;

namespace Lightspeed.Intfic;

internal enum SymbolKind { Local, Keyword, Directive, Handler, Member, Attribute, Object, Class, Function, Variable, Constant, Action, Macro, Label, Opcode }

/// <summary>A name that can be written in a source.</summary>
/// <param name="What">What it is, as it is read out: "global variable".</param>
/// <param name="Owner">For a property or a method, what defines it, or
/// null for one that is only declared.</param>
/// <param name="Takes">Its parameters, as written.</param>
/// <param name="Comment">What the comment above it says, a paragraph to a line.</param>
/// <param name="Body">For a property or a method, the body it is written
/// in, which tells two unnamed objects apart.</param>
internal sealed record Symbol(string Name, SymbolKind Kind, string What, string? Owner = null, string? Takes = null, string? Comment = null, Scope? Body = null);

/// <summary>How a name is written where it is called: with parentheses
/// after it.</summary>
/// <param name="Parameters">What it takes, each as it is said: "optional
/// radix". Empty when it takes nothing.</param>
internal sealed record Call(IReadOnlyList<string> Parameters)
{
    public string Spoken => string.Join(", ", Parameters);
}

internal enum ScopeKind { Object, Attributes, Handler, Code }

/// <summary>A stretch of a source in which other names come first: the
/// body of an object, or of a routine.</summary>
internal sealed class Scope(ScopeKind kind, int start, string? name)
{
    public ScopeKind Kind => kind;
    public int Start => start;
    public int End { get; set; } = int.MaxValue;

    /// <summary>The object, or the routine or property.</summary>
    public string? Name => name;
    public List<string> Supers { get; init; } = [];
    public List<string> Locals { get; init; } = [];

    /// <summary>What an Inform 6 object "has".</summary>
    public List<string> Attributes { get; } = [];

    /// <summary>The places in an Inform 6 routine that have names.</summary>
    public List<string> Labels { get; } = [];
}

/// <summary>What one file defines, and the files it includes.</summary>
internal sealed class FileSymbols
{
    public List<Symbol> Symbols { get; } = [];
    public List<(string Name, List<string> Supers)> Supers { get; } = [];
    public List<string> Includes { get; } = [];

    /// <summary>In order of where they start, so the last that has a
    /// place in it is the innermost.</summary>
    public List<Scope> Scopes { get; } = [];

    /// <summary>The strings and comments. One that nothing closes, as a
    /// comment to the end of its line, ends a place later, since what is
    /// typed there is still in it.</summary>
    public List<(int Start, int End, bool Comment)> Texts { get; } = [];

    public Scope? Innermost(int at, ScopeKind? kind = null) =>
        Scopes.FindLast(s => s.Start < at && at <= s.End && (kind is null || s.Kind == kind));

    public static readonly FileSymbols None = new();

    /// <summary>The comment that ends on the line above a definition, a
    /// paragraph to a line, or null. For once <see cref="Texts"/> is whole.</summary>
    public string? Above(string text, int at)
    {
        int LineOf(int place) => place == 0 ? 0 : text.LastIndexOf('\n', place - 1) + 1;
        bool Blank(int start, int end) => text.AsSpan(start, end - start).IsWhiteSpace();
        var from = LineOf(at);
        if (!Blank(from, at)) return null;
        // The last text before it.
        var (low, high) = (0, Texts.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Texts[middle].Start < from) low = middle + 1; else high = middle;
        }
        var comment = "";
        for (var i = low - 1; i >= 0 && Texts[i].Comment; i--)
        {
            var (start, stop, _) = Texts[i];
            var piece = text[start..Math.Min(stop, text.Length)].TrimEnd();
            var end = start + piece.Length;
            // An Inform 6 header line is for the compiler.
            if (piece.StartsWith("!%", StringComparison.Ordinal)) break;
            if (end > from || !Blank(end, from) || text.AsSpan(end, from - end).Count('\n') > 1 || !Blank(LineOf(start), start)) break;
            comment = piece + "\n" + comment;
            from = LineOf(start);
            // Several of those to the end of a line are one.
            if (piece.StartsWith("/*", StringComparison.Ordinal)) break;
        }
        if (comment.Length == 0) return null;
        var paragraphs = new List<string>();
        var going = false;
        var lines = comment.TrimEnd().Split('\n');
        // Under a rule, it is a heading for all that follows.
        if (lines[^1].Count(c => c is '-' or '=') > 10) return null;
        foreach (var line in lines)
        {
            var words = line.Trim().TrimStart('/', '*', '!').TrimEnd('*', '/').Trim();
            var said = words.Any(char.IsLetterOrDigit);
            if (said && going) paragraphs[^1] += " " + words;
            else if (said) paragraphs.Add(words);
            going = said;
        }
        return paragraphs.Count == 0 ? null : string.Join('\n', paragraphs);
    }
}

/// <summary>A piece of a source. The type is 'i' for a name, 'n' for a
/// number, '"' for anything quoted, 'E' for a comparison or an arrow that
/// has an equals sign in it, and otherwise the character.</summary>
internal readonly record struct Token(char Type, int Start, int End, bool First, bool Margin);

/// <summary>One of the game's own files as it is now, saved or not.</summary>
internal sealed record GameText(string Name, string? Path, string Text);

/// <param name="Files">The game's files, without its project file.</param>
/// <param name="Current">The one the cursor is in.</param>
/// <param name="Folder">Where the game is kept, once it is saved.</param>
/// <param name="Makefile">The project file's text, for TADS 3.</param>
/// <param name="Index">What Inform 7 knew at its last build.</param>
/// <param name="Settings">Where CalmAdventure is, when it isn't ours.</param>
internal sealed record CompletionRequest(IReadOnlyList<GameText> Files, int Current, int Cursor, string? Folder, string? Makefile, GameIndex? Index = null, IntficSettings? Settings = null);

/// <summary>Where the cursor is, as far as names go.</summary>
/// <param name="Rank">How likely a kind of name is here, 0 the most, or
/// null for one that cannot be.</param>
/// <param name="Self">The object whose properties are wanted.</param>
/// <param name="Supers">What it is made from.</param>
internal sealed record CompletionContext(Func<Symbol, int?> Rank, string? Self, IReadOnlyList<string> Supers, IReadOnlyList<string> Locals)
{
    /// <summary>The body of the object, where the place is in it.</summary>
    public Scope? Here { get; init; }

    /// <summary>Whether a property is being given a value, when the ones
    /// the body gives already are the least likely.</summary>
    public bool Naming { get; init; }

    /// <summary>How much less likely a property is that the object doesn't
    /// have.</summary>
    public int Beyond { get; init; } = 1;

    /// <summary>Names there are only at this place, before any others.</summary>
    public IReadOnlyList<Symbol> Only { get; init; } = [];
}

/// <summary>A line of the list: the name, then what it is.</summary>
internal partial class CompletionItem(string name, string description, int rank) : Element
{
    public string Name => name;
    public int Rank => rank;
    public SymbolKind Kind { get; init; }

    /// <summary>Which comes first of those as likely, the least before.
    /// The rest is by the alphabet.</summary>
    public int Order { get; init; }

    /// <summary>How it is called, or null for one that is not, here.</summary>
    public Call? Call { get; init; }
    public string? Comment { get; init; }

    /// <summary>All there is to say of it, for a box of its own.</summary>
    /// <param name="here">The parameter the cursor is at, if it is at one.</param>
    public string Explained(string? here = null) =>
        string.Join('\n', new[] { Value, here is null ? null : $"Now at: {here}", Comment }.OfType<string>());

    /// <summary>How much of a CalmAdventure name is before the word at the
    /// cursor: the "red " of "red pen".</summary>
    public int Back { get; init; }

    /// <summary>The words and places of a Dialog predicate.</summary>
    public IReadOnlyList<Part>? Head { get; init; }

    [Field] public string Value => $"{name}, {description}";

    /// <summary>By the name alone, and by what is likely here among those
    /// that match as well.</summary>
    public int? Score(string query) => Fuzzy.FuzzyScore(query, name) is { } score ? score + (3 - Math.Min(rank, 3)) * 2_000 : null;
}

/// <summary>What putting a name in does to a text: what is replaced, by
/// what, and what is selected after, or where the cursor is when the two
/// are one.</summary>
/// <param name="Closer">What ends the text, as it is said: "autoparen" for
/// one that is put in, "paren" for one that was there, or null.</param>
internal readonly record struct Insertion(int From, int To, string Text, int SelectFrom, int SelectTo, string? Closer = null)
{
    /// <summary>Where the cursor is by that: "inside autoparen".</summary>
    public string? Place => Closer is null ? null : (SelectFrom == SelectTo && SelectTo == From + Text.Length ? "after " : "inside ") + Closer;
}

internal sealed class CompletionList : FilterListBox<CompletionItem>
{
    public CompletionList(IWidgetContainer parent, IReadOnlyList<CompletionItem> items, string typed) : base(parent, "", items)
    {
        Score = static (item, query) => item.Score(query);
        Filter = typed.ToLowerInvariant();
    }

    /// <summary>F1 on a name.</summary>
    public Action<CompletionItem>? Explain { get; init; }

    protected override bool OnInput(in InputEvent input)
    {
        if (input.Is(Key.F(1)) && SelectedItem is { } item && Explain is { } explain)
        {
            Post(() => explain(item));
            return true;
        }
        if (input.Kind != InputKind.Activate || SelectedItem is null) return base.OnInput(input);
        PostActivated();
        return true;
    }
}

/// <summary>What can be written at a place in a source. It reads the
/// game's files and the libraries it uses with a parser that wants only
/// the names, and goes on past what it cannot make out, since a source
/// that is being typed is seldom one that compiles.</summary>
internal abstract class Completer
{
    /// <summary>Files on disk, read once for each time they change.</summary>
    private static readonly ConcurrentDictionary<string, (DateTime Time, FileSymbols Symbols)> Cache = new(StringComparer.OrdinalIgnoreCase);

    protected abstract StringComparer Names { get; }
    protected abstract FileSymbols Scan(string text);
    protected abstract string ReadFile(string path);

    /// <summary>The names the language has without any library.</summary>
    protected abstract IReadOnlyList<Symbol> BuiltIn { get; }

    /// <summary>The files on disk a game uses that nothing includes, in
    /// order, and the folders includes are looked for in.</summary>
    protected abstract (List<string> Files, List<string> Folders) Libraries(CompletionRequest request);

    /// <summary>The name of an included file, as it is on disk.</summary>
    protected virtual string Included(string name) => name;

    protected abstract CompletionContext Context(CompletionRequest request, FileSymbols file, string text, int start, IReadOnlyDictionary<string, List<string>> supers);

    /// <summary>How each name would be called at a place.</summary>
    protected abstract Func<Symbol, Call?> Calling(FileSymbols file, string text, int start);

    /// <summary>What a symbol takes, each parameter as it is said.</summary>
    protected abstract IReadOnlyList<string> Parameters(string takes);

    protected Call CallOf(Symbol symbol) => new(symbol.Takes is { } takes ? Parameters(takes) : []);

    /// <summary>"...", which has no name, as it is said.</summary>
    protected static string Rest(bool first) => first ? "any number of values" : "any number more";

    /// <summary>Whether two names are one, to the language.</summary>
    public bool Same(string a, string b) => Names.Equals(a, b);

    protected static bool IsName(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    /// <summary>The name around a place: from where it starts to where it
    /// ends. With none before the place it is empty, whatever is after.</summary>
    public static (int Start, int End) WordAt(string text, int at)
    {
        var (start, end) = (at, at);
        while (start > 0 && IsName(text[start - 1])) start--;
        if (start < at) while (end < text.Length && IsName(text[end])) end++;
        return (start, end);
    }

    /// <summary>What a name chosen at a place would replace, from where it
    /// starts. It ends at the place when that is at the end of it.</summary>
    public virtual (int Start, int End) Target(string text, int at) => WordAt(text, at);

    /// <summary>Whether enough is typed to offer names unasked.</summary>
    public virtual bool Worth(string typed) => typed.Length >= 3 && !char.IsAsciiDigit(typed[0]);

    /// <summary>The same for the word at a place in a line, for a language
    /// whose names can have begun before it.</summary>
    public virtual bool Worth(string line, int start, int end) => Worth(line[start..end]);

    /// <summary>Whether a name goes on from what is typed.</summary>
    public virtual bool Matches(CompletionItem item, string typed) =>
        item.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase) && item.Name.Length > typed.Length;

    /// <summary>Whether all of a name is typed.</summary>
    public virtual bool Whole(CompletionItem item, string typed) => Same(item.Name, typed);

    /// <summary>How far a name that matches is from being the first to
    /// offer, before how likely it is.</summary>
    public virtual int Distance(CompletionItem item, string typed) => 0;

    /// <summary>What to search the list of names for.</summary>
    public virtual string Query(string typed) => typed;

    /// <summary>What is said of the first name offered: the rest of it,
    /// since what they have typed they know.</summary>
    public virtual string Hint(CompletionItem item, string typed) => item.Name[typed.Length..];

    /// <summary>Put a name in a line. One that is called gets its
    /// parentheses, with the cursor between them if it takes anything.</summary>
    public virtual Insertion Insert(CompletionItem item, string line, int start, int cursor)
    {
        var opened = line[cursor..].StartsWith('(');
        var text = item.Name + (item.Call is null || opened ? "" : "()");
        var at = start + item.Name.Length + (item.Call is null ? 0 : item.Call.Parameters.Count > 0 || opened ? 1 : 2);
        return new(start, cursor, text, at, at, item.Call is null ? null : opened ? "paren" : "autoparen");
    }

    /// <summary>Whether a place is in a string or a comment, where what
    /// is typed is prose.</summary>
    public virtual bool InText(string text, int at) => TextAt(text, at) is not null;

    protected (int Start, int End, bool Comment)? TextAt(string text, int at)
    {
        foreach (var span in Scan(text).Texts)
            if (span.Start < at && at < span.End) return span;
        return null;
    }

    // ── Files ──

    private FileSymbols? OnDisk(string path)
    {
        try
        {
            var time = File.GetLastWriteTimeUtc(path);
            if (Cache.TryGetValue(path, out var kept) && kept.Time == time) return kept.Symbols;
            var symbols = Scan(ReadFile(path));
            Cache[path] = (time, symbols);
            return symbols;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static string? Find(IEnumerable<string> folders, string name)
    {
        foreach (var folder in folders)
        {
            try
            {
                var path = Path.GetFullPath(Path.Combine(folder, name));
                // Under its own name, which "Parser" may not be the case of.
                if (File.Exists(path)) return Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path)).FirstOrDefault() ?? path;
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { }
        }
        return null;
    }

    /// <summary>Every file of the game and of what it uses, with the name
    /// to say it is in, which the current one has no need of.</summary>
    private List<(FileSymbols Symbols, string? Where)> Load(CompletionRequest request)
    {
        var files = request.Files.Select((f, i) => (Scan(f.Text), i == request.Current ? null : f.Name)).ToList();
        var (paths, folders) = Libraries(request);
        var seen = request.Files.Select(f => f.Path).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        // What each round includes is the next. The game's own come first.
        var wave = Next(files.Select(f => (f.Item1, request.Folder))).Concat(paths).Where(seen.Add).ToList();
        while (wave.Count > 0)
        {
            var read = new FileSymbols?[wave.Count];
            Parallel.For(0, wave.Count, i => read[i] = OnDisk(wave[i]));
            files.AddRange(read.Select((s, i) => (s ?? FileSymbols.None, (string?)Path.GetFileName(wave[i]))));
            wave = [.. Next(read.Select((s, i) => (s ?? FileSymbols.None, Path.GetDirectoryName(wave[i])))).Where(seen.Add)];
        }
        return files;

        List<string> Next(IEnumerable<(FileSymbols Symbols, string? Folder)> from) => [.. from
            .SelectMany(f => f.Symbols.Includes.Select(name => Find(f.Folder is null ? folders : folders.Prepend(f.Folder), Included(name))))
            .OfType<string>()];
    }

    /// <summary>Read the libraries before they are asked about.</summary>
    public virtual void Warm(CompletionRequest request) => Load(request);

    // ── Names ──

    public virtual List<CompletionItem> Complete(CompletionRequest request)
    {
        var text = Closed(request.Files[request.Current].Text, request.Cursor);
        var sources = request.Files.ToList();
        sources[request.Current] = sources[request.Current] with { Text = text };
        var files = Load(request with { Files = sources });
        var supers = new Dictionary<string, List<string>>(Names);
        foreach (var (name, from) in files.SelectMany(f => f.Symbols.Supers)) supers.TryAdd(name, from);
        var start = WordAt(text, request.Cursor).Start;
        var context = Context(request, files[request.Current].Symbols, text, start, supers);
        var calling = Calling(files[request.Current].Symbols, text, start);

        var items = new List<CompletionItem>();
        void Add(Symbol symbol, string? where, bool inherited = false, int others = 0, bool near = false, bool own = false, int order = 0)
        {
            if (context.Rank(symbol) is not { } rank) return;
            // Its own properties before the ones it doesn't have.
            if (symbol.Kind == SymbolKind.Member) rank += own && context.Naming ? 2 : near ? 0 : context.Beyond;
            var said = (inherited ? "inherited " : "") + symbol.What
                + (symbol.Owner is null ? "" : $" of {symbol.Owner}")
                + (others == 0 ? "" : $" and {others} more")
                + (where is null ? "" : $" in {where}")
                + (symbol.Takes is null ? "" : $", takes {CallOf(symbol).Spoken}");
            items.Add(new CompletionItem(symbol.Name, said, rank)
                { Kind = symbol.Kind, Call = calling(symbol), Comment = symbol.Comment, Order = symbol.Kind == SymbolKind.Keyword ? 1 : order });
        }

        var taken = new HashSet<string>(Names);
        foreach (var local in context.Locals)
            if (taken.Add(local)) Add(new Symbol(local, SymbolKind.Local, "local variable"), null);
        foreach (var only in context.Only)
            if (taken.Add(only.Name)) Add(only, null);
        var members = new Dictionary<string, List<(Symbol Symbol, string? Where)>>(Names);
        // How often the libraries give each a value. The game's own don't
        // count, or the order would change as it is written.
        var given = new Dictionary<string, int>(Names);
        foreach (var symbol in files.Skip(request.Files.Count).SelectMany(f => f.Symbols.Symbols))
            if (symbol.Kind == SymbolKind.Member) given[symbol.Name] = given.GetValueOrDefault(symbol.Name) + 1;
        var actions = new HashSet<string>(Names);
        foreach (var (symbol, where) in files.SelectMany(f => f.Symbols.Symbols.Select(s => (s, f.Where))).Concat(BuiltIn.Select(s => (s, (string?)null))))
        {
            // The library's word that a name is its own business.
            if (where is not null && symbol.Name.Contains("__", StringComparison.Ordinal)) continue;
            if (symbol.Kind == SymbolKind.Member)
            {
                if (!members.TryGetValue(symbol.Name, out var all)) members[symbol.Name] = all = [];
                all.Add((symbol, where));
            }
            // An action may have the name of something else.
            else if ((symbol.Kind == SymbolKind.Action ? actions : taken).Add(symbol.Name)) Add(symbol, where);
        }

        // A name the map has knows what it is made from.
        var chain = Lineage(context.Self is { } self && supers.ContainsKey(self) ? [self] : context.Supers, supers);
        var above = new Dictionary<string, HashSet<string>>(Names);
        HashSet<string> Above(string name)
        {
            if (above.TryGetValue(name, out var known)) return known;
            return above[name] = Lineage(supers.GetValueOrDefault(name) ?? [], supers).ToHashSet(Names);
        }
        var nearness = new Dictionary<string, int>(Names);
        for (var i = 0; i < chain.Count; i++) nearness.TryAdd(chain[i], i);
        var suited = Suited(context, chain, files.Select(f => f.Symbols)).ToHashSet(Names);
        bool Here(Symbol symbol) => context.Here is { } here && symbol.Body == here;
        bool Own(Symbol symbol) => Here(symbol) || (context.Self is { } name && Names.Equals(symbol.Owner, name));
        int Away(Symbol symbol) => Own(symbol) ? -1 : symbol.Owner is { } o && nearness.TryGetValue(o, out var far) ? far : int.MaxValue;
        foreach (var (name, all) in members)
        {
            int Order(int away) => Math.Min(away, 999) - given.GetValueOrDefault(name) * 1_000;
            var ours = all.Where(m => Away(m.Symbol) < int.MaxValue).OrderBy(m => Away(m.Symbol)).ToList();
            if (ours.Count > 0)
            {
                var best = ours[0];
                // One that says nothing of itself is as the one it overrides.
                var mine = best.Symbol with { Comment = ours.Select(m => m.Symbol.Comment).FirstOrDefault(a => a is not null) };
                // A class that is changed has more than what is written here.
                var own = Own(mine);
                Add(mine, best.Where, inherited: !own, near: true, own: context.Naming ? all.Exists(m => Here(m.Symbol)) : own,
                    order: own && !context.Naming ? int.MinValue : Order(Away(mine)));
                continue;
            }
            if (all.Find(m => m.Symbol.Owner is null) is { Symbol: { } declared } plain)
            {
                Add(declared, plain.Where, near: suited.Contains(name), order: Order(999));
                continue;
            }
            // Where it comes from: what has it and is made from nothing
            // else that does. With several, the one most is made from.
            var owners = all.DistinctBy(m => m.Symbol.Owner!, Names).ToList();
            var roots = owners.Count == 1 ? owners : owners.Where(m => !owners.Any(o => Above(m.Symbol.Owner!).Contains(o.Symbol.Owner!))).ToList();
            if (roots.Count == 0) roots = owners;
            var root = roots.Count == 1 ? roots[0] : roots.MaxBy(r => owners.Count(o => Above(o.Symbol.Owner!).Contains(r.Symbol.Owner!)));
            Add(root.Symbol, root.Where, others: roots.Count - 1, near: suited.Contains(name), order: Order(999));
        }
        items.Sort((a, b) => a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank) : a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return items;
    }

    /// <summary>Properties an object can be expected to have, by something
    /// other than what it is made from.</summary>
    /// <param name="chain">What it is made from.</param>
    protected virtual IEnumerable<string> Suited(CompletionContext context, IReadOnlyList<string> chain, IEnumerable<FileSymbols> files) => [];

    /// <summary>What to offer unasked for the word being typed: nothing in
    /// a string or a comment, or for the name of something being defined.
    /// The word is not itself one of the names unless it is also defined
    /// somewhere else.</summary>
    public virtual List<CompletionItem> Offer(CompletionRequest request)
    {
        var file = request.Files[request.Current];
        if (InText(file.Text, request.Cursor)) return [];
        var items = Complete(request);
        // Dialog leaves what is being written out of its names by itself.
        if (this is DialogCompleter) return items;
        var (start, end) = WordAt(file.Text, request.Cursor);
        var word = file.Text[start..end];
        if (!items.Any(i => Same(i.Name, word))) return items;
        var without = request.Files.ToList();
        without[request.Current] = file with { Text = file.Text[..start] + new string(' ', end - start) + file.Text[end..] };
        if (Complete(request with { Files = without, Cursor = start }).Any(i => Same(i.Name, word))) return items;
        // A property or an action may be one the library has, being given
        // a value or a verb. The rest are new.
        return items.Any(i => Same(i.Name, word) && i.Kind is not (SymbolKind.Member or SymbolKind.Action)) ? []
            : items.FindAll(i => !Same(i.Name, word));
    }

    // ── Calls ──

    /// <summary>Where the code around a place starts: in TADS it may be
    /// inside a string.</summary>
    protected virtual int CodeFrom(string text, int at) => 0;

    /// <summary>A text with the parentheses closed that are open around a
    /// place and that nothing after it closes, where a call half typed
    /// would hide what is defined below it. All up to the place is as it
    /// was.</summary>
    protected virtual string Closed(string text, int at) => text;

    /// <summary>What to look a called name up as, when it is not by its
    /// own: a text, and the place in it where the name ends. Null when
    /// there is nothing to look up.</summary>
    protected virtual (string Text, int End)? Callee(string text, int end) => (text, end);

    /// <summary>The parentheses and brackets open at a place, the innermost
    /// first: where the name before each ends, or -1 when it has none, and
    /// how many commas are between it and the place.</summary>
    protected List<(int End, int Argument, char Bracket)> Open(string text, int at)
    {
        var open = new List<(int, int, char)>();
        var from = CodeFrom(text, at);
        var texts = Scan(text[from..at]).Texts;
        var (next, depth, commas) = (texts.Count - 1, 0, 0);
        for (var i = at - 1; i >= from; i--)
        {
            while (next >= 0 && from + texts[next].Start > i) next--;
            if (next >= 0 && i < from + texts[next].End) { i = from + texts[next].Start; continue; }
            var c = text[i];
            if (c is ')' or ']' or '}') depth++;
            else if (c is '(' or '[' or '{')
            {
                if (depth > 0) { depth--; continue; }
                var end = i;
                while (end > from && char.IsWhiteSpace(text[end - 1])) end--;
                open.Add((c == '(' && end > from && IsName(text[end - 1]) ? end : -1, commas, c));
                commas = 0;
            }
            else if (depth > 0) continue;
            else if (c == ',') commas++;
            else if (c == ';') break;
        }
        return open;
    }

    private CompletionItem? Called(CompletionRequest request, int end)
    {
        var file = request.Files[request.Current];
        if (Callee(file.Text, end) is not var (text, at)) return null;
        var own = text == file.Text;
        var files = request.Files.ToList();
        files[request.Current] = file with { Text = text };
        var (start, _) = WordAt(text, at);
        // One looked up as another is that of its class, or it is nothing.
        return Complete(request with { Files = files, Cursor = at })
            .Find(i => i.Call is not null && Same(i.Name, text[start..at]) && (own || i.Rank == 0));
    }

    /// <summary>Whether a space typed at the end of this much of a line
    /// comes before something that <see cref="Wanted"/> knows, as a comma in
    /// a call does.</summary>
    public virtual bool Separates(string before) => false;

    /// <summary>What goes at a place in a call, or null when that is
    /// nothing.</summary>
    public virtual string? Wanted(CompletionRequest request)
    {
        var text = request.Files[request.Current].Text;
        if (InText(text, request.Cursor)) return null;
        if (Open(text, request.Cursor) is not [var (end, argument, _), ..] || end < 0) return null;
        if (Called(request, end)?.Call is not { Parameters.Count: > 0 } call) return null;
        return call.Parameters.ElementAtOrDefault(argument);
    }

    /// <summary>What the name at a place is, and the call the place is in,
    /// with their comments, or null when there is neither.</summary>
    public virtual string? Explain(CompletionRequest request)
    {
        var text = request.Files[request.Current].Text;
        var at = request.Cursor;
        if (InText(text, at)) return null;
        var parts = new List<string>();
        var named = NamedAt(request);
        if (named is { Kind: not SymbolKind.Local }) parts.Add(named.Explained());
        foreach (var (name, argument, _) in Open(text, at))
        {
            if (name < 0 || Called(request, name) is not { } called) continue;
            parts.Add(called.Explained(called.Call!.Parameters.ElementAtOrDefault(argument)));
            break;
        }
        // There is little to say of a local variable, but what is beside it
        // would be taken for it.
        if (parts.Count == 0 && named is not null) parts.Add(named.Explained());
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>What the name at a place is, or null when it is no name we
    /// know, or a word of the language's.</summary>
    protected CompletionItem? NamedAt(CompletionRequest request)
    {
        var text = request.Files[request.Current].Text;
        var at = request.Cursor;
        var (start, end) = WordAt(text, at < text.Length && IsName(text[at]) ? at + 1 : at);
        if (start == end) return null;
        var same = Complete(request with { Cursor = end }).FindAll(i => Same(i.Name, text[start..end]));
        var item = same.Find(i => i.Kind == SymbolKind.Local) ?? same.Find(i => i.Call is not null) ?? same.FirstOrDefault();
        return item is { Kind: SymbolKind.Keyword } ? null : item;
    }

    /// <summary>What there is to read nearest to a place: about the place
    /// itself, or else on its line, ahead and then behind, or else on the
    /// next line and then the one before. Null when there is none so near.</summary>
    public string? Nearest(CompletionRequest request)
    {
        if (Explain(request) is { } here) return here;
        var text = request.Files[request.Current].Text;
        var tell = Telling(request);
        return Around(text, request.Cursor).Where(at => Begins(text, at)).Select(tell).FirstOrDefault(said => said is not null);
    }

    /// <summary>The places on the line of a place and the two beside it,
    /// in the order they are looked at.</summary>
    private static IEnumerable<int> Around(string text, int at)
    {
        int From(int place) => place == 0 ? 0 : text.LastIndexOf('\n', place - 1) + 1;
        int To(int place) => text.IndexOf('\n', place) is >= 0 and var end ? end : text.Length;
        var (from, to) = (From(at), To(at));
        for (var i = at; i < to; i++) yield return i;
        for (var i = at - 1; i >= from; i--) yield return i;
        if (to < text.Length) for (var i = to + 1; i < To(to + 1); i++) yield return i;
        if (from > 0) for (var i = from - 2; i >= From(from - 1); i--) yield return i;
    }

    /// <summary>Whether something there could be help for starts at a
    /// place.</summary>
    protected virtual bool Begins(string text, int at) => char.IsLetter(text[at]) && (at == 0 || !(char.IsLetterOrDigit(text[at - 1]) || text[at - 1] == '_'));

    /// <summary>What to say of each place that <see cref="Begins"/>.</summary>
    protected virtual Func<int, string?> Telling(CompletionRequest request) => at => Explain(request with { Cursor = at });

    /// <summary><see cref="Telling"/> for a language whose names are found
    /// by <see cref="Complete"/>, which is asked only about words that are
    /// names somewhere. A local variable is passed over, and so is the call
    /// around a name, since the cursor is not in it.</summary>
    protected Func<int, string?> TellingNames(CompletionRequest request)
    {
        var text = request.Files[request.Current].Text;
        HashSet<string>? known = null;
        return at =>
        {
            known ??= Load(request).SelectMany(f => f.Symbols.Symbols).Concat(BuiltIn).Select(s => s.Name).ToHashSet(Names);
            return known.Contains(text[at..WordAt(text, at + 1).End]) && !InText(text, at)
                && NamedAt(request with { Cursor = at }) is { Kind: not SymbolKind.Local } item ? item.Explained() : null;
        };
    }

    /// <summary>Classes and all they are made from, in the order a
    /// property is looked for: the first named before the next, but
    /// nothing before what is made from it, so that what two of them have
    /// in common comes after both.</summary>
    private List<string> Lineage(IEnumerable<string> names, IReadOnlyDictionary<string, List<string>> supers)
    {
        var order = new List<string>();
        var seen = new HashSet<string>(Names);
        void Visit(string name)
        {
            if (!seen.Add(name)) return;
            foreach (var super in (supers.TryGetValue(name, out var from) ? from : []).AsEnumerable().Reverse()) Visit(super);
            order.Add(name);
        }
        foreach (var name in names.Reverse()) Visit(name);
        order.Reverse();
        return order;
    }
}
