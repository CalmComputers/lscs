using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>What can be written at a place in a TADS 3 source: the
/// game's own names, and those of the libraries its project file lists.</summary>
internal sealed partial class TadsCompleter : Completer
{
    protected override StringComparer Names => StringComparer.Ordinal;
    protected override FileSymbols Scan(string text) => new Parser(text).Parse();
    protected override string ReadFile(string path) => TadsProject.ReadFile(path);

    protected override IReadOnlyList<Symbol> BuiltIn { get; } =
    [
        .. "self inherited delegated local nil true return if else for foreach while do switch case default break continue throw try catch finally new static function method argcount definingobj targetobj targetprop invokee"
            .Split(' ').Select(w => new Symbol(w, SymbolKind.Keyword, "keyword")),
        .. "class modify replace transient enum property grammar dictionary export template intrinsic propertyset"
            .Split(' ').Select(w => new Symbol(w, SymbolKind.Directive, "keyword")),
        .. "verify check action preCond remap".Split(' ').Select(w => new Symbol(w, SymbolKind.Handler, "part of an action handler")),
    ];

    /// <summary>In a string, except for the code between "&lt;&lt;" and
    /// "&gt;&gt;".</summary>
    public override bool InText(string text, int at)
    {
        if (TextAt(text, at) is not { } span) return false;
        if (span.Comment) return true;
        var before = text[span.Start..at];
        return before.LastIndexOf("<<", StringComparison.Ordinal) <= before.LastIndexOf(">>", StringComparison.Ordinal);
    }

    // ── Libraries ──

    // One of the game's that is not on disk yet is in the request.
    protected override (List<string> Files, List<string> Folders) Libraries(CompletionRequest request) =>
        TadsProject.Libraries(TadsProject.Read(request.Makefile ?? ""), request.Folder,
            name => request.Files.Any(f => f.Name.Equals(name + ".t", StringComparison.OrdinalIgnoreCase)));

    // ── The place ──

    /// <summary>What the library's usual macros stand for.</summary>
    private static string? ClassOf(string name) => name switch
    {
        "gActor" or "gPlayerChar" => "Actor",
        "gDobj" or "gIobj" => "Thing",
        "gAction" => "Action",
        _ => null,
    };

