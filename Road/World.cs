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

    internal List<RoadObject> Objects { get; } = new();
}

/// <summary>A named thing in the world. Its name is global; where it
/// sits is not - it lives in the room it was made in, and assignment
/// updates it there without moving it.</summary>
internal sealed class RoadObject
{
    public RoadObject(string displayName, Value value, Room home)
    {
        DisplayName = displayName;
        Value = value;
        Home = home;
    }

    public string DisplayName { get; }

    public Value Value { get; set; }

    public Room Home { get; }
}

/// <summary>The world and its clock: rooms joined by exits, walked one
/// statement at a time. <see cref="Run"/> takes the line the user
/// entered and returns what the world says back, one utterance per
/// line. A statement that does something spends the turn and the world
/// ticks once; a refusal costs nothing.</summary>
public sealed class World
{
    /// <summary>Words a statement begins with, which a name may not
    /// claim: the language got there first.</summary>
    private static readonly string[] StatementWords =
    {
        "look", "l", "north", "n", "east", "e", "south", "s", "west", "w",
        "wait", "z", "dig", "describe", "echo", "scrap",
        "nand", "nor", "and", "or", "xor", "not",
    };

    private readonly Dictionary<string, RoadObject> _objects = new();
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
        if (_here.Objects.Count > 0)
            lines.Add($"You perceive {EnglishList(_here.Objects.Select(o => o.DisplayName).ToList())} here.");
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
        // A definition outranks a statement - "north = 5" is a naming
        // attempt to refuse, not a walk - except under the verbs that
        // take raw text, where = is just a character.
        if (verb is not ("echo" or "describe") && TopLevelEquals(trimmed) is var eq and >= 0
            && TryName(trimmed[..eq], out _, out _))
            return NonStatement(trimmed);
        switch (verb)
        {
            case "look" or "l":
                return rest.Length == 0 ? Spend(Look()) : LookAt(rest);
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
            case "scrap":
                return Scrap(rest);
            default:
                return NonStatement(trimmed);
        }
    }

    /// <summary>A line that starts no statement: a definition when a
    /// top-level = follows a usable name, an expression otherwise -
    /// evaluated, printed, and discarded.</summary>
    private IReadOnlyList<string> NonStatement(string line)
    {
        var equals = TopLevelEquals(line);
        if (equals >= 0 && TryName(line[..equals], out var key, out var display))
            return Define(key, display, line[(equals + 1)..]);
        return Guarded(() => Spend(Evaluate(line).Print()));
    }

    private IReadOnlyList<string> Define(string key, string display, string source)
    {
        if (StatementWords.Contains(key))
            return Say("That word is already spoken for.");
        return Guarded(() =>
        {
            var value = Evaluate(source);
            if (_objects.TryGetValue(key, out var existing))
            {
                // Updated where it lives, never relocated: yesterday's
                // math stays in yesterday's room.
                existing.Value = value;
            }
            else
            {
                var made = new RoadObject(display, value, _here);
                _objects[key] = made;
                _here.Objects.Add(made);
            }
            return Spend(value.Print());
        });
    }

    private IReadOnlyList<string> LookAt(string rest)
    {
        return Guarded(() =>
        {
            var value = Evaluate(rest);
            var named = TryName(rest, out var key, out _)
                && _objects.TryGetValue(key, out var obj) ? obj : null;
            return Spend(named is not null
                ? $"{named.DisplayName}, {value.Kind}: {value.Print()}."
                : $"{char.ToUpperInvariant(value.Kind[0])}{value.Kind[1..]}: {value.Print()}.");
        });
    }

    private IReadOnlyList<string> Scrap(string rest)
    {
        if (!TryName(rest, out var key, out _))
            return Say("Scrap what?");
        if (!_objects.Remove(key, out var gone))
            return Say("You have nothing by that name.");
        gone.Home.Objects.Remove(gone);
        return Spend("Scrapped.");
    }

    private Value Evaluate(string source) =>
        Expressions.Evaluate(source,
            key => _objects.TryGetValue(key, out var obj) ? obj.Value : null,
            _objects.Keys);

    /// <summary>Run a piece of the language; a <see cref="RoadError"/>
    /// becomes the refusal it carries, spending nothing.</summary>
    private IReadOnlyList<string> Guarded(Func<IReadOnlyList<string>> act)
    {
        try
        {
            return act();
        }
        catch (RoadError error)
        {
            return Say(error.Message);
        }
    }

    /// <summary>The first = outside any quoted text.</summary>
    private static int TopLevelEquals(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
                quoted = !quoted;
            else if (line[i] == '=' && !quoted)
                return i;
        }
        return -1;
    }

    /// <summary>A usable name: letters and digits once spaces vanish,
    /// starting with a letter. The key is lowercased and spaceless; the
    /// display keeps the typed words, one space apart.</summary>
    private static bool TryName(string text, out string key, out string display)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        key = string.Concat(words).ToLowerInvariant();
        display = string.Join(' ', words);
        return key.Length > 0 && char.IsAsciiLetter(key[0])
            && key.All(char.IsAsciiLetterOrDigit);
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
