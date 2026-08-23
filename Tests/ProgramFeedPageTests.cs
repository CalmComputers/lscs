using Lightspeed.Core;
using Lightspeed.Settings;
using Lightspeed.Wikipedia;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Settings' "Get programs": the server's listing against what
/// is installed, Install downloading and installing through the same
/// path a file takes, and the reasons spoken when the server cannot
/// answer.</summary>
public sealed class ProgramFeedPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "lightspeed-feedpage-" + Guid.NewGuid().ToString("N"));

    private readonly string _root;
    private readonly FileIndexService _index = new(Array.Empty<string>());
    private readonly IndexSubscriptions _subscriptions;
    private readonly IndexLog _log;
    private readonly ProgramReport _report = new();
    private readonly FakeFeed _feed = new();

    public ProgramFeedPageTests()
    {
        Directory.CreateDirectory(_dir);
        _root = Path.Combine(_dir, "programs");
        _index.Start();
        _subscriptions = new IndexSubscriptions(
            _index, new SettingsService(new SettingsStore(Path.Combine(_dir, "settings"))));
        _log = new IndexLog(_dir);
    }

    public void Dispose()
    {
        _index.Dispose();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>A server in memory: a listing, and files by URL that
    /// a download copies into place.</summary>
    private sealed class FakeFeed : IProgramFeed
    {
        public List<FeedProgram> Programs { get; } = new();
        public FeedShell? Shell { get; set; }
        public string? Failure { get; set; }
        public Dictionary<string, string> Files { get; } = new();
        public List<string> Downloaded { get; } = new();

        public Task<IReadOnlyList<FeedProgram>> ProgramsAsync(CancellationToken cancellation) =>
            Failure is { } reason
                ? Task.FromException<IReadOnlyList<FeedProgram>>(new ProgramFeedException(reason))
                : Task.FromResult<IReadOnlyList<FeedProgram>>(Programs);

        public Task<FeedShell?> ShellAsync(CancellationToken cancellation) =>
            Task.FromResult(Shell);

        public Task DownloadAsync(
            string url, string destination, string sha256, CancellationToken cancellation)
        {
            Downloaded.Add(url);
            if (!Files.TryGetValue(url, out var source))
                return Task.FromException(new ProgramFeedException("nothing at " + url));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination, overwrite: true);
            return Task.CompletedTask;
        }
    }

    private static FeedProgram Program(string key, string name, string version) => new(
        key, name, "", "CalmComputers", version, 3_984_589, "sha", DateTimeOffset.UnixEpoch,
        $"https://rmichie.com/api/v1/programs/{key}/download");

    private ShellTestUi Open()
    {
        var ui = new ShellTestUi(SettingsProgram.Create(
            _subscriptions, _log, _report, _root, TestSigning.Trust,
            installer: new ProgramInstaller(
                _feed, _report, _root, TestSigning.Trust, Path.Combine(_dir, "downloads"))));
        ui.Shell.Spawn("Settings");
        ui.Drain();
        return ui;
    }

    /// <summary>Onto the page: filter to it and open it. The fetch is
    /// synchronous on the fake; the ticker delivers it.</summary>
    private static List<string> OpenPage(ShellTestUi ui)
    {
        foreach (var c in "get programs")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Drain();
        Assert.True(ui.Input(InputKind.Activate));
        var heard = ui.Spoken();
        Assert.Contains(heard, s => s == "Loading");
        return TickUntilHeard(ui, heard, s => s != "Loading");
    }

    private static List<string> TickUntilHeard(
        ShellTestUi ui, List<string> heard, Func<string, bool> predicate)
    {
        for (var i = 0; i < 500 && !heard.Any(predicate); i++)
        {
            Thread.Sleep(10);
            ui.Tick();
            heard.AddRange(ui.Spoken());
        }
        return heard;
    }

    [Fact]
    public void TheListingSaysWhereEachProgramStandsAgainstWhatIsInstalled()
    {
        _report.Add(new ProgramRecord("Wick", ProgramSource.Installed, "wikipedia", "1.0.0", @"C:\x"));
        _report.Add(new ProgramRecord("Editor", ProgramSource.Installed, "editor", "2.0.0", @"C:\y"));
        _report.Add(new ProgramRecord("Media Player", ProgramSource.Installed, "media-player", "3.1.0", @"C:\z"));
        _feed.Programs.Add(Program("wikipedia", "Wick", "1.2.3"));
        _feed.Programs.Add(Program("editor", "Editor", "2.0.0"));
        _feed.Programs.Add(Program("media-player", "Media Player", "3.0.0"));
        _feed.Programs.Add(Program("timer", "Timer", "0.1.0"));
        _feed.Shell = new FeedShell("0.3.0", 14, "sha", DateTimeOffset.UnixEpoch,
            "https://rmichie.com/api/v1/shell/download");
        using var ui = Open();

        var heard = OpenPage(ui);
        Assert.Contains(heard, s => s.Contains("Wick 1.2.3, update from 1.0.0"));
        Assert.True(ui.Input(InputKind.MoveDown));
        Assert.Contains(ui.Spoken(), s => s.Contains("Editor 2.0.0, installed"));
        Assert.True(ui.Input(InputKind.MoveDown));
        Assert.Contains(ui.Spoken(), s => s.Contains("Media Player 3.0.0, older than installed 3.1.0"));
        Assert.True(ui.Input(InputKind.MoveDown));
        Assert.Contains(ui.Spoken(), s => s.Contains("Timer 0.1.0, not installed"));
        Assert.True(ui.Input(InputKind.MoveDown));
        Assert.Contains(ui.Spoken(), s => s.Contains("Lightspeed 0.3.0"));
    }

    [Fact]
    public void InstallDownloadsVerifiesAndInstalls()
    {
        var package = Path.Combine(_dir, "wick.lsi");
        TestSigning.Pack(
            package, typeof(WikipediaEntry).Assembly.Location, "wikipedia", "1.2.3", "Wick");
        var program = Program("wikipedia", "Wick", "1.2.3");
        _feed.Programs.Add(program);
        _feed.Files[program.DownloadUrl] = package;
        using var ui = Open();
        OpenPage(ui);

        // Enter anywhere in the dialog is Install, the primary.
        Assert.True(ui.Input(InputKind.Activate));
        var heard = ui.Spoken();
        Assert.Contains(heard, s => s == "Downloading 3.8 MB...");
        heard = TickUntilHeard(ui, new List<string>(), s => s.Contains("Installed"));
        Assert.Contains(heard,
            s => s == "Installed. Restart Lightspeed to use it.");
        // The outcome is the whole announcement: the refreshed line is
        // not read on top of it.
        Assert.DoesNotContain(heard, s => s.Contains("not installed"));
        Assert.True(File.Exists(Path.Combine(
            _root, "wikipedia", "1.2.3", ProgramPackage.ManifestFileName)));
        // The download is let go of once installed.
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "downloads")));
    }

    [Fact]
    public void ADownloadThatFailsIsSaidWithItsReason()
    {
        _feed.Programs.Add(Program("timer", "Timer", "0.1.0"));
        using var ui = Open();
        OpenPage(ui);

        Assert.True(ui.Input(InputKind.Activate));
        var heard = TickUntilHeard(ui, ui.Spoken(), s => s.Contains("Could not"));
        Assert.Contains(heard, s => s.StartsWith("Could not download: nothing at"));
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public void AServerThatCannotAnswerGetsNoDialog()
    {
        _feed.Failure = "rmichie.com refused the API key";
        using var ui = Open();
        var heard = OpenPage(ui);
        Assert.Contains(heard, s => s == "Could not list programs: rmichie.com refused the API key");
        Assert.DoesNotContain(heard, s => s.Contains("Install"));
        // Still on the settings screen.
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("Get programs"));
    }

    [Fact]
    public void AnEmptyServerSaysSo()
    {
        using var ui = Open();
        var heard = OpenPage(ui);
        Assert.Contains(heard, s => s.Contains("No programs published"));
    }
}