    protected override CompletionContext Context(CompletionRequest request, FileSymbols file, string text, int start, IReadOnlyDictionary<string, List<string>> supers)
    {
        var inner = file.Innermost(start);
        // The objects around the place, the innermost last. A property set
        // is no object.
        var around = file.Scopes.FindAll(s => s.Kind == ScopeKind.Object && s.Name != "propertyset" && s.Start < start && start <= s.End);
        var within = around.LastOrDefault();
        var before = text[..start].TrimEnd();
        var last = before.Length == 0 ? '\0' : before[^1];
        if (last == '.' || (last == '&' && !before.EndsWith("&&", StringComparison.Ordinal)))
        {
            var receiver = last == '.' ? before[WordAt(before, before.Length - 1).Start..^1] : "self";
            // In what an object does as the one acted on, that is itself.
            var role = receiver switch { "gDobj" => "dobjFor", "gIobj" => "iobjFor", _ => null };
            if (role is not null && within is not null && file.Scopes.Exists(s => s.Kind == ScopeKind.Handler && s.Name == role && s.Start > within.Start && s.Start < start && start <= s.End))
                receiver = "self";
            var here = receiver switch { "self" => within, "lexicalParent" => around.ElementAtOrDefault(around.Count - 2), _ => null };
            var (self, from) = receiver switch
            {
                "self" or "lexicalParent" => (here?.Name, here?.Supers ?? []),
                "inherited" => (null, within?.Supers ?? []),
                _ when supers.TryGetValue(receiver, out var known) => (receiver, known),
                _ => (null, ClassOf(receiver) is { } known ? [known] : []),
            };
            return new(s => s.Kind == SymbolKind.Member ? 0 : null, self, from, []) { Here = here };
        }

        var line = text[(text.LastIndexOf('\n', Math.Max(0, start - 1)) + 1)..start];
        // What is before a brace or a semicolon is another property's.
        var piece = line[(line.LastIndexOfAny(['{', '}', ';']) + 1)..];
        var (naming, beyond) = (false, 1);
        Func<Symbol, int?> rank;
        if (ActionPlace().IsMatch(before))
            rank = s => s.Kind == SymbolKind.Action ? 0 : 2;
        else if (last == '@')
            rank = s => s.Kind == SymbolKind.Object ? 0 : 2;
        else if (inner is null || HeaderPlace().IsMatch(line) || before.EndsWith("ofKind(", StringComparison.Ordinal))
            rank = s => s.Kind is SymbolKind.Class ? 0 : s.Kind is SymbolKind.Directive or SymbolKind.Macro ? 1 : 2;
        else if (inner.Kind == ScopeKind.Handler)
            rank = s => s.Kind == SymbolKind.Handler ? 0 : 2;
        else if (inner.Kind == ScopeKind.Object && !piece.Contains('='))
        {
            naming = true;
            rank = s => s.Kind == SymbolKind.Member ? 0 : s.Kind == SymbolKind.Macro ? 1 : 2;
        }
        else
        {
            // A name by itself is a property only of the object it is in.
            beyond = 3;
            rank = s => s.Kind switch
            {
                SymbolKind.Local or SymbolKind.Keyword => 0,
                SymbolKind.Member => 1,
                SymbolKind.Object or SymbolKind.Function or SymbolKind.Macro => 2,
                _ => 3,
            };
        }
        var handler = inner?.Kind == ScopeKind.Handler;
        return new(s => s.Kind == SymbolKind.Handler && !handler ? null : rank(s), within?.Name, within?.Supers ?? [], Locals(file, text, start))
            { Here = within, Naming = naming, Beyond = beyond };
    }

    protected override Func<int, string?> Telling(CompletionRequest request) => TellingNames(request);

    /// <summary>A function always, and a method or a macro that takes
    /// something, but not after "&amp;", which is a pointer to one.</summary>
    protected override Func<Symbol, Call?> Calling(FileSymbols file, string text, int start)
    {
        var before = text[Math.Max(0, start - 20)..start].TrimEnd();
        if (before.EndsWith('&') && !before.EndsWith("&&", StringComparison.Ordinal)) return _ => null;
        return s => s.Kind == SymbolKind.Function || (s.Takes is not null && s.Kind is SymbolKind.Member or SymbolKind.Macro) ? CallOf(s) : null;
    }

    /// <summary>"x?" and "x = 5" may be left out, and "...", "[x]", and a
    /// macro's "x..." are any number.</summary>
    protected override IReadOnlyList<string> Parameters(string takes)
    {
        var all = new List<string>();
        var (from, depth) = (0, 0);
        for (var i = 0; i <= takes.Length; i++)
        {
            if (i < takes.Length && takes[i] is '(' or '[' or '{') depth++;
            else if (i < takes.Length && takes[i] is ')' or ']' or '}') depth--;
            if (i < takes.Length && (takes[i] != ',' || depth > 0)) continue;
            var one = takes[from..i].Trim();
            from = i + 1;
            all.Add(one == "..." ? Rest(all.Count == 0)
                : one.EndsWith("...", StringComparison.Ordinal) ? $"any number of {one[..^3]}"
                : one.StartsWith('[') ? $"any number of {one.Trim('[', ']', ' ')}"
                : one.EndsWith('?') ? $"optional {one[..^1].TrimEnd()}"
                : one.Contains('=') ? $"optional {one}" : one);
        }
        return all;
    }

    protected override int CodeFrom(string text, int at) =>
        TextAt(text, at) is { } span ? text.LastIndexOf("<<", at - 1, at - span.Start, StringComparison.Ordinal) + 2 : 0;

