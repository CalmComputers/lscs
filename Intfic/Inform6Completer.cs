using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>What can be written at a place in an Inform 6 source: the
/// game's own names, and those of the library it includes.</summary>
internal sealed partial class Inform6Completer : Completer
{
    protected override StringComparer Names => StringComparer.OrdinalIgnoreCase;
    protected override FileSymbols Scan(string text) => new Parser(text).Parse();
    protected override string ReadFile(string path) => Inform6Language.Text(File.ReadAllBytes(path));

    private static IEnumerable<Symbol> Words(SymbolKind kind, string what, string words) => words.Split(' ').Select(w => new Symbol(w, kind, what));

    private static Symbol Intrinsic(string name, string takes, string about) =>
        new(name, SymbolKind.Function, "intrinsic function", Takes: takes, Comment: about);

    protected override IReadOnlyList<Symbol> BuiltIn { get; } =
    [
        Intrinsic("parent", "object", "What an object is in, or nothing."),
        Intrinsic("child", "object", "The first object in an object, or nothing."),
        Intrinsic("children", "object", "How many objects are directly in an object."),
        Intrinsic("sibling", "object", "The next object in the same place as an object, or nothing."),
        Intrinsic("elder", "object", "The object before this one in the same place, or nothing."),
        Intrinsic("eldest", "object", "The first object in an object, or nothing."),
        Intrinsic("younger", "object", "The next object in the same place as an object, or nothing."),
        Intrinsic("youngest", "object", "The last object in an object, or nothing."),
        Intrinsic("random", "range ...", "A random number from 1 to the range. Given several constants, one of them; given an array that is a table or a string, one of its entries."),
        Intrinsic("metaclass", "value", "What kind of thing a value is: Object, Class, Routine, String, or nothing."),
        Intrinsic("indirect", "routine ...", "Call a routine by its address, with the arguments after it."),
        Intrinsic("glk", "selector ...", "Call a Glk function by its number, with the arguments after it. Glulx only."),
        .. Words(SymbolKind.Member, "intrinsic property", "name create recreate destroy remaining copy call print print_to_array"),
        .. Words(SymbolKind.Variable, "intrinsic variable", "self sender"),
        .. Words(SymbolKind.Constant, "intrinsic constant", "true false nothing"),
        .. Words(SymbolKind.Keyword, "statement", "print print_ret if else for while do until switch default return rtrue rfalse give move remove objectloop style new_line spaces string font inversion jump break continue quit save restore read box"),
        .. Words(SymbolKind.Keyword, "condition", "has hasnt in notin ofclass provides or"),
        .. Words(SymbolKind.Keyword, "print rule", "the a an address char number object property"),
        .. Words(SymbolKind.Directive, "directive", "Object Class Constant Global Array Attribute Property Verb Extend Include Ifdef Ifndef Iftrue Iffalse Ifnot Endif Default Replace Stub Fake_action Release Serial Statusline Message Lowstring Zcharacter Undef Switches"),
        .. Words(SymbolKind.Directive, "part of an object", "with has class private"),
    ];

    // ── Libraries ──

    protected override (List<string> Files, List<string> Folders) Libraries(CompletionRequest request) =>
        ([], Inform6Language.IncludePath(request.Files[0].Text, request.Folder));

    /// <summary>With ".h" when it names no extension, and without the
    /// "&gt;" that means beside the file including it. The library's word
    /// for its language is English, as the compiler has it.</summary>
    protected override string Included(string name)
    {
        name = name.TrimStart('>');
        if (name.Equals("language__", StringComparison.OrdinalIgnoreCase)) name = "english";
        return Path.HasExtension(name) ? name : name + ".h";
    }

    // ── The place ──

