namespace Lightspeed.Core;

/// <summary>
/// One launch's reading of the installed programs. Installing what a
/// build left, loading, and sweeping each need every install verified,
/// which reads all of its files; passed through the three, this
/// remembers what has been verified, so each install is read once. It
/// also says how far along the launch is, in bytes read and written
/// against the bytes there are. For the launch only: a later scan must
/// read the files again, since they may have changed.
/// </summary>
public sealed class StartupCheck
{
    private readonly Dictionary<string, ProgramManifest> _verified = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<double>? _progress;
    private long _expected;
    private long _done;
    private double _reported;

    /// <param name="programsRoot">Where the programs are installed.</param>
    /// <param name="progress">Told, on the launching thread, how much
    /// is done: 0 to 1, never falling.</param>
    public StartupCheck(string programsRoot, Action<double>? progress = null)
    {
        _progress = progress;
        try
        {
            foreach (var key in new DirectoryInfo(programsRoot).EnumerateDirectories())
                foreach (var version in key.EnumerateDirectories())
                    if (!version.Name.StartsWith('.'))
                        _expected += version.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nothing installed yet, or unreadable, which the scan
            // reports. Only the measure is off.
        }
    }

    internal ProgramManifest? Verified(string directory) =>
        _verified.GetValueOrDefault(Path.GetFullPath(directory));

    internal void Remember(string directory, ProgramManifest manifest) =>
        _verified[Path.GetFullPath(directory)] = manifest;

    /// <summary>A package that may install: its files are written, and
    /// then read.</summary>
    internal void ExpectInstall(ProgramManifest manifest) => _expected += 2 * Size(manifest);

    /// <summary>It was installed already.</summary>
    internal void NothingToInstall(ProgramManifest manifest) => Advance(2 * Size(manifest));

    internal void Advance(long bytes)
    {
        _done += bytes;
        if (_expected <= 0)
            return;
        _reported = Math.Max(_reported, Math.Min(1, (double)_done / _expected));
        _progress?.Invoke(_reported);
    }

    private static long Size(ProgramManifest manifest) => manifest.Files.Sum(f => f.Size);
}
