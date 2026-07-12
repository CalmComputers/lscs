using System.Text.Json.Serialization;
using Srui;

namespace Lightspeed.Core;

/// <summary>
/// User key bindings over the commands' code defaults. Commands are
/// keyed by name — a rebound "Find" is "Find" everywhere — and an
/// override is either a combo or an explicit unbinding; removing the
/// override restores the code default. Overrides apply as commands are
/// added to any attached CommandSet and re-apply to every live set
/// when a binding changes, so a rebind lands in all running instances
/// at once. Persists immediately (the "bindings" settings document).
/// </summary>
public sealed class CommandBindings
{
    private readonly SettingsService _settings;
    private readonly Dictionary<string, KeyCombo?> _overrides = new(StringComparer.Ordinal);
    private readonly List<WeakReference<CommandSet>> _attached = new();

    public CommandBindings(SettingsService settings)
    {
        _settings = settings;
        foreach (var entry in settings.Get("bindings", BindingJsonContext.Default.BindingSettings).Entries)
        {
            if (entry.Combo.Length == 0)
                _overrides[entry.Command] = null;
            else if (KeyCombo.TryParseConfig(entry.Combo, out var combo))
                _overrides[entry.Command] = combo;
        }
    }

    /// <summary>Whether the command's binding is user-overridden (bound
    /// elsewhere or explicitly unbound).</summary>
    public bool HasOverride(string command) => _overrides.ContainsKey(command);

    internal void Attach(CommandSet set)
    {
        _attached.Add(new WeakReference<CommandSet>(set));
        if (_attached.Count % 32 == 0)
            _attached.RemoveAll(reference => !reference.TryGetTarget(out _));
    }

    internal void ApplyTo(Command command)
    {
        command.DefaultBinding ??= command.Binding;
        if (_overrides.TryGetValue(command.Name, out var combo))
            command.Binding = combo;
    }

    /// <summary>Bind (or, with null, unbind) the named command
    /// everywhere, persisting immediately.</summary>
    public void SetOverride(string command, KeyCombo? combo)
    {
        _overrides[command] = combo;
        Reapply(command, live => live.Binding = combo);
        Persist();
    }

    /// <summary>Drop the override: the code default returns.</summary>
    public void RemoveOverride(string command)
    {
        if (!_overrides.Remove(command))
            return;
        Reapply(command, live => live.Binding = live.DefaultBinding);
        Persist();
    }

    private void Reapply(string command, Action<Command> apply)
    {
        foreach (var reference in _attached)
        {
            if (!reference.TryGetTarget(out var set))
                continue;
            foreach (var live in set.Commands)
                if (string.Equals(live.Name, command, StringComparison.Ordinal))
                    apply(live);
        }
    }

    private void Persist()
    {
        var document = _settings.Get("bindings", BindingJsonContext.Default.BindingSettings);
        document.Entries = _overrides
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new BindingEntry
            {
                Command = pair.Key,
                Combo = pair.Value?.ToConfigString() ?? "",
            })
            .ToList();
        _settings.Save("bindings", BindingJsonContext.Default.BindingSettings);
    }
}

/// <summary>The persisted shape of the overrides — an empty combo is
/// an explicit unbinding.</summary>
public sealed class BindingSettings
{
    public List<BindingEntry> Entries { get; set; } = new();
}

public sealed class BindingEntry
{
    public string Command { get; set; } = "";
    public string Combo { get; set; } = "";
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(BindingSettings))]
public sealed partial class BindingJsonContext : JsonSerializerContext
{
}
