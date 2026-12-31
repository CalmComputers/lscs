using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>An example in an extension's documentation: its title, and
/// its lines, from 0, the first being the one that names it.</summary>
/// <param name="Source">The game in it, less its indentation, each line
/// with where it is in the extension.</param>
internal sealed record InformExample(string Title, int Start, int End, IReadOnlyList<(int Line, string Text)> Source);

/// <summary>The game an extension is tried in, and where each of its
/// lines is in the extension, from 0: null for one that is not there.</summary>
internal sealed record ExtensionTest(string Source, IReadOnlyList<int?> Lines);

/// <summary>An Inform 7 extension: a file that opens "Version 1 of Lamps
/// by Viv begins here.", ends "Lamps ends here.", and may have its
/// documentation after that. It is no game, so it is tried in one: an
/// example from its documentation, or an empty room.</summary>
internal static partial class InformExtension
{
    public const string Extension = ".i7x";

    /// <summary>What an extension that is several files is a folder
    /// of: its source is Source\Lamps.i7x in that.</summary>
    private const string FolderExtension = ".i7xd";

    /// <summary>Where the Inform apps put the extensions they install,
    /// and every game's compile looks. Tests have another.</summary>
    public static string Home { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Inform");

    public static bool IsSource(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>The title and author, blank when the first line does
    /// not give them.</summary>
    public static (string Title, string Author) TitleOf(string source) =>
        BeginsHere().Match(source) is { Success: true } match ? (match.Groups["title"].Value.Trim(), match.Groups["author"].Value.Trim()) : ("", "");

    /// <summary>Whether it says that it is for the Z-machine alone.</summary>
    public static bool IsForZMachine(string source) =>
        BeginsHere().Match(source).Groups["machine"].Value.Contains("Z-machine", StringComparison.OrdinalIgnoreCase);

    /// <summary>The source under another title and author: where it
    /// begins, where it ends, and where its examples include it.</summary>
    public static string Retitled(string source, string title, string author)
    {
        if (BeginsHere().Match(source) is not { Success: true } match) return $"Version 1 of {title} by {author} begins here.\n\n{source}";
        var (oldTitle, oldAuthor) = TitleOf(source);
        // From the end, so that each place is still where it was found.
        source = Regex.Replace(source, $@"(?<=\bInclude\s+(?:version\s+\S+\s+of\s+)?){Regex.Escape(oldTitle)}\s+by\s+{Regex.Escape(oldAuthor)}(?=\s*[.;])",
            _ => $"{title} by {author}", RegexOptions.IgnoreCase);
        source = Regex.Replace(source, $@"^(?<indent>[ \t]*){Regex.Escape(oldTitle)}(?=[ \t]+ends?[ \t]+here\b)",
            m => m.Groups["indent"].Value + title, RegexOptions.IgnoreCase | RegexOptions.Multiline);
        var (first, second) = (match.Groups["title"], match.Groups["author"]);
        source = source[..second.Index] + author + source[(second.Index + second.Length)..];
        return source[..first.Index] + title + source[(first.Index + first.Length)..];
    }

    // ── Examples ──

    /// <summary>The line the documentation begins on, from 0, or the
    /// number of lines when there is none.</summary>
    private static int Documentation(string[] lines) => Array.FindIndex(lines, l => DocumentationLine().IsMatch(l)) is >= 0 and var at ? at : lines.Length;

    /// <summary>What Inform compiles of a source: all of it, less the
    /// documentation of one that has any.</summary>
    public static string WithoutDocumentation(string source)
    {
        var lines = source.Split('\n');
        return Documentation(lines) is var at && at == lines.Length ? source : string.Join('\n', lines[..at]);
    }

    /// <summary>The parts of one of a game's files that are source: all but
    /// the documentation of an extension, and each example in that.</summary>
    public static IEnumerable<InformPiece> Pieces(string source, int file)
    {
        var main = WithoutDocumentation(source).Length;
        yield return new(source, 0, main, file, Example: false);
        if (main == source.Length) yield break;
        var starts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++) if (source[i] == '\n') starts.Add(i + 1);
        starts.Add(source.Length);
        foreach (var example in Examples(source)) yield return new(source, starts[example.Start + 1], starts[example.End + 1], file, Example: true);
    }

    /// <summary>The examples that can be run: the ones with source that
    /// is marked to be pasted, which is how Inform tells it from what is
    /// only shown.</summary>
    public static List<InformExample> Examples(string source)
    {
        var lines = source.ReplaceLineEndings("\n").Split('\n');
        var examples = new List<InformExample>();
        for (var i = Documentation(lines); i < lines.Length; i++)
        {
            if (ExampleLine().Match(lines[i]) is not { Success: true } match) continue;
            var end = i + 1;
            while (end < lines.Length && !DocumentationHeading().IsMatch(lines[end])) end++;
            if (Pasted(lines, i + 1, end) is { Count: > 0 } pasted) examples.Add(new(match.Groups["title"].Value.Trim(), i, end - 1, pasted));
            i = end - 1;
        }
        return examples;
    }

    /// <summary>What Inform would paste from an example: from its mark to
    /// the next line at the margin, and again from any mark that says to
    /// go on.</summary>
    private static List<(int, string)> Pasted(string[] lines, int from, int to)
    {
        var pasted = new List<(int, string)>();
        var pasting = false;
        for (var i = from; i < to; i++)
        {
            if (PasteMark().Match(lines[i]) is { Success: true } mark && mark.Groups["more"].Success == pasted.Count > 0)
            {
                pasting = true;
                if (pasted.Count > 0) pasted.Add((i, ""));
                pasted.Add((i, lines[i][mark.Length..]));
            }
            else if (string.IsNullOrWhiteSpace(lines[i])) { if (pasting) pasted.Add((i, "")); }
            else if (lines[i][0] != '\t') pasting = false;
            else if (pasting) pasted.Add((i, lines[i][1..]));
        }
        return pasted;
    }

    /// <summary>The game to try an extension in.</summary>
    /// <param name="example">The title of the example wanted. Without it,
    /// it is the first.</param>
    public static ExtensionTest Test(string source, string? example)
    {
        var (title, author) = TitleOf(source);
        var examples = Examples(source);
        if ((examples.Find(e => e.Title == example) ?? examples.FirstOrDefault()) is not { } chosen)
            return new($"\"{title}\"\n\nInclude {title} by {author}.\n\nExample Location is a room.\n", []);
        var text = string.Join("\n", chosen.Source.Select(l => l.Text));
        // An example that leaves it out would be a test of nothing. After
        // the rest, so that the lines are still where they were.
        if (!Regex.IsMatch(text, $@"\bInclude\s+(?:version\s+\S+\s+of\s+)?{Regex.Escape(title)}\s+by\b", RegexOptions.IgnoreCase))
            text += $"\n\nInclude {title} by {author}.";
        return new(text + "\n", [.. chosen.Source.Select(l => (int?)l.Line)]);
    }

    /// <summary>The headings, those of the documentation, and the
    /// examples.</summary>
    public static List<(int Line, string Text)> Outline(string source)
    {
        var lines = source.Split('\n');
        var start = Documentation(lines);
        return [.. InformProject.Headings(source).Concat(lines.Select((l, i) => (i, l.Trim())).Where(l => l.i > start && DocumentationHeading().IsMatch(lines[l.i])))
            .DistinctBy(h => h.Item1).OrderBy(h => h.Item1)];
    }

    /// <summary>Whether the end of some source is in what an example
    /// pastes, all of which is a tab in.</summary>
    public static bool InExample(string source)
    {
        var lines = source.Split('\n');
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            if (PasteMark().IsMatch(lines[i])) return Documentation(lines) < i;
            if (!string.IsNullOrWhiteSpace(lines[i]) && lines[i][0] != '\t') return false;
        }
        return false;
    }

