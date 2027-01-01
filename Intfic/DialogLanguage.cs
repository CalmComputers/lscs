using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>Dialog, Linus Åkesson's language, as the Dialog Project keeps
/// it: a game is the sources its dialog.json lists
/// (<see cref="DialogProject"/>), with the library among them, and its
/// title is a rule in one of them. <see cref="CalmDialogLanguage"/> is
/// this but for what it says otherwise.</summary>
internal partial class DialogLanguage : ListingLanguage
{
    protected virtual DialogProject Project => DialogProject.Dialog;

    public override string Name => "Dialog";
    public override string Argument => "ide:dialog";
    public override string CommandDescription =>
        "Write your own interactive fiction in Dialog, a language of short rules that the game tries in order, much like Prolog, with your text written straight into them. You get a list of your game's files with an editor for each one, and the console beside it plays the game each time you press F5. A new game starts from a template: the standard library, or no library at all.";
    public override string KeyHelp =>
        $"In {Name}, a line at the margin starts a new rule, and the lines that belong to it are indented. Enter keeps the current indentation, and adds to it after then, else, select, or, or an opening brace, and a closing brace at the start of a line takes it back, unless you turn that off in Settings. "
        + "Control with the right and left brackets adds or removes a tab.\n"
        + "Control+N adds a new file to the game. Control+Page Down and Control+Page Up move to the next and previous file, and Shift+Tab goes to the list of files.\n"
        + "Control+J lists the objects and rules in this file, to jump to one.\n"
        + "Shift+Space lists what you can write where the cursor is: predicates after an opening parenthesis, objects after #, and this rule's variables after $. In your text it types a space.";
    public override Completer Completer { get; } = new DialogCompleter();
    public override string OrderHelp =>
        $"Order matters in {Name}: when two rules fit, the one that comes first is used, so a file that changes how another works goes above it, and the library goes last.";
    public override string OpenDescription =>
        $"Open another game in place of this one. Choose its project file, {Project.FileName}, or one of its source files, which end in {Project.SourceExtension}. A game in another language opens in a new Intfic window.";
    public override string SaveAsDescription =>
        "Copy this game's project file and source files, with its library, to a new folder with the name you give, and work on the copy from now on. Any pictures have to be copied over separately.";
    public override string ReplayDescription =>
        "Save, compile, and start your game, then repeat every command from your last session to bring you back to where you were. "
        + "If your game leaves anything to chance, it may turn out differently each time.";
    public override string SettingsDescription =>
        $"Change the title and author, which are kept in your source code, and choose the kind of file Export creates, which is kept in {Project.FileName}";
    public override string OutlineName => "Objects and Rules";
    public override string OutlineDescription => "List the objects and rules in this file, and go to the one you choose";
    public override string IndentDescription => $"Add a tab to the start of this line, or of every selected line. {Name} uses indentation to show which lines belong to a rule.";
    public override IReadOnlyList<string> Openers => ["(then)", "(else)", "(select)", "(or)", "{"];
    protected override Regex NotCode => EscapeOrComment();

    [GeneratedRegex(@"%%[^\n]*|\\.")]
    private static partial Regex EscapeOrComment();

    // ── Templates ──

    public override IReadOnlyList<GameTemplate> Templates =>
    [
        new("Standard library", Head(noun: true) + Standard) { Dialog = true },
        new("Standard library, guess the number", Head(noun: true) + LibraryGuess) { Dialog = true, Flat = Head(noun: true) + LibraryGuessFlat },
        new("No library, guess the number", Head(noun: false) + GuessTheNumber) { Flat = Head(noun: false) + GuessTheNumberFlat },
    ];

    /// <summary>Made each time it is asked for, since each game has an
    /// IFID of its own.</summary>
    protected static string Head(bool noun) =>
        "(story title)\tUntitled\n"
        + "(story author)\tAnonymous\n"
        + (noun ? "(story noun)\tAn interactive fiction\n" : "")
        + "(story release 1)\n"
        + $"(story ifid)\t{Guid.NewGuid().ToString("D").ToUpperInvariant()}\n\n";

