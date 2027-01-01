using System.Text;
using System.Text.Json;

namespace Lightspeed.Intfic;

/// <summary>A Dialog project's file, dialog.json. Dialog itself has none:
/// the compiler is given the sources in order. This is the one the Dialog
/// Project's extension for VS Code uses, so that a game goes between the
/// two. Changes are edits of its text, so that what we do not know of
/// stays. CalmDialog's is the same under another name, so that which
/// language a game is in can be told from it.</summary>
/// <param name="fileName">What a project is always called.</param>
/// <param name="extension">What its sources end in, dot and all.</param>
/// <param name="tools">The folder of the compiler and the library.</param>
/// <param name="formats">The compiler's names for the formats it makes,
/// the usual one first.</param>
internal sealed class DialogProject(string fileName, string extension, string tools, IReadOnlyList<string> formats)
{
    public static readonly DialogProject Dialog = new("dialog.json", ".dg", "dialog", ["aa", "zblorb", "z8", "z5"]);
    public static readonly DialogProject Calm = new("calmdialog.json", ".cd", "calmdialog", ["gblorb", "ulx"]);

    /// <summary>Which of them a project's path is, or null.</summary>
    public static DialogProject? Of(string path) => new[] { Dialog, Calm }.FirstOrDefault(p => p.IsProject(path));

    public string FileName => fileName;
    public string SourceExtension => extension;

    public bool IsProject(string path) => Path.GetFileName(path).Equals(FileName, StringComparison.OrdinalIgnoreCase);
    public bool IsSource(string path) => Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>The kinds of source, in the order they are compiled. The
    /// first rule that matches is the one used, so the library is last.</summary>
    private static readonly string[] Groups = ["main", "test", "debug", "library"];

    /// <summary>The compiler's folder, with the standard library and the
    /// debugging extension (native\build-dialog.ps1, and
    /// build-calmdialog.ps1).</summary>
    public string Tools => Path.Combine(GameCompiler.Beside, tools);

    /// <summary>What a new game on the library gets a copy of, in a
    /// folder of this name. The copy is the game's own, as the Dialog
    /// manual has it: a later version of the library changes nothing in a
    /// game already begun, and the author may change it.</summary>
    public string LibraryFolder => "lib";
    public string Library => "stdlib" + extension;
    public string Debugging => "stddebug" + extension;

    /// <summary>Whether a source has the name of one of those, in either
    /// language.</summary>
    public static bool IsLibrary(string path) => Path.GetFileName(path) is "stdlib.dg" or "stddebug.dg" or "stdlib.cd" or "stddebug.cd";

    /// <summary>One of the names in a group: a source, or a folder whose
    /// own sources are all meant.</summary>
    private sealed record Entry(string Group, string Name, JsonPlace Place);

    private static List<Entry> Entries(JsonPlace root) =>
        [.. Groups.SelectMany(g => (root["sources"]?[g]?.Items ?? []).Where(i => i.Text is not null).Select(i => new Entry(g, i.Text!, i)))];

