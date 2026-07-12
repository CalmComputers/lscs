using Srui;

namespace Lightspeed.Core;

/// <summary>
/// A user-invokable action: a name, an optional key binding, and what
/// it does. Commands are the unit the future palette lists and the
/// bind flow rebinds. Ownership is by containment — a command in a
/// widget's set is that widget's (it dies with the widget's
/// reachability); a command in an app's set is the app's. Disabled
/// commands stay listed but refuse their key.
/// </summary>
public sealed class Command
{
    public required string Name { get; init; }
    public string? Description { get; init; }
    public KeyCombo? Binding { get; set; }

    /// <summary>The code default, captured when the command joins a
    /// bindings-attached set — what removing a user override restores.</summary>
    public KeyCombo? DefaultBinding { get; internal set; }

    /// <summary>Additional combos that invoke the command (media keys
    /// beside a keyboard binding). The palette shows only
    /// <see cref="Binding"/>.</summary>
    public IReadOnlyList<KeyCombo> ExtraBindings { get; init; } = Array.Empty<KeyCombo>();

    public required Action Execute { get; init; }
    public Func<bool>? Enabled { get; init; }

    public bool IsEnabled => Enabled?.Invoke() ?? true;

    internal bool Matches(in InputEvent input)
    {
        if (Binding is { } binding && input.Is(binding))
            return true;
        foreach (var extra in ExtraBindings)
            if (input.Is(extra))
                return true;
        return false;
    }

    internal bool BindsCombo(KeyCombo combo) =>
        Binding == combo || ExtraBindings.Contains(combo);
}

/// <summary>Implemented by widgets that carry commands. The palette
/// gathers from the focused widget through this — a widget's commands
/// are visible exactly while the widget is reachable.</summary>
public interface ICommandOwner
{
    CommandSet Commands { get; }
}

/// <summary>An ordered command collection with key dispatch. Owners
/// call <see cref="TryHandle"/> from their input path and fold
/// <see cref="Reserves"/> into ReservesKey so bind dialogs see the
/// claims.</summary>
public sealed class CommandSet
{
    private readonly List<Command> _commands = new();
    private readonly CommandBindings? _bindings;

    public CommandSet()
    {
    }

    /// <summary>A set whose commands take the user's binding overrides
    /// as they are added, and follow later rebinds live.</summary>
    public CommandSet(CommandBindings? bindings)
    {
        _bindings = bindings;
        bindings?.Attach(this);
    }

    public IReadOnlyList<Command> Commands => _commands;

    public Command Add(Command command)
    {
        _bindings?.ApplyTo(command);
        _commands.Add(command);
        return command;
    }

    /// <summary>Drop every command — for owners whose set has a
    /// dynamic tail (one command per saved playlist) and rebuilds.</summary>
    public void Clear() => _commands.Clear();

    /// <summary>Runs the first enabled command bound to the input.
    /// A disabled command's combo falls through untouched.</summary>
    public bool TryHandle(in InputEvent input)
    {
        foreach (var command in _commands)
        {
            if (!command.Matches(input))
                continue;
            if (!command.IsEnabled)
                continue;
            command.Execute();
            return true;
        }
        return false;
    }

    public bool Reserves(KeyCombo combo) =>
        _commands.Any(command => command.BindsCombo(combo));
}
