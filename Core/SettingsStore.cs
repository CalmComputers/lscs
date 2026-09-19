using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Lightspeed.Core;

/// <summary>
/// Persistent settings, one JSON file per named store (typically one per
/// program) in a single directory. Callers bring source-generated
/// <see cref="JsonTypeInfo{T}"/> so nothing here needs reflection.
///
/// Settings are the one place data loss is unrecoverable, so the store
/// never destroys data it did not successfully replace: saves serialize
/// fully in memory before touching disk, writes go to a sibling temp
/// file moved atomically over the target, and a file that fails to
/// parse is preserved as a .corrupt sidecar before defaults are
/// returned.
/// </summary>
public sealed class SettingsStore
{
    private readonly string _directory;

    /// <summary>Raised with a human-readable message when a load or
    /// save goes wrong. Loads and saves never throw for I/O or data
    /// problems; this is the observable trail.</summary>
    internal event Action<string>? Warning;

    /// <param name="dataDirectory">Where programs' own folders go; the
    /// settings directory itself when not given, which is what a
    /// test's one temp directory wants.</param>
    public SettingsStore(string directory, string? dataDirectory = null)
    {
        _directory = directory;
        DataPath = dataDirectory ?? directory;
    }

    /// <summary>The per-user store: the profile's settings folder,
    /// with programs' data in the profile's data folder.</summary>
    public static SettingsStore ForUser() => new(Profile.User.Settings, Profile.User.Data);

    /// <summary>Where the store keeps its files.</summary>
    public string DirectoryPath => _directory;

    /// <summary>The parent of every program's
    /// <see cref="ProgramContext.DataDirectory"/>.</summary>
    public string DataPath { get; }

    public string PathFor(string name) => Path.Combine(_directory, name + ".json");

    /// <summary>Loads the named settings, returning defaults when the
    /// file is missing, unreadable, or corrupt. A corrupt file is first
    /// copied to a .corrupt sidecar so the next save cannot silently
    /// destroy it.</summary>
    public T Load<T>(string name, JsonTypeInfo<T> type) where T : new()
    {
        var path = PathFor(name);
        string json;
        try
        {
            if (!File.Exists(path))
                return new T();
            json = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Warning?.Invoke($"Could not read {name} settings: {e.Message}");
            return new T();
        }

        try
        {
            var value = JsonSerializer.Deserialize(json, type);
            if (value is not null)
                return value;
        }
        catch (JsonException)
        {
        }

        PreserveCorrupt(name, path);
        return new T();
    }

    /// <summary>Saves the named settings. Returns false (and raises
    /// <see cref="Warning"/>) on failure, in which case whatever was on
    /// disk before is untouched.</summary>
    public bool Save<T>(string name, T value, JsonTypeInfo<T> type)
    {
        string json;
        try
        {
            json = JsonSerializer.Serialize(value, type);
        }
        catch (Exception e)
        {
            Warning?.Invoke($"Could not serialize {name} settings, keeping the old file: {e.Message}");
            return false;
        }

        return SaveSerialized(name, json);
    }