    protected override CompletionContext Context(CompletionRequest request, FileSymbols file, string text, int start, IReadOnlyDictionary<string, List<string>> supers)
    {
        var inner = file.Innermost(start);
        var within = file.Innermost(start, ScopeKind.Object);
        var before = text[..start].TrimEnd();
        (string?, List<string>, Scope?) Of(string receiver) => receiver.Equals("self", StringComparison.OrdinalIgnoreCase) ? (within?.Name, within?.Supers ?? [], within)
            : supers.TryGetValue(receiver, out var known) ? (receiver, known, null) : (null, [], null);
        // A label's own name is new.
        if (before.EndsWith('.') && inner?.Kind == ScopeKind.Code && before[..^1].TrimEnd() is [.., ';' or '{' or '}' or ':'])
            return new(_ => null, null, [], []);
        if (MemberPlace().Match(before[Math.Max(0, before.Length - 200)..]) is { Success: true } member)
        {
            var (self, from, here) = Of(member.Groups["name"].Value);
            return new(s => s.Kind == SymbolKind.Member ? 0 : null, self, from, []) { Here = here };
        }

        var last = before.Length == 0 ? '\0' : before[^1];
        var word = before[WordAt(before, before.Length).Start..].ToLowerInvariant();
        var locals = inner?.Kind == ScopeKind.Code ? inner.Locals : [];
        if (ProvidesPlace().Match(before[Math.Max(0, before.Length - 200)..]) is { Success: true } provides)
        {
            var (self, from, here) = Of(provides.Groups["name"].Value);
            return new(s => s.Kind == SymbolKind.Member ? 0 : s.Kind == SymbolKind.Local ? 1 : 2, self, from, locals) { Here = here };
        }
        var labels = (inner?.Labels ?? []).Select(l => new Symbol(l, SymbolKind.Label, "label")).ToList();
        if (!before.EndsWith("##", StringComparison.Ordinal) && AssemblyAt(text, start, request.Files[0].Text) is { } assembly)
            return Assembling(assembly, labels, locals) with { Here = within };
        if (word == "jump" && inner?.Kind == ScopeKind.Code)
            return new(s => s.Kind == SymbolKind.Label ? 0 : null, null, [], []) { Only = labels };
        var naming = false;
        Func<Symbol, int?> rank;
        if (before.EndsWith("##", StringComparison.Ordinal))
            rank = s => s.Kind == SymbolKind.Action ? 0 : null;
        else if (inner?.Kind == ScopeKind.Attributes || word is "has" or "hasnt" || last == '~' || GivePlace().IsMatch(before[Math.Max(0, before.Length - 200)..]))
            rank = s => s.Kind == SymbolKind.Attribute ? 0 : s.Kind == SymbolKind.Local ? 1 : 2;
        else if (word == "ofclass" || (word == "class" && within is not null))
            rank = s => s.Kind == SymbolKind.Class ? 0 : 2;
        else if (inner is null)
            rank = s => s.Kind is SymbolKind.Directive or SymbolKind.Class ? 0 : 1;
        else if (inner.Kind == ScopeKind.Object)
        {
            // A property's name comes after a comma, and its value after that.
            naming = last == ',' || word is "with" or "private";
            if (naming)
                rank = s => s.Kind == SymbolKind.Member ? 0 : 2;
            else
                rank = s => s.Kind is SymbolKind.Object or SymbolKind.Function or SymbolKind.Constant or SymbolKind.Directive ? 0 : 2;
        }
        else
        {
            // Where a rule for an action may begin.
            var acting = last is ';' or ',' or '[' or ']' or '}'
                && inner.Name?.ToLowerInvariant() is "before" or "after" or "react_before" or "react_after" or "orders" or "life";
            rank = s => s.Kind switch
            {
                SymbolKind.Local => 0,
                SymbolKind.Action => acting ? 0 : 2,
                SymbolKind.Directive or SymbolKind.Attribute or SymbolKind.Member => 2,
                _ => 1,
            };
        }
        return new(rank, within?.Name, within?.Supers ?? [], locals) { Here = within, Naming = naming };
    }

    protected override Func<int, string?> Telling(CompletionRequest request)
    {
        var text = request.Files[request.Current].Text;
        var names = TellingNames(request);
        return at => at > 0 && text[at - 1] == '@' ? Explain(request with { Cursor = at }) : names(at);
    }

    // ── Assembly language ──

