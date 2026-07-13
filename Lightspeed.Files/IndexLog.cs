namespace Lightspeed.Files;

/// <summary>
/// The indexing log: a capped append file recording what the index
/// did and why — walks with their counts, refusals, drops, watcher
/// trouble. The index reports lines through its log callback; this
/// sink stamps and persists them, and the settings app reads them
/// back newest first. Errors writing the log are swallowed: the log
/// must never take the index down with it.
/// </summary>
public sealed class IndexLog
{
    private const long CapBytes = 128 * 1024;
    private const int KeptLinesAfterTrim = 500;

    private readonly string _path;
    private readonly object _gate = new();

    public IndexLog(string directory) =>
        _path = Path.Combine(directory, "index.log");

    /// <summary>Where the log lives, for anything that wants to point
    /// at it.</summary>
    public string FilePath => _path;

    /// <summary>Stamp and append one line, trimming the file to its
    /// newest half when it outgrows the cap.</summary>
    public void Append(string line)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                if (File.Exists(_path) && new FileInfo(_path).Length > CapBytes)
                {
                    var kept = File.ReadAllLines(_path);
                    File.WriteAllLines(_path, kept.TakeLast(KeptLinesAfterTrim));
                }
                File.AppendAllText(
                    _path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>The logged lines, newest first — the settings page's
    /// view. Empty when there is no log yet.</summary>
    public IReadOnlyList<string> Read()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path))
                    return Array.Empty<string>();
                var lines = File.ReadAllLines(_path);
                Array.Reverse(lines);
                return lines;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        }
    }
}
