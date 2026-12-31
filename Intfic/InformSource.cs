using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>How much a sentence says of what a name is: only that it is
/// one, most likely; or where it is; or what it is.</summary>
internal enum InformSaid { Named, Placed, Told }

/// <summary>A name that an Inform 7 source seems to give something.</summary>
/// <param name="Part">The part of the source that says so, and where in
/// it the sentence is.</param>
internal sealed record InformDeclaration(InformItem Item, InformSaid Said, InformPiece Part, int Start, int End)
{
    /// <summary>Whether it can only be a name.</summary>
    public bool Sure => Said > InformSaid.Named;

    public string Key => Item.Key;
}

/// <summary>A stretch of a file that is source.</summary>
/// <param name="File">Which of the game's files it is in.</param>
/// <param name="Example">Whether it is an example in an extension, which
/// is a game of its own.</param>
internal sealed record InformPiece(string Text, int From, int To, int File, bool Example);

/// <summary>What can be told of an Inform 7 source without compiling it:
/// the names it gives things. Only Inform can really read Inform, so this
/// knows the usual ways of saying that there is something, and passes over
/// any others: what it misses is there after the next build
/// (<see cref="GameIndex"/>), and what it wrongly takes for a name is gone
/// then.</summary>
internal sealed partial class InformSource
{
    // ── Words ──

    private enum Mark { Word, Text, Punctuation, Line, End }

    /// <param name="Type">An End is of a sentence, or with nothing in it, of
    /// a paragraph.</param>
    private readonly record struct Token(Mark Type, string Text, int Start, int End)
    {
        public bool Is(string word) => Type is Mark.Word or Mark.Punctuation && Text.Equals(word, StringComparison.OrdinalIgnoreCase);
        public bool In(HashSet<string> words) => Type == Mark.Word && words.Contains(Text);
    }

    private static HashSet<string> Set(string words) => new(words.Split(' '), StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Articles = Set("the a an some");
    private static readonly HashSet<string> Headings = Set("volume book part chapter section");

    /// <summary>The words of a source and what is between them, less its
    /// comments and what is in Inform 6.</summary>
    private static List<Token> Read(string text, int from, int to)
    {
        var tokens = new List<Token>();
        var fresh = true;
        for (var i = from; i < to;)
        {
            var c = text[i];
            if (c == '\n')
            {
                var line = i++;
                var next = i;
                while (next < to && text[next] is ' ' or '\t' or '\r') next++;
                if (next < to && text[next] == '\n') { tokens.Add(new(Mark.End, "", line, line)); fresh = true; }
                else tokens.Add(new(Mark.Line, "\n", line, i));
                continue;
            }
            if (c != '\t' && char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '\t') { tokens.Add(new(Mark.Punctuation, "\t", i, ++i)); continue; }
            if (c == '[')
            {
                for (var depth = 0; i < to; i++)
                {
                    if (text[i] == '[') depth++;
                    else if (text[i] == ']' && --depth == 0) { i++; break; }
                }
                continue;
            }
            if (c == '(' && i + 1 < to && text[i + 1] == '-')
            {
                i = text.IndexOf("-)", i + 2, to - i - 2, StringComparison.Ordinal) is >= 0 and var close ? close + 2 : to;
                continue;
            }
            var start = i;
            if (c == '"')
            {
                i = text.IndexOf('"', i + 1, to - i - 1) is >= 0 and var close ? close + 1 : to;
                tokens.Add(new(Mark.Text, text[start..i], start, i));
                // A text that ends a sentence of its own ends the one it is in.
                var next = i;
                while (next < to && char.IsWhiteSpace(text[next])) next++;
                if (i - start > 2 && text[i - 2] is '.' or '!' or '?' && (next == to || char.IsUpper(text[next]) || text[next] == '"')) tokens.Add(new(Mark.End, ".", i, i));
                fresh = false;
                continue;
            }
            if (c is ',' or ';' or ':' or '(' or ')' || (c == '.' && (i + 1 == to || char.IsWhiteSpace(text[i + 1]))))
            {
                tokens.Add(new(c == '.' ? Mark.End : Mark.Punctuation, c.ToString(), i, ++i));
                continue;
            }
            while (i < to && !(char.IsWhiteSpace(text[i]) || text[i] is ',' or ';' or '(' or ')' or '"' or '['
                || (text[i] == ':' && !(i + 1 < to && i > start && char.IsDigit(text[i - 1]) && char.IsDigit(text[i + 1])))
                || (text[i] == '.' && (i + 1 == to || char.IsWhiteSpace(text[i + 1]))))) i++;
            // "." alone would never end.
            if (i == start) i++;
            var word = new Token(Mark.Word, text[start..i], start, i);
            // A heading has a line to itself.
            if (fresh && word.In(Headings))
            {
                while (i < to && text[i] != '\n') i++;
                continue;
            }
            fresh = false;
            tokens.Add(word);
        }
        tokens.Add(new(Mark.End, "", to, to));
        return tokens;
    }

    /// <summary>The words alone, with one space between.</summary>
    private static string Join(IEnumerable<Token> tokens) => string.Join(' ', tokens.Where(t => t.Type == Mark.Word).Select(t => t.Text));

    private static List<Token> Bare(List<Token> tokens)
    {
        var at = 0;
        while (at < tokens.Count && (tokens[at].In(Articles) || tokens[at].Type != Mark.Word)) at++;
        var end = tokens.Count;
        while (end > at && tokens[end - 1].Type != Mark.Word) end--;
        return tokens[at..end];
    }

    /// <summary>Some words up to the first of any of these.</summary>
    private static List<Token> Until(List<Token> tokens, HashSet<string> stops)
    {
        var at = tokens.FindIndex(t => t.Type == Mark.Text || t.Is(",") || t.In(stops));
        return at < 0 ? tokens : tokens[..at];
    }

    /// <summary>The parts of a list: a, b and c.</summary>
    private static List<List<Token>> Listed(List<Token> tokens)
    {
        var parts = new List<List<Token>> { new() };
        foreach (var token in tokens)
        {
            if (token.Is(",") || token.Is("and") || token.Is("or")) parts.Add([]);
            else parts[^1].Add(token);
        }
        return parts.FindAll(p => p.Count > 0);
    }

    // ── Kinds ──

    /// <summary>What each kind is a kind of, of those every game has.</summary>
    private static readonly Dictionary<string, string?> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["object"] = null, ["room"] = "object", ["thing"] = "object", ["direction"] = "object", ["region"] = "object", ["door"] = "thing",
        ["container"] = "thing", ["supporter"] = "thing", ["backdrop"] = "thing", ["person"] = "thing", ["device"] = "thing", ["man"] = "person",
        ["woman"] = "person", ["animal"] = "person", ["vehicle"] = "container", ["player's holdall"] = "container", ["concept"] = "object",
        ["value"] = null, ["scene"] = null, ["number"] = null, ["real number"] = null, ["text"] = null, ["truth state"] = null, ["time"] = null,
        ["rule"] = null, ["verb"] = null, ["figure name"] = null, ["sound name"] = null, ["external file"] = null, ["action name"] = null,
        ["unicode character"] = null, ["snippet"] = null, ["use option"] = null, ["table name"] = null, ["equation name"] = null,
    };