    /// <summary>A place in a statement that starts with "@".</summary>
    /// <param name="Name">Where its opcode's name starts.</param>
    /// <param name="Opcode">Null for one we don't know, and for a custom
    /// one or bytes.</param>
    /// <param name="Wanted">What goes at the place, as the opcode has it, or
    /// null when it has all it takes.</param>
    /// <param name="After">What is right before the place: '@', '>' for an
    /// arrow, '?' for a branch, or otherwise a space.</param>
    private sealed record Assembly(int Name, bool Glulx, int Version, Opcode? Opcode, string? Wanted, char After);

    /// <summary>The assembly language a place is in, if it is in any. The
    /// place is the start of a word.</summary>
    /// <param name="main">The source that says what the game is compiled
    /// for, unless the place is in what is only compiled for one.</param>
    private static Assembly? AssemblyAt(string text, int at, string main)
    {
        // Nearly every place has none near it.
        if (text.LastIndexOf('@', Math.Max(0, at - 1)) < 0) return null;
        var tokens = Parser.Tokens(text[..at]);
        char Type(int i) => i >= 0 && i < tokens.Count ? tokens[i].Type : '\0';
        string Word(int i) => Type(i) == 'i' ? text[tokens[i].Start..tokens[i].End] : "";
        var first = tokens.Count - 1;
        while (first >= 0 && Type(first) is not ('@' or ';')) first--;
        if (Type(first) != '@') return null;

        var (glulx, version) = Inform6Language.Target(main);
        var conditions = new List<bool?>();
        for (var i = 0; i < first; i++)
        {
            switch (Word(i).ToLowerInvariant())
            {
                case "ifdef" or "ifndef":
                    bool? only = Word(i + 1).ToUpperInvariant() switch { "TARGET_GLULX" => true, "TARGET_ZCODE" => false, _ => null };
                    conditions.Add(Word(i).Equals("ifndef", StringComparison.OrdinalIgnoreCase) ? !only : only);
                    break;
                case "iftrue" or "iffalse" or "ifv3" or "ifv5": conditions.Add(null); break;
                case "ifnot" when conditions.Count > 0: conditions[^1] = !conditions[^1]; break;
                case "endif" when conditions.Count > 0: conditions.RemoveAt(conditions.Count - 1); break;
            }
        }
        glulx = conditions.FindLast(c => c is not null) ?? glulx;

        if (first == tokens.Count - 1) return new(at, glulx, version, null, null, '@');
        var opcode = Opcode.Find(Word(first + 1), glulx, version);
        var (operands, depth, stored, branched) = (0, 0, false, false);
        var after = ' ';
        for (var i = first + 2; i < tokens.Count; i++)
        {
            var was = after;
            after = ' ';
            var type = Type(i);
            if (type == '(') depth++;
            else if (type == ')') { if (depth > 0 && --depth == 0) operands++; }
            else if (depth > 0) continue;
            else if (type == '-' && Type(i + 1) == '>') { i++; stored = true; after = '>'; }
            else if (type == '?') { branched = true; after = '?'; }
            else if (type == '~' && was == '?') after = '?';
            // A number with a point in it, and the "g" of "#g$name".
            else if (type == '.') i++;
            else if (type == 'i' && Type(i + 1) == '$' && tokens[i + 1].Start == tokens[i].End) continue;
            else if (type is 'i' or 'n' or '"' && (glulx || was == ' ')) operands++;
        }
        string? wanted = null;
        if (opcode is not null)
        {
            string? Of(char mark) => opcode.Takes.FirstOrDefault(t => t[0] == mark);
            if (after != ' ') wanted = Of(after);
            else if (glulx) wanted = opcode.Takes.ElementAtOrDefault(operands);
            else wanted = opcode.Takes.Where(t => t[0] is not ('>' or '?')).ElementAtOrDefault(operands)
                ?? (stored ? null : Of('>')) ?? (branched ? null : Of('?'));
        }
        return new(tokens[first + 1].Start, glulx, version, opcode, wanted, after);
    }

