using Lightspeed.Core;
using Srui;

namespace Lightspeed.Settings;

/// <summary>
/// "Get programs": what the server publishes, one line per program with
/// its state against what is installed, Install as the dialog's
/// primary. Install downloads the package, verifies it, and runs the
/// same install-and-reload path a package opened from a file takes, so
/// the outcome is spoken in the same words. The listing is fetched
/// before the dialog opens - "Loading", then the list - so nothing in
/// the dialog ever changes under the user except the line an install
/// just changed. A Lightspeed build, if one is published, is the last
/// line; Install saves it to the Downloads folder, since a running
/// shell cannot replace itself.
/// </summary>
internal sealed class ProgramFeedPage
{
    private readonly SruiApp _app;
    private readonly IProgramFeed _feed;
    private readonly ProgramReport _programs;
    private readonly string _programsRoot;
    private readonly PackageTrust _trust;
    private readonly string _downloads;

    /// <summary>One line of the page.</summary>
    private sealed record Entry(
        string Name, string Version, string? Key, string DownloadUrl, string Sha256);

    private sealed record Listing(IReadOnlyList<Entry> Entries);

    private CancellationTokenSource? _cancel;
    private Task<Listing>? _pendingListing;
    private Task? _pendingDownload;
    private Entry? _downloading;
    private string _downloadPath = "";
    private Action? _downloaded;

    public ProgramFeedPage(
        SruiApp app, IProgramFeed feed, ProgramReport programs, string programsRoot,
        PackageTrust trust, string downloads)
    {
        _app = app;
        _feed = feed;
        _programs = programs;
        _programsRoot = programsRoot;
        _trust = trust;
        _downloads = downloads;
        // The fetches complete on workers; the ticker moves their
        // outcomes onto the app thread. App-owned, so it dies with
        // the instance.
        app.StartTicker(100).Tick += OnTick;
    }

    /// <summary>Start the listing; the dialog opens when it lands.</summary>
    public void Open()
    {
        if (_pendingListing is not null)
        {
            _app.Announce("Loading");
            return;
        }
        _cancel?.Cancel();
        _cancel?.Dispose();
        _cancel = new CancellationTokenSource();
        _pendingListing = ListAsync(_cancel.Token);
        _app.Announce("Loading");
    }

    private async Task<Listing> ListAsync(CancellationToken cancellation)
    {
        var programs = await _feed.ProgramsAsync(cancellation);
        var shell = await _feed.ShellAsync(cancellation);
        var entries = programs
            .Select(p => new Entry(p.Name, p.Version, p.Key, p.DownloadUrl, p.Sha256))
            .ToList();
        if (shell is not null)
            entries.Add(new Entry("Lightspeed", shell.Version, null, shell.DownloadUrl, shell.Sha256));
        return new Listing(entries);
    }

    private void OnTick()
    {
        if (_pendingListing is { IsCompleted: true } listed)
        {
            _pendingListing = null;
            if (Outcome(listed, "Could not list programs") is { } listing)
                Push(listing);
        }
        if (_pendingDownload is { IsCompleted: true } downloaded)
        {
            _pendingDownload = null;
            var entry = _downloading!;
            _downloading = null;
            if (Outcome(downloaded, $"Could not download {entry.Name}"))
            {
                _app.Announce(entry.Key is null ? Saved(entry) : Install(entry));
                _downloaded?.Invoke();
            }
        }
    }

    /// <summary>A finished task's result, or null after announcing
    /// why there is none. Cancellation is silent: the user closed
    /// the page.</summary>
    private T? Outcome<T>(Task<T> done, string what) where T : class
    {
        if (done.IsCanceled)
            return null;
        if (done.IsFaulted)
        {
            _app.Announce($"{what}: {done.Exception?.GetBaseException().Message}");
            return null;
        }
        return done.Result;
    }