    /// <summary>Writes already-serialized settings - the disk half of
    /// <see cref="Save{T}"/>, for callers that serialize themselves
    /// (the service's change detection).</summary>
    internal bool SaveSerialized(string name, string json)
    {
        var path = PathFor(name);
        var tmp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Warning?.Invoke($"Could not write {name} settings: {e.Message}");
            try { File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    private void PreserveCorrupt(string name, string path)
    {
        try
        {
            File.Copy(path, path + ".corrupt", overwrite: true);
            Warning?.Invoke($"The {name} settings file was corrupt; the damaged file was kept as {name}.json.corrupt and defaults are in use.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Warning?.Invoke($"The {name} settings file is corrupt and could not be preserved: {e.Message}");
        }
    }
}

/// <summary>
/// The shared settings layer every app reads and writes: each named
/// document is loaded once and cached, so all consumers - every
/// instance of every program - hold the same object and see each
/// other's changes. Persistence is write-behind: nobody saves, they
/// just mutate the shared document, and <see cref="Flush"/> - driven
/// by the shell periodically, on focus loss, and at exit - compares
/// each document against its last-written form and persists the ones
/// that changed. Everything here runs on the one app thread, like the
/// rest of the shell.
/// </summary>
public sealed class SettingsService
{
    private sealed class Entry
    {
        public Entry(object document, JsonTypeInfo type, string? lastSaved)
        {
            Document = document;
            Type = type;
            LastSaved = lastSaved;
        }

        /// <summary>The shared object everyone holds and mutates.</summary>
        public object Document { get; set; }

        public JsonTypeInfo Type { get; }

        /// <summary>The serialized form last known to be on disk;
        /// null forces the next flush to write.</summary>
        public string? LastSaved { get; set; }

        /// <summary>The serialized form of the last failed write -
        /// retried only when the document changes again, so a bad
        /// disk warns once per state instead of every flush.</summary>
        public string? LastAttempted { get; set; }

        /// <summary>Whether the current unserializable state has
        /// already been reported.</summary>
        public bool SerializeWarned { get; set; }
    }

    private readonly SettingsStore _store;
    private readonly Dictionary<string, Entry> _documents = new(StringComparer.Ordinal);

    private Action<string>? _warning;

    /// <summary>Warnings raised before anyone was listening. The entry
    /// point reads documents to size the audio device and seed the
    /// index before the shell exists, so a corrupt file at launch would
    /// otherwise be preserved on disk and reported to no one. The
    /// backlog replays to the first subscriber and is then done.</summary>
    private readonly List<string> _backlog = new();

    /// <summary>Raised with a human-readable message when a load,
    /// serialization, or write goes wrong - the store's warnings plus
    /// this layer's own. Nothing here ever throws for I/O or data
    /// problems. Subscribing replays anything raised beforehand.</summary>
    internal event Action<string> Warning
    {
        add
        {
            _warning += value;
            if (_backlog.Count == 0)
                return;
            foreach (var message in _backlog)
                value(message);
            _backlog.Clear();
        }
        remove => _warning -= value;
    }

    private void Warn(string message)
    {
        if (_warning is { } listeners)
            listeners(message);
        else
            _backlog.Add(message);
    }

    public SettingsService(SettingsStore store)
    {
        _store = store;
        _store.Warning += Warn;
    }

    /// <summary>Where the store keeps its files - <see
    /// cref="SettingsStore.DirectoryPath"/>.</summary>
    public string DirectoryPath => _store.DirectoryPath;

    /// <summary><see cref="SettingsStore.DataPath"/>, forwarded so a
    /// program can place its own files (saves, caches) in a folder the
    /// store names rather than inventing one of its own. See <see
    /// cref="ProgramContext.DataDirectory"/>.</summary>
    public string DataPath => _store.DataPath;

    /// <summary>The shared document, loaded on first ask. Mutate it
    /// freely - in place, collections included - and the next flush
    /// persists it; there is nothing to call after a change.</summary>
    public T Get<T>(string name, JsonTypeInfo<T> type) where T : class, new()
    {
        if (_documents.TryGetValue(name, out var cached))
            return (T)cached.Document;
        var loaded = _store.Load(name, type);
        _documents[name] = new Entry(loaded, type, TrySerialize(loaded, type));
        return loaded;
    }

    /// <summary>Replace the shared document - seeding, or snapshot
    /// producers like the shell's recency conversion. Everyone holding
    /// the old object keeps it; prefer mutating the shared document in
    /// place. The next flush persists it if it differs from disk.</summary>
    public void Replace<T>(string name, T value, JsonTypeInfo<T> type) where T : class, new()
    {
        if (_documents.TryGetValue(name, out var entry))
            entry.Document = value;
        else
            _documents[name] = new Entry(value, type, lastSaved: null);
    }

    /// <summary>Whether a document is in the cache - loaded by someone
    /// and not evicted since.</summary>
    public bool IsCached(string name) => _documents.ContainsKey(name);

    /// <summary>Drop a document from the cache after persisting it: the
    /// teardown half of a program going away. The cached object and
    /// its <see cref="JsonTypeInfo"/> are the shell's two references
    /// into a program's assembly, and the next <see cref="Get"/> of the
    /// same name loads the file afresh. Flushing first means nothing a
    /// program set is lost to the eviction.</summary>
    public void Evict(string name)
    {
        if (!_documents.ContainsKey(name))
            return;
        Flush();
        _documents.Remove(name);
    }

    /// <summary>Persist every cached document whose serialized form
    /// changed since it was loaded or last written. Failures are
    /// reported through <see cref="Warning"/> once per offending
    /// state, and a failed write is retried when the document next
    /// changes.</summary>
    public void Flush()
    {
        foreach (var (name, entry) in _documents)
        {
            var json = TrySerialize(entry.Document, entry.Type);
            if (json is null)
            {
                if (!entry.SerializeWarned)
                {
                    entry.SerializeWarned = true;
                    Warn($"Could not serialize {name} settings; changes are not persisted.");
                }
                continue;
            }
            entry.SerializeWarned = false;
            if (json == entry.LastSaved || json == entry.LastAttempted)
                continue;
            entry.LastAttempted = json;
            if (_store.SaveSerialized(name, json))
            {
                entry.LastSaved = json;
                entry.LastAttempted = null;
            }
        }
    }

    private static string? TrySerialize(object document, JsonTypeInfo type)
    {
        try
        {
            return JsonSerializer.Serialize(document, type);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
