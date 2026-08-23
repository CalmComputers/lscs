using Lightspeed.Core;
using Lightspeed.Home;
using Lightspeed.Settings;
using Lightspeed.Wikipedia;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>What the server publishes, in Home's search: only what the
/// user does not have, fetched once and filtered per keystroke, silent
/// without a key, a failure said once, and Enter installing where the
/// user stands.</summary>
public sealed class ProgramFeedSearchProviderTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "lightspeed-feedsearch-" + Guid.NewGuid().ToString("N"));

    private readonly string _root;
    private readonly FileIndexService _index = new(Array.Empty<string>());
    private readonly IndexSubscriptions _subscriptions;
    private readonly IndexLog _log;
    private readonly ProgramReport _report = new();
    private readonly FakeFeed _feed = new();

    public ProgramFeedSearchProviderTests()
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

    /// <summary>A server in memory that counts how often it is asked.</summary>
    private sealed class FakeFeed : IProgramFeed
    {
        public List<FeedProgram> Programs { get; } = new();
        public string? Failure { get; set; }
        public Dictionary<string, string> Files { get; } = new();
        public int Listings { get; private set; }

        public Task<IReadOnlyList<FeedProgram>> ProgramsAsync(CancellationToken cancellation)
        {
            Listings++;
            return Failure is { } reason
                ? Task.FromException<IReadOnlyList<FeedProgram>>(new ProgramFeedException(reason))
                : Task.FromResult<IReadOnlyList<FeedProgram>>(Programs);
        }

        public Task<FeedShell?> ShellAsync(CancellationToken cancellation) =>
            Task.FromResult<FeedShell?>(null);

        public Task DownloadAsync(
            string url, string destination, string sha256, CancellationToken cancellation)
        {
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

    private static List<SearchResult> Results(ProgramFeedSearchProvider provider, string query) =>
        provider.Search(query, CancellationToken.None).SelectMany(batch => batch).ToList();

    [Fact]
    public void WithoutAKeyNothingIsAskedOrListed()
    {
        _feed.Programs.Add(Program("wikipedia", "Wick", "1.2.3"));
        var provider = new ProgramFeedSearchProvider(_feed, _report, enabled: () => false);

        Assert.Empty(Results(provider, "wick"));
        Assert.Equal(0, _feed.Listings);
    }

    [Fact]
    public void OnlyWhatTheUserDoesNotHaveIsOffered()
    {
        _report.Add(new ProgramRecord("Wick", ProgramSource.Installed, "wikipedia", "1.0.0", @"C:\x"));
        _report.Add(new ProgramRecord("Editor", ProgramSource.Installed, "editor", "2.0.0", @"C:\y"));
        _report.Add(new ProgramRecord("Media Player", ProgramSource.Installed, "media-player", "3.1.0", @"C:\z"));
        _feed.Programs.Add(Program("wikipedia", "Wick", "1.2.3"));
        _feed.Programs.Add(Program("editor", "Editor", "2.0.0"));
        _feed.Programs.Add(Program("media-player", "Media Player", "3.0.0"));
        _feed.Programs.Add(Program("timer", "Timer", "0.1.0"));
        var provider = new ProgramFeedSearchProvider(_feed, _report, enabled: () => true);

        var update = Assert.Single(Results(provider, "wick"));
        Assert.Equal("Wick 1.2.3", update.Title);
        Assert.Equal("update from 1.0.0", update.Category);
        Assert.Equal("wikipedia", Assert.IsType<SearchAction.Install>(update.Action).Program.Key);

        var fresh = Assert.Single(Results(provider, "timer"));
        Assert.Equal("Timer 0.1.0", fresh.Title);
        Assert.Equal("not installed", fresh.Category);

        // Installed and current is a launchable result already; older
        // than installed is not an offer.
        Assert.Empty(Results(provider, "editor"));
        Assert.Empty(Results(provider, "media"));
    }

    [Fact]
    public void TheListingIsFetchedOnceAndAgainOnceStale()
    {
        _feed.Programs.Add(Program("timer", "Timer", "0.1.0"));
        var now = 0L;
        var provider = new ProgramFeedSearchProvider(_feed, _report, () => true, () => now);

        Assert.Single(Results(provider, "t"));
        Assert.Single(Results(provider, "ti"));
        Assert.Single(Results(provider, "tim"));
        Assert.Equal(1, _feed.Listings);

        now += (long)ProgramFeedSearchProvider.ListingLifetime.TotalMilliseconds + 1;
        Assert.Single(Results(provider, "timer"));
        Assert.Equal(2, _feed.Listings);
    }

    [Fact]
    public void AServerThatCannotAnswerIsSaidOnceThenRetriedQuietly()
    {
        _feed.Failure = "rmichie.com refused the API key";
        var now = 0L;
        var provider = new ProgramFeedSearchProvider(_feed, _report, () => true, () => now);

        var thrown = Assert.Throws<ProgramFeedException>(() => Results(provider, "wick"));
        Assert.Equal("rmichie.com refused the API key", thrown.Message);
        Assert.Empty(Results(provider, "wick"));
        Assert.Equal(1, _feed.Listings);

        now += (long)ProgramFeedSearchProvider.RetryDelay.TotalMilliseconds + 1;
        Assert.Throws<ProgramFeedException>(() => Results(provider, "wick"));
        Assert.Equal(2, _feed.Listings);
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

    /// <summary>The whole path, wired the way the entry point wires
    /// it: the listing streams into Home's hub, Enter downloads and
    /// installs without leaving Home, and the box is blank for the
    /// next search.</summary>
    [Fact]
    public void EnterOnAPublishedProgramInstallsItWhereTheUserStands()
    {
        var package = Path.Combine(_dir, "wick.lsi");
        TestSigning.Pack(
            package, typeof(WikipediaEntry).Assembly.Location, "wikipedia", "1.2.3", "Wick");
        var program = Program("wikipedia", "Wick", "1.2.3");
        _feed.Programs.Add(program);
        _feed.Files[program.DownloadUrl] = package;
        var installer = new ProgramInstaller(
            _feed, _report, _root, TestSigning.Trust, Path.Combine(_dir, "downloads"));
        using var ui = new ShellTestUi(
            HomeProgram.Create(),
            SettingsProgram.Create(_subscriptions, _log, _report, _root, TestSigning.Trust, installer));
        ui.Shell.InstallRequested = p => installer.Install(ui.Shell, p);
        ServerSettings.From(ui.Shell.Settings).ApiKey = "CCI-test";
        var home = ui.Shell.Spawn("Home")!;
        ui.Drain();

        foreach (var c in "wick")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        var heard = TickUntilHeard(ui, ui.Spoken(), s => s.Contains("Wick 1.2.3"));
        Assert.Contains(heard, s => s.Contains("Wick 1.2.3, not installed"));

        Assert.True(ui.Input(InputKind.Activate));
        Assert.Contains(ui.Spoken(), s => s == "Downloading 3.8 MB...");
        heard = TickUntilHeard(ui, new List<string>(), s => s.Contains("Installed"));
        Assert.Contains(heard, s => s == "Installed. Restart Lightspeed to use it.");
        Assert.True(File.Exists(Path.Combine(
            _root, "wikipedia", "1.2.3", ProgramPackage.ManifestFileName)));

        // Still on Home, with a blank box.
        Assert.True(home.IsActive);
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("blank"));
    }
}
