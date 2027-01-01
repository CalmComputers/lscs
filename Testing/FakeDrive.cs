using Lightspeed.Core;

namespace Lightspeed.Testing;

/// <summary>An in-memory remote drive: a folder tree of byte arrays
/// under <c>name:/</c>, every call recorded. <see cref="Hold"/> makes
/// listings and transfers wait until the test releases them, which is
/// how a test reaches the gate's timeout, the progress dialog, and
/// the cancel path; the wait honours the token, so a cancel from the
/// dialog lands as a cancel.</summary>
public sealed class FakeDrive : IDrive
{
    private readonly object _lock = new();
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _directories = new(StringComparer.Ordinal);
    private readonly ManualResetEventSlim _gate = new(initialState: true);

    public FakeDrive(string name = "fake", string label = "")
    {
        Name = name;
        Label = label.Length > 0 ? label : name;
        _directories.Add("");
    }

    public string Name { get; }
    public string Label { get; }
    public string Root => Name + ":/";
    public bool IsLocal => false;
    public int DialogAfterMs { get; set; } = 300;
    public int TimeoutMs { get; set; } = 5000;

    /// <summary>Every call, as "verb:relative-path".</summary>
    public List<string> Calls { get; } = new();

    /// <summary>Make every transfer wait at its start until
    /// <see cref="Release"/>.</summary>
    public void Hold() => _gate.Reset();

    public void Release() => _gate.Set();

    /// <summary>Whether <see cref="Hold"/> holds stats too, as a
    /// connection that died without a word would.</summary>
    public bool HoldsStats { get; set; }

    /// <summary>Lay out a file. Folders on the way are created.</summary>
    public string File(string relative, string content = "") =>
        Bytes(relative, System.Text.Encoding.UTF8.GetBytes(content));

    public string Bytes(string relative, byte[] content)
    {
        var key = Key(relative);
        lock (_lock)
        {
            EnsureParents(key);
            _files[key] = content;
        }
        return Root + key;
    }

    public string Folder(string relative)
    {
        var key = Key(relative);
        lock (_lock)
        {
            EnsureParents(key);
            _directories.Add(key);
        }
        return Root + key;
    }

    /// <summary>The bytes at a path, or null.</summary>
    public byte[]? Contents(string relative)
    {
        lock (_lock)
            return _files.GetValueOrDefault(Key(relative));
    }

    public bool Has(string relative)
    {
        var key = Key(relative);
        lock (_lock)
            return _files.ContainsKey(key) || _directories.Contains(key);
    }

    private void EnsureParents(string key)
    {
        var cut = key.LastIndexOf('/');
        while (cut > 0)
        {
            key = key[..cut];
            _directories.Add(key);
            cut = key.LastIndexOf('/');
        }
    }

    /// <summary>The relative key of a full or relative path: no
    /// drive prefix, forward slashes, no leading or trailing
    /// slash.</summary>
    private string Key(string path)
    {
        var name = Drives.DriveName(path);
        if (name is not null && string.Equals(name, Name, StringComparison.OrdinalIgnoreCase))
            path = path[(name.Length + 1)..];
        return path.Replace('\\', '/').Trim('/');
    }

    private void Wait(CancellationToken cancellation) => _gate.Wait(cancellation);

