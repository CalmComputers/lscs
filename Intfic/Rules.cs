using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>What happens to a line a trigger matched.</summary>
internal enum Showing { Spoken, Silent, Hidden, Replaced }

/// <summary>A command typed that is something else sent: one command
/// a line of <see cref="Send"/>, with %1 to %9 what the pattern
/// captured.</summary>
internal sealed record Alias
{
    public string Pattern { get; init; } = "";
    public bool Regex { get; init; }
    public string Send { get; init; } = "";
}

/// <summary>A line from the world that is acted on: shown as it is,
/// kept unspoken, hidden, or replaced; filed under a buffer; a sound
/// played; commands sent. %1 to %9 in any of the texts are what the
/// pattern captured.</summary>
internal sealed record Trigger
{
    public string Pattern { get; init; } = "";
    public bool Regex { get; init; }
    public Showing Show { get; init; }
    public string Replacement { get; init; } = "";
    public string Send { get; init; } = "";
    /// <summary>A file, absolute or inside the world's sound folder.</summary>
    public string Sound { get; init; } = "";
    public string Buffer { get; init; } = "";
}

/// <summary>A set of aliases and triggers: a world's, a story's, or
/// the one for every world. Compared by content, so a world file
/// holding one still compares as a value.</summary>
internal sealed record RuleSet
{
    public List<Alias> Aliases { get; init; } = [];
    public List<Trigger> Triggers { get; init; } = [];

    [JsonIgnore]
    public bool IsEmpty => Aliases.Count == 0 && Triggers.Count == 0;

    /// <summary>A set as read from a file: nothing missing where a
    /// hand-edited file left a null.</summary>
    public static RuleSet Normal(RuleSet? set) => new()
    {
        Aliases = [.. (set?.Aliases ?? []).Where(a => a is not null).Select(a => a with
            { Pattern = a.Pattern ?? "", Send = a.Send ?? "" })],
        Triggers = [.. (set?.Triggers ?? []).Where(t => t is not null).Select(t => t with
            { Pattern = t.Pattern ?? "", Replacement = t.Replacement ?? "", Send = t.Send ?? "", Sound = t.Sound ?? "", Buffer = t.Buffer ?? "" })],
    };

    public bool Equals(RuleSet? other) =>
        other is not null && Aliases.SequenceEqual(other.Aliases) && Triggers.SequenceEqual(other.Triggers);

    public override int GetHashCode() => HashCode.Combine(Aliases.Count, Triggers.Count);
}

/// <summary>Patterns as written: a wildcard pattern, where * is any
/// text and the pattern is the whole line, case ignored; or a .NET
/// regular expression, found anywhere in the line, as written.</summary>
internal static class Patterns
{
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(50);

    /// <summary>The pattern compiled, or null with why when it is not
    /// a pattern at all.</summary>
    public static Regex? Compile(string pattern, bool regex, out string? error)
    {
        error = null;
        if (pattern.Length == 0) { error = "Enter a pattern."; return null; }
        if (!regex)
        {
            var parts = pattern.Split('*').Select(System.Text.RegularExpressions.Regex.Escape);
            return new Regex("^" + string.Join("(.*?)", parts) + "$",
                RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, Budget);
        }
        try { return new Regex(pattern, RegexOptions.CultureInvariant, Budget); }
        catch (ArgumentException e) { error = $"Not a regular expression: {e.Message}"; return null; }
    }

    /// <summary>The match, or null; a pattern that takes too long on
    /// a line has not matched it.</summary>
    public static Match? Find(Regex regex, string text)
    {
        try { return regex.Match(text) is { Success: true } m ? m : null; }
        catch (RegexMatchTimeoutException) { return null; }
    }

    /// <summary>A template with %0 (the whole match) and %1 to %9 (the
    /// captures) filled in; %% is a percent sign.</summary>
    public static string Expand(string template, Match match)
    {
        var result = new StringBuilder(template.Length);
        for (var i = 0; i < template.Length; i++)
        {
            if (template[i] == '%' && i + 1 < template.Length)
            {
                var next = template[i + 1];
                if (next == '%') { result.Append('%'); i++; continue; }
                if (next is >= '0' and <= '9')
                {
                    var group = match.Groups[next - '0'];
                    if (group.Success) result.Append(group.Value);
                    i++;
                    continue;
                }
            }
            result.Append(template[i]);
        }
        return result.ToString();
    }

    /// <summary>One command a line, blank lines skipped.</summary>
    public static IEnumerable<string> Commands(string send) =>
        send.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>The rules in force: the world's, then the ones for every
/// world, compiled once each time either changes. The world's come
/// first, so where both match, the world's wins.</summary>
internal sealed class RuleEngine
{
    private List<(Alias Alias, Regex Regex)> _aliases = [];
    private List<(Trigger Trigger, Regex Regex)> _triggers = [];

    public void Use(RuleSet world, RuleSet everywhere)
    {
        _aliases = [.. Compiled(world.Aliases.Concat(everywhere.Aliases), a => (a.Pattern, a.Regex))];
        _triggers = [.. Compiled(world.Triggers.Concat(everywhere.Triggers), t => (t.Pattern, t.Regex))];
    }

    private static IEnumerable<(T, Regex)> Compiled<T>(IEnumerable<T> rules, Func<T, (string Pattern, bool Regex)> pattern)
    {
        foreach (var rule in rules)
        {
            var (text, regex) = pattern(rule);
            if (Patterns.Compile(text, regex, out _) is { } compiled) yield return (rule, compiled);
        }
    }

    /// <summary>The commands a typed line becomes, or null when no
    /// alias matches it.</summary>
    public List<string>? Expand(string line)
    {
        foreach (var (alias, regex) in _aliases)
            if (Patterns.Find(regex, line) is { } match)
                return [.. Patterns.Commands(Patterns.Expand(alias.Send, match))];
        return null;
    }

    /// <summary>The first trigger matching a line, and its match.</summary>
    public (Trigger Trigger, Match Match)? Match(string line)
    {
        foreach (var (trigger, regex) in _triggers)
            if (Patterns.Find(regex, line) is { } match)
                return (trigger, match);
        return null;
    }
}