    private readonly Dictionary<string, string?> _kinds = new(Known, StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _plurals = new(StringComparer.OrdinalIgnoreCase) { ["people"] = "person", ["men"] = "man", ["women"] = "woman" };

    private string? KindOf(string name)
    {
        if (_kinds.ContainsKey(name)) return name;
        if (_plurals.TryGetValue(name, out var single)) return single;
        foreach (var (ending, instead) in new[] { ("ies", "y"), ("es", ""), ("s", "") })
            if (name.EndsWith(ending, StringComparison.OrdinalIgnoreCase) && _kinds.ContainsKey(name[..^ending.Length] + instead)) return name[..^ending.Length] + instead;
        return null;
    }

    /// <summary>The kind that some words end in: "closed openable
    /// container".</summary>
    private string? KindIn(List<Token> words)
    {
        for (var from = 0; from < words.Count; from++)
            if (KindOf(Join(words[from..])) is { } kind) return kind;
        return null;
    }

    private bool IsA(string? kind, string other)
    {
        for (var i = 0; kind is not null && i < 50; i++)
        {
            if (kind.Equals(other, StringComparison.OrdinalIgnoreCase)) return true;
            kind = _kinds.GetValueOrDefault(kind);
        }
        return false;
    }

    /// <summary>The kind after "a", as it is said: "list of numbers".</summary>
    private static string Said(List<Token> words) => Join(Bare(words)).ToLowerInvariant();

    // ── Sentences ──

    private readonly Dictionary<string, InformDeclaration> _found = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<InformDeclaration> _all = [];

    /// <summary>Every one, some of them more than once.</summary>
    public IReadOnlyList<InformDeclaration> All => _all;

    /// <summary>What each name is, by the sentence that says the most.</summary>
    public IReadOnlyDictionary<string, InformDeclaration> Names => _found;

    // Where the sentence being read is.
    private InformPiece _piece = null!;
    private (int Start, int End) _here;

    /// <param name="kinds">The kinds that are known without these.</param>
    public InformSource(IReadOnlyList<InformPiece> pieces, IEnumerable<(string Name, string? Super)>? kinds = null)
    {
        foreach (var (name, super) in kinds ?? []) _kinds[name] = super;
        var sentences = new List<(InformPiece Piece, (int, int) Here, List<Token> Tokens)>();
        var tables = new List<(InformPiece Piece, (int, int) Here, List<Token> Tokens)>();
        foreach (var piece in pieces)
        {
            var tokens = Read(piece.Text, piece.From, piece.To);
            for (var i = 0; i < tokens.Count;)
            {
                var paragraph = i == 0 || tokens[i - 1] is { Type: Mark.End, Text: "" };
                while (tokens[i].Type == Mark.Line || tokens[i].Text == "\t") i++;
                // All of a table, or an equation, is one thing.
                var whole = paragraph && i + 1 < tokens.Count && (tokens[i].Is("Table") || (tokens[i].Is("Equation") && tokens[i + 1].Is("-")));
                var end = tokens.FindIndex(i, t => t.Type == Mark.End && (!whole || t.Text.Length == 0));
                var sentence = tokens[i..end];
                i = end + 1;
                if (sentence.Count == 0) continue;
                var here = (sentence[0].Start, sentence[^1].End);
                if (whole) tables.Add((piece, here, sentence));
                else sentences.Add((piece, here, sentence.FindAll(t => t.Type != Mark.Line && t.Text != "\t")));
            }
        }
        // A kind may be used before it is made.
        for (var i = 0; i < 2; i++) foreach (var sentence in sentences) Kind(sentence.Tokens);
        foreach (var sentence in sentences)
        {
            (_piece, _here, var tokens) = sentence;
            Sentence(tokens);
        }
        var making = sentences.ConvertAll(s => s.Tokens).FindAll(s => s.Exists(t => t.Is("defined")));
        foreach (var table in tables)
        {
            (_piece, _here, var tokens) = table;
            Table(tokens, making);
        }
        // One only spoken of may have been named in full further on.
        _all.RemoveAll(d => !d.Sure && Full(d.Item.Name) is not null);
        foreach (var declared in _all) Keep(_found, declared);
    }

    private void Add(string name, string what, InformSaid said, List<Token> from, InformItem? item = null, string? comment = null)
    {
        if (from.Count == 0 || name.Length == 0) return;
        _all.Add(new(item ?? InformItem.Named(name, what, 0, comment), said, _piece, _here.Start, _here.End));
    }

    /// <summary>The names of things and rooms, by the word that each can be
    /// known by alone: "sink" is the vast marble sink.</summary>
    private readonly Dictionary<string, List<string>> _short = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _things = new(StringComparer.OrdinalIgnoreCase);

    private string? Full(string name)
    {
        if (_things.Contains(name)) return null;
        var words = name.Split(' ');
        foreach (var word in words)
            if (_short.TryGetValue(word, out var all) && all.FindLast(a => a.Split(' ') is var whole && whole.Length > words.Length && words.All(w => whole.Contains(w, StringComparer.OrdinalIgnoreCase))) is { } full) return full;
        return null;
    }

    /// <summary>A thing, a room, or a value. It may be known already by
    /// more words, unless this is "a" one.</summary>
    /// <returns>The name it has.</returns>
    private string? Thing(List<Token> words, string what, InformSaid said, bool called = false)
    {
        if (Name(words) is not { } name) return null;
        if (!words[0].Is("a") && !words[0].Is("an") && Full(name) is { } full) name = full;
        // A room called The Spot has that in its name.
        if (called && words[0].Text == "The") name = "The " + name;
        Add(name, what, said, words);
        if (said == InformSaid.Named || !_things.Add(name) && !IsA(what, "person")) return name;
        var all = name.Split(' ');
        if (all.Length == 1) return name;
        var end = Array.FindIndex(all, w => w is "of" or "from" or "for" or "with" or "in");
        Known(all[end > 0 ? end - 1 : ^1]);
        if (IsA(what, "person")) Known(all[0]);
        return name;

        void Known(string by)
        {
            if (!_short.TryGetValue(by, out var names)) _short[by] = names = [];
            if (!names.Contains(name)) names.Add(name);
        }
    }

    /// <summary>Of two sentences about one name, the one that says more is
    /// what it is: the narrower of two kinds, or else the later.</summary>
    private void Keep(Dictionary<string, InformDeclaration> names, InformDeclaration declared)
    {
        if (names.TryGetValue(declared.Key, out var had) && (had.Said > declared.Said
            || (had.Said == declared.Said && IsA(had.Item.What, declared.Item.What)))) return;
        names[declared.Key] = declared;
    }

    /// <summary>What there are names for at a place, which are not those of
    /// examples it is not in.</summary>
    /// <param name="writing">Whether the sentence at the place is being
    /// written: a name in it may be half of one.</param>
    public IEnumerable<InformDeclaration> At(int file, int cursor, bool writing = false)
    {
        var names = new Dictionary<string, InformDeclaration>(StringComparer.OrdinalIgnoreCase);
        foreach (var declared in _all)
        {
            var here = declared.Part.File == file && cursor >= declared.Part.From && cursor <= declared.Part.To;
            if (here ? writing && cursor >= declared.Start && cursor <= declared.End : declared.Part.Example) continue;
            Keep(names, declared);
        }
        return names.Values;
    }

    private static readonly HashSet<string> NotNames = new(StringComparer.OrdinalIgnoreCase)
        { "it", "he", "she", "they", "him", "her", "them", "here", "there", "nowhere", "everywhere", "nothing", "something", "someone", "player", "yourself", "noun", "second noun", "location", "world", "item", "result", "outcome", "this", "that" };

    /// <summary>What no name has in it, or not at its start.</summary>
    private static readonly HashSet<string> NeverIn = Set("is are was were has have if when while which who whose that can be called not usually");
    private static readonly HashSet<string> NeverFirst = Set("every each all no any most one two three exactly what there his its their either four five six seven eight nine ten plural if in on to by from with of");

    private static readonly HashSet<string> Directions = Set("north south east west northeast northwest southeast southwest up down inside outside above below port starboard fore aft");

    private static bool IsNumber(string text) => text.All(c => char.IsDigit(c) || c is '.' or '-' or ':' or '$' or '%');

    /// <summary>Some words as a name, or null when they are none.</summary>
    private string? Name(List<Token> words)
    {
        words = Bare(words);
        if (words.Count is 0 or > 10 || words.Exists(w => w.Type != Mark.Word || w.In(NeverIn)) || words[0].In(NeverFirst)) return null;
        var name = Join(words);
        return NotNames.Contains(name) || Directions.Contains(name) || KindOf(name) is not null || IsNumber(name) ? null : name;
    }

    private static readonly HashSet<string> Verbs = Set("is are has have can relates relate carries wears supports contains holds conceals");

    // ── Kinds of things ──

    private static readonly HashSet<string> AfterKind = Set("which that with in on called and usually");

    /// <summary>A rope is a kind of thing. The plural of ox is oxen.</summary>
    private void Kind(List<Token> sentence)
    {
        var be = sentence.FindIndex(t => t.Is("is") || t.Is("are"));
        if (be <= 0) return;
        if (sentence.FindIndex(t => t.Is("plural")) is >= 0 and var plural && plural + 1 < sentence.Count)
        {
            // Beside the name, or in a sentence of its own.
            if (plural < be - 1 && sentence[plural + 1].Is("of")) _plurals[Join(Bare(sentence[(be + 1)..]))] = Join(Bare(sentence[(plural + 2)..be]));
            else if (plural > 0 && sentence[plural - 1].Is("(") && sentence.FindIndex(plural, t => t.Is(")")) is > 0 and var close)
                _plurals[Join(sentence[(plural + 1)..close])] = Join(Bare(Outside(sentence[..plural])));
        }
        var kind = sentence.FindIndex(be, t => t.Is("kind") || t.Is("kinds"));
        if (kind < 0 || kind > be + 2 || sentence.Exists(t => t.Is(":") || t.Is(";"))) return;
        var super = kind + 1 < sentence.Count && sentence[kind + 1].Is("of") ? Said(Until(Outside(sentence[(kind + 2)..]), AfterKind)) : null;
        super = super is null ? null : KindOf(super) ?? super;
        foreach (var words in Listed(Outside(sentence[..be])))
        {
            if (words.Exists(w => w.Type != Mark.Word) || Join(Bare(words)) is not { Length: > 0 } name) continue;
            _kinds[name] = super == "value" ? null : super;
        }
    }

    /// <summary>What is not in parentheses.</summary>
    private static List<Token> Outside(List<Token> tokens)
    {
        var depth = 0;
        return tokens.FindAll(t =>
        {
            if (t.Is("(")) { depth++; return false; }
            if (t.Is(")")) { depth--; return false; }
            return depth <= 0;
        });
    }

    // ── What a sentence says ──

    /// <summary>The words that rules start with. The ones that nothing else
    /// does need no comma to be one.</summary>
    private static readonly HashSet<string> Rules = Set("instead before after check carry report when at for rule every persuasion unsuccessful visibility reaching setting does first last");
    private static readonly HashSet<string> Skipped = Set("include use understand release index test when if now say let");

    private void Sentence(List<Token> sentence)
    {
        while (sentence.Count > 0 && sentence[0].Type == Mark.Text) sentence = sentence[1..];
        if (sentence.Count < 2) return;
        if (sentence.FindIndex(t => t.Is(":")) is >= 0 and var colon) { Header(sentence[..colon], sentence[(colon + 1)..]); return; }
        if (sentence.FindIndex(t => t.Is(";")) >= 0 || (sentence[0].In(Skipped) && !sentence[1].Is("is") && !(sentence[0].Is("test") && !sentence.Exists(t => t.Is("with"))))) return;
        NamedRule(sentence);
        if (sentence[0].Is("this") || sentence[0].Is("to") || (sentence[0].In(Rules) && sentence.Exists(t => t.Is(",")))) return;
        // "Fixed in place" is not about a place.
        sentence = [.. sentence.Where((t, i) => !(i > 0 && t.Is("in") && sentence[i - 1].Is("fixed")) && !(i > 1 && t.Is("place") && sentence[i - 2].Is("fixed")))];

        var verb = sentence.FindIndex(1, t => t.In(Verbs));
        if (verb < 0) return;
        var (all, said) = (sentence[..verb], sentence[(verb + 1)..]);
        var subject = Outside(all);
        if (subject.Count == 0 || said.Count == 0 || subject.Exists(t => t.Is("verb"))) return;
        switch (sentence[verb].Text.ToLowerInvariant())
        {
            case "relates" or "relate":
                if (Name(subject) is { } relation) Add(relation.ToLowerInvariant() is var low && relation.All(c => !char.IsUpper(c) || c == relation[0]) ? low + " relation" : relation + " relation", Relation(said), InformSaid.Told, sentence);
                break;
            case "can":
                if (said[0].Is("be")) Either(subject, said[1..]);
                break;
            case "has" or "have":
                Has(subject, said);
                break;
            case "is" or "are":
                Is(sentence, subject, said);
                break;
            default:
                foreach (var item in Listed(Outside(said))) New(item, "thing");
                Thing(subject, "object", InformSaid.Named);
                break;
        }
    }

    /// <summary>What sort of relation it is, as Inform says it: "Loving
    /// relates various people to one person" is various-to-one.</summary>
    private static string Relation(List<Token> said)
    {
        said = Outside(said);
        if (said.Exists(t => t.Is("when"))) return "relation, defined";
        if (said.Exists(t => t.Is("groups"))) return "relation, in groups";
        var to = said.FindIndex(t => t.Is("to"));
        if (to < 1 || to + 1 >= said.Count) return "relation";
        var other = said[to + 1].Is("each") ? "each-other" : said[to + 1].Is("another") ? "another" : said[to + 1].Is("various") ? "various" : "one";
        return $"relation, {(said[0].Is("various") || other == "each-other" ? "various" : "one")}-to-{other}";
    }

    /// <summary>A lamp can be lit or unlit. With more than two they are
    /// values, and there is a kind of those.</summary>
    private void Either(List<Token> subject, List<Token> said)
    {
        if (said.Count > 0 && said[0].Is("either")) said = said[1..];
        var given = Given(said, "property");
        if (given?.StartsWith("its ", StringComparison.OrdinalIgnoreCase) == true) given = given[4..];
        var parts = Listed(Outside(said)).Select(p => (Words: p, Name: Join(Bare(p)))).Where(p => p.Name.Length > 0 && !p.Words.Exists(w => w.In(NeverIn) || w.Type != Mark.Word)).ToList();
        if (parts.Count == 0) return;
        var values = parts.Count > 2 ? given ?? Said(subject) + " condition" : null;
        foreach (var (words, name) in parts) Add(name, values ?? "property", InformSaid.Told, words);
        if (values is not null) Add(values, "kind", InformSaid.Told, said);
    }

    /// <summary>What is after "this is the", less what it is.</summary>
    private static string? Given(List<Token> sentence, string what)
    {
        for (var i = 0; i + 2 < sentence.Count; i++)
        {
            if (!sentence[i].Is("this") || !sentence[i + 1].Is("is")) continue;
            var end = sentence.FindIndex(i, t => t.Is(")") || t.Is(":"));
            var words = Bare(sentence[(i + 2)..(end < 0 ? sentence.Count : end)]);
            if (words.Count > 1 && words[^1].Is(what)) return Join(words[..^1]);
        }
        return null;
    }

    private void NamedRule(List<Token> sentence)
    {
        if (Given(sentence, "rule") is { } name) Add(name + " rule", "rule", InformSaid.Told, sentence);
    }

    /// <summary>A lamp has a number called oil.</summary>
    private void Has(List<Token> subject, List<Token> said)
    {
        said = Outside(said);
        var called = said.FindIndex(t => t.Is("called"));
        if (called <= 0) return;
        var name = Until(said[(called + 1)..], AfterKind);
        if (Join(Bare(name)) is not { Length: > 0 } text) return;
        // An action, and a rulebook, have variables.
        var what = subject[^1].Is("action") || subject[^1].Is("activity") ? $"{subject[^1].Text.ToLowerInvariant()} variable, {Said(said[..called])}"
            : subject[^1].Is("rulebook") || subject[^1].Is("rules") ? $"rulebook variable, {Said(said[..called])}" : "property";
        Add(text, what, InformSaid.Told, name);
    }

    private static readonly HashSet<string> AfterPlace = Set("which that with when and is are called while");
    private static readonly HashSet<string> Stops = Set("which that with when while in on under inside of here from called carried worn part above below north south east west northeast northwest southeast southwest up down outside undescribed");
    private static readonly HashSet<string> Often = Set("usually always normally seldom never initially");
    private static readonly HashSet<string> Holding = Set("carrying wearing holding supporting containing");

    private static readonly HashSet<string> Pronouns = Set("it he she they");

    /// <summary>Words for things alone, and not for rooms.</summary>
    private static readonly HashSet<string> OfThings = Set("scenery edible inedible wearable portable fixed pushable carried worn");

    /// <summary>What "it" would be.</summary>
    private List<string> _it = [];

    /// <summary>A sentence with "is" as its verb, which is most of them.</summary>
    private void Is(List<Token> sentence, List<Token> subject, List<Token> all)
    {
        var said = Outside(all);
        if (said.Count == 0 || said[0].Is("not")) return;
        // A rule is put somewhere, and a table makes what is in it.
        if (said[0].Is("listed") || said[0].Is("defined")) return;
        var of = subject.Exists(t => t.Is("of"));
        // The best number is always 7.
        if (said[0].Is("always") && !of && Name(subject) is { } constant) Add(constant, "variable", InformSaid.Placed, subject);
        if (said[0].In(Often)) return;
        if (said[0].Is("either")) { Either(subject, all); return; }

        // In the Hall is a rope. North of the Hall is the Garden.
        if (Place(subject) is { } where)
        {
            Thing(where.At, where.What, InformSaid.Named);
            _it = [.. Listed(said).Select(item => New(item, where.What == "room" ? "room" : "thing")).OfType<string>()];
            return;
        }
        if (said[0].In(Holding)) { foreach (var item in Listed(said[1..])) New(item, "thing"); return; }

        // There is a room called the Hall. A man called Bob is here.
        if (said.FindIndex(t => t.Is("called")) is > 0 and var called && !Place(said[..called]).HasValue) _it = [.. new[] { New(said, "thing") }.OfType<string>()];
        var before = subject.FindIndex(t => t.Is("called"));
        var kindSaid = before > 0 ? KindIn(Bare(subject[..before])) : null;
        if (before > 0) subject = subject[(before + 1)..];
        Places(said);
        if (subject.Count == 0) return;
        if (subject[0].Is("there"))
        {
            // More words than this are not all of its name.
            if (!said.Exists(t => t.Is("called")) && Until(said, Stops).Count < 5 && New(said, "thing") is { } there) _it = [there];
            return;
        }

        // A cold, drippy thing.
        var head = Bare(Until(said.FindAll(t => !t.Is(",")), Stops));
        var are = sentence.Exists(t => t.Is("are"));
        var names = are || subject.Exists(t => t.Is(",")) ? Listed(subject) : [subject];

        void Each(string what, InformSaid how)
        {
            // It is a door.
            if (subject.Count == 1 && subject[0].In(Pronouns)) foreach (var name in _it) Add(name, what, how, subject);
            else _it = [.. names.Select(words => Thing(words, what, how, before > 0)).OfType<string>()];
        }

        if (said.FindIndex(t => t.Is("kind") || t.Is("kinds")) is >= 0 and <= 1)
        {
            foreach (var words in names)
                if (Join(Bare(words)) is { Length: > 0 } name) Add(name, _kinds.GetValueOrDefault(name) is { } super ? $"kind of {super}" : "kind", InformSaid.Told, words);
            return;
        }
        // The colours are red, green and blue.
        if (KindOf(Join(Bare(subject))) is { } values && !IsA(values, "object") && (are || said.Exists(t => t.Is(","))))
        {
            foreach (var words in Listed(said))
                if (Name(words) is { } name) Add(name, values, InformSaid.Told, words);
            return;
        }
        void Variable(string kind)
        {
            foreach (var words in names)
                if (Name(words) is { } name) Add(name, $"variable, {kind}", InformSaid.Told, words);
        }
        if (said.FindIndex(t => t.Is("varies") || t.Is("vary")) is > 1 and var varies) { Variable(Said(said[..(varies - 1)])); return; }
        if (head.Count == 0 && said[0].Type == Mark.Text) return;
        if (Bare(said) is { Count: > 1 } last && last[^1].Is("variable")) { Variable(Said(last[..^1])); return; }
        if (said.FindIndex(t => t.Is("action")) is >= 0 and <= 3 and var act && !of && said.FindIndex(t => t.Is("applying")) is var applying && (applying > act || said.Count == act + 1))
        {
            if (Name(subject) is { } action) Action(action, applying < 0 ? [] : said[(applying + 1)..], subject);
            return;
        }
        if (said.FindIndex(t => t.Is("activity")) is >= 0 and <= 3)
        {
            var words = Bare(subject);
            if (words.Count > 1 && words[^1].Is("something")) words = words[..^1];
            if (Name(words) is { } name) Add(char.ToLowerInvariant(name[0]) + name[1..], "activity", InformSaid.Told, words);
            return;
        }
        if (said.FindIndex(t => t.Is("rulebook")) is >= 0 and <= 6) { Rulebook(subject); return; }
        if (said.Exists(t => t.Is("file")) && said[0].Is("the") && Join(Bare(subject)) is var file && file.Contains(' '))
        {
            var what = file.StartsWith("Figure", StringComparison.OrdinalIgnoreCase) ? "figure name" : file.StartsWith("Sound", StringComparison.OrdinalIgnoreCase) ? "sound name" : null;
            if (what is not null) { Add(file, what, InformSaid.Told, subject); return; }
        }
        if (said[0].Is("called"))
        {
            if (subject.FindIndex(t => t.Is("file")) is >= 0) Add(Join(Bare(subject)), "external file", InformSaid.Told, subject);
            return;
        }
        if (KindIn(head) is { } kind) { Each(kind, InformSaid.Told); return; }
        if (kindSaid is not null) { Each(kindSaid, InformSaid.Told); return; }
        if (Place(said) is { } at) { Each(at.What == "room" ? "room" : "thing", InformSaid.Placed); return; }
        if (said[0].Is("here") || said[0].Is("nowhere") || said[0].Is("everywhere") || said.Exists(t => t.In(OfThings))) { if (!of || said[0].Is("here") || said[0].Is("carried") || said[0].Is("worn")) Each("thing", InformSaid.Placed); return; }
        // The lamp is blue. It is a name, most likely, but not of what.
        if (of || before > 0 || said[0].Type != Mark.Word || IsNumber(said[0].Text) || said[0].In(Verbs) || said[0].In(Articles)
            || subject[^1].Is("rule") || subject[^1].Is("rules") || subject[^1].Is("response") || !(subject[0].In(Articles) || char.IsUpper(subject[0].Text[0]))) return;
        Each("object", InformSaid.Named);
    }

    private void Rulebook(List<Token> subject)
    {
        var words = Bare(subject);
        if (words.Count > 1 && (words[^1].Is("rules") || words[^1].Is("rulebook") || words[^1].Is("rule"))) words = words[..^1];
        if (Name(words) is { } name) Add(name + " rulebook", "rulebook", InformSaid.Told, words);
    }

    /// <summary>What some words say something is in, on, or beyond, and
    /// what that has to be.</summary>
    private static (List<Token> At, string What)? Place(List<Token> words)
    {
        if (words.Count == 0) return null;
        if (words[0].In(Directions))
        {
            if (words.Count == 1) return ([], "room");
            if (words[1].Is("of") || words[1].Is("from")) return (Until(words[2..], AfterPlace), "room");
            if (words[0].Is("above") || words[0].Is("below")) return (Until(words[1..], AfterPlace), "room");
            if (!words[0].Is("inside")) return null;
        }
        if (words[0].Is("on")) return (Until(words[1..], AfterPlace), "supporter");
        // A room or a container.
        if (words[0].Is("in") || words[0].Is("inside") || words[0].Is("under")) return (Until(words[1..], AfterPlace), "object");
        var part = words.FindIndex(t => t.Is("part"));
        return part is 0 or 1 && part + 1 < words.Count && words[part + 1].Is("of") ? (Until(words[(part + 2)..], AfterPlace), "thing") : null;
    }

    /// <summary>The rooms and things that something is said to be by.</summary>
    private void Places(List<Token> said)
    {
        for (var i = 0; i < said.Count; i++)
        {
            if (said[i].Is("called") || said[i].Type == Mark.Text) return;
            if (!(said[i].In(Directions) || said[i].Is("in") || said[i].Is("on") || said[i].Is("part")) || Place(said[i..]) is not { } place) continue;
            Thing(place.At, place.What, InformSaid.Named);
        }
    }

    private static readonly HashSet<string> With = Set("with");

    /// <summary>Something said to be somewhere: a name, or a kind and what
    /// it is called. Gives the name.</summary>
    private string? New(List<Token> item, string what)
    {
        if (item.FindIndex(t => t.Is("called")) is >= 0 and var called)
        {
            var words = Until(item[(called + 1)..], With);
            if (item[..called].Exists(t => t.Is("rulebook"))) { Rulebook(words); return null; }
            var kind = KindIn(Bare(item[..called]));
            return Thing(words, kind ?? what, kind is null ? InformSaid.Placed : InformSaid.Told, called: true);
        }
        // A small lamp is no name, if there are lamps.
        var said = Until(item, Stops);
        if (said.Count > 0 && item.Exists(t => t.Is("of")) && !Bare(item).Exists(t => t.In(NeverIn)) && Place(item) is null) said = Until(item, AfterPlace);
        return said.Count > 0 && (said[0].Is("the") || KindIn(Bare(said)) is null) ? Thing(said, what, InformSaid.Placed) : null;
    }

    // ── Actions ──

    /// <summary>An action has places for what it applies to, as the index
    /// writes them: the first where "it" is, or else at the end.</summary>
    private void Action(string name, List<Token> applying, List<Token> from)
    {
        var to = Listed(Until(applying, Set("with requiring")))
            .SelectMany(p => p.Exists(t => t.Is("two")) ? new[] { p, p } : [p])
            .Select(p => p.FindAll(t => !(t.In(Articles) || t.Is("to") || t.Is("one") || t.Is("two") || t.Is("visible") || t.Is("touchable") || t.Is("carried")))).Select(Join)
            // Only "it" makes room for another.
            .Where(w => w.Length > 0 && w != "nothing").Take(name.Split(' ').Contains("it") ? 2 : 1)
            .Select(w => w is "thing" or "things" || IsA(KindOf(w), "object") ? new InformPart(true, "something", [], false)
                : w is "topic" or "text" ? new InformPart(true, "some text", [], false) : new InformPart(false, w, [w], false)).ToList();
        var parts = new List<InformPart>();
        var words = name.Split(' ');
        words[0] = words[0].ToLowerInvariant();
        foreach (var word in words)
        {
            if (word != "it") parts.Add(new(false, word, [word], false));
            else if (to.Count > 0) { parts.Add(to[0]); to.RemoveAt(0); }
        }
        parts.AddRange(to);
        var item = InformItem.Whole(parts, "action", 0, InformUse.Value, block: false, null);
        Add(item.Name, "action", InformSaid.Told, from, item);
    }

    // ── Phrases ──

    /// <summary>What has a colon after it: a phrase, a definition, or a
    /// rule, which may have a name.</summary>
    private void Header(List<Token> header, List<Token> body)
    {
        if (header.Count == 0) return;
        if (header[0].Is("definition") && header.Count == 1) { Definition(body); return; }
        if (!header[0].Is("to") || header.Count < 2) { NamedRule(header); return; }

        var (what, use, from) = ("phrase", InformUse.Statement, 1);
        var block = false;
        var before = "";
        if (header[1].Is("say")) (what, use, from) = ("text substitution", InformUse.Say, 2);
        else if (header[1].Is("decide") && header.Count > 3)
        {
            if (header[2].Is("if") || header[2].Is("whether")) (block, before, from) = (true, "if ", 3);
            else if (header[2].Is("which") || header[2].Is("what"))
            {
                var be = header.FindIndex(3, t => t.Is("is") || t.Is("are"));
                if (be < 0) return;
                var kind = Said(header[3..be]);
                (what, use, from) = ($"phrase, {(kind.Length == 1 ? "value" : kind)}", InformUse.Value, be + 1);
                while (from < header.Count && header[from].In(Articles)) from++;
            }
        }
        var form = new List<string>();
        for (var i = from; i < header.Count; i++)
        {
            if (header[i].Is(",")) break;
            if (header[i].Is(")") || header[i].Type == Mark.Text) continue;
            if (!header[i].Is("(")) { form.Add(header[i].Text); continue; }
            var close = header.FindIndex(i, t => t.Is(")"));
            if (close < 0) close = header.Count;
            // (this is dimming) names it, and is not part of it.
            var inside = header[(i + 1)..close];
            if (inside.Count > 0 && !inside[0].Is("this")) form.Add($"({(Parameter(inside) is var (_, taken) ? taken : Said(inside))})");
            i = close;
        }
        var parts = GameIndex.Read(before + string.Join(' ', form));
        if (!parts.Exists(p => !p.Slot && p.Text.Any(char.IsLetter))) return;
        var item = InformItem.Whole(parts, what, 0, use, block, null);
        Add(item.Name, what, InformSaid.Told, header, item);
    }

    /// <summary>L - a lamp.</summary>
    private static (List<Token> Name, string Kind)? Parameter(List<Token> words)
    {
        var dash = words.FindIndex(t => t.Is("-") || t.Is("--"));
        return dash > 0 ? (words[..dash], OfKind().Replace(Said(words[(dash + 1)..]), "")) : null;
    }

    [GeneratedRegex(@" of kind [a-z]$")]
    private static partial Regex OfKind();

    /// <summary>A lamp is bright rather than dim if its oil is over 5.</summary>
    private void Definition(List<Token> said)
    {
        said = Outside(said);
        var be = said.FindIndex(t => t.Is("is") || t.Is("are"));
        if (be < 0) return;
        var end = said.FindIndex(be, t => t.Is("if") || t.Is(":") || t.Is("when") || t.Is(","));
        var words = said[(be + 1)..(end < 0 ? said.Count : end)];
        var rather = words.FindIndex(t => t.Is("rather"));
        foreach (var part in rather < 0 ? [words] : new[] { words[..rather], words[Math.Min(rather + 2, words.Count)..] })
            if (Join(part) is { Length: > 0 } name) Add(name, "adjective", InformSaid.Told, part);
    }

    // ── Tables ──

    /// <summary>A table and its columns, or an equation. The things in a
    /// first column may be what the table makes.</summary>
    private void Table(List<Token> table, List<List<Token>> sentences)
    {
        var end = table.FindIndex(t => t.Type == Mark.Line);
        var title = table[..(end < 0 ? table.Count : end)];
        if (title.Count < 2) return;
        if (title[0].Is("equation")) { Add(Join(title[2..]), "equation", InformSaid.Told, title); return; }
        // A sentence may start with the word, but its line has a verb.
        if (!title[1].Is("of") && !(title.Count > 2 && title[2].Is("-")) && title.Count > 2) { Sentence(table.FindAll(t => t.Type != Mark.Line)); return; }
        var name = Join(Outside(title));

        var rows = new List<List<Token>>();
        foreach (var token in end < 0 ? [] : table[end..])
        {
            if (token.Type == Mark.Line) rows.Add([]);
            else rows[^1].Add(token);
        }
        var columns = new List<string>();
        foreach (var cell in rows.Count == 0 ? [] : Cells(rows[0]))
        {
            if (Join(Outside(cell)) is not { Length: > 0 } column) continue;
            var kind = cell.FindIndex(t => t.Is("(")) is > 0 and var open ? Said(cell[open..]) : "";
            columns.Add(kind.Length > 0 ? $"{column}, {kind}" : column);
            Add(column + " entry", kind.Length > 0 ? $"table column, {kind}" : "table column", InformSaid.Told, cell);
        }
        Add(name, "table", InformSaid.Told, title, comment: columns.Count > 0 ? string.Join('\n', columns) : null);

        // Some colours are defined by the Table of Hues.
        var made = sentences.Find(s => s.FindIndex(t => t.Is("defined")) is > 1 and var by && by + 1 < s.Count && s[by + 1].Is("by")
            && Join(Bare(s[(by + 2)..])).Equals(name, StringComparison.OrdinalIgnoreCase));
        if (made is null) return;
        var of = KindIn(Bare(Until(made[..(made.FindIndex(t => t.Is("defined")) - 1)], Stops)));
        if (of is null) return;
        foreach (var row in rows.Skip(1))
            if (Cells(row).FirstOrDefault() is { } cell && !cell[0].Text.StartsWith("--", StringComparison.Ordinal)) Thing(cell, of, InformSaid.Told);
    }

    private static List<List<Token>> Cells(List<Token> row)
    {
        var cells = new List<List<Token>> { new() };
        foreach (var token in row)
        {
            if (token.Text != "\t") cells[^1].Add(token);
            else if (cells[^1].Count > 0) cells.Add([]);
        }
        return cells.FindAll(c => c.Count > 0);
    }

    // ── Names of the rule ──

    /// <summary>The names that only the rule or phrase around a place has
    /// there: what it is given, what "let" and "repeat" make, and what is
    /// "called" something. One is gone at the first line that is less
    /// indented than where it was made.</summary>
    public static List<InformItem> Locals(string text, int from, int at)
    {
        // It starts after the last empty line.
        var start = at;
        while (start > from)
        {
            var line = text.LastIndexOf('\n', start - 1);
            if (line < from) { start = from; break; }
            var before = line == 0 ? -1 : text.LastIndexOf('\n', line - 1);
            if (text.AsSpan(before + 1, line - before - 1).IsWhiteSpace()) { start = line + 1; break; }
            start = line;
        }
        var names = new List<(string Name, string What, int Depth)>();
        var tokens = Read(text, start, at);
        // What is being written at the place is not one yet.
        tokens.RemoveAt(tokens.Count - 1);
        var body = false;
        for (var i = 0; i < tokens.Count;)
        {
            var next = tokens.FindIndex(i, t => t.Type == Mark.Line);
            if (next < 0) next = tokens.Count;
            var line = tokens[i..next];
            var depth = line.TakeWhile(t => t.Text == "\t").Count();
            line = line[depth..];
            i = next + 1;
            var last = i >= tokens.Count;
            // One with nothing on it is only a line when it is this one.
            if (line.Count == 0 && !last) continue;
            names.RemoveAll(n => n.Depth > depth);
            Within(line, depth, last, ref body, names);
        }
        // The last to have a name is the one that has it.
        names.Reverse();
        return [.. names.DistinctBy(n => n.Name, StringComparer.OrdinalIgnoreCase).Select(n => InformItem.Named(n.Name, n.What, -1, null, SymbolKind.Local))];
    }

    private static void Within(List<Token> line, int depth, bool last, ref bool body, List<(string Name, string What, int Depth)> names)
    {
        // The old way to have a block has its end in words.
        var inner = line.Exists(t => t.Is("begin")) ? depth : depth + 1;
        void Make(List<Token> words, string? kind, int at)
        {
            if (Join(Bare(words)) is { Length: > 0 } name && words.Count < 8) names.Add((name, kind is null ? "local variable" : $"local variable, {kind}", at));
        }
        for (var i = 0; i < line.Count; i++)
        {
            var token = line[i];
            // A sentence that ends takes its names with it.
            if (token.Type == Mark.End && token.Text == ".") { names.Clear(); body = false; continue; }
            if (token.Is(":")) { body = true; continue; }
            if (token.Is("(") && line.FindIndex(i, t => t.Is(")")) is > 0 and var close)
            {
                var inside = line[(i + 1)..close];
                // What an "if" calls something is for what is inside that.
                var at = body && line.Exists(t => t.Is(":")) ? inner : depth;
                if (inside.Count > 1 && inside[0].Is("called")) Make(inside[1..], KindBefore(line[..i]), at);
                else if (!body && Parameter(inside) is var (name, kind)) Make(name, kind, 0);
                continue;
            }
            if (token.Is("let") && line.FindIndex(i, t => t.Is("be")) is > 0 and var be)
            {
                var end = line.FindIndex(be, t => t.Is(";") || t.Is(",") || t.Type == Mark.End);
                // One whose value is still being written can't be used in it.
                if (end < 0 && last) continue;
                Make(line[(i + 1)..be], Value(line[(be + 1)..(end < 0 ? line.Count : end)]), depth);
            }
            else if (token.Is("repeat") && i + 2 < line.Count && line[i + 1].Is("with") && line.FindIndex(i, t => t.Is("running")) is > 0 and var running)
                Make(line[(i + 2)..running], null, inner);
        }
    }

    /// <summary>What a value is, where that can be told from how it is
    /// written.</summary>
    private static string? Value(List<Token> value)
    {
        if (value.Count == 0) return null;
        if (value[0].Type == Mark.Text) return "text";
        if (value.Count == 1 && value[0].Text.All(char.IsAsciiDigit)) return "number";
        if (value.Count == 1 && (value[0].Is("true") || value[0].Is("false"))) return "truth state";
        if (value.Count > 1 && (value[0].Is("a") || value[0].Is("an")) && (Known.ContainsKey(Said(value)) || Said(value).StartsWith("list of ", StringComparison.Ordinal))) return Said(value);
        return null;
    }

    /// <summary>The kind just before "(called the victim)".</summary>
    private static string? KindBefore(List<Token> words)
    {
        if (words.Count == 0) return null;
        if (words[^1].Is("someone")) return "person";
        return Known.ContainsKey(words[^1].Text) ? words[^1].Text.ToLowerInvariant() : null;
    }
}