    private static readonly Symbol Stack = new("sp", SymbolKind.Local, "top of the stack");

    private static CompletionContext Assembling(Assembly at, List<Symbol> labels, IReadOnlyList<string> locals)
    {
        if (at.After == '@')
            return new(s => s.Kind == SymbolKind.Opcode ? 0 : null, null, [], [])
            {
                Only = [.. Opcode.Of(at.Glulx, at.Version).Select(o => new Symbol(o.Name, SymbolKind.Opcode, "opcode",
                    Takes: o.Takes.Length == 0 ? null : string.Join(' ', at.Glulx ? o.Takes.Select(t => t.TrimStart('>')) : o.Takes), Comment: o.About))],
            };
        if (at.After == '?' || at.Wanted == "label")
        {
            // In the Z-machine a branch can be to one of these.
            if (at.After == '?' && !at.Glulx) labels = [.. labels, new("rtrue", SymbolKind.Label, "return true"), new("rfalse", SymbolKind.Label, "return false")];
            return new(s => s.Kind == SymbolKind.Label ? 0 : null, null, [], []) { Only = labels };
        }
        static bool IsVariable(Symbol s) => s.Kind == SymbolKind.Local || (s.Kind == SymbolKind.Variable && s.What != "array");
        var wanted = at.Wanted?.TrimEnd('?');
        if (at.After == '>' || wanted is "variable" || wanted?[0] == '>')
            return new(s => !IsVariable(s) ? null : s.Kind == SymbolKind.Local ? 0 : 1, null, [], locals) { Only = [Stack] };
        SymbolKind? first = wanted switch
        {
            "attribute" => SymbolKind.Attribute, "property" => SymbolKind.Member, "routine" => SymbolKind.Function,
            "object" or "parent" or "destination" => SymbolKind.Object, _ => null,
        };
        return new(s => s.Kind == first ? 0 : s.Kind switch
        {
            SymbolKind.Local => first is null or SymbolKind.Object ? 0 : 1,
            SymbolKind.Keyword or SymbolKind.Directive => null,
            SymbolKind.Attribute or SymbolKind.Member or SymbolKind.Action or SymbolKind.Class => 2,
            _ => 1,
        }, null, [], locals) { Only = [Stack] };
    }

    /// <summary>An operand as it is said, with the signs it is written
    /// after.</summary>
    private static string Said(string operand) => operand[0] switch
    {
        '>' => $"arrow {operand[1..]}",
        '?' => $"question mark {operand[1..]}",
        _ => operand.EndsWith('?') ? $"optional {operand[..^1]}" : operand,
    };

    private Assembly? AssemblyAt(CompletionRequest request)
    {
        var text = request.Files[request.Current].Text;
        var at = request.Cursor;
        return AssemblyAt(text, WordAt(text, at < text.Length && IsName(text[at]) ? at + 1 : at).Start, request.Files[0].Text);
    }

    public override bool Separates(string before) => AfterOperand().IsMatch(before);

    /// <summary>In assembly language, what the next operand is, once there
    /// is a space for it.</summary>
    public override string? Wanted(CompletionRequest request)
    {
        var text = request.Files[request.Current].Text;
        if (InText(text, request.Cursor)) return null;
        if (AssemblyAt(text, request.Cursor, request.Files[0].Text) is not { } at) return base.Wanted(request);
        return at is { After: ' ', Wanted: { } wanted } && char.IsWhiteSpace(text[request.Cursor - 1]) ? Said(at.Glulx ? wanted.TrimStart('>') : wanted) : null;
    }

