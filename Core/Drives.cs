using Srui;

namespace Lightspeed.Core;

/// <summary>One entry of a drive listing, or the answer to a stat.
/// Size is null for a directory; Modified and Created are UTC and
/// null when the backend does not report them - a listing never
/// carries Created, and a remote's stat rarely does.</summary>
public sealed record DriveEntry(string Name, bool IsDirectory, long? Size, DateTime? Modified,
    DateTime? Created = null);

/// <summary>The one exception the drive layer throws. The message is
/// fit to be spoken as it stands.</summary>
public sealed class DriveException : Exception
{
    public DriveException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>How a transfer ended: completed with its value, or
/// aborted - cancelled by the user, or failed with a message the
/// gate has already shown.</summary>
public sealed class Outcome<T>
{
    private Outcome(bool completed, bool cancelled, string message, T? value)
    {
        Completed = completed;
        Cancelled = cancelled;
        Message = message;
        _value = value;
    }

    private readonly T? _value;

    public bool Completed { get; }
    public bool Cancelled { get; }
    public string Message { get; }

    /// <summary>Whether the transfer ran on a worker and landed on a
    /// later tick than the call - as opposed to the inline path, which
    /// lands at the calling tick's drain. A consumer that already
    /// announced itself before the result arrived re-announces only
    /// in the deferred case.</summary>
    public bool Deferred { get; internal set; }

    /// <summary>The result; throws when the transfer did not
    /// complete.</summary>
    public T Value => Completed
        ? _value!
        : throw new InvalidOperationException("the transfer did not complete");

    public static Outcome<T> Complete(T value) => new(true, false, "", value);
    public static Outcome<T> Cancel() => new(false, true, "Cancelled", default);
    public static Outcome<T> Fail(string message) => new(false, false, message, default);
}

/// <summary>
/// One storage backend: a local drive letter, or a remote such as an
/// rclone remote. Paths arrive in full (<c>C:\music\a.mp3</c>,
/// <c>nas:/music/a.mp3</c>); a remote strips its own prefix. Every
/// method may block and may throw <see cref="DriveException"/> or the
/// System.IO exceptions, which the gate folds; the token is honoured
/// where the backend can. Nothing here is called on the app thread
/// for a remote drive - the gate runs it on a worker.
/// </summary>
public interface IDrive
{
    /// <summary>The name before the colon: "C", or "nas".</summary>
    string Name { get; }

    /// <summary>The spoken line in the drive picker: "C:, Windows",
    /// "nas, FTP".</summary>
    string Label { get; }

    /// <summary>"C:\" or "nas:/".</summary>
    string Root { get; }

    bool IsLocal { get; }

    /// <summary>How long a transfer runs before its progress dialog
    /// appears.</summary>
    int DialogAfterMs { get; }

    /// <summary>How long a blocking metadata call may take before it
    /// is cancelled and fails.</summary>
    int TimeoutMs { get; }

    IReadOnlyList<DriveEntry> List(string directory, CancellationToken cancellation);

    /// <summary>Null when nothing is at the path.</summary>
    DriveEntry? Stat(string path, CancellationToken cancellation);

    void CreateDirectory(string path, CancellationToken cancellation);
    void Delete(string path, CancellationToken cancellation);

    /// <summary>Rename or move within this drive.</summary>
    void Rename(string from, string to, CancellationToken cancellation);

    /// <summary>Copy one file within this drive.</summary>
    void CopyFile(string from, string to, CancellationToken cancellation);

    byte[] Read(string path, IProgress<long>? progress, CancellationToken cancellation);
    void Write(string path, byte[] bytes, CancellationToken cancellation);

    /// <summary>Fetch one file to a local path (the cache, or a
    /// cross-drive copy's staging file).</summary>
    void Download(string path, string localPath, IProgress<long>? progress,
        CancellationToken cancellation);

    void Upload(string localPath, string path, IProgress<long>? progress,
        CancellationToken cancellation);
}

/// <summary>
/// The drive registry and the gate every user path goes through
/// (docs/architecture.md, section 5). Local drive letters are
/// listed from the machine; remotes are added from drive settings.
/// The metadata calls here block - on the local drive directly, on a
/// remote through a worker under the drive's timeout - and throw
/// <see cref="DriveException"/>. Transfers are app-bound: see
/// <see cref="For"/>.
/// </summary>
public sealed class Drives
{
    private readonly Dictionary<string, IDrive> _remotes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LocalDrive> _locals = new(StringComparer.OrdinalIgnoreCase);
    private readonly DriveSettings _settings;