    protected const string Standard =
        "(current player #player)\n\n"
        + "#player\n"
        + "(* is #in #location)\n\n"
        + "#location\n"
        + "(name *)\tExample Location\n"
        + "(room *)\n"
        + "(look *)\tAn empty room.\n";

    /// <summary>A number is a command of its own. The secret is a global
    /// variable because the library's main loop forgets everything else
    /// between turns.</summary>
    private const string LibraryGuess = """
        (current player #player)

        #player
        (* is #in #study)

        #study
        (name *)	Study
        (room *)
        (look *)	Somebody here is thinking of a number between 1 and 100.

        (global variable (secret $))

        (intro)
        	(random from 1 to 100 into $Secret)
        	(now) (secret $Secret)
        	(banner)
        	(try [look])

        (understand [$Number] as [guess $Number])
        	(number $Number)

        (understand [guess $Number] as [guess $Number])
        	(number $Number)

        (perform [guess $Secret])
        	(secret $Secret)
        	(game over { That's it! })

        (perform [guess $Number])
        	(secret $Secret)
        	($Number < $Secret)
        	Higher. (line)

        (perform [guess $])
        	Lower. (line)

        """;

    /// <summary>Each rule on a line, since one that ran on to the next
    /// would have to indent it.</summary>
    private const string LibraryGuessFlat = """
        (current player #player)

        #player
        (* is #in #study)

        #study
        (name *)	Study
        (room *)
        (look *)	Somebody here is thinking of a number between 1 and 100.

        (global variable (secret $))

        (intro) (random from 1 to 100 into $Secret) (now) (secret $Secret) (banner) (try [look])

        (understand [$Number] as [guess $Number]) (number $Number)
        (understand [guess $Number] as [guess $Number]) (number $Number)

        (perform [guess $Secret]) (secret $Secret) (game over { That's it! })
        (perform [guess $Number]) (secret $Secret) ($Number < $Secret) Higher. (line)
        (perform [guess $]) Lower. (line)

        """;

    private const string GuessTheNumber = """
        (program entry point)
        	(story title) (line)
        	by (story author) (par)
        	(random from 1 to 100 into $Secret)
        	I'm thinking of a number between 1 and 100. (line)
        	*(repeat forever)
        	(par)
        	Your guess? (space)
        	(get input $Words)
        	(answer $Words for $Secret)

        (answer [$Secret] for $Secret)
        	That's it!

        (answer [$Number] for $Secret)
        	($Number < $Secret) (just)
        	Higher. (line)
        	(fail)

        (answer [$Number] for $Secret)
        	($Number > $Secret) (just)
        	Lower. (line)
        	(fail)

        (answer $ for $)
        	That isn't a number. (line)
        	(fail)

        """;

    private const string GuessTheNumberFlat = """
        (program entry point) (story title) (line) by (story author) (par) (random from 1 to 100 into $Secret) (introduce) *(repeat forever) (par) Your guess? (space) (get input $Words) (answer $Words for $Secret)

        (introduce) I'm thinking of a number between 1 and 100. (line)

        (answer [$Secret] for $Secret) That's it!
        (answer [$Number] for $Secret) ($Number < $Secret) (just) Higher. (line) (fail)
        (answer [$Number] for $Secret) ($Number > $Secret) (just) Lower. (line) (fail)
        (answer $ for $) That isn't a number. (line) (fail)

        """;

    // ── The project file ──

    public override List<LoadedFile> Begin(string name, GameTemplate template, string source) => Game(name, source, template.Dialog);

    /// <summary>A new game with a source of this text, and a copy of the
    /// library if it wants one.</summary>
    private List<LoadedFile> Game(string name, string source, bool library, string? format = null)
    {
        LoadedFile Copy(string file) => new(Path.Combine(Project.LibraryFolder, file), null, Read(Path.Combine(Project.Tools, file)));
        return
        [
            new(name + Project.SourceExtension, null, source),
            .. library ? [Copy(Project.Debugging), Copy(Project.Library)] : Array.Empty<LoadedFile>(),
            new(Project.FileName, null, Project.New(name, library, format)),
        ];
    }

    /// <summary>What a source with no project is made into at first, or
    /// null for the usual.</summary>
    protected virtual string? FormatFor(string source) => null;

