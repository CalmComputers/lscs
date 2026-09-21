using Lightspeed.Core;
using Xunit;

namespace Lightspeed.Tests;

public sealed class RecencyServiceTests
{
    private int _today = 1000;
    private RecencyService NewService(int maxRecent = RecencyService.MaxRecent,
        int maxFrequent = RecencyService.MaxFrequent) =>
        new(() => _today, maxRecent, maxFrequent);

    [Fact]
    public void RecentIsMostRecentFirstAndDedupsToFront()
    {
        var service = NewService();
        service.Touch(@"C:\a.txt", false);
        service.Touch(@"C:\b.txt", false);
        service.Touch(@"C:\A.TXT", false);

        Assert.Equal(new[] { @"C:\A.TXT", @"C:\b.txt" },
            service.RecentPaths.Select(r => r.Path));
    }

    [Fact]
    public void RecentIsCapped()
    {
        var service = NewService(maxRecent: 3);
        for (var i = 0; i < 5; i++)
            service.Touch($@"C:\{i}.txt", false);

        Assert.Equal(new[] { @"C:\4.txt", @"C:\3.txt", @"C:\2.txt" },
            service.RecentPaths.Select(r => r.Path));
    }

    [Fact]
    public void FrecencyCountsUsesAndHalvesEveryHalfLife()
    {
        var service = NewService();
        service.Touch(@"C:\a.txt", false);
        service.Touch(@"C:\a.txt", false);
        service.Touch(@"C:\a.txt", false);
        Assert.Equal(3, service.FrecencyScore(@"C:\a.txt"), 9);

        _today += RecencyService.HalfLifeDays;
        Assert.Equal(1.5, service.FrecencyScore(@"C:\a.txt"), 9);

        // A use adds one to what is left, not to what there once was.
        service.Touch(@"C:\a.txt", false);
        Assert.Equal(2.5, service.FrecencyScore(@"C:\a.txt"), 9);
    }

    [Fact]
    public void DailyUseLevelsOff()
    {
        // The bound the bonus scale relies on: 1 / (1 - 2^(-1/14)).
        var service = NewService();
        for (var day = 0; day < 1000; day++)
        {
            service.Touch(@"C:\a.txt", false);
            _today++;
        }
        _today--;

        var limit = 1 / (1 - Math.Pow(0.5, 1.0 / RecencyService.HalfLifeDays));
        Assert.Equal(limit, service.FrecencyScore(@"C:\a.txt"), 6);
        Assert.InRange(limit, 20, 21);
    }

    [Fact]
    public void AForgottenPathIsNeitherListedNorRestored()
    {
        var service = NewService();
        service.Touch(@"C:\a.txt", false);
        _today += 60;

        Assert.True(service.FrecencyScore(@"C:\a.txt") < RecencyService.Forgotten);
        Assert.Empty(service.FrequentPaths());
        var restored = RecencyService.FromSettings(service.ToSettings(), () => _today);
        Assert.Equal(0, restored.FrecencyScore(@"C:\a.txt"));
        // It is still the most recent thing opened.
        Assert.Equal(@"C:\a.txt", Assert.Single(restored.RecentPaths).Path);
    }

    [Fact]
    public void LaunchesAreScoredApartFromPathsAndNeverListedAsRecent()
    {
        var service = NewService();
        service.TouchLaunch("program:Editor");
        service.TouchLaunch("PROGRAM:editor");

        Assert.Equal(2, service.LaunchScore("program:Editor"), 9);
        Assert.Equal(0, service.LaunchScore("app:Chrome"));
        Assert.Empty(service.RecentPaths);
        Assert.Empty(service.FrequentPaths());

        var restored = RecencyService.FromSettings(service.ToSettings(), () => _today);
        Assert.Equal(2, restored.LaunchScore("program:Editor"), 9);
    }

