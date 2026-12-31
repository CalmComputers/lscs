using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>Where a name can be written.</summary>
internal enum InformUse
{
    /// <summary>The name of something, or a phrase that decides a value.</summary>
    Value,

    /// <summary>A phrase that starts a line of a rule.</summary>
    Statement,

    /// <summary>What goes in square brackets in a text.</summary>
    Say,
}

/// <summary>A word of a name, or a place for something in it.</summary>
/// <param name="Text">The word to write, or what goes in the place.</param>
/// <param name="Words">Every word it can be instead: "in" or "from".</param>
/// <param name="Optional">Whether it can be left out.</param>
internal sealed record InformPart(bool Slot, string Text, string[] Words, bool Optional);

/// <summary>Something that can be written in an Inform 7 source.</summary>
internal sealed class InformItem(string name, string description, int rank, IReadOnlyList<InformPart> parts, InformUse use) : CompletionItem(name, description, rank)
{
    public IReadOnlyList<InformPart> Parts => parts;
    public InformUse Use => use;
    public string What { get; } = description;

    /// <summary>What it is known by, whoever says that there is one. What
    /// goes in the places of a phrase can be said in several ways.</summary>
    public string Key { get; } = $"{use}:{string.Join(' ', parts.Select(p => p.Slot ? "()" : p.Text))}".ToLowerInvariant();

    /// <summary>One with no places in it.</summary>
    public static InformItem Named(string name, string what, int rank, string? comment, SymbolKind? kind = null) =>
        new(name, what, rank, [.. name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new InformPart(false, w, [w], false))], InformUse.Value)
            { Comment = comment, Kind = kind ?? (what is "rulebook" or "activity" or "rule" ? SymbolKind.Handler : SymbolKind.Object) };

    /// <summary>One with places in it, which is known by all of it.</summary>
    public static InformItem Whole(List<InformPart> parts, string what, int rank, InformUse use, bool block, string? comment) =>
        new(string.Join(' ', parts.Select(p => p.Slot ? $"({p.Text})" : p.Text)), what, rank, parts, use)
        {
            Block = block, Comment = comment, Kind = what == "action" ? SymbolKind.Action : SymbolKind.Function,
            Head = parts.Exists(p => p.Slot) || block || use != InformUse.Value ? [.. parts.Select(p => new Part(p.Slot, p.Text))] : null,
        };

    /// <summary>What there is to say is from a manual, and long.</summary>
    public override string? About => null;

    /// <summary>Whether it is followed by a colon, and then by what is done.</summary>
    public bool Block { get; init; }
}

/// <summary>The names that a source was seen to give things, when it was
/// built. It is kept beside the index, and is what a change of the source
/// since is told by.</summary>
internal sealed record InformRecord(IReadOnlyDictionary<string, (string What, bool Sure)> Names)
{
    public static string In(string folder) => Path.Combine(folder, "names.txt");

    /// <summary>What a source says, but for the examples in an extension:
    /// only one of them is in a build.</summary>
    public static InformRecord Of(InformSource source) =>
        new(source.At(-1, 0).ToDictionary(n => n.Key, n => (n.Item.What, n.Sure), StringComparer.OrdinalIgnoreCase));

    public void Save(string path) =>
        File.WriteAllLines(path, Names.Select(n => $"{(n.Value.Sure ? "sure" : "guess")}\t{n.Value.What}\t{n.Key}"));

