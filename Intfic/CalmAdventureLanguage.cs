using System.Text;
using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>CalmAdventure, our own language (github.com/RoryMichie/calmadventure):
/// a game is one .cas file, with any files of its own that it uses beside
/// it, and its settings are lines of it. One program, ca.exe, compiles
/// games, plays them, and holds the standard library.</summary>
internal sealed partial class CalmAdventureLanguage : GameLanguage
{
    public override string Name => "CalmAdventure";
    public override string Argument => "ide:calmadventure";
    public override string CommandDescription =>
        "Write your own interactive fiction in CalmAdventure, a new language where rooms, things, and rules are written much like English, and you can add phrases of your own. It is in very early pre-alpha: it changes often, and a new version may not run games written for an older one. You get an editor for your game's source code, and the console beside it plays the game each time you press F5.";
    public override string KeyHelp =>
        "Enter keeps the current indentation, and adds to it after an opening brace, unless you turn that off in Settings. "
        + "Control with the right and left brackets adds or removes a tab.\nControl+H lists your rooms, things, rules, and definitions.\n"
        + "Open Standard Library, in the command palette, shows the files that define the language.";
    public override string OpenDescription =>
        "Open another game in place of this one. Choose its source file, which ends in .cas. A game in another language opens in a new Intfic window.";
    public override string SaveAsDescription =>
        "Save your source code under another name, and work on the new file from now on. If you save it to another folder, copy over any files of your own that the game uses.";
    public override string ReplayDescription =>
        "Save, compile, and start your game, then repeat every command from your last session to bring you back to where you were. "
        + "If your game uses chance, turn on fixed random numbers in Project Settings so that it plays out the same way.";
    public override string SettingsDescription =>
        "Change the title and author, and choose whether chance is the same each time you test. These are all kept in your source code.";
    public override string OutlineName => "Things and Rules";
    public override string OutlineDescription => "List the rooms, things, rules, and definitions in your source code, and go to the one you choose";
    public override string IndentDescription => "Add a tab to the start of this line, or of every selected line";
    public override char Opener => '{';

    public override IReadOnlyList<GameTemplate> Templates { get; } =
    [
        new("Standard library", Standard),
        new("No library, guess the number", GuessTheNumber),
    ];

    private const string Standard = """
        use stdlib.cai

        story title is "Untitled"
        story author is "Anonymous"

        The example location is a room
        play begins here
        description "An empty room."

        """;

    private const string GuessTheNumber = """
        // Kernel.cai has numbers, lists, say, and if, but no rooms, things, or
        // commands. What the player types is matched by the patterns in root, so
        // the game is what those say.

        use kernel.cai
        // Numbers as they are typed, in digits or in words.
        use numbers.cai

        story title is a text
        story title is "Untitled"
        story author is a text
        story author is "Anonymous"

        secret is a number
        guesses is a number

        match in root: #play-start {
        	say story title
        	say "by [story author]"
        	secret is a random number from 1 to 100
        	say "I'm thinking of a number from 1 to 100. What is it?"
        }

        match in root: #command-start (guess: number) #command-end {
        	@begin-turn()
        	guesses += 1
        	if guess < secret {
        		say "Higher."
        	} else if guess > secret {
        		say "Lower."
        	} else {
        		say "That's it! Guesses: [guesses]."
        		@quit()
        	}
        }

        match in root: #command-start undo #command-end = @undo()
        match in root: #command-start quit #command-end = @quit()

        // Anything else the player types.
        match in root: #misunderstood (report: symbol) = say "That isn't a number."

        // What the status line says.
        match in root: #status = say "Guesses: [guesses]" without a new line

        """;

    // ── On disk ──

    public override string Extension => ".cas";
    public override bool IsFolder => false;
    public override bool Opens(string path) => IsSource(path);
    public static bool IsSource(string path) => Path.GetExtension(path).Equals(".cas", StringComparison.OrdinalIgnoreCase);
    public override string? Locate(string path) => Path.GetFullPath(path);
    public override string Read(string path) => File.ReadAllText(path);
    public override void Write(string project, string source) =>
        InformProject.Replace(project, source, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    public override string BuildFolder(string project, string data) => Inform6Language.BuildsOf(project, data);

    public override string? Library(string data, IntficSettings settings)
    {
        // Written every time, since a new version has a new library.
        var folder = Path.Combine(data, "calmadventure", "library");
        var (exit, said) = GameCompiler.Run(Interpreters.Locate(Interpreters.CalmAdventure, settings), ["library", folder], Interpreters.Folder, default);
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
    /// where whatever they need is defined.</summary>
    private static string Insert(string source, string lines)
    {
        if (UseLine().Matches(source).LastOrDefault() is not { } use) return lines + source;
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

    [GeneratedRegex(@"^(?<text>(?:replace[ \t]+)?(?:def|match)[ \t].+?)[ \t]*(?:[ \t]=(?:[ \t].*)?|\{.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DefinitionLine();

    /// <summary>A rule, up to what it does.</summary>
    [GeneratedRegex("""^(?<text>(?:when|each turn|to)\b(?:"[^"]*"|[^",{])*?)[ \t]*(?:[,{].*)?$""", RegexOptions.IgnoreCase)]
    private static partial Regex RuleLine();

    [GeneratedRegex("""^(?<text>(?!if\b|say\b|let\b|description\b)[^\s"/,{=][^"{=]*? (?:is|are) an? [^"{=/]+?)[ \t]*(?://.*)?$""", RegexOptions.IgnoreCase)]
    private static partial Regex ThingLine();
}
