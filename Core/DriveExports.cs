namespace Lightspeed.Core;

/// <summary>
/// Remote files on their way to another program through the Windows
/// clipboard (docs/architecture.md, section 5.10). Copying a remote
/// file fetches nothing. When something pastes it, the files come down
/// here, under their own names, in a folder for that one copy, and the
/// other program is given these paths. It may go on using them where
/// they are, so a folder is kept for a week.
/// </summary>
public sealed class DriveExports
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private readonly Drives _drives;
    private readonly object _lock = new();
    private readonly List<string> _news = new();
    private readonly List<Running> _running = new();

    private sealed class Running
    {
        public required string What { get; init; }
        public required long StartedMs { get; init; }
        public bool Announced { get; set; }
    }

    internal DriveExports(Drives drives, string directory)
    {
        _drives = drives;
        Directory = directory;
    }

    public string Directory { get; }

    /// <summary>A fetch longer than this is announced: the program that
    /// is pasting usually sits frozen and says nothing.</summary>
    public int AnnounceAfterMs { get; set; } = 1000;

    /// <summary>Local paths for the files and folders, the remote ones
    /// fetched first. Blocks, and throws when any of them fails: half a
    /// paste that looks whole is worse than none.</summary>
    public IReadOnlyList<string> Fetch(IReadOnlyList<string> paths)
    {
        var what = paths.Count == 1 ? Drives.DisplayName(paths[0]) : $"{paths.Count} items";
        var running = new Running { What = what, StartedMs = Environment.TickCount64 };
        lock (_lock)
            _running.Add(running);
        var folder = Path.Combine(Directory, Guid.NewGuid().ToString("N"));
        try
        {
            var result = new List<string>();
            foreach (var path in paths)
            {
                if (Drives.IsLocal(path))
                {
                    result.Add(path);
                    continue;
                }
                System.IO.Directory.CreateDirectory(folder);
                var local = Path.Combine(folder, Drives.DisplayName(path));
                Drives.Fold(() =>
                {
                    DriveTransfers.CopyTree(_drives, path, local, null, CancellationToken.None);
                    return true;
                });
                result.Add(local);
            }
            lock (_lock)
            {
                _running.Remove(running);
                if (running.Announced)
                    _news.Add($"Downloaded {what}");
            }
            return result;
        }
        catch (DriveException e)
        {
            lock (_lock)
            {
                _running.Remove(running);
                _news.Add($"Could not download {what}: {e.Message}");
            }
            Discard(folder);
            throw;
        }
    }

    /// <summary>What there is to say since the last call.</summary>
    public IReadOnlyList<string> Poll()
    {
        lock (_lock)
        {
            foreach (var running in _running)
            {
                if (running.Announced || Environment.TickCount64 - running.StartedMs < AnnounceAfterMs)
                    continue;
                running.Announced = true;
                _news.Add($"Downloading {running.What} to paste");
            }
            if (_news.Count == 0)
                return Array.Empty<string>();
            var news = _news.ToList();
            _news.Clear();
            return news;
        }
    }

    /// <summary>Delete what was fetched more than a week ago.</summary>
    public void Sweep()
    {
        if (!System.IO.Directory.Exists(Directory))
            return;
        var cutoff = DateTime.UtcNow - Lifetime;
        foreach (var folder in new DirectoryInfo(Directory).EnumerateDirectories())
            if (folder.CreationTimeUtc < cutoff)
                Discard(folder.FullName);
    }

    private static void Discard(string folder)
    {
        try
        {
            if (System.IO.Directory.Exists(folder))
                System.IO.Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // In use; the next sweep has another go.
        }
    }
}
