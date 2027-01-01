using System.Collections.Concurrent;

namespace Lightspeed.Core;

/// <summary>What the index knows about a path. Unknown means the index
/// cannot answer (the path is outside enumerated coverage) -
/// deliberately distinct from Missing, which is a verdict.</summary>
public enum PathState
{
    Unknown,
    Missing,
    File,
    Directory,
}

/// <summary>One listing or search hit, with what the listing knew of
/// the entry: a file's size, and UTC times, null when the source did
/// not report one (a remote never reports Created; a local node
/// always carries all three). For a local hit the figures are as of
/// the enumeration or event that last touched the node, and Id is the
/// node's identity - the same across a rename or move the index saw,
/// so a listing's consumer can keep its place on an entry whose name
/// changed. 0 for a remote entry, which has none.</summary>
public sealed record IndexHit(string Path, string Name, bool IsDirectory,
    long? Size = null, DateTime? Modified = null, DateTime? Created = null,
    long Id = 0);

/// <summary>How an <see cref="FileIndexService.EnsureIndexed"/> request
/// ended.</summary>
public enum IndexOutcome
{
    /// <summary>Walked and spliced; the root is now full coverage.</summary>
    Indexed,

    /// <summary>Already inside an existing full root; nothing to do.</summary>
    AlreadyCovered,

    /// <summary>Triage failed the walk (see the log); nothing kept.</summary>
    Refused,

    /// <summary>Cancelled or the service was disposed mid-walk.</summary>
    Cancelled,
}

/// <summary>
/// The in-RAM name index behind filesystem search and the directory
/// pane. Coverage comes in two grades: full subtrees - configured or
/// find-triggered roots, walked recursively on one serial builder
/// thread, announced ("C:\music indexed, 41 thousand files.") and
/// watched as each lands - and shallow entries, single directories
/// pulled in because browsing listed them. Only content under a full
/// root is search-eligible; shallow entries serve listings and path
/// lookups. Every directory node knows whether its children are fully
/// enumerated, which is what keeps Missing distinct from Unknown.
///
/// Walk errors are triaged, not spoken: a walk whose errors reach ten
/// times its files is presumed broken and discarded (refused, or
/// dropped when it was already indexed); anything less is kept and
/// logged. Watchers keep full roots live - names, and the size and
/// times on each node, a write restatting its path once per quarter
/// second - file operations write through synchronously, and a
/// watcher error silently rebuilds its
/// root - a root that stopped existing announces itself dropped but
/// stays configured, since a drive or share may be back next launch.
///
/// Paths are derived by walking parents, so a directory rename is a
/// single name change; deletions tombstone and unlink (compaction only
/// when a whole root goes). Nothing persists.
///
/// Thread model: queries take a read lock and are safe from any
/// thread; mutations take the write lock, and nothing touches the
/// disk under it - a walk runs detached and splices afterwards, with
/// a pen holding the events that arrive meanwhile (see EnterWrite for
/// the rule and how it is enforced). Root-level work (ensure, recover)
/// and the subtree fills that write-through queues run serially on the
/// builder thread - one busy volume at a time. Announcements queue up
/// for the app thread to drain.
/// </summary>
public sealed class FileIndexService : IDisposable
{
    private sealed class Node
    {
        /// <summary>The node's identity for its lifetime: kept across
        /// a rename or move the watcher reports, and across a crumb
        /// refresh that matches the entry by name or creation time.
        /// What a pane keys its cursor and marks by.</summary>
        public required long Id;
        public required string Name;
        public required int Parent;
        public required bool IsDirectory;
        public List<int>? Children;
        public bool Deleted;
        /// <summary>Directory only: children fully listed. Unset for
        /// shallow-filled children, unreadable directories, and
        /// reparse points - anything below reads Unknown.</summary>
        public bool Enumerated;
        /// <summary>Directory only: a walk of it is queued or running.
        /// Apart from <see cref="Enumerated"/>, which browsing sets one
        /// level at a time: a listing does not pay for a walk.</summary>
        public bool Owed;
        /// <summary>Directory only: a junction or symlink, listed but
        /// never descended, so its unenumerated state is by design and
        /// no fill is owed.</summary>
        public bool IsReparse;
        /// <summary>Bytes (a file's; a directory's is 0) and UTC ticks,
        /// from the enumeration that listed the node - the find data
        /// carries them, so they cost nothing to keep - or from the one
        /// stat a write-through makes. Zero ticks means unknown.</summary>
        public long Size;
        public long Modified;
        public long Created;
        /// <summary>Directory only: the stamp of the last change to
        /// what a listing of it would show - its child set, or a
        /// child's figures. Stamps come from one counter, so a node
        /// that replaced another at the same path never repeats the
        /// old one's value. See <see cref="DirectoryVersion"/>.</summary>
        public long Version;

        public void Take(FileSystemInfo info)
        {
            Size = info is FileInfo file ? file.Length : 0;
            Modified = info.LastWriteTimeUtc.Ticks;
            Created = info.CreationTimeUtc.Ticks;
        }

        public IndexHit Hit(string path) => new(path, Name, IsDirectory,
            IsDirectory ? null : Size,
            Modified == 0 ? null : new DateTime(Modified, DateTimeKind.Utc),
            Created == 0 ? null : new DateTime(Created, DateTimeKind.Utc),
            Id);
    }

    /// <summary>Ids come from one counter, from any thread (the walk's
    /// workers make nodes in parallel).</summary>
    private static long _nextId;

    private static long NewId() => Interlocked.Increment(ref _nextId);

    /// <summary>Builder-thread work: a root to ensure or recover, or -
    /// with <paramref name="Subtree"/> - a directory that landed in the
    /// forest by write-through and needs its contents walked in.</summary>
    private sealed record WorkItem(
        string Root,
        bool Announce,
        bool Recovery,
        CancellationToken Cancellation,
        TaskCompletionSource<IndexOutcome>? Done,
        bool Subtree = false);

    /// <summary>A directory whose detached walk is in progress: changes
    /// to paths inside it wait in the pen until the splice, as a root's
    /// do while its forest lands. A change to the directory itself or
    /// one above it does not wait: the user sees those names. Prefix is
    /// kept current by their renames. Stale says that the walk is to be
    /// done again: it went by a path that is gone, or something it may
    /// have missed is known to be there. The builder is one thread, so
    /// there is one of these at most.</summary>
    private sealed class InFlightFill
    {
        public required string Prefix;
        public required PendingEvents Pen;
        public volatile bool Stale;
    }

    /// <summary>What is known of paths that events still to come will
    /// name, though the disk or the index has left them behind.</summary>
    private sealed class LateNames
    {
        private readonly List<(string From, string To)> _moves = new();
        private readonly HashSet<string> _strays = new(StringComparer.OrdinalIgnoreCase);

        private static bool Within(string path, string directory) =>
            string.Equals(path, directory, StringComparison.OrdinalIgnoreCase) || IsInside(path, directory);

        /// <summary>A folder was moved here, by a file operation, ahead
        /// of the watcher: what it has yet to say of the folder's
        /// contents from before then is under the old name.</summary>
        public void MovedAhead(string from, string to)
        {
            lock (_moves)
            {
                // Each is taken back by the watcher's own word of it; one
                // that never comes (no watcher) must not add up.
                if (_moves.Count == 64)
                    _moves.RemoveAt(0);
                _moves.Add((NormalizeDir(from), NormalizeDir(to)));
            }
        }

        /// <summary>Where a path the watcher names is now, or null when
        /// it is where it says.</summary>
        public string? Now(string path)
        {
            var key = NormalizeDir(path);
            var now = key;
            lock (_moves)
                foreach (var (from, to) in _moves)
                    if (Within(now, from))
                        now = to + now[from.Length..];
            return string.Equals(now, key, StringComparison.OrdinalIgnoreCase) ? null : now;
        }

        /// <summary>The watcher has come to a path's own rename or
        /// removal. True when that is a move made ahead of it, and the
        /// same one where it says where to.</summary>
        public bool CaughtUp(string path, string? to = null)
        {
            var key = NormalizeDir(path);
            var toKey = to is null ? null : NormalizeDir(to);
            lock (_moves)
            {
                var at = _moves.FindIndex(m => string.Equals(m.From, key, StringComparison.OrdinalIgnoreCase)
                    && (toKey is null || string.Equals(m.To, toKey, StringComparison.OrdinalIgnoreCase)));
                if (at < 0)
                    return false;
                _moves.RemoveAt(at);
                return true;
            }
        }

        /// <summary>Something was made in a folder that is gone before
        /// it could be looked at. If the folder was renamed, the rename
        /// is still to come and must bring it.</summary>
        public void Stray(string directory)
        {
            lock (_strays)
            {
                if (_strays.Count == 4096)
                    _strays.Clear();
                _strays.Add(NormalizeDir(directory));
            }
        }

        /// <summary>Whether anything went astray in or below a
        /// directory, which is then forgotten.</summary>
        public bool TakeStrays(string directory)
        {
            var key = NormalizeDir(directory);
            lock (_strays)
                return _strays.Count > 0 && _strays.RemoveWhere(s => Within(s, key)) > 0;
        }
    }

    private readonly LateNames _late = new();

    private readonly IReadOnlyList<string> _roots;
    private readonly Action<string>? _log;
    private readonly ReaderWriterLockSlim _lock = new();
    private readonly ConcurrentQueue<string> _announcements = new();
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly HashSet<string> _recovering = new(StringComparer.OrdinalIgnoreCase);
    private readonly BlockingCollection<WorkItem> _work = new();
    private readonly List<InFlightFill> _inFlight = new();
    private readonly ChangeCoalescer _changes;
    private Thread? _builder;

    private List<Node> _nodes = new();
    private Dictionary<string, int> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _fullRoots = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _ready;
    private bool _disposed;
    /// <summary>The version counter; under the write lock.</summary>
    private long _stamp;

    // -- The name cache --
    // Search runs over a contiguous lowercase buffer of every live
    // name ('\0'-separated) instead of per-node strings: the substring
    // pass becomes one vectorized IndexOf sweep, the fuzzy pass plain
    // char compares - the flat-buffer design the Rust index used
    // (memmem over a lowercase byte arena). Rebuilt lazily when the
    // version (bumped by every mutation) moves.
    private readonly object _nameCacheLock = new();
    private long _namesVersion;
    private long _nameCacheVersion = -1;
    private char[] _nameChars = Array.Empty<char>();
    private int _nameCharsLength;
    /// <summary>Entry start offsets, plus a final sentinel - entry e's
    /// text is [_nameStarts[e], _nameStarts[e+1] - 1).</summary>
    private int[] _nameStarts = Array.Empty<int>();
    private int[] _nameNodes = Array.Empty<int>();
    private int _nameCount;

    /// <summary>Callers hold the write lock.</summary>
    private void InvalidateNameCache() => _namesVersion++;

    // -- The write lock and its one rule --
    // Nothing touches the disk under the write lock. Every mutation
    // gathers what it needs from the disk first (a detached walk, a
    // shallow enumeration) and takes the lock only to splice the
    // result in, re-checking what it assumed. The rule is mechanical:
    // the lock is taken through EnterWrite, which marks the thread,
    // and every enumeration goes through Enumerate, which refuses a
    // marked thread. A violation is a thrown bug, not a frozen UI.

