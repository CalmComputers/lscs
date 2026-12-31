using System.Text;
using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>A TADS 3 project's makefile, the ".t3m": t3make's options,
/// then the sources and libraries in the order they are linked, then
/// "-res" and the files to bundle. TADS Workbench reads the same one and
/// keeps its own settings in "[Config:...]" sections at the end. Changes
/// are edits of its text, so that what we do not know of stays.</summary>
internal static partial class TadsProject
{
    public const string Extension = ".t3m";

    public static bool IsProject(string path) => Has(path, Extension);
    public static bool IsSource(string path) => Has(path, ".t");
    public static bool IsHeader(string path) => Has(path, ".h");
    public static bool IsLibrary(string path) => Has(path, ".tl");

    private static bool Has(string path, string extension) => Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>A source or a library, as the makefile names it, and the
    /// span of text that says so, flag and all.</summary>
    internal sealed record Module(string Name, bool Library, int Start, int End, int NameStart);

    private readonly record struct Token(string Text, int Start, int End);

    /// <summary>The words of a makefile as t3make reads them: "#" opens
    /// a comment at the start of a line only, a quoted word may hold
    /// spaces and has its quotes doubled, and a config section is not
    /// t3make's to read.</summary>
    private static List<Token> Tokens(string text)
    {
        var tokens = new List<Token>();
        for (var start = 0; start < text.Length;)
        {
            var end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;
            var at = start;
            while (at < end && char.IsWhiteSpace(text[at])) at++;
            if (string.Compare(text, at, "[config:", 0, 8, StringComparison.OrdinalIgnoreCase) == 0) break;
            if (at < end && text[at] == '#') at = end;
            while (at < end)
            {
                while (at < end && char.IsWhiteSpace(text[at])) at++;
                if (at >= end) break;
                var from = at;
                var word = new StringBuilder();
                if (text[at] == '"')
                    for (at++; at < end; at++)
                    {
                        if (text[at] == '"' && (++at >= end || text[at] != '"')) break;
                        word.Append(text[at]);
                    }
                else
                    for (; at < end && !char.IsWhiteSpace(text[at]); at++) word.Append(text[at]);
                tokens.Add(new Token(word.ToString(), from, at));
            }
            start = end + 1;
        }
        return tokens;
    }

    /// <summary>Whether an option takes a word, and how long the option
    /// is: the word may follow on directly.</summary>
    private static int Takes(string option) => option switch
    {
        ['-', 'f' or 'D' or 'U' or 'I' or 'o', ..] => 2,
        ['-', 'O', 's', ..] or ['-', 'c', 's', ..] or ['-', 'w', '+' or '-', ..] => 3,
        ['-', 'F', not 'C', ..] => 3,
        "-statprefix" => 11,
        _ => 0,
    };

    /// <summary>A makefile taken apart: options each with its word, the
    /// modules, the words of the module list as written (which has "-x"
    /// to leave a library's file out), and the resources.</summary>
    internal sealed record Parts(List<(string Option, string? Word, int Start, int End)> Options, List<Module> Modules,
        List<string> ModuleWords, List<string> Resources, int ModulesEnd);

    internal static Parts Read(string text)
    {
        var tokens = Tokens(text);
        var parts = new Parts([], [], [], [], 0);
        var i = 0;
        static bool Opens(string word) => word is "-source" or "-lib" or "-res";
        for (; i < tokens.Count && tokens[i].Text.StartsWith('-') && !Opens(tokens[i].Text); i++)
        {
            var (option, start, end) = tokens[i];
            string? word = null;
            if (Takes(option) is > 0 and var length)
            {
                if (option.Length > length) (option, word) = (option[..length], option[length..]);
                else if (i + 1 < tokens.Count) (word, end) = (tokens[++i].Text, tokens[i].End);
            }
            parts.Options.Add((option, word, start, end));
        }
        var last = i > 0 ? tokens[i - 1].End : 0;
        for (; i < tokens.Count && tokens[i].Text != "-res"; i++)
        {
            var (word, start, end) = tokens[i];
            parts.ModuleWords.Add(word);
            var library = IsLibrary(word);
            if (word is "-source" or "-lib" or "-x" && i + 1 < tokens.Count)
            {
                library = word == "-lib";
                var named = tokens[++i];
                parts.ModuleWords.Add(named.Text);
                last = named.End;
                if (word != "-x") parts.Modules.Add(new Module(named.Text, library, start, named.End, named.Start));
                continue;
            }
            last = end;
            parts.Modules.Add(new Module(word, library, start, end, start));
        }
        if (i < tokens.Count) parts.Resources.AddRange(tokens.Skip(i + 1).Select(t => t.Text));
        return parts with { ModulesEnd = last };
    }

