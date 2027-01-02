using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>A kind of file a game can be exported as: the settings that
/// make it, and its name in Project Settings.</summary>
internal sealed record GameFormat(GameSettings Settings, string Name);

/// <summary>What a new game starts from: its source, and what it is
/// built on, which is chosen once since a game written for one library
/// does not compile on another.</summary>
/// <param name="Name">What it is, in a few words: the list of them is
/// the whole of the dialog that offers them.</param>
internal sealed record GameTemplate(string Name, string Source)
{
    /// <summary>The source with "\n" line endings, as an edit box holds
    /// text: the literal it comes from has whatever endings the checkout
    /// gave the file.</summary>
    public string Source { get; init; } = Source.ReplaceLineEndings("\n");

    /// <summary>The source with no indentation, for an author who has
    /// Autoindent off. It is the same without it, except where a
    /// language gives it a meaning, and then <see cref="Flat"/> is it.</summary>
    public string Unindented => Flat?.ReplaceLineEndings("\n") ?? string.Join('\n', Source.Split('\n').Select(l => l.TrimStart(' ', '\t')));
    public string? Flat { get; init; }

    /// <summary>Inform 7: Basic Inform alone, with no world and no parser.</summary>
    public bool Basic { get; init; }

    /// <summary>TADS 3: what it is built on, and the name of its first
    /// source, which must not be one of the library's own.</summary>
    public TadsLibrary? Tads { get; init; }
    public string File { get; init; } = "main.t";

    /// <summary>Dialog: whether it is built on the standard library.</summary>
    public bool Dialog { get; init; }

    /// <summary>What it is written in, when that is not the language
    /// whose list it is in: an Inform 7 extension.</summary>
    public GameLanguage? Language { get; init; }
}

/// <summary>A language the game creator writes in: where its source is
/// kept, what the parts of it are called, and how its settings are read
/// and written. The editor, the builds, and the console are the same
/// for each.</summary>
internal abstract class GameLanguage
{
    /// <summary>Every one, the first with an argument being the one whose
    /// command it is. CalmDialog only where its compiler is.</summary>
    public static readonly IReadOnlyList<GameLanguage> All = [new Inform7Language(), Inform7ExtensionLanguage.Instance, new Inform6Language(), new Tads3Language(), new DialogLanguage(),
        .. CalmDialogLanguage.IsHere ? [new CalmDialogLanguage()] : Array.Empty<GameLanguage>(), new CalmAdventureLanguage()];

    /// <summary>The language of a project or a source file, or null.</summary>
    public static GameLanguage? Of(string path) => All.FirstOrDefault(l => l.Opens(path));

    public abstract string Name { get; }

    /// <summary>The launch argument that opens the game creator on a new
    /// game in it. Two that share one share an editor too, which goes
    /// from one to the other.</summary>
    public abstract string Argument { get; }

    public string CommandName => $"IDE: {Name}";
    public abstract string CommandDescription { get; }

    /// <summary>What F5, F6, and F7 do, for the source's help.</summary>
    public virtual string BuildHelp =>
        "F5 saves the game, compiles it, and starts it in the console. A new game runs without being saved until you save it yourself. Shift+F5 does the same and then repeats the commands from your last session.\n"
        + "F6 exports a finished game. F7 opens the project's settings.\n";
    public abstract string KeyHelp { get; }
    public abstract string OpenDescription { get; }
    public abstract string SaveAsDescription { get; }
    public abstract string ReplayDescription { get; }
    public abstract string SettingsDescription { get; }
    public abstract string OutlineName { get; }
    public abstract string OutlineDescription { get; }
    public abstract string IndentDescription { get; }

    /// <summary>What finds the names to offer while typing, or null for
    /// a language whose names cannot be had by a quick reading.</summary>
    public virtual Completer? Completer => null;

    /// <summary>What a line may end with when the next belongs to it.</summary>
    public abstract IReadOnlyList<string> Openers { get; }

    /// <summary>Whether a line made here belongs to the one before it.</summary>
    /// <param name="source">The source up to the cursor.</param>
    public virtual bool Begins(string source)
    {
        var line = source[(source.LastIndexOf('\n') + 1)..].TrimEnd();
        return Openers.Any(o => line.EndsWith(o, StringComparison.Ordinal));
    }

    /// <summary>Where the line begins that a line made here goes back in
    /// line with, since what that began is over, or null to stay.</summary>
    /// <param name="source">The source up to the cursor.</param>
    public virtual int? Ended(string source) => null;

    /// <summary>The indentation a new paragraph has.</summary>
    /// <param name="source">The source up to the cursor.</param>
    public virtual string Margin(string source) => "";

    /// <summary>The characters that, first on a line, may end a block.</summary>
    public virtual string Closers => Openers.Contains("{") ? "}" : "";

    /// <summary>Whether a character just typed may put its line in line
    /// with another, which <see cref="Opened"/> then finds.</summary>
    /// <param name="line">The line up to the character, and with it.</param>
    public virtual bool Closes(string line) => line.Trim() is [var only] && Closers.Contains(only);

    /// <summary>Where the line begins that opened what a closer ends, or
    /// null when it ends nothing.</summary>
    /// <param name="source">The source up to the closer, and with it.</param>
    public virtual int? Opened(string source)
    {
        var code = Code(source);
        if (!code.EndsWith('}')) return null;
        var depth = 0;
        for (var i = code.Length - 1; i >= 0; i--)
        {
            if (code[i] == '}') depth++;
            else if (code[i] == '{' && --depth == 0) return code.LastIndexOf('\n', i) + 1;
        }
        return null;
    }

    /// <summary>The source with its comments and strings blanked, each
    /// character in its place, so that no brace in one is counted.</summary>
    protected virtual string Code(string source) => NotCode is not { } text ? source
        : text.Replace(source, m => string.Concat(m.Value.Select(c => c == '\n' ? '\n' : ' ')));

    /// <summary>A comment or a string, ended or not.</summary>
    protected virtual Regex? NotCode => null;

    /// <summary>Whether a tab here separates the columns of a table.</summary>
    /// <param name="lines">The line and those above it, nearest first.</param>
    public virtual bool InTable(IEnumerable<string> lines) => false;

    /// <summary>What a new game may start from, the usual first.</summary>
    public abstract IReadOnlyList<GameTemplate> Templates { get; }

    /// <summary>What a new game starts with, told nothing else.</summary>
    public string NewSource => Templates[0].Source;

    // ── On disk ──

    /// <summary>A project's extension, dot and all.</summary>
    public abstract string Extension { get; }

    /// <summary>Whether a project is a folder rather than a file.</summary>
    public abstract bool IsFolder { get; }

    public abstract bool Opens(string path);

    /// <summary>Whether the project is a file that names the sources
    /// (<see cref="ListingLanguage"/>), and not the main one of them
    /// (<see cref="IncludingLanguage"/>). The settings are read from its
    /// text then, and from the main source's otherwise.</summary>
    public virtual bool HasProjectFile => false;

