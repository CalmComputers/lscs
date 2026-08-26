using System.Text.Json.Serialization;
using Srui;

namespace Lightspeed.Core;

/// <summary>
/// User key bindings over the commands' code defaults, keyed by
/// command identity (scope, owner, name). An override is the whole
/// combo list - several combos multibind, an empty list is an
/// explicit unbinding - plus the subset the user wants system-wide,
/// and removing the override restores the code default. Overrides
/// apply as commands are added to any attached CommandSet and re-apply
/// to every live set when a binding changes, so a rebind lands in all
/// running instances at once. Persists immediately (the "bindings"
/// settings document).
/// </summary>
public sealed class CommandBindings
{
    private sealed record Override(List<KeyCombo> Combos, List<KeyCombo> System);

    private readonly SettingsService _settings;
    private readonly Dictionary<CommandIdentity, Override> _overrides = new();
    private readonly List<WeakReference<CommandSet>> _attached = new();

    /// <summary>Advances on every change - the shell's hotkey table
    /// polls it.</summary>
    public long Version { get; private set; }

    public CommandBindings(SettingsService settings)
    {
        _settings = settings;
        foreach (var entry in settings.Get("bindings", BindingJsonContext.Default.BindingSettings).Entries)
        {
            var combos = new List<KeyCombo>();
            foreach (var text in entry.Combos)
                if (KeyCombo.TryParseConfig(text, out var combo) && !combos.Contains(combo))
                    combos.Add(combo);
            // A system combo is a binding too; a stray entry naming one
            // the combo list lacks is folded in rather than dropped.
            var system = new List<KeyCombo>();
            foreach (var text in entry.System)
                if (KeyCombo.TryParseConfig(text, out var combo) && !system.Contains(combo))
                {
                    system.Add(combo);
                    if (!combos.Contains(combo))
                        combos.Add(combo);
                }
            var scope = entry.Global ? CommandScope.Global : CommandScope.Local;
            _overrides[new CommandIdentity(scope, entry.Owner, entry.Command)] = new(combos, system);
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
        if (_overrides.TryGetValue(command.Identity, out var entry))
        {
            command.Bindings = entry.Combos.ToArray();
            command.SystemBindings = entry.System.ToArray();
        }
    }

    /// <summary>Replace the command's combo list everywhere, and which
    /// of them are system-wide. An empty list unbinds; adding and
    /// removing single combos is list surgery on the current state at
    /// the caller. A system combo not in the list is added to it.</summary>
    public void SetOverride(
        CommandIdentity identity, IReadOnlyList<KeyCombo> combos,
        IReadOnlyList<KeyCombo>? system = null)
    {
        var all = combos.Distinct().ToList();
        var sys = (system ?? Array.Empty<KeyCombo>()).Distinct().ToList();
        foreach (var combo in sys)
            if (!all.Contains(combo))
                all.Add(combo);
        _overrides[identity] = new(all, sys);
        Reapply(identity, live =>
        {
            live.Bindings = all.ToArray();
            live.SystemBindings = sys.ToArray();
        });
        Version++;
        SyncDocument();
    }

    /// <summary>Drop the override: the code default returns.</summary>
    public void RemoveOverride(CommandIdentity identity)
    {
        if (!_overrides.Remove(identity))
            return;
        Reapply(identity, live => live.ResetBindingsToDefault());
        Version++;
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
                Combos = pair.Value.Combos.Select(combo => combo.ToConfigString()).ToList(),
                System = pair.Value.System.Select(combo => combo.ToConfigString()).ToList(),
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

    /// <summary>The combos in <see cref="Combos"/> that are also
    /// registered with the OS.</summary>
    public List<string> System { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(BindingSettings))]
public sealed partial class BindingJsonContext : JsonSerializerContext
{
}
