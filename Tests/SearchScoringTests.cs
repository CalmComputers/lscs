using Lightspeed.Core;
using Xunit;

namespace Lightspeed.Tests;

public sealed class SearchScoringTests
{
    [Fact]
    public void EmptyQueryMatchesEverythingAtZero()
    {
        Assert.Equal(0, SearchScoring.MatchScore("", "anything"));
    }

    [Fact]
    public void SubstringAlwaysBeatsFuzzy()
    {
        // "med" in "media player" vs a heavily-bonused subsequence.
        var substring = SearchScoring.MatchScore("med", "media player")!.Value;
        var fuzzy = SearchScoring.MatchScore("mdp", "media player")!.Value;
        Assert.True(substring > fuzzy + SearchScoring.ProgramBonus + SearchScoring.MaxFrecencyBonus);
        Assert.True(fuzzy >= SearchScoring.FuzzyTier);
    }

    [Fact]
    public void EarlierSubstringsScoreHigher()
    {
        var early = SearchScoring.MatchScore("log", "log-viewer.txt")!.Value;
        var late = SearchScoring.MatchScore("log", "viewer-of-log.txt")!.Value;
        Assert.True(early > late);
    }

    [Fact]
    public void WordStartsScoreHigherThanMidWord()
    {
        var boundary = SearchScoring.MatchScore("play", "media player")!.Value;
        var midWord = SearchScoring.MatchScore("play", "displayer")!.Value;
        Assert.True(boundary > midWord);
    }

    [Fact]
    public void OutOfOrderCharactersDoNotMatch()
    {
        Assert.Null(SearchScoring.MatchScore("ba", "abc"));
        Assert.Null(SearchScoring.MatchScore("xyz", "editor"));
    }

    [Fact]
    public void MatchingIsCaseInsensitive()
    {
        Assert.NotNull(SearchScoring.MatchScore("EDIT", "editor"));
        Assert.NotNull(SearchScoring.MatchScore("mp", "Media Player"));
    }

    [Fact]
    public void HistoryBonusesCannotPromoteAcrossTiers()
    {
        var worstSubstring = SearchScoring.SubstringTier;
        var bestFuzzyWithEverything = SearchScoring.FuzzyTier + 5_000
            + SearchScoring.ProgramBonus + SearchScoring.MaxFrecencyBonus;
        Assert.True(worstSubstring > bestFuzzyWithEverything);
        Assert.True(SearchScoring.LearnedTier > SearchScoring.SubstringTier + 10_000);
    }
}
