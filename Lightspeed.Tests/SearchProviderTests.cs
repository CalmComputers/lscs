using Lightspeed.Core;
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
    public void ProgramsBrowseOnEmptyQueryAndHideInvisibleOnes()
    {
        var provider = new ProgramProvider(new[]
        {
            Program("Editor"),
            Program("Home", userVisible: false),
        });

        Assert.Equal("Editor", Assert.Single(provider.Search("")).Title);
    }

    [Fact]
    public void ProgramsMatchByName()
    {
        var provider = new ProgramProvider(new[] { Program("Editor"), Program("Player") });
        var results = provider.Search("edi").ToList();

        var result = Assert.Single(results);
        Assert.Equal("program", result.Category);
        Assert.Equal(new SearchAction.Spawn("Editor"), result.Action);
        Assert.True(result.Score > SearchScoring.SubstringTier);
    }

    [Fact]
    public void RecentsBrowseNewestFirstWithinTheLimit()
    {
        var recency = new RecencyService(() => 1);
        recency.Touch(@"C:\old.txt", false);
        recency.Touch(@"C:\docs", true);
        var provider = new RecentProvider(recency, browseLimit: 1);

        var result = Assert.Single(provider.Search(""));
        Assert.Equal("docs", result.Title);
        Assert.Equal("recent folder", result.Category);
    }

    [Fact]
    public void RecentsMatchByDisplayNameBeyondTheBrowseLimit()
    {
        var recency = new RecencyService(() => 1);
        recency.Touch(@"C:\wanted.txt", false);
        recency.Touch(@"C:\other.txt", false);
        var provider = new RecentProvider(recency, browseLimit: 1);

        var result = Assert.Single(provider.Search("wanted"));
        Assert.Equal("wanted.txt", result.Title);
    }

    [Fact]
    public void FrequentsScoreByFrecencyAndSkipBrowsing()
    {
        var recency = new RecencyService(() => 1);
        recency.Touch(@"C:\a.txt", false);
        recency.Touch(@"C:\a.txt", false);
        recency.Touch(@"C:\b.txt", false);
        var provider = new FrequentProvider(recency);

        Assert.Empty(provider.Search(""));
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
}
