using System.Text.Json.Serialization;
using Srui;

namespace Lightspeed.Core;

/// <summary>
/// User key bindings over the commands' code defaults, keyed by
/// command identity (scope, owner, name). An override is the whole
/// combo list - several combos multibind, an empty list is an
/// explicit unbinding - and removing the override restores the code
/// default. Overrides apply as commands are added to any attached
/// CommandSet and re-apply to every live set when a binding changes,
/// so a rebind lands in all running instances at once. Persists
/// immediately (the "bindings" settings document).
/// </summary>
public sealed class CommandBindings
{
    private readonly SettingsService _settings;
    private readonly Dictionary<CommandIdentity, List<KeyCombo>> _overrides = new();
    private readonly List<WeakReference<CommandSet>> _attached = new();

    public CommandBindings(SettingsService settings)
    {
        _settings = settings;
        foreach (var entry in settings.Get("bindings", BindingJsonContext.Default.BindingSettings).Entries)
        {
            var combos = new List<KeyCombo>();
            foreach (var text in entry.Combos)
                if (KeyCombo.TryParseConfig(text, out var combo) && !combos.Contains(combo))
                    combos.Add(combo);
            var scope = entry.Global ? CommandScope.Global : CommandScope.Local;
            _overrides[new CommandIdentity(scope, entry.Owner, entry.Command)] = combos;
        }
    }

    /// <summary>Whether the command's bindings are user-overridden
    /// (bound elsewhere or explicitly unbound).</summary>
    public bool HasOverride(CommandIdentity identity) => _overrides.ContainsKey(identity);

    internal void Attach(CommandSet set)
    {
        _attached.Add(new WeakReference<CommandSet>(set));
        if (_attached.Count % 32 == 0)
            _attached.RemoveAll(reference => !reference.TryGetTarget(out _));
    }

    internal void ApplyTo(Command command)
    {
        if (_overrides.TryGetValue(command.Identity, out var combos))
            command.Bindings = combos.ToArray();
    }

    /// <summary>Replace the command's combo list everywhere. An empty
    /// list unbinds; adding and removing single combos is list surgery
    /// on the current state at the caller.</summary>
    public void SetOverride(CommandIdentity identity, IReadOnlyList<KeyCombo> combos)
    {
        _overrides[identity] = combos.Distinct().ToList();
        Reapply(identity, live => live.Bindings = combos.Distinct().ToArray());
        SyncDocument();
    }

    /// <summary>Drop the override: the code default returns.</summary>
    public void RemoveOverride(CommandIdentity identity)
    {
        if (!_overrides.Remove(identity))
            return;
        Reapply(identity, live => live.ResetBindingsToDefault());
        SyncDocument();
    }

    private void Reapply(CommandIdentity identity, Action<Command> apply)
    {
        foreach (var reference in _attached)
        {
            if (!reference.TryGetTarget(out var set))
                continue;
            foreach (var live in set.Commands)
                if (live.Identity == identity)
                    apply(live);
        }
    }

    /// <summary>Rebuild the shared bindings document from the live
    /// override map; the settings layer persists it from there.</summary>
    private void SyncDocument()
    {
        var document = _settings.Get("bindings", BindingJsonContext.Default.BindingSettings);
        document.Entries = _overrides
            .OrderBy(pair => pair.Key.Owner, StringComparer.Ordinal)
            .ThenBy(pair => pair.Key.Name, StringComparer.Ordinal)
            .Select(pair => new BindingEntry
            {
                Owner = pair.Key.Owner,
                Command = pair.Key.Name,
                Global = pair.Key.Scope == CommandScope.Global,
                Combos = pair.Value.Select(combo => combo.ToConfigString()).ToList(),
            })
            .ToList();
    }
}

/// <summary>The persisted shape of the overrides - the whole combo
/// list per command identity; an empty list is an explicit unbinding.</summary>
public sealed class BindingSettings
{
    public List<BindingEntry> Entries { get; set; } = new();
}

public sealed class BindingEntry
{
    public string Owner { get; set; } = "";
    public string Command { get; set; } = "";
    public bool Global { get; set; }
    public List<string> Combos { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(BindingSettings))]
public sealed partial class BindingJsonContext : JsonSerializerContext
{
}
