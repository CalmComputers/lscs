namespace Lightspeed.Intfic;

/// <summary>A game's own files, and the ones it names that are not there
/// yet and are its own to make.</summary>
internal sealed record GameContents(List<string> Files, List<string> Missing);

/// <summary>A place in a source that puts another file in the game: the
/// file's name, extension and all, and the text that says so.</summary>
internal sealed record Inclusion(string Name, int Start, int End);

/// <summary>What the languages with several files share.</summary>
internal static class GameFiles
{
    /// <summary>A name in full, or null when it is not one.</summary>
    public static string? Placed(string folder, string name)
    {
        try { return Path.GetFullPath(Path.Combine(folder, name)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    /// <summary>Whether a path is one we would make a file at: in the
    /// game's folder, and with a name a file can have.</summary>
    public static bool IsInside(string folder, string path)
    {
        var name = Path.GetRelativePath(folder, path);
        return !Path.IsPathRooted(name) && name.Split('\\', '/').All(part => part.Length > 0 && part != ".." && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
    }

    /// <summary>A text without part of it, and without the line it was on
    /// when nothing else is.</summary>
    public static string Cut(string text, int start, int end)
    {
        var line = text.LastIndexOf('\n', Math.Max(0, start - 1)) + 1;
        if (line > start) line = start;
        var next = text.IndexOf('\n', end);
        if (string.IsNullOrWhiteSpace(text[line..start]) && string.IsNullOrWhiteSpace(text[end..(next < 0 ? text.Length : next)]))
            (start, end) = (line, next < 0 ? text.Length : next + 1);
        return text[..start] + text[end..];
    }
}

/// <summary>A language with no project file: a game is its main source,
/// which is the project, and what that includes.</summary>
internal abstract class IncludingLanguage : GameLanguage
{
    public override bool HasFiles => true;

    /// <summary>The files a source includes, in order.</summary>
    protected abstract IEnumerable<Inclusion> Inclusions(string text);

    /// <summary>The folder the names in a file are looked up from.</summary>
    protected abstract string From(string project, string file);

    /// <summary>The folder with the library's files, given the main
    /// source and what fetches the language's own copy; or null when it
    /// can't be had, and so nothing is known to be missing.</summary>
    protected abstract string? LibraryOf(string main, Func<string?> library);

    /// <summary>The main source with another file included in it.</summary>
    /// <param name="name">From the game's folder, with forward slashes.</param>
    public abstract string With(string main, string name);

    /// <summary>A source of the game with nothing in it that includes
    /// the file at a path.</summary>
    public string Without(string project, string file, string text, string path)
    {
        var folder = From(project, file);
        foreach (var inclusion in Inclusions(text).Reverse())
            if (path.Equals(GameFiles.Placed(folder, inclusion.Name), StringComparison.OrdinalIgnoreCase))
                text = GameFiles.Cut(text, inclusion.Start, inclusion.End);
        return text;
    }

    /// <summary>The main source, then the rest in the order they are
    /// first read in.</summary>
    public override GameContents Survey(string project, string text, Func<string, string?> open, Func<string?> library)
    {
        var home = Path.GetDirectoryName(project)!;
        var contents = new GameContents([project], []);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { project };
        void Follow(string file, string source)
        {
            var folder = From(project, file);
            foreach (var inclusion in Inclusions(source))
            {
                if (GameFiles.Placed(folder, inclusion.Name) is not { } path || seen.Contains(path)) continue;
                var there = open(path);
                if (there is not null || File.Exists(path))
                {
                    seen.Add(path);
                    contents.Files.Add(path);
                    Follow(path, there ?? TextOf(path));
                }
                // One that is in the main folder was meant, and named
                // wrongly from here, which is for the compiler to say.
                else if (FileExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) && GameFiles.IsInside(home, path)
                    && !(GameFiles.Placed(home, inclusion.Name) is { } main && (open(main) is not null || File.Exists(main)))
                    && LibraryOf(text, library) is { } folderOfLibrary && Completer.Find([folderOfLibrary], inclusion.Name) is null)
                {
                    seen.Add(path);
                    contents.Missing.Add(path);
                }
            }
        }
        Follow(project, text);
        return contents;
    }

    private string TextOf(string path)
    {
        try { return Read(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }
}
