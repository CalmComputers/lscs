namespace Lightspeed.Core;

/// <summary>What activating a search result does. Carried on the
/// result as data so activation needs no per-category dispatch.</summary>
public abstract record SearchAction
{
    public sealed record Spawn(string Program, string? Argument = null) : SearchAction;
    public sealed record OpenPath(string Path) : SearchAction;

    /// <summary>Install a program the server publishes, where the user
    /// stands. The listing entry rides along: it is a Core type, so a
    /// provider may carry it (see CLAUDE.md 4.7).</summary>
    public sealed record Install(FeedProgram Program) : SearchAction;
}

/// <summary>One search result: a stable identity key (results with the
/// same key are the same thing, whichever provider surfaced them), a
/// display title, a spoken category, a precomputed score, and the
/// activation. A null action is announce-only - a learned pick whose
/// target no longer exists.</summary>
public sealed record SearchResult(
    string Key, string Title, string Category, int Score, SearchAction? Action);

/// <summary>Identity keys: "path:" plus the lowercased path, or
/// "program:" plus the exact program name. A file that is recent,
/// frequent, and indexed carries one key everywhere, so the pool
/// dedupes across providers by construction.</summary>
public static class SearchKeys
{
    public static string ForPath(string path) => "path:" + path.ToLowerInvariant();

    public static string ForProgram(string name) => "program:" + name;

    public static bool TryGetPath(string key, out string path)
    {
        if (key.StartsWith("path:", StringComparison.Ordinal))
        {
            path = key["path:".Length..];
            return true;
        }
        path = "";
        return false;
    }

    public static bool TryGetProgram(string key, out string name)
    {
        if (key.StartsWith("program:", StringComparison.Ordinal))
        {
            name = key["program:".Length..];
            return true;
        }
        name = "";
        return false;
    }
}

/// <summary>
/// Scoring. One rule matters: match quality dominates. Tiers are far
/// apart, bonuses are small, so a substring match always outranks a
/// fuzzy one and history can only reorder within a tier - never
/// promote a bad match above a good one.
/// </summary>
public static class SearchScoring
{
    /// <summary>The user previously picked this for this exact query.</summary>
    public const int LearnedTier = 300_000;

    /// <summary>The query appears contiguously in the candidate.</summary>
    public const int SubstringTier = 200_000;

    /// <summary>The query's characters appear in order (a typo-tolerant
    /// subsequence), but not contiguously.</summary>
    public const int FuzzyTier = 100_000;

    // Category bonuses: small reorderings within a tier.
    public const int ProgramBonus = 1_500;
    public const int RecentBonus = 900;
    public const int FrequentBonus = 600;
    public const int MaxFrecencyBonus = 500;

    /// <summary>Scores a candidate against a query: a tier plus small
    /// position and word-boundary bonuses. Null is no match; an empty
    /// query matches everything at zero, which is how an unfiltered
    /// list (the Settings screen) lists everything.</summary>
    public static int? MatchScore(string query, string candidate)
    {
        if (query.Length == 0)
            return 0;

        var at = candidate.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (at >= 0)
        {
            var positionBonus = Math.Max(0, 100 - 5 * at);
            return SubstringTier + positionBonus + (IsWordStart(candidate, at) ? 30 : 0);
        }

        return FuzzyScore(query, candidate);
    }

    /// <summary>Subsequence match: every query character in order,
    /// case-insensitively, scored for consecutive runs and word
    /// starts. Null when the query is not a subsequence.</summary>
    private static int? FuzzyScore(string query, string candidate)
    {
        var bonus = 0;
        var qi = 0;
        var previousHit = -2;
        for (var ci = 0; ci < candidate.Length && qi < query.Length; ci++)
        {
            if (char.ToLowerInvariant(candidate[ci]) != char.ToLowerInvariant(query[qi]))
                continue;
            if (ci == previousHit + 1)
                bonus += 5;
            if (IsWordStart(candidate, ci))
                bonus += 10;
            previousHit = ci;
            qi++;
        }
        return qi == query.Length ? FuzzyTier + bonus : null;
    }

    private static bool IsWordStart(string text, int index) =>
        index == 0 || text[index - 1] is ' ' or '.' or '-' or '_' or '\\' or '/';
}
