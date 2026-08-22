using Srui;

namespace Lightspeed.Core;

/// <summary>
/// One user-facing setting, declared by a program for the Settings
/// screen to render — name, description, search keywords, and typed
/// accessors bound to the program's own settings document. The kinds
/// are a closed set: the renderer switches over them exhaustively, and
/// a new kind is a change here plus a renderer arm, not something a
/// program invents. Setters return an outcome to announce beyond the
/// widget's own echo ("Device granted 256 frames."), or null when the
/// echo says it all.
///
/// Descriptors are how the screen edits settings of programs that are
/// not running: the factory that produces them (see
/// <see cref="Capability.DeclaresSettings"/>) takes the shell and no
/// instance. Keep the getters cheap — the list renders them live.
/// </summary>
public abstract record SettingDescriptor(string Name, string Description)
{
    /// <summary>Extra search terms beyond the name and description —
    /// the words a user might reach for that the prose does not
    /// contain ("latency" for a buffer size).</summary>
    public IReadOnlyList<string> Keywords { get; init; } = Array.Empty<string>();

    /// <summary>On or off. Activating it in the list flips it in
    /// place; there is no editor dialog to walk into.</summary>
    public sealed record Toggle(
        string Name, string Description,
        Func<bool> Get, Func<bool, string?> Set) : SettingDescriptor(Name, Description);

    /// <summary>One of a fixed set of options, edited in a dialog that
    /// applies on selection change. Options are produced when the
    /// editor opens, not when the descriptor is built, so labels may
    /// depend on live state (a device's sample rate) without the
    /// listing touching that state.</summary>
    public sealed record Choice(
        string Name, string Description,
        Func<IReadOnlyList<string>> Options,
        Func<int> Get, Func<int, string?> Set) : SettingDescriptor(Name, Description);

    /// <summary>A number in a range, edited with a slider that applies
    /// as it moves.</summary>
    public sealed record WholeNumber(
        string Name, string Description, int Min, int Max,
        Func<int> Get, Func<int, string?> Set) : SettingDescriptor(Name, Description);

    /// <summary>Free text, edited in a dialog and applied on save.</summary>
    public sealed record Text(
        string Name, string Description,
        Func<string> Get, Func<string, string?> Set) : SettingDescriptor(Name, Description);

    /// <summary>One folder path — where a program's data, library, or
    /// source lives. Edited in a dialog with a Browse into the folder
    /// picker beside the typed path, applied on save; blank clears
    /// it. What the path must hold is the program's to judge in Set,
    /// which returns what it found, or null.</summary>
    public sealed record Path(
        string Name, string Description,
        Func<string> Get, Func<string, string?> Set) : SettingDescriptor(Name, Description);

    /// <summary>A list of folder paths with add and remove — the shape
    /// of settings that are memberships rather than values, where
    /// changing the list has consequences the program must carry out
    /// (the indexed-folder list queues walks). Add reports whether the
    /// path was accepted — the editor closes its prompt on acceptance
    /// and stays open for correction otherwise — and both verbs return
    /// the announcement to speak. <paramref name="Poll"/>, when
    /// present, runs on a ticker while the editor is open, for lists
    /// that settle in the background (a refused add un-listing
    /// itself).</summary>
    public sealed record PathList(
        string Name, string Description,
        Func<IReadOnlyList<string>> Get,
        Func<string, (bool Accepted, string Message)> Add,
        Func<string, string> Remove,
        Action? Poll = null) : SettingDescriptor(Name, Description);

    /// <summary>Match the query against the name (which outranks all
    /// hidden matches), the keywords, and the description, using the
    /// same fuzzy scoring the list itself would.</summary>
    public int? MatchScore(string query)
    {
        int? best = Score(query, Name) is { } named ? named + 100 : null;
        foreach (var keyword in Keywords)
            best = Best(best, Score(query, keyword));
        return Best(best, Score(query, Description));
    }

    private static int? Score(string query, string target) =>
        ((IListItem)new ListItem(target)).FilterScore(query);

    private static int? Best(int? a, int? b) =>
        a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);
}
