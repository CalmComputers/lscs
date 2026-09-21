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

        // Matched equally well, the folder just used comes first: a
        // program's bonus sits inside the range recency covers.
        recency.Touch(@"C:\work", true);
        session.SetQuery("w");
        Assert.Equal(new[] { "work", "Wick" }, session.Results.Select(r => r.Title));
    }

    [Fact]
    public void AProgramOutranksAStartMenuOneAndBothYieldToAFileInUse()
    {
        Assert.True(SearchScoring.ExternalProgramBonus < SearchScoring.ProgramBonus);
        Assert.True(SearchScoring.ProgramBonus < SearchScoring.RecentBonus);
        // A scattered match's detail can outweigh the bonus, so a file
        // matched much better than a program is not held under it.
        Assert.True(SearchScoring.ProgramBonus < Fuzzy.DetailLimit);
    }
}
