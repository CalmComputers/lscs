using Lightspeed.Core;
using Srui.Core;
using Xunit;

namespace Lightspeed.Tests;

public sealed class SearchProviderTests
{
    private static ProgramDefinition Program(string name, bool userVisible = true) => new()
    {
        Name = name,
        UserVisible = userVisible,
        Build = _ => { },
    };

    [Fact]
    public void ProgramsHideInvisibleOnes()
    {
        var provider = new ProgramProvider(new[]
        {
            Program("Editor"),
            Program("Home", userVisible: false),
        });

        Assert.Equal("Editor", Assert.Single(provider.Search("e")).Title);
    }

    [Fact]
    public void ProgramsMatchByName()
    {
        var provider = new ProgramProvider(new[] { Program("Editor"), Program("Player") });
        var results = provider.Search("edi").ToList();

        var result = Assert.Single(results);
        Assert.Equal("program", result.Category);
        Assert.Equal(new SearchAction.Spawn("Editor"), result.Action);
        Assert.True(result.Score > Fuzzy.SubstringTier);
    }

    [Fact]
    public void RecentsMatchByDisplayNameNewestFirst()
    {
        var recency = new RecencyService(() => 1);
        recency.Touch(@"C:\old.txt", false);
        recency.Touch(@"C:\docs", true);
        recency.Touch(@"C:\new.txt", false);
        var provider = new RecentProvider(recency);

        var results = provider.Search("txt").ToList();
        Assert.Equal(new[] { "new.txt", "old.txt" }, results.Select(r => r.Title));
        Assert.Equal("recent file", results[0].Category);
        Assert.Equal("docs", Assert.Single(provider.Search("docs")).Title);
        Assert.Equal("recent folder", Assert.Single(provider.Search("docs")).Category);
    }

    [Fact]
    public void FrequentsScoreByFrecency()
    {
        var recency = new RecencyService(() => 1);
        recency.Touch(@"C:\a.txt", false);
        recency.Touch(@"C:\a.txt", false);
        recency.Touch(@"C:\b.txt", false);
        var provider = new FrequentProvider(recency);

        var results = provider.Search("txt").ToList();
        Assert.Equal(2, results.Count);
        var a = results.First(r => r.Title == "a.txt");
        var b = results.First(r => r.Title == "b.txt");
        Assert.True(a.Score > b.Score);
    }

    [Fact]
    public void LearnedPicksSurfaceAboveEverythingForTheirQuery()
    {
        var learned = new LearnedChoices(() => 1);
        learned.Learn("no", new SearchResult(
            SearchKeys.ForProgram("Notes"), "Notes", "program", 1,
            new SearchAction.Spawn("Notes")));
        var provider = new LearnedProvider(learned, new[] { Program("Notes") });

        var result = Assert.Single(provider.Search("no"));
        Assert.True(result.Score >= SearchScoring.LearnedTier);
        Assert.Equal(new SearchAction.Spawn("Notes"), result.Action);
        Assert.Empty(provider.Search("other"));
    }

    [Fact]
    public void LearnedPathsOpenWithTheCasingTheyWerePickedIn()
    {
        var learned = new LearnedChoices(() => 1);
        learned.Learn("ev", new SearchResult(
            SearchKeys.ForPath(@"C:\Users\Rory\Everything [_EcvAbOwpug].opus"),
            "Everything [_EcvAbOwpug].opus", "recent file", 1,
            new SearchAction.OpenPath(@"C:\Users\Rory\Everything [_EcvAbOwpug].opus")));
        var provider = new LearnedProvider(
            learned, Array.Empty<ProgramDefinition>(), pathExists: _ => true);

        var result = Assert.Single(provider.Search("ev"));
        Assert.Equal(
            new SearchAction.OpenPath(@"C:\Users\Rory\Everything [_EcvAbOwpug].opus"),
            result.Action);
    }

    [Fact]
    public void LearnedPathsGoneFromDiskBecomeUnavailable()
    {
        var learned = new LearnedChoices(() => 1);
        learned.Learn("n", new SearchResult(
            SearchKeys.ForPath(@"C:\gone.txt"), "gone.txt", "recent file", 1,
            new SearchAction.OpenPath(@"C:\gone.txt")));
        var provider = new LearnedProvider(
            learned, Array.Empty<ProgramDefinition>(), pathExists: _ => false);

        var result = Assert.Single(provider.Search("n"));
        Assert.Null(result.Action);
        Assert.Equal("unavailable", result.Category);
    }

    [Fact]
    public void ALearnedRemotePathIsPresumedAvailable()
    {
        // No network call per keystroke: the open says so if it is gone.
        var learned = new LearnedChoices(() => 1);
        learned.Learn("n", new SearchResult(
            SearchKeys.ForPath("nas:/notes.txt"), "notes.txt", "recent file", 1,
            new SearchAction.OpenPath("nas:/notes.txt")));
        var provider = new LearnedProvider(
            learned, Array.Empty<ProgramDefinition>(), pathExists: _ => false);

        var result = Assert.Single(provider.Search("n"));
        Assert.Equal(new SearchAction.OpenPath("nas:/notes.txt"), result.Action);
        Assert.Equal("recent file", result.Category);
    }
}
