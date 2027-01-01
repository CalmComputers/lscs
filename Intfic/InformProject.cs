using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Lightspeed.Intfic;

/// <summary>How a game is compiled: the kind of story, and the choices
/// a language offers. Inform 7's are kept in the project's own
/// Settings.plist under the names the Inform apps use, so a project
/// goes between them and Intfic with its choices; only
/// <see cref="TestingCommands"/>, <see cref="Basic"/>, and
/// <see cref="Web"/> are ours.</summary>
internal sealed record GameSettings
{
    /// <summary>Glulx, or the Z-machine.</summary>
    public bool Glulx { get; init; } = true;

    /// <summary>Whether an export is a blorb, which carries the cover,
    /// the pictures, the sounds, and the game's details.</summary>
    public bool Blorb { get; init; } = true;

    /// <summary>Whether an export is that blorb in a web page that plays
    /// it (<see cref="WebPage"/>). Only for a blorb of a Glulx game.</summary>
    public bool Web { get; init; }

    /// <summary>Whether a test run draws the same random numbers every
    /// time. Never an export.</summary>
    public bool FixedRandom { get; init; }

    /// <summary>Whether an export keeps the testing commands.</summary>
    public bool TestingCommands { get; init; }

    /// <summary>Inform 7 on Basic Inform alone, with no world model and
    /// no parser: the compiler's -basic. Chosen with a game's template.</summary>
    public bool Basic { get; init; }

    /// <summary>The Z-machine's version. Inform 7 makes only 8.</summary>
    public int Version { get; init; } = 8;

    /// <summary>TADS 3, which is neither, and which nothing above is
    /// about.</summary>
    public bool Tads { get; init; }

    /// <summary>CalmAdventure, likewise, but for
    /// <see cref="FixedRandom"/>.</summary>
    public bool Calm { get; init; }

    /// <summary>Dialog, and the format it is compiled to, as its compiler
    /// names them: "aa" for the Å-machine, "zblorb", "z8", or "z5"; or
    /// CalmDialog, with "gblorb" or "ulx".</summary>
    public string? Dialog { get; init; }

    public string Extension => Web ? ".html" : Tads ?".t3" : Calm ? ".cax" : Dialog == "aa" ? ".aastory" : Dialog is not null ? "." + Dialog : (Glulx, Blorb) switch
    {
        (true, true) => ".gblorb",
        (true, false) => ".ulx",
        (false, true) => ".zblorb",
        (false, false) => $".z{Version}",
    };
}

/// <summary>An Inform 7 project on disk: a folder named
/// "Cave.inform" holding Source\story.ni, uuid.txt, and what a build
/// makes, with "Cave.materials" beside it for pictures, sounds, and
/// extensions.</summary>
internal static partial class InformProject
{
    public const string Extension = ".inform";

    /// <summary>What a new project starts with, as in the Inform apps:
    /// the smallest source that is a game.</summary>
    public const string NewSource = "\"Untitled\"\n\nExample Location is a room.\n";

    public static string SourceOf(string project) => Path.Combine(project, "Source", "story.ni");

    public static string NameOf(string project) => Path.GetFileNameWithoutExtension(Path.TrimEndingDirectorySeparator(project));

    public static bool IsProject(string path) =>
        Path.TrimEndingDirectorySeparator(path).EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    public static bool IsSource(string path) => Path.GetExtension(path).Equals(".ni", StringComparison.OrdinalIgnoreCase);

    /// <summary>The project a path is: its folder, or the story.ni
    /// inside it. Null for a source file that is in no project.</summary>
    public static string? Locate(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (IsProject(full)) return full;
        return Path.GetDirectoryName(Path.GetDirectoryName(full)) is { } project && IsProject(project)
            && full.Equals(SourceOf(project), StringComparison.OrdinalIgnoreCase) ? project : null;
    }