    /// <summary>The one in a file, or null when there is none.</summary>
    public static InformRecord? Load(string path)
    {
        try
        {
            var names = new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in File.ReadAllLines(path))
                if (line.Split('\t') is [var sure, var what, var key]) names[key] = (what, sure == "sure");
            return new(names);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>What the game and its extensions have names for, and every
/// phrase, for completion.</summary>
internal sealed partial class GameIndex
{
    private List<InformItem>? _items;

    /// <summary>Whether this is of a game with nothing in it, and so what
    /// it has of its own is only what made it one.</summary>
    private bool _empty;

    private static readonly Lazy<GameIndex?> OfStandardRules = new(() => Empty("standard.json"));
    private static readonly Lazy<GameIndex?> OfBasicInform = new(() => Empty("basic.json"));

    private static GameIndex? Empty(string file)
    {
        if (Load(Path.Combine(GameCompiler.InformTools, file)) is not { } index) return null;
        index._empty = true;
        return index;
    }

    /// <summary>What every game has, for one that has not been compiled.
    /// native\build-standard-index.ps1 makes it.</summary>
    /// <param name="basic">For Basic Inform alone, without the Standard
    /// Rules.</param>
    public static GameIndex? Standard(bool basic) => (basic ? OfBasicInform : OfStandardRules).Value;

    public IReadOnlyList<InformItem> Items => _items ??= [.. Named().Concat(Phrases()).Where(i => !_empty || i.Rank > 0).DistinctBy(i => (i.Name.ToLowerInvariant(), i.Use))
        .OrderBy(i => i.Rank).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)];

    private static readonly Lazy<Dictionary<string, string>> Manual = new(ReadManual);

    /// <summary>What Inform's manual says of each phrase, by the symbol it
    /// has there. native\build-phrasebook.ps1 makes the file.</summary>
    private static Dictionary<string, string> ReadManual()
    {
        var manual = new Dictionary<string, string>();
        try
        {
            foreach (var entry in File.ReadAllText(Path.Combine(GameCompiler.InformTools, "phrases.txt")).Split("\n=", StringSplitOptions.RemoveEmptyEntries))
                if (entry.TrimEnd('\n').Split('\n', 2) is [var symbol, var text]) manual[symbol.TrimStart('=')] = text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return manual;
    }

    private static List<InformPart> Plain(string name) =>
        [.. name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new InformPart(false, w, [w], false))];

    private static string? Lines(params string?[] lines) =>
        lines.Where(l => !string.IsNullOrEmpty(l)).ToList() is { Count: > 0 } some ? string.Join('\n', some) : null;

    // ── Names ──

    private IEnumerable<InformItem> Named()
    {
        InformItem Item(string name, string what, bool mine, string? comment = null) => InformItem.Named(name, what, mine ? 0 : 1, comment);

        foreach (var o in All(_data, "objects"))
            if (Text(o, "name") is { } name) yield return Item(name, Text(o, "kind") ?? "object", Mine(At(o)), Text(o, "properties"));
        var kinds = All(_data, "kinds").ToList();
        foreach (var kind in kinds.Where(k => !Is(k, "hidden")))
        {
            if (Text(kind, "name") is not { } name || name.Split(' ').Contains("K")) continue;
            var super = Number(kind, "super") is { } at ? Text(kinds[at], "name") : null;
            yield return Item(name, super is null ? "kind" : $"kind of {super}", Mine(At(kind)), Lines(Text(kind, "about"), Text(kind, "brief")));
        }
        foreach (var value in All(_data, "values"))
            if (Text(value, "name") is { } name) yield return Item(name, Text(value, "kind") ?? "value", Mine(Checked(value)));
        foreach (var variable in All(_data, "variables"))
            if (Text(variable, "name") is { } name) yield return Item(name, Join("variable", Text(variable, "kind")), Mine(At(variable)));
        foreach (var property in All(_data, "properties"))
            if (property.GetString() is { Length: > 0 } name) yield return Item(name, "property", false);
        foreach (var adjective in All(_data, "adjectives"))
            if (Text(adjective, "name") is { } name) yield return Item(name, "adjective", false, Text(adjective, "meaning"));
        foreach (var relation in All(_data, "relations"))
            if (Text(relation, "name") is { } name) yield return Item(name + " relation", Join("relation", Text(relation, "type")), Mine(At(relation)));
        foreach (var table in All(_data, "tables"))
            if (Text(table, "name") is { } name)
                yield return Item(name, "table", Mine(At(table)), Lines([.. All(table, "columns").Select(c => Join(Text(c, "name"), Text(c, "kind")))]));

        var rules = new List<JsonElement>();
        foreach (var action in All(_data, "actions"))
        {
            rules.AddRange(All(action, "stages").SelectMany(s => All(s, "rules")));
            if (Text(action, "form") is not { } form) continue;
            var parts = Plain(char.ToLowerInvariant(form[0]) + form[1..].Replace("some text", "some-text", StringComparison.Ordinal))
                .ConvertAll(p => p.Text is "something" or "some-text" ? new InformPart(true, p.Text.Replace('-', ' '), [], false) : p);
            yield return InformItem.Whole(parts, "action", Mine(At(action)) ? 0 : 1, InformUse.Value, block: false,
                Lines([Text(action, "about"), .. All(action, "commands").Select(c => Text(c, "text"))]));
        }
        foreach (var book in All(_data, "rulebooks"))
        {
            rules.AddRange(All(book, "rules"));
            if (Text(book, "name") is { } name) yield return Item(name, "rulebook", Mine(At(book)));
        }
        foreach (var activity in All(_data, "activities"))
        {
            rules.AddRange(new[] { "before", "for", "after" }.SelectMany(s => All(activity, s)));
            if (Text(activity, "name") is { } name) yield return Item(name, "activity", Mine(At(activity)));
        }
        foreach (var rule in rules)
            if (Text(rule, "name") is { } name) yield return Item(name, "rule", Mine(At(rule)), Text(rule, "first"));
    }

    /// <summary>Every kind, and what it is a kind of.</summary>
    public IReadOnlyList<(string Name, string? Super)> KindNames => _kindNames ??= ReadKinds();
    private List<(string, string?)>? _kindNames;

    private List<(string, string?)> ReadKinds()
    {
        var kinds = All(_data, "kinds").ToList();
        return [.. kinds.Where(k => !Is(k, "hidden") && Text(k, "name") is { Length: > 0 } name && !name.Split(' ').Contains("K"))
            .Select(k => (Text(k, "name")!, Number(k, "super") is { } at ? Text(kinds[at], "name") : null))];
    }

    // ── What the source said ──

    /// <summary>What could be told of the source this was made from without
    /// compiling it, or null where that is not known.
    /// A name that is here and not in the source now is one the author has
    /// taken out, and one that is here and not in the index never was a
    /// name.</summary>
    public InformRecord? Record { get; set; }

    // ── Phrases ──

    private IEnumerable<InformItem> Phrases()
    {
        foreach (var section in All(_data, "phrases"))
        {
            foreach (var phrase in All(section, "headings").SelectMany(h => All(h, "phrases")))
            {
                if (Is(phrase, "deprecated") || Text(phrase, "form") is not { } form) continue;
                var (what, use) = ("phrase", InformUse.Statement);
                if (form.StartsWith("say \"[", StringComparison.Ordinal))
                {
                    if (!form.EndsWith("]\"", StringComparison.Ordinal)) continue;
                    (what, use, form) = ("text substitution", InformUse.Say, form[6..^2]);
                }
                else if (form.LastIndexOf(" ... ", StringComparison.Ordinal) is > 0 and var decides)
                    (what, use, form) = ("phrase, " + form[(decides + 5)..], InformUse.Value, form[..decides]);
                var block = form.EndsWith(':');
                var parts = Read(form.TrimEnd(':'));
                // Such as "(value) / (value)", which nobody wants help with.
                if (!parts.Exists(p => !p.Slot && p.Text.Any(char.IsLetter))) continue;
                var options = Text(phrase, "options")?.Split('\n') is { } some ? "Options: " + string.Join("; ", some) : null;
                var manual = Text(phrase, "doc") is { } doc ? Manual.Value.GetValueOrDefault(doc) : null;
                yield return InformItem.Whole(parts, what, Mine(At(phrase)) ? 0 : 1, use, block, Lines(manual, options));
            }
        }
    }

    /// <summary>The words and places of a phrase as Inform writes it: "add
    /// (K) at entry (number) in/from (list of Ks)", where "a/the/--" can be
    /// left out.</summary>
    internal static List<InformPart> Read(string form)
    {
        var parts = new List<InformPart>();
        for (var i = 0; i < form.Length;)
        {
            if (form[i] == ' ') { i++; continue; }
            var start = i;
            if (form[i] == '(')
            {
                var depth = 0;
                do { depth += form[i] switch { '(' => 1, ')' => -1, _ => 0 }; i++; } while (i < form.Length && depth > 0);
                // "K [arithmetic value]" names a kind to say it again.
                var inside = form[(start + 1)..Math.Max(start + 1, i - 1)];
                parts.Add(new(true, KindVariable().Replace(inside, "$1"), [], false));
                continue;
            }
            while (i < form.Length && form[i] != ' ') i++;
            var words = form[start..i].Split('/', StringSplitOptions.RemoveEmptyEntries);
            var real = words.Where(w => w != "--").ToArray();
            if (real.Length > 0) parts.Add(new(false, real[0], real, real.Length < words.Length));
        }
        return parts;
    }

    [GeneratedRegex(@"\b[K-L] \[([^\]]+)\]")]
    private static partial Regex KindVariable();
}