    private static bool Same(string? one, string? other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    // ── Reading ──

    /// <summary>The sources of a group's names, in order. One that is not
    /// there is left out.</summary>
    private IEnumerable<string> Expand(string folder, Entry entry, Func<string, string?> open)
    {
        if (GameFiles.Placed(folder, entry.Name) is not { } path) return [];
        if (open(path) is not null || File.Exists(path)) return [path];
        return Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*" + extension).Where(IsSource).Order(StringComparer.Ordinal) : [];
    }

    /// <summary>The game's sources, the library's and the tests' too. A
    /// main one that is named and not there is the author's to write.</summary>
    public GameContents Survey(string project, string text, Func<string, string?> open)
    {
        JsonPlace root;
        try { root = JsonPlace.Read(text); }
        catch (JsonException) { return new GameContents([], []) { Known = false }; }
        var folder = Path.GetDirectoryName(project)!;
        var contents = new GameContents([], []);
        foreach (var entry in Entries(root))
        {
            var files = Expand(folder, entry, open).ToList();
            contents.Files.AddRange(files);
            if (files.Count == 0 && entry.Group == "main" && IsSource(entry.Name) && GameFiles.Placed(folder, entry.Name) is { } path
                && GameFiles.IsInside(folder, path)) contents.Missing.Add(path);
        }
        return new GameContents([.. contents.Files.Distinct(StringComparer.OrdinalIgnoreCase)], [.. contents.Missing.Distinct(StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>What to compile a game with: its sources for a format, and
    /// the options its author gave the compiler. A source called
    /// "x.z8.dg" is for that format alone.</summary>
    /// <param name="debug">Whether the ones for debugging go in.</param>
    public (List<string> Files, List<string> Options, bool HasLibrary) Build(string project, string text, string format, bool debug)
    {
        var root = JsonPlace.Read(text);
        var folder = Path.GetDirectoryName(project)!;
        var entries = Entries(root).Where(e => e.Group is "main" or "library" || (debug && e.Group == "debug"));
        List<string> files = [.. entries.SelectMany(e => Expand(folder, e, _ => null)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(f => Path.GetExtension(Path.GetFileNameWithoutExtension(f)).TrimStart('.') is var only
                && (Same(only, format) || !formats.Append("dgdebug").Contains(only, StringComparer.OrdinalIgnoreCase)))];
        var options = ((Export(root)?["dialogcOptions"] ?? root["dialogcOptions"])?.Strings ?? []).ToList();
        return (files, options, Entries(root).Any(e => e.Group == "library"));
    }

    /// <summary>The project a source belongs to: the first above it, when
    /// that is one that has it.</summary>
    public string? Locate(string path)
    {
        var full = Path.GetFullPath(path);
        if (IsProject(full)) return full;
        for (var folder = Path.GetDirectoryName(full); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            var project = Path.Combine(folder, FileName);
            if (File.Exists(project))
                return Survey(project, File.ReadAllText(project), _ => null).Files.Contains(full, StringComparer.OrdinalIgnoreCase) ? project : null;
        }
        return null;
    }

    // ── Settings ──

    /// <summary>The first export, which is the one we make.</summary>
    private static JsonPlace? Export(JsonPlace root) => root["exports"]?.Items.FirstOrDefault(e => e.Kind == JsonTokenType.StartObject);

    public GameSettings Defaults { get; } = new() { Glulx = false, Blorb = false, Dialog = formats[0] };

    public GameSettings Settings(string text)
    {
        try
        {
            var export = Export(JsonPlace.Read(text));
            return Defaults with
            {
                Dialog = export?["format"]?.Text is { } format && formats.Contains(format) ? format : formats[0],
                TestingCommands = export?["includeDebug"]?.Kind == JsonTokenType.True,
            };
        }
        catch (JsonException) { return Defaults; }
    }

    public string Change(string name, string text, GameSettings settings)
    {
        JsonPlace root;
        try { root = JsonPlace.Read(text); }
        catch (JsonException) { return text; }
        var now = Settings(text);
        if (root.Kind != JsonTokenType.StartObject || (now.Dialog == settings.Dialog && now.TestingCommands == settings.TestingCommands)) return text;
        var debug = settings.TestingCommands ? "true" : "false";
        if (Export(root) is not { } export)
        {
            var made = ExportText(name, settings.Extension, settings.Dialog!, debug);
            return root["exports"] is { } old ? Splice(text, (old.Start, old.End, made)) : Insert(text, root, $"\"exports\": {made}");
        }
        var changes = new List<(int, int, string)>();
        var added = new List<string>();
        void Set(string key, string value)
        {
            if (export[key] is { } place) changes.Add((place.Start, place.End, value));
            else added.Add($"{JsonPlace.Quoted(key)}: {value}");
        }
        if (now.Dialog != settings.Dialog)
        {
            Set("format", JsonPlace.Quoted(settings.Dialog!));
            if (export["output"] is { Text: { } output } && Path.HasExtension(output)) Set("output", JsonPlace.Quoted(Path.ChangeExtension(output, settings.Extension)));
        }
        if (now.TestingCommands != settings.TestingCommands) Set("includeDebug", debug);
        if (added.Count > 0) changes.Add((export.Start + 1, export.Start + 1, " " + string.Join(", ", added) + (export.Members.Count > 0 ? "," : "")));
        return Splice(text, [.. changes]);
    }

    private static string ExportText(string name, string extension, string format, string debug) =>
        "[\n    {\n"
        + $"      \"name\": {JsonPlace.Quoted(name)},\n"
        + $"      \"format\": {JsonPlace.Quoted(format)},\n"
        + $"      \"includeDebug\": {debug},\n"
        + $"      \"output\": {JsonPlace.Quoted($"out/{name}{extension}")}\n"
        + "    }\n  ]";

    // ── Changes ──

    private static string Splice(string text, params (int Start, int End, string With)[] changes)
    {
        foreach (var (start, end, with) in changes.OrderByDescending(c => c.Start)) text = text[..start] + with + text[end..];
        return text;
    }

    /// <summary>An object with a member more, after its last.</summary>
    private static string Insert(string text, JsonPlace into, string member) => into.Members.Count > 0
        ? Splice(text, (into.Members[^1].Value.End, into.Members[^1].Value.End, $",\n  {member}"))
        : Splice(text, (into.Start + 1, into.Start + 1, $"\n  {member}\n"));

    /// <summary>How the project names a file: from its folder, with the
    /// slashes it uses everywhere.</summary>
    private static string NameFor(string project, string path) => Path.GetRelativePath(Path.GetDirectoryName(project)!, path).Replace('\\', '/');

    private Entry? EntryOf(string project, JsonPlace root, string path)
    {
        var folder = Path.GetDirectoryName(project)!;
        return Entries(root).Find(e => IsSource(e.Name) && Same(GameFiles.Placed(folder, e.Name), path));
    }

    /// <summary>A text read, or null when it can't be.</summary>
    private static JsonPlace? Try(string text)
    {
        try { return JsonPlace.Read(text); }
        catch (JsonException) { return null; }
    }

    public bool Lists(string project, string text, string path) => Try(text) is { } root && EntryOf(project, root, path) is not null;

    /// <summary>The folder a new source belongs in: the main one, when the
    /// project has a folder of them.</summary>
    public string FolderForNew(string project, string text)
    {
        var folder = Path.GetDirectoryName(project)!;
        if (Try(text) is not { } root) return folder;
        return Entries(root).LastOrDefault(e => e.Group == "main") is { } last && GameFiles.Placed(folder, last.Name) is { } main && Directory.Exists(main) ? main : folder;
    }

    /// <summary>Put a source after the last main one, unless it is in the
    /// game already.</summary>
    public string Add(string project, string text, string path)
    {
        if (Try(text) is not { } root || Survey(project, text, _ => null).Files.Contains(path, StringComparer.OrdinalIgnoreCase)) return text;
        var name = JsonPlace.Quoted(NameFor(project, path));
        if (root["sources"] is not { Kind: JsonTokenType.StartObject } sources) return Insert(text, root, $"\"sources\": {{\n    \"main\": [{name}]\n  }}");
        if (sources["main"] is not { Kind: JsonTokenType.StartArray } main)
            return Splice(text, (sources.Start + 1, sources.Start + 1, $"\n    \"main\": [{name}]{(sources.Members.Count > 0 ? "," : "\n  ")}"));
        if (main.Items.Count == 0) return Splice(text, (main.Start, main.End, $"[{name}]"));
        // Spaced as the ones before it are.
        var before = main.Items.Count > 1 ? text[main.Items[^2].End..main.Items[^1].Start] : text[(main.Start + 1)..main.Items[0].Start];
        var space = string.Concat(before.Reverse().TakeWhile(char.IsWhiteSpace).Reverse());
        return Splice(text, (main.Items[^1].End, main.Items[^1].End, $",{(space.Length == 0 ? " " : space)}{name}"));
    }

    public string Remove(string project, string text, string path)
    {
        if (Try(text) is not { } root || EntryOf(project, root, path) is not { } entry) return text;
        var all = root["sources"]![entry.Group]!.Items;
        var at = all.IndexOf(entry.Place);
        return at < all.Count - 1 ? Splice(text, (entry.Place.Start, all[at + 1].Start, ""))
            : at > 0 ? Splice(text, (all[at - 1].End, entry.Place.End, ""))
            : Splice(text, (entry.Place.Start, entry.Place.End, ""));
    }

    /// <summary>Only within a group, since the groups have an order of
    /// their own.</summary>
    public string? Swap(string project, string text, string one, string other)
    {
        if (Try(text) is not { } root || EntryOf(project, root, one) is not { } a || EntryOf(project, root, other) is not { } b || a.Group != b.Group) return null;
        return Splice(text, (a.Place.Start, a.Place.End, JsonPlace.Quoted(b.Name)), (b.Place.Start, b.Place.End, JsonPlace.Quoted(a.Name)));
    }

    /// <summary>The project for a game taking another name and place. What
    /// has the game's name takes the new one, its first source with the
    /// rest, and a source kept outside the old folder is found from the
    /// new one.</summary>
    public (string Text, IReadOnlyDictionary<string, string> Names) Moved(string from, string to, string text)
    {
        var names = new Dictionary<string, string>();
        if (Try(text) is not { } root) return (text, names);
        var (old, name) = (NameOf(from), NameOf(to));
        var changes = new List<(int, int, string)>();
        void Set(JsonPlace? place, string value)
        {
            if (place is not null && place.Text != value) changes.Add((place.Start, place.End, JsonPlace.Quoted(value)));
        }
        if (root["name"] is { } title && title.Text == old) Set(title, name);
        if (Export(root) is { } export)
        {
            if (export["name"]?.Text == old) Set(export["name"], name);
            if (export["output"]?.Text is { } output && Path.GetFileNameWithoutExtension(output) == old)
                Set(export["output"], output[..(output.LastIndexOf('/') + 1)] + name + Path.GetExtension(output));
        }
        var entries = Entries(root);
        foreach (var entry in entries)
        {
            if (entry.Name.Replace('\\', '/').StartsWith("../", StringComparison.Ordinal) && GameFiles.Placed(Path.GetDirectoryName(from)!, entry.Name) is { } outside)
                Set(entry.Place, NameFor(to, outside));
            else if (Same(entry.Name, old + extension) && !entries.Any(e => Same(e.Name, name + extension)))
            {
                Set(entry.Place, name + extension);
                names[entry.Name] = name + extension;
            }
        }
        return (Splice(text, [.. changes]), names);
    }

    /// <summary>A game is called what its folder is.</summary>
    public string NameOf(string project) => Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(project))) is { Length: > 0 } name ? name : "Untitled";

    /// <summary>The project of a game of one source, on the library or on
    /// nothing.</summary>
    /// <param name="format">What it is made into, or null for the
    /// usual.</param>
    public string New(string name, bool library, string? format = null)
    {
        var settings = Defaults with { Dialog = format ?? Defaults.Dialog };
        var text = new StringBuilder("{\n").Append($"  \"name\": {JsonPlace.Quoted(name)},\n  \"sources\": {{\n    \"main\": [{JsonPlace.Quoted(name + extension)}]");
        if (library) text.Append($",\n    \"debug\": [\"{LibraryFolder}/{Debugging}\"],\n    \"library\": [\"{LibraryFolder}/{Library}\"]");
        return text.Append($"\n  }},\n  \"exports\": {ExportText(name, settings.Extension, settings.Dialog!, "false")}\n}}\n").ToString();
    }

    /// <summary>Why a project can't be opened, or null when it can.</summary>
    public string? Trouble(string project, string text)
    {
        try { JsonPlace.Read(text); }
        catch (JsonException e) { return Mistake(e); }
        return Survey(project, text, _ => null).Files.Count == 0 ? $"{FileName} names no source that is there." : null;
    }

    /// <summary>What is wrong with a text that is not JSON. The library
    /// says where in a way of its own at the end.</summary>
    public string Mistake(JsonException e)
    {
        var said = e.Message;
        if (said.IndexOf(" LineNumber:", StringComparison.Ordinal) is > 0 and var end) said = said[..end];
        return $"{FileName}, line {(e.LineNumber ?? 0) + 1}: {said}";
    }
}