    /// <summary>In assembly language, of the name and the opcode.</summary>
    public override string? Explain(CompletionRequest request)
    {
        if (InText(request.Files[request.Current].Text, request.Cursor) || AssemblyAt(request) is not { } at) return base.Explain(request);
        var named = NamedAt(request);
        if (at.After == '@') return named?.Explained();
        var opcode = at.Opcode is null ? null : NamedAt(request with { Cursor = at.Name });
        var parts = new[]
        {
            named is { Kind: not SymbolKind.Local } || opcode is null ? named?.Explained() : null,
            opcode?.Explained(at.Wanted is { } wanted ? Said(at.Glulx ? wanted.TrimStart('>') : wanted) : null),
        }.OfType<string>().ToList();
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>An opcode has a space after it, if it takes anything.</summary>
    public override Insertion Insert(CompletionItem item, string line, int start, int cursor)
    {
        if (item.Kind != SymbolKind.Opcode) return base.Insert(item, line, start, cursor);
        var takes = item.Call is not null;
        var spaced = cursor < line.Length && line[cursor] == ' ';
        var at = start + item.Name.Length + (takes ? 1 : 0);
        return new(start, cursor, item.Name + (takes && !spaced ? " " : ""), at, at);
    }

    // ── What an object is likely to have ──

    /// <summary>The libraries' properties that go with an attribute. An
    /// object made by "Object" has no class to tell us.</summary>
    private static readonly Dictionary<string, string> Fitting = new(StringComparer.OrdinalIgnoreCase)
    {
        ["animate"] = "life orders grammar",
        ["talkable"] = "life orders grammar",
        ["container"] = "capacity when_open when_closed",
        ["supporter"] = "capacity",
        ["enterable"] = "inside_description",
        ["openable"] = "when_open when_closed",
        ["lockable"] = "with_key",
        ["door"] = "door_to door_dir when_open when_closed found_in",
        ["switchable"] = "when_on when_off",
        ["scenery"] = "found_in",
        ["static"] = "found_in",
        ["pluralname"] = "articles",
    };

    private const string Ways = "n_to s_to e_to w_to ne_to nw_to se_to sw_to u_to d_to in_to out_to cant_go";

    /// <summary>By the attributes that the object and its classes have. One
    /// with a way out of it is a room.</summary>
    protected override IEnumerable<string> Suited(CompletionContext context, IReadOnlyList<string> chain, IEnumerable<FileSymbols> files)
    {
        if (context.Here is null && chain.Count == 0) return [];
        var all = files.ToList();
        var scopes = all.SelectMany(f => f.Scopes).Where(s => s.Kind == ScopeKind.Object && s.Name is { } name && chain.Contains(name, Names)).ToList();
        if (context.Here is { } here) scopes.Add(here);
        var suited = scopes.SelectMany(s => s.Attributes).SelectMany(a => Fitting.TryGetValue(a, out var with) ? with.Split(' ') : []).ToHashSet(Names);
        var ways = Ways.Split(' ');
        if (all.SelectMany(f => f.Symbols).Any(s => s is { Kind: SymbolKind.Member, Body: { } body } && scopes.Contains(body) && ways.Contains(s.Name, Names))) suited.UnionWith(ways);
        return suited;
    }

    /// <summary>In a routine's code, by parentheses. Elsewhere a routine's
    /// name is a value, as it is in "print (name) x". A property is called
    /// after a full stop, if it is a routine that takes something.</summary>
    protected override Func<Symbol, Call?> Calling(FileSymbols file, string text, int start)
    {
        var before = text[Math.Max(0, start - 200)..start].TrimEnd();
        if (AssemblyAt(text, start, "") is not null) return s => s is { Kind: SymbolKind.Opcode, Takes: not null } ? CallOf(s) : null;
        if (file.Innermost(start)?.Kind != ScopeKind.Code || before.EndsWith('#') || PrintRulePlace().IsMatch(before)) return _ => null;
        return s => s.Kind == SymbolKind.Function || (s is { Kind: SymbolKind.Member, Takes: not null } && before.EndsWith('.')) ? CallOf(s) : null;
    }

    protected override IReadOnlyList<string> Parameters(string takes) =>
        [.. takes.Split(' ').Select((name, i) => name == "..." ? Rest(i == 0) : Said(name))];

    [GeneratedRegex("""@[^;!"]*[^\s;!"] $""")]
    private static partial Regex AfterOperand();

    [GeneratedRegex(@"\bprint(?:_ret)?\b(?:[^;]*,)?\s*\($", RegexOptions.IgnoreCase)]
    private static partial Regex PrintRulePlace();

    [GeneratedRegex(@"(?<name>\w*)\s*\.\s*[&#]?$")]
    private static partial Regex MemberPlace();

    [GeneratedRegex(@"(?<name>\w*)\s+provides$", RegexOptions.IgnoreCase)]
    private static partial Regex ProvidesPlace();

    [GeneratedRegex(@"\bgive\s+[\w.]+(?:\s+~?\w+)*$", RegexOptions.IgnoreCase)]
    private static partial Regex GivePlace();

    // ── Reading a source ──

    private sealed class Parser(string text)
    {
        private readonly FileSymbols _out = new();
        private readonly List<Token> _tokens = [];

        public FileSymbols Parse()
        {
            Tokenize();
            for (var i = 0; i < _tokens.Count;) i = Math.Max(i + 1, Statement(i));
            return _out;
        }

        public static List<Token> Tokens(string text)
        {
            var parser = new Parser(text);
            parser.Tokenize();
            return parser._tokens;
        }

        private void Tokenize()
        {
            var first = true;
            for (var i = 0; i < text.Length;)
            {
                var c = text[i];
                var from = i;
                if (c == '\n') { first = true; i++; continue; }
                if (char.IsWhiteSpace(c)) { i++; continue; }
                var margin = i == 0 || text[i - 1] == '\n';
                if (c == '!')
                {
                    i = text.IndexOf('\n', i) is >= 0 and var end ? end : text.Length;
                    _out.Texts.Add((from, i + 1, true));
                    continue;
                }
                if (c is '"' or '\'')
                {
                    // One in single quotes is on one line, and may be a quote.
                    var end = i + 2 > text.Length ? -1 : text.IndexOf(c, c == '\'' ? Math.Min(i + 2, text.Length) : i + 1);
                    if (c == '\'' && end >= 0 && text.IndexOf('\n', i, end - i) >= 0) { i++; continue; }
                    _out.Texts.Add((from, end < 0 ? text.Length + 1 : end + 1, false));
                    i = end < 0 ? text.Length : end + 1;
                    _tokens.Add(new('"', from, i, first, margin));
                }
                else if (IsName(c))
                {
                    while (i < text.Length && IsName(text[i])) i++;
                    _tokens.Add(new(char.IsAsciiDigit(c) ? 'n' : 'i', from, i, first, margin));
                }
                else _tokens.Add(new(c, from, ++i, first, margin));
                first = false;
            }
        }

        // ── Tokens ──

        private char At(int i) => i >= 0 && i < _tokens.Count ? _tokens[i].Type : '\0';
        private string Written(int i) => At(i) == 'i' ? text[_tokens[i].Start.._tokens[i].End] : "";
        private string Word(int i) => Written(i).ToLowerInvariant();
        private int Place(int i) => i < _tokens.Count ? _tokens[i].Start : text.Length;

        /// <summary>Whether a directive starts at the margin here, whatever
        /// was left open above it.</summary>
        private bool Starts(int i) => i < _tokens.Count && _tokens[i].Margin && (At(i) == '['
            || Word(i) is "object" or "include" or "constant" or "global" or "array" or "verb" or "extend" or "attribute" or "property"
            || (Word(i) == "class" && At(i + 1) == 'i' && Word(i + 2) is "with" or "has" or "class"));

        private int SkipStatement(int i)
        {
            for (i++; i < _tokens.Count && At(i) != ';' && !Starts(i); i++) { }
            return At(i) == ';' ? i + 1 : i;
        }

        /// <summary>The first token of the statement being read, which may
        /// have a comment above it.</summary>
        private int _from;

        /// <param name="at">The token a comment would be above, when it is
        /// not the first of the statement.</param>
        private void Define(string name, SymbolKind kind, string what, string? owner = null, string? takes = null, int? at = null, Scope? body = null)
        {
            if (name.Length > 0) _out.Symbols.Add(new(name, kind, what, owner, takes, _out.Above(text, Place(at ?? _from)), body));
        }

        // ── Directives ──

        private int Statement(int i)
        {
            _from = i;
            if (At(i) == '#') i++;
            if (At(i) == '[') return Routine(i + 1, Written(i + 1), named: true);
            if (At(i) != 'i') return i + 1;
            var name = Written(i + 1);
            switch (Word(i))
            {
                case "include":
                    if (At(i + 1) == '"') _out.Includes.Add(text[_tokens[i + 1].Start.._tokens[i + 1].End].Trim('"'));
                    break;
                case "constant" or "default": Define(name, SymbolKind.Constant, "constant"); break;
                case "global": Define(name, SymbolKind.Variable, "global variable"); break;
                case "array": Define(name, SymbolKind.Variable, "array"); break;
                case "attribute": Define(name, SymbolKind.Attribute, "attribute"); break;
                case "fake_action": Define(name, SymbolKind.Action, "fake action"); break;
                case "stub": Define(name, SymbolKind.Function, "entry point routine"); break;
                case "property":
                    var at = i + 1;
                    while (Word(at) is "additive" or "long" or "individual" && At(at + 1) == 'i') at++;
                    Define(Written(at), SymbolKind.Member, "property");
                    break;
                case "verb" or "extend":
                    for (i++; i < _tokens.Count && At(i) != ';' && !Starts(i); i++)
                        if (At(i) == '-' && At(i + 1) == '>') Define(Written(i + 2), SymbolKind.Action, "action");
                    return i + (At(i) == ';' ? 1 : 0);
                case "class":
                    Define(name, SymbolKind.Class, "class");
                    return Body(i + 2, name, []);
                case "ifdef" or "ifndef" or "ifv3" or "ifv5" or "iftrue" or "iffalse" or "ifnot" or "endif" or "abbreviate" or "import" or "link" or "lowstring"
                    or "message" or "release" or "replace" or "serial" or "statusline" or "switches" or "system_file" or "trace" or "undef" or "version" or "zcharacter" or "dictionary":
                    break;
                default: return Object(i);
            }
            return SkipStatement(i);
        }

        /// <summary>An object, made by Object, Nearby, or a class's name:
        /// arrows, then its name, its short name, and what it is in, any
        /// of which may be left out.</summary>
        private int Object(int i)
        {
            var maker = Written(i++);
            while (At(i) is '-' or '>') i++;
            var plain = maker.ToLowerInvariant() is "object" or "nearby";
            var name = Word(i) is "" or "with" or "has" or "class" or "private" ? null : Written(i++);
            if (name is not null) Define(name, SymbolKind.Object, plain ? "object" : $"{maker} object");
            return Body(i, name, plain ? [] : [maker]);
        }

        private int Body(int i, string? name, List<string> supers)
        {
            var owner = name ?? (supers.Count == 0 ? "an unnamed object" : $"an unnamed {supers[0]}");
            var scope = new Scope(ScopeKind.Object, Place(i - 1), name) { Supers = supers };
            _out.Scopes.Add(scope);
            if (name is not null) _out.Supers.Add((name, supers));
            Scope? attributes = null;
            var part = "";
            var naming = false;
            for (; i < _tokens.Count && At(i) != ';' && !Starts(i); i++)
            {
                // A condition, which has a semicolon of its own.
                if (At(i) == '#')
                {
                    while (i < _tokens.Count && At(i) != ';') i++;
                    continue;
                }
                if (At(i) == ',') { naming = part is "with" or "private"; continue; }
                if (At(i) == '[')
                {
                    // It is the value of the name before it.
                    var property = _out.Symbols.Count - 1;
                    var routine = i + 1;
                    i = Routine(routine, Written(i - 1), named: false) - 1;
                    if (property >= 0 && _out.Symbols[property] is { Kind: SymbolKind.Member } member && member.Name == Written(routine - 2))
                        _out.Symbols[property] = member with { Takes = Takes(routine, i) };
                    continue;
                }
                if (At(i) != 'i') continue;
                if (Word(i) is "with" or "has" or "class" or "private")
                {
                    part = Word(i);
                    naming = part is "with" or "private";
                    if (attributes is not null) attributes.End = Place(i) - 1;
                    attributes = null;
                    if (part == "has") _out.Scopes.Add(attributes = new Scope(ScopeKind.Attributes, Place(i), name));
                }
                else if (naming)
                {
                    Define(Written(i), SymbolKind.Member, "property", owner, at: i, body: scope);
                    naming = false;
                }
                else if (part == "has" && At(i - 1) != '~') scope.Attributes.Add(Written(i));
                else if (part == "class") supers.Add(Written(i));
            }
            scope.End = Place(i);
            if (attributes is not null) attributes.End = scope.End;
            return i + (At(i) == ';' ? 1 : 0);
        }

        /// <summary>A routine from its name, or for one that is a
        /// property's value, from its first local variable.</summary>
        private int Routine(int i, string name, bool named)
        {
            var scope = new Scope(ScopeKind.Code, Place(i - 1), name);
            _out.Scopes.Add(scope);
            if (named) i++;
            var locals = i;
            for (; i < _tokens.Count && At(i) is not (';' or ']'); i++) if (At(i) == 'i') scope.Locals.Add(Written(i));
            for (var assembling = false; i < _tokens.Count && At(i) != ']' && !Starts(i); i++)
            {
                if (At(i) == '@') assembling = true;
                else if (At(i) == ';') assembling = false;
                // "[x]" is a variable whose number is in x.
                else if (At(i) == '[' && assembling && At(i + 2) == ']') i += 2;
                // The statement above may have no semicolon yet.
                else if (At(i) == '.' && (_tokens[i].First || At(i - 1) is ';' or '{' or '}' or ':') && At(i + 1) == 'i' && At(i + 2) == ';') scope.Labels.Add(Written(i + 1));
            }
            scope.End = Place(i);
            if (named) Define(name, SymbolKind.Function, "routine", takes: Takes(locals, i));
            if (At(i) != ']') return i;
            return i + (named && At(i + 1) == ';' ? 2 : 1);
        }

        /// <summary>What a routine takes, from its first local variable to
        /// its end, or null for nothing. Its parameters are the first of
        /// its local variables, and nothing says how many: they stop at one
        /// that the code gives a value before it reads it.</summary>
        private string? Takes(int i, int end)
        {
            var locals = new List<string>();
            for (; i < end && At(i) is not (';' or ']'); i++) if (At(i) == 'i') locals.Add(Written(i));
            // The compiler's name for having them on the stack.
            if (locals is ["_vararg_count", ..]) return "...";
            var unseen = locals.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stores = new HashSet<int>();
            for (; i < end && unseen.Count > 0; i++)
            {
                if (At(i) == '@') { Stores(++i, stores); continue; }
                if (At(i) != 'i' || !unseen.Remove(Written(i))) continue;
                if ((At(i + 1) == '=' && At(i + 2) != '=') || (At(i - 1) == '(' && Word(i - 2) == "objectloop") || stores.Contains(i)) set.Add(Written(i));
            }
            var takes = locals.TakeWhile(l => !set.Contains(l)).ToList();
            return takes.Count == 0 ? null : string.Join(' ', takes);
        }

        /// <summary>Find the operands that assembly language gives a value:
        /// after an arrow, or without one, at the end.</summary>
        /// <param name="i">The opcode's name.</param>
        private void Stores(int i, HashSet<int> stores)
        {
            var end = i;
            while (end < _tokens.Count && At(end) != ';') end++;
            var arrow = false;
            for (var at = i; at < end; at++)
                if (At(at) == '-' && At(at + 1) == '>') { stores.Add(at + 2); arrow = true; }
            if (arrow) return;
            var name = Written(i);
            if (name is "store" or "pull") stores.Add(i + 1);
            var results = Opcode.Glulx.Concat(Opcode.ZMachine).FirstOrDefault(o => o.Name == name && o.Takes is [.., ['>', ..]])?.Takes.Count(t => t[0] == '>') ?? 0;
            for (var at = end - results; at < end; at++) stores.Add(at);
        }
    }
}
