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
    public void FrecencyCountsUsesAndDecaysByDay()
    {
        var service = NewService();
        service.Touch(@"C:\a.txt", false);
        service.Touch(@"C:\a.txt", false);
        service.Touch(@"C:\a.txt", false);
        Assert.Equal(3, service.FrecencyScore(@"C:\a.txt"));

        _today += 2;
        Assert.Equal(1, service.FrecencyScore(@"C:\a.txt"));
    }

    [Fact]
    public void DecayIsCapped()
    {
        var service = NewService();
        service.Touch(@"C:\a.txt", false);
        _today += 400;
        Assert.Equal(1 - RecencyService.MaxDecay, service.FrecencyScore(@"C:\a.txt"));
    }

    [Fact]
    public void UntouchedPathScoresZero()
    {
        Assert.Equal(0, NewService().FrecencyScore(@"C:\nowhere.txt"));
    }

    [Fact]
    public void FrequentPathsOrdersByScoreThenCount()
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

        Assert.Equal(1, service.FrecencyScore(@"C:\new.txt"));
        Assert.Equal(0, service.FrecencyScore(@"C:\stale.txt"));
        Assert.Equal(2, service.FrecencyScore(@"C:\fresh.txt"));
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