    /// <summary>Write a project's source, making the folder and giving
    /// it its ID where there is none.</summary>
    public static void Write(string project, string source)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SourceOf(project))!);
        EnsureId(project);
        Replace(SourceOf(project), source);
    }

    /// <summary>The compiler refuses a project without an ID, and older
    /// ones lack it.</summary>
    public static void EnsureId(string project)
    {
        Directory.CreateDirectory(Path.Combine(project, "Build"));
        var id = Path.Combine(project, "uuid.txt");
        if (!File.Exists(id)) File.WriteAllText(id, Guid.NewGuid().ToString("D").ToUpperInvariant());
    }

    /// <summary>Give a project another's ID, unless it has its own. It
    /// is the game's IFID, which an export carries, and which its aliases
    /// and triggers are kept under.</summary>
    public static void CopyId(string from, string to)
    {
        var (source, target) = (Path.Combine(from, "uuid.txt"), Path.Combine(to, "uuid.txt"));
        if (!File.Exists(source) || File.Exists(target)) return;
        Directory.CreateDirectory(to);
        File.Copy(source, target);
    }

    /// <summary>Whole or not at all: a source is never left half
    /// written.</summary>
    internal static void Replace(string path, string text, Encoding? encoding = null)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, text, encoding ?? new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    /// <summary>The materials folder goes with a project saved under
    /// another name: its pictures, sounds, and extensions are part of
    /// what compiles. One already there is left as it is.</summary>
    public static void CopyMaterials(string from, string to)
    {
        var source = Materials(from);
        var target = Materials(to);
        if (!Directory.Exists(source) || Directory.Exists(target)) return;
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }

    public static string Materials(string project) =>
        Path.Combine(Path.GetDirectoryName(project) ?? "", NameOf(project) + ".materials");

    /// <summary>The project whose materials have a part of its story, or
    /// null for one that is in none.</summary>
    public static string? WithMaterial(string path) =>
        Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(path))) is { } materials && materials.EndsWith(".materials", StringComparison.OrdinalIgnoreCase)
        && Path.ChangeExtension(materials, Extension) is var project && File.Exists(SourceOf(project)) ? project : null;

    /// <summary>The project's sounds and the numbers the compiler gave
    /// them, which it writes for the Inform apps at every build.</summary>
    public static List<(uint Number, string Path)> Sounds(string project)
    {
        var found = new List<(uint, string)>();
        if (ReadPlist(Path.Combine(project, "manifest.plist"))?.Root?.Element("dict") is not { } manifest || Value(manifest, "Sounds") is not { } sounds) return found;
        foreach (var key in sounds.Elements("key"))
            if (uint.TryParse(key.Value.Trim(), out var number) && key.ElementsAfterSelf().FirstOrDefault() is { } file)
                found.Add((number, Path.Combine(Materials(project), file.Value.Trim())));
        return found;
    }

    // ── Settings.plist ──

    private static string Plist(string project) => Path.Combine(project, "Settings.plist");

    /// <summary>The project's settings, or the defaults when it has
    /// none that can be read: they are four choices, and not worth
    /// refusing a project over.</summary>
    public static GameSettings ReadSettings(string project)
    {
        var defaults = new GameSettings();
        if (Read(project) is not { } document || Section(document, create: false) is not { } output) return defaults;
        bool Flag(string key, bool otherwise) => Value(output, key)?.Name.LocalName switch { "true" => true, "false" => false, _ => otherwise };
        var glulx = Value(output, "IFSettingZCodeVersion")?.Value.Trim() is not { Length: > 0 } version || version == "256";
        var blorb = Flag("IFSettingCreateBlorb", defaults.Blorb);
        return new GameSettings
        {
            Glulx = glulx,
            Blorb = blorb,
            // An Inform app may have changed the others since.
            Web = glulx && blorb && Flag("LightspeedWebPage", defaults.Web),
            FixedRandom = Flag("IFSettingNobbleRng", defaults.FixedRandom),
            TestingCommands = Flag("LightspeedTestingCommands", defaults.TestingCommands),
            Basic = Flag("LightspeedBasicInform", defaults.Basic),
        };
    }

    /// <summary>Set ours and leave the rest of the file as it was.</summary>
    public static void WriteSettings(string project, GameSettings settings)
    {
        var document = Read(project) ?? new XDocument(new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict")));
        var output = Section(document, create: true)!;
        void Set(string key, XElement value)
        {
            if (Value(output, key) is { } old) old.ReplaceWith(value);
            else output.Add(new XElement("key", key), value);
        }
        Set("IFSettingZCodeVersion", new XElement("integer", settings.Glulx ? 256 : 8));
        Set("IFSettingCreateBlorb", new XElement(settings.Blorb ? "true" : "false"));
        Set("IFSettingNobbleRng", new XElement(settings.FixedRandom ? "true" : "false"));
        Set("LightspeedTestingCommands", new XElement(settings.TestingCommands ? "true" : "false"));
        // Only where it is on, so that a project that never was is as the Inform apps left it.
        if (settings.Basic || Value(output, "LightspeedBasicInform") is not null)
            Set("LightspeedBasicInform", new XElement(settings.Basic ? "true" : "false"));
        if (settings.Web || Value(output, "LightspeedWebPage") is not null)
            Set("LightspeedWebPage", new XElement(settings.Web ? "true" : "false"));
        // The parser drops the document type with the rest of the DTD.
        var whole = new XDocument(new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN",
            "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null), document.Root);
        Replace(Plist(project), "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + whole);
    }

    private static XDocument? Read(string project) => ReadPlist(Plist(project));

    private static XDocument? ReadPlist(string path)
    {
        try
        {
            using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            var document = XDocument.Load(reader);
            return document.Root?.Element("dict") is null ? null : document;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException) { return null; }
    }

    private static XElement? Section(XDocument document, bool create)
    {
        var root = document.Root!.Element("dict")!;
        if (Value(root, "IFOutputSettings") is { Name.LocalName: "dict" } found) return found;
        if (!create) return null;
        var made = new XElement("dict");
        root.Add(new XElement("key", "IFOutputSettings"), made);
        return made;
    }

    /// <summary>A plist dictionary is keys and values in turn.</summary>
    private static XElement? Value(XElement dictionary, string key) =>
        dictionary.Elements("key").FirstOrDefault(k => k.Value == key)?.ElementsAfterSelf().FirstOrDefault();

    // ── The title line ──

    /// <summary>The title and author a source opens with, and how long
    /// that line is; blank and 0 when it does not open with a title.</summary>
    public static (string Title, string Author, int Length) TitleOf(string source)
    {
        if (TitleLine().Match(source) is not { Success: true } match) return ("", "", 0);
        return (match.Groups["title"].Value.Trim(), match.Groups["author"].Value.Trim(), match.Length);
    }

    /// <summary>The title line as Inform reads it. A name with anything
    /// but letters and spaces in it has to be quoted.</summary>
    public static string TitleText(string title, string author)
    {
        static string Plain(string text) => text.Replace('"', '\'').Trim();
        title = Plain(title);
        author = Plain(author);
        if (author.Length == 0) return $"\"{title}\"";
        return author.All(c => char.IsAsciiLetter(c) || c == ' ') ? $"\"{title}\" by {author}" : $"\"{title}\" by \"{author}\"";
    }

    [GeneratedRegex("""\A[ \t]*"(?<title>[^"\n]*)"(?:[ \t]+by[ \t]+(?:"(?<author>[^"\n]*)"|(?<author>[^"\n.]+)))?[ \t]*\.?[ \t]*(?=\n|\z)""", RegexOptions.IgnoreCase)]
    private static partial Regex TitleLine();

    // ── Headings ──

    /// <summary>The source's headings: a paragraph of one line that
    /// opens with Volume, Book, Part, Chapter, or Section.</summary>
    public static List<(int Line, string Text)> Headings(string source)
    {
        var lines = source.Split('\n');
        var headings = new List<(int, string)>();
        bool Blank(int i) => i < 0 || i >= lines.Length || string.IsNullOrWhiteSpace(lines[i]);
        for (var i = 0; i < lines.Length; i++)
            if (Blank(i - 1) && Blank(i + 1) && Heading().IsMatch(lines[i])) headings.Add((i, lines[i].Trim()));
        return headings;
    }

    [GeneratedRegex(@"^\s*(volume|book|part|chapter|section)\s+\S", RegexOptions.IgnoreCase)]
    private static partial Regex Heading();
}
