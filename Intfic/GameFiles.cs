namespace Lightspeed.Intfic;

/// <summary>A game's own files, and the ones it names that are not there
/// yet and are its own to make.</summary>
internal sealed record GameContents(List<string> Files, List<string> Missing)
{
    /// <summary>Whether that could be told at all: not from a project
    /// file that is only half typed.</summary>
    public bool Known { get; init; } = true;
}

/// <summary>A file of a game as it is loaded: its name from the game's
/// folder, where it is on disk if it is, and its text.</summary>
internal sealed record LoadedFile(string Name, string? Path, string Text);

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

/// <summary>A language whose project is a file that lists the sources:
/// TADS 3 and Dialog. What puts a file in the game or takes it out is an
/// edit of that file's text.</summary>
internal abstract class ListingLanguage : GameLanguage
{
    public override bool HasFiles => true;
    public override bool HasProjectFile => true;

    /// <summary>What the order of the files does, for the list's help.</summary>
    public abstract string OrderHelp { get; }

    /// <summary>The files a new game starts with, its project file
    /// last.</summary>
    public abstract List<LoadedFile> Begin(string name, GameTemplate template, string source);

    /// <summary>The files of a game made around a source that is in
    /// none, its project file last.</summary>
    /// <param name="project">Where the project is to be, or null when it
    /// has no place yet.</param>
    public abstract List<LoadedFile> Around(string? project, string source);

    /// <summary>The project file's text for a project going from one
    /// place to another, and any of its files that take other names
    /// there.</summary>
    public abstract (string Text, IReadOnlyDictionary<string, string> Names) Moved(string from, string to, string text);

    /// <summary>Whether the project file lists a file by its own name, so
    /// that it can be taken out or moved.</summary>
    public abstract bool Lists(string project, string text, string path);

    /// <summary>Why a file that is in the game, and is not listed by
    /// name, is in it.</summary>
    public abstract string WhyIn(string name);

    /// <summary>Why a file can't be put in the game, or null when it can.</summary>
    public abstract string? Refusal(string path);

    /// <summary>The folder a new file goes in.</summary>
    public virtual string FolderForNew(string project, string text) => Path.GetDirectoryName(project)!;

    public abstract string Add(string project, string text, string path);
    public abstract string Remove(string project, string text, string path);

    /// <summary>Exchange the places of two files, or null when they can't
    /// be.</summary>
    public abstract string? Swap(string project, string text, string one, string other);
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
