using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>A word of a predicate's name, or a place for an argument.</summary>
/// <param name="Text">The word, or what to write in the place.</param>
internal readonly record struct Part(bool Slot, string Text);

/// <summary>What can be written at a place in a Dialog source: objects,
/// the rule's variables, and whole predicates, whose names are spread
/// around their arguments. All of the game's files are its own list, the
/// library among them, so nothing is read from disk.</summary>
/// <param name="calm">Whether it is for CalmDialog.</param>
internal sealed partial class DialogCompleter(bool calm = false) : Completer
{
    protected override StringComparer Names => StringComparer.OrdinalIgnoreCase;

    // Dialog has nothing for the shared parts to read.
    protected override FileSymbols Scan(string text) => FileSymbols.None;
    protected override string ReadFile(string path) => "";
    protected override IReadOnlyList<Symbol> BuiltIn => [];
    protected override (List<string> Files, List<string> Folders) Libraries(CompletionRequest request) => ([], []);
    protected override CompletionContext Context(CompletionRequest request, FileSymbols file, string text, int start, IReadOnlyDictionary<string, List<string>> supers) =>
        new(_ => null, null, [], []);
    protected override Func<Symbol, Call?> Calling(FileSymbols file, string text, int start) => _ => null;
    protected override IReadOnlyList<string> Parameters(string takes) => [];

    // A predicate has its places named in it as it goes in.
    public override string? Wanted(CompletionRequest request) => null;

    // ── The place ──

