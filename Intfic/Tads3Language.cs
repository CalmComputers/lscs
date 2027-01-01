using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>TADS 3: a game is a makefile and the sources it lists, and
/// its title is in the versionInfo object of one of them.</summary>
internal sealed partial class Tads3Language : ListingLanguage
{
    public override string Name => "TADS 3";
    public override string Argument => "ide:tads3";
    public override string CommandDescription =>
        "Write your own interactive fiction in TADS 3, a programming language made for text adventures with detailed worlds and characters. You get a list of your game's files with an editor for each one, and the console beside it plays the game each time you press F5. A new game starts from a template: the standard library adv3, the lighter adv3Lite, or no library at all.";
    public override string KeyHelp =>
        "Control+N adds a new file to the game. You can also write an #include line with the file's name in quotes, and the file is made when you save. Control+Page Down and Control+Page Up move to the next and previous file, and Shift+Tab goes to the list of files.\n"
        + "Enter keeps the current indentation, and adds to it after an opening brace or the first line of an object. A closing brace, or a semicolon on its own that ends an object, takes it back, and so does Enter after an object that ends at the end of a line. You can turn all of that off in Settings. "
        + "Control with the right and left brackets adds or removes a tab.\nControl+J lists the objects, classes, and functions in this file, to jump to one. "
        + "Shift+Space lists the names you can use where the cursor is, starting from what you have typed of one.\n"
        + "Customize Library, in the command palette, gives your game its own copy of adv3 or adv3Lite to change, and Open Library File opens any file of it. To use a library you already have, choose Add Existing File and pick the file of it that ends in .tl.";
    public override Completer Completer { get; } = new TadsCompleter();
    public override string OpenDescription =>
        "Open another game in place of this one. Choose its project file, which ends in .t3m, or one of its source files, which end in .t. A game in another language opens in a new Intfic window.";
    public override string SaveAsDescription =>
        "Copy this game's project file, source files, and any library in its folder to a new folder with the name you give, and work on the copy from now on. Any pictures and sounds have to be copied over separately.";
    public override string ReplayDescription =>
        "Save, compile, and start your game, then repeat every command from your last session to bring you back to where you were. "
        + "If your game leaves anything to chance, it may turn out differently each time.";
    public override string SettingsDescription => "Change the title and byline of your game, which are kept in your source code";
    public override string OutlineName => "Objects and Functions";
    public override string OutlineDescription => "List the objects, classes, and functions in this file, and go to the one you choose";
    public override string IndentDescription => "Add a tab to the start of this line, or of every selected line";
    public override IReadOnlyList<string> Openers => ["{"];
    public override string Closers => "};";
    protected override string Code(string source) => Blanked(source);

    /// <summary>After an object's first line too, unless all of it is
    /// there.</summary>
    public override bool Begins(string source)
    {
        if (base.Begins(source)) return true;
        var code = Code(source);
        var line = code[(code.LastIndexOf('\n') + 1)..];
        return ObjectHead().IsMatch(line) && line.IndexOfAny(['{', ';']) < 0;
    }

    /// <summary>After a semicolon that ends an object from the end of a
    /// line.</summary>
    public override int? Ended(string source)
    {
        var code = Code(source).TrimEnd();
        return code.EndsWith(';') && code.Length > source.LastIndexOf('\n') + 1 ? Opened(code) : null;
    }

    /// <summary>A semicolon ends the object it is in, but in a block it
    /// is only a statement.</summary>
    public override int? Opened(string source)
    {
        var code = Code(source);
        if (!code.EndsWith(';')) return base.Opened(source);
        var depth = 0;
        for (var (i, end) = (code.Length - 2, code.Length - 1); i >= -1; i--)
        {
            var c = i < 0 ? '\n' : code[i];
            if (c == '}') depth++;
            else if (c == '{' && --depth < 0) return null;
            else if (c == ';' && depth == 0) return null;
            else if (c == '\n')
            {
                if (depth == 0 && ObjectHead().IsMatch(code[(i + 1)..end])) return i + 1;
                end = Math.Max(i, 0);
            }
        }
        return null;
    }