    /// <summary>Never beside it: a folder has one dialog.json, and other
    /// games may be in this one. A source with an entry point of its own
    /// needs no library.</summary>
    public override List<LoadedFile> Around(string? project, string source)
    {
        var text = Read(source);
        return Game("Untitled", text, library: !EntryPoint().IsMatch(text), FormatFor(text));
    }

    public override (string Text, IReadOnlyDictionary<string, string> Names) Moved(string from, string to, string text) => Project.Moved(from, to, text);
    public override bool Lists(string project, string text, string path) => Project.Lists(project, text, path);
    public override string WhyIn(string name) => "This file is in the game because of the folder it is in. To take it out, move it to another folder.";
    public override string? Refusal(string path) => Project.IsSource(path) ? null : $"Choose a file that ends in {Project.SourceExtension}.";
    public override string FolderForNew(string project, string text) => Project.FolderForNew(project, text);
    public override string Add(string project, string text, string path) => Project.Add(project, text, path);
    public override string Remove(string project, string text, string path) => Project.Remove(project, text, path);
    public override string? Swap(string project, string text, string one, string other) => Project.Swap(project, text, one, other);

    // ── On disk ──

    public override IReadOnlyList<string> FileExtensions => [Project.SourceExtension];
    public override GameContents Survey(string project, string text, Func<string, string?> open, Func<string?> library) => Project.Survey(project, text, open);

    /// <summary>Of a name as it is typed; the project itself is always
    /// called dialog.json.</summary>
    public override string Extension => ".json";
    public override bool IsFolder => false;
    public override bool Opens(string path) => Project.IsProject(path) || Project.IsSource(path);
    public override string? Locate(string path) => Project.Locate(path);
    public override string NameOf(string project) => Project.NameOf(project);
    public override string ProjectFile(string name) => Project.FileName;

