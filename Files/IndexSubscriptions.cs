using System.Text.Json.Serialization;
using Lightspeed.Core;

namespace Lightspeed.Files;

public sealed class IndexSettings
{
    public List<string> Folders { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(IndexSettings))]
public sealed partial class IndexJsonContext : JsonSerializerContext
{
}

/// <summary>What a list operation did.</summary>
public enum SubscriptionChange
{
    Added,
    AlreadyListed,
    Removed,
    NotListed,
    Invalid,
}

/// <summary>
/// The user's indexed-folder list: the persisted intent behind the
/// index's full roots. The list is declarative — every entry means
/// "keep this indexed" — while the index only ever walks the
/// coverage-maximal members; a narrower entry rides along inside a
/// broader one and steps back up to a root of its own if the broad one
/// is removed. An interactively added folder that fails triage is
/// announced and then leaves the list (<see cref="Pump"/> reaps
/// completed walks); a startup failure stays listed, since a drive or
/// share may be back next launch. Runs on the app thread, like the
/// rest of the shell.
/// </summary>
public sealed class IndexSubscriptions
{
    private readonly FileIndexService _index;
    private readonly SettingsService _settings;
    private readonly IndexSettings _document;
    private readonly List<(string Folder, Task<IndexOutcome> Walk)> _pendingAdds = new();

    public IndexSubscriptions(FileIndexService index, SettingsService settings)
    {
        _index = index;
        _settings = settings;
        _document = settings.Get("index", IndexJsonContext.Default.IndexSettings);
    }

    public FileIndexService Index => _index;

    /// <summary>The list changed — an add, a remove, or a reaped
    /// refusal. The folders page refreshes from here.</summary>
    public event Action? Changed;

    public IReadOnlyList<string> Folders => _document.Folders.ToList();

    /// <summary>Queue the startup walks: the coverage-maximal folders
    /// index (and announce) in list order; entries inside them are
    /// records only. Failures stay listed — see the class note.</summary>
    public void Startup()
    {
        foreach (var folder in _document.Folders)
            if (!_document.Folders.Any(other => IsInside(folder, other)))
                _index.EnsureIndexed(folder);
    }

    /// <summary>List a folder and, unless something broader already
    /// covers it, queue its walk. The walk's outcome speaks through
    /// the index's announcements; a refusal un-lists it at the next
    /// <see cref="Pump"/>.</summary>
    public SubscriptionChange Add(string folder)
    {
        string normalized;
        try
        {
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        }
        catch (Exception e) when (e is ArgumentException or PathTooLongException
            or NotSupportedException)
        {
            return SubscriptionChange.Invalid;
        }
        if (_document.Folders.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            return SubscriptionChange.AlreadyListed;
        _document.Folders.Add(normalized);
        Save();
        _pendingAdds.Add((normalized, _index.EnsureIndexed(normalized)));
        Changed?.Invoke();
        return SubscriptionChange.Added;
    }

    public SubscriptionChange Remove(string folder)
    {
        var normalized = Path.TrimEndingDirectorySeparator(folder);
        var found = _document.Folders.FindIndex(f =>
            string.Equals(f, normalized, StringComparison.OrdinalIgnoreCase));
        if (found < 0)
            return SubscriptionChange.NotListed;
        _document.Folders.RemoveAt(found);
        Save();
        // Covered by a surviving entry: the removal is list-only.
        if (!_document.Folders.Any(other => IsInside(normalized, other)))
        {
            _index.RemoveRoot(normalized);
            // Narrower survivors that lived inside the removed forest
            // step back up to roots of their own.
            foreach (var survivor in _document.Folders)
                if (IsInside(survivor, normalized) && !_index.IsCovered(survivor))
                    _index.EnsureIndexed(survivor);
        }
        Changed?.Invoke();
        return SubscriptionChange.Removed;
    }

    /// <summary>Reap finished interactive adds: a refused folder
    /// leaves the list. Drive from a ticker while the folders page is
    /// open; a missed reap only softens the refusal into the
    /// stays-listed startup behavior.</summary>
    public void Pump()
    {
        for (var i = _pendingAdds.Count - 1; i >= 0; i--)
        {
            var (folder, walk) = _pendingAdds[i];
            if (!walk.IsCompleted)
                continue;
            _pendingAdds.RemoveAt(i);
            if (walk.Result != IndexOutcome.Refused)
                continue;
            var found = _document.Folders.FindIndex(f =>
                string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
            if (found < 0)
                continue;
            _document.Folders.RemoveAt(found);
            Save();
            Changed?.Invoke();
        }
    }

    private void Save() => _settings.Save("index", IndexJsonContext.Default.IndexSettings);

    /// <summary>Strictly inside — a folder does not cover itself.</summary>
    private static bool IsInside(string path, string root)
    {
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
