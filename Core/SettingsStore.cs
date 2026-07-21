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
    public event Action<string>? Warning;

    public SettingsStore(string directory) => _directory = directory;

    /// <summary>The per-user store: %APPDATA%\Lightspeed.</summary>
    public static SettingsStore ForUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Lightspeed"));

    /// <summary>Where the store keeps its files — for siblings like
    /// the indexing log that live beside the settings.</summary>
    public string DirectoryPath => _directory;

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
/// document is loaded once and cached, so all consumers — every
/// instance of every program — hold the same object and see each
/// other's changes; saving serializes that shared object. Everything
/// here runs on the one app thread, like the rest of the shell.
/// </summary>
public sealed class SettingsService
{
    private readonly SettingsStore _store;
    private readonly Dictionary<string, object> _documents = new(StringComparer.Ordinal);

    public SettingsService(SettingsStore store) => _store = store;

    /// <summary>The shared document, loaded on first ask.</summary>
    public T Get<T>(string name, JsonTypeInfo<T> type) where T : class, new()
    {
        if (_documents.TryGetValue(name, out var cached))
            return (T)cached;
        var loaded = _store.Load(name, type);
        _documents[name] = loaded;
        return loaded;
    }

    /// <summary>Persist the shared document (loading it first if nobody
    /// has yet).</summary>
    public bool Save<T>(string name, JsonTypeInfo<T> type) where T : class, new() =>
        _store.Save(name, Get(name, type), type);

    /// <summary>Replace the shared document and persist — seeding, or
    /// wholesale resets. Everyone holding the old object keeps it;
    /// prefer mutating the shared document in place.</summary>
    public bool Save<T>(string name, T value, JsonTypeInfo<T> type) where T : class, new()
    {
        _documents[name] = value;
        return _store.Save(name, value, type);
    }
}
