namespace Lightspeed.Core;

/// <summary>
/// Where everything Lightspeed keeps for a user lives: one folder,
/// <c>.lightspeed</c> in the home directory, with a folder inside it per
/// kind of thing. One place to back up, to copy to another machine, or
/// to look in when something is wrong - the Roaming and Local
/// application-data folders it replaced (19 September 2026) split the
/// same things by a distinction that only matters on a domain.
///
/// Every path Lightspeed chooses for itself (the repository CLAUDE.md,
/// section 5.2) comes from here, so the layout is this file and nothing
/// else. <see cref="MigrateFrom"/> moves the old folders' contents in,
/// once, at startup.
/// </summary>
public sealed class Profile
{
    public Profile(string root) => Root = root;

    /// <summary>This user's profile: <c>%USERPROFILE%\.lightspeed</c>.</summary>
    public static Profile User { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".lightspeed"));

    public string Root { get; }

    /// <summary>The settings documents, one JSON file each.</summary>
    public string Settings => Path.Combine(Root, "settings");

    /// <summary>Programs' own files, a folder per settings key
    /// (<see cref="ProgramContext.DataDirectory"/>).</summary>
    public string Data => Path.Combine(Root, "data");

    /// <summary>The installed-programs layout (section 4.6).</summary>
    public string Programs => Path.Combine(Root, "programs");

    /// <summary>Packages on their way to being installed.</summary>
    public string Downloads => Path.Combine(Root, "downloads");

    /// <summary>The remote-drive cache (section 5.4). Safe to delete.</summary>
    public string DriveCache => Path.Combine(Root, "cache", "drives");

    /// <summary>rclone's binary, its encrypted config, and the config's
    /// password (section 5.7).</summary>
    public string Rclone => Path.Combine(Root, "rclone");

    /// <summary>Embedding models, a folder each, fetched on first use
    /// (Core/Embeddings.cs). Safe to delete: they are fetched again.</summary>
    public string Models => Path.Combine(Root, "models");

        /// <summary>The indexing log and the crash report.</summary>
    public string Logs => Path.Combine(Root, "logs");

    /// <summary>The application-data folders used before this one.</summary>
    public static string OldRoaming => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lightspeed");

    public static string OldLocal => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lightspeed");

    /// <summary>
    /// Move what the old folders hold into this layout. Every move is
    /// "only if the destination is not there", so it is safe to run at
    /// every startup, a second run is a few existence checks, and
    /// nothing already in the new layout is ever overwritten. A move
    /// that fails leaves its source where it was and is reported; the
    /// old folders are removed once they are empty. Returns what went
    /// wrong, in words for a log.
    /// </summary>
    public IReadOnlyList<string> MigrateFrom(string oldRoaming, string oldLocal)
    {
        var problems = new List<string>();
        if (Directory.Exists(oldRoaming))
        {
            // rclone's folder first, so its config can land inside it.
            Move(Path.Combine(oldRoaming, "rclone"), Rclone, problems);
            Move(Path.Combine(oldRoaming, "rclone.conf"), Path.Combine(Rclone, "rclone.conf"), problems);
            Move(Path.Combine(oldRoaming, "rclone.pass"), Path.Combine(Rclone, "rclone.pass"), problems);
            Move(Path.Combine(oldRoaming, "drive-cache"), DriveCache, problems);
            Move(Path.Combine(oldRoaming, "index.log"), Path.Combine(Logs, "index.log"), problems);
            foreach (var file in Entries(Directory.EnumerateFiles, oldRoaming, problems))
            {
                // Settings documents and their .corrupt sidecars.
                var name = Path.GetFileName(file);
                if (name.Contains(".json", StringComparison.OrdinalIgnoreCase))
                    Move(file, Path.Combine(Settings, name), problems);
            }
            // What is left is programs' data, a folder per settings key.
            // The two above stay out of it even when their move was
            // skipped: they are not a program's.
            foreach (var directory in Entries(Directory.EnumerateDirectories, oldRoaming, problems))
                if (Path.GetFileName(directory) is not ("rclone" or "drive-cache"))
                    Move(directory, Path.Combine(Data, Path.GetFileName(directory)), problems);
            RemoveIfEmpty(oldRoaming);
        }
        if (Directory.Exists(oldLocal))
        {
            Move(Path.Combine(oldLocal, "programs"), Programs, problems);
            Move(Path.Combine(oldLocal, "downloads"), Downloads, problems);
            Move(Path.Combine(oldLocal, "rclone"), Rclone, problems);
            Move(Path.Combine(oldLocal, "crash.txt"), Path.Combine(Logs, "crash.txt"), problems);
            // Road kept its presets here rather than under its data folder.
            Move(Path.Combine(oldLocal, "road", "presets"), Path.Combine(Data, "road", "presets"), problems);
            RemoveIfEmpty(Path.Combine(oldLocal, "road"));
            RemoveIfEmpty(oldLocal);
        }
        return problems;
    }

    private static List<string> Entries(
        Func<string, IEnumerable<string>> enumerate, string directory, List<string> problems)
    {
        try
        {
            return enumerate(directory).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problems.Add($"Could not read {directory}: {e.Message}");
            return new List<string>();
        }
    }

    private static void Move(string from, string to, List<string> problems)
    {
        var isDirectory = Directory.Exists(from);
        if (!isDirectory && !File.Exists(from))
            return;
        if (Directory.Exists(to) || File.Exists(to))
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (!isDirectory)
            {
                File.Move(from, to);
                return;
            }
            try
            {
                Directory.Move(from, to);
            }
            catch (IOException) when (!SameVolume(from, to))
            {
                // A rename cannot cross volumes: copy, then remove. The
                // copy goes to a staging name so a half-made tree is
                // never mistaken for a finished one.
                var staging = to + ".moving";
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
                CopyTree(from, staging);
                Directory.Move(staging, to);
                Directory.Delete(from, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problems.Add($"Could not move {from} to {to}: {e.Message}");
        }
    }

    private static bool SameVolume(string a, string b) => string.Equals(
        Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)),
        StringComparison.OrdinalIgnoreCase);

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var directory in Directory.EnumerateDirectories(from))
            CopyTree(directory, Path.Combine(to, Path.GetFileName(directory)));
    }

    private static void RemoveIfEmpty(string directory)
    {
        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