    /// <summary>The first line of an object or a class, which is at the
    /// margin (<see cref="Outline"/>). A function may be modified or
    /// replaced too, and has its parentheses.</summary>
    [GeneratedRegex(@"^(?:(?:\+\s*)+(?:\w+\s*:\s*)?\w+|(?:transient\s+)?(?!default\b)\w+\s*:\s*(?:\w|$)|class\s+\w+|(?:modify|replace)\s+\w+\b(?!\s*\())")]
    private static partial Regex ObjectHead();

    /// <summary>The first source of a new game, unless its template
    /// says otherwise.</summary>
    public const string Main = "main.t";

    public override IReadOnlyList<GameTemplate> Templates =>
    [
        new("adv3, the standard library", Adv3()) { Tads = TadsLibrary.Adv3 },
        new("adv3Lite, a lighter library", Adv3Lite()) { Tads = TadsLibrary.Adv3Lite, File = "start.t" },
        new("No library, guess the number", GuessTheNumber) { Tads = TadsLibrary.None },
    ];

    /// <summary>Made each time it is asked for, since each game has an
    /// IFID of its own.</summary>
    private static string Adv3() =>
        "#charset \"utf-8\"\n\n"
        + "#include <adv3.h>\n"
        + "#include <en_us.h>\n\n"
        + "versionInfo: GameID\n"
        + $"\tIFID = '{Guid.NewGuid():D}'\n"
        + "\tname = 'Untitled'\n"
        + "\tbyline = 'by Anonymous'\n"
        + "\tversion = '1'\n"
        + "\tdesc = 'An interactive fiction.'\n"
        + ";\n\n"
        + "gameMain: GameMainDef\n"
        + "\tinitialPlayerChar = me\n"
        + "\tshowIntro()\n"
        + "\t{\n"
        + "\t\t\"<b><<versionInfo.name>></b>\\n<<versionInfo.byline>>\\b\";\n"
        + "\t}\n"
        + ";\n\n"
        + "startRoom: Room 'Example Location'\n"
        + "\t\"An empty room. \"\n"
        + ";\n\n"
        + "+ me: Actor\n"
        + ";\n";

    /// <summary>As adv3Lite's own template has it. Its first file is
    /// start.t because the library has a main.t.</summary>
    private static string Adv3Lite() =>
        "#charset \"utf-8\"\n\n"
        + "#include <tads.h>\n"
        + "#include <advlite.h>\n\n"
        + "versionInfo: GameID\n"
        + $"\tIFID = '{Guid.NewGuid():D}'\n"
        + "\tname = 'Untitled'\n"
        + "\tbyline = 'by Anonymous'\n"
        + "\tversion = '1'\n"
        + "\tdesc = 'An interactive fiction.'\n"
        + ";\n\n"
        + "gameMain: GameMainDef\n"
        + "\tinitialPlayerChar = me\n"
        + "\tshowIntro()\n"
        + "\t{\n"
        + "\t\t\"<b><<versionInfo.name>></b>\\n<<versionInfo.byline>>\\b\";\n"
        + "\t}\n"
        + ";\n\n"
        + "startRoom: Room 'Example Location'\n"
        + "\t\"An empty room. \"\n"
        + ";\n\n"
        + "+ me: Player 'you'\n"
        + ";\n";

    // GameID is a class of the game's own, for the title and byline to be in.
    private const string GuessTheNumber = """
        #charset "utf-8"

        #include <tads.h>

        class GameID: object
        	name = ''
        	byline = ''
        ;

        versionInfo: GameID
        	name = 'Untitled'
        	byline = 'by Anonymous'
        ;

        main(args)
        {
        	"<b><<versionInfo.name>></b>\n<<versionInfo.byline>>\b";
        	randomize();
        	local secret = rand(100) + 1;
        	local guesses = 0;
        	"I'm thinking of a number between 1 and 100.\n";
        	for (;;)
        	{
        		"\bYour guess? ";
        		local line = inputLine();
        		if (line == nil)
        			return;
        		if (rexMatch('<space>*(<digit>+)<space>*$', line) == nil)
        		{
        			"That isn't a number.\n";
        			continue;
        		}
        		local guess = toInteger(rexGroup(1)[3]);
        		++guesses;
        		if (guess < secret)
        			"Higher.\n";
        		else if (guess > secret)
        			"Lower.\n";
        		else
        		{
        			"That's it, in <<guesses>> <<guesses == 1 ? 'guess' : 'guesses'>>.\n";
        			return;
        		}
        	}
        }

        """;

