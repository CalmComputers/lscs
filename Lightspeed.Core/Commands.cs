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
    public required Action Execute { get; init; }
    public Func<bool>? Enabled { get; init; }

    public bool IsEnabled => Enabled?.Invoke() ?? true;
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

    public IReadOnlyList<Command> Commands => _commands;

    public Command Add(Command command)
    {
        _commands.Add(command);
        return command;
    }

    /// <summary>Runs the first enabled command bound to the input.
    /// A disabled command's combo falls through untouched.</summary>
    public bool TryHandle(in InputEvent input)
    {
        foreach (var command in _commands)
        {
            if (command.Binding is not { } binding || !input.Is(binding))
                continue;
            if (!command.IsEnabled)
                continue;
            command.Execute();
            return true;
        }
        return false;
    }

    public bool Reserves(KeyCombo combo) =>
        _commands.Any(command => command.Binding == combo);
}