    /// <summary>The cache directory <see cref="DriveTransfers.Materialize"/>
    /// fills. Under the settings store in production; a temp
    /// directory by default.</summary>
    public string CacheDirectory { get; }

    /// <summary>Test seam: substitute the machine's local drive
    /// listing. Null in production.</summary>
    public Func<IReadOnlyList<LocalDrive>>? LocalDrivesForTest { get; set; }

    public Drives(DriveSettings? settings = null, string? cacheDirectory = null,
        RcloneHost? rclone = null)
    {
        _settings = settings ?? new DriveSettings();
        CacheDirectory = cacheDirectory
            ?? Path.Combine(Path.GetTempPath(), "lightspeed-drive-cache");
        Rclone = rclone;
        // A folder inside the cache's: eviction looks at the cache's
        // own files and never below them.
        Tickets = new DriveTickets(this, Path.Combine(CacheDirectory, "open"));
        Exports = new DriveExports(this, Path.Combine(CacheDirectory, "clipboard"));
        Connections = new DriveConnections(this, () => rclone?.ForgetConnections());
        foreach (var remote in _settings.Remotes)
            if (remote.Type == RcloneType && rclone is not null && remote.Name.Length >= 2)
                _remotes[remote.Name] = new RcloneDrive(rclone, remote);
    }

    public const string RcloneType = "rclone";

    /// <summary>The rclone child process behind rclone remotes; null
    /// where none is configured (tests).</summary>
    public RcloneHost? Rclone { get; }

    /// <summary>Remote files out with external programs, and the way
    /// their saves get back.</summary>
    public DriveTickets Tickets { get; }

    /// <summary>Remote files fetched for a paste in another
    /// program.</summary>
    public DriveExports Exports { get; }

    /// <summary>What keeps the drives marked to stay connected
    /// connected.</summary>
    public DriveConnections Connections { get; }

    internal IEnumerable<IDrive> StayingConnected()
    {
        foreach (var row in _settings.Remotes)
            if (row.StayConnected && _remotes.TryGetValue(row.Name, out var drive))
                yield return drive;
    }

    /// <summary>Largest the cache may grow, from settings.</summary>
    public long CacheBytes => _settings.CacheMb * 1024L * 1024L;

    private readonly Dictionary<string, byte[]> _handOffs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Hand just-read bytes to the next read of the same
    /// path: the shell reads a remote file before spawning the program
    /// that opens it, and the program's own read then completes
    /// inline, so the spawn's focus read sees the document and nothing
    /// speaks in between. In memory, never on disk. One shot: the read
    /// takes it, and a write to the path or a second hand-off replaces
    /// it.</summary>
    internal void HandOff(string path, byte[] bytes)
    {
        lock (_handOffs)
            _handOffs[path] = bytes;
    }

    /// <summary>The handed-off bytes of a path, if any are waiting;
    /// taking them clears them.</summary>
    internal byte[]? TakeHandOff(string path)
    {
        lock (_handOffs)
            return _handOffs.Remove(path, out var bytes) ? bytes : null;
    }

    /// <summary>The settings row of a remote, for the edit dialog.</summary>
    public RemoteDriveSettings? SettingsOf(string name) =>
        _settings.Remotes.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Create an rclone remote: in rclone's config, in the
    /// settings document, and in the registry. Throws with the reason
    /// when rclone refuses, and nothing is kept. A backend that has
    /// questions to ask (an OAuth login) is refused here too; the add
    /// dialog takes those through <see cref="BeginRclone"/>.</summary>
    public IDrive AddRclone(RemoteDriveSettings row, IReadOnlyDictionary<string, string> parameters)
    {
        if (BeginRclone(row, parameters) is not null)
        {
            AbandonRclone(row.Name);
            throw new DriveException($"A {row.Provider} drive needs a login that was not given");
        }
        return CompleteRclone(row);
    }

    /// <summary>The first half of adding a remote: the name checked and
    /// the remote written to rclone's config. Null means rclone is
    /// satisfied and <see cref="CompleteRclone"/> is next; a question
    /// means the caller answers it (<see cref="RcloneHost.AnswerRemote"/>)
    /// until none is left, or gives up with <see cref="AbandonRclone"/>.
    /// Nothing is in settings or the registry yet.</summary>
    public RcloneQuestion? BeginRclone(RemoteDriveSettings row, IReadOnlyDictionary<string, string> parameters)
    {
        var rclone = Rclone ?? throw new DriveException("rclone is not configured");
        var name = row.Name;
        if (name.Length < 2 || name.IndexOfAny(new[] { ':', '/', '\\', ' ' }) >= 0)
            throw new DriveException("A drive name is two or more characters with no spaces");
        if (_remotes.ContainsKey(name))
            throw new DriveException($"A drive named {name} already exists");
        row.Type = RcloneType;
        return rclone.CreateRemote(name, row.Provider, parameters);
    }