    public IReadOnlyList<DriveEntry> List(string directory, CancellationToken cancellation)
    {
        var key = Key(directory);
        Calls.Add("list:" + key);
        Wait(cancellation);
        lock (_lock)
        {
            if (!_directories.Contains(key))
                throw new DriveException("Not found");
            var prefix = key.Length == 0 ? "" : key + "/";
            var result = new List<DriveEntry>();
            foreach (var dir in _directories)
                if (IsChild(dir, prefix))
                    result.Add(new DriveEntry(dir[prefix.Length..], true, null, null));
            foreach (var (file, bytes) in _files)
                if (IsChild(file, prefix))
                    result.Add(new DriveEntry(file[prefix.Length..], false, bytes.Length,
                        new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
            return result;
        }
    }

    private static bool IsChild(string key, string prefix) =>
        key.Length > prefix.Length && key.StartsWith(prefix, StringComparison.Ordinal)
        && key.IndexOf('/', prefix.Length) < 0;

    public DriveEntry? Stat(string path, CancellationToken cancellation)
    {
        var key = Key(path);
        Calls.Add("stat:" + key);
        if (HoldsStats)
            Wait(cancellation);
        lock (_lock)
        {
            if (_directories.Contains(key))
                return new DriveEntry(NameOf(key), true, null, null);
            if (_files.TryGetValue(key, out var bytes))
                return new DriveEntry(NameOf(key), false, bytes.Length,
                    new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            return null;
        }
    }

    private string NameOf(string key) =>
        key.Length == 0 ? Name : key[(key.LastIndexOf('/') + 1)..];

    public void CreateDirectory(string path, CancellationToken cancellation)
    {
        var key = Key(path);
        Calls.Add("mkdir:" + key);
        lock (_lock)
        {
            EnsureParents(key);
            _directories.Add(key);
        }
    }

    public void Delete(string path, CancellationToken cancellation)
    {
        var key = Key(path);
        Calls.Add("delete:" + key);
        lock (_lock)
        {
            if (!_files.Remove(key) && !_directories.Remove(key))
                throw new DriveException("Not found");
            var prefix = key + "/";
            foreach (var file in _files.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
                _files.Remove(file);
            _directories.RemoveWhere(d => d.StartsWith(prefix, StringComparison.Ordinal));
        }
    }

    public void Rename(string from, string to, CancellationToken cancellation)
    {
        var source = Key(from);
        var destination = Key(to);
        Calls.Add($"rename:{source}>{destination}");
        lock (_lock)
        {
            if (_files.Remove(source, out var bytes))
            {
                EnsureParents(destination);
                _files[destination] = bytes;
                return;
            }
            if (!_directories.Remove(source))
                throw new DriveException("Not found");
            EnsureParents(destination);
            _directories.Add(destination);
            var prefix = source + "/";
            foreach (var file in _files.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            {
                var moved = destination + "/" + file[prefix.Length..];
                _files[moved] = _files[file];
                _files.Remove(file);
            }
            foreach (var dir in _directories.Where(d => d.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            {
                _directories.Remove(dir);
                _directories.Add(destination + "/" + dir[prefix.Length..]);
            }
        }
    }

    public void CopyFile(string from, string to, CancellationToken cancellation)
    {
        var source = Key(from);
        var destination = Key(to);
        Calls.Add($"copy:{source}>{destination}");
        Wait(cancellation);
        lock (_lock)
        {
            if (!_files.TryGetValue(source, out var bytes))
                throw new DriveException("Not found");
            EnsureParents(destination);
            _files[destination] = bytes;
        }
    }

    public byte[] Read(string path, IProgress<long>? progress, CancellationToken cancellation)
    {
        var key = Key(path);
        Calls.Add("read:" + key);
        Wait(cancellation);
        lock (_lock)
            return _files.TryGetValue(key, out var bytes) ? bytes : throw new DriveException("Not found");
    }

    public void Write(string path, byte[] bytes, CancellationToken cancellation)
    {
        var key = Key(path);
        Calls.Add("write:" + key);
        Wait(cancellation);
        lock (_lock)
        {
            EnsureParents(key);
            _files[key] = bytes;
        }
    }

    public void Download(string path, string localPath, IProgress<long>? progress,
        CancellationToken cancellation)
    {
        var key = Key(path);
        Calls.Add("download:" + key);
        Wait(cancellation);
        byte[] bytes;
        lock (_lock)
            bytes = _files.TryGetValue(key, out var found) ? found : throw new DriveException("Not found");
        System.IO.File.WriteAllBytes(localPath, bytes);
    }

    public void Upload(string localPath, string path, IProgress<long>? progress,
        CancellationToken cancellation)
    {
        var key = Key(path);
        Calls.Add("upload:" + key);
        Wait(cancellation);
        var bytes = System.IO.File.ReadAllBytes(localPath);
        lock (_lock)
        {
            EnsureParents(key);
            _files[key] = bytes;
        }
    }
}