    [ThreadStatic] private static bool _writing;

    /// <summary>Take the write lock. Every mutation but a restat
    /// changes names, so the name cache is invalidated by default; a
    /// restat says <paramref name="names"/> false and a trickle of
    /// writes leaves the cache standing.</summary>
    private void EnterWrite(bool names = true)
    {
        _lock.EnterWriteLock();
        _writing = true;
        if (names)
            InvalidateNameCache();
    }

    private void ExitWrite()
    {
        _writing = false;
        _lock.ExitWriteLock();
    }

    /// <summary>One directory's entries from the disk, with whatever
    /// System.IO throws for an unreadable one. The only enumeration
    /// call site.</summary>
    private static List<FileSystemInfo> Enumerate(string directory)
    {
        if (_writing)
            throw new InvalidOperationException(
                "the index must not enumerate the disk under its write lock");
        return new DirectoryInfo(directory).EnumerateFileSystemInfos().ToList();
    }

    /// <summary>An index over the given startup roots (none by
    /// default), reporting noteworthy events - walks, refusals, drops
    /// - to <paramref name="log"/> one line at a time.</summary>
    public FileIndexService(IReadOnlyList<string>? roots = null, Action<string>? log = null,
        Drives? drives = null)
    {
        _roots = roots ?? Array.Empty<string>();
        _log = log;
        Drives = drives ?? new Drives();
        _changes = new ChangeCoalescer(Restat);
    }

    /// <summary>The drive registry the browsing layer reaches through
    /// the index. Remote drives are never roots here - no watcher, no
    /// search - but <see cref="ListChildren"/> answers a remote
    /// directory through them, uncached (docs/architecture.md,
    /// section 5.5).</summary>
    public Drives Drives { get; }

    /// <summary>True once every startup root has been processed.
    /// On-demand roots keep arriving regardless.</summary>
    public bool IsReady => _ready;

    /// <summary>The current full-coverage roots, normalized.</summary>
    public IReadOnlyList<string> FullRoots
    {
        get
        {
            _lock.EnterReadLock();
            try
            {
                return _fullRoots.ToList();
            }
            finally
            {
                _lock.ExitReadLock();
            }
        }
    }