    [Fact]
    public void AUseCountFromBeforeScoresDecayedIsReadAsAScore()
    {
        var settings = new RecencySettings
        {
            Frequent =
            {
                new FrequentEntry { Path = @"C:\a.txt", Count = 3, LastDay = _today },
                new FrequentEntry { Path = @"C:\daily.txt", Count = 400, LastDay = _today },
            },
        };

        var restored = RecencyService.FromSettings(settings, () => _today);

        Assert.Equal(3, restored.FrecencyScore(@"C:\a.txt"), 9);
        // No more than daily use could have earned under the new rule.
        Assert.Equal(20, restored.FrecencyScore(@"C:\daily.txt"), 9);
    }

    [Fact]
    public void UntouchedPathScoresZero()
    {
        Assert.Equal(0, NewService().FrecencyScore(@"C:\nowhere.txt"));
    }

    [Fact]
    public void FrequentPathsOrdersByScore()
    {
        var service = NewService();
        service.Touch(@"C:\often.txt", false);
        service.Touch(@"C:\often.txt", false);
        service.Touch(@"C:\often.txt", false);
        service.Touch(@"C:\once.txt", false);

        var paths = service.FrequentPaths();
        Assert.Equal(@"C:\often.txt", paths[0].Path);
        Assert.Equal(3, paths[0].Score);
        Assert.Equal(@"C:\once.txt", paths[1].Path);
    }

    [Fact]
    public void FullMapRejectsNewcomerWhileEverythingIsActive()
    {
        var service = NewService(maxFrequent: 2);
        service.Touch(@"C:\a.txt", false);
        service.Touch(@"C:\b.txt", false);
        service.Touch(@"C:\new.txt", false);

        Assert.Equal(0, service.FrecencyScore(@"C:\new.txt"));
        Assert.Equal(1, service.FrecencyScore(@"C:\a.txt"));
        // The rejected newcomer still made the recent list.
        Assert.Equal(@"C:\new.txt", service.RecentPaths[0].Path);
    }

    [Fact]
    public void FullMapEvictsADecayedEntryForANewcomer()
    {
        var service = NewService(maxFrequent: 2);
        service.Touch(@"C:\stale.txt", false);
        _today += 10;
        service.Touch(@"C:\fresh.txt", false);
        service.Touch(@"C:\fresh.txt", false);
        service.Touch(@"C:\new.txt", false);

        Assert.Equal(1, service.FrecencyScore(@"C:\new.txt"), 9);
        Assert.Equal(0, service.FrecencyScore(@"C:\stale.txt"));
        Assert.Equal(2, service.FrecencyScore(@"C:\fresh.txt"), 9);
    }

    [Fact]
    public void TouchIsCaseInsensitiveForFrecency()
    {
        var service = NewService();
        service.Touch(@"C:\a.txt", false);
        service.Touch(@"C:\A.TXT", false);
        Assert.Equal(2, service.FrecencyScore(@"C:\a.txt"));
    }

    [Fact]
    public void SettingsRoundTripPreservesState()
    {
        var service = NewService();
        service.Touch(@"C:\docs", true);
        service.Touch(@"C:\a.txt", false);
        service.Touch(@"C:\a.txt", false);

        var restored = RecencyService.FromSettings(service.ToSettings(), () => _today);

        Assert.Equal(service.RecentPaths, restored.RecentPaths);
        Assert.Equal(2, restored.FrecencyScore(@"C:\a.txt"));
        Assert.Equal(1, restored.FrecencyScore(@"C:\docs"));
        Assert.True(restored.RecentPaths[1].IsDirectory);
    }

    [Fact]
    public void SettingsSurviveTheStore()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(dir);
            var service = NewService();
            service.Touch(@"C:\a.txt", false);
            Assert.True(store.Save("recency", service.ToSettings(), RecencyJsonContext.Default.RecencySettings));

            var restored = RecencyService.FromSettings(
                store.Load("recency", RecencyJsonContext.Default.RecencySettings), () => _today);
            Assert.Equal(1, restored.FrecencyScore(@"C:\a.txt"));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
