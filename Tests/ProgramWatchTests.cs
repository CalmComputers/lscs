using Lightspeed.Core;
using Lightspeed.Testing;
using Lightspeed.Wikipedia;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Folders programs install from by themselves: what lands,
/// what is ignored without a sound, and what is said when a package
/// arrives while the shell runs.</summary>
public sealed class ProgramWatchTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));

    private readonly string _root;
    private readonly string _folder;
    private readonly List<string> _log = new();
    private readonly ProgramReport _report = new();
    private readonly FakeReloader _reloader = new();

    public ProgramWatchTests()
    {
        _root = Path.Combine(_dir, "programs");
        _folder = Path.Combine(_dir, "drop");
        Directory.CreateDirectory(_folder);
        _report.Reloader = _reloader;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class FakeReloader : IProgramReloader
    {
        public List<string> Keys { get; } = new();
        public ReloadOutcome Outcome { get; set; } = ReloadOutcome.Updated;

        public ReloadResult Reload(string key)
        {
            Keys.Add(key);
            return new ReloadResult(Outcome, "", Outcome == ReloadOutcome.Refused ? "a reason" : null);
        }
    }

    private static string WikipediaAssembly => typeof(WikipediaEntry).Assembly.Location;

    private ProgramWatch Watch() => new(
        () => new[] { _folder }, _report, _root, TestSigning.Trust, _log.Add, intervalMs: 0);

    private string Drop(string version, bool stranger = false, string extra = "")
    {
        var path = Path.Combine(_folder, $"wikipedia-{version}{extra}{ProgramPackage.Extension}");
        TestSigning.Pack(path, WikipediaAssembly, "wikipedia", version, "Wick",
            signingKey: stranger ? TestSigning.StrangerKey : null);
        return path;
    }

    /// <summary>A launch's three passes over the programs, as
    /// Program.cs makes them.</summary>
    private (List<double> Progress, IReadOnlyList<string> Swept) Launch(Action? beforeSweep = null)
    {
        var progress = new List<double>();
        var check = new StartupCheck(_root, progress.Add);
        Watch().InstallWaiting(check);
        var settings = new SettingsService(new SettingsStore(Path.Combine(_dir, "settings")));
        using var index = new FileIndexService();
        var loader = new ProgramLoader(new ProgramServices
        {
            Index = index,
            Subscriptions = new IndexSubscriptions(index, settings),
            IndexLog = new IndexLog(_dir),
            Settings = settings,
            Trust = TestSigning.Trust,
        });
        var loaded = loader.LoadAll(new[] { new ProgramRoot(_root) }, check);
        beforeSweep?.Invoke();
        var swept = ProgramPackage.Sweep(_root, loader.DirectoriesToKeep(_root, loaded, check));
        return (progress, swept);
    }

    [Fact]
    public void ALaunchsProgressRisesToTheEndWhetherOrNotSomethingInstalls()
    {
        Drop("1.0.0");
        foreach (var progress in new[] { Launch().Progress, Launch().Progress })
        {
            Assert.Equal(progress.Order(), progress);
            Assert.InRange(progress[0], 0.0, 0.99);
            Assert.Equal(1, progress[^1]);
        }
        Assert.Equal(new[] { "1.0.0" }, Installed());
    }

    [Fact]
    public void ALaunchReadsEachInstallOnce()
    {
        Drop("1.0.0");
        // Changed after it was verified: a second reading would refuse
        // it, and the sweep would take it for stale.
        var (_, swept) = Launch(beforeSweep: () => File.WriteAllText(
            Path.Combine(_root, "wikipedia", "1.0.0", "stray.txt"), "stray"));
        Assert.Empty(swept);
    }

    [Fact]
    public void TheLoadingTonesRunFromA3ToA5()
    {
        Assert.Equal(220, LoadingTones.Frequency(LoadingTones.Step(0)));
        Assert.Equal(440, LoadingTones.Frequency(LoadingTones.Step(0.5)), 6);
        // A5 itself is for the finish.
        Assert.Equal(23, LoadingTones.Step(1));
        Assert.Equal(880, LoadingTones.Frequency(24), 6);
    }

    private IEnumerable<string> Installed() =>
        ProgramPackage.Scan(_root, TestSigning.Trust).Installed.Select(i => Path.GetFileName(i.Directory));

    [Fact]
    public void AtStartupATrustedPackageInstallsAndAStrangersIsOnlyLogged()
    {
        Drop("1.0.0");
        Directory.CreateDirectory(Path.Combine(_dir, "other"));
        var stranger = Path.Combine(_folder, "other" + ProgramPackage.Extension);
        TestSigning.Pack(stranger, WikipediaAssembly, "other", "1.0.0", "Other",
            signingKey: TestSigning.StrangerKey);

        Watch().InstallWaiting();

        Assert.Equal(new[] { "1.0.0" }, Installed());
        Assert.False(Directory.Exists(Path.Combine(_root, "other")));
        Assert.Contains(_log, line => line.StartsWith("Program folder: other.lsi ignored:"));
        // Startup is silent: the loader runs what landed.
        Assert.Empty(_reloader.Keys);
    }

    [Fact]
    public void OnlyTheHighestVersionOfAProgramInstalls()
    {
        Drop("1.0.0");
        Drop("1.2.0");
        Drop("1.1.0");

        Watch().InstallWaiting();

        Assert.Equal(new[] { "1.2.0" }, Installed());
    }

    [Fact]
    public void TheSameBitsInstallOnceAndNewBitsAreTheNextGeneration()
    {
        var watch = Watch();
        Drop("1.0.0");
        watch.InstallWaiting();
        // Rewritten with the same bits: the installer finds them.
        File.SetLastWriteTimeUtc(Drop("1.0.0"), DateTime.UtcNow.AddMinutes(1));
        watch.InstallWaiting();
        Assert.Equal(new[] { "1.0.0" }, Installed());

        // Other bits under the same version: a rebuild without a bump.
        var path = Path.Combine(_folder, "wikipedia-1.0.0" + ProgramPackage.Extension);
        TestSigning.Pack(path, WikipediaAssembly, "wikipedia", "1.0.0", "Wick",
            extraFiles: new Dictionary<string, byte[]> { ["notes.txt"] = new byte[] { 1 } });
        watch.InstallWaiting();
        Assert.Equal(new[] { "1.0.0-2", "1.0.0" }, Installed());
    }

    [Fact]
    public void WhileRunningAPackageLandsAfterItHoldsStillAndIsAnnounced()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Home"));
        ui.Spawn("Home");
        var watch = Watch();
        watch.InstallWaiting();
        Drop("1.0.0");

        ui.Until(() =>
        {
            watch.Poll(ui.Shell);
            return _reloader.Keys.Count > 0;
        }, "the reload");

        ui.Expect("Updated Wick");
        Assert.Equal(new[] { "wikipedia" }, _reloader.Keys);
        Assert.Equal(new[] { "1.0.0" }, Installed());
    }

    [Fact]
    public void WhileRunningAnOlderVersionThanTheRunningOneIsSkipped()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Home"));
        ui.Spawn("Home");
        _report.Add(new ProgramRecord("Wick", ProgramSource.Installed, "wikipedia", "2.0.0", null));
        var watch = Watch();
        watch.InstallWaiting();
        Drop("1.0.0");

        ui.Until(() =>
        {
            watch.Poll(ui.Shell);
            return _log.Count > 0;
        }, "the log line");

        Assert.Equal("Program folder: wikipedia-1.0.0.lsi ignored: older than the running 2.0.0", Assert.Single(_log));
        Assert.Empty(Installed());
        Assert.Empty(_reloader.Keys);
    }

    [Fact]
    public void AStrangersPackageMakesNoSound()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Home"));
        ui.Spawn("Home");
        var watch = Watch();
        watch.InstallWaiting();
        Drop("1.0.0", stranger: true);

        ui.Until(() =>
        {
            watch.Poll(ui.Shell);
            return _log.Count > 0;
        }, "the log line");

        ui.ExpectNoSpeech();
        Assert.Empty(Installed());
    }

    [Fact]
    public void AnInstallThatDefersOrRefusesSaysSo()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Home"));
        ui.Spawn("Home");
        var watch = Watch();
        _reloader.Outcome = ReloadOutcome.Deferred;
        Drop("1.0.0");
        ui.Until(() =>
        {
            watch.Poll(ui.Shell);
            return _reloader.Keys.Count > 0;
        }, "the reload");
        ui.Expect("Wick will update when it is closed");

        _reloader.Outcome = ReloadOutcome.Refused;
        Drop("1.1.0");
        ui.Until(() =>
        {
            watch.Poll(ui.Shell);
            return _reloader.Keys.Count > 1;
        }, "the second reload");
        ui.Expect("Wick did not load: a reason");
    }
}
