namespace Lightspeed.Road;

/// <summary>The four primary cardinals. Enum order is the order exits
/// are listed in.</summary>
public enum Direction
{
    North,
    East,
    South,
    West,
}

/// <summary>A place. It can have objects in it and they do not know
/// it; containment is not identity.</summary>
public sealed class Room
{
    public Room(string name) => Name = name;

    public string Name { get; set; }

    public string? Description { get; set; }

    public Dictionary<Direction, Room> Exits { get; } = new();
}

/// <summary>The world and its clock: rooms joined by exits, walked one
/// statement at a time. <see cref="Run"/> takes the line the user
/// entered and returns what the world says back, one utterance per
/// line. A statement that does something spends the turn and the world
/// ticks once; a refusal costs nothing.</summary>
public sealed class World
{
    private Room _here;
    private ulong _ticks;

    public World()
    {
        _here = new Room("Trailhead") { Description = "The road starts here." };
    }

    /// <summary>Ticks elapsed since the world began.</summary>
    public ulong Ticks => _ticks;

    /// <summary>The current room, spoken: its name, its description if
    /// it has one, what is perceived here when anything is, and the
    /// exits - "none" spoken rather than omitted, because a dead end is
    /// information.</summary>
    public IReadOnlyList<string> Look()
    {
        var lines = new List<string> { _here.Name };
        if (_here.Description is { Length: > 0 } description)
            lines.Add(description);
        var exits = _here.Exits.Keys.OrderBy(d => d).Select(Word).ToList();
        lines.Add($"Obvious exits: {(exits.Count == 0 ? "none" : EnglishList(exits))}.");
        return lines;
    }

    public IReadOnlyList<string> Run(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0)
            return Array.Empty<string>();
        var space = trimmed.IndexOf(' ');
        var verb = (space < 0 ? trimmed : trimmed[..space]).ToLowerInvariant();
        var rest = space < 0 ? "" : trimmed[(space + 1)..].TrimStart();
        switch (verb)
        {
            case "look" or "l":
                return Spend(Look());
            case "north" or "n":
                return Go(Direction.North);
            case "east" or "e":
                return Go(Direction.East);
            case "south" or "s":
                return Go(Direction.South);
            case "west" or "w":
                return Go(Direction.West);
            case "wait" or "z":
                return Spend("Time passes.");
            case "dig":
                return Dig(rest);
            case "describe":
                _here.Description = rest.Length == 0 ? null : rest;
                return Spend("Described.");
            case "echo":
                return Spend(rest);
            default:
                return Say("That's not a verb you know.");
        }
    }

    private IReadOnlyList<string> Go(Direction direction)
    {
        if (!_here.Exits.TryGetValue(direction, out var there))
            return Say($"You can't go {Word(direction)}.");
        _here = there;
        return Spend(Look());
    }

    /// <summary>dig direction [name] - makes the room on the other
    /// side, joined both ways, without moving into it.</summary>
    private IReadOnlyList<string> Dig(string rest)
    {
        var space = rest.IndexOf(' ');
        var word = space < 0 ? rest : rest[..space];
        var name = space < 0 ? "" : rest[(space + 1)..].TrimStart();
        if (Parse(word) is not { } direction)
            return Say("Dig which way?");
        if (_here.Exits.ContainsKey(direction))
            return Say($"There's already something {Word(direction)}.");
        var room = new Room(name.Length == 0 ? "A room" : name);
        _here.Exits[direction] = room;
        room.Exits[Opposite(direction)] = _here;
        return Spend($"Dug {Word(direction)}.");
    }

    private IReadOnlyList<string> Spend(string said) => Spend(new[] { said });

    private IReadOnlyList<string> Spend(IReadOnlyList<string> said)
    {
        _ticks++;
        return said;
    }

    private static IReadOnlyList<string> Say(string line) => new[] { line };

    private static Direction? Parse(string word) => word.ToLowerInvariant() switch
    {
        "north" or "n" => Direction.North,
        "east" or "e" => Direction.East,
        "south" or "s" => Direction.South,
        "west" or "w" => Direction.West,
        _ => null,
    };

    private static Direction Opposite(Direction direction) => direction switch
    {
        Direction.North => Direction.South,
        Direction.East => Direction.West,
        Direction.South => Direction.North,
        _ => Direction.East,
    };

    private static string Word(Direction direction) => direction switch
    {
        Direction.North => "north",
        Direction.East => "east",
        Direction.South => "south",
        _ => "west",
    };

    private static string EnglishList(IReadOnlyList<string> items) => items.Count switch
    {
        1 => items[0],
        2 => $"{items[0]} and {items[1]}",
        _ => $"{string.Join(", ", items.Take(items.Count - 1))}, and {items[^1]}",
    };
}
