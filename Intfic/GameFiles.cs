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

/// <summary>A library of the author's that a game uses in place of ours,
/// or beside it: its files, and the folders they are in.</summary>
internal sealed record OwnLibrary(List<string> Files, List<string> Folders)
{
    public bool Has(string path) => Files.Contains(path, StringComparer.OrdinalIgnoreCase);
}

/// <summary>What the languages with several files share.</summary>
internal static class GameFiles
{
    /// <summary>Copy a folder and all that is in it, over what is there.
    /// The files keep their dates.</summary>
    public static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var there = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(there)!);
            File.Copy(file, there, overwrite: true);
        }
    }

    /// <summary>Copy a folder to a place with nothing there, all of it or
    /// none.</summary>
    public static void CopyWhole(string from, string to)
    {
        var part = to + ".copying";
        try
        {
            if (Directory.Exists(part)) Directory.Delete(part, recursive: true);
            CopyFolder(from, part);
            Directory.Move(part, to);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { if (Directory.Exists(part)) Directory.Delete(part, recursive: true); }
            catch (Exception also) when (also is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Bring along what a game keeps of its own library in its
    /// folder, when it is saved in another.</summary>
    public static void CopyLibrary(OwnLibrary library, string from, string to)
    {
        if (from.Equals(to, StringComparison.OrdinalIgnoreCase)) return;
        var copied = new List<string>();
        foreach (var folder in library.Folders.Where(f => !f.Equals(from, StringComparison.OrdinalIgnoreCase) && IsInside(from, f)).OrderBy(f => f.Length))
        {
            if (copied.Any(c => folder.StartsWith(c + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) continue;
            copied.Add(folder);
            CopyFolder(folder, Path.Combine(to, Path.GetRelativePath(from, folder)));
        }
        foreach (var file in library.Files.Where(f => IsInside(from, f) && !copied.Any(c => f.StartsWith(c + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))))
        {
            var there = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(there)!);
            File.Copy(file, there, overwrite: true);
        }
    }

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

    /// <summary>The project file with a library in place of what it can't
    /// be used with, and what that is called there; or null when it can go
    /// in beside the rest.</summary>
    public virtual (string Old, string Text)? Replacing(string project, string text, string path) => null;

    /// <summary>Exchange the places of two files, or null when they can't
    /// be.</summary>
    public abstract string? Swap(string project, string text, string one, string other);
}

/// <summary>A language with no project file: a game is its main source,
/// which is the project, and what that includes.</summary>
internal abstract class IncludingLanguage : GameLanguage
{
    /// <summary>The files a source includes, in order.</summary>
    protected abstract IEnumerable<Inclusion> Inclusions(string text);

    /// <summary>The folder the names in a file are looked up from.</summary>
    protected abstract string From(string project, string file);

    /// <summary>The file a name in another is of, or null when it can't
    /// be one.</summary>
    protected virtual string? Resolve(string project, string file, string name) => GameFiles.Placed(From(project, file), name);

    /// <summary>Whether a file that is named and isn't there is one to
    /// make, by its place and its kind.</summary>
    protected virtual bool CanMake(string project, string path) =>
        FileExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) && GameFiles.IsInside(Path.GetDirectoryName(project)!, path);

    /// <summary>The folders with the library's files, given the project,
    /// its text, and what fetches the language's own copy; or null when
    /// they can't be had, and so nothing is known to be missing.</summary>
    protected abstract IReadOnlyList<string>? LibrariesOf(string project, string main, Func<string?> library);

    /// <summary>The main source for a game going from one place to
    /// another.</summary>
    public virtual string Moved(string from, string to, string main) => main;

    /// <summary>The main source with another file included in it.</summary>
    /// <param name="name">From the game's folder, with forward slashes.</param>
    public abstract string With(string main, string name);

    /// <param name="text">What is in the file.</param>
    public virtual string With(string main, string name, string text) => With(main, name);

    /// <summary>A source of the game with nothing in it that includes
    /// the file at a path.</summary>
    public string Without(string project, string file, string text, string path)
    {
        foreach (var inclusion in Inclusions(text).Reverse())
            if (path.Equals(Resolve(project, file, inclusion.Name), StringComparison.OrdinalIgnoreCase))
                text = GameFiles.Cut(text, inclusion.Start, inclusion.End);
        return text;
    }

    /// <summary>The main source, then the rest in the order they are
    /// first read in.</summary>
    public override GameContents Survey(string project, string text, Func<string, string?> open, Func<string?> library)
    {
        var home = Path.GetDirectoryName(project)!;
        var first = MainOf(project);
        var contents = new GameContents([first], []);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { first };
        void Follow(string file, string source)
        {
            foreach (var inclusion in Inclusions(source))
            {
                if (Resolve(project, file, inclusion.Name) is not { } path || seen.Contains(path)) continue;
                var there = open(path);
                if (there is not null || File.Exists(path))
                {
                    seen.Add(path);
                    contents.Files.Add(path);
                    Follow(path, there ?? TextOf(path));
                }
                else if (CanMake(project, path)
                    // One that is in the main folder was meant, and named
                    // wrongly from here, which is for the compiler to say.
                    && !(GameFiles.Placed(home, inclusion.Name) is { } main && (open(main) is not null || File.Exists(main)))
                    && LibrariesOf(project, text, library) is { } libraries && Completer.Find(libraries, inclusion.Name) is null)
                {
                    seen.Add(path);
                    contents.Missing.Add(path);
                }
            }
        }
        Follow(first, text);
        return contents;
    }

    private string TextOf(string path)
    {
        try { return Read(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }
}