    private static string Quoted(string word) => word.Any(c => char.IsWhiteSpace(c) || c == '"') ? $"\"{word.Replace("\"", "\"\"")}\"" : word;

    // ── The game's own files ──

    /// <summary>Where a source is on disk, when it is one of the game's
    /// own: under the project, or in a folder the makefile adds. Null for
    /// one of the system library's.</summary>
    private static string? Find(string folder, Parts parts, string name)
    {
        if (Path.GetExtension(name).Length == 0) name += ".t";
        foreach (var place in parts.Options.Where(o => o.Option == "-Fs").Select(o => o.Word ?? "").Prepend(""))
        {
            try
            {
                var path = Path.GetFullPath(Path.Combine(folder, place, name));
                if (File.Exists(path)) return path;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    public static List<string> Files(string project, string text) => Survey(project, text, _ => null).Files;

    /// <summary>The game's own sources in the order they are linked,
    /// then those that others include, then the headers: the included
    /// ones, and any beside the project.</summary>
    /// <param name="open">The text of a file as it is in the editor, or
    /// null for one to be read from disk.</param>
    public static GameContents Survey(string project, string text, Func<string, string?> open)
    {
        var same = StringComparer.OrdinalIgnoreCase;
        var folder = Path.GetDirectoryName(project)!;
        var parts = Read(text);
        List<string> files = [], missing = [];
        IEnumerable<string> Folders(string option) => parts.Options.Where(o => o.Option == option).Select(o => o.Word).OfType<string>();
        string? Look(IEnumerable<string> places, string name) => places.Select(p => GameFiles.Placed(Path.Combine(folder, p), name)).OfType<string>()
            .FirstOrDefault(p => missing.Contains(p, same) || open(p) is not null || File.Exists(p));
        void Want(string place, string name)
        {
            if (GameFiles.Placed(Path.Combine(folder, place), name) is { } path && GameFiles.IsInside(folder, path)) missing.Add(path);
        }

        foreach (var module in parts.Modules.Where(m => !m.Library))
        {
            var name = Path.GetExtension(module.Name).Length == 0 ? module.Name + ".t" : module.Name;
            if (Look(Folders("-Fs").Prepend(""), name) is { } path) files.Add(path);
            // A word with no flag may be a slip in an option.
            else if (module.NameStart > module.Start && IsSource(name)
                && Completer.Find(TadsCompiler.LibraryFolders(parts), name) is null) Want("", name);
        }

        List<string> headers = !Directory.Exists(folder) ? [] : [.. Directory.EnumerateFiles(folder, "*.h").Where(IsHeader)];
        var seen = files.Concat(headers).ToHashSet(same);
        var reading = new Queue<string>(files.Concat(headers));
        List<string>? library = null;
        while (reading.TryDequeue(out var file))
        {
            var beside = Path.GetDirectoryName(file)!;
            foreach (var (name, quoted) in Includes(open(file) ?? TextOf(file)))
            {
                // Where t3make looks, and in this order.
                if (Look(quoted ? Folders("-I").Prepend(beside) : Folders("-I"), name) is { } found)
                {
                    if (!seen.Add(found)) continue;
                    (IsHeader(found) ? headers : files).Add(found);
                    reading.Enqueue(found);
                }
                // One that is in the main folder was meant, and named
                // wrongly from here, which is for the compiler to say.
                else if (quoted && (IsHeader(name) || IsSource(name)) && Look([""], name) is null
                    && Completer.Find(library ??= [TadsCompiler.IncludeFolder, .. Libraries(parts, folder, _ => false).Folders.Where(f => !same.Equals(f, folder))], name) is null)
                    Want(beside, name);
            }
        }
        return new GameContents([.. files.Concat(headers.Order(same)).Distinct(same).Except(missing, same)], missing);
    }

    private static string TextOf(string path)
    {
        try { return ReadFile(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>What a source includes, comments and strings aside.</summary>
    private static IEnumerable<(string Name, bool Quoted)> Includes(string text)
    {
        foreach (Match at in IncludeStart().Matches(Tads3Language.Blanked(text)))
            if (Included().Match(text, at.Index) is { Success: true } match)
                yield return match.Groups["own"] is { Success: true } own ? (own.Value, true) : (match.Groups["library"].Value, false);
    }

    /// <summary>Whether a file is one the makefile lists, rather than one
    /// that is only included or a header.</summary>
    public static bool Lists(string project, string text, string path) => ModuleOf(project, Read(text), path) is not null;

    /// <summary>The sources the makefile's modules and libraries come to,
    /// and the folders includes are looked for in.</summary>
    /// <param name="skip">Modules to pass over, by name.</param>
    /// <param name="read">Given the library files these came from.</param>
    internal static (List<string> Files, List<string> Folders) Libraries(Parts parts, string? home, Func<string, bool> skip, List<string>? read = null)
    {
        IEnumerable<string> Words(string option) => parts.Options.Where(o => o.Option == option).Select(o => o.Word).OfType<string>();
        var own = home is null ? new List<string>() : [home];
        string At(string word) => home is null ? word : Path.Combine(home, word);
        List<string> places = [.. own, .. Words("-Fs").Select(At), .. TadsCompiler.LibraryFolders(parts)];
        List<string> folders = [.. own, .. Words("-I").Select(At), TadsCompiler.IncludeFolder];
        var defines = new Dictionary<string, string>();
        foreach (var define in Words("-D"))
            if (define.Split('=', 2) is [var name, var value]) defines[name] = value;

        var files = new List<string>();
        void Take(IEnumerable<string> from, string name, bool library, int depth)
        {
            var extension = library ? ".tl" : ".t";
            if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name += extension;
            if (Completer.Find(from, name) is not { } path) return;
            if (!library) { files.Add(path); return; }
            if (depth > 8) return;
            read?.Add(path);
            var folder = Path.GetDirectoryName(path)!;
            folders.Add(folder);
            string[] lines;
            try { lines = File.ReadAllLines(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            foreach (var line in lines)
                if (LibraryLine().Match(line) is { Success: true } match)
                    Take([folder], MacroUse().Replace(match.Groups["name"].Value, m => defines.GetValueOrDefault(m.Groups["name"].Value, "")),
                        match.Groups["kind"].Value == "library", depth + 1);
        }
        foreach (var module in parts.Modules)
            if (!skip(module.Name)) Take(places, module.Name, module.Library, 0);
        return (files, folders);
    }

    /// <summary>The libraries in the game that are the author's: what
    /// their files come to, and the headers beside those.</summary>
    public static OwnLibrary Own(string project, string text)
    {
        var home = Path.GetDirectoryName(project)!;
        var parts = Read(text);
        var read = new List<string>();
        var sources = Libraries(parts with { Modules = [.. parts.Modules.Where(m => m.Library)] }, home, _ => false, read).Files;
        read.RemoveAll(TadsCompiler.IsOurs);
        var same = StringComparer.OrdinalIgnoreCase;
        var folders = read.Select(p => Path.GetDirectoryName(p)!).Distinct(same).ToList();
        // One kept loose in the game's folder has the game's headers beside it.
        var headers = folders.Where(f => !same.Equals(f, home)).SelectMany(f => Directory.EnumerateFiles(f, "*.h")).Where(IsHeader);
        return new([.. read.Concat(sources.Where(s => !TadsCompiler.IsOurs(s))).Concat(headers).Distinct(same)], folders);
    }

    /// <summary>What it takes to give the game its own copy of any library
    /// it uses of ours: the folders to copy into the game's, and the
    /// makefile then. One at the root of t3make's folder, such as
    /// "system", is no folder to copy.</summary>
    public static (List<(string From, string Name)> Folders, string Text) Customized(string project, string text)
    {
        var home = Path.GetDirectoryName(project)!;
        var parts = Read(text);
        List<string> places = [home, .. parts.Options.Where(o => o.Option == "-Fs").Select(o => Path.Combine(home, o.Word ?? "")), .. TadsCompiler.LibraryFolders(parts)];
        var folders = new List<(string From, string Name)>();
        var changes = new List<(int Start, int End, string Word)>();
        // The libraries first, which say what is copied; then a source
        // from the same folder, an extension, comes from the copy too.
        foreach (var module in parts.Modules.OrderBy(m => !m.Library))
        {
            var extension = module.Library ? ".tl" : ".t";
            if (Completer.Find(places, module.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? module.Name : module.Name + extension) is not { } path) continue;
            if (!TadsCompiler.IsOurs(path)) continue;
            var root = path.StartsWith(TadsCompiler.UserLibraryFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? TadsCompiler.UserLibraryFolder : TadsCompiler.LibraryFolder;
            var name = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (name.IndexOf('/') is not (> 0 and var slash)) continue;
            var folder = (Path.Combine(root, name[..slash]), name[..slash]);
            if (!folders.Contains(folder))
            {
                if (!module.Library) continue;
                folders.Add(folder);
            }
            if (!module.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name = name[..^extension.Length];
            if (!name.Equals(module.Name.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)) changes.Add((module.NameStart, module.End, Quoted(name)));
        }
        foreach (var (start, end, word) in changes.OrderByDescending(c => c.Start)) text = text[..start] + word + text[end..];
        return (folders, text);
    }

    /// <summary>The makefile with a library put in place of those it can't
    /// be used with, which are the ones with a source of the same name as
    /// one of its own: the compiler takes only one of a name. Null when
    /// there is none.</summary>
    public static (string Old, string Text)? Replacing(string project, string text, string path)
    {
        var home = Path.GetDirectoryName(project)!;
        var parts = Read(text);
        var name = NameFor(project, path);
        HashSet<string> Sources(string library) => Libraries(parts with { Modules = [new Module(library, true, 0, 0, 0)] }, home, _ => false).Files
            .Select(f => Path.GetFileName(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sources = Sources(name);
        var old = parts.Modules.Where(m => m.Library && Sources(m.Name).Overlaps(sources)).ToList();
        if (old.Count == 0) return null;
        foreach (var module in old.Skip(1).Reverse()) text = GameFiles.Cut(text, module.Start, module.End);
        text = $"{text[..old[0].NameStart]}{Quoted(name)}{text[old[0].End..]}";
        return (string.Join(", ", old.Select(m => m.Name)), text);
    }

    [GeneratedRegex(@"^\s*(?<kind>source|library)\s*:\s*(?<name>\S+)")]
    private static partial Regex LibraryLine();

    [GeneratedRegex(@"\$\((?<name>\w+)\)")]
    private static partial Regex MacroUse();

    [GeneratedRegex(@"^[ \t]*#[ \t]*include\b", RegexOptions.Multiline)]
    private static partial Regex IncludeStart();

    [GeneratedRegex("""\G[ \t]*#[ \t]*include[ \t]*(?:"(?<own>[^"\n]+)"|<(?<library>[^>\n]+)>)""")]
    private static partial Regex Included();

    /// <summary>The project a source belongs to: the one beside it, or a
    /// folder up, that lists it, or one further up whose own library it
    /// is in. Failing that, the one it would have
    /// under its own name, which need not be there yet; null when there
    /// is one of that name that does not list it.</summary>
    public static string? Locate(string path)
    {
        var full = Path.GetFullPath(path);
        if (IsProject(full)) return full;
        var folder = Path.GetDirectoryName(full);
        for (var up = 0; up < 4 && folder is not null; up++, folder = Path.GetDirectoryName(folder))
            if (Directory.Exists(folder))
                foreach (var project in Directory.EnumerateFiles(folder, "*" + Extension, new EnumerationOptions()).Order(StringComparer.OrdinalIgnoreCase))
                {
                    var text = File.ReadAllText(project);
                    if ((up < 2 && Files(project, text).Contains(full, StringComparer.OrdinalIgnoreCase)) || Own(project, text).Has(full)) return project;
                }
        var own = Path.ChangeExtension(full, Extension);
        return File.Exists(own) || !IsSource(full) ? null : own;
    }

    /// <summary>How the makefile names a file: from the project's
    /// folder, with the slashes it uses everywhere.</summary>
    public static string NameFor(string project, string path)
    {
        var name = Path.GetRelativePath(Path.GetDirectoryName(project)!, path).Replace('\\', '/');
        return IsSource(name) ? name[..^2] : name;
    }

    // ── Changes ──

    /// <summary>Put a source or a library after the last.</summary>
    public static string Add(string text, string name, bool library)
    {
        var at = Read(text).ModulesEnd;
        var line = $"{(library ? "-lib" : "-source")} {Quoted(name)}";
        return at == 0 ? $"{line}\n{text}" : $"{text[..at]}\n{line}{text[at..]}";
    }

    private static Module? ModuleOf(string project, Parts parts, string path) => parts.Modules.FirstOrDefault(m => !m.Library
        && path.Equals(Find(Path.GetDirectoryName(project)!, parts, m.Name), StringComparison.OrdinalIgnoreCase));

    public static string Remove(string project, string text, string path)
    {
        return ModuleOf(project, Read(text), path) is { } module ? GameFiles.Cut(text, module.Start, module.End) : text;
    }

    /// <summary>Exchange the places of two of the game's sources.</summary>
    public static string Swap(string project, string text, string one, string other)
    {
        var parts = Read(text);
        if (ModuleOf(project, parts, one) is not { } a || ModuleOf(project, parts, other) is not { } b) return text;
        if (a.Start > b.Start) (a, b) = (b, a);
        return string.Concat(text.AsSpan(0, a.Start), text.AsSpan(b.Start, b.End - b.Start), text.AsSpan(a.End, b.Start - a.End),
            string.Concat(text.AsSpan(a.Start, a.End - a.Start), text.AsSpan(b.End)));
    }

    /// <summary>The makefile for a project going from one place to
    /// another: the game it makes takes the new name, and a source, a
    /// library, or a folder to look in that is kept outside the old folder
    /// is named in full.</summary>
    public static string Moved(string from, string to, string text)
    {
        var parts = Read(text);
        var folder = Path.GetDirectoryName(from)!;
        static bool IsOutside(string? name) => name is not null && $"{name.Replace('\\', '/')}/".StartsWith("../", StringComparison.Ordinal);
        string InFull(string name) => Quoted(Path.GetFullPath(Path.Combine(folder, name)).Replace('\\', '/'));
        var changes = parts.Modules.Where(m => IsOutside(m.Name)).Select(m => (m.NameStart, m.End, InFull(m.Name)))
            .Concat(parts.Options.Where(o => o.Option is "-Fs" or "-I" && IsOutside(o.Word)).Select(o => (o.Start, o.End, $"{o.Option} {InFull(o.Word!)}"))).ToList();
        if (parts.Options.FirstOrDefault(o => o.Option == "-o") is { Word: { } made } output
            && Path.GetFileNameWithoutExtension(made).Equals(Path.GetFileNameWithoutExtension(from), StringComparison.OrdinalIgnoreCase))
            changes.Add((output.Start, output.End, $"-o {Quoted(Path.GetFileNameWithoutExtension(to) + ".t3")}"));
        foreach (var (start, end, word) in changes.OrderByDescending(c => c.Item1)) text = text[..start] + word + text[end..];
        return text;
    }

    /// <summary>A makefile for a game of one source on a library, adv3
    /// unless told otherwise. reflect is what gives an error in a running
    /// game its file and line.</summary>
    public static string New(string name, string source, TadsLibrary? library = null)
    {
        library ??= TadsLibrary.Adv3;
        var text = new StringBuilder($"-o {Quoted(name + ".t3")}\n");
        foreach (var define in library.Defines) text.Append($"-D {define}\n");
        text.Append("-FC\n-Fy obj\n-Fo obj\n\n-source reflect\n-lib system\n");
        foreach (var lib in library.Libraries) text.Append($"-lib {lib}\n");
        text.Append($"-source {Quoted(source)}\n");
        // What the library's start-up code writes; with none, nothing does.
        if (library.Libraries.Count > 0) text.Append("\n-res\nGameInfo.txt\n");
        return text.ToString();
    }

    // ── A source's character set ──

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>What a source is kept in: the set it names on its first
    /// line, or UTF-8, which we tell the compiler to expect. ASCII is
    /// read as UTF-8, which it is part of.</summary>
    private static Encoding EncodingOf(string text)
    {
        if (Charset().Match(text) is not { Success: true } match) return Utf8;
        var name = match.Groups["name"].Value.ToLowerInvariant();
        var page = CodePage().Match(name) is { Success: true } cp ? int.Parse(cp.Groups["page"].Value)
            : IsoPage().Match(name) is { Success: true } iso ? 28590 + int.Parse(iso.Groups["part"].Value)
            : name == "latin1" ? 28591 : 0;
        if (page == 0) return Utf8;
        try { return CodePagesEncodingProvider.Instance.GetEncoding(page, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback) ?? Utf8; }
        catch (Exception e) when (e is ArgumentException or NotSupportedException) { return Utf8; }
    }

    public static string ReadFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..]) return File.ReadAllText(path);
        var plain = Encoding.Latin1.GetString(bytes);
        var encoding = EncodingOf(plain);
        try { return encoding.GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { return plain; }
    }

    public static void WriteFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try { InformProject.Replace(path, text, EncodingOf(text)); }
        catch (EncoderFallbackException e)
        {
            throw new IOException($"{Path.GetFileName(path)} says its character set is {Charset().Match(text).Groups["name"].Value}, "
                + $"which has no {(e.CharUnknownHigh != 0 ? $"{e.CharUnknownHigh}{e.CharUnknownLow}" : e.CharUnknown)}. Change its first line to #charset \"utf-8\".", e);
        }
    }

    [GeneratedRegex("""\A(?:\xEF\xBB\xBF|\uFEFF)?#charset\s+"(?<name>[^"\n]+)["]""", RegexOptions.IgnoreCase)]
    private static partial Regex Charset();

    [GeneratedRegex(@"^(?:cp|windows|win)[-_]?(?<page>\d{3,4})$")]
    private static partial Regex CodePage();

    [GeneratedRegex(@"^iso(?:[-_]?8859)?[-_]?(?<part>\d{1,2})$")]
    private static partial Regex IsoPage();
}

/// <summary>What a TADS 3 game is built on: what its makefile defines,
/// and the libraries it lists after the system one.</summary>
internal sealed record TadsLibrary(IReadOnlyList<string> Defines, IReadOnlyList<string> Libraries)
{
    /// <summary>Michael Roberts' library, which comes with TADS.</summary>
    public static readonly TadsLibrary Adv3 = new(["LANGUAGE=en_us", "MESSAGESTYLE=neu"], ["adv3/adv3"]);

    /// <summary>Eric Eve's lighter one (native\get-adv3lite.ps1).</summary>
    public static readonly TadsLibrary Adv3Lite = new(["LANGUAGE=english"], ["adv3Lite/adv3Lite"]);

    /// <summary>The language alone: the game is its main().</summary>
    public static readonly TadsLibrary None = new([], []);

    /// <summary>The library a source is written for, by what it includes.</summary>
    public static TadsLibrary Of(string source) =>
        Include("advlite.h").IsMatch(source) ? Adv3Lite : Include("adv3.h").IsMatch(source) || !Include("tads.h").IsMatch(source) ? Adv3 : None;

    private static Regex Include(string header) =>
        new($"""^[ \t]*#include[ \t]*[<"]{Regex.Escape(header)}[>"]""", RegexOptions.Multiline | RegexOptions.IgnoreCase);
}