    /// <summary>What shows that a parenthesis was left open is a semicolon
    /// in it, but for those of a "for", or a brace that closes around it.</summary>
    protected override string Closed(string text, int at)
    {
        // In a string's code, none of them are the file's.
        if (CodeFrom(text, at) > 0) return text;
        bool IsFor(int end) => end >= 3 && string.CompareOrdinal(text, end - 3, "for", 0, 3) == 0 && (end == 3 || !IsName(text[end - 4]));
        var open = new Stack<char>(Open(text, at).AsEnumerable().Reverse().Select(o => IsFor(o.End) ? 'f' : o.Bracket));
        var texts = Scan(text).Texts;
        var next = 0;
        for (var i = at; ; i++)
        {
            while (next < texts.Count && texts[next].End <= i) next++;
            if (next < texts.Count && texts[next].Start <= i && i < text.Length) { i = texts[next].End - 1; continue; }
            var c = i < text.Length ? text[i] : '}';
            if (c is '(' or '[' or '{') open.Push(c == '(' && IsFor(text.AsSpan(0, i).TrimEnd().Length) ? 'f' : c);
            else if (c is ';' or '}' && open.TryPeek(out var top) && top != '{' && !(c == ';' && top == 'f'))
                return text.Insert(Math.Min(i, text.Length), new string(')', open.TakeWhile(o => o != '{' && !(c == ';' && o == 'f')).Count()));
            else if (c is ')' or ']' or '}' && !open.TryPop(out _)) return text;
            else if (c == ';' && open.Count == 0) return text;
            if (i >= text.Length) return text;
        }
    }

    /// <summary>"new Fuse(" calls Fuse's constructor, and "inherited(" the
    /// method it is in, as its classes have it.</summary>
    protected override (string Text, int End)? Callee(string text, int end)
    {
        var (start, _) = WordAt(text, end);
        var name = text[start..end];
        string? member = null;
        if (NewPlace().IsMatch(text[Math.Max(0, start - 20)..start])) member = "construct";
        else if (name == "inherited" && (member = Scan(text).Innermost(start, ScopeKind.Code)?.Name) is null) return null;
        return member is null ? (text, end) : (text.Insert(end, "." + member), end + 1 + member.Length);
    }

    [GeneratedRegex(@"\bnew\s+$")]
    private static partial Regex NewPlace();

    private static List<string> Locals(FileSymbols file, string text, int start)
    {
        if (file.Innermost(start, ScopeKind.Code) is not { } code) return [];
        List<string> locals = [.. code.Locals];
        var body = text[code.Start..start];
        locals.AddRange(LocalName().Matches(body).Select(m => m.Groups["name"].Value));
        // The parameters of short functions, "{x: x.isLit}".
        locals.AddRange(ShortFunction().Matches(body).SelectMany(m => m.Groups["name"].Captures.Select(c => c.Value)));
        return locals;
    }

    [GeneratedRegex(@"\b(?:dobjFor|iobjFor|objFor|asDobjFor|asIobjFor|remapTo|replaceAction|nestedAction|tryImplicitAction|gActionIs|gActionIn|VerbRule)\($")]
    private static partial Regex ActionPlace();

    /// <summary>After "lamp:", "class Lamp: Thing,", "+", or "modify".</summary>
    [GeneratedRegex(@"^\s*(?:\+\s*)*(?:(?:class|modify|replace)\s+)?\w+\s*:\s*(?:\w+\s*,\s*)*$|^(?:\+\s*)+$|^(?:modify|replace)\s+$")]
    private static partial Regex HeaderPlace();

    [GeneratedRegex(@"\blocal\s+(?<name>\w+)")]
    private static partial Regex LocalName();

    [GeneratedRegex(@"\{\s*(?:(?<name>[A-Za-z_]\w*)\s*,\s*)*(?<name>[A-Za-z_]\w*)\s*:")]
    private static partial Regex ShortFunction();

    // ── Reading a source ──