    // ── The project file ──

    public override string OrderHelp => "It only matters when one file changes something that another one makes, which has to come first.";

    public override List<LoadedFile> Begin(string name, GameTemplate template, string source) =>
    [
        new(template.File, null, source),
        new(name + Extension, null, TadsProject.New(name, Path.GetFileNameWithoutExtension(template.File), template.Tads)),
    ];

    /// <summary>One of the source's own name, beside it.</summary>
    public override List<LoadedFile> Around(string? project, string source)
    {
        var text = Read(source);
        if (project is null) return [new(Main, null, text), new("Untitled" + Extension, null, TadsProject.New("Untitled", Path.GetFileNameWithoutExtension(Main), TadsLibrary.Of(text)))];
        var makefile = TadsProject.New(InformProject.NameOf(project), Path.GetFileNameWithoutExtension(source), TadsLibrary.Of(text));
        string NameIn(string path) => Path.GetRelativePath(Path.GetDirectoryName(project)!, path);
        return
        [
            new(Path.GetFileName(source), source, text),
            .. TadsProject.Files(project, makefile).Where(f => !f.Equals(source, StringComparison.OrdinalIgnoreCase)).Select(f => new LoadedFile(NameIn(f), f, Read(f))),
            new(Path.GetFileName(project), project, makefile),
        ];
    }

    public override (string Text, IReadOnlyDictionary<string, string> Names) Moved(string from, string to, string text) =>
        (TadsProject.Moved(from, to, text), new Dictionary<string, string>());

    public override bool Lists(string project, string text, string path) => TadsProject.Lists(project, text, path);

    public override string WhyIn(string name) => TadsProject.IsHeader(name) && Path.GetFileName(name) == name
        ? "Header files are listed as long as they are in the game's folder." : "This file is listed because another one includes it.";

    public override string? Refusal(string path) => TadsProject.IsHeader(path) ? "Header files are listed when they are in the game's folder."
        : TadsProject.IsSource(path) || TadsProject.IsLibrary(path) ? null : "Choose a file that ends in .t, or a library that ends in .tl.";

    public override string Add(string project, string text, string path) =>
        TadsProject.IsHeader(path) ? text : TadsProject.Add(text, TadsProject.NameFor(project, path), TadsProject.IsLibrary(path));

    public override string Remove(string project, string text, string path) => TadsProject.Remove(project, text, path);
    public override (string Old, string Text)? Replacing(string project, string text, string path) =>
        TadsProject.IsLibrary(path) ? TadsProject.Replacing(project, text, path) : null;
    public override bool HasOwnLibrary => true;
    public override OwnLibrary Own(string project, string text) => TadsProject.Own(project, text);
    public override string? Swap(string project, string text, string one, string other) => TadsProject.Swap(project, text, one, other);

    // ── On disk ──

    public override IReadOnlyList<string> FileExtensions => [".t", ".h"];
    public override GameContents Survey(string project, string text, Func<string, string?> open, Func<string?> library) => TadsProject.Survey(project, text, open);
    public override string Extension => TadsProject.Extension;
    public override bool IsFolder => false;
    public override bool Opens(string path) => TadsProject.IsProject(path) || TadsProject.IsSource(path);
    public override string? Locate(string path) => TadsProject.Locate(path);
    public override string Read(string path) => TadsProject.ReadFile(path);
    public override void Write(string path, string source) => TadsProject.WriteFile(path, source);

    /// <summary>In a folder of its own, since a game is several files.</summary>
    public override string Place(string path)
    {
        var name = InformProject.NameOf(path);
        return Path.Combine(Path.GetDirectoryName(path)!, name, name + Extension);
    }

