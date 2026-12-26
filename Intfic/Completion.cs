using System.Collections.Concurrent;
using Srui;
using Srui.Core;

namespace Lightspeed.Intfic;

internal enum SymbolKind { Local, Keyword, Directive, Handler, Member, Attribute, Object, Class, Function, Variable, Constant, Action, Macro }

/// <summary>A name that can be written in a source.</summary>
/// <param name="What">What it is, as it is read out: "global variable".</param>
/// <param name="Owner">For a property or a method, what defines it, or
/// null for one that is only declared.</param>
/// <param name="Takes">Its parameters, as written.</param>
internal sealed record Symbol(string Name, SymbolKind Kind, string What, string? Owner = null, string? Takes = null);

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
internal sealed record CompletionRequest(IReadOnlyList<GameText> Files, int Current, int Cursor, string? Folder, string? Makefile);

/// <summary>Where the cursor is, as far as names go.</summary>
/// <param name="Rank">How likely a kind of name is here, 0 the most, or
/// null for one that cannot be.</param>
/// <param name="Self">The object whose properties are wanted.</param>
/// <param name="Supers">What it is made from.</param>
internal sealed record CompletionContext(Func<Symbol, int?> Rank, string? Self, IReadOnlyList<string> Supers, IReadOnlyList<string> Locals);

/// <summary>A line of the list: the name, then what it is.</summary>
internal sealed partial class CompletionItem(string name, string description, int rank) : Element
{
    public string Name => name;
    public int Rank => rank;

    [Field] public string Value => $"{name}, {description}";

    /// <summary>By the name alone, and by what is likely here among those
    /// that match as well.</summary>
    public int? Score(string query) => Fuzzy.FuzzyScore(query, name) is { } score ? score + (3 - Math.Min(rank, 3)) * 2_000 : null;
}

internal sealed class CompletionList : FilterListBox<CompletionItem>
{
    public CompletionList(IWidgetContainer parent, IReadOnlyList<CompletionItem> items, string typed) : base(parent, "", items)
    {
        Score = static (item, query) => item.Score(query);
        Filter = typed.ToLowerInvariant();
    }

    protected override bool OnInput(in InputEvent input)
    {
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

    protected abstract CompletionContext Context(FileSymbols file, string text, int start, IReadOnlyDictionary<string, List<string>> supers);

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

    protected static string? Find(IEnumerable<string> folders, string name)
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
    public void Warm(CompletionRequest request) => Load(request);

    // ── Names ──

    public List<CompletionItem> Complete(CompletionRequest request)
    {
        var files = Load(request);
        var supers = new Dictionary<string, List<string>>(Names);
        foreach (var (name, from) in files.SelectMany(f => f.Symbols.Supers)) supers.TryAdd(name, from);
        var text = request.Files[request.Current].Text;
        var context = Context(files[request.Current].Symbols, text, WordAt(text, request.Cursor).Start, supers);

        var items = new List<CompletionItem>();
        void Add(Symbol symbol, string? where, bool inherited = false, int others = 0, bool near = false)
        {
            if (context.Rank(symbol) is not { } rank) return;
            var said = (inherited ? "inherited " : "") + symbol.What
                + (symbol.Owner is null ? "" : $" of {symbol.Owner}")
                + (others == 0 ? "" : $" and {others} more")
                + (where is null ? "" : $" in {where}")
                + (symbol.Takes is null ? "" : $", takes {symbol.Takes}");
            // Its own properties before the ones it doesn't have.
            items.Add(new CompletionItem(symbol.Name, said, near || symbol.Kind != SymbolKind.Member ? rank : rank + 1));
        }

        var taken = new HashSet<string>(Names);
        foreach (var local in context.Locals)
            if (taken.Add(local)) Add(new Symbol(local, SymbolKind.Local, "local variable"), null);
        var members = new Dictionary<string, List<(Symbol Symbol, string? Where)>>(Names);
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
        foreach (var all in members.Values)
        {
            var best = all.Where(m => m.Symbol.Owner is { } o && nearness.ContainsKey(o)).OrderBy(m => nearness[m.Symbol.Owner!]).FirstOrDefault();
            if (best.Symbol is { } mine)
            {
                Add(mine, best.Where, inherited: !Names.Equals(mine.Owner, context.Self), near: true);
                continue;
            }
            if (all.Find(m => m.Symbol.Owner is null) is { Symbol: { } declared } plain)
            {
                Add(declared, plain.Where);
                continue;
            }
            // Where it comes from: what has it and is made from nothing
            // else that does. With several, the one most is made from.
            var owners = all.DistinctBy(m => m.Symbol.Owner!, Names).ToList();
            var roots = owners.Count == 1 ? owners : owners.Where(m => !owners.Any(o => Above(m.Symbol.Owner!).Contains(o.Symbol.Owner!))).ToList();
            if (roots.Count == 0) roots = owners;
            var root = roots.Count == 1 ? roots[0] : roots.MaxBy(r => owners.Count(o => Above(o.Symbol.Owner!).Contains(r.Symbol.Owner!)));
            Add(root.Symbol, root.Where, others: roots.Count - 1);
        }
        items.Sort((a, b) => a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return items;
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