    private sealed class Parser(string text)
    {
        private readonly FileSymbols _out = new();
        private readonly List<Token> _tokens = [];
        private readonly bool _lite = text.Contains("advlite.h", StringComparison.OrdinalIgnoreCase);

        /// <summary>Inside a handler, whose verify and the rest are not
        /// properties of those names.</summary>
        private int _mute;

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
                var next = i + 1 < text.Length ? text[i + 1] : '\0';
                if (c == '/' && next == '/')
                {
                    i = text.IndexOf('\n', i) is >= 0 and var end ? end : text.Length;
                    _out.Texts.Add((from, i + 1, true));
                    continue;
                }
                if (c == '/' && next == '*')
                {
                    var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    _out.Texts.Add((from, end < 0 ? text.Length + 1 : end + 2, true));
                    i = end < 0 ? text.Length : end + 2;
                    continue;
                }
                if (c == '#' && first) { i = Directive(i); continue; }
                if (c is '"' or '\'')
                {
                    i = StringEnd(i);
                    _out.Texts.Add((from, i, false));
                    i = Math.Min(i, text.Length);
                    _tokens.Add(new('"', from, i, first, margin));
                }
                else if (IsName(c))
                {
                    while (i < text.Length && IsName(text[i])) i++;
                    _tokens.Add(new(char.IsAsciiDigit(c) ? 'n' : 'i', from, i, first, margin));
                }
                else
                {
                    i += next == '=' && c is '=' or '!' or '<' or '>' ? 2 : 1;
                    _tokens.Add(new(i - from == 2 ? 'E' : c, from, i, first, margin));
                }
                first = false;
            }
        }

        private int StringEnd(int i)
        {
            var quote = text[i];
            var triple = i + 2 < text.Length && text[i + 1] == quote && text[i + 2] == quote;
            for (i += triple ? 3 : 1; i < text.Length; i++)
            {
                if (text[i] == '\\') i++;
                // Code, with strings of its own; but not a "<<" that is
                // itself all there is of the string.
                else if (text[i] == '<' && i + 2 < text.Length && text[i + 1] == '<' && text[i + 2] != quote
                    && text.IndexOf(">>", i, Math.Min(2000, text.Length - i), StringComparison.Ordinal) is > 0 and var close) i = close + 1;
                else if (text[i] == quote && (!triple || string.CompareOrdinal(text, i, new string(quote, 3), 0, 3) == 0))
                    return i + (triple ? 3 : 1);
            }
            return text.Length + 1;
        }

        /// <summary>A line for the preprocessor, and those it goes on to.</summary>
        private int Directive(int i)
        {
            var end = i;
            do end = text.IndexOf('\n', end + 1) is >= 0 and var at ? at : text.Length;
            while (end < text.Length && text.AsSpan(0, end).TrimEnd('\r').EndsWith("\\"));
            var line = text[i..end];
            if (IncludeLine().Match(line) is { Success: true } include) _out.Includes.Add(include.Groups["name"].Value);
            else if (DefineLine().Match(line) is { Success: true } define && !define.Groups["name"].Value.EndsWith("_H", StringComparison.Ordinal))
                _out.Symbols.Add(new(define.Groups["name"].Value, SymbolKind.Macro, "macro", Takes: Tidy(define.Groups["takes"].Value), Comment:_out.Above(text, i)));
            return end;
        }

        private static string? Tidy(string takes) => string.IsNullOrWhiteSpace(takes) ? null : Spaces().Replace(takes.Trim(), " ");

        // ── Tokens ──

        private char At(int i) => i >= 0 && i < _tokens.Count ? _tokens[i].Type : '\0';
        private string Word(int i) => At(i) == 'i' ? text[_tokens[i].Start.._tokens[i].End] : "";
        private int Place(int i) => i < _tokens.Count ? _tokens[i].Start : text.Length;

        /// <summary>Whether something new starts at the margin here,
        /// whatever was left open above it.</summary>
        private bool Starts(int i)
        {
            if (i >= _tokens.Count || !_tokens[i].Margin) return false;
            if (At(i) == '+') return At(i + 1) is 'i' or '+';
            return Word(i) switch
            {
                "" or "default" or "case" => false,
                "class" or "modify" or "replace" => At(i + 1) == 'i',
                _ => At(i + 1) == ':' && At(i + 2) == 'i',
            };
        }

        /// <summary>Past a bracket and all that is in it.</summary>
        private int Skip(int i)
        {
            var depth = 0;
            for (; i < _tokens.Count; i++)
            {
                if (depth > 0 && Starts(i)) return i;
                if (At(i) is '(' or '[' or '{') depth++;
                else if (At(i) is ')' or ']' or '}' && --depth <= 0) return i + 1;
            }
            return i;
        }

        private int SkipStatement(int i)
        {
            for (var from = i; i < _tokens.Count && !(i > from && Starts(i));)
            {
                if (At(i) == ';') return i + 1;
                i = At(i) is '(' or '[' or '{' ? Skip(i) : i + 1;
            }
            return i;
        }

        /// <param name="at">Its first token, which may have a comment above
        /// it.</param>
        private void Define(string name, SymbolKind kind, string what, string? owner = null, string? takes = null, int? at = null, Scope? body = null)
        {
            if (_mute == 0) _out.Symbols.Add(new(name, kind, what, owner, takes, at is { } i ? _out.Above(text, Place(i)) : null, body));
        }

        // ── Statements ──

        private int Statement(int i)
        {
            var from = i;
            var (isClass, changes) = (false, false);
            for (; ; i++)
            {
                if (At(i) == '+' || Word(i) == "transient") continue;
                if (Word(i) == "class") isClass = true;
                else if (Word(i) is "modify" or "replace") changes = true;
                else break;
            }
            if (At(i) != 'i') return i + 1;
            var name = Word(i);
            switch (name)
            {
                case "intrinsic": return Intrinsic(i + 1);
                case "enum": return Names(Word(i + 1) == "token" ? i + 2 : i + 1, SymbolKind.Constant, "enum value");
                case "property": return Names(i + 1, SymbolKind.Member, "property");
                case "dictionary" when Word(i + 1) == "property": return Names(i + 2, SymbolKind.Member, "vocabulary property");
                case "dictionary" or "grammar" or "export" or "extern" or "VerbRule": return SkipStatement(i);
            }
            if (Word(i + 1) == "template") return SkipStatement(i);
            if (At(i + 1) == '(')
            {
                var close = Skip(i + 1);
                if (name.StartsWith("Define", StringComparison.Ordinal) && Word(i + 2) is { Length: > 0 } made) return Made(name, made, i, close);
                if (At(close) != '{') return SkipStatement(i);
                Define(name, SymbolKind.Function, "function", takes: Takes(i + 1, close), at: i);
                return Code(name, close, Parameters(i + 1, close));
            }
            if (At(i + 1) == ':')
            {
                var body = Supers(i + 2, out var supers);
                _out.Supers.Add((name, supers));
                if (!changes)
                    Define(name, isClass ? SymbolKind.Class : SymbolKind.Object, isClass || supers is [] or ["object"] ? isClass ? "class" : "object" : $"{supers[0]} object", at: from);
                return Body(body, name, supers);
            }
            if (changes) return Body(i + 1, name, []);
            var at = Supers(i, out var unnamed);
            return Body(at, null, unnamed);
        }

        private int Names(int i, SymbolKind kind, string what)
        {
            // The first may have its comment above the keyword.
            var first = i;
            for (; i < _tokens.Count && At(i) != ';' && !Starts(i); i++)
                if (At(i) == 'i') Define(Word(i), kind, what, at: i == first && !_tokens[i].First ? i - 1 : i);
            return i + (At(i) == ';' ? 1 : 0);
        }

        private int Supers(int i, out List<string> supers)
        {
            supers = [];
            while (At(i) == 'i')
            {
                supers.Add(Word(i++));
                if (At(i) != ',') break;
                i++;
            }
            return i;
        }

        /// <summary>What the library's Define macros make: an action, or a
        /// direction and the property of a room that leads that way.</summary>
        private int Made(string macro, string made, int i, int close)
        {
            if (macro == "DefineDirection")
            {
                Define(made + "Direction", SymbolKind.Object, "Direction object");
                Define(made, SymbolKind.Member, "direction property", "Room");
                return Body(close, made + "Direction", ["Direction"]);
            }
            if (!macro.Contains("Action", StringComparison.Ordinal)) return SkipStatement(i);
            var name = _lite ? made : made + "Action";
            var super = macro["Define".Length..].Replace("Sub", "");
            if (super == "Action") super = Word(close - 2) is { Length: > 0 } given && given != made ? given : super;
            Define(made, SymbolKind.Action, "action", at: i);
            if (!_lite) Define(name, SymbolKind.Class, "action class");
            _out.Supers.Add((name, [super]));
            return Body(close, name, [super]);
        }

        private int Intrinsic(int i)
        {
            string? owner = null;
            var first = i - 1;
            if (Word(i) == "class")
            {
                owner = Word(++i);
                Define(owner, SymbolKind.Class, "intrinsic class", at: first);
                var from = At(i + 1) == '"' ? i + 2 : i + 1;
                List<string> supers = [];
                i = At(from) == ':' ? Supers(from + 1, out supers) : from;
                _out.Supers.Add((owner, supers));
            }
            while (i < _tokens.Count && At(i) is not ('{' or ';')) i++;
            if (At(i) != '{') return i + 1;
            for (i++; i < _tokens.Count && At(i) != '}' && !Starts(i);)
            {
                if (At(i) != 'i' || At(i + 1) != '(') { i++; continue; }
                var close = Skip(i + 1);
                Define(Word(i), owner is null ? SymbolKind.Function : SymbolKind.Member, owner is null ? "intrinsic function" : "intrinsic method", owner, Takes(i + 1, close), i);
                i = close;
            }
            return i + 1;
        }

        private string? Takes(int open, int close) => Tidy(text[_tokens[open].End..Math.Max(_tokens[open].End, _tokens[close - 1].Start)]);

        /// <summary>The names in a parameter list. One may have a class
        /// before it, and a default after.</summary>
        private List<string> Parameters(int open, int close)
        {
            var names = new List<string>();
            string? name = null;
            var given = false;
            for (var i = open + 1; i < close; i++)
            {
                if (At(i) == 'i' && !given) name = Word(i);
                else if (At(i) is '=' or '?' or ':') given = true;
                else if (At(i) is ',' || i == close - 1)
                {
                    if (name is not null) names.Add(name);
                    (name, given) = (null, false);
                }
            }
            return names;
        }

        private int Code(string? name, int open, List<string> locals)
        {
            var scope = new Scope(ScopeKind.Code, Place(open), name) { Locals = locals };
            _out.Scopes.Add(scope);
            var end = Skip(open);
            // One left open goes on to whatever is next.
            scope.End = At(end - 1) == '}' ? Place(end - 1) : Place(end);
            Inside(open + 1, end);
            return end;
        }

        // ── Objects in the middle of code or a value ──

        /// <summary>Whether "object { ... }" or "object: Thing { ... }" is
        /// here. Without a brace it is still being written, or is none.</summary>
        private bool IsInline(int i)
        {
            if (Word(i) != "object") return false;
            if (At(i + 1) == ':') i = Supers(i + 2, out _) - 1;
            for (i++; At(i) == '"'; i++) { }
            return At(i) == '{';
        }

        private int Inline(int i)
        {
            List<string> supers = [];
            i = At(i + 1) == ':' ? Supers(i + 2, out supers) : i + 1;
            // In a handler, its properties are still its own.
            var mute = _mute;
            _mute = 0;
            var end = Body(i, null, supers);
            _mute = mute;
            return end;
        }

        /// <summary>Read the objects that are between two tokens.</summary>
        private void Inside(int i, int end)
        {
            while (i < end) i = IsInline(i) ? Inline(i) : i + 1;
        }

        // ── Objects ──

        private static bool IsHandler(string name) => name is "dobjFor" or "iobjFor" or "objFor" or "actorStateDobjFor" or "actorStateIobjFor" or "actorStateObjFor";

        /// <summary>An object's body, from what comes after its classes.</summary>
        private int Body(int i, string? name, List<string> supers)
        {
            var owner = name ?? (supers.Count == 0 ? "an unnamed object" : $"an unnamed {supers[0]}");
            var scope = new Scope(ScopeKind.Object, Place(i - 1), name) { Supers = supers };
            _out.Scopes.Add(scope);
            // What the class's template takes, before the properties.
            while (!Starts(i))
            {
                if (At(i) is '"' or 'n') i++;
                else if (At(i) == '[') i = Skip(i);
                else if (At(i) is '@' or '+' or '>') i += At(i + 1) is 'i' or 'n' ? 2 : 1;
                else if (At(i) == '-') i++;
                else break;
            }
            var braced = At(i) == '{';
            if (braced) i++;
            return Members(i, owner, scope, braced);
        }

        private int Members(int i, string owner, Scope scope, bool braced)
        {
            while (i < _tokens.Count)
            {
                if (Starts(i)) break;
                var token = _tokens[i];
                if (token.Type == '}' || (token.Type == ';' && !braced))
                {
                    scope.End = token.Start;
                    return i + 1;
                }
                if (token.Type is '(' or '[' or '{')
                {
                    var past = Skip(i);
                    Inside(i + 1, past);
                    i = past;
                    continue;
                }
                if (token.Type != 'i') { i++; continue; }
                if (IsInline(i)) { i = Inline(i); continue; }
                var name = Word(i);
                var fresh = token.First || At(i - 1) is '}' or ';' or '{';
                if (name == "propertyset" && At(i + 1) == '"') { i = Handler(i + 2, name, ScopeKind.Object); continue; }
                switch (At(i + 1))
                {
                    case '=':
                        Define(name, SymbolKind.Member, "property", owner, at: i, body: scope);
                        i += 2;
                        continue;
                    case '(' when fresh:
                        var close = Skip(i + 1);
                        if (At(close) != '{') { i = close; continue; }
                        if (IsHandler(name)) { i = Handler(close, name, ScopeKind.Handler); continue; }
                        Define(name, SymbolKind.Member, "method", owner, Takes(i + 1, close), i, scope);
                        i = Code(name, close, Parameters(i + 1, close));
                        continue;
                    case '{' when fresh:
                        Define(name, SymbolKind.Member, "method", owner, at: i, body: scope);
                        i = Code(name, i + 1, []);
                        continue;
                    case ':' when fresh && At(i + 2) == 'i':
                        Define(name, SymbolKind.Member, "property", owner, at: i, body: scope);
                        var at = Supers(i + 2, out var supers);
                        i = Body(at, null, supers);
                        continue;
                }
                i++;
            }
            scope.End = Place(i);
            return i;
        }

        private int Handler(int open, string name, ScopeKind kind)
        {
            if (At(open) != '{') return open;
            var scope = new Scope(kind, Place(open), name);
            _out.Scopes.Add(scope);
            _mute++;
            var end = Members(open + 1, name, scope, braced: true);
            _mute--;
            return end;
        }
    }

    [GeneratedRegex("""^#\s*include\s*[<"](?<name>[^>"]+)[>"]""")]
    private static partial Regex IncludeLine();

    [GeneratedRegex(@"^#\s*define\s+(?<name>[A-Za-z]\w*)(?:\((?<takes>[^)]*)\))?")]
    private static partial Regex DefineLine();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