    /// <summary>In the data folder: a build is a few megabytes of files
    /// the author has no use for.</summary>
    public override string BuildFolder(string project, string data) => Path.Combine(data, "builds",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(project).ToUpperInvariant())))[..16]);

    // ── Settings ──

    private static readonly GameSettings T3 = new() { Glulx = false, Blorb = false, Tads = true };

    public override GameSettings Settings(string? project, string source) => T3;
    public override string Change(string? project, string source, GameSettings settings) => source;
    public override IReadOnlyList<GameFormat> Formats(GameSettings now, string source) => [new(T3, "TADS 3, .t3")];
    public override string FormatDescription => "";
    public override bool HasFixedRandom => false;
    public override bool HasTestingCommands => false;
    public override string TestingDescription => "";

    // ── The title ──

    private static string Unquoted(string text) => Escape().Replace(Whitespace().Replace(text, " "), m => m.Value[1] == 'n' ? "\n" : m.Value[1..]);

    private static string Quoted(string text) => text.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\n", "\\n");

    /// <summary>Where a property of versionInfo has its string.</summary>
    private static Group? Property(string source, string name)
    {
        if (VersionInfo().Match(source) is not { Success: true } info) return null;
        return PropertyLine().Matches(info.Groups["body"].Value).FirstOrDefault(m => m.Groups["name"].Value == name)?.Groups["text"];
    }

    private static int BodyAt(string source) => VersionInfo().Match(source).Groups["body"].Index;

    public override (string Title, string Second) Details(string source) =>
        (Unquoted(Property(source, "name")?.Value ?? ""), Unquoted(Property(source, "byline")?.Value ?? ""));

    public override string SecondName => "Byline";
    public override string SecondDescription => "This is printed under the title, and usually says who wrote the game";

    public override string ChangeDetails(string source, string title, string second)
    {
        if (!VersionInfo().IsMatch(source))
        {
            // After the includes, which define what it is made from.
            var at = Includes().Matches(source).LastOrDefault() is { } last ? last.Index + last.Length : 0;
            var made = $"versionInfo: GameID\n\tIFID = '{Guid.NewGuid():D}'\n\tname = '{Quoted(title)}'\n\tbyline = '{Quoted(second)}'\n\tversion = '1'\n;\n";
            return at == 0 ? $"{made}\n{source}" : $"{source[..at]}{(source[at - 1] == '\n' ? "" : "\n")}\n{made}{source[at..]}";
        }
        var (oldTitle, oldSecond) = Details(source);
        if (second != oldSecond) source = Set(source, "byline", second);
        if (title != oldTitle) source = Set(source, "name", title);
        return source;
    }

    private static string Set(string source, string name, string text)
    {
        var body = BodyAt(source);
        if (Property(source, name) is { } old)
            return source[..(body + old.Index)] + Quoted(text) + source[(body + old.Index + old.Length)..];
        return $"{source[..body]}\n\t{name} = '{Quoted(text)}'{source[body..]}";
    }

    // ── Files ──

    /// <summary>A new source opens as the game's first does: its
    /// character set, and the headers it includes. Not a source it
    /// includes, which may be the new one.</summary>
    public override string NewFile(string path, string first)
    {
        if (TadsProject.IsHeader(path)) return "#charset \"utf-8\"\n\n";
        var lines = first.Split('\n');
        var text = new StringBuilder(lines[0].StartsWith("#charset", StringComparison.Ordinal) ? lines[0] + "\n\n" : "#charset \"utf-8\"\n\n");
        foreach (var line in lines.Where(l => l.StartsWith("#include", StringComparison.Ordinal) && !l.Contains(".t\"", StringComparison.OrdinalIgnoreCase))) text.Append(line).Append('\n');
        return text.Append('\n').ToString();
    }

    // ── Objects and functions ──

    /// <summary>What begins at the left margin, or after the plus signs
    /// that put an object inside the one before. The bodies of objects
    /// are indented, by everyone's custom though not by the language.</summary>
    public override List<(int Line, string Text)> Outline(string source)
    {
        var places = new List<(int, string)>();
        var lines = Blanked(source).Split('\n');
        var whole = source.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (Function().Match(lines[i]) is { Success: true } function && function.Groups["name"].Value is not ("if" or "while" or "for" or "switch" or "return"))
            {
                // Not one that is only declared, or called.
                var rest = string.Join('\n', lines.Skip(i).Take(10));
                if (FunctionBody().IsMatch(rest)) places.Add((i, $"{function.Groups["name"].Value} function"));
            }
            // Read as written: the strings are its names.
            else if (Definition().IsMatch(lines[i])) places.Add((i, LineComment(lines[i], whole[i]).TrimEnd(' ', '\t', ';', '{')));
        }
        return places;
    }

    /// <summary>A line up to a comment, which blanking took out.</summary>
    private static string LineComment(string blanked, string line) => line[..Math.Min(line.Length, blanked.TrimEnd().Length)];

    /// <summary>The source with its comments gone and its strings
    /// filled with a letter, line for line and column for column, so
    /// that nothing inside one is taken for a definition.</summary>
    internal static string Blanked(string source)
    {
        var text = source.ToCharArray();
        void Fill(int from, int to, char with)
        {
            for (var j = from; j < Math.Min(to, text.Length); j++) if (text[j] != '\n') text[j] = with;
        }
        for (var i = 0; i < source.Length;)
        {
            var from = i;
            if (string.CompareOrdinal(source, i, "//", 0, 2) == 0)
            {
                i = source.IndexOf('\n', i) is >= 0 and var end ? end : source.Length;
                Fill(from, i, ' ');
            }
            else if (string.CompareOrdinal(source, i, "/*", 0, 2) == 0)
            {
                i = source.IndexOf("*/", i + 2, StringComparison.Ordinal) is >= 0 and var end ? end + 2 : source.Length;
                Fill(from, i, ' ');
            }
            else if (source[i] is '"' or '\'')
            {
                var quote = source[i];
                var triple = i + 2 < source.Length && source[i + 1] == quote && source[i + 2] == quote;
                for (i += triple ? 3 : 1; i < source.Length; i++)
                {
                    if (source[i] == '\\') i++;
                    // Code inside a string, with strings of its own.
                    else if (string.CompareOrdinal(source, i, "<<", 0, 2) == 0 && source.IndexOf(">>", i, StringComparison.Ordinal) is > 0 and var close) i = close + 1;
                    else if (source[i] == quote && (!triple || string.CompareOrdinal(source, i, new string(quote, 3), 0, 3) == 0)) break;
                }
                i = Math.Min(source.Length, i + (triple ? 3 : 1));
                Fill(from, i, 'x');
            }
            else i++;
        }
        return new string(text);
    }

    [GeneratedRegex(@"\\.")]
    private static partial Regex Escape();

    [GeneratedRegex(@"\s*\n\s*")]
    private static partial Regex Whitespace();

    /// <summary>The object the library reads the title from, down to the
    /// semicolon that ends it, which is on a line of its own.</summary>
    [GeneratedRegex(@"^versionInfo[ \t]*:[ \t]*GameID\b(?<body>.*?)(?=^[ \t]*;)", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex VersionInfo();

    [GeneratedRegex(@"^[ \t]*(?<name>\w+)[ \t]*=\s*'(?<text>(?:\\.|[^'\\])*)'", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex PropertyLine();

    [GeneratedRegex(@"^#include[^\n]*\n?", RegexOptions.Multiline)]
    private static partial Regex Includes();

    [GeneratedRegex(@"^(?<name>\w+)\s*\(")]
    private static partial Regex Function();

    [GeneratedRegex(@"\A\w+\s*\([^(){};]*\)\s*\{")]
    private static partial Regex FunctionBody();

    [GeneratedRegex(@"^(?:(?:\+\s*)+(?:\w+\s*:\s*)?\w+|(?:transient\s+)?\w+\s*:\s*(?:\w|$)|class\s+\w+\s*:|(?:modify|replace|grammar|template|enum|dictionary|property)\s+\w+)")]
    private static partial Regex Definition();
}