    /// <summary>What a game's own files may end in, the usual for a new
    /// one first.</summary>
    public virtual IReadOnlyList<string> FileExtensions => [];

    /// <summary>The files of a game that may have several.</summary>
    /// <param name="text">The project's, whichever file that is.</param>
    /// <param name="open">The text of a file as it is in the editor, or
    /// null for one to be read from disk.</param>
    /// <param name="library">Fetches <see cref="Library"/>'s folder, or
    /// null.</param>
    public virtual GameContents Survey(string project, string text, Func<string, string?> open, Func<string?> library) => new([project], []);

    /// <summary>The main source of a project: itself, unless that is a
    /// folder.</summary>
    public virtual string MainOf(string project) => project;

    /// <summary>What a game's file is called in the list of them: where
    /// it is from the project's folder.</summary>
    public virtual string FileName(string project, string path) => Path.GetRelativePath(Path.GetDirectoryName(project)!, path);

    /// <summary>Where the file of that name is in a project, or null for
    /// one that is outside it.</summary>
    public virtual string? FilePath(string project, string name) =>
        name.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(name) ? null : Path.Combine(Path.GetDirectoryName(project)!, name);

    /// <summary>Where a project saved by this name goes.</summary>
    public virtual string Place(string path) => path;

    /// <summary>What the game at a project is called.</summary>
    public virtual string NameOf(string project) => InformProject.NameOf(project);

    /// <summary>The file name of the project of a game of this name.</summary>
    public virtual string ProjectFile(string name) => name + Extension;

    /// <summary>What to open the game by from the recent files: its
    /// project, unless that is a kind of file other programs have.</summary>
    public virtual string OpenedBy(string project) => project;

    /// <summary>What a file added to a game starts with, given the
    /// game's first, or in Inform 7 the text of them all.</summary>
    public virtual string NewFile(string path, string first) => "";

    /// <summary>The project a path is, or is the source of. Null for a
    /// source that is in none.</summary>
    public abstract string? Locate(string path);

    public abstract string Read(string path);
    public abstract void Write(string project, string source);

    /// <summary>Bring along what belongs with a project that was saved
    /// under another name.</summary>
    public virtual void Moved(string from, string to) { }

    /// <summary>Bring along what makes a game the same one when it is
    /// first saved, from the draft it was compiled in until then.</summary>
    public virtual void Named(string draft, string project) { }

    /// <summary>Where its builds are written.</summary>
    public abstract string BuildFolder(string project, string data);

    /// <summary>A folder of the language's standard library to read,
    /// made in the data folder, or null for one that offers none.
    /// Throws when it could not be made.</summary>
    public virtual string? Library(string data, IntficSettings settings) => null;

    /// <summary>Whether a game can be told to use a library of the
    /// author's, which <see cref="Own"/> then finds.</summary>
    public virtual bool HasOwnLibrary => false;

    /// <summary>The library of the author's that a game uses.</summary>
    /// <param name="text">The project's, whichever file that is.</param>
    public virtual OwnLibrary Own(string project, string text) => new([], []);

    // ── Settings ──

    public abstract GameSettings Settings(string? project, string source);

    /// <summary>The source with its settings changed, writing any that
    /// are kept beside it.</summary>
    public abstract string Change(string? project, string source, GameSettings settings);

    /// <summary>The kinds of file a source can be made into.</summary>
    public abstract IReadOnlyList<GameFormat> Formats(GameSettings now, string source);
    public abstract string FormatDescription { get; }
    public abstract bool HasFixedRandom { get; }

    /// <summary>Whether the language has commands for testing, which an
    /// export may keep.</summary>
    public virtual bool HasTestingCommands => true;
    public abstract string TestingDescription { get; }

    /// <summary>The title, and the line that goes with it: the author,
    /// or the headline. Blank when the source does not give them.</summary>
    public abstract (string Title, string Second) Details(string source);
    public virtual bool NeedsTitle => true;

    /// <summary>Why a title and the line with it can't be used, or null
    /// when they can.</summary>
    public virtual string? Refusal(string title, string second) => title.Length == 0 && NeedsTitle ? "Enter a title." : null;
    public abstract string SecondName { get; }
    public virtual string SecondDescription => "";
    public abstract string ChangeDetails(string source, string title, string second);

    /// <summary>The places worth going to, each with its line from 0.</summary>
    public abstract List<(int Line, string Text)> Outline(string source);
}

/// <summary>Inform 7: a game is a project folder with its story in it,
/// and in the materials folder beside that, any files that headings of
/// the story name, and extensions of the game's own.</summary>
internal partial class Inform7Language : IncludingLanguage
{
    public override Completer Completer { get; } = new InformCompleter();

    // ── Files ──

    private const string Story = "story.ni";

    /// <summary>A part of the story in a file of its own, named by a
    /// heading: Chapter 1 - The Kitchen (see "kitchen.i7").</summary>
    private const string Part = ".i7";

    public override IReadOnlyList<string> FileExtensions => [Part, InformExtension.Extension];

    private static bool IsPart(string path) => Path.GetExtension(path).Equals(Part, StringComparison.OrdinalIgnoreCase);

    private static string PartsOf(string project) => Path.Combine(InformProject.Materials(project), "Source");
    private static string ExtensionsOf(string project) => Path.Combine(InformProject.Materials(project), "Extensions");

    public override string MainOf(string project) => InformProject.IsProject(project) ? InformProject.SourceOf(project) : project;

    /// <summary>A part by its file, and an extension as a story includes
    /// it, "Lamps by Viv". One anywhere else is by where it is in the
    /// materials.</summary>
    public override string FileName(string project, string path)
    {
        if (!InformProject.IsProject(project)) return base.FileName(project, path);
        if (path.Equals(InformProject.SourceOf(project), StringComparison.OrdinalIgnoreCase)) return Story;
        if (IsPart(path) && PartsOf(project).Equals(Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase)) return Path.GetFileName(path);
        return InformExtension.IsSource(path) && Path.GetDirectoryName(path) is { } author && ExtensionsOf(project).Equals(Path.GetDirectoryName(author), StringComparison.OrdinalIgnoreCase)
            ? $"{Path.GetFileNameWithoutExtension(path)} by {Path.GetFileName(author)}" : Path.GetRelativePath(InformProject.Materials(project), path);
    }

    public override string? FilePath(string project, string name)
    {
        if (!InformProject.IsProject(project)) return base.FilePath(project, name);
        if (name == Story) return InformProject.SourceOf(project);
        if (name.Contains('\\')) return Path.Combine(InformProject.Materials(project), name);
        return !IsPart(name) && name.LastIndexOf(" by ", StringComparison.Ordinal) is > 0 and var by
            ? Path.Combine(ExtensionsOf(project), name[(by + 4)..], name[..by] + InformExtension.Extension) : Path.Combine(PartsOf(project), name);
    }

    protected override string From(string project, string file) => PartsOf(project);

