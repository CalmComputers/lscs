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

    /// <summary>The game's own sources in the order they are linked,
    /// then the headers beside the project.</summary>
    public static List<string> Files(string project, string text)
    {
        var folder = Path.GetDirectoryName(project)!;
        var parts = Read(text);
        var files = parts.Modules.Where(m => !m.Library).Select(m => Find(folder, parts, m.Name)).OfType<string>().ToList();
        if (Directory.Exists(folder))
            files.AddRange(Directory.EnumerateFiles(folder, "*.h").Where(IsHeader).Order(StringComparer.OrdinalIgnoreCase));
        return [.. files.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The project a source belongs to: the one beside it, or a
    /// folder up, that lists it. Failing that, the one it would have
    /// under its own name, which need not be there yet; null when there
    /// is one of that name that does not list it.</summary>
    public static string? Locate(string path)
    {
        var full = Path.GetFullPath(path);
        if (IsProject(full)) return full;
        var beside = Path.GetDirectoryName(full);
        foreach (var folder in new[] { beside, Path.GetDirectoryName(beside) })
            if (Directory.Exists(folder))
                foreach (var project in Directory.EnumerateFiles(folder, "*" + Extension).Order(StringComparer.OrdinalIgnoreCase))
                    if (Files(project, File.ReadAllText(project)).Contains(full, StringComparer.OrdinalIgnoreCase)) return project;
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
        if (ModuleOf(project, Read(text), path) is not { } module) return text;
        var (start, end) = (module.Start, module.End);
        // The line with it, when nothing else is on it.
        var line = text.LastIndexOf('\n', Math.Max(0, start - 1)) + 1;
        var next = text.IndexOf('\n', end);
        if (string.IsNullOrWhiteSpace(text[line..start]) && string.IsNullOrWhiteSpace(text[end..(next < 0 ? text.Length : next)]))
            (start, end) = (line, next < 0 ? text.Length : next + 1);
        return text[..start] + text[end..];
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
    /// another: the game it makes takes the new name, and a source kept
    /// outside the old folder is named in full.</summary>
    public static string Moved(string from, string to, string text)
    {
        var parts = Read(text);
        var folder = Path.GetDirectoryName(from)!;
        var changes = parts.Modules.Where(m => !m.Library && m.Name.Replace('\\', '/').StartsWith("../", StringComparison.Ordinal))
            .Select(m => (m.NameStart, m.End, Quoted(Path.GetFullPath(Path.Combine(folder, m.Name)).Replace('\\', '/')))).ToList();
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
