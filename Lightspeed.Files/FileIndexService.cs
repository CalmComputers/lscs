using System.Collections.Concurrent;

namespace Lightspeed.Files;

/// <summary>What the index knows about a path. Unknown means the index
/// cannot answer right now (still building, or outside its roots) —
/// deliberately distinct from Missing.</summary>
public enum PathState
{
    Unknown,
    Missing,
    File,
    Directory,
}

/// <summary>A name-index match.</summary>
public sealed record IndexHit(string Path, string Name, bool IsDirectory);

/// <summary>
/// The in-RAM name index behind filesystem search and the directory
/// pane. One background build enumerates the roots into a parent-linked
/// node forest, swapped in whole; FileSystemWatchers then keep it live,
/// and file operations write through synchronously so the UI never
/// waits on a watcher event. Paths are derived by walking parents, so
/// a directory rename is a single name change; deletions tombstone and
/// unlink (no compaction — the waste is bounded by deletions per
/// session, and the index rebuilds every launch). Nothing persists.
///
/// Thread model: queries take a read lock and are safe from any
/// thread (search workers); mutations take the write lock. Readiness
/// announcements queue up for the app thread to drain and speak.
/// </summary>
public sealed class FileIndexService : IDisposable
{
    private sealed class Node
    {
        public required string Name;
        public required int Parent;
        public required bool IsDirectory;
        public List<int>? Children;
        public bool Deleted;
    }

    private readonly IReadOnlyList<string> _roots;
    private readonly ReaderWriterLockSlim _lock = new();
    private readonly ConcurrentQueue<string> _announcements = new();
    private readonly List<FileSystemWatcher> _watchers = new();

    private List<Node> _nodes = new();
    private Dictionary<string, int> _directories = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _ready;
    private bool _disposed;

    public FileIndexService(IReadOnlyList<string>? roots = null) =>
        _roots = roots ?? DefaultRoots();

    private static IReadOnlyList<string> DefaultRoots() => DriveInfo.GetDrives()
        .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
        .Select(d => d.RootDirectory.FullName)
        .ToList();

    public bool IsReady => _ready;

    /// <summary>Kicks off the background build; returns immediately.
    /// When the build finishes, a readiness announcement queues and
    /// the watchers start.</summary>
    public void Start()
    {
        var thread = new Thread(BuildAndWatch) { IsBackground = true, Name = "file-index" };
        thread.Start();
    }

    /// <summary>Queued speech for the app thread — readiness, watcher
    /// trouble. Drain from a ticker and announce.</summary>
    public IReadOnlyList<string> DrainAnnouncements()
    {
        if (_announcements.IsEmpty)
            return Array.Empty<string>();
        var drained = new List<string>();
        while (_announcements.TryDequeue(out var message))
            drained.Add(message);
        return drained;
    }

    // ── Queries ──