    /// <summary>An extension may have its version in its name, or be a
    /// folder.</summary>
    protected override string? Resolve(string project, string file, string name)
    {
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || FilePath(project, name) is not { } path) return null;
        if (!InformExtension.IsSource(path) || File.Exists(path) || Path.GetDirectoryName(path) is not { } author || !Directory.Exists(author)) return path;
        var title = Path.GetFileNameWithoutExtension(path);
        return Directory.EnumerateFiles(author, $"{title}-v*{InformExtension.Extension}").Where(InformExtension.IsSource).Order(StringComparer.OrdinalIgnoreCase).LastOrDefault()
            ?? Directory.EnumerateDirectories(author, $"{title}-v*.i7xd").Order(StringComparer.OrdinalIgnoreCase)
                .Select(f => Path.Combine(f, "Source", title + InformExtension.Extension)).LastOrDefault(File.Exists) ?? path;
    }

    /// <summary>The parts and the extensions a source names. An extension
    /// that is not the game's own is the library's, or installed.</summary>
    protected override IEnumerable<Inclusion> Inclusions(string text)
    {
        text = InformExtension.WithoutDocumentation(text);
        return PartHeading().Matches(text).Select(m => new Inclusion(m.Groups["name"].Value, m.Index, m.Index + m.Length))
            .Concat(IncludeSentence().Matches(text).Where(m => m.Groups["title"].Success)
                .Select(m => new Inclusion($"{m.Groups["title"].Value} by {m.Groups["author"].Value}", m.Index, m.Index + m.Length)))
            .OrderBy(i => i.Start);
    }

    /// <summary>Only a part is ours to make: an extension that isn't
    /// there may be installed.</summary>
    protected override bool CanMake(string project, string path) => IsPart(path);
    protected override IReadOnlyList<string> LibrariesOf(string project, string main, Func<string?> library) => [];

    /// <summary>What a file of the game starts with: for a part, the
    /// heading that the story has for it, or is to have.</summary>
    public override string NewFile(string path, string first)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (InformExtension.IsSource(path)) return $"Version 1 of {name} by {Path.GetFileName(Path.GetDirectoryName(path))} begins here.\n\n\n\n{name} ends here.\n";
        var named = PartHeading().Matches(first).FirstOrDefault(m => m.Groups["name"].Value.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
        return (named?.Groups["heading"].Value.Trim() ?? $"{LevelFor(first)} - {char.ToUpperInvariant(name[0])}{name[1..]}") + "\n\n";
    }

    private static readonly string[] Levels = ["Volume", "Book", "Part", "Chapter", "Section"];

    /// <summary>The level of heading a new part gets: that of the last
    /// one, or the highest in the story. A part can only have lower ones
    /// in it, so with neither to go by, it is one with room.</summary>
    private static string LevelFor(string story)
    {
        static string? LevelOf(string heading) => Levels.FirstOrDefault(l => heading.TrimStart().StartsWith(l, StringComparison.OrdinalIgnoreCase));
        return PartHeading().Matches(story).Select(m => LevelOf(m.Value)).LastOrDefault()
            ?? InformProject.Headings(story).Select(h => LevelOf(h.Text)).OfType<string>().MinBy(l => Array.IndexOf(Levels, l)) ?? "Part";
    }

    public override string With(string main, string name) => With(main, name, NewFile(name, main));

    /// <summary>A part at the end, under the heading its file has; an
    /// extension after the last that is included, or the title.</summary>
    public override string With(string main, string name, string text)
    {
        if (IsPart(name)) return $"{main.TrimEnd()}\n\n{HeadingOf(text)} (see \"{name}\")\n";
        var (title, author) = InformExtension.TitleOf(text);
        var line = $"Include {title} by {author}.";
        var at = Inclusions(main).LastOrDefault(i => !IsPart(i.Name))?.End ?? InformProject.TitleOf(main).Length;
        return at == 0 ? $"{line}\n\n{main}" : $"{main[..at]}\n\n{line}{main[at..]}";
    }

    /// <summary>The heading a part starts with, or null.</summary>
    private static string? HeadingOf(string text) =>
        text.TrimStart().Split('\n')[0].Trim() is var line && InformProject.Headings(line).Count == 1 ? line : null;

    /// <summary>Where a new file asked for by a name goes, or why it
    /// can't be made.</summary>
    public static (string? Path, string? Refusal) PlaceNew(string project, string typed, string story)
    {
        if (!InformExtension.IsSource(typed)) return (Path.Combine(PartsOf(project), IsPart(typed) ? typed : typed + Part), null);
        var name = Path.GetFileNameWithoutExtension(typed);
        var by = name.LastIndexOf(" by ", StringComparison.OrdinalIgnoreCase);
        var (title, author) = by > 0 ? (name[..by].Trim(), name[(by + 4)..].Trim()) : (name.Trim(), InformProject.TitleOf(story).Author);
        if (author.Length == 0) return (null, "Type the author as well, such as Lamps by Viv.i7x.");
        return Inform7ExtensionLanguage.Instance.Refusal(title, author) is { } refusal ? (null, refusal)
            : (Path.Combine(ExtensionsOf(project), author, title + InformExtension.Extension), null);
    }

    /// <summary>Copy a file from anywhere to where the game can have it.
    /// Gives where it is then, or why it can't be used.</summary>
    public (string? Path, string? Refusal) BringIn(string project, string path)
    {
        path = Path.GetFullPath(path);
        if (path.StartsWith(PartsOf(project) + "\\", StringComparison.OrdinalIgnoreCase) || path.StartsWith(ExtensionsOf(project) + "\\", StringComparison.OrdinalIgnoreCase))
            return Usable(path) is { } why ? (null, why) : (path, null);
        if (Usable(path) is { } refusal) return (null, refusal);
        var text = Read(path);
        var materials = InformProject.Materials(project);
        var target = IsPart(path) ? Path.Combine(PartsOf(project), Path.GetFileName(path)) : InformExtension.PlaceIn(materials, path, text);
        if (Directory.Exists(target) || (File.Exists(target) && Read(target) != text)) return (null, $"This game already has a different {FileName(project, target)}.");
        if (!IsPart(path)) return (InformExtension.CopyTo(materials, path, text), null);
        Directory.CreateDirectory(PartsOf(project));
        File.Copy(path, target, overwrite: true);
        return (target, null);
    }

    private string? Usable(string path) => IsPart(path)
        ? HeadingOf(Read(path)) is null ? $"{Path.GetFileName(path)} has to start with a heading, such as Part - Kitchen." : null
        : InformExtension.TitleOf(Read(path)).Title.Length == 0 ? $"{Path.GetFileName(path)} has to start with a line such as: Version 1 of Lamps by Viv begins here." : null;

    [GeneratedRegex("""^(?<heading>[ \t]*(?:volume|book|part|chapter|section)\b[^\n]*?)[ \t]*(?:-[ \t]*)?\(?[ \t]*\bsee[ \t]+"?(?<name>[^"\n()\\/:*?<>|]+\.i7)"?[ \t]*\)?[ \t]*$""", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex PartHeading();

    /// <summary>A sentence that includes an extension, or what might have
    /// one in it that is not one: a comment, text, or Inform 6.</summary>
    [GeneratedRegex("""\[[^\]]*\]|"[^"]*"|\(-.*?-\)|(?<!\w)Include\s+(?:version\s+\S+\s+of\s+)?(?<title>[^\n."()]+?)\s+by\s+(?<author>[^\n"]+?)[ \t]*[.;](?=\s|\z)""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex IncludeSentence();

    public override string Name => "Inform 7";
    public override string Argument => "ide:inform7";
    public override string CommandDescription =>
        "Write your own interactive fiction in Inform 7, which reads much like plain English. You get an editor for your source text, and the console beside it plays the game each time you press F5. Start from a template: the Standard Rules, Basic Inform alone, or an extension for other games to use.";
    public override string KeyHelp =>
        "Control+N adds a new file to the game, with a heading for it at the end of your story. You can also write a heading such as Part - Kitchen (see \"kitchen.i7\"), and the file is made when you save. A name that ends in .i7x makes an extension for this game alone. Control+Page Down and Control+Page Up move to the next and previous file, and Shift+Tab goes to the list of files.\n"
        + IndentHelp;
    protected static string IndentHelp =>
        "Inform uses tabs to show what belongs to a rule. Enter keeps the current indentation, and adds a tab after a colon, unless you turn that off in Settings. "
        + "Control with the right and left brackets adds or removes a tab.\nControl+J lists the headings, to jump to one.";
    public override string OpenDescription =>
        "Open another project in place of this one. Choose the project's folder, which ends in .inform, or the story.ni file inside it. For an extension, choose its file, which ends in .i7x. A game in another language opens in a new Intfic window.";
    public override string SaveAsDescription =>
        "Save a copy of this project under another name, with its pictures, sounds, and extensions, and work on the copy from now on. An extension is saved as a single file.";
    public override string ReplayDescription =>
        "Save, compile, and start your game, then repeat every command from your last session to bring you back to where you were. "
        + "If your game uses chance, turn on fixed random numbers in Project Settings so that it plays out the same way.";
    public override string SettingsDescription =>
        "Change the title and author, choose the kind of file Export creates, and set how your game behaves while you test it. An extension only has a title and an author.";
    public override string OutlineName => "Headings";
    public override string OutlineDescription =>
        "List the volumes, books, parts, chapters, and sections in your source text, and go to the one you choose";
    public override string IndentDescription =>
        "Add a tab to the start of this line, or of every selected line. Inform uses tabs to show which lines belong to a rule.";
    public override IReadOnlyList<string> Openers => [":"];

    /// <summary>In a paragraph that begins "Table of", which in an
    /// extension's example is indented.</summary>
    public override bool InTable(IEnumerable<string> lines) =>
        lines.TakeWhile(l => !string.IsNullOrWhiteSpace(l)).LastOrDefault()?.TrimStart('\t').StartsWith("Table ", StringComparison.OrdinalIgnoreCase) == true;
    public override IReadOnlyList<GameTemplate> Templates => Offered;

    // Not each instance's own: an extension's language is one of these.
    private static readonly IReadOnlyList<GameTemplate> Offered =
    [
        new("Standard Rules", InformProject.NewSource),
        new("Basic Inform alone, guess the number", GuessTheNumber + Indented) { Basic = true, Flat = GuessTheNumberFlat },
        Inform7ExtensionLanguage.Instance.Templates[0] with { Language = Inform7ExtensionLanguage.Instance },
    ];

    private static string GuessTheNumberFlat => new GameTemplate("", GuessTheNumber).Unindented + Flat;

    /// <summary>Basic Inform cannot read a line, so the template shows
    /// the way to say what it lacks in Inform 6.</summary>
    private const string GuessTheNumber = """
        "Untitled"

        To decide what number is a typed number: (- ReadTypedNumber() -).

        Include (-
        [ ReadTypedNumber n i c len;
        	#Ifdef TARGET_ZCODE;
        	buffer->0 = INPUT_BUFFER_LEN;
        	VM_ReadKeyboard(buffer, 0);
        	len = buffer->1;
        	#Ifnot;
        	VM_ReadKeyboard(buffer, 0);
        	len = buffer-->0;
        	#Endif;
        	n = -1;
        	for (i = 0 : i < len : i++) {
        		#Ifdef TARGET_ZCODE;
        		c = buffer->(i + 2);
        		#Ifnot;
        		c = buffer-->(i + 1);
        		#Endif;
        		if (c >= '0' && c <= '9') {
        			if (n < 0) n = 0;
        			n = n * 10 + c - '0';
        		}
        		else if (c ~= ' ') return -1;
        	}
        	return n;
        ];
        -).


        """;

    private const string Indented = """
        To begin:
        	let the secret be a random number between 1 and 100;
        	let the guesses be 0;
        	say "I'm thinking of a number between 1 and 100.";
        	while true is true:
        		say "[line break]Your guess? ";
        		let the guess be a typed number;
        		if the guess is -1:
        			say "That isn't a number.";
        		otherwise:
        			increment the guesses;
        			if the guess is less than the secret:
        				say "Higher.";
        			otherwise if the guess is greater than the secret:
        				say "Lower.";
        			otherwise:
        				say "That's it, in [guesses] guess[if guesses is not 1]es[end if].";
        				stop;

        """;

    /// <summary>The same in Inform's other way of writing a block, which
    /// is not by its tabs.</summary>
    private const string Flat = """
        To begin:
        let the secret be a random number between 1 and 100;
        let the guesses be 0;
        say "I'm thinking of a number between 1 and 100.";
        while true is true begin;
        say "[line break]Your guess? ";
        let the guess be a typed number;
        if the guess is -1 begin;
        say "That isn't a number.";
        otherwise;
        increment the guesses;
        if the guess is less than the secret begin;
        say "Higher.";
        otherwise if the guess is greater than the secret;
        say "Lower.";
        otherwise;
        say "That's it, in [guesses] guess[if guesses is not 1]es[end if].";
        stop;
        end if;
        end if;
        end while;

        """;

    public override string Extension => InformProject.Extension;
    public override bool IsFolder => true;
    public override bool Opens(string path) => InformProject.IsProject(path) || InformProject.IsSource(path) || IsPart(path);
    public override string? Locate(string path) => IsPart(path) ? InformProject.WithMaterial(path) : InformProject.Locate(path);

    /// <summary>Old extensions may be in Latin-1. Inform wants UTF-8, so
    /// that is what they are saved in.</summary>
    public override string Read(string path) => Inform6Language.Text(File.ReadAllBytes(MainOf(path)));

    public override void Write(string project, string source)
    {
        if (InformProject.IsProject(project) || InformProject.IsSource(project)) InformProject.Write(InformProject.Locate(project) ?? project, source);
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(project)!);
            InformProject.Replace(project, source);
        }
    }
    public override void Moved(string from, string to) => InformProject.CopyMaterials(from, to);
    public override void Named(string draft, string project) => InformProject.CopyId(draft, project);
    public override string BuildFolder(string project, string data) => Path.Combine(project, "Build");

    public override GameSettings Settings(string? project, string source) => project is null ? new() : InformProject.ReadSettings(project);

    public override string Change(string? project, string source, GameSettings settings)
    {
        if (project is not null) InformProject.WriteSettings(project, settings);
        return source;
    }

    public override IReadOnlyList<GameFormat> Formats(GameSettings now, string source) =>
    [
        new(new() { Glulx = true, Blorb = true }, "Glulx with cover and details, .gblorb"),
        new(new() { Glulx = true, Blorb = false }, "Glulx, .ulx"),
        new(new() { Glulx = false, Blorb = true }, "Z-machine with cover and details, .zblorb"),
        new(new() { Glulx = false, Blorb = false }, "Z-machine, .z8"),
        new(new() { Glulx = true, Blorb = true, Web = true }, "Web page that plays the game, .html"),
    ];

    public override string FormatDescription =>
        "The kind of file Export creates. Glulx has room for a game of any size. The Z-machine plays on older interpreters, but only holds smaller games. "
        + "A web page is Glulx too, with a player in the same file, so anyone can play it in a browser. Your game is tested in the same one it is exported for.";
    public override bool HasFixedRandom => true;
    public override string TestingDescription =>
        "Keep commands such as showme, purloin, and test in the files you export. They are always available when you run the game here.";

    public override (string Title, string Second) Details(string source)
    {
        var (title, author, _) = InformProject.TitleOf(source);
        return (title, author);
    }

    public override string SecondName => "Author";

    /// <summary>The title is the source's own first line.</summary>
    public override string ChangeDetails(string source, string title, string second)
    {
        var length = InformProject.TitleOf(source).Length;
        return InformProject.TitleText(title, second) + (length == 0 ? "\n\n" : "") + source[length..];
    }

    public override List<(int Line, string Text)> Outline(string source) => InformProject.Headings(source);
}

/// <summary>Inform 6: a game is one .inf file, with any files of its
/// own that it includes beside it, and its settings are in its text.
/// The compiler reads "!%" lines at the top as switches, over any it
/// was run with, so a source compiles the same here as anywhere.</summary>
internal sealed partial class Inform6Language : IncludingLanguage
{
    // ── Files ──

    public override IReadOnlyList<string> FileExtensions => [".h", ".inf"];

    /// <summary>Every name is from the main file's folder, wherever the
    /// file with the line is, and "&gt;" before one says only that. Without
    /// an extension that one is an ".inf", and any other an ".h".</summary>
    protected override string From(string project, string file) => Path.GetDirectoryName(project)!;

    protected override IEnumerable<Inclusion> Inclusions(string text)
    {
        foreach (Match match in IncludeDirective().Matches(text))
        {
            if (match.Groups["name"] is not { Success: true, Value: var name }) continue;
            var here = name.StartsWith('>');
            if (here) name = name[1..];
            if (name.Equals("language__", StringComparison.OrdinalIgnoreCase)) name = "english";
            if (name.Length > 0) yield return new(Path.HasExtension(name) ? name : name + (here ? ".inf" : ".h"), match.Index, match.Index + match.Length);
        }
    }

    protected override IReadOnlyList<string> LibrariesOf(string project, string main, Func<string?> library) => IncludePath(main, Path.GetDirectoryName(project));

    /// <summary>The folders the compiler looks for an included file in:
    /// the source's and our library, with what the source's header does
    /// to that. "+include_path=" gives others in their place, and
    /// "++include_path=" puts others before them.</summary>
    /// <param name="folder">The source's, or null when it has none yet,
    /// and then only a path in full can be told.</param>
    internal static List<string> IncludePath(string source, string? folder)
    {
        List<string> names = ["", GameCompiler.Library6For(source)];
        foreach (var (line, _) in Header(source).Lines)
            if (PathOf(line) is var (more, paths)) names = more ? [.. paths, .. names] : [.. paths];
        return [.. names.Where(n => folder is not null || Path.IsPathRooted(n)).Select(n => GameFiles.Placed(folder ?? "", n)).OfType<string>()
            .Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>What a header line does to the include path, if anything:
    /// whether it adds to it, and the folders. A setting may be in
    /// quotation marks, or part of one.</summary>
    private static (bool More, string[] Paths)? PathOf(string line)
    {
        var word = HeaderWord().Match(line).Groups["word"].Value.Replace("\"", "").TrimEnd(';');
        if (!word.StartsWith('+')) return null;
        var more = word.StartsWith("++", StringComparison.Ordinal);
        word = word[(more ? 2 : 1)..];
        if (word.IndexOf('=') is >= 0 and var equals)
        {
            if (!word[..equals].Equals("include_path", StringComparison.OrdinalIgnoreCase)) return null;
            word = word[(equals + 1)..];
        }
        return (more, word.Split(','));
    }

    public override bool HasOwnLibrary => true;

    public override OwnLibrary Own(string project, string text)
    {
        var home = Path.GetDirectoryName(project)!;
        var folders = IncludePath(text, home).Where(f => !f.Equals(home, StringComparison.OrdinalIgnoreCase) && !GameCompiler.IsOurs6(f) && Directory.Exists(f)).ToList();
        return new([.. folders.SelectMany(f => Directory.EnumerateFiles(f)).Where(f => FileExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))], folders);
    }

    /// <summary>A library kept outside the folder it leaves is named in
    /// full.</summary>
    public override string Moved(string from, string to, string main)
    {
        var folder = Path.GetDirectoryName(from)!;
        if (folder.Equals(Path.GetDirectoryName(to), StringComparison.OrdinalIgnoreCase)) return main;
        var (lines, end) = Header(main);
        var header = new StringBuilder();
        foreach (var (line, _) in lines)
        {
            if (PathOf(line) is var (more, paths) && paths.Any(p => p.StartsWith("..", StringComparison.Ordinal)))
                header.Append($"!% \"{(more ? "++" : "+")}include_path={string.Join(',', paths.Select(p => p.StartsWith("..", StringComparison.Ordinal) ? Path.GetFullPath(Path.Combine(folder, p)) : p))}\"\n");
            else header.Append(line).Append('\n');
        }
        return lines.Count == 0 ? main : header + main[end..];
    }

    /// <summary>After the library and the rest, but before its grammar,
    /// which has to come last; and in no part of the source that is only
    /// compiled on a condition.</summary>
    public override string With(string main, string name)
    {
        var line = $"Include \"{(name.EndsWith(".h", StringComparison.OrdinalIgnoreCase) ? name[..^2] : name)}\";\n";
        bool IsGrammar(Inclusion i) => Path.GetFileNameWithoutExtension(i.Name).Equals("grammar", StringComparison.OrdinalIgnoreCase);
        bool IsAlways(Inclusion i) => Condition().Matches(main[..i.Start]).Sum(m => m.Value.Contains("end", StringComparison.OrdinalIgnoreCase) ? -1 : 1) <= 0;
        var all = Inclusions(main).Where(IsAlways).ToList();
        int at;
        if (all.LastOrDefault(i => !IsGrammar(i)) is { } last) at = main.IndexOf('\n', last.End) is >= 0 and var end ? end + 1 : main.Length;
        else if (all.FirstOrDefault() is { } grammar) at = main.LastIndexOf('\n', Math.Max(0, grammar.Start - 1)) + 1;
        else at = main.Length;
        return $"{main[..at]}{(at > 0 && main[at - 1] != '\n' ? "\n" : "")}{line}{main[at..]}";
    }

    /// <summary>An Include, or what might have one in it that is not one:
    /// a comment, a string, or a character.</summary>
    [GeneratedRegex("""![^\n]*|'''|'[^'\n]+'|(?<![\w$#])(?:#[ \t]*)?Include\s*"(?<name>[^"\n]*)"(?:\s*;)?|"[^"]*["]""", RegexOptions.IgnoreCase)]
    private static partial Regex IncludeDirective();

    [GeneratedRegex(@"^[ \t]*#?[ \t]*(?:If(?:def|ndef|true|false|v3|v5)|Endif)\b", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Condition();

    public override string Name => "Inform 6";
    public override string Argument => "ide:inform6";
    public override string CommandDescription =>
        "Write your own interactive fiction in Inform 6, a programming language made for text adventures. You get an editor for your game's source code, and the console beside it plays the game each time you press F5. A new game starts from a template: the standard library, PunyInform, or no library at all.";
    public override string KeyHelp =>
        "Control+N adds a new file to the game. You can also write an Include line, and the file is made when you save. Control+Page Down and Control+Page Up move to the next and previous file, and Shift+Tab goes to the list of files.\n"
        + "Enter keeps the current indentation, and adds to it after the first line of an object or routine, after with, after an action's name and colon, and after an opening brace. A closing brace or bracket at the start of a line takes it back, as do has and the semicolon that ends an object. You can turn all of that off in Settings. "
        + "Control with the right and left brackets adds or removes a tab.\nControl+J lists the objects and routines in this file, to jump to one. "
        + "Shift+Space lists the names you can use where the cursor is, starting from what you have typed of one.\n"
        + "To use a library of your own, put its folder in your game's folder and name it at the very top of the main file, in a line such as !% ++include_path=mylib. Open Library File, in the command palette, opens any of its files.";
    public override Completer Completer { get; } = new Inform6Completer();
    public override string OpenDescription =>
        "Open another game in place of this one. Choose its source file, which ends in .inf. A game in another language opens in a new Intfic window.";
    public override string SaveAsDescription =>
        "Save your source code under another name, and work on the new file from now on. If you save it to another folder, the files it includes are copied there too, with its library if that is in the game's folder.";
    public override string ReplayDescription =>
        "Save, compile, and start your game, then repeat every command from your last session to bring you back to where you were. "
        + "If your game uses chance, type random as your first command so that it plays out the same way.";
    public override string SettingsDescription =>
        "Change the title and headline, and choose the kind of file Export creates. These are all kept in your source code.";
    public override string OutlineName => "Objects and Routines";
    public override string OutlineDescription => "List the objects, classes, and routines in your source code, and go to the one you choose";
    public override string IndentDescription => "Add a tab to the start of this line, or of every selected line";
    public override IReadOnlyList<string> Openers => ["{"];
    protected override Regex NotCode => TextOrComment();

    [GeneratedRegex("""![^\n]*|"[^"]*"?|'[^'\n]*'""")]
    private static partial Regex TextOrComment();

    // ── Indentation ──
    // A directive's first line, "with", and what a bracket or a label
    // opens each have the lines after them a step in.

    public override string Closers => "}]";

    public override bool Closes(string line) => base.Closes(line) || line.EndsWith(':') || ClauseTyped().IsMatch(line);

    /// <summary>Where the brackets still open at the end of some code
    /// are, where the directive it ends in begins (or its end, between
    /// two), and its lines, each with the bracket it is in, or -1.</summary>
    private static (List<int> Open, int Directive, List<(int Start, int In)> Lines) Scan(string code)
    {
        var open = new List<int>();
        var lines = new List<(int, int)>();
        var directive = 0;
        for (var i = 0; i < code.Length; i++)
        {
            if (i == 0 || code[i - 1] == '\n')
            {
                // These are never inside anything, so that a bracket
                // left open does not spoil the rest of the file.
                if (Margin().IsMatch(code, i)) { open.Clear(); directive = i; }
                lines.Add((i, open.Count == 0 ? -1 : open[^1]));
            }
            if (code[i] is '[' or '{') open.Add(i);
            else if (code[i] is ']' or '}') { if (open.Count > 0) open.RemoveAt(open.Count - 1); }
            else if (code[i] == ';' && open.Count == 0) directive = i + 1;
        }
        while (directive < code.Length && char.IsWhiteSpace(code[directive])) directive++;
        return (open, directive, lines);
    }

    private static int LineOf(string code, int at) => at == 0 ? 0 : code.LastIndexOf('\n', at - 1) + 1;

    public override bool Begins(string source)
    {
        var code = Code(source);
        var start = LineOf(code, code.Length);
        code = code.TrimEnd();
        if (code.Length <= start) return false;
        var (open, directive, _) = Scan(code);
        if (open.Count > 0) return open[^1] >= start || Label().Match(code[start..]) is { Success: true } label && start + label.Length == code.Length;
        if (directive >= code.Length) return false;
        if (directive >= start) return true;
        // The end of a routine is the end of the line it began on.
        if (code[start..].TrimStart()[0] == ']' && Scan(code[..code.IndexOf(']', start)]).Open is [.., var from]) start = LineOf(code, from);
        return With().IsMatch(code[start..]);
    }

    /// <summary>A semicolon outside any routine ends a directive.</summary>
    public override int? Ended(string source)
    {
        var code = Code(source);
        var start = LineOf(code, code.Length);
        code = code.TrimEnd();
        if (code.Length <= start || code[^1] != ';') return null;
        var (open, directive, _) = Scan(code[..^1]);
        return open.Count == 0 ? LineOf(code, directive) : null;
    }

    /// <summary>A bracket goes with the one it closes, a label with the
    /// one before it in its block, and "has" and its like with the one
    /// before it in its object.</summary>
    public override int? Opened(string source)
    {
        var code = Code(source);
        if (code.Length == 0) return null;
        var start = LineOf(code, code.Length);
        var (open, directive, lines) = Scan(code[..^1]);
        var last = code[^1];
        if (last is ']' or '}') return open.Count > 0 && code[open[^1]] == (last == ']' ? '[' : '{') ? LineOf(code, open[^1]) : null;
        var before = lines.Where(l => l.Start < start && l.In == (open.Count == 0 ? -1 : open[^1]));
        if (last == ':' && open.Count > 0 && Label().IsMatch(code[start..])) before = before.Where(l => Label().IsMatch(LineAt(l.Start)));
        else if (last == ' ' && open.Count == 0 && ClauseTyped().IsMatch(code[start..])) before = before.Where(l => l.Start > directive && Clause().IsMatch(LineAt(l.Start)));
        else return null;
        return before.Select(l => (int?)l.Start).LastOrDefault();

        string LineAt(int at) => code[at..(code.IndexOf('\n', at) is >= 0 and var end ? end : code.Length)];
    }

    [GeneratedRegex(@"\G(?:\[[ \t]*\w|(?:Object|Class|Nearby)\b)")]
    private static partial Regex Margin();

    /// <summary>An action, or a value in a switch; a character of it is
    /// blanked.</summary>
    [GeneratedRegex(@"^[\w \t,#$-]*:")]
    private static partial Regex Label();

    [GeneratedRegex(@"^[ \t]*(?:with|private)\b", RegexOptions.IgnoreCase)]
    private static partial Regex With();

    [GeneratedRegex(@"^[ \t]*(?:with|private|has|class)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Clause();

    [GeneratedRegex(@"^[ \t]*(?:with|private|has|class) \z", RegexOptions.IgnoreCase)]
    private static partial Regex ClauseTyped();

    public override IReadOnlyList<GameTemplate> Templates { get; } =
    [
        new("Standard library", Standard),
        new("PunyInform, a smaller library for the Z-machine", Puny),
        new("No library, guess the number", GuessTheNumber),
    ];

    private const string Standard =
        "!% -v8\n"
        + "Constant Story \"Untitled\";\n"
        + "Constant Headline \"^An Interactive Fiction^\";\n\n"
        + "Include \"Parser\";\n"
        + "Include \"VerbLib\";\n\n"
        + "Object Example_Location \"Example Location\"\n"
        + "\twith description \"An empty room.\",\n"
        + "\thas light;\n\n"
        + "[ Initialise;\n"
        + "\tlocation = Example_Location;\n"
        + "];\n\n"
        + "Include \"Grammar\";\n";

    /// <summary>As PunyInform's own minimal game has it.</summary>
    private const string Puny = """
        !% -v5
        !% $OMIT_UNUSED_ROUTINES=1
        !% $ZCODE_LESS_DICT_DATA=1
        Constant Story "Untitled";
        Constant Headline "^An Interactive Fiction^";

        Constant INITIAL_LOCATION_VALUE = Example_Location;

        Include "globals.h";
        Include "puny.h";

        Object Example_Location "Example Location"
        	with description "An empty room.",
        	has light;

        [ Initialise;
        ];

        """;

    private const string GuessTheNumber = """
        !% -v5
        Constant Story "Untitled";
        Constant Headline "^An Interactive Fiction^";

        Constant LINE_LENGTH = 80;
        Array typed -> LINE_LENGTH + 2;

        [ ReadNumber i c n;
        	typed->0 = LINE_LENGTH;
        	read typed 0;
        	n = -1;
        	for (i = 0 : i < typed->1 : i++) {
        		c = typed->(i + 2);
        		if (c >= '0' && c <= '9') {
        			if (n < 0) n = 0;
        			n = n * 10 + c - '0';
        		}
        		else if (c ~= ' ') return -1;
        	}
        	return n;
        ];

        [ Main secret guesses guess;
        	print (string) Story, (string) Headline, "^";
        	secret = random(100);
        	print "I'm thinking of a number between 1 and 100.^";
        	for (::) {
        		print "^Your guess? ";
        		guess = ReadNumber();
        		if (guess < 0) { print "That isn't a number.^"; continue; }
        		guesses++;
        		if (guess < secret) print "Higher.^";
        		else if (guess > secret) print "Lower.^";
        		else {
        			print "That's it, in ", guesses, " guess";
        			if (guesses ~= 1) print "es";
        			print ".^";
        			return;
        		}
        	}
        ];

        """;

    /// <summary>Whether a source is written for PunyInform, which is
    /// compiled with its own folder of headers in place of the standard
    /// library's: the two have files of the same names.</summary>
    public static bool IsPuny(string source) => PunyInclude().IsMatch(source);

    public override string Extension => ".inf";
    public override bool IsFolder => false;
    public override bool Opens(string path) => IsSource(path);
    public static bool IsSource(string path) => Path.GetExtension(path).Equals(".inf", StringComparison.OrdinalIgnoreCase);
    public override string? Locate(string path) => Path.GetFullPath(path);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Whether a source is UTF-8, which the compiler has to be
    /// told. Older ones are Latin-1, and stay it when they are saved.</summary>
    public static bool IsUtf8(byte[] source)
    {
        try { _ = Utf8.GetCharCount(source); return true; }
        catch (DecoderFallbackException) { return false; }
    }

    public override string Read(string path) => Text(File.ReadAllBytes(path));

    public static string Text(byte[] bytes)
    {
        // The compiler takes a byte order mark for a mistake, so it goes.
        return IsUtf8(bytes) ? Utf8.GetString(bytes).TrimStart('\uFEFF') : Encoding.Latin1.GetString(bytes);
    }

    public override void Write(string project, string source)
    {
        var latin1 = File.Exists(project) && !IsUtf8(File.ReadAllBytes(project)) && source.All(c => c <= '\u00FF');
        Directory.CreateDirectory(Path.GetDirectoryName(project)!);
        InformProject.Replace(project, source, latin1 ? Encoding.Latin1 : Utf8);
    }

    /// <summary>In the data folder, not beside the source, where a story
    /// of the same name may be one the author keeps.</summary>
    public override string BuildFolder(string project, string data) => BuildsOf(project, data);

    /// <summary>The builds of a game that is one source file.</summary>
    public static string BuildsOf(string project, string data) => Path.Combine(data, "builds",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(project).ToUpperInvariant())))[..16]);

    // ── Settings ──

    /// <summary>The "!%" lines a source opens with, each with its
    /// switches, and where they end. One that is not switches - a path,
    /// or a memory setting - has none.</summary>
    private static (List<(string Line, List<string> Switches)> Lines, int End) Header(string source)
    {
        var lines = new List<(string, List<string>)>();
        var at = 0;
        while (string.CompareOrdinal(source, at, "!%", 0, 2) == 0)
        {
            var end = source.IndexOf('\n', at);
            end = end < 0 ? source.Length : end + 1;
            var line = source[at..end].TrimEnd('\n');
            lines.Add((line, HeaderSwitches().Match(line) is { Success: true } match ? Switches(match) : []));
            at = end;
        }
        return (lines, at);
    }

    private static List<string> Switches(Match match) => [.. Switch().Matches(match.Groups["switches"].Value).Select(m => m.Value)];

    private static bool IsFormat(string s) => s == "G" || s.StartsWith('v');

    /// <summary>What a source is compiled for. Told nothing, the compiler
    /// makes version 5.</summary>
    internal static (bool Glulx, int Version) Target(string source)
    {
        // Failing the header, the directive it replaced.
        var format = Header(source).Lines.SelectMany(l => l.Switches).LastOrDefault(IsFormat)
            ?? (SwitchesDirective().Match(source) is { Success: true } match ? Switches(match).LastOrDefault(IsFormat) : null);
        return (format == "G", format is not null && int.TryParse(format.AsSpan(1), out var version) ? version : 5);
    }

    public override GameSettings Settings(string? project, string source)
    {
        var header = Header(source).Lines.SelectMany(l => l.Switches).ToList();
        var (glulx, version) = Target(source);
        return new GameSettings
        {
            Blorb = false, Glulx = glulx,
            Version = version,
            TestingCommands = header.LastOrDefault(s => s is "D" or "~D") == "D",
        };
    }

    public override string Change(string? project, string source, GameSettings settings)
    {
        var now = Settings(project, source);
        var format = now.Extension != settings.Extension;
        var testing = now.TestingCommands != settings.TestingCommands;
        if (!format && !testing) return source;
        var (lines, end) = Header(source);
        var header = new StringBuilder();
        foreach (var (line, switches) in lines)
        {
            var kept = switches.Where(s => !((format && IsFormat(s)) || (testing && s is "D" or "~D"))).ToList();
            if (kept.Count == switches.Count) header.Append(line).Append('\n');
            else if (kept.Count > 0) header.Append("!% -").Append(string.Concat(kept)).Append('\n');
        }
        if (format) header.Append(settings.Glulx ? "!% -G\n" : $"!% -v{settings.Version}\n");
        if (testing && settings.TestingCommands) header.Append("!% -D\n");
        return header + source[end..];
    }

    public override IReadOnlyList<GameFormat> Formats(GameSettings now, string source)
    {
        static GameFormat Z(int version) => new(new() { Glulx = false, Blorb = false, Version = version }, $"Z-machine, .z{version}");
        // PunyInform makes nothing else, and is made for version 3.
        List<GameFormat> formats = IsPuny(source) ? [Z(5), Z(8), Z(3)] : [Z(8), Z(5), new(new() { Glulx = true, Blorb = false }, "Glulx, .ulx")];
        // The less usual ones only for a source that asks for one.
        if (!now.Glulx && formats.All(f => f.Settings.Extension != now.Extension)) formats.Add(Z(now.Version));
        return formats;
    }

    public override string FormatDescription =>
        "The kind of file Export creates. Version 8 of the Z-machine holds twice as much as version 5, and Glulx has room for a game of any size. "
        + "Your game is tested in the same one it is exported for.";
    public override bool HasFixedRandom => false;
    public override string TestingDescription =>
        "Keep commands such as showobj, purloin, and tree in the files you export. They are always available when you run the game here.";

    // ── The title ──

    /// <summary>A string as it prints: a line break in the source is a
    /// space, ^ is a new line, and ~ is a quotation mark.</summary>
    private static string Printed(Match match) => !match.Success ? "" : string.Join("\n",
        LineBreak().Replace(match.Groups["text"].Value, " ").Replace('~', '"').Split('^', StringSplitOptions.TrimEntries)).Trim();

    private static string Quoted(string text) => text.Replace('"', '~').Replace('\n', '^');

    public override (string Title, string Second) Details(string source) =>
        (Printed(StoryConstant().Match(source)), Printed(HeadlineConstant().Match(source)));

    public override string SecondName => "Headline";
    public override string SecondDescription => "This is printed under the title when the game starts. It usually says what kind of game this is and who wrote it.";

    public override string ChangeDetails(string source, string title, string second)
    {
        var (oldTitle, oldSecond) = Details(source);
        // The headline first, so that new ones go in with the title on top.
        if (second != oldSecond) source = Set(source, HeadlineConstant(), "Headline", $"^{Quoted(second)}^");
        if (title != oldTitle) source = Set(source, StoryConstant(), "Story", Quoted(title));
        return source;
    }

    private static string Set(string source, Regex constant, string name, string text)
    {
        if (constant.Match(source) is { Success: true } match)
        {
            var old = match.Groups["text"];
            return source[..old.Index] + text + source[(old.Index + old.Length)..];
        }
        // Ahead of the library, which reads them, and after the header.
        var at = Header(source).End;
        return $"{source[..at]}{(at > 0 && source[at - 1] != '\n' ? "\n" : "")}Constant {name} \"{text}\";\n{source[at..]}";
    }

    // ── Objects and routines ──

    public override List<(int Line, string Text)> Outline(string source)
    {
        // An object is also made by the name of its class.
        var makers = ClassName().Matches(source).Select(m => m.Groups["name"].Value).Concat(["Object", "Class", "Nearby"])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var places = new List<(int, string)>();
        var lines = source.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (RoutineLine().Match(lines[i]) is { Success: true } routine) places.Add((i, $"{routine.Groups["name"].Value} routine"));
            else if (DirectiveLine().Match(lines[i]) is { Success: true } directive && makers.Contains(directive.Groups["word"].Value))
                places.Add((i, directive.Groups["text"].Value.TrimEnd(',', ';')));
        }
        return places;
    }

    [GeneratedRegex("""^[ \t]*Include\s+"(?:puny|globals)(?:\.h)?"\s*;""", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex PunyInclude();

    [GeneratedRegex(@"^!%\s*-(?<switches>[~A-Za-z0-9]+)\s*$")]
    private static partial Regex HeaderSwitches();

    [GeneratedRegex("""^!%\s*(?<word>(?:"[^"]*"?|[^\s"])+)""")]
    private static partial Regex HeaderWord();

    [GeneratedRegex(@"Cu|~?[A-Za-z]\d*")]
    private static partial Regex Switch();

    [GeneratedRegex(@"^[ \t]*#?Switches\s+(?<switches>[~A-Za-z0-9]+)\s*;", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex SwitchesDirective();

    [GeneratedRegex(@"[ \t]*\n[ \t]*")]
    private static partial Regex LineBreak();

    [GeneratedRegex("""^[ \t]*Constant\s+Story\s*=?\s*"(?<text>[^"]*)"\s*;""", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex StoryConstant();

    [GeneratedRegex("""^[ \t]*Constant\s+Headline\s*=?\s*"(?<text>[^"]*)"\s*;""", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex HeadlineConstant();

    [GeneratedRegex(@"^[ \t]*Class\s+(?<name>\w+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ClassName();

    [GeneratedRegex(@"^[ \t]*\[\s*(?<name>\w+)")]
    private static partial Regex RoutineLine();

    /// <summary>A directive's first line, up to what the object has.</summary>
    [GeneratedRegex("""^[ \t]*(?<text>(?<word>\w+)(?:[ \t]+(?!(?:with|has|private|class)\b)(?:"[^"]*"[,;]?|[^\s"!]+))+)""", RegexOptions.IgnoreCase)]
    private static partial Regex DirectiveLine();
}