    /// <summary>The second half: the settings row and the registry.</summary>
    public IDrive CompleteRclone(RemoteDriveSettings row)
    {
        var rclone = Rclone ?? throw new DriveException("rclone is not configured");
        var drive = new RcloneDrive(rclone, row);
        _settings.Remotes.Add(row);
        _remotes[row.Name] = drive;
        return drive;
    }

    /// <summary>Drop a remote that <see cref="BeginRclone"/> wrote and
    /// the user did not finish.</summary>
    public void AbandonRclone(string name)
    {
        try
        {
            Rclone?.DeleteRemote(name);
        }
        catch (DriveException)
        {
            // As in RemoveRemote: a stale entry is overwritten by the
            // next add of the same name.
        }
    }

    /// <summary>Remove a remote everywhere, and its cache entries'
    /// worth of files stays until eviction.</summary>
    public bool RemoveRemote(string name)
    {
        if (!_remotes.Remove(name))
            return false;
        _settings.Remotes.RemoveAll(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        try
        {
            Rclone?.DeleteRemote(name);
        }
        catch (DriveException)
        {
            // The registry and settings are the record; a config that
            // could not be reached keeps a stale entry, which the next
            // add with the same name overwrites.
        }
        return true;
    }

    /// <summary>Every drive the picker lists: ready local drives in
    /// letter order, then remotes in the order they were added.</summary>
    public IReadOnlyList<IDrive> All
    {
        get
        {
            var result = new List<IDrive>(LocalDrives());
            result.AddRange(_remotes.Values);
            return result;
        }
    }

    public IReadOnlyList<IDrive> Remotes => _remotes.Values.ToList();

    /// <summary>Register a remote. Its name must be two or more
    /// characters (one letter is a local drive) with no separator or
    /// colon, and unused.</summary>
    public void Add(IDrive drive)
    {
        var name = drive.Name;
        if (name.Length < 2 || name.IndexOfAny(new[] { ':', '/', '\\' }) >= 0)
            throw new ArgumentException($"'{name}' is not a valid remote drive name");
        if (_remotes.ContainsKey(name))
            throw new ArgumentException($"a drive named {name} is already registered");
        _remotes[name] = drive;
    }

    public bool Remove(string name) => _remotes.Remove(name);

    private IReadOnlyList<LocalDrive> LocalDrives()
    {
        if (LocalDrivesForTest is { } drives)
            return drives();
        var result = new List<LocalDrive>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (!drive.IsReady)
                continue;
            string label;
            try
            {
                label = drive.VolumeLabel;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                label = "";
            }
            var letter = drive.Name.TrimEnd('\\', ':');
            result.Add(Local(letter, label));
        }
        return result;
    }

    private LocalDrive Local(string letter, string label = "")
    {
        if (!_locals.TryGetValue(letter, out var drive) || drive.Label != LocalDrive.LabelFor(letter, label))
            _locals[letter] = drive = new LocalDrive(letter, label);
        return drive;
    }

    // -- Paths --

    /// <summary>The name before the first colon, or null for a path
    /// with none (a relative path, which is local).</summary>
    public static string? DriveName(string path)
    {
        var colon = path.IndexOf(':');
        if (colon < 1)
            return null;
        var name = path[..colon];
        return name.IndexOfAny(new[] { '/', '\\' }) >= 0 ? null : name;
    }

    /// <summary>Whether the path is on a local drive: a one-letter
    /// name, or no name at all.</summary>
    public static bool IsLocal(string path) =>
        DriveName(path) is not { } name || IsLocalName(name);

    private static bool IsLocalName(string name) => name.Length == 1 && char.IsLetter(name[0]);

    /// <summary>The drive's root: "C:\" or "nas:/".</summary>
    public static string Root(string path)
    {
        var name = DriveName(path);
        if (name is null)
            return Path.GetPathRoot(Path.GetFullPath(path)) ?? @"C:\";
        return IsLocalName(name) ? name + @":\" : name + ":/";
    }

