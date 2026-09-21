using Srui.Core;

namespace Lightspeed.Core;

/// <summary>What activating a search result does. Carried on the
/// result as data so activation needs no per-category dispatch.</summary>
public abstract record SearchAction
{
    public sealed record Spawn(string Program, string? Argument = null) : SearchAction;
    public sealed record OpenPath(string Path) : SearchAction;

    /// <summary>Start something the Windows Start menu lists, by the id
    /// the shell's apps folder knows it under.</summary>
    public sealed record LaunchApp(string AppId) : SearchAction;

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

/// <summary>Identity keys: "path:" plus the path as the provider had
/// it, "program:" plus the program name, or "app:" plus a Start menu
/// entry's id. Keys compare under
/// <see cref="Comparer"/>, case-insensitively, so a file that is
/// recent, frequent, and indexed is one key everywhere and the pool
/// dedupes across providers by construction. The key is never folded:
/// a learned pick is rebuilt from it, and what it opens must be the
/// path the user picked, not a lowercased spelling of it.</summary>
public static class SearchKeys
{
    /// <summary>How keys are compared, everywhere they are.</summary>
    public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

    public static string ForPath(string path) => "path:" + path;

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

    public static string ForApp(string appId) => "app:" + appId;

    public static bool TryGetApp(string key, out string appId)
    {
        if (key.StartsWith("app:", StringComparison.Ordinal))
        {
            appId = key["app:".Length..];
            return true;
        }
        appId = "";
        return false;
    }
}

/// <summary>
/// Lightspeed's additions to SRUI's scoring (<see cref="Fuzzy"/>):
/// providers score a candidate with <see cref="Fuzzy.FuzzyScore"/>,
/// whose tiers decide by match quality first, and add one of these.
/// The category bonuses stay under <see cref="Fuzzy.BonusLimit"/>, so
/// a program, a recent path, or a frequent one can only reorder among
/// matches of the same kind - a program matching mid-word never
/// outranks a folder the query starts. The learned tier sits above
/// the best match SRUI can produce.
/// </summary>
public static class SearchScoring
{
    /// <summary>The user previously picked this for this exact query.
    /// Above any match quality.</summary>
    public const int LearnedTier = 300_000;

    // Category bonuses: small reorderings within a match kind. A
    // program's sits inside the range the recent and frequent ones
    // cover, so a file in use outranks a program matched as well, and
    // below the fuzzy tier's detail limit, so a much better scattered
    // match can outrank a program's poor one. A Start menu program's is
    // lower again: there are hundreds, most never opened from here.
    // The Start menu's documents and links get none.
    public const int ProgramBonus = 700;
    public const int ExternalProgramBonus = 500;
    public const int RecentBonus = 900;
    public const int FrequentBonus = 600;
    public const int MaxFrecencyBonus = 500;
}
