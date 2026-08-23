using Lightspeed.Core;
using Srui.Core;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Match quality itself is SRUI's (<see cref="Fuzzy"/>, tested
/// there). What is Lightspeed's is that its bonuses fit inside SRUI's
/// rules, and what the user sees when they do.</summary>
public sealed class SearchScoringTests
{
    [Fact]
    public void CategoryBonusesReorderOnlyWithinAMatchKind()
    {
        Assert.True(SearchScoring.ProgramBonus < Fuzzy.BonusLimit);
        Assert.True(SearchScoring.RecentBonus < Fuzzy.BonusLimit);
        Assert.True(SearchScoring.FrequentBonus + SearchScoring.MaxFrecencyBonus
            < Fuzzy.BonusLimit);
    }

    [Fact]
    public void TheLearnedTierSitsAboveAnyMatch()
    {
        Assert.True(SearchScoring.LearnedTier
            > Fuzzy.SubstringTier + Fuzzy.PrefixBonus + Fuzzy.DetailLimit + Fuzzy.BonusLimit);
    }

    [Fact]
    public void AFolderTheQueryStartsOutranksAProgramMatchingMidWord()
    {
        // "c": the recent root C:\ begins with it; Wick merely contains
        // it. The program bonus must not decide that.
        var recency = new RecencyService(() => 1);
        recency.Touch(@"C:\", true);
        var wick = new ProgramDefinition { Name = "Wick", Build = _ => { } };
        using var session = new SearchSession(new ISearchProvider[]
        {
            new ProgramProvider(new[] { wick }),
            new RecentProvider(recency),
        });

        session.SetQuery("c");
        Assert.Equal(new[] { @"C:\", "Wick" }, session.Results.Select(r => r.Title));

        // A program the query starts keeps its bonus over a folder it
        // also starts.
        recency.Touch(@"C:\work", true);
        session.SetQuery("w");
        Assert.Equal(new[] { "Wick", "work" }, session.Results.Select(r => r.Title));
    }
}