    /// <summary>The containing directory, or null at a drive root -
    /// the one question <c>Path.GetDirectoryName</c> answers wrongly
    /// for a remote ("nas:" for "nas:/").</summary>
    public static string? Parent(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var name = DriveName(trimmed);
        if (name is not null && !IsLocalName(name))
        {
            var rest = trimmed[(name.Length + 1)..].TrimStart('/', '\\');
            if (rest.Length == 0)
                return null;
            var cut = rest.LastIndexOfAny(new[] { '/', '\\' });
            return cut < 0 ? name + ":/" : name + ":/" + rest[..cut];
        }
        var parent = Path.GetDirectoryName(trimmed);
        return string.IsNullOrEmpty(parent) ? null : parent;
    }

    /// <summary>Whether the path is a drive root.</summary>
    public static bool IsRoot(string path) => Parent(path) is null;

    /// <summary>A directory path without its trailing separator,
    /// except at a drive root, which keeps it: "C:\" and "nas:/" stay
    /// as they are, because "C:" is a drive-relative path and "nas:"
    /// is not a path at all.</summary>
    public static string Normalize(string directory)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(directory);
        return IsRoot(trimmed) ? Root(trimmed) : trimmed;
    }

    /// <summary>Join a directory and a name in the drive's own
    /// separator: a backslash locally, a slash on a remote.</summary>
    public static string Combine(string directory, string name) =>
        IsLocal(directory)
            ? Path.Combine(directory, name)
            : directory.TrimEnd('/', '\\') + "/" + name;

    /// <summary>The spoken name of a directory: its last segment, or
    /// the drive's name at a root ("C:", "nas").</summary>
    public static string DisplayName(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var name = DriveName(trimmed);
        if (name is not null && !IsLocalName(name) && IsRoot(trimmed))
            return name;
        var last = Path.GetFileName(trimmed);
        return last.Length == 0 ? trimmed : last;
    }

    /// <summary>The drive a path is on. Throws when the name is not
    /// registered.</summary>
    public IDrive Of(string path)
    {
        var name = DriveName(path);
        if (name is null)
            return Local(Root(path)[..1]);
        if (IsLocalName(name))
            return Local(name.ToUpperInvariant());
        if (_remotes.TryGetValue(name, out var drive))
            return drive;
        throw new DriveException($"No drive named {name}");
    }

    /// <summary>Whether two paths are on the same drive, so a rename
    /// or a copy can happen there. Local drives count as one.</summary>
    public static bool SameDrive(string a, string b)
    {
        if (IsLocal(a) || IsLocal(b))
            return IsLocal(a) && IsLocal(b);
        return string.Equals(DriveName(a), DriveName(b), StringComparison.OrdinalIgnoreCase);
    }

    // -- The blocking gate --

    public IReadOnlyList<DriveEntry> List(string directory) =>
        Run(Of(directory), token => Of(directory).List(directory, token));

    public DriveEntry? Stat(string path) =>
        Run(Of(path), token => Of(path).Stat(path, token));

    public bool Exists(string path) => Stat(path) is not null;

    public bool IsDirectory(string path) => Stat(path) is { IsDirectory: true };

    public void CreateDirectory(string path) =>
        Run(Of(path), token =>
        {
            Of(path).CreateDirectory(path, token);
            return true;
        });

    public void Delete(string path) =>
        Run(Of(path), token =>
        {
            Of(path).Delete(path, token);
            return true;
        });

    /// <summary>A small file's bytes through the blocking gate - a
    /// playlist, a manifest - under the drive's timeout and with no
    /// dialog. Anything that might be large goes through
    /// <see cref="DriveTransfers.Read"/>.</summary>
    public byte[] ReadSmall(string path) =>
        Run(Of(path), token => Of(path).Read(path, null, token));

    /// <summary>Rename within one drive. Across drives is a move
    /// (<see cref="DriveTransfers.Move"/>).</summary>
    public void Rename(string from, string to)
    {
        if (!SameDrive(from, to))
            throw new DriveException("Cannot rename across drives");
        Run(Of(from), token =>
        {
            Of(from).Rename(from, to, token);
            return true;
        });
    }

