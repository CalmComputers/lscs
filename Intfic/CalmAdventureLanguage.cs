using System.Text;
using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>CalmAdventure, our own language (github.com/RoryMichie/calmadventure):
/// a game is one .cas file, with any files of its own that it uses beside
/// it, and its settings are lines of it. One library, calmadventure.dll, compiles
/// games, plays them, and holds the standard library.</summary>
internal sealed partial class CalmAdventureLanguage : IncludingLanguage
{
    // ── Files ──

    public override IReadOnlyList<string> FileExtensions => [".cai", ".cas"];
    protected override string From(string project, string file) => Path.GetDirectoryName(file)!;
    protected override IEnumerable<Inclusion> Inclusions(string text) =>
        UsedFile().Matches(text).Select(m => new Inclusion(m.Groups["name"].Value, m.Index, m.Index + m.Length));
    protected override IReadOnlyList<string>? LibrariesOf(string project, string main, Func<string?> library) => library() is { } folder ? [folder] : null;
    public override string With(string main, string name) => Insert(main, $"use {name}\n");

    [GeneratedRegex(@"^[ \t]*use[ \t]+(?<name>[^\s/][^\r\n]*?)[ \t]*(?://[^\r\n]*)?(?=\r?$)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex UsedFile();

    public override string Name => "CalmAdventure";
    public override Completer Completer { get; } = new CalmAdventureCompleter();
    public override string Argument => "ide:calmadventure";
    public override string CommandDescription =>
        "Write your own interactive fiction in CalmAdventure, a new language where rooms, objects, and rules are written much like English, and you can add patterns of your own. It is in very early pre-alpha: it changes often, and a new version may not run games written for an older one. You get an editor for your game's source code, and the console beside it plays the game each time you press F5.";
    public override string KeyHelp =>
        "Control+N adds a new file to the game. You can also write a line such as use maze.cai, and the file is made when you save. Control+Page Down and Control+Page Up move to the next and previous file, and Shift+Tab goes to the list of files.\n"
        + "Enter keeps the current indentation, and adds to it after an opening brace, and a closing brace at the start of a line takes it back, unless you turn that off in Settings. "
        + "Control with the right and left brackets adds or removes a tab.\nControl+J lists the rooms, objects, rules, and definitions in this file, to jump to one.\n"
        + "Control+D shows or hides the debug tools, which come after the console. Show them before you press F5 to see every pattern in your game.\n"
        + "Open Standard Library, in the command palette, shows the files that define the language.";
    public override string OpenDescription =>
        "Open another game in place of this one. Choose its source file, which ends in .cas. A game in another language opens in a new Intfic window.";
    public override string SaveAsDescription =>
        "Save your source code under another name, and work on the new file from now on. If you save it to another folder, the source files it uses are copied there too. Any sounds have to be copied over separately.";
    public override string ReplayDescription =>
        "Save, compile, and start your game, then repeat every command from your last session to bring you back to where you were. "
        + "If your game uses chance, turn on fixed random numbers in Project Settings so that it plays out the same way.";
    public override string SettingsDescription =>
        "Change the title and author, and choose whether chance is the same each time you test. These are all kept in your source code.";
    public override string OutlineName => "Objects and Rules";
    public override string OutlineDescription => "List the rooms, objects, rules, and definitions in your source code, and go to the one you choose";
    public override string IndentDescription => "Add a tab to the start of this line, or of every selected line";
    public override IReadOnlyList<string> Openers => ["{"];
    protected override Regex NotCode => TextOrComment();

    [GeneratedRegex("""//[^\n]*|"[^"]*"?""")]
    private static partial Regex TextOrComment();

    public override IReadOnlyList<GameTemplate> Templates { get; } =
    [
        new("Standard library", Standard),
        new("Mini standard library, guess the number", GuessTheNumber),
        new("No library, random number", RandomNumber),
    ];

    private const string Standard = """
        use stdlib.cai

        The example location is a room
        play begins here
        description "An empty room."

        """;

    private const string GuessTheNumber = """
        use ministdlib.cai

        secret is 0

        replace def introduction {
        	secret is a random number from 1 to 100
        	say "I'm thinking of a number from 1 to 100. What is it?"
        }

        when typing "[guess: number]" {
        	if guess < secret {
        		say "Higher."
        	} else if guess > secret {
        		say "Lower."
        	} else {
        		say "That's it! Guesses: [turns]."
        		game over is true
        	}
        }

        replace def complaint about (report) = "That isn't a number."

        replace def status line = "Guesses: [turns]"

        """;

    // It has no use for variables or fixed dice itself: they are for the
    // lines that Project Settings adds.
    private const string RandomNumber = """
        def "(text: raw except ")" = text
        def (number: digits) = @parse-number(number)
        def say (value) = @print-line(value)

        def in declaration: (name: fresh) is (value: rest) = @declare-if-set(name)
        def (name: closure) is (value) = @poke(@address-of(name), value)

        def a random number from (low) to (high) = @random(low, high)
        def the dice are fixed = @fix-random-seed()

        def roll = say a random number from 1 to 100

        def in root: #play-start = roll
        def in root: #command-start roll #command-end = roll
        def in root: #command-start quit #command-end = @quit()
        def in root: #misunderstood (report: symbol) = say "Type roll or quit."

        """;

    // ── On disk ──

    public override string Extension => ".cas";
    public override bool IsFolder => false;
    public override bool Opens(string path) => IsSource(path);
    public static bool IsSource(string path) => Path.GetExtension(path).Equals(".cas", StringComparison.OrdinalIgnoreCase);
    public override string? Locate(string path) => Path.GetFullPath(path);
    public override string Read(string path) => File.ReadAllText(path);
    public override void Write(string project, string source)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(project)!);
        InformProject.Replace(project, source, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
    public override string BuildFolder(string project, string data) => Inform6Language.BuildsOf(project, data);

    public override string? Library(string data, IntficSettings settings)
    {
        // Written every time, since a new version has a new library.
        var folder = Path.Combine(data, "calmadventure", "library");
        var (exit, said) = CalmAdventureSession.Run(Interpreters.Locate(Interpreters.CalmAdventure, settings), ["library", folder], default);
        return exit == 0 ? folder : throw new IOException(said.Trim());
    }

    // ── Settings ──

    private static readonly GameSettings Story = new() { Calm = true, Glulx = false, Blorb = false };

    public override GameSettings Settings(string? project, string source) => Story with { FixedRandom = FixedDice().IsMatch(source) };

    public override string Change(string? project, string source, GameSettings settings)
    {
        if (settings.FixedRandom == FixedDice().IsMatch(source)) return source;
        return settings.FixedRandom ? Insert(source, "the dice are fixed\n") : FixedDice().Replace(source, "");
    }

    /// <summary>The source with lines added after the last file it uses,
    /// where whatever they need is defined. If it uses none, it defines
    /// that itself, so they go at the end.</summary>
    private static string Insert(string source, string lines)
    {
        if (UseLine().Matches(source).LastOrDefault() is not { } use)
            return source + (source.Length == 0 || source.EndsWith('\n') ? "" : "\n") + lines;
        var at = use.Index + use.Length;
        return source[..at] + (use.Value.EndsWith('\n') ? "" : "\n") + lines + source[at..];
    }

    public override IReadOnlyList<GameFormat> Formats(GameSettings now, string source) => [new(Story, "CalmAdventure, .cax")];
    public override string FormatDescription => "";
    public override bool HasFixedRandom => true;
    public override bool HasTestingCommands => false;
    public override string TestingDescription => "";

    // ── The title ──

    public override (string Title, string Second) Details(string source) =>
        (TitleLine().Match(source).Groups["text"].Value, AuthorLine().Match(source).Groups["text"].Value);

    public override bool NeedsTitle => false;
    public override string SecondName => "Author";

    public override string ChangeDetails(string source, string title, string second)
    {
        var (oldTitle, oldSecond) = Details(source);
        // The author first, so that new ones go in with the title on top.
        if (second != oldSecond) source = Set(source, AuthorLine(), "author", second);
        if (title != oldTitle) source = Set(source, TitleLine(), "title", title);
        return source;
    }

    /// <summary>In a quote, a quotation mark is its end and a bracket is
    /// code.</summary>
    private static string Quoted(string text) => text.Replace('"', '\'').Replace('[', '(').Replace(']', ')').ReplaceLineEndings(" ");

    private static string Set(string source, Regex line, string name, string text)
    {
        if (line.Match(source) is not { Success: true } match) return Insert(source, $"story {name} is \"{Quoted(text)}\"\n");
        if (text.Length == 0) return source.Remove(match.Index, Math.Min(match.Length + 1, source.Length - match.Index));
        var old = match.Groups["text"];
        return source[..old.Index] + Quoted(text) + source[(old.Index + old.Length)..];
    }

    // ── Things and rules ──

    /// <summary>The lines at the margin that make something: what is
    /// indented belongs to one of them.</summary>
    public override List<(int Line, string Text)> Outline(string source)
    {
        var places = new List<(int, string)>();
        var lines = source.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (DefinitionLine().Match(lines[i]) is { Success: true } definition) places.Add((i, definition.Groups["text"].Value));
            else if (RuleLine().Match(lines[i]) is { Success: true } rule) places.Add((i, rule.Groups["text"].Value));
            else if (ThingLine().Match(lines[i]) is { Success: true } thing) places.Add((i, thing.Groups["text"].Value));
        }
        return places;
    }

    [GeneratedRegex(@"^the dice are fixed[ \t]*(?://.*)?(?:\n|\z)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex FixedDice();

    [GeneratedRegex(@"^use[ \t]+\S.*(?:\n|\z)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex UseLine();

    [GeneratedRegex("""^story title (?:is|starts as) "(?<text>[^"\n]*)"[ \t]*$""", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex TitleLine();

    [GeneratedRegex("""^story author (?:is|starts as) "(?<text>[^"\n]*)"[ \t]*$""", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex AuthorLine();

    [GeneratedRegex(@"^(?<text>(?:replace[ \t]+)?def[ \t].+?)[ \t]*(?:[ \t]=(?:[ \t].*)?|\{.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DefinitionLine();

    /// <summary>A rule, up to what it does.</summary>
    [GeneratedRegex("""^(?<text>(?:when|each turn|to)\b(?:"[^"]*"|[^",{])*?)[ \t]*(?:[,{].*)?$""", RegexOptions.IgnoreCase)]
    private static partial Regex RuleLine();

    [GeneratedRegex("""^(?<text>(?!if\b|say\b|let\b|description\b)[^\s"/,{=][^"{=]*? (?:is|are) an? [^"{=/]+?)[ \t]*(?://.*)?$""", RegexOptions.IgnoreCase)]
    private static partial Regex ThingLine();
}