    /// <summary>Whether the path sits inside (or is) a full root -
    /// search-eligible, recursively enumerated coverage.</summary>
    public bool IsCovered(string path)
    {
        var key = NormalizeDir(path);
        _lock.EnterReadLock();
        try
        {
            return _fullRoots.Contains(key) || _fullRoots.Any(root => IsInside(key, root));
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>Starts the builder thread and queues the startup
    /// roots; returns immediately. Each root announces and starts its
    /// watcher as it lands.</summary>
    public void Start()
    {
        foreach (var root in _roots)
            _work.Add(new WorkItem(root, Announce: true, Recovery: false,
                CancellationToken.None, Done: null));
        // The readiness marker: all startup roots precede it.
        _work.Add(new WorkItem("", false, false, CancellationToken.None, null));
        _builder = new Thread(BuilderLoop) { IsBackground = true, Name = "file-index" };
        _builder.Start();
    }

    /// <summary>Queue a full recursive walk of the root unless it is
    /// already covered. The returned task completes when the walk
    /// lands (or is refused/cancelled); root-level work is serial, so
    /// it may wait behind other walks. With <paramref name="announce"/>
    /// the completion speaks ("indexed, N files" / "was not indexed");
    /// find-triggered walks pass false and speak for themselves.</summary>
    public Task<IndexOutcome> EnsureIndexed(
        string root, bool announce = true, CancellationToken cancellation = default)
    {
        var done = new TaskCompletionSource<IndexOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Drives.IsLocal(root))
        {
            // Remote drives are never indexed (docs/architecture.md,
            // section 5.5).
            _log?.Invoke($"{root}: remote drives are not indexed");
            done.SetResult(IndexOutcome.Refused);
            return done.Task;
        }
        try
        {
            if (_disposed)
                throw new InvalidOperationException();
            _work.Add(new WorkItem(root, announce, Recovery: false, cancellation, done));
        }
        catch (InvalidOperationException)
        {
            // Disposed, possibly between the check and the add.
            done.SetResult(IndexOutcome.Cancelled);
        }
        return done.Task;
    }

    /// <summary>Remove a full root's forest and watcher. True when it
    /// was one. The caller owns the policy of when removal is right
    /// (coverage by a broader root, a settings removal).</summary>
    public bool RemoveRoot(string root)
    {
        var key = NormalizeDir(root);
        EnterWrite();
        try
        {
            if (!_fullRoots.Remove(key))
                return false;
            if (_directories.TryGetValue(key, out var index))
            {
                RemoveRootNode(index, key);
                Compact();
            }
        }
        finally
        {
            ExitWrite();
        }
        DisposeWatcher(root);
        return true;
    }

    /// <summary>Queued speech for the app thread - per-root
    /// completions, refusals, dropped roots, watcher trouble. Drain
    /// from a ticker and announce.</summary>
    public IReadOnlyList<string> DrainAnnouncements()
    {
        if (_announcements.IsEmpty)
            return Array.Empty<string>();
        var drained = new List<string>();
        while (_announcements.TryDequeue(out var message))
            drained.Add(message);
        return drained;
    }

    // -- Queries --

    /// <summary>Name search over full-coverage content: a substring
    /// pass first, a fuzzy pass only when substring finds nothing.
    /// Returns up to <paramref name="cap"/> raw hits in index order -
    /// ranking is the caller's. With <paramref name="underDirectory"/>,
    /// only hits inside that directory (recursively) count, so the cap
    /// is spent inside the scope. Shallow entries never match. Safe
    /// from any thread.</summary>
    public IReadOnlyList<IndexHit> Search(
        string query, int cap, CancellationToken cancellation, string? underDirectory = null)
    {
        if (query.Length == 0 || cap <= 0)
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
            var eligibleRoots = new HashSet<int>();
            foreach (var root in _fullRoots)
                if (_directories.TryGetValue(root, out var rootIndex))
                    eligibleRoots.Add(rootIndex);
            if (eligibleRoots.Count == 0)
                return Array.Empty<IndexHit>();

            EnsureNameCache();
            var lowered = query.ToLowerInvariant();
            var hits = new List<IndexHit>();
            SubstringScan(hits, cap, cancellation, scope, eligibleRoots, lowered);
            if (hits.Count == 0 && !cancellation.IsCancellationRequested)
                FuzzyScan(hits, cap, cancellation, scope, eligibleRoots, lowered);
            return hits;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>Rebuild the flat name buffer when a mutation moved the
    /// version. Callers hold the read lock, so the version cannot move
    /// underneath the build; the cache lock only serializes concurrent
    /// searchers.</summary>
    private void EnsureNameCache()
    {
        lock (_nameCacheLock)
        {
            if (_nameCacheVersion == _namesVersion)
                return;
            var count = 0;
            var chars = 0;
            foreach (var node in _nodes)
                if (!node.Deleted && node.Parent >= 0)
                {
                    count++;
                    chars += node.Name.Length + 1;
                }
            // Grown with a quarter to spare. Sized exactly, the buffers
            // were allocated afresh on every search that followed any
            // growth of the index at all - 50 MB of large-object
            // garbage a time on 800 thousand files, which only a full
            // collection takes back; a session reached 4 GB of it.
            if (_nameChars.Length < chars)
                _nameChars = new char[chars + chars / 4];
            if (_nameStarts.Length < count + 1)
            {
                _nameStarts = new int[count + count / 4 + 1];
                _nameNodes = new int[count + count / 4];
            }
            var at = 0;
            var entry = 0;
            for (var i = 0; i < _nodes.Count; i++)
            {
                var node = _nodes[i];
                if (node.Deleted || node.Parent < 0)
                    continue;
                _nameStarts[entry] = at;
                _nameNodes[entry] = i;
                entry++;
                foreach (var c in node.Name)
                    _nameChars[at++] = char.ToLowerInvariant(c);
                _nameChars[at++] = '\0';
            }
            _nameStarts[entry] = at;
            _nameCount = entry;
            _nameCharsLength = at;
            _nameCacheVersion = _namesVersion;
        }
    }

    /// <summary>One vectorized IndexOf sweep over the buffer; each hit
    /// maps back to its entry and the sweep resumes past that name, so
    /// a node matches at most once. The '\0' separators keep a match
    /// from spanning names.</summary>
    private void SubstringScan(List<IndexHit> hits, int cap, CancellationToken cancellation,
        int? scope, HashSet<int> eligibleRoots, string lowered)
    {
        var buffer = _nameChars.AsSpan(0, _nameCharsLength);
        var position = 0;
        while (hits.Count < cap && position < buffer.Length)
        {
            if (cancellation.IsCancellationRequested)
                return;
            var found = buffer[position..].IndexOf(lowered.AsSpan());
            if (found < 0)
                return;
            var entry = EntryAt(position + found);
            position = _nameStarts[entry + 1];
            TryHit(hits, _nameNodes[entry], scope, eligibleRoots);
        }
    }

    /// <summary>Subsequence pass over the buffer - every query char in
    /// order within one name. Runs only when substring found
    /// nothing.</summary>
    private void FuzzyScan(List<IndexHit> hits, int cap, CancellationToken cancellation,
        int? scope, HashSet<int> eligibleRoots, string lowered)
    {
        var buffer = _nameChars.AsSpan(0, _nameCharsLength);
        for (var entry = 0; entry < _nameCount && hits.Count < cap; entry++)
        {
            if ((entry & 0xFFF) == 0 && cancellation.IsCancellationRequested)
                return;
            var start = _nameStarts[entry];
            var length = _nameStarts[entry + 1] - 1 - start;
            if (length < lowered.Length)
                continue;
            var name = buffer.Slice(start, length);
            var qi = 0;
            var position = 0;
            while (qi < lowered.Length)
            {
                var found = name[position..].IndexOf(lowered[qi]);
                if (found < 0)
                    break;
                position += found + 1;
                qi++;
            }
            if (qi == lowered.Length)
                TryHit(hits, _nameNodes[entry], scope, eligibleRoots);
        }
    }

    /// <summary>The entry whose text contains the buffer offset.</summary>
    private int EntryAt(int offset)
    {
        var low = 0;
        var high = _nameCount - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (_nameStarts[mid] <= offset)
                low = mid;
            else
                high = mid - 1;
        }
        return low;
    }

    private void TryHit(List<IndexHit> hits, int nodeIndex, int? scope, HashSet<int> eligibleRoots)
    {
        var node = _nodes[nodeIndex];
        if (node.Deleted || node.Parent < 0)
            return;
        if (!Eligible(nodeIndex, scope, eligibleRoots))
            return;
        if (PathOf(nodeIndex) is { } path)
            hits.Add(node.Hit(path));
    }

    /// <summary>Whether the node sits strictly inside the scope (when
    /// given) and inside some full root - one parent walk answers
    /// both.</summary>
    private bool Eligible(int index, int? scope, HashSet<int> eligibleRoots)
    {
        var scopeSeen = scope is null;
        var rootSeen = false;
        var depth = 0;
        for (var current = _nodes[index].Parent; current >= 0; current = _nodes[current].Parent)
        {
            // A loop is corruption (see MaxDepth); under the read lock
            // the most a search can do is not list it.
            if (++depth > MaxDepth)
                return false;
            if (scope == current)
                scopeSeen = true;
            if (eligibleRoots.Contains(current))
                rootSeen = true;
        }
        return scopeSeen && rootSeen;
    }

    /// <summary>The directory's entries in index order. A directory
    /// the index does not know (or knows only shallowly-unlisted) is
    /// walked one level right here, synchronously, and cached - the
    /// caller cannot tell a fill from a hit. Null only when the
    /// directory cannot be read.</summary>
    public IReadOnlyList<IndexHit>? ListChildren(string directory)
    {
        if (!Drives.IsLocal(directory))
            return ListRemote(directory);
        _lock.EnterReadLock();
        try
        {
            if (_directories.TryGetValue(NormalizeDir(directory), out var index)
                && !_nodes[index].Deleted && _nodes[index].Enumerated)
                return ChildrenOf(index, directory);
        }
        finally
        {
            _lock.ExitReadLock();
        }
        return ShallowFill(directory, force: false);
    }

    /// <summary>A remote directory, straight from its drive every time:
    /// nothing is cached, so nothing needs a watcher or a write-through
    /// to stay honest. Null when the drive cannot list it.</summary>
    private IReadOnlyList<IndexHit>? ListRemote(string directory)
    {
        IReadOnlyList<DriveEntry> entries;
        try
        {
            entries = Drives.List(directory);
        }
        catch (DriveException e)
        {
            _log?.Invoke($"{directory}: {e.Message}");
            return null;
        }
        var prefix = directory.TrimEnd('/', '\\') + "/";
        return entries
            .Select(e => new IndexHit(prefix + e.Name, e.Name, e.IsDirectory,
                e.Size, e.Modified, e.Created))
            .ToList();
    }

    /// <summary>Bring one directory's shallow entry back in line with
    /// the disk - the refresh command's path, and the crumb
    /// revalidation's, for anything a watcher does not cover.
    /// Directories inside a full root are already live and are left
    /// alone. The listing is reconciled, not replaced: an entry still
    /// there keeps its node, and so its identity and whatever hangs
    /// below it (see <see cref="Reconcile"/>). False when the
    /// directory cannot be read.</summary>
    public bool Refresh(string directory)
    {
        if (!Drives.IsLocal(directory))
            return true;
        if (IsCovered(directory))
            return true;
        return ShallowFill(directory, force: true) is not null;
    }

    public PathState Lookup(string path)
    {
        if (!Drives.IsLocal(path))
            return PathState.Unknown;
        _lock.EnterReadLock();
        try
        {
            if (_directories.TryGetValue(NormalizeDir(path), out var self)
                && !_nodes[self].Deleted)
                return PathState.Directory;
            var (parent, name) = SplitPath(path);
            if (parent is null)
                return PathState.Unknown; // an unindexed volume root
            if (!_directories.TryGetValue(NormalizeDir(parent), out var parentIndex)
                || _nodes[parentIndex].Deleted)
                return PathState.Unknown;
            if (FindChild(parentIndex, name) is { } child)
                return _nodes[child].IsDirectory ? PathState.Directory : PathState.File;
            // Absence is a verdict only where the children are fully
            // known.
            return _nodes[parentIndex].Enumerated ? PathState.Missing : PathState.Unknown;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>The bytes, files and folders under a directory the
    /// index knows in full - fully enumerated to the leaves, junctions
    /// skipped as a walk skips them - or null when it does not (a
    /// shallow crumb, a fill still owed, a remote path) and the caller
    /// must walk. The figures are as the index has them. Safe from any
    /// thread.</summary>
    public (long Bytes, int Files, int Folders)? SubtreeTotals(string directory)
    {
        if (!Drives.IsLocal(directory))
            return null;
        _lock.EnterReadLock();
        try
        {
            if (!_directories.TryGetValue(NormalizeDir(directory), out var index)
                || _nodes[index].Deleted || !Settled(index))
                return null;
            long bytes = 0;
            int files = 0, folders = 0;
            Sum(index, ref bytes, ref files, ref folders);
            return (bytes, files, folders);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>A stamp that moves whenever a listing of the directory
    /// would read differently - an entry came, went, was renamed or
    /// moved, its figures changed, the directory was filled or
    /// refreshed - and 0 for a directory the index has no node for (a
    /// remote path, a folder never listed). A pane compares the stamp
    /// it listed under with the current one and reloads on a
    /// difference; the index holds no reference to anyone. A
    /// dictionary lookup under the read lock, so fit for a ticker.</summary>
    public long DirectoryVersion(string directory)
    {
        if (!Drives.IsLocal(directory))
            return 0;
        _lock.EnterReadLock();
        try
        {
            return _directories.TryGetValue(NormalizeDir(directory), out var index)
                && !_nodes[index].Deleted
                ? _nodes[index].Version
                : 0;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>One stat to catch what no watcher would: a directory
    /// outside full coverage is a crumb listed once, and a folder's
    /// own modified time moves exactly when an entry is added, removed
    /// or renamed in it. When the disk's time differs from the one
    /// the crumb was filled under, the crumb is refreshed and its
    /// version moves. Under a full root, or for a remote path, nothing
    /// is done - the watcher, or nothing, is the authority there. For
    /// a pane's focus arrival, not a ticker.</summary>
    public void RevalidateCrumb(string directory)
    {
        if (!Drives.IsLocal(directory) || IsCovered(directory))
            return;
        long known;
        _lock.EnterReadLock();
        try
        {
            if (!_directories.TryGetValue(NormalizeDir(directory), out var index)
                || _nodes[index].Deleted || !_nodes[index].Enumerated)
                return;
            known = _nodes[index].Modified;
        }
        finally
        {
            _lock.ExitReadLock();
        }
        long now;
        try
        {
            var info = new DirectoryInfo(directory);
            if (!info.Exists)
                return;
            now = info.LastWriteTimeUtc.Ticks;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        if (now != known)
            Refresh(directory);
    }

    /// <summary>Stamp a directory's version: something a listing of it
    /// shows changed. Under the write lock.</summary>
    private void Bump(int directoryIndex) => _nodes[directoryIndex].Version = ++_stamp;

    private void Sum(int index, ref long bytes, ref int files, ref int folders)
    {
        if (_nodes[index].Children is not { } children)
            return;
        foreach (var child in children)
        {
            var node = _nodes[child];
            if (node.Deleted || node.IsReparse)
                continue;
            if (node.IsDirectory)
            {
                folders++;
                Sum(child, ref bytes, ref files, ref folders);
            }
            else
            {
                files++;
                bytes += node.Size;
            }
        }
    }

    // -- Write-through (also the watcher's application path) --
    // Each is a pure in-memory patch under the write lock, so the
    // caller's next listing sees the change at once. A directory's
    // contents are the one thing a patch cannot know: under a full
    // root they are owed to search, so the directory node lands
    // unenumerated and a subtree fill is queued for the builder
    // thread (see RunSubtreeFill); elsewhere the shallow fill answers
    // when browsing asks. A mutation inside a directory whose fill is
    // in flight waits in its pen: the splice would replace it, and
    // the replay puts it back (a listing meanwhile reads the disk,
    // the node being unenumerated).
    //
    // The Apply methods are for a caller that has just done the thing,
    // and take its word. The Observe ones are the watcher's, whose word
    // is late: the event says which path to look at, and the disk what
    // is there now (SettleNow). Whatever order things are heard in, the
    // last event for a path comes after the last change to it, so the
    // last look at it is right.

    public void ApplyCreate(string path, bool isDirectory)
    {
        if (!Drives.IsLocal(path))
            return;
        Dispatch(path, () => CreateNow(path, isDirectory), () => SettleNow(path));
    }

    /// <summary>The watcher's create: it says a name appeared, not
    /// what it is, and by the time the event is applied the thing may
    /// be gone or renamed - a build makes a folder under a temporary
    /// name, fills it, and renames it, all before the first event is
    /// read. A name already gone lands nothing: its rename, applied
    /// next, brings the new name in.</summary>
    internal void ObserveCreate(string path)
    {
        var now = _late.Now(path);
        Settle(path);
        if (now is not null)
            Settle(now);
    }

    /// <summary>The watcher's removal. What is there now, if anything,
    /// is a new thing under the old name.</summary>
    internal void ObserveRemove(string path)
    {
        var now = _late.CaughtUp(path) ? null : _late.Now(path);
        _late.TakeStrays(path);
        Dispatch(path, () =>
        {
            RemoveNow(path);
            SettleNow(path);
        });
        if (now is not null)
            Settle(now);
    }

    private void Settle(string path) => Dispatch(path, () => SettleNow(path));

    /// <summary>The watcher's rename. One with a side outside the
    /// watched tree arrives with that side's name empty and its full
    /// path the watched folder itself - taken literally, "rename the
    /// root to x", which moved the whole forest under its own
    /// descendant and made the loop that filled memory (rustc moves
    /// files into its session folders from elsewhere). It is an
    /// arrival or a departure, and is applied as one.</summary>
    internal void ObserveRename(string oldFullPath, string fullPath, string? oldName, string? name)
    {
        if (string.IsNullOrEmpty(oldName))
            ObserveCreate(fullPath);
        else if (string.IsNullOrEmpty(name))
            ObserveRemove(oldFullPath);
        else
        {
            var ahead = _late.CaughtUp(oldFullPath, fullPath);
            var (oldNow, newNow) = ahead
                ? (null, null) : (_late.Now(oldFullPath), _late.Now(fullPath));
            DispatchRename(oldFullPath, fullPath, observed: true, ahead);
            if (oldNow is not null)
                Settle(oldNow);
            if (newNow is not null)
                Settle(newNow);
        }
    }

    /// <summary>Make the index say of one path what the disk does. A
    /// directory new to it is owed a walk. Gone with the folder it was
    /// in, a path says nothing: that folder was renamed - rustc makes a
    /// session folder "-working", fills it, and renames it - or
    /// removed, and the event is still to come.</summary>
    private void SettleNow(string path)
    {
        var info = Stat(path);
        if (info is null && SplitPath(path).Parent is { } parent && Stat(parent) is null)
        {
            _late.Stray(parent);
            return;
        }
        var fill = false;
        EnterWrite();
        try
        {
            // Whether a root is there is for its watcher and recovery.
            if (_fullRoots.Contains(NormalizeDir(path)))
                return;
            if (info is not null)
                fill = AddPath(path, info is DirectoryInfo, info);
            else if (FindNode(path) is { } index && PathOf(index) is { } found)
            {
                RemoveSubtree(index, found);
                CompactIfMostlyDead();
            }
        }
        finally
        {
            ExitWrite();
        }
        if (fill)
            QueueSubtreeFill(path);
    }

    /// <summary>What is at a path now: a directory, a file, or null.
    /// Never under the write lock.</summary>
    private static FileSystemInfo? Stat(string path)
    {
        try
        {
            var directory = new DirectoryInfo(path);
            if (directory.Exists)
                return directory;
            var file = new FileInfo(path);
            return file.Exists ? file : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private void CreateNow(string path, bool isDirectory)
    {
        // The one stat a patch makes, before the lock: a node lands
        // with its size and times as a walked one does. A path already
        // gone (a write-through for something its caller made and a
        // watcher removed first) lands blank.
        FileSystemInfo? info = null;
        try
        {
            FileSystemInfo candidate = isDirectory ? new DirectoryInfo(path) : new FileInfo(path);
            if (candidate.Exists)
                info = candidate;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
        }
        bool fill;
        EnterWrite();
        try
        {
            fill = AddPath(path, isDirectory, info);
        }
        finally
        {
            ExitWrite();
        }
        if (fill)
            QueueSubtreeFill(path);
    }

    public void ApplyRemove(string path)
    {
        if (!Drives.IsLocal(path))
            return;
        Dispatch(path, () => RemoveNow(path), () =>
        {
            RemoveNow(path);
            SettleNow(path);
        });
    }

    private void RemoveNow(string path)
    {
        EnterWrite();
        try
        {
            if (FindNode(path) is { } index && PathOf(index) is { } found)
                RemoveSubtree(index, found);
            CompactIfMostlyDead();
        }
        finally
        {
            ExitWrite();
        }
    }

    public void ApplyRename(string oldPath, string newPath)
    {
        if (!Drives.IsLocal(oldPath) || !Drives.IsLocal(newPath))
            return;
        if (IsCovered(oldPath) && Stat(newPath) is DirectoryInfo)
            _late.MovedAhead(oldPath, newPath);
        DispatchRename(oldPath, newPath, observed: false);
    }

    /// <summary>A rename within a directory being filled waits with the
    /// rest of what happened there. One across its edge is a removal on
    /// one side and an arrival on the other, so that the side outside
    /// does not wait.</summary>
    /// <param name="ahead">The watcher's word of a move the index has
    /// from the one who made it.</param>
    private void DispatchRename(string oldPath, string newPath, bool observed, bool ahead = false)
    {
        var from = HolderOf(oldPath);
        var to = HolderOf(newPath);
        if (from == to)
            Dispatch(oldPath, () => RenameNow(oldPath, newPath, observed, ahead),
                () => RenameNow(oldPath, newPath, observed: true, ahead));
        else
        {
            Settle(oldPath);
            Settle(newPath);
        }
    }

    private void RenameNow(string oldPath, string newPath, bool observed, bool ahead)
    {
        // What arrived, stated before the lock: the rename of a name
        // the index never knew - a folder made and renamed before its
        // create was read - is that name's arrival.
        var arrived = Stat(newPath);
        // Something at the old name too, when the event is late: made
        // there since, or put back. (A change of case finds itself.)
        var remains = observed && Stat(oldPath) is not null
            && !string.Equals(NormalizeDir(oldPath), NormalizeDir(newPath), StringComparison.OrdinalIgnoreCase);
        var fill = false;
        var oldFill = false;
        EnterWrite();
        try
        {
            var (oldParent, _) = SplitPath(oldPath);
            var (newParent, newName) = SplitPath(newPath);
            if (newParent is null)
                return;
            var strays = _late.TakeStrays(oldPath);
            if (FindNode(oldPath) is not { } index)
            {
                if (arrived is null)
                    return;
                fill = AddPath(newPath, arrived is DirectoryInfo, arrived);
                // There already, and not by a move we were told of: it may
                // be some other folder that the index has there.
                if ((strays || (observed && !ahead)) && FindNode(newPath) is { } known)
                    fill |= Owe(known);
                return;
            }
            // Moved back since, or moved on and the name used again.
            if (remains && arrived is null)
            {
                oldFill = Owe(index);
                return;
            }
            // Both are there, and the index has both: which of them it
            // moved already can't be told, so each is looked into.
            if (remains && FindNode(newPath) is { } both && _nodes[both].Parent >= 0)
            {
                oldFill = Owe(index);
                fill = Owe(both);
                return;
            }
            var node = _nodes[index];
            var fromPath = PathOf(index)!;
            var displaced = false;
            // Browsing got to the new name first, and listed it with
            // nothing above it: what is moved here takes its place.
            var newKey = NormalizeDir(newPath);
            if (DirectoryAt(newKey) is { } early && early != index
                && _nodes[early].Parent < 0 && !_fullRoots.Contains(newKey))
            {
                RemoveSubtree(early, newKey);
                displaced = true;
            }
            var beside = string.Equals(oldParent, newParent, StringComparison.OrdinalIgnoreCase);
            if (beside && node.Parent < 0 && DirectoryAt(NormalizeDir(newParent)) is null)
            {
                // A fragment browsing listed, with nothing above it: its
                // name is its whole path.
                RepathDirectory(index, fromPath, NormalizeDir(newPath), node);
            }
            else if (beside && node.Parent >= 0)
            {
                // As for a move: whatever the index still holds under
                // the new name is stale (the disk has one thing there,
                // and it is this), and two siblings of one name would
                // leave the map naming the wrong one.
                if (node.Parent >= 0 && FindChild(node.Parent, newName) is { } occupant
                    && occupant != index)
                {
                    RemoveSubtree(occupant, Path.Combine(newParent, _nodes[occupant].Name));
                    displaced = true;
                }
                if (node.IsDirectory)
                    RepathDirectory(index, fromPath, newName, node);
                else
                    node.Name = newName;
                if (node.Parent >= 0)
                    Bump(node.Parent);
            }
            else
            {
                // A move. The subtree is already known, so it moves
                // with its node: unlink from the old parent, link under
                // the new, re-key every directory below. Nothing is
                // read from disk. Moved out of the forest, the node is
                // simply gone.
                if (DirectoryAt(NormalizeDir(newParent)) is not { } newParentIndex)
                {
                    RemoveSubtree(index, fromPath);
                    return;
                }
                // The disk cannot move a folder into itself, so a
                // destination inside the node means the tree is wrong;
                // linking it would make a loop. Rewalk instead.
                if (IsWithin(newParentIndex, index))
                {
                    _log?.Invoke($"index inconsistency: moving {fromPath} under {newParent} would loop; rewalking");
                    RecoverRootOf(NormalizeDir(fromPath));
                    return;
                }
                // A stale occupant of the destination name (a fragment
                // browsed before the name was reused) gives way.
                if (FindChild(newParentIndex, newName) is { } occupant && occupant != index)
                {
                    RemoveSubtree(occupant, PathOf(occupant)!);
                    displaced = true;
                }
                if (node.IsDirectory)
                    RemoveDirKeys(index, fromPath);
                if (node.Parent >= 0)
                {
                    _nodes[node.Parent].Children?.Remove(index);
                    Bump(node.Parent);
                }
                node.Parent = newParentIndex;
                node.Name = newName;
                (_nodes[newParentIndex].Children ??= new List<int>()).Add(index);
                Bump(newParentIndex);
                if (node.IsDirectory)
                    AddDirKeys(index, PathOf(index)!);
            }
            if (node.IsDirectory)
                RepathInFlight(fromPath, PathOf(index)!);
            if (arrived is not null && arrived is DirectoryInfo != node.IsDirectory)
                // Not what the index had under the old name.
                fill = AddPath(newPath, arrived is DirectoryInfo, arrived);
            else
            {
                if (arrived is not null)
                    node.Take(arrived);
                // A fill queued under the old path finds nothing there,
                // and a subtree arriving from shallow coverage may have
                // holes: under a full root either is re-queued here.
                // Within one, a whole subtree queues nothing. With the
                // old name in use again, what was heard of the contents
                // before now was looked for in the wrong folder.
                if (strays || displaced || remains || !Settled(index))
                    fill = Owe(index);
            }
        }
        finally
        {
            ExitWrite();
            // Here, not after: some of the above returns early.
            if (fill)
                QueueSubtreeFill(newPath);
            if (oldFill)
                QueueSubtreeFill(oldPath);
            if (remains)
            {
                SettleNow(oldPath);
                SettleNow(newPath);
            }
        }
    }

    /// <summary>Note that a directory's contents are to be walked in.
    /// True when the caller must queue it: one outside every full root
    /// is filled by browsing. Under the write lock.</summary>
    private bool Owe(int index)
    {
        var node = _nodes[index];
        if (!node.IsDirectory || node.IsReparse || PathOf(index) is not { } path || !IsCoveredUnlocked(NormalizeDir(path)))
            return false;
        node.Owed = true;
        // One already running may have been past what this is owed for.
        lock (_inFlight)
            foreach (var fill in _inFlight)
                if (string.Equals(fill.Prefix, NormalizeDir(path), StringComparison.OrdinalIgnoreCase))
                    fill.Stale = true;
        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        _work.CompleteAdding();
        // The builder thread starts watchers as roots land, so the
        // list needs the same lock here.
        lock (_watchers)
        {
            foreach (var watcher in _watchers)
                watcher.Dispose();
            _watchers.Clear();
        }
        _changes.Dispose();
        // The builder notices disposal within a walk worker's wait
        // slice and drops out; a join bounds the wait so a caller's
        // sandbox is not deleted under a splice that has not seen the
        // flag yet. Past the bound, the walk's own checks make its
        // splice a no-op.
        _builder?.Join(TimeSpan.FromSeconds(5));
        // The rw-lock is deliberately not disposed: watcher events
        // already in flight on pool threads may still be inside it,
        // and an ObjectDisposedException there would kill the process.
    }

    // -- The builder thread --

    private void BuilderLoop()
    {
        foreach (var item in _work.GetConsumingEnumerable())
        {
            if (_disposed)
            {
                item.Done?.TrySetResult(IndexOutcome.Cancelled);
                continue;
            }
            if (item.Root.Length == 0)
            {
                _ready = true;
                continue;
            }
            try
            {
                var outcome = item.Subtree
                    ? RunSubtreeFill(item.Root)
                    : item.Recovery
                        ? RunRecovery(item.Root)
                        : RunEnsure(item);
                item.Done?.TrySetResult(outcome);
            }
            catch (Exception e)
            {
                // The builder must survive anything; a poisoned walk
                // is a logged failure, not a dead index.
                _log?.Invoke($"walk of {DisplayRoot(item.Root)} failed: {e.Message}");
                item.Done?.TrySetResult(IndexOutcome.Refused);
            }
        }
    }

    private IndexOutcome RunEnsure(WorkItem item)
    {
        if (item.Cancellation.IsCancellationRequested)
            return IndexOutcome.Cancelled;
        if (IsCovered(item.Root))
            return IndexOutcome.AlreadyCovered;

        // The watcher arms before the walk so nothing created mid-walk
        // can slip between enumeration and watching; its events buffer
        // until the forest lands and replay after the splice.
        var pending = Watch(item.Root, out var watchTrouble);
        var walk = Walk(item.Root, item.Cancellation);
        WalkLandedForTest?.Invoke(item.Root);
        if (_disposed || item.Cancellation.IsCancellationRequested)
        {
            DisposeWatcher(item.Root);
            return IndexOutcome.Cancelled;
        }

        if (Refusable(walk))
        {
            DisposeWatcher(item.Root);
            _log?.Invoke(
                $"refused {DisplayRoot(item.Root)} - {Counted(walk.Errors, "error")} against " +
                $"{Counted(walk.Files, "file")}: {string.Join(" | ", walk.ErrorSamples)}");
            if (item.Announce)
                _announcements.Enqueue(
                    $"{DisplayRoot(item.Root)} was not indexed. See the indexing log.");
            return IndexOutcome.Refused;
        }

        List<string> absorbed;
        EnterWrite();
        try
        {
            absorbed = RemoveCoveredBy(item.Root);
            Splice(walk.Nodes, walk.Directories);
            _fullRoots.Add(NormalizeDir(item.Root));
        }
        finally
        {
            ExitWrite();
        }
        foreach (var narrower in absorbed)
            DisposeWatcher(narrower);

        _log?.Invoke(LogLine("indexed", item.Root, walk));
        if (item.Announce)
            _announcements.Enqueue(Announcement(item.Root, walk.Files));
        AnnounceWatchTrouble(item.Root, watchTrouble);
        pending?.Deliver();
        return IndexOutcome.Indexed;
    }

    /// <summary>Test seam: point a key at another directory's node -
    /// the stale entry no code path should leave, for the tests that
    /// prove one is never acted on.</summary>
    internal void MisdirectForTest(string key, string at)
    {
        EnterWrite(names: false);
        try
        {
            _directories[NormalizeDir(key)] = _directories[NormalizeDir(at)];
        }
        finally
        {
            ExitWrite();
        }
    }

    /// <summary>Test seam: nodes held, tombstones included.</summary>
    internal int NodeCountForTest
    {
        get
        {
            _lock.EnterReadLock();
            try
            {
                return _nodes.Count;
            }
            finally
            {
                _lock.ExitReadLock();
            }
        }
    }

    /// <summary>Test seam: runs on the builder thread after a root's
    /// walk enumerated but before its forest lands - the window whose
    /// changes the pre-armed watcher must not lose. Null in
    /// production.</summary>
    internal Action<string>? WalkLandedForTest;

    private IndexOutcome RunRecovery(string root)
    {
        // Before the walk, not after: an error of the watcher armed
        // below is of events this walk may have missed, and is a
        // recovery of its own.
        lock (_recovering)
            _recovering.Remove(root);
        if (!IsFullRoot(root))
            return IndexOutcome.Cancelled;
        // The old watcher is failed or stale either way; the
        // fresh one arms before the rewalk, buffering like a
        // first index.
        DisposeWatcher(root);
        var pending = Watch(root, out var watchTrouble);
        var walk = Walk(root, CancellationToken.None);
        WalkLandedForTest?.Invoke(root);
        if (_disposed)
        {
            DisposeWatcher(root);
            return IndexOutcome.Cancelled;
        }
        var dropped = Refusable(walk);
        var hadOld = false;
        var removed = false;
        EnterWrite();
        try
        {
            // Taken off the list while it was walked: nothing lands.
            removed = !_fullRoots.Contains(NormalizeDir(root));
            if (!removed)
            {
                if (_directories.TryGetValue(NormalizeDir(root), out var oldIndex))
                {
                    hadOld = true;
                    RemoveRootNode(oldIndex, NormalizeDir(root));
                    Compact();
                }
                if (dropped)
                    _fullRoots.Remove(NormalizeDir(root));
                else
                    Splice(walk.Nodes, walk.Directories);
            }
        }
        finally
        {
            ExitWrite();
        }
        if (removed)
        {
            DisposeWatcher(root);
            return IndexOutcome.Cancelled;
        }
        if (dropped)
        {
            DisposeWatcher(root);
            _log?.Invoke(
                $"dropped {DisplayRoot(root)} - unreadable after a watcher error: " +
                string.Join(" | ", walk.ErrorSamples));
            if (hadOld)
                _announcements.Enqueue($"{DisplayRoot(root)} was dropped.");
            return IndexOutcome.Refused;
        }
        _log?.Invoke(LogLine("recovered after a watcher error", root, walk));
        AnnounceWatchTrouble(root, watchTrouble);
        pending?.Deliver();
        return IndexOutcome.Indexed;
    }

    private bool IsFullRoot(string root)
    {
        _lock.EnterReadLock();
        try
        {
            return _fullRoots.Contains(NormalizeDir(root));
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>The triage rule: a walk drowning in errors - at least
    /// ten for every file it managed to index - is presumed broken and
    /// is not worth keeping. A clean empty folder passes.</summary>
    private static bool Refusable(WalkResult walk) =>
        walk.Errors > 0 && walk.Errors >= 10L * walk.Files;

    /// <summary>A watcher error means events were lost (an overflowed
    /// buffer, or the volume went away) and the root's forest can no
    /// longer be trusted: queue a silent rebuild. Only a root that
    /// stopped existing altogether says anything. Duplicate triggers
    /// for a root already queued are dropped.</summary>
    internal void BeginRecovery(string root)
    {
        if (_disposed)
            return;
        lock (_recovering)
        {
            if (!_recovering.Add(root))
                return;
        }
        try
        {
            _work.Add(new WorkItem(root, Announce: false, Recovery: true,
                CancellationToken.None, Done: null));
        }
        catch (InvalidOperationException)
        {
            // Disposed between the check and the add.
        }
    }

    /// <summary>The test seam for recovery: run it synchronously on
    /// the caller's thread.</summary>
    internal void Recover(string root)
    {
        lock (_recovering)
        {
            if (!_recovering.Add(root))
                return;
        }
        RunRecovery(root);
    }

    // -- Subtree fills --

    private void QueueSubtreeFill(string path)
    {
        try
        {
            _work.Add(new WorkItem(path, Announce: false, Recovery: false,
                CancellationToken.None, Done: null, Subtree: true));
        }
        catch (InvalidOperationException)
        {
            // Disposed.
        }
    }

    /// <summary>Test seam: runs on the builder thread after a subtree
    /// walk enumerated but before it splices - the window whose events
    /// the in-flight pen holds. Null in production.</summary>
    internal Action<string>? SubtreeWalkedForTest;

    /// <summary>Walk a directory that landed by write-through and
    /// splice its contents under its node. The walk runs detached,
    /// outside the lock; a pen registered first holds every mutation
    /// inside the directory until the splice, then replays them - so
    /// what browsing or an earlier event put below the node is a subset
    /// of what the walk saw and is replaced, and what changed since
    /// lands on top. A rename of the directory or one above it applies
    /// at once, and the walk, which went by the old path, is done again
    /// by the new one; a removal ends the fill.</summary>
    private IndexOutcome RunSubtreeFill(string path)
    {
        var key = NormalizeDir(path);
        // The directory this is a fill of, whatever it comes to be
        // called, and whatever comes to have its name.
        Node node;
        InFlightFill fill;
        _lock.EnterReadLock();
        try
        {
            if (!_directories.TryGetValue(key, out var index) || _nodes[index].Deleted)
                return IndexOutcome.Cancelled;
            node = _nodes[index];
            // An ancestor's walk brought it.
            if (!node.Owed)
                return IndexOutcome.AlreadyCovered;
            // Before the lock goes: a rename must find it.
            fill = new InFlightFill { Prefix = key, Pen = new PendingEvents() };
            lock (_inFlight)
                _inFlight.Add(fill);
        }
        finally
        {
            _lock.ExitReadLock();
        }

        try
        {
            while (true)
            {
                if (FillOnce(fill, node) is not { } outcome)
                    continue;
                // Replayed before the pen goes: what arrives meanwhile is
                // later than what is in it, and must not pass it.
                fill.Pen.Deliver();
                lock (_inFlight)
                {
                    // Moved between the landing and here, what was held
                    // told of paths that were gone.
                    if (!fill.Stale)
                        return outcome;
                    if (outcome == IndexOutcome.Indexed)
                    {
                        fill.Pen = new PendingEvents();
                        continue;
                    }
                }
                // This one is gone, and what was held was of another that
                // had taken its name.
                OweWhatIsAt(fill.Prefix);
                return outcome;
            }
        }
        finally
        {
            lock (_inFlight)
                _inFlight.Remove(fill);
            // Empty unless the walk threw.
            fill.Pen.Deliver();
        }
    }

    private void OweWhatIsAt(string path)
    {
        var owed = false;
        EnterWrite(names: false);
        try
        {
            owed = DirectoryAt(path) is { } index && Owe(index);
        }
        finally
        {
            ExitWrite();
        }
        if (owed)
            QueueSubtreeFill(path);
    }

    /// <summary>One walk of a fill, or null when the directory moved
    /// under it and it is to be done again.</summary>
    private IndexOutcome? FillOnce(InFlightFill fill, Node node)
    {
        string path;
        lock (_inFlight)
        {
            path = fill.Prefix;
            fill.Stale = false;
            // The walk to come sees all that these tell of, and they
            // tell it by the old name.
            fill.Pen.Forget();
        }
        var walk = Walk(path, CancellationToken.None);
        SubtreeWalkedForTest?.Invoke(path);
        if (_disposed)
            return IndexOutcome.Cancelled;
        EnterWrite();
        try
        {
            if (node.Deleted)
                return IndexOutcome.Cancelled;
            if (fill.Stale)
                return null;
            var prefix = fill.Prefix;
            if (DirectoryAt(prefix) is not { } index || _nodes[index] != node)
                return IndexOutcome.Cancelled;
            KeepIds(node, _nodes, walk.Nodes[0], walk.Nodes);
            if (node.Children is { } stale)
                foreach (var child in stale)
                    RemoveDescendants(child, Path.Combine(prefix, _nodes[child].Name));
            // The walk's own root is redundant: its children move
            // under the existing node and it is tombstoned. Keys
            // are derived afresh from the node's current path, so
            // the walk's own (walk-time) keys are not spliced.
            var offset = _nodes.Count;
            Splice(walk.Nodes, new Dictionary<string, int>());
            var walkRoot = _nodes[offset];
            node.Children = walkRoot.Children ?? new List<int>();
            foreach (var child in node.Children)
                _nodes[child].Parent = index;
            node.Enumerated = walkRoot.Enumerated;
            node.Owed = false;
            walkRoot.Children = null;
            walkRoot.Deleted = true;
            _dead++;
            AddDirKeys(index, prefix);
            Bump(index);
            CompactIfMostlyDead();
        }
        finally
        {
            ExitWrite();
        }
        if (walk.Errors > 0)
            _log?.Invoke(LogLine("filled", path, walk));
        return IndexOutcome.Indexed;
    }

    /// <summary>Give what a walk found the identity of what the index
    /// had there by the same name, so that a pane browsing a folder when
    /// its walk lands keeps its cursor and marks.</summary>
    private static void KeepIds(Node old, List<Node> olds, Node walked, List<Node> walkeds)
    {
        if (old.Children is not { Count: > 0 } had || walked.Children is not { Count: > 0 } has)
            return;
        var byName = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in had)
            if (!olds[child].Deleted)
                byName[olds[child].Name] = olds[child];
        foreach (var child in has)
            if (byName.TryGetValue(walkeds[child].Name, out var same) && same.IsDirectory == walkeds[child].IsDirectory)
            {
                walkeds[child].Id = same.Id;
                KeepIds(same, olds, walkeds[child], walkeds);
            }
    }

    /// <summary>Apply a mutation now, or hold it in the pen of the
    /// in-flight fill whose directory contains the path. Guarded either
    /// way: a held one runs on the builder thread, where a throw would
    /// lose the rest of the pen.</summary>
    /// <param name="late">What to do instead once it has been held, for
    /// one whose caller is taken at its word: by then that is as old as
    /// any event of the watcher's.</param>
    private void Dispatch(string path, Action apply, Action? late = null)
    {
        if (HolderOf(path) is { } holder)
            holder.Pen.Dispatch(() => Guarded(late ?? apply));
        else
            Guarded(apply);
    }

    private InFlightFill? HolderOf(string path)
    {
        var key = NormalizeDir(path);
        lock (_inFlight)
            return _inFlight.Find(fill => IsInside(key, fill.Prefix));
    }

    /// <summary>A directory moved or was renamed: any fill in flight
    /// under it follows. Under the write lock.</summary>
    private void RepathInFlight(string fromPath, string toPath)
    {
        var from = NormalizeDir(fromPath);
        var to = NormalizeDir(toPath);
        lock (_inFlight)
        {
            foreach (var fill in _inFlight)
                if (string.Equals(fill.Prefix, from, StringComparison.OrdinalIgnoreCase)
                    || IsInside(fill.Prefix, from))
                {
                    fill.Prefix = to + fill.Prefix[from.Length..];
                    fill.Stale = true;
                }
        }
    }

    /// <summary>Whether every directory under the node (and the node)
    /// has its children listed and no walk owed, junctions excepted.
    /// Under either lock.</summary>
    private bool Settled(int index)
    {
        var node = _nodes[index];
        if (!node.IsDirectory || node.IsReparse)
            return true;
        if (!node.Enumerated || node.Owed)
            return false;
        if (node.Children is { } children)
            foreach (var child in children)
                if (!_nodes[child].Deleted && !Settled(child))
                    return false;
        return true;
    }

    /// <summary>
    /// <see cref="IsCovered"/> for a caller already under a lock.</summary>
    private bool IsCoveredUnlocked(string key) =>
        _fullRoots.Contains(key) || _fullRoots.Any(root => IsInside(key, root));

    // -- Walking --

    private sealed record WalkResult(
        List<Node> Nodes, Dictionary<string, int> Directories,
        int Files, int Errors, IReadOnlyList<string> ErrorSamples);

    /// <summary>Enumerate one root recursively into a fresh forest.
    /// Directories fan out across a small worker pool - metadata reads
    /// on one volume parallelize well - but each directory's children
    /// land in one locked stretch, so sibling order stays enumeration
    /// order. Roots themselves stay serial: one busy volume at a
    /// time.</summary>
    private WalkResult Walk(string root, CancellationToken cancellation)
    {
        var nodes = new List<Node>();
        var directories = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var errors = 0;
        var samples = new HashSet<string>(StringComparer.Ordinal);

        var rootIndex = nodes.Count;
        nodes.Add(new Node
        {
            Id = NewId(),
            Name = NormalizeDir(root),
            Parent = -1,
            IsDirectory = true,
            Children = new List<int>(),
        });
        directories[NormalizeDir(root)] = rootIndex;

        var pending = new ConcurrentQueue<(string Path, int Index)>();
        pending.Enqueue((root, rootIndex));
        // Directories queued or mid-enumeration; the walk is done when
        // it reaches zero, so a worker's own decrement comes after its
        // children are queued.
        var outstanding = 1;
        // One permit per queued directory, so idle workers sleep
        // instead of spinning; the count reaching zero releases every
        // worker to notice and exit. The timed wait is the fallback
        // for disposal and cancellation, which signal nothing.
        using var available = new SemaphoreSlim(1);
        // Four do it nearly as fast as eight (1.1 million files in 1.9
        // seconds against 1.5) for three quarters of the processor time,
        // and below normal they give way to whatever the user is doing.
        var workerCount = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);

        void Work()
        {
            while (true)
            {
                available.Wait(100);
                if (Volatile.Read(ref outstanding) == 0
                    || _disposed || cancellation.IsCancellationRequested)
                    return;
                if (!pending.TryDequeue(out var item))
                    continue;
                // Whatever a directory throws - the System.IO pair, or
                // something novel - is that directory's error, never
                // the worker's death; the decrement is owed regardless,
                // or the walk would never finish.
                try
                {
                    Enumerated(item);
                }
                catch (Exception e)
                {
                    lock (nodes)
                    {
                        errors++;
                        if (samples.Count < 5)
                            samples.Add(e.Message);
                    }
                }
                finally
                {
                    if (Interlocked.Decrement(ref outstanding) == 0)
                        available.Release(workerCount);
                }
            }
        }

        void Enumerated((string Path, int Index) item)
        {
            var entries = Enumerate(item.Path);
            var descend = new List<(string Path, int Index)>();
            lock (nodes)
            {
                foreach (var entry in entries)
                {
                    var isDirectory = (entry.Attributes & FileAttributes.Directory) != 0;
                    var isReparse = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
                    var index = nodes.Count;
                    var node = new Node
                    {
                        Id = NewId(),
                        Name = entry.Name,
                        Parent = item.Index,
                        IsDirectory = isDirectory,
                        Children = isDirectory ? new List<int>() : null,
                        IsReparse = isDirectory && isReparse,
                    };
                    node.Take(entry);
                    nodes.Add(node);
                    nodes[item.Index].Children!.Add(index);
                    if (!isDirectory)
                        continue;
                    directories[NormalizeDir(entry.FullName)] = index;
                    // Junctions and symlinks are listed, never
                    // descended: they alias content indexed at its
                    // real home, and following them can cycle.
                    if (!isReparse)
                        descend.Add((entry.FullName, index));
                }
                // Children fully listed; anything below a failed
                // or skipped directory stays Unknown instead.
                nodes[item.Index].Enumerated = true;
            }
            foreach (var next in descend)
            {
                Interlocked.Increment(ref outstanding);
                pending.Enqueue(next);
                available.Release();
            }
        }

        var workers = new Thread[workerCount];
        for (var i = 0; i < workers.Length; i++)
        {
            workers[i] = new Thread(Work)
            {
                IsBackground = true,
                Name = $"file-index-walk-{i}",
                Priority = ThreadPriority.BelowNormal,
            };
            workers[i].Start();
        }
        foreach (var worker in workers)
            worker.Join();

        var files = nodes.Count(n => !n.IsDirectory);
        return new WalkResult(nodes, directories, files, errors, samples.ToList());
    }

    // -- Shallow fill (browsing's cache) --

    /// <summary>Walk one directory - not recursively - into the index
    /// and return its listing. Null when it cannot be read. The
    /// enumeration happens outside the lock; the splice re-checks, so
    /// concurrent fills of the same directory stay consistent. With
    /// <paramref name="force"/> an enumerated node is reconciled with
    /// the disk again; without, its listing is served as it is.</summary>
    private IReadOnlyList<IndexHit>? ShallowFill(string directory, bool force)
    {
        List<FileSystemInfo> entries;
        DirectoryInfo self;
        try
        {
            // The directory's own figures, taken before the listing:
            // an entry that arrives between the two moves the modified
            // time past the one recorded, so RevalidateCrumb errs
            // towards a refresh, never away from one.
            self = new DirectoryInfo(directory);
            _ = self.LastWriteTimeUtc;
            entries = Enumerate(directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return null;
        }

        var key = NormalizeDir(directory);
        EnterWrite();
        try
        {
            if (!_directories.TryGetValue(key, out var index) || _nodes[index].Deleted)
            {
                // Under a full root, it is one the watcher has yet to
                // tell of. Kept, it would be a second tree for the first
                // to trip over; the listing is served and forgotten.
                if (IsCoveredUnlocked(key))
                    return entries.Select(e => new IndexHit(Path.Combine(directory, e.Name), e.Name, IsDirectoryEntry(e),
                        e is FileInfo file ? file.Length : null, e.LastWriteTimeUtc, e.CreationTimeUtc)).ToList();
                // Unknown to the forest: a free-standing shallow root.
                // If browsing later fills its parent, the fill links
                // this fragment back in.
                index = _nodes.Count;
                _nodes.Add(new Node
                {
                    Id = NewId(),
                    Name = key,
                    Parent = -1,
                    IsDirectory = true,
                    Children = new List<int>(),
                });
                _directories[key] = index;
            }
            var node = _nodes[index];
            if (force || !node.Enumerated)
            {
                node.Take(self);
                Reconcile(index, key, entries);
                node.Enumerated = true;
                Bump(index);
            }
            return ChildrenOf(index, directory);
        }
        finally
        {
            ExitWrite();
        }
    }

    /// <summary>Bring a directory node's children in line with a fresh
    /// listing while keeping every node that is still there - and so
    /// its identity, its marks in any pane, and whatever crumbs hang
    /// below it. Three passes: an entry matches the child of the same
    /// name and kind; an entry left over matches a leftover child of
    /// the same creation time, when that time names exactly one of
    /// each (a rename from outside - creation time survives a rename,
    /// a move, an edit, and even a save that replaces the file, which
    /// NTFS tunnels; only a genuinely new file gets a new one); the
    /// rest are gone or new. A new directory entry that an earlier
    /// free-standing fill already describes links that fragment in
    /// rather than duplicating it. Under the write lock.</summary>
    private void Reconcile(int index, string key, List<FileSystemInfo> entries)
    {
        var node = _nodes[index];
        var old = (node.Children ?? new List<int>())
            .Where(child => !_nodes[child].Deleted)
            .ToList();
        var kept = new int[entries.Count];
        Array.Fill(kept, -1);
        var used = new HashSet<int>();

        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in old)
            byName[_nodes[child].Name] = child;
        for (var i = 0; i < entries.Count; i++)
            if (byName.TryGetValue(entries[i].Name, out var child)
                && _nodes[child].IsDirectory == IsDirectoryEntry(entries[i]))
            {
                kept[i] = child;
                used.Add(child);
            }

        var byCreated = new Dictionary<long, List<int>>();
        foreach (var child in old)
            if (!used.Contains(child) && _nodes[child].Created != 0)
                (byCreated.TryGetValue(_nodes[child].Created, out var list)
                    ? list
                    : byCreated[_nodes[child].Created] = new List<int>()).Add(child);
        var byCreatedEntries = new Dictionary<long, int>();
        for (var i = 0; i < entries.Count; i++)
            if (kept[i] < 0)
                byCreatedEntries[entries[i].CreationTimeUtc.Ticks] =
                    byCreatedEntries.ContainsKey(entries[i].CreationTimeUtc.Ticks) ? -1 : i;
        foreach (var (created, candidates) in byCreated)
        {
            if (candidates.Count != 1 || !byCreatedEntries.TryGetValue(created, out var i) || i < 0)
                continue;
            var child = candidates[0];
            if (_nodes[child].IsDirectory != IsDirectoryEntry(entries[i]))
                continue;
            // The same node under a new name.
            if (_nodes[child].IsDirectory)
                RepathDirectory(child, Path.Combine(key, _nodes[child].Name),
                    entries[i].Name, _nodes[child]);
            else
                _nodes[child].Name = entries[i].Name;
            kept[i] = child;
            used.Add(child);
        }

        foreach (var child in old)
            if (!used.Contains(child))
                RemoveDescendants(child, Path.Combine(key, _nodes[child].Name));

        var children = new List<int>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var isDirectory = IsDirectoryEntry(entry);
            if (kept[i] >= 0)
            {
                _nodes[kept[i]].Take(entry);
                children.Add(kept[i]);
                continue;
            }
            var childKey = NormalizeDir(entry.FullName);
            if (isDirectory && _directories.TryGetValue(childKey, out var fragment)
                && _nodes[fragment].Parent < 0 && !_nodes[fragment].Deleted)
            {
                _nodes[fragment].Parent = index;
                _nodes[fragment].Name = entry.Name;
                _nodes[fragment].Take(entry);
                children.Add(fragment);
                continue;
            }
            var childIndex = _nodes.Count;
            var child = new Node
            {
                Id = NewId(),
                Name = entry.Name,
                Parent = index,
                IsDirectory = isDirectory,
                Children = isDirectory ? new List<int>() : null,
                IsReparse = isDirectory
                    && (entry.Attributes & FileAttributes.ReparsePoint) != 0,
            };
            child.Take(entry);
            _nodes.Add(child);
            children.Add(childIndex);
            if (isDirectory)
                _directories[childKey] = childIndex;
        }
        node.Children = children;
    }

    private static bool IsDirectoryEntry(FileSystemInfo entry) =>
        (entry.Attributes & FileAttributes.Directory) != 0;

    // -- Splicing and coverage bookkeeping --

    /// <summary>Append a freshly built forest: its nodes rebase past
    /// the existing ones, and its directory map re-keys to match.
    /// Under the write lock.</summary>
    private void Splice(List<Node> nodes, Dictionary<string, int> directories)
    {
        var offset = _nodes.Count;
        // One fresh stamp for every directory arriving: a pane that
        // listed a crumb this forest replaces must see a change.
        var stamp = ++_stamp;
        foreach (var node in nodes)
        {
            if (node.Parent >= 0)
                node.Parent += offset;
            if (node.Children is { } children)
                for (var i = 0; i < children.Count; i++)
                    children[i] += offset;
            if (node.IsDirectory)
                node.Version = stamp;
            _nodes.Add(node);
        }
        foreach (var (path, index) in directories)
            _directories[path] = index + offset;
    }

    /// <summary>Remove forests the incoming root covers - narrower
    /// full roots and free-standing shallow fragments - so its splice
    /// cannot duplicate them, and compact the debris away. Returns the
    /// absorbed full roots so their watchers can be dropped outside
    /// the lock. (A shallow child node of a surviving fragment at the
    /// root's own path is left as a harmless name-only husk: the
    /// directory map points at the new forest.)</summary>
    private List<string> RemoveCoveredBy(string root)
    {
        var key = NormalizeDir(root);
        var doomedFragments = new List<(int Index, string Path)>();
        foreach (var (path, index) in _directories)
            if (_nodes[index].Parent < 0 && !_nodes[index].Deleted
                && (string.Equals(path, key, StringComparison.OrdinalIgnoreCase)
                    || IsInside(path, key)))
                doomedFragments.Add((index, path));
        foreach (var (index, path) in doomedFragments)
            RemoveSubtree(index, path);

        var absorbed = _fullRoots
            .Where(existing => IsInside(existing, key))
            .ToList();
        foreach (var narrower in absorbed)
            _fullRoots.Remove(narrower);

        if (doomedFragments.Count > 0)
            Compact();
        return absorbed;
    }

    internal void DisposeWatcher(string root)
    {
        lock (_watchers)
        {
            for (var i = _watchers.Count - 1; i >= 0; i--)
                if (string.Equals(NormalizeDir(_watchers[i].Path), NormalizeDir(root),
                        StringComparison.OrdinalIgnoreCase))
                {
                    _watchers[i].Dispose();
                    _watchers.RemoveAt(i);
                }
        }
    }

    // -- Messages --

    /// <summary>The per-root completion message: "C: indexed,
    /// 1.5 million files." Error detail lives in the log, not in
    /// speech.</summary>
    private static string Announcement(string root, int files)
    {
        var noun = files == 1 ? "file" : "files";
        return $"{DisplayRoot(root)} indexed, {FormatCount(files)} {noun}.";
    }

    private string LogLine(string verb, string root, WalkResult walk)
    {
        var line = $"{verb} {DisplayRoot(root)} - {Counted(walk.Files, "file")}, "
            + Counted(walk.Errors, "error");
        if (walk.Errors > 0)
            line += ": " + string.Join(" | ", walk.ErrorSamples);
        return line;
    }

    private static string Counted(int count, string noun) =>
        count == 1 ? $"1 {noun}" : $"{count:N0} {noun}s";

    /// <summary>How a root reads aloud: "C:" for a drive, the path
    /// otherwise.</summary>
    private static string DisplayRoot(string root) =>
        root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>Counts the way they read aloud: "1.5 million",
    /// "230 thousand", "512".</summary>
    private static string FormatCount(int count) => count switch
    {
        >= 1_000_000 => $"{count / 1_000_000.0:0.0} million",
        >= 1_000 => $"{count / 1_000} thousand",
        _ => count.ToString(),
    };

    // -- Watchers --

    /// <summary>The holding pen between arming a root's watcher and its
    /// forest landing. The watcher starts before the walk, so a change
    /// in that window cannot slip by unseen - but it also cannot apply
    /// yet, because the splice would replace whatever it touched. So
    /// events buffer here, and <see cref="Deliver"/> replays the
    /// backlog in arrival order once the forest is in, then switches
    /// to direct dispatch. Replay is safe against what the walk
    /// already saw: each looks at the disk again.</summary>
    private sealed class PendingEvents
    {
        private readonly object _gate = new();
        private List<Action>? _backlog = new();

        /// <summary>Run the handler now, or queue it while the root's
        /// forest is still landing.</summary>
        public void Dispatch(Action apply)
        {
            lock (_gate)
            {
                if (_backlog is { } backlog)
                {
                    backlog.Add(apply);
                    return;
                }
            }
            apply();
        }

        /// <summary>Drop what is held, and go on holding.</summary>
        public void Forget()
        {
            lock (_gate)
                _backlog?.Clear();
        }

        /// <summary>Replay the backlog and switch to direct dispatch.
        /// Events arriving mid-replay join the tail; the switch only
        /// happens once the queue is seen empty under the gate.</summary>
        public void Deliver()
        {
            while (true)
            {
                List<Action> drained;
                lock (_gate)
                {
                    if (_backlog is null || _backlog.Count == 0)
                    {
                        _backlog = null;
                        return;
                    }
                    drained = _backlog;
                    _backlog = new List<Action>();
                }
                foreach (var apply in drained)
                    apply();
            }
        }
    }

    /// <summary>Changed events, coalesced: a path noted any number of
    /// times in a window is restatted once when the window closes -
    /// a download's thousands of events become a few dozen stats. The
    /// window is a one-shot timer armed by the first note after a
    /// drain; the drain runs on a pool thread and each restat goes
    /// through the root's pen (its forest may still be landing) and
    /// then the in-flight pens, as any mutation does.</summary>
    private sealed class ChangeCoalescer : IDisposable
    {
        public const int WindowMs = 250;

        private readonly object _gate = new();
        private readonly Dictionary<string, PendingEvents> _noted =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Action<string, PendingEvents> _restat;
        private readonly Timer _timer;
        private bool _armed;

        public ChangeCoalescer(Action<string, PendingEvents> restat)
        {
            _restat = restat;
            _timer = new Timer(_ => Drain(), null, Timeout.Infinite, Timeout.Infinite);
        }

        public void Note(string path, PendingEvents pen)
        {
            lock (_gate)
            {
                _noted[path] = pen;
                if (_armed)
                    return;
                _armed = true;
                try
                {
                    _timer.Change(WindowMs, Timeout.Infinite);
                }
                catch (ObjectDisposedException)
                {
                    // A watcher event outliving disposal.
                }
            }
        }

        private void Drain()
        {
            List<KeyValuePair<string, PendingEvents>> batch;
            lock (_gate)
            {
                batch = _noted.ToList();
                _noted.Clear();
                _armed = false;
            }
            foreach (var (path, pen) in batch)
                _restat(path, pen);
        }

        public void Dispose() => _timer.Dispose();
    }

    private void Restat(string path, PendingEvents pen) =>
        pen.Dispatch(() => Dispatch(path, () => Guarded(() => RestatNow(path))));

    /// <summary>Bring one node's figures back in line with the disk:
    /// the stat outside the lock, the patch inside it, no names
    /// touched. A path the forest does not know is nothing to do - its
    /// create is still penned, and will stat for itself.</summary>
    private void RestatNow(string path)
    {
        FileSystemInfo info = new FileInfo(path);
        if (!info.Exists)
        {
            info = new DirectoryInfo(path);
            if (!info.Exists)
                return;
        }
        EnterWrite(names: false);
        try
        {
            if (FindNode(path) is { } index && !_nodes[index].Deleted)
            {
                _nodes[index].Take(info);
                // A listing sorted by size or date reads differently.
                if (_nodes[index].Parent >= 0)
                    Bump(_nodes[index].Parent);
            }
        }
        finally
        {
            ExitWrite();
        }
    }

    /// <summary>Arm a root's watcher with its events held in a
    /// <see cref="PendingEvents"/> pen - call before the walk, and
    /// <see cref="PendingEvents.Deliver"/> once the forest is spliced
    /// in. Null when watching is unavailable, with the trouble message
    /// in <paramref name="trouble"/> (logged here; the caller
    /// announces it only if the root actually lands - a refused root's
    /// refusal is the whole story).</summary>
    /// <summary>Test seam: false arms no watcher, so a test delivers
    /// the events itself (<see cref="ObserveCreate"/>,
    /// <see cref="ObserveRename"/>) in the late, reordered way a busy
    /// watcher does, without the real one racing it.</summary>
    internal bool WatchesDisk { get; init; } = true;

    private PendingEvents? Watch(string root, out string? trouble)
    {
        trouble = null;
        if (!WatchesDisk)
            return new PendingEvents();
        try
        {
            var pending = new PendingEvents();
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                // Names keep the forest true; size and last-write keep
                // the figures on its nodes true.
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
                    | NotifyFilters.Size | NotifyFilters.LastWrite,
                // Non-paged memory, so not free, but an overflow costs
                // a rewalk of the whole root. Roots are local (a remote
                // is never one), where the 64 KB ceiling of a network
                // path does not apply.
                InternalBufferSize = 256 * 1024,
            };
            watcher.Created += (_, e) => pending.Dispatch(() => Guarded(() =>
                ObserveCreate(e.FullPath)));
            // A write is a stream of events; the coalescer turns them
            // into one restat per path per quarter second.
            watcher.Changed += (_, e) => _changes.Note(e.FullPath, pending);
            watcher.Deleted += (_, e) => pending.Dispatch(() => Guarded(() =>
                ObserveRemove(e.FullPath)));
            watcher.Renamed += (_, e) => pending.Dispatch(() => Guarded(() =>
                ObserveRename(e.OldFullPath, e.FullPath, e.OldName, e.Name)));
            watcher.Error += (_, _) => BeginRecovery(root);
            watcher.EnableRaisingEvents = true;
            lock (_watchers)
            {
                if (_disposed)
                {
                    watcher.Dispose();
                    return null;
                }
                _watchers.Add(watcher);
            }
            return pending;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            trouble = e.Message;
            _log?.Invoke($"watching unavailable for {DisplayRoot(root)}: {e.Message}");
            return null;
        }
    }

    private void AnnounceWatchTrouble(string root, string? trouble)
    {
        if (trouble is not null)
            _announcements.Enqueue($"File watching unavailable for {root}: {trouble}");
    }

    /// <summary>Watcher events run on pool threads, where any escaped
    /// exception kills the process; the index must degrade (drift until
    /// recovery), never crash the host. The drift is logged, so an
    /// index bug reads as one and not as a mystery.</summary>
    private void Guarded(Action apply)
    {
        if (_disposed)
            return;
        try
        {
            apply();
        }
        catch (IndexCorruptException e)
        {
            // Nowhere to say which root; rewalk them all. Rare by
            // construction, and a rewalk is the one cure.
            _log?.Invoke($"index inconsistency: {e.Message}; rewalking");
            List<string> roots;
            _lock.EnterReadLock();
            try
            {
                roots = _fullRoots.ToList();
            }
            finally
            {
                _lock.ExitReadLock();
            }
            foreach (var root in roots)
                BeginRecovery(root);
        }
        catch (Exception e)
        {
            _log?.Invoke($"a watcher event was not applied: {e}");
        }
    }

    // -- Internals (call under the appropriate lock) --

    private static string NormalizeDir(string path) =>
        Path.TrimEndingDirectorySeparator(path);

    /// <summary>Whether the path is strictly inside the root
    /// (path-prefix, separator-safe) - a folder does not cover
    /// itself.</summary>
    internal static bool IsInside(string path, string root)
    {
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static (string? Parent, string Name) SplitPath(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var parent = Path.GetDirectoryName(trimmed);
        return (parent, Path.GetFileName(trimmed));
    }

    private IReadOnlyList<IndexHit> ChildrenOf(int index, string directory)
    {
        var children = _nodes[index].Children;
        if (children is null)
            return Array.Empty<IndexHit>();
        return children
            .Select(child => _nodes[child])
            .Where(child => !child.Deleted)
            .Select(child => child.Hit(Path.Combine(directory, child.Name)))
            .ToList();
    }

    /// <summary>Deeper than any path Windows can name: a long path is
    /// 32,767 characters, so at least one per segment and a separator
    /// between. A parent chain longer than this is a loop, which the
    /// tree must never hold - before the move guard in
    /// <see cref="RenameNow"/>, one did, and walking it filled memory
    /// until the runtime refused an array that large.</summary>
    private const int MaxDepth = 16_384;

    /// <summary>A node's path, or null when it or an ancestor is
    /// deleted. Throws <see cref="IndexCorruptException"/> on a loop,
    /// rather than walking it.</summary>
    private string? PathOf(int index)
    {
        var segments = new Stack<string>();
        var current = index;
        while (current >= 0)
        {
            var node = _nodes[current];
            if (node.Deleted)
                return null;
            if (segments.Count >= MaxDepth)
                throw new IndexCorruptException($"the parents of {node.Name} loop");
            segments.Push(node.Name);
            current = node.Parent;
        }
        return Path.Combine(segments.ToArray());
    }

    /// <summary>The tree is not what the disk says, in a way a patch
    /// cannot fix. Thrown under the write lock; caught by
    /// <see cref="Guarded"/>, which rewalks every root.</summary>
    private sealed class IndexCorruptException(string message) : Exception(message);

    /// <summary>The directory a key names, checked: the node is alive
    /// and its path is the key. The map is only ever written from
    /// paths the tree agrees with, so a key that fails this is
    /// corruption - an entry that outlived its node's move or
    /// removal - and acting on it is how a node once moved under its
    /// own descendant. The stale entry is dropped and the root it was
    /// under is rewalked. Under the write lock.</summary>
    private int? DirectoryAt(string key)
    {
        if (!_directories.TryGetValue(key, out var index))
            return null;
        var node = _nodes[index];
        if (!node.Deleted && node.IsDirectory
            && string.Equals(PathOf(index) is { } path ? NormalizeDir(path) : null, key,
                StringComparison.OrdinalIgnoreCase))
            return index;
        _directories.Remove(key);
        _log?.Invoke($"index inconsistency: {key} named a node that is not there; rewalking");
        RecoverRootOf(key);
        return null;
    }

    private void RecoverRootOf(string key)
    {
        foreach (var root in _fullRoots)
            if (string.Equals(key, root, StringComparison.OrdinalIgnoreCase) || IsInside(key, root))
            {
                BeginRecovery(root);
                return;
            }
    }

    private int? FindNode(string path)
    {
        if (DirectoryAt(NormalizeDir(path)) is { } directory)
            return directory;
        var (parent, name) = SplitPath(path);
        if (parent is null || DirectoryAt(NormalizeDir(parent)) is not { } parentIndex)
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

    /// <summary>Land one node under its parent, from what the caller
    /// knows and nothing more. A directory arrives unenumerated - its
    /// contents are a walk's to bring, and the answer says whether one
    /// is owed: true when the parent sits under a full root. A path
    /// whose parent is unknown is outside the forest and is ignored.
    /// One already present takes the figures, unless what is known now
    /// is of the other kind: then it is a different thing.</summary>
    private bool AddPath(string path, bool isDirectory, FileSystemInfo? info)
    {
        var (parent, name) = SplitPath(path);
        if (parent is null || name.Length == 0)
            return false;
        var parentKey = NormalizeDir(parent);
        if (DirectoryAt(parentKey) is not { } parentIndex)
            return false;
        if (FindChild(parentIndex, name) is { } present)
        {
            if (info is null)
                return false;
            if (_nodes[present].IsDirectory == isDirectory)
            {
                _nodes[present].Take(info);
                Bump(parentIndex);
                return false;
            }
            RemoveSubtree(present, PathOf(present)!);
        }
        var key = NormalizeDir(path);
        // A free-standing fragment browsed at this path before it was
        // reused describes a directory that no longer exists there.
        if (isDirectory && _directories.TryGetValue(key, out var fragment)
            && !_nodes[fragment].Deleted && _nodes[fragment].Parent < 0)
            RemoveSubtree(fragment, key);
        var index = _nodes.Count;
        var node = new Node
        {
            Id = NewId(),
            Name = name,
            Parent = parentIndex,
            IsDirectory = isDirectory,
            Children = isDirectory ? new List<int>() : null,
            IsReparse = isDirectory && info is not null
                && (info.Attributes & FileAttributes.ReparsePoint) != 0,
        };
        if (info is not null)
            node.Take(info);
        _nodes.Add(node);
        (_nodes[parentIndex].Children ??= new List<int>()).Add(index);
        Bump(parentIndex);
        if (!isDirectory)
            return false;
        _directories[key] = index;
        return Owe(index);
    }

    private void RemoveSubtree(int index, string path)
    {
        var node = _nodes[index];
        node.Deleted = true;
        _dead++;
        if (node.Parent >= 0)
        {
            _nodes[node.Parent].Children?.Remove(index);
            Bump(node.Parent);
        }
        if (node.IsDirectory)
            ForgetKey(path, index);
        if (node.Children is null)
            return;
        foreach (var child in node.Children)
            RemoveDescendants(child, Path.Combine(path, _nodes[child].Name));
        node.Children = null;
    }

    /// <summary>Remove a full root's forest. The folder itself is
    /// usually still on the disk - its coverage is what went, or a
    /// rewalk is about to splice it back as a free-standing forest -
    /// so the crumb above it, when browsing had linked the root under
    /// one, can no longer vouch for its own listing: it is marked
    /// unlisted, and the next listing reads the disk and links whatever
    /// is at the root's path back in. Without this the root dropped out
    /// of its parent's listing until a refresh. Under the write lock,
    /// before any compaction (which keeps the node, so the mark
    /// holds).</summary>
    private void RemoveRootNode(int index, string key)
    {
        var parent = _nodes[index].Parent;
        RemoveSubtree(index, key);
        if (parent >= 0)
            _nodes[parent].Enumerated = false;
    }

    private void RemoveDescendants(int index, string path)
    {
        var node = _nodes[index];
        // Already gone: nothing below it to visit, and on a corrupt
        // tree this is what stops the recursion going round.
        if (node.Deleted)
            return;
        node.Deleted = true;
        _dead++;
        if (node.IsDirectory)
            ForgetKey(path, index);
        if (node.Children is null)
            return;
        foreach (var child in node.Children)
            RemoveDescendants(child, Path.Combine(path, _nodes[child].Name));
        node.Children = null;
    }

    /// <summary>Drop a removed directory's key - only if it is that
    /// directory's. Another node may hold the path by now (a folder
    /// made again under the same name), and taking its key would lose
    /// it from the map.</summary>
    private void ForgetKey(string path, int index)
    {
        var key = NormalizeDir(path);
        if (_directories.TryGetValue(key, out var holder) && holder == index)
            _directories.Remove(key);
    }

    /// <summary>Whether <paramref name="index"/> is
    /// <paramref name="ancestor"/> or below it. Bounded like
    /// <see cref="PathOf"/>.</summary>
    private bool IsWithin(int index, int ancestor)
    {
        var depth = 0;
        for (var current = index; current >= 0; current = _nodes[current].Parent)
        {
            if (current == ancestor || ++depth > MaxDepth)
                return true;
        }
        return false;
    }

    /// <summary>Tombstones counted since the last compaction. A
    /// removal leaves its nodes in place, so a folder a build fills
    /// and empties all day would otherwise grow the list without
    /// limit; once the dead outnumber the living, one O(n) pass is
    /// paid for by the removals that made them.</summary>
    private int _dead;

    /// <summary>Compact when the dead outnumber the living. Under the
    /// write lock, from a mutation that already invalidated the name
    /// cache, whose entries are node indices.</summary>
    private void CompactIfMostlyDead()
    {
        if (_dead > 4096 && _dead * 2 > _nodes.Count)
            Compact();
    }

    /// <summary>Rebuild the node list without tombstones, remapping
    /// every index. Worth its O(n) only when a whole root was removed
    /// - a drive's worth of dead weight, not a session's trickle.
    /// Survivor invariants: a survivor's parent survives (subtrees die
    /// whole), and survivors' child lists only reference survivors
    /// (removal unlinks from the parent).</summary>
    private void Compact()
    {
        var map = new int[_nodes.Count];
        var survivors = new List<Node>();
        for (var i = 0; i < _nodes.Count; i++)
        {
            map[i] = _nodes[i].Deleted ? -1 : survivors.Count;
            if (!_nodes[i].Deleted)
                survivors.Add(_nodes[i]);
        }
        foreach (var node in survivors)
        {
            if (node.Parent >= 0)
                node.Parent = map[node.Parent];
            if (node.Children is { } children)
                for (var i = 0; i < children.Count; i++)
                    children[i] = map[children[i]];
        }
        var rekeyed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, index) in _directories)
            if (map[index] >= 0)
                rekeyed[path] = map[index];
        _nodes = survivors;
        _directories = rekeyed;
        _dead = 0;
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