    // ── On disk ──

    /// <summary>The folder an extension's source is part of, when it is
    /// one of those that are folders.</summary>
    private static string? FolderOf(string path) => Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(path))) is { } folder
        && folder.EndsWith(FolderExtension, StringComparison.OrdinalIgnoreCase) ? folder : null;

    /// <summary>Where an extension goes in a folder that Inform looks
    /// for them in: by its author, then its title.</summary>
    public static string PlaceIn(string home, string path, string source)
    {
        var (title, author) = TitleOf(source);
        return Path.Combine(home, "Extensions", author, FolderOf(path) is { } folder ? Path.GetFileName(folder) : title + Extension);
    }

    /// <summary>Copy an extension, all of it, to where it goes in such a
    /// folder, over what is there. Gives where its source is then.</summary>
    public static string CopyTo(string home, string path, string source)
    {
        var target = PlaceIn(home, path, source);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (FolderOf(path) is not { } folder)
        {
            File.Copy(path, target, overwrite: true);
            return target;
        }
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        // Not CopyWhole: its rename is refused while anything, such as a
        // virus scanner, has one of the new files open, and this is
        // done at every run.
        GameFiles.CopyFolder(folder, target);
        return Path.Combine(target, Path.GetRelativePath(folder, Path.GetFullPath(path)));
    }

    /// <summary>Whether an extension is one of those in a folder, by where
    /// it is.</summary>
    public static bool IsIn(string home, string path, string source) =>
        PlaceIn(home, path, source).Equals(FolderOf(path) ?? Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder whose extensions this is among, as one in a
    /// game's materials is, so that it finds the others there.</summary>
    public static string? Nest(string path) =>
        Path.GetDirectoryName(Path.GetDirectoryName(FolderOf(path) ?? Path.GetFullPath(path))) is { } extensions
        && Path.GetFileName(extensions).Equals("Extensions", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(extensions) : null;

    [GeneratedRegex(@"\A\s*(?:Version[ \t]+\S+[ \t]+of[ \t]+)?(?<title>[^\n()]+?)(?:[ \t]*\((?<machine>[^\n)]*)\))?[ \t]+by[ \t]+(?<author>[^\n]+?)[ \t]+begins?[ \t]+here\b", RegexOptions.IgnoreCase)]
    private static partial Regex BeginsHere();

    [GeneratedRegex(@"^\s*-{4}\s*documentation\s*-{4}\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex DocumentationLine();

    /// <summary>"Example: ** Title - What it shows".</summary>
    [GeneratedRegex(@"^Example[ \t]*:[ \t]*\**[ \t]*(?<title>.+?)(?:[ \t]+-[ \t].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ExampleLine();

    [GeneratedRegex(@"^(?:Chapter|Section|Example)[ \t]*:", RegexOptions.IgnoreCase)]
    private static partial Regex DocumentationHeading();

    [GeneratedRegex(@"^\t(?:\*:|\{\*\}|(?<more>\{\*\*\}))[ ]?")]
    private static partial Regex PasteMark();
}

/// <summary>An Inform 7 extension in the game creator, which is Inform
/// 7's own: a new one is one of its templates, and has the same
/// commands.</summary>
internal sealed class Inform7ExtensionLanguage : Inform7Language
{
    public static readonly Inform7ExtensionLanguage Instance = new();

    public override IReadOnlyList<GameTemplate> Templates { get; } = [new("Extension, for other games to use", Begun + Example) { Flat = Begun }];

    private const string Begun = """
        Version 1 of Untitled by Anonymous begins here.

        Untitled ends here.

        ---- DOCUMENTATION ----

        """;

    private const string Example = """

        Example: * First Example - An empty room to try it in.

        	*: "First Example"

        	Include Untitled by Anonymous.

        	Example Location is a room.

        """;

    public override string BuildHelp =>
        "F5 saves the extension and starts one of the examples in its documentation: the one the cursor is in, or else the last one you ran, or the first. With no examples, you get an empty room. Shift+F5 does the same and then repeats the commands from your last session.\n"
        + "F6 installs the extension, for all of your games or for one. F7 changes its title and author.\n";

    public override string KeyHelp => IndentHelp.TrimEnd('.') + " and the examples.\n"
        + "An example starts with a line such as Example: * My Title. The game in it is indented by a tab, and its first line starts with a star and a colon.";

    /// <summary>A paragraph of an example is a tab in.</summary>
    public override string Margin(string source) => InformExtension.InExample(source) ? "\t" : "";

    // ── On disk ──

    public override string Extension => InformExtension.Extension;
    public override bool IsFolder => false;
    public override bool Opens(string path) => InformExtension.IsSource(path);
    public override string? Locate(string path) => Path.GetFullPath(path);

    /// <summary>It is one file, whatever it includes.</summary>
    public override GameContents Survey(string project, string text, Func<string, string?> open, Func<string?> library) => new([project], []);

    public override void Moved(string from, string to) { }
    public override void Named(string draft, string project) { }
    public override string BuildFolder(string project, string data) => Inform6Language.BuildsOf(project, data);

    // ── Settings ──

    public override GameSettings Settings(string? project, string source) => new() { Blorb = false, Glulx = !InformExtension.IsForZMachine(source) };
    public override string Change(string? project, string source, GameSettings settings) => source;
    public override IReadOnlyList<GameFormat> Formats(GameSettings now, string source) => [new(now, "")];
    public override bool HasFixedRandom => false;
    public override bool HasTestingCommands => false;

    public override (string Title, string Second) Details(string source) => InformExtension.TitleOf(source);
    public override string ChangeDetails(string source, string title, string second) => InformExtension.Retitled(source, title, second);

    /// <summary>They are the names of its file and folder once it is
    /// installed, as well as words that Inform reads.</summary>
    public override string? Refusal(string title, string second)
    {
        if (base.Refusal(title, second) is { } refusal) return refusal;
        if (second.Length == 0) return "Enter an author.";
        bool Fits(string name) => name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        var read = Details(ChangeDetails("", title, second));
        return !Fits(title) || read.Title != title ? "That title can't be used for an extension."
            : !Fits(second) || read.Second != second ? "That author can't be used for an extension." : null;
    }

    public override List<(int Line, string Text)> Outline(string source) => InformExtension.Outline(source);
}