    /// <summary>Name search: a substring pass first, a fuzzy pass only
    /// when substring finds nothing. Returns up to <paramref name="cap"/>
    /// raw hits in index order — ranking is the caller's. With
    /// <paramref name="underDirectory"/>, only hits inside that
    /// directory (recursively) count, so the cap is spent inside the
    /// scope. Empty until the index is ready. Safe from any thread.</summary>
    public IReadOnlyList<IndexHit> Search(
        string query, int cap, CancellationToken cancellation, string? underDirectory = null)
    {
        if (!_ready || query.Length == 0 || cap <= 0)
            return Array.Empty<IndexHit>();

        _lock.EnterReadLock();
        try
        {
            int? scope = null;
            if (underDirectory is not null)
            {
                if (!_directories.TryGetValue(NormalizeDir(underDirectory), out var scopeIndex))
                    return Array.Empty<IndexHit>();
                scope = scopeIndex;
            }
            var hits = new List<IndexHit>();
            Scan(hits, cap, cancellation, scope,
                name => name.Contains(query, StringComparison.OrdinalIgnoreCase));
            if (hits.Count == 0 && !cancellation.IsCancellationRequested)
                Scan(hits, cap, cancellation, scope,
                    name => Core.SearchScoring.MatchScore(query, name) is not null);
            return hits;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    private void Scan(List<IndexHit> hits, int cap, CancellationToken cancellation,
        int? scope, Func<string, bool> matches)
    {
        for (var i = 0; i < _nodes.Count && hits.Count < cap; i++)
        {
            if ((i & 0xFFF) == 0 && cancellation.IsCancellationRequested)
                return;
            var node = _nodes[i];
            if (node.Deleted || node.Parent < 0 || !matches(node.Name))
                continue;
            if (scope is { } root && !IsUnder(i, root))
                continue;
            if (PathOf(i) is { } path)
                hits.Add(new IndexHit(path, node.Name, node.IsDirectory));
        }
    }

    /// <summary>Whether the node sits (strictly) inside the scope node.</summary>
    private bool IsUnder(int index, int scope)
    {
        for (var current = _nodes[index].Parent; current >= 0; current = _nodes[current].Parent)
            if (current == scope)
                return true;
        return false;
    }

    /// <summary>The directory's entries in index order, or null when
    /// the index is not ready or does not know the directory — the
    /// caller's cue to say "still indexing" or fall back.</summary>
    public IReadOnlyList<IndexHit>? ListChildren(string directory)
    {
        if (!_ready)
            return null;
        _lock.EnterReadLock();
        try
        {
            if (!_directories.TryGetValue(NormalizeDir(directory), out var index))
                return null;
            var node = _nodes[index];
            if (node.Deleted || node.Children is null)
                return node.Deleted ? null : Array.Empty<IndexHit>();
            return node.Children
                .Select(child => _nodes[child])
                .Where(child => !child.Deleted)
                .Select(child => new IndexHit(
                    Path.Combine(directory, child.Name), child.Name, child.IsDirectory))
                .ToList();
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public PathState Lookup(string path)
    {
        if (!_ready)
            return PathState.Unknown;
        _lock.EnterReadLock();
        try
        {
            if (_directories.ContainsKey(NormalizeDir(path)))
                return PathState.Directory;
            var (parent, name) = SplitPath(path);
            if (parent is null)
                return PathState.Missing;
            if (!_directories.TryGetValue(NormalizeDir(parent), out var parentIndex))
                return PathState.Unknown;
            return FindChild(parentIndex, name) is not null ? PathState.File : PathState.Missing;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    // ── Write-through (also the watcher's application path) ──

    public void ApplyCreate(string path, bool isDirectory)
    {
        if (!_ready)
            return;
        _lock.EnterWriteLock();
        try
        {
            AddPath(path, isDirectory);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public void ApplyRemove(string path)
    {
        if (!_ready)
            return;
        _lock.EnterWriteLock();
        try
        {
            if (FindNode(path) is { } index)
                RemoveSubtree(index, PathOf(index)!);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public void ApplyRename(string oldPath, string newPath)
    {
        if (!_ready)
            return;
        _lock.EnterWriteLock();
        try
        {
            var (oldParent, _) = SplitPath(oldPath);
            var (newParent, newName) = SplitPath(newPath);
            if (FindNode(oldPath) is not { } index || newParent is null)
                return;
            if (!string.Equals(oldParent, newParent, StringComparison.OrdinalIgnoreCase))
            {
                // A move: too much changed to patch — re-derive both ends.
                RemoveSubtree(index, PathOf(index)!);
                AddPath(newPath, _nodes[index].IsDirectory);
                return;
            }
            var node = _nodes[index];
            if (node.IsDirectory)
                RepathDirectory(index, PathOf(index)!, newName, node);
            else
                node.Name = newName;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();
        // The lock is deliberately not disposed: watcher events already
        // in flight on pool threads may still be inside it, and an
        // ObjectDisposedException there would kill the process. It
        // holds nothing the finalizer cannot reclaim.
    }

    // ── Build ──

    private void BuildAndWatch()
    {
        var nodes = new List<Node>();
        var directories = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in _roots)
            BuildRoot(root, nodes, directories);

        _lock.EnterWriteLock();
        try
        {
            _nodes = nodes;
            _directories = directories;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
        _ready = true;
        _announcements.Enqueue($"Indexed {nodes.Count:N0} entries");

        if (_disposed)
            return;
        foreach (var root in _roots)
            Watch(root);
    }

    private static void BuildRoot(
        string root, List<Node> nodes, Dictionary<string, int> directories)
    {
        var rootIndex = nodes.Count;
        nodes.Add(new Node
        {
            Name = root,
            Parent = -1,
            IsDirectory = true,
            Children = new List<int>(),
        });
        directories[NormalizeDir(root)] = rootIndex;

        var pending = new Stack<(string Path, int Index)>();
        pending.Push((root, rootIndex));
        while (pending.Count > 0)
        {
            var (directory, parentIndex) = pending.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(directory).EnumerateFileSystemInfos();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var entry in entries)
            {
                var isDirectory = (entry.Attributes & FileAttributes.Directory) != 0;
                var index = nodes.Count;
                nodes.Add(new Node
                {
                    Name = entry.Name,
                    Parent = parentIndex,
                    IsDirectory = isDirectory,
                    Children = isDirectory ? new List<int>() : null,
                });
                nodes[parentIndex].Children!.Add(index);
                if (!isDirectory)
                    continue;
                directories[NormalizeDir(entry.FullName)] = index;
                // Junctions and symlinks are listed, never descended:
                // they alias content indexed at its real home, and
                // following them can cycle.
                if ((entry.Attributes & FileAttributes.ReparsePoint) == 0)
                    pending.Push((entry.FullName, index));
            }
        }
    }

    // ── Watchers ──

    private void Watch(string root)
    {
        try
        {
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                InternalBufferSize = 64 * 1024,
            };
            watcher.Created += (_, e) => Guarded(() =>
                ApplyCreate(e.FullPath, Directory.Exists(e.FullPath)));
            watcher.Deleted += (_, e) => Guarded(() => ApplyRemove(e.FullPath));
            watcher.Renamed += (_, e) => Guarded(() => ApplyRename(e.OldFullPath, e.FullPath));
            watcher.Error += (_, _) => _announcements.Enqueue(
                $"File watching failed for {root}; the index may drift until restart");
            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            _announcements.Enqueue($"File watching unavailable for {root}: {e.Message}");
        }
    }

    /// <summary>Watcher events run on pool threads, where any escaped
    /// exception kills the process; the index must degrade (drift until
    /// restart), never crash the host.</summary>
    private void Guarded(Action apply)
    {
        if (_disposed)
            return;
        try
        {
            apply();
        }
        catch (Exception)
        {
        }
    }

    // ── Internals (call under the appropriate lock) ──

    private static string NormalizeDir(string path) =>
        Path.TrimEndingDirectorySeparator(path);

    private static (string? Parent, string Name) SplitPath(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var parent = Path.GetDirectoryName(trimmed);
        return (parent, Path.GetFileName(trimmed));
    }

    private string? PathOf(int index)
    {
        var segments = new Stack<string>();
        var current = index;
        while (current >= 0)
        {
            var node = _nodes[current];
            if (node.Deleted)
                return null;
            segments.Push(node.Name);
            current = node.Parent;
        }
        return Path.Combine(segments.ToArray());
    }

    private int? FindNode(string path)
    {
        if (_directories.TryGetValue(NormalizeDir(path), out var directory))
            return directory;
        var (parent, name) = SplitPath(path);
        if (parent is null || !_directories.TryGetValue(NormalizeDir(parent), out var parentIndex))
            return null;
        return FindChild(parentIndex, name);
    }

    private int? FindChild(int parentIndex, string name)
    {
        var children = _nodes[parentIndex].Children;
        if (children is null)
            return null;
        foreach (var child in children)
            if (!_nodes[child].Deleted
                && string.Equals(_nodes[child].Name, name, StringComparison.OrdinalIgnoreCase))
                return child;
        return null;
    }

    private void AddPath(string path, bool isDirectory)
    {
        var (parent, name) = SplitPath(path);
        if (parent is null || name.Length == 0)
            return;
        if (!_directories.TryGetValue(NormalizeDir(parent), out var parentIndex))
            return; // outside the indexed forest
        if (FindChild(parentIndex, name) is not null)
            return;
        var index = _nodes.Count;
        _nodes.Add(new Node
        {
            Name = name,
            Parent = parentIndex,
            IsDirectory = isDirectory,
            Children = isDirectory ? new List<int>() : null,
        });
        (_nodes[parentIndex].Children ??= new List<int>()).Add(index);
        if (!isDirectory)
            return;
        _directories[NormalizeDir(path)] = index;
        // A whole tree may have arrived in one event (a folder moved
        // in from elsewhere); index what is under it.
        IndexNewSubtree(path, index);
    }

    private void IndexNewSubtree(string path, int index)
    {
        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = new DirectoryInfo(path).EnumerateFileSystemInfos();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        foreach (var entry in entries)
        {
            var isDirectory = (entry.Attributes & FileAttributes.Directory) != 0;
            if (FindChild(index, entry.Name) is not null)
                continue;
            var childIndex = _nodes.Count;
            _nodes.Add(new Node
            {
                Name = entry.Name,
                Parent = index,
                IsDirectory = isDirectory,
                Children = isDirectory ? new List<int>() : null,
            });
            _nodes[index].Children!.Add(childIndex);
            if (isDirectory)
            {
                _directories[NormalizeDir(entry.FullName)] = childIndex;
                if ((entry.Attributes & FileAttributes.ReparsePoint) == 0)
                    IndexNewSubtree(entry.FullName, childIndex);
            }
        }
    }

    private void RemoveSubtree(int index, string path)
    {
        var node = _nodes[index];
        node.Deleted = true;
        if (node.Parent >= 0)
            _nodes[node.Parent].Children?.Remove(index);
        if (node.IsDirectory)
            _directories.Remove(NormalizeDir(path));
        if (node.Children is null)
            return;
        foreach (var child in node.Children)
            RemoveDescendants(child, Path.Combine(path, _nodes[child].Name));
        node.Children = null;
    }

    private void RemoveDescendants(int index, string path)
    {
        var node = _nodes[index];
        node.Deleted = true;
        if (node.IsDirectory)
            _directories.Remove(NormalizeDir(path));
        if (node.Children is null)
            return;
        foreach (var child in node.Children)
            RemoveDescendants(child, Path.Combine(path, _nodes[child].Name));
        node.Children = null;
    }

    /// <summary>Renaming a directory: the node's name changes, and the
    /// directory map re-keys for it and every descendant directory
    /// (their derived paths all moved).</summary>
    private void RepathDirectory(int index, string oldPath, string newName, Node node)
    {
        RemoveDirKeys(index, oldPath);
        node.Name = newName;
        AddDirKeys(index, PathOf(index)!);
    }

    private void RemoveDirKeys(int index, string path)
    {
        _directories.Remove(NormalizeDir(path));
        var children = _nodes[index].Children;
        if (children is null)
            return;
        foreach (var child in children)
            if (_nodes[child].IsDirectory && !_nodes[child].Deleted)
                RemoveDirKeys(child, Path.Combine(path, _nodes[child].Name));
    }

    private void AddDirKeys(int index, string path)
    {
        _directories[NormalizeDir(path)] = index;
        var children = _nodes[index].Children;
        if (children is null)
            return;
        foreach (var child in children)
            if (_nodes[child].IsDirectory && !_nodes[child].Deleted)
                AddDirKeys(child, Path.Combine(path, _nodes[child].Name));
    }
}