    private static bool IsDialogName(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';

    /// <summary>Where a comment starts on a line, or its length.</summary>
    private static int CommentAt(string line)
    {
        for (var i = 0; i + 1 < line.Length; i++)
        {
            if (line[i] == '\\') i++;
            else if (line[i] == '%' && line[i + 1] == '%') return i;
        }
        return line.Length;
    }

    /// <summary>The parenthesis that is open at a place on its line, the
    /// innermost, or -1.</summary>
    private static int OpenAt(string text, int at)
    {
        var from = at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;
        var open = new Stack<int>();
        for (var i = from; i < at; i++)
        {
            if (text[i] == '\\') i++;
            else if (text[i] == '(') open.Push(i);
            else if (text[i] == ')') open.TryPop(out _);
        }
        return open.Count > 0 ? open.Peek() : -1;
    }

    /// <summary>An object or a variable at a place: from its sigil to its
    /// end, or null.</summary>
    private static (int Start, int End)? SigilAt(string text, int at)
    {
        var start = at;
        while (start > 0 && IsDialogName(text[start - 1])) start--;
        if (start == 0 || text[start - 1] is not ('#' or '$')) return null;
        var end = at;
        while (end < text.Length && IsDialogName(text[end])) end++;
        return (start - 1, end);
    }

    /// <summary>An object or a variable; or else what has been written of
    /// a predicate, from its parenthesis.</summary>
    public override (int Start, int End) Target(string text, int at)
    {
        if (SigilAt(text, at) is { } sigil) return sigil;
        var open = OpenAt(text, at);
        return open < 0 ? (at, at) : (open, at);
    }

    public override bool InText(string text, int at)
    {
        var from = at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;
        var line = text[from..at];
        if (CommentAt(line) < line.Length) return true;
        return SigilAt(text, at) is null && OpenAt(text, at) < 0;
    }

    // ── Matching ──

    private static bool IsPredicate(string typed) => typed.StartsWith('(');

    /// <summary>The parts of what is between parentheses.</summary>
    private static List<Part> Parts(string inside)
    {
        var parts = new List<Part>();
        for (var i = 0; i < inside.Length;)
        {
            var c = inside[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            var start = i;
            // A negated query is one argument with its "~".
            if (c == '~' && i + 1 < inside.Length && inside[i + 1] == '(') c = inside[++i];
            if (c is '(' or '[')
            {
                var close = c == '(' ? ')' : ']';
                var depth = 0;
                for (; i < inside.Length; i++)
                {
                    if (inside[i] == '\\') i++;
                    else if (inside[i] == c) depth++;
                    else if (inside[i] == close && --depth == 0) { i++; break; }
                }
                parts.Add(new(true, inside[start..Math.Min(i, inside.Length)]));
                continue;
            }
            while (i < inside.Length && !char.IsWhiteSpace(inside[i]) && inside[i] is not ('(' or '['))
                i += inside[i] == '\\' ? 2 : 1;
            var word = inside[start..Math.Min(i, inside.Length)];
            // "<" and ">" alone are words, of the comparisons.
            var slot = word[0] is '$' or '#' or '@' || word == "*" || word.All(char.IsAsciiDigit)
                || (word.Length > 1 && word[0] == '-' && word.Skip(1).All(char.IsAsciiDigit));
            parts.Add(new(slot, word));
        }
        return parts;
    }

    /// <summary>A query as the predicate it asks, where CalmDialog has it
    /// calculate: what "+=" and the rest change, whose value comes last
    /// unless a "$" is where it is, or the comparison, with each side one
    /// argument.</summary>
    private static List<Part> Plain(List<Part> parts)
    {
        var at = parts.FindIndex(Assigns);
        if (at > 0) return parts[..at].Any(p => p.Text == "$") ? parts[..at] : [.. parts[..at], new(true, "$")];
        at = parts.FindIndex(p => !p.Slot && p.Text is "=" or "<" or ">" or "<=" or ">=");
        return at > 0 && at < parts.Count - 1 && parts.Count > 3 ? [new(true, "$"), parts[at], new(true, "$")] : parts;
    }

    private static bool Assigns(Part part) => !part.Slot && part.Text is "+=" or "-=" or "*=" or "/=" or "%=";

    private static List<Part> Typed(string typed) => Parts(typed[1..]);

    /// <summary>Where in a predicate's name what is typed fits, or -1. The
    /// last word may be part of one.</summary>
    private static int Fit(IReadOnlyList<Part> head, List<Part> typed, bool open)
    {
        if (!typed.Any(p => !p.Slot)) return -1;
        for (var at = 0; at + typed.Count <= head.Count; at++)
        {
            var fits = true;
            for (var i = 0; fits && i < typed.Count; i++)
            {
                var (want, got) = (head[at + i], typed[i]);
                fits = want.Slot == got.Slot && (want.Slot
                    || (open && i == typed.Count - 1
                        ? want.Text.StartsWith(got.Text, StringComparison.OrdinalIgnoreCase)
                        : want.Text.Equals(got.Text, StringComparison.OrdinalIgnoreCase)));
            }
            if (fits) return at;
        }
        return -1;
    }

    /// <summary>Three letters of the words of a predicate, or of an object
    /// or variable with its sigil, with the cursor at the end of one.</summary>
    public override bool Worth(string typed)
    {
        if (typed.Length == 0) return false;
        if (!IsPredicate(typed)) return typed[0] is '#' or '$' && typed.Length >= 3;
        if (char.IsWhiteSpace(typed[^1])) return false;
        var parts = Typed(typed);
        return parts.Count > 0 && !parts[^1].Slot && parts.Where(p => !p.Slot).Sum(p => p.Text.Length) >= 3;
    }

    public override bool Matches(CompletionItem item, string typed)
    {
        if (!IsPredicate(typed)) return base.Matches(item, typed);
        return item.Head is { } head && Fit(head, Typed(typed), !char.IsWhiteSpace(typed[^1])) >= 0;
    }

    /// <summary>Every word of the name is there, the last as the last
    /// typed.</summary>
    public override bool Whole(CompletionItem item, string typed)
    {
        if (!IsPredicate(typed)) return base.Whole(item, typed);
        if (item.Head is not { } head) return false;
        var parts = Typed(typed);
        var at = Fit(head, parts, open: false);
        return at >= 0 && !head.Where((p, i) => !p.Slot && (i < at || i >= at + parts.Count)).Any();
    }

    public override string Query(string typed) => !IsPredicate(typed) ? typed
        : string.Join(' ', Typed(typed).Where(p => !p.Slot).Select(p => p.Text));

    public override string Hint(CompletionItem item, string typed) =>
        IsPredicate(typed) ? item.Name : base.Hint(item, typed);

    /// <summary>A predicate goes in whole, keeping the arguments already
    /// written, with the first place still to be filled selected.</summary>
    public override Insertion Insert(CompletionItem item, string line, int start, int cursor)
    {
        if (item.Head is not { } head)
        {
            var (_, end) = SigilAt(line, cursor) ?? (start, cursor);
            return new(start, end, item.Name, start + item.Name.Length, start + item.Name.Length);
        }
        var typed = Typed(line[start..cursor]);
        var at = Fit(head, typed, open: cursor > 0 && !char.IsWhiteSpace(line[cursor - 1]));
        var filled = new string?[head.Count];
        if (at >= 0)
        {
            for (var i = 0; i < typed.Count; i++)
                if (typed[i].Slot) filled[at + i] = typed[i].Text;
        }
        else
        {
            var given = new Queue<string>(typed.Where(p => p.Slot).Select(p => p.Text));
            for (var i = 0; i < head.Count; i++)
                if (head[i].Slot && given.TryDequeue(out var argument)) filled[i] = argument;
        }
        var text = new StringBuilder("(");
        (int From, int To)? empty = null;
        for (var i = 0; i < head.Count; i++)
        {
            if (i > 0) text.Append(' ');
            var from = start + text.Length;
            text.Append(filled[i] ?? head[i].Text);
            if (!head[i].Slot || filled[i] is not null) continue;
            // Of "($)" and "@name", only what is to be typed over.
            var place = head[i].Text;
            empty ??= (from + (place[0] is '(' or '@' ? 1 : 0), start + text.Length - (place[0] == '(' ? 1 : 0));
        }
        text.Append(')');
        var to = cursor < line.Length && line[cursor] == ')' ? cursor + 1 : cursor;
        var after = start + text.Length;
        return new(start, to, text.ToString(), empty?.From ?? after, empty?.To ?? after, to > cursor ? "paren" : "autoparen");
    }

    // ── Reading a source ──

    /// <param name="Named">Whether the names of its places are the ones
    /// its declaration gives.</param>
    private sealed record Head(List<Part> Parts, string? About, bool Named);

    /// <summary>Somewhere that objects are named as the arguments of a
    /// predicate. "*" is already the object it stands for.</summary>
    private sealed record Use(List<Part> Parts, int From, int To);

    private sealed record Read(List<Head> Heads, List<(string Name, int At)> Objects, Dictionary<string, string> Printed)
    {
        public List<Use> Uses { get; } = [];

        /// <summary>The traits that are said of an object, as "(room *)"
        /// with nothing after it.</summary>
        public List<(string Trait, string Name)> Traits { get; } = [];
    }

    private readonly ConcurrentDictionary<string, (string Text, Read Read)> _read = new();

    private Read ReadOf(GameText file)
    {
        var key = file.Path ?? file.Name;
        if (_read.TryGetValue(key, out var kept) && kept.Text == file.Text) return kept.Read;
        var read = Parse(file.Text);
        _read[key] = (file.Text, read);
        return read;
    }

    /// <summary>The parenthesised expression that starts at a place, ending
    /// on the same line: what is inside it, and where it ends.</summary>
    private static (string Inside, int End)? Group(string line, int at)
    {
        if (at >= line.Length || line[at] != '(') return null;
        var depth = 0;
        for (var i = at; i < line.Length; i++)
        {
            if (line[i] == '\\') i++;
            else if (line[i] == '(') depth++;
            else if (line[i] == ')' && --depth == 0) return (line[(at + 1)..i], i + 1);
        }
        return null;
    }

    /// <summary>Predicates are what heads rules, what is declared, and what
    /// is set with (now). A query alone defines nothing, and may be a
    /// mistake.</summary>
    private static Read Parse(string text)
    {
        var read = new Read([], [], new(StringComparer.OrdinalIgnoreCase));
        var comment = new List<string>();
        string? topic = null;
        var offset = 0;
        foreach (var whole in text.Split('\n'))
        {
            var cut = CommentAt(whole);
            var line = whole[..cut].TrimEnd();
            foreach (Match match in ObjectName().Matches(line))
                read.Objects.Add((match.Value, offset + match.Index));
            var lineAt = offset;
            offset += whole.Length + 1;

            if (line.Length == 0)
            {
                var said = whole[cut..].Trim('%', ' ', '\t', '\r');
                if (cut == 0 && said.Any(char.IsLetter)) comment.Add(said);
                else comment.Clear();
                continue;
            }
            var about = comment.Count > 0 ? string.Join(' ', comment) : null;
            comment.Clear();

            if (line.StartsWith('#')) topic = ObjectName().Match(line).Value;
            else if (!char.IsWhiteSpace(line[0])) Define(read, line, about, topic);
            AddUses(read, line, lineAt, topic);

            for (var now = line.IndexOf("(now)", StringComparison.Ordinal); now >= 0; now = line.IndexOf("(now)", now + 1, StringComparison.Ordinal))
            {
                var at = now + 5;
                while (at < line.Length && line[at] is ' ' or '\t' or '~') at++;
                if (Group(line, at) is { } set) Add(read, set.Inside, null, named: false);
            }
        }
        return read;
    }

    private static void AddUses(Read read, string line, int offset, string? topic)
    {
        if (!line.Contains('#') && !(topic is not null && line.Contains('*'))) return;
        for (var open = line.IndexOf('('); open >= 0; open = line.IndexOf('(', open + 1))
        {
            if ((open > 0 && line[open - 1] == '\\') || Group(line, open) is not { } group) continue;
            var parts = Parts(group.Inside).ConvertAll(p => p.Text == "*" && topic is not null ? new Part(true, topic) : p);
            if (!parts.Exists(p => !p.Slot) || !parts.Exists(IsObject)) continue;
            read.Uses.Add(new(parts, offset + open, offset + group.End));
            if (open == 0 && group.End == line.Length && parts.Count(p => p.Slot) == 1)
                read.Traits.Add((string.Join(' ', parts.Select(p => p.Slot ? "$" : p.Text)), parts.Find(IsObject).Text));
        }
    }

    private static bool IsObject(Part part) => part is { Slot: true, Text: ['#', _, ..] };

    private static void Define(Read read, string line, string? about, string? topic)
    {
        var at = 0;
        while (at < line.Length && line[at] is '~' or '@') at++;
        if (Group(line, at) is not { } head) return;
        var inside = head.Inside;
        if (inside.StartsWith("style class ", StringComparison.Ordinal)) return;
        foreach (var (declaring, named) in new[] { ("interface", true), ("global variable", false), ("generate", false) })
        {
            if (!inside.StartsWith(declaring + " ", StringComparison.Ordinal)) continue;
            var open = inside.IndexOf('(');
            if (declaring != "generate" && open >= 0 && Group(inside, open) is { } declared)
                Add(read, declared.Inside, about, named);
            return;
        }
        Add(read, inside, about, named: false);

        // "(name *) gala apple" says what the topic is called.
        if (topic is not null && inside == "name *") read.Printed.TryAdd(topic, line[head.End..].Trim());

        // The second of a pair of access predicates.
        if (line[0] == '@')
        {
            var other = line.IndexOf("~(", head.End, StringComparison.Ordinal);
            if (other >= 0 && Group(line, other + 1) is { } second) Add(read, second.Inside, about, named: false);
        }
    }

    private static void Add(Read read, string inside, string? about, bool named)
    {
        var parts = Plain(Parts(inside));
        if (!parts.Any(p => !p.Slot)) return;
        for (var i = 0; i < parts.Count; i++)
        {
            if (!parts[i].Slot) continue;
            // "$<Obj" and "$>Obj" are written "$Obj"; anything that is not
            // a variable is a place with no name.
            var text = parts[i].Text;
            var name = text.StartsWith('$') ? "$" + text.TrimStart('$', '<', '>') : "$";
            parts[i] = new(true, name);
        }
        read.Heads.Add(new(parts, about, named));
    }

    /// <summary>Said by the language itself, or by the compiler for any
    /// program.</summary>
    private readonly Read _intrinsics = Parse(string.Join('\n', [.. calm ? ["($A <= $B)", "($A >= $B)"] : Array.Empty<string>(),
        "(if)", "(then)", "(else)", "(elseif)", "(endif)", "(select)", "(or)", "(stopping)", "(cycling)",
        "(at random)", "(purely at random)", "(then at random)", "(then purely at random)",
        "(now)", "(just)", "(fail)", "(stop)", "(stoppable)", "(exhaust)", "(repeat forever)",
        "(collect $)", "(collect words)", "(into $List)", "(accumulate $)", "(determine object $Obj)",
        "(from words)", "(matching all of $Words)",
        "(line)", "(par)", "(par $Number)", "(space)", "(space $Number)", "(no space)", "(uppercase)",
        "(bold)", "(italic)", "(reverse)", "(fixed pitch)", "(unstyle)", "(roman)",
        "(div $Class)", "(span $Class)", "(status bar $Class)", "(inline status bar $Class)",
        "(link)", "(link $Words)", "(link resource $Resource)", "(embed resource $Resource)",
        "(clear)", "(clear all)", "(progress bar $Value of $Total)",
        "(get input $Words)", "(get key $Key)", "(quit)", "(restart)", "(save $Flag)", "(restore)", "(save undo $Flag)", "(undo)",
        "(transcript on)", "(transcript off)",
        "($A = $B)", "($A < $B)", "($A > $B)", "($A plus $B into $Sum)", "($A minus $B into $Difference)",
        "($A times $B into $Product)", "($A divided by $B into $Quotient)", "($A modulo $B into $Remainder)",
        "(random from $Low to $High into $Number)", "(number $X)", "(word $X)", "(list $X)", "(empty $X)",
        "(object $X)", "(bound $X)", "(fully bound $X)", "($Element is one of $List)", "($List contains sublist $Sublist)",
        "(append $A $B $Result)", "(length of $List into $Number)", "(split $Input by $Words into $Left and $Right)",
        "(program entry point)", "(error $Number entry point)", "(story title)", "(story author)", "(story noun)",
        "(story blurb)", "(story release $Number)", "(story ifid)"]));

    /// <summary>The compiler's declarations, which are only for the margin.
    /// Not parsed as a source is, where they stand for what they
    /// declare.</summary>
    private static readonly List<Head> Declarations =
        [.. new[] { "global variable ($)", "interface ($)", "generate $Count ($)", "style class @name", "removable word endings" }
            .Select(inside => new Head(Parts(inside), null, Named: true))];

    // ── Names ──

    public override void Warm(CompletionRequest request)
    {
        foreach (var file in request.Files) ReadOf(file);
    }

    public override List<CompletionItem> Complete(CompletionRequest request)
    {
        var text = request.Files[request.Current].Text;
        var cursor = request.Cursor;
        var (start, end) = Target(text, cursor);
        var sigil = SigilAt(text, cursor) is not null ? text[start] : '\0';
        var bare = sigil == '\0' && start == end;

        var files = request.Files.Select((f, i) => (Read: i == request.Current && sigil == '\0' ? Parse(Without(f.Text, cursor)) : ReadOf(f),
            Name: i == request.Current ? null : f.Name,
            Library: DialogProject.IsLibrary(f.Name))).ToList();
        var items = new List<CompletionItem>();
        if (sigil == '$' || bare) items.AddRange(Variables(text, start, end));
        if (sigil == '#' || bare) items.AddRange(Objects(files.Select(f => (f.Read, f.Name)), request.Current, start, Likely([.. files.Select(f => f.Read)], request.Current, text, start, end)));
        if (sigil == '\0') items.AddRange(Predicates(files, margin: !bare && (start == 0 || text[start - 1] == '\n')));
        items.Sort((a, b) => a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return items;
    }

    /// <summary>A text with the parentheses around a place blanked, since
    /// what is being written there is not yet a name.</summary>
    private static string Without(string text, int at)
    {
        var open = OpenAt(text, at);
        if (open < 0) return text;
        var end = text.IndexOf('\n', open);
        if (end < 0) end = text.Length;
        if (Group(text[open..end], 0) is { } group) end = open + group.End;
        else end = at;
        return string.Concat(text.AsSpan(0, open), new string(' ', end - open), text.AsSpan(end));
    }

    /// <summary>The variables of the rule around a place, which is from the
    /// last line at the margin to the next.</summary>
    private static IEnumerable<CompletionItem> Variables(string text, int start, int end)
    {
        var lines = text.Split('\n');
        var here = text.AsSpan(0, start).Count('\n');
        bool Starts(int i) => lines[i].Length > 0 && !char.IsWhiteSpace(lines[i][0]) && !lines[i].StartsWith("%%", StringComparison.Ordinal);
        var first = here;
        while (first > 0 && !Starts(first)) first--;
        var next = here + 1;
        while (next < lines.Length && !Starts(next)) next++;

        var found = new SortedSet<string>(StringComparer.Ordinal);
        var offset = lines.Take(first).Sum(l => l.Length + 1);
        for (var i = first; i < next; i++)
        {
            foreach (Match match in VariableName().Matches(lines[i][..CommentAt(lines[i])]))
                // Not the one being written.
                if (offset + match.Index != start) found.Add(match.Value);
            offset += lines[i].Length + 1;
        }
        return found.Select(name => new CompletionItem(name, "variable", 0) { Kind = SymbolKind.Local });
    }

    /// <summary>The objects that would make sense at a place: what the
    /// sources have there in the same predicate, and whatever shares a trait
    /// with one of those, so that a new room is somewhere to be. With the
    /// other objects there the same, if that is ever so: what things are #on
    /// is not what they are #in. Null if nothing is known of it.</summary>
    private HashSet<string>? Likely(List<Read> files, int current, string text, int start, int end)
    {
        var open = OpenAt(text, start);
        if (open < 0) return null;
        var before = Parts(text[(open + 1)..start]);
        var stop = text.IndexOf('\n', open);
        // What follows counts only once the parenthesis is closed.
        var after = Group(text[open..(stop < 0 ? text.Length : stop)], 0) is { } whole && open + whole.End > end
            ? Parts(text[end..(open + whole.End - 1)]) : null;
        List<(Part Part, int At)> around = [.. before.Select((p, i) => (p, i)), .. (after ?? []).Select((p, i) => (p, before.Count + 1 + i))];
        if (!around.Exists(p => !p.Part.Slot)) return null;

        var uses = files.SelectMany((f, i) => f.Uses.Where(u => i != current || start < u.From || start >= u.To)).Where(u =>
            (after is null ? u.Parts.Count > before.Count : u.Parts.Count == before.Count + 1 + after.Count) && IsObject(u.Parts[before.Count])
            && around.TrueForAll(p => u.Parts[p.At].Slot == p.Part.Slot && (p.Part.Slot || Same(u.Parts[p.At].Text, p.Part.Text)))).ToList();
        var others = around.FindAll(p => IsObject(p.Part));
        var exact = uses.FindAll(u => others.TrueForAll(p => Same(u.Parts[p.At].Text, p.Part.Text)));
        var found = (exact.Count > 0 ? exact : uses).Select(u => u.Parts[before.Count].Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (found.Count == 0) return null;
        var traits = files.SelectMany(f => f.Traits).ToList();
        var shared = traits.Where(t => found.Contains(t.Name)).Select(t => t.Trait).ToHashSet(StringComparer.OrdinalIgnoreCase);
        found.UnionWith(traits.Where(t => shared.Contains(t.Trait)).Select(t => t.Name));
        return found;
    }

    private static IEnumerable<CompletionItem> Objects(IEnumerable<(Read Read, string? Where)> files, int current, int start, HashSet<string>? likely = null)
    {
        var all = files.ToList();
        var printed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, words) in all.SelectMany(f => f.Read.Printed)) printed.TryAdd(name, words);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The current file first, so that nowhere is said of what is here.
        foreach (var i in Enumerable.Range(0, all.Count).OrderBy(i => i == current ? 0 : 1))
        {
            var (read, where) = all[i];
            foreach (var (name, at) in read.Objects)
            {
                if ((i == current && at == start) || !seen.Add(name)) continue;
                var said = "object" + (where is null ? "" : $" in {where}")
                    + (printed.TryGetValue(name, out var words) && words.Length > 0 ? $", {words}" : "");
                yield return new CompletionItem(name, said, likely is null || likely.Contains(name) ? 0 : 1) { Kind = SymbolKind.Object };
            }
        }
    }

    /// <summary>Each name once, as declared if it is, with the game's own
    /// ahead of the library's and the language's.</summary>
    private IEnumerable<CompletionItem> Predicates(IEnumerable<(Read Read, string? Where, bool Library)> files, bool margin)
    {
        var all = files.SelectMany(f => f.Read.Heads.Select(h => (Head: h, f.Where, f.Library, Intrinsic: false)))
            .Concat(_intrinsics.Heads.Concat(margin ? Declarations : [])
                .Select(h => (Head: h, Where: (string?)null, Library: true, Intrinsic: true)));
        foreach (var same in all.GroupBy(h => string.Join(' ', h.Head.Parts.Select(p => p.Slot ? "$" : p.Text)), StringComparer.OrdinalIgnoreCase))
        {
            var rules = same.ToList();
            var best = rules.FirstOrDefault(r => r.Head.Named).Head ?? rules[0].Head;
            // A place takes its name from the first rule that gives one.
            var parts = best.Parts.Select((p, i) => p is { Slot: true, Text: "$" }
                ? rules.Select(r => r.Head.Parts[i]).FirstOrDefault(o => o.Text.Length > 1, p) : p).ToList();
            var own = rules.FindIndex(r => !r.Library);
            var from = own >= 0 ? rules[own] : rules[0];
            var name = "(" + string.Join(' ', parts.Select(p => p.Text)) + ")";
            var said = from.Intrinsic ? "intrinsic" : "predicate" + (from.Where is null ? "" : $" in {from.Where}");
            yield return new CompletionItem(name, said, own >= 0 ? 0 : 1)
                { Kind = SymbolKind.Function, Head = parts, Comment = best.About ?? rules.Select(r => r.Head.About).FirstOrDefault(a => a is not null) };
        }
    }

    protected override bool Begins(string text, int at) => text[at] is '#' or '(';

    /// <summary>The object at a place, or the innermost predicate around it
    /// that is a known one, and which of its places the cursor is in. One
    /// still being written is known once all its words are there.</summary>
    public override string? Explain(CompletionRequest request)
    {
        var text = request.Files[request.Current].Text;
        var at = request.Cursor;
        var from = at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;
        if (CommentAt(text[from..at]) < at - from) return null;
        var files = request.Files.Select((f, i) => (Read: ReadOf(f), Name: i == request.Current ? null : f.Name,
            Library: DialogProject.IsLibrary(f.Name))).ToList();
        // On the sigil is on the name.
        if (SigilAt(text, at < text.Length && text[at] is '#' ? at + 1 : at) is var (start, end) && text[start] == '#'
            && Objects(files.Select(f => (f.Read, f.Name)), request.Current, -1).FirstOrDefault(o => Same(o.Name, text[start..end])) is { } thing)
            return thing.Explained();

        var stop = text.IndexOf('\n', at);
        var line = text[from..(stop < 0 ? text.Length : stop)];
        List<CompletionItem>? known = null;
        for (var open = at < text.Length && text[at] == '(' ? at : OpenAt(text, at); open >= 0; open = OpenAt(text, open))
        {
            var typed = Plain(Parts(Group(line, open - from)?.Inside ?? text[(open + 1)..Math.Max(at, open + 1)]));
            known ??= Predicates(files, margin: true).ToList();
            var found = known.Find(p => p.Head!.Count == typed.Count && Fit(p.Head, typed, open: false) == 0);
            if (found is null) continue;
            var before = at <= open ? [] : Parts(text[(open + 1)..at]);
            // On either side of a comparison is all one place.
            var place = found.Head is [_, { Slot: false, Text: "=" or "<" or ">" or "<=" or ">=" }, _] && before.Count > 0
                ? before.FindIndex(p => !p.Slot && p.Text == found.Head[1].Text) switch { -1 => 0, var middle when middle == before.Count - 1 => 1, _ => 2 }
                : before.Exists(Assigns) ? -1 : before.Count - 1;
            var here = place >= 0 && place < found.Head!.Count && found.Head[place] is { Slot: true, Text.Length: > 1 } slot ? slot.Text : null;
            return found.Explained(here);
        }
        return null;
    }

    [GeneratedRegex(@"(?<![\\\w])#[\w-]+")]
    private static partial Regex ObjectName();

    [GeneratedRegex(@"(?<!\\)\$[\w-]+")]
    private static partial Regex VariableName();
}