    private bool Outcome(Task done, string what)
    {
        if (done.IsCanceled)
            return false;
        if (done.IsFaulted)
        {
            _app.Announce($"{what}: {done.Exception?.GetBaseException().Message}");
            return false;
        }
        return true;
    }

    private void Push(Listing listing)
    {
        var dialog = _app.OpenDialog();
        var list = new ListBox(dialog, "Programs", Lines(listing));
        var install = new Button(dialog, "Install");
        install.Activated += () =>
        {
            var index = list.SelectedIndex;
            if (index < 0 || index >= listing.Entries.Count)
            {
                _app.Announce("Nothing to install");
                return;
            }
            StartDownload(listing.Entries[index]);
        };
        _downloaded = () => list.SetItems(Lines(listing));
        dialog.Closed += () =>
        {
            _downloaded = null;
            _cancel?.Cancel();
        };
        _app.SetPrimary(install);
        list.Focus();
        dialog.AnnounceOpened();
    }

    private IReadOnlyList<string> Lines(Listing listing) =>
        listing.Entries.Count == 0
            ? new[] { "No programs published" }
            : listing.Entries.Select(Line).ToList();

    /// <summary>Name and version, then its standing against the
    /// installed one: not installed, installed, an update, or older
    /// than what is running.</summary>
    private string Line(Entry entry)
    {
        if (entry.Key is null)
            return $"{entry.Name} {entry.Version}";
        var installed = _programs.Programs.FirstOrDefault(r =>
            string.Equals(r.Key, entry.Key, StringComparison.OrdinalIgnoreCase));
        if (installed?.Version is not { } have)
            return $"{entry.Name} {entry.Version}, not installed";
        return Compare(entry.Version, have) switch
        {
            > 0 => $"{entry.Name} {entry.Version}, update from {have}",
            < 0 => $"{entry.Name} {entry.Version}, older than installed {have}",
            _ => $"{entry.Name} {entry.Version}, installed",
        };
    }

    private static int Compare(string a, string b) =>
        System.Version.TryParse(a, out var va) && System.Version.TryParse(b, out var vb)
            ? va.CompareTo(vb)
            : string.CompareOrdinal(a, b);

    private void StartDownload(Entry entry)
    {
        if (_downloading is { } busy)
        {
            _app.Announce($"Still downloading {busy.Name}");
            return;
        }
        _downloading = entry;
        _downloadPath = entry.Key is null
            ? Path.Combine(DownloadsFolder(), $"lightspeed-{entry.Version}.zip")
            : Path.Combine(_downloads, $"{entry.Key}-{entry.Version}{ProgramPackage.Extension}");
        _pendingDownload = _feed.DownloadAsync(
            entry.DownloadUrl, _downloadPath, entry.Sha256, _cancel!.Token);
        _app.Announce($"Downloading {entry.Name} {entry.Version}");
    }

    /// <summary>A downloaded package: verified, installed, applied
    /// through the reloader, and the file let go of - the install
    /// extracted what it needed.</summary>
    private string Install(Entry entry)
    {
        ProgramManifest manifest;
        try
        {
            manifest = ProgramPackage.ReadManifest(_downloadPath, _trust);
        }
        catch (Exception e) when (e is InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            return $"Could not read {entry.Name} {entry.Version}: {e.Message}";
        }
        var outcome = ProgramInstallDialog.Install(
            _downloadPath, manifest, _programsRoot, _trust, _programs);
        try
        {
            File.Delete(_downloadPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return outcome;
    }

    private string Saved(Entry entry) =>
        $"Saved {Path.GetFileName(_downloadPath)} to {Path.GetDirectoryName(_downloadPath)}";

    /// <summary>The user's Downloads folder, where a shell build
    /// lands - a file for the user to act on, not the shell.</summary>
    private static string DownloadsFolder()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = Path.Combine(profile, "Downloads");
        return Directory.Exists(downloads) ? downloads : profile;
    }
}
