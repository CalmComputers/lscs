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

    protected override CompletionContext Context(FileSymbols file, string text, int start, IReadOnlyDictionary<string, List<string>> supers)
    {
        var inner = file.Innermost(start);
        var within = file.Innermost(start, ScopeKind.Object);
        var before = text[..start].TrimEnd();
        (string?, List<string>, Scope?) Of(string receiver) => receiver.Equals("self", StringComparison.OrdinalIgnoreCase) ? (within?.Name, within?.Supers ?? [], within)
            : supers.TryGetValue(receiver, out var known) ? (receiver, known, null) : (null, [], null);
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

    protected override Func<int, string?> Telling(CompletionRequest request) => TellingNames(request);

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
        if (file.Innermost(start)?.Kind != ScopeKind.Code || before.EndsWith('#') || PrintRulePlace().IsMatch(before)) return _ => null;
        return s => s.Kind == SymbolKind.Function || (s is { Kind: SymbolKind.Member, Takes: not null } && before.EndsWith('.')) ? CallOf(s) : null;
    }

    protected override IReadOnlyList<string> Parameters(string takes) =>
        [.. takes.Split(' ').Select((name, i) => name == "..." ? Rest(i == 0) : name)];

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
            while (i < _tokens.Count && At(i) != ']' && !Starts(i)) i++;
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
            var unseen = locals.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (; i < end && unseen.Count > 0; i++)
            {
                if (At(i) != 'i' || !unseen.Remove(Written(i))) continue;
                if ((At(i + 1) == '=' && At(i + 2) != '=') || (At(i - 1) == '(' && Word(i - 2) == "objectloop")) set.Add(Written(i));
            }
            var takes = locals.TakeWhile(l => !set.Contains(l)).ToList();
            return takes.Count == 0 ? null : string.Join(' ', takes);
        }
    }
}