    /// <summary>In a folder of its own, which has the game's name.</summary>
    public override string Place(string path) =>
        Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path), Project.FileName);

    /// <summary>The source with the game's name, or else its first. Any
    /// program may have a .json, so Lightspeed doesn't give them to us.</summary>
    public override string OpenedBy(string project)
    {
        var named = Path.Combine(Path.GetDirectoryName(project)!, NameOf(project) + Project.SourceExtension);
        return File.Exists(named) ? named : Project.Survey(project, File.ReadAllText(project), _ => null).Files.FirstOrDefault() ?? project;
    }

    /// <summary>A project that can't be read is refused, since it would
    /// open as a game with no files.</summary>
    public override string Read(string path)
    {
        var text = File.ReadAllText(path);
        return Project.IsProject(path) && Project.Trouble(path, text) is { } trouble ? throw new IOException(trouble) : text;
    }

    public override void Write(string path, string source)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        InformProject.Replace(path, source);
    }

    public override string BuildFolder(string project, string data) => Inform6Language.BuildsOf(project, data);

    // ── Settings ──

    public override GameSettings Settings(string? project, string source) => Project.Settings(source);
    public override string Change(string? project, string source, GameSettings settings) =>
        Project.Change(project is null ? "Untitled" : NameOf(project), source, settings);

    public override IReadOnlyList<GameFormat> Formats(GameSettings now, string source)
    {
        GameFormat Of(string format, string name) => new(Project.Defaults with { Dialog = format }, name);
        List<GameFormat> formats = [Of("aa", "Å-machine, .aastory"), Of("zblorb", "Z-machine with cover and details, .zblorb"), Of("z8", "Z-machine, .z8")];
        // Half the room of version 8, so only for a project that asks for it.
        if (now.Dialog == "z5") formats.Add(Of("z5", "Z-machine, .z5"));
        return formats;
    }

    public override string FormatDescription =>
        "The kind of file Export creates. The Å-machine was made for Dialog and has the most room, but few interpreters play it besides Intfic and the Dialog Project's own, which can put a game on a web page. The Z-machine plays on nearly every interpreter, but only holds smaller games. "
        + "Your game is tested in the same one it is exported for.";
    public override bool HasFixedRandom => false;
    public override string TestingDescription =>
        "Keep commands such as purloin, teleport, and actions on in the files you export. They are always available when you run the game here.";

    // ── The title ──

    /// <summary>A rule's text as it prints, as far as that is plain.</summary>
    private static string Printed(Match match) => Escape().Replace(Whitespace().Replace(match.Groups["text"].Value, " "), "$1").Trim();

    private static string Quoted(string text) => Special().Replace(Whitespace().Replace(text, " "), @"\$0");

    public override (string Title, string Second) Details(string source) => (Printed(TitleRule().Match(source)), Printed(AuthorRule().Match(source)));

    public override string SecondName => "Author";

    public override string ChangeDetails(string source, string title, string second)
    {
        var (oldTitle, oldSecond) = Details(source);
        // The author first, so that new ones go in with the title on top.
        if (second != oldSecond) source = Set(source, AuthorRule(), "author", second);
        if (title != oldTitle) source = Set(source, TitleRule(), "title", title);
        return source;
    }

    private static string Set(string source, Regex rule, string name, string text)
    {
        if (rule.Match(source) is not { Success: true } match) return $"(story {name})\t{Quoted(text)}\n{source}";
        // With no text the rule would print nothing, where without the
        // rule the library has something to say.
        if (text.Length == 0) return GameFiles.Cut(source, match.Index, match.Index + match.Length);
        var old = match.Groups["text"];
        return source[..old.Index] + Quoted(text) + source[(old.Index + old.Value.TrimEnd().Length)..];
    }

    // ── Objects and rules ──

    /// <summary>The objects, each at the line that makes it the one the
    /// rules after it are about, and the rules that are not about one:
    /// those are a game's own workings. Rules one after another with the
    /// same words are one place.</summary>
    public override List<(int Line, string Text)> Outline(string source)
    {
        var places = new List<(int, string)>();
        var lines = source.Split('\n');
        var last = "";
        for (var i = 0; i < lines.Length; i++)
        {
            if (Topic().Match(lines[i]) is { Success: true } topic)
            {
                places.Add((i, topic.Groups["name"].Value));
                last = "";
            }
            else if (HeadOf(lines[i]) is { } head && !About().IsMatch(head))
            {
                var words = Variable().Replace(head, "$");
                if (words != last) places.Add((i, head));
                last = words;
            }
        }
        return places;
    }

    /// <summary>The head of the rule that starts on a line, or null for a
    /// line that starts none.</summary>
    private static string? HeadOf(string line)
    {
        if (!RuleStart().IsMatch(line)) return null;
        var depth = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\') i++;
            else if (line[i] == '(') depth++;
            else if (line[i] == ')' && --depth == 0) return line[..(i + 1)];
        }
        return line.Trim();
    }

    [GeneratedRegex(@"^\(program entry point\)", RegexOptions.Multiline)]
    private static partial Regex EntryPoint();

    // The text of either goes on over any lines after it that are indented,
    // up to a comment. One that begins with a query is not plain text: the
    // library has "(story title) (fail)".
    [GeneratedRegex(@"^\(story title\)[ \t]*(?![ \t(])(?<text>(?:(?!%%)[^\n]|\n[ \t]+(?=[^\s]))*)", RegexOptions.Multiline)]
    private static partial Regex TitleRule();

    [GeneratedRegex(@"^\(story author\)[ \t]*(?![ \t(])(?<text>(?:(?!%%)[^\n]|\n[ \t]+(?=[^\s]))*)", RegexOptions.Multiline)]
    private static partial Regex AuthorRule();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\\(.)")]
    private static partial Regex Escape();

    [GeneratedRegex(@"[#$@~*|\\(){}\[\]%]")]
    private static partial Regex Special();

    [GeneratedRegex(@"^(?<name>#[^\s()%]+)")]
    private static partial Regex Topic();

    [GeneratedRegex(@"^[~@]?\(")]
    private static partial Regex RuleStart();

    /// <summary>A star is the object the rules are about.</summary>
    [GeneratedRegex(@"(?<=[\s(\[])\*(?=[\s)\]])")]
    private static partial Regex About();

    [GeneratedRegex(@"\$[\w-]*")]
    private static partial Regex Variable();
}
