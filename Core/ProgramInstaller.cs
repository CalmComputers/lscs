namespace Lightspeed.Core;

/// <summary>
/// Installing from the server, wherever it was asked for. Settings'
/// "Get programs" and Home's search share this one, so there is one
/// feed client and one download at a time. A download runs to
/// completion - the page it was asked from may be gone by the time it
/// lands - and the outcome is spoken through the shell, wherever the
/// user is by then. <see cref="Pump"/> moves completions onto the app
/// thread; Settings ticks it. A Lightspeed build is saved to the user's
/// Downloads folder instead of installed, since a running shell cannot
/// replace itself.
/// </summary>
public sealed class ProgramInstaller
{
    private readonly ProgramReport _programs;
    private readonly string _programsRoot;
    private readonly PackageTrust _trust;
    private readonly string _downloads;

    private Task? _pending;
    private Func<string>? _landed;
    private Action? _done;

    public ProgramInstaller(
        IProgramFeed feed, ProgramReport programs, string programsRoot, PackageTrust trust,
        string downloads)
    {
        Feed = feed;
        _programs = programs;
        _programsRoot = programsRoot;
        _trust = trust;
        _downloads = downloads;
    }

    public IProgramFeed Feed { get; }

    /// <summary>Where downloads land: beside the programs layout. A
    /// package is deleted once installed, so only an interrupted
    /// session leaves one.</summary>
    public static string DefaultDownloads(string programsRoot) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(programsRoot))!, "downloads");

    /// <summary>A download is in flight.</summary>
    public bool Busy => _pending is not null;

    /// <summary>Download, verify, install and apply through the
    /// reloader. Says "Downloading 3.8 MB..." now - the line the user
    /// chose already named the program; what they do not know is how
    /// long to wait - and the outcome when it lands, in the words a
    /// package opened from a file gets. <paramref name="done"/> runs
    /// after a download that landed, on the app thread.</summary>
    public void Install(Shell shell, FeedProgram program, Action? done = null)
    {
        var path = Path.Combine(
            _downloads, $"{program.Key}-{program.Version}{ProgramPackage.Extension}");
        Start(shell, program.Size, program.DownloadUrl, program.Sha256, path,
            () => InstallDownloaded(path), done);
    }

    /// <summary>Save a Lightspeed build to the Downloads folder - a
    /// file for the user to act on, not the shell.</summary>
    public void SaveShell(Shell shell, FeedShell build, Action? done = null)
    {
        var path = Path.Combine(DownloadsFolder(), $"lightspeed-{build.Version}.zip");
        Start(shell, build.Size, build.DownloadUrl, build.Sha256, path,
            () => $"Saved {Path.GetFileName(path)} to {Path.GetDirectoryName(path)}", done);
    }

    private void Start(
        Shell shell, long size, string url, string sha256, string destination,
        Func<string> landed, Action? done)
    {
        if (_pending is not null)
        {
            shell.Announce("Still downloading");
            return;
        }
        _landed = landed;
        _done = done;
        _pending = Feed.DownloadAsync(url, destination, sha256, CancellationToken.None);
        shell.Announce($"Downloading {ProgramInstallDialog.Size(size)}...");
    }

    /// <summary>Once per host iteration: a download that has landed is
    /// installed and its outcome spoken. Cheap when nothing is
    /// pending.</summary>
    public void Pump(Shell shell)
    {
        if (_pending is not { IsCompleted: true } download)
            return;
        var landed = _landed!;
        var done = _done;
        _pending = null;
        _landed = null;
        _done = null;
        if (download.IsFaulted)
        {
            shell.Announce($"Could not download: {download.Exception?.GetBaseException().Message}");
            return;
        }
        shell.Announce(landed());
        done?.Invoke();
    }

    /// <summary>A downloaded package: verified, installed, applied
    /// through the reloader, and the file let go of - the install
    /// extracted what it needed.</summary>
    private string InstallDownloaded(string path)
    {
        ProgramManifest manifest;
        try
        {
            manifest = ProgramPackage.ReadManifest(path, _trust);
        }
        catch (Exception e) when (e is InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            return $"Could not read the download: {e.Message}";
        }
        var outcome = ProgramInstallDialog.Install(path, manifest, _programsRoot, _trust, _programs);
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return outcome;
    }

    /// <summary>The version installed under <paramref name="key"/>, or
    /// null.</summary>
    public static string? InstalledVersion(ProgramReport programs, string key) =>
        programs.Programs.FirstOrDefault(r =>
            string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase))?.Version;

    /// <summary>How a published version stands against what is
    /// installed: "not installed", "update from 1.0.0", "installed",
    /// or "older than installed 2.0.0".</summary>
    public static string Standing(ProgramReport programs, string key, string version)
    {
        if (InstalledVersion(programs, key) is not { } have)
            return "not installed";
        return CompareVersions(version, have) switch
        {
            > 0 => $"update from {have}",
            < 0 => $"older than installed {have}",
            _ => "installed",
        };
    }

    public static int CompareVersions(string a, string b) =>
        System.Version.TryParse(a, out var va) && System.Version.TryParse(b, out var vb)
            ? va.CompareTo(vb)
            : string.CompareOrdinal(a, b);

    private static string DownloadsFolder()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = Path.Combine(profile, "Downloads");
        return Directory.Exists(downloads) ? downloads : profile;
    }
}