    /// <summary>Run a metadata call: directly on the local drive, on a
    /// worker under the timeout for a remote. Folds every failure into
    /// <see cref="DriveException"/>.</summary>
    internal T Run<T>(IDrive drive, Func<CancellationToken, T> op)
    {
        if (drive.IsLocal)
            return Fold(() => op(CancellationToken.None));
        using var cancel = new CancellationTokenSource();
        // A dedicated thread, not the pool: the caller blocks on the
        // result, and a pool thread blocked on pool work starves the
        // pool - everything else in the process, timers included,
        // then waits on the pool's slow thread injection.
        var task = Task.Factory.StartNew(() => op(cancel.Token), cancel.Token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        bool finished;
        try
        {
            finished = task.Wait(drive.TimeoutMs);
        }
        catch (AggregateException e)
        {
            throw Folded(e.InnerException ?? e);
        }
        if (!finished)
        {
            cancel.Cancel();
            throw new DriveException($"{drive.Name} did not answer in time");
        }
        return task.Result;
    }

    internal static T Fold<T>(Func<T> op)
    {
        try
        {
            return op();
        }
        catch (Exception e) when (e is not DriveException && e is not OperationCanceledException)
        {
            throw Folded(e);
        }
    }

    internal static Exception Folded(Exception e) => e switch
    {
        DriveException or OperationCanceledException => e,
        AggregateException { InnerException: { } inner } => Folded(inner),
        FileNotFoundException or DirectoryNotFoundException => new DriveException("Not found", e),
        UnauthorizedAccessException => new DriveException("Access denied", e),
        PathTooLongException => new DriveException("The path is too long", e),
        IOException or ArgumentException or NotSupportedException => new DriveException(
            e.Message.TrimEnd('.'), e),
        _ => new DriveException(e.Message.TrimEnd('.'), e),
    };

    /// <summary>The transfers for one app: the progress dialog and the
    /// error dialog open on it.</summary>
    public DriveTransfers For(SruiApp app) => new(this, app);
}

/// <summary>One local drive letter over System.IO.</summary>
public sealed class LocalDrive : IDrive
{
    public LocalDrive(string letter, string label = "")
    {
        Name = letter.ToUpperInvariant();
        Label = LabelFor(Name, label);
    }

    internal static string LabelFor(string letter, string label) =>
        label.Length > 0 ? $"{letter}:, {label}" : letter + ":";

    public string Name { get; }
    public string Label { get; }
    public string Root => Name + @":\";
    public bool IsLocal => true;
    public int DialogAfterMs => int.MaxValue;
    public int TimeoutMs => int.MaxValue;

    public IReadOnlyList<DriveEntry> List(string directory, CancellationToken cancellation)
    {
        var result = new List<DriveEntry>();
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            var isDirectory = (entry.Attributes & FileAttributes.Directory) != 0;
            result.Add(new DriveEntry(entry.Name, isDirectory,
                isDirectory ? null : (entry as FileInfo)?.Length, entry.LastWriteTimeUtc));
        }
        return result;
    }

    public DriveEntry? Stat(string path, CancellationToken cancellation)
    {
        if (Directory.Exists(path))
        {
            var dir = new DirectoryInfo(path);
            return new DriveEntry(dir.Name, true, null, dir.LastWriteTimeUtc, dir.CreationTimeUtc);
        }
        if (File.Exists(path))
        {
            var file = new FileInfo(path);
            return new DriveEntry(file.Name, false, file.Length, file.LastWriteTimeUtc,
                file.CreationTimeUtc);
        }
        return null;
    }

    public void CreateDirectory(string path, CancellationToken cancellation) =>
        Directory.CreateDirectory(path);

    public void Delete(string path, CancellationToken cancellation)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
        else
            File.Delete(path);
    }

    public void Rename(string from, string to, CancellationToken cancellation)
    {
        if (Directory.Exists(from))
        {
            try
            {
                Directory.Move(from, to);
            }
            catch (IOException)
            {
                // Across volumes: copy, then remove the original.
                CopyDirectory(from, to);
                Directory.Delete(from, recursive: true);
            }
        }
        else
        {
            File.Move(from, to);
        }
    }

    public void CopyFile(string from, string to, CancellationToken cancellation) =>
        File.Copy(from, to);

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            var target = Path.Combine(destination, entry.Name);
            if ((entry.Attributes & FileAttributes.Directory) != 0)
                CopyDirectory(entry.FullName, target);
            else
                File.Copy(entry.FullName, target);
        }
    }

    public byte[] Read(string path, IProgress<long>? progress, CancellationToken cancellation) =>
        File.ReadAllBytes(path);

    public void Write(string path, byte[] bytes, CancellationToken cancellation) =>
        File.WriteAllBytes(path, bytes);

    public void Download(string path, string localPath, IProgress<long>? progress,
        CancellationToken cancellation) => File.Copy(path, localPath, overwrite: true);

    public void Upload(string localPath, string path, IProgress<long>? progress,
        CancellationToken cancellation) => File.Copy(localPath, path, overwrite: true);
}
