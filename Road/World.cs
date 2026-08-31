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

/// <summary>A place. It can have things in it and they do not know it;
/// containment is not identity. Variables are not things: a name is
/// global and placeless, while matter sits somewhere.</summary>
public sealed class Room
{
    public Room(string name) => Name = name;

    public string Name { get; set; }

    public string? Description { get; set; }

    public Dictionary<Direction, Room> Exits { get; } = new();

    internal List<Material> Things { get; } = new();
}

/// <summary>The world and its clock: rooms joined by exits, walked one
/// statement at a time. <see cref="Run"/> takes the line the user
/// entered and returns what the world says back, one utterance per
/// line. A statement that does something spends the turn and the world
/// ticks once - the live circuit advances - while a refusal costs
/// nothing.</summary>
public sealed class World
{
    /// <summary>Words the language got to first, which a name may not
    /// claim.</summary>
    private static readonly string[] StatementWords =
    {
        "look", "l", "north", "n", "east", "e", "south", "s", "west", "w",
        "wait", "z", "dig", "describe", "echo", "scrap",
        "make", "link", "unlink", "links", "pull", "to", "from",
        "nand", "nor", "and", "or", "xor", "not",
    };

    private readonly Dictionary<string, Value> _variables = new();
    private readonly Dictionary<string, Material> _things = new();
    private readonly List<Material> _order = new();
    private readonly List<Link> _links = new();
    private Room _here;
    private ulong _ticks;

    public World()
    {
        _here = new Room("Trailhead") { Description = "The road starts here." };
    }

    /// <summary>Ticks elapsed since the world began.</summary>
    public ulong Ticks => _ticks;

    /// <summary>The current room, spoken: its name, its description if
    /// it has one, the things perceived here when there are any, and
    /// the exits - "none" spoken rather than omitted, because a dead
    /// end is information.</summary>
    public IReadOnlyList<string> Look()
    {
        var lines = new List<string> { _here.Name };
        if (_here.Description is { Length: > 0 } description)
            lines.Add(description);
        if (_here.Things.Count > 0)
            lines.Add($"You perceive {EnglishList(_here.Things.Select(t => t.DisplayName).ToList())} here.");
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
            case "make":
                return Make(rest);
            case "link":
                return LinkThings(rest);
            case "unlink":
                return UnlinkThings(rest);
            case "links":
                return LinksListing(rest);
            case "pull":
                return Pull(rest);
            default:
                return NonStatement(trimmed);
        }
    }

    // ── Movement and rooms ──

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
        if (ParseDirection(word) is not { } direction)
            return Say("Dig which way?");
        if (_here.Exits.ContainsKey(direction))
            return Say($"There's already something {Word(direction)}.");
        var room = new Room(name.Length == 0 ? "A room" : name);
        _here.Exits[direction] = room;
        room.Exits[Opposite(direction)] = _here;
        return Spend($"Dug {Word(direction)}.");
    }

    // ── Names: definitions, expressions, look, scrap ──

    /// <summary>A line that starts no statement: a definition when a
    /// top-level = follows a usable name, an expression otherwise -
    /// evaluated, printed, and discarded.</summary>
    private IReadOnlyList<string> NonStatement(string line)
    {
        var equals = TopLevelEquals(line);
        if (equals >= 0 && TryName(line[..equals], out var key, out _))
            return Define(key, line[(equals + 1)..]);
        return Guarded(() => Spend(Evaluate(line).Print()));
    }

    private IReadOnlyList<string> Define(string key, string source)
    {
        if (StatementWords.Contains(key))
            return Say("That word is already spoken for.");
        if (_things.ContainsKey(key))
            return Say("That name is taken.");
        return Guarded(() =>
        {
            var value = Evaluate(source);
            _variables[key] = value;
            return Spend(value.Print());
        });
    }

    private IReadOnlyList<string> LookAt(string rest)
    {
        if (TryName(rest, out var thingKey, out _) && _things.TryGetValue(thingKey, out var thing))
            return Spend(LookThing(thing));
        return Guarded(() =>
        {
            var value = Evaluate(rest);
            var named = TryName(rest, out var key, out var display)
                && _variables.ContainsKey(key) ? display : null;
            return Spend(named is not null
                ? $"{named}, {value.Kind}: {value.Print()}."
                : $"{char.ToUpperInvariant(value.Kind[0])}{value.Kind[1..]}: {value.Print()}.");
        });
    }

    private static string LookThing(Material thing)
    {
        switch (thing.Kind)
        {
            case MaterialKind.Lamp:
                return thing.InputsOr() != 0
                    ? $"{thing.DisplayName} is lit."
                    : $"{thing.DisplayName} is dark.";
            case MaterialKind.Lever:
                return $"{thing.DisplayName}, a lever: {(thing.Signal("o").Value != 0 ? "on" : "off")}.";
            default:
                if (thing.Signals.Count == 0)
                    return $"{thing.DisplayName}, {thing.KindWord}: no wires yet.";
                var wires = thing.Signals.Select(s => $"{s.Key} {s.Value.Value}");
                return $"{thing.DisplayName}, {thing.KindWord}: {string.Join(", ", wires)}.";
        }
    }

    private IReadOnlyList<string> Scrap(string rest)
    {
        if (!TryName(rest, out var key, out _))
            return Say("Scrap what?");
        if (_things.Remove(key, out var thing))
        {
            _links.RemoveAll(l => l.Source == thing || l.Target == thing);
            thing.Home.Things.Remove(thing);
            _order.Remove(thing);
            return Spend("Scrapped.");
        }
        if (_variables.Remove(key))
            return Spend("Scrapped.");
        return Say("You have nothing by that name.");
    }

    // ── Matter: make, link, pull ──

    private IReadOnlyList<string> Make(string rest)
    {
        var space = rest.IndexOf(' ');
        var kindWord = (space < 0 ? rest : rest[..space]).ToLowerInvariant();
        var name = space < 0 ? "" : rest[(space + 1)..].TrimStart();
        MaterialKind kind;
        switch (kindWord)
        {
            case "nand": kind = MaterialKind.Nand; break;
            case "lever": kind = MaterialKind.Lever; break;
            case "bell": kind = MaterialKind.Bell; break;
            case "lamp": kind = MaterialKind.Lamp; break;
            default:
                return Say("You can't make that.");
        }
        string key;
        string display;
        if (name.Length == 0)
        {
            var n = 1;
            while (Known(kindWord + n))
                n++;
            key = display = kindWord + n;
        }
        else
        {
            if (!TryName(name, out key, out display))
                return Say("You can't call something that.");
            if (StatementWords.Contains(key))
                return Say("That word is already spoken for.");
            if (Known(key))
                return Say("That name is taken.");
        }
        var thing = new Material(key, display, kind, _here);
        _things[key] = thing;
        _order.Add(thing);
        _here.Things.Add(thing);
        return Spend($"Made {display}.");
    }

    private IReadOnlyList<string> LinkThings(string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = FindWord(words, "to");
        if (at <= 0 || at >= words.Length - 1)
            return Say("Link what to what?");
        if (!TryEndpoint(string.Join(' ', words[..at]), out var src, out var srcSig, out var refusal)
            || !TryEndpoint(string.Join(' ', words[(at + 1)..]), out var dst, out var dstSig, out refusal))
            return Say(refusal);
        srcSig ??= "o";
        dstSig ??= FirstOpenInput(dst);
        if (dstSig is null)
            return Say($"{dst.DisplayName} has no open input.");
        if (dstSig[0] == 'o')
            return Say("You can't drive an output.");
        if (_links.Any(l => l.Target == dst && l.TargetSignal == dstSig))
            return Say($"{dst.DisplayName}.{dstSig} is already driven.");
        src.Signal(srcSig);
        dst.Signal(dstSig);
        _links.Add(new Link(src, srcSig, dst, dstSig));
        // The line names the wires, so an auto-chosen or newly made one
        // is heard the moment it exists.
        return Spend($"Linked {src.DisplayName}.{srcSig} to {dst.DisplayName}.{dstSig}.");
    }

    private IReadOnlyList<string> UnlinkThings(string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = FindWord(words, "from");
        if (at <= 0 || at >= words.Length - 1)
            return Say("Unlink what from what?");
        if (!TryEndpoint(string.Join(' ', words[..at]), out var a, out var aSig, out var refusal)
            || !TryEndpoint(string.Join(' ', words[(at + 1)..]), out var b, out var bSig, out refusal))
            return Say(refusal);
        // Either orientation: the wire between the two, whichever way
        // it was strung.
        var removed = _links.RemoveAll(l =>
            (l.Source == a && l.Target == b
                && (aSig is null || l.SourceSignal == aSig)
                && (bSig is null || l.TargetSignal == bSig))
            || (l.Source == b && l.Target == a
                && (bSig is null || l.SourceSignal == bSig)
                && (aSig is null || l.TargetSignal == aSig)));
        return removed == 0 ? Say("They're not linked.") : Spend("Unlinked.");
    }

    private IReadOnlyList<string> LinksListing(string rest)
    {
        var space = rest.IndexOf(' ');
        var word = (space < 0 ? rest : rest[..space]).ToLowerInvariant();
        var target = space < 0 ? "" : rest[(space + 1)..].TrimStart();
        if (word is not ("from" or "to") || target.Length == 0)
            return Say("Links from what, or to what?");
        if (!TryEndpoint(target, out var thing, out var signal, out var refusal))
            return Say(refusal);
        var matches = _links.Where(l => word == "from"
                ? l.Source == thing && (signal is null || l.SourceSignal == signal)
                : l.Target == thing && (signal is null || l.TargetSignal == signal))
            .Select(l => $"{l.Source.DisplayName}.{l.SourceSignal} to {l.Target.DisplayName}.{l.TargetSignal}.")
            .ToList();
        return matches.Count == 0
            ? Spend($"Nothing links {word} {thing.DisplayName}{(signal is null ? "" : "." + signal)}.")
            : Spend(matches);
    }

    private IReadOnlyList<string> Pull(string rest)
    {
        if (!TryName(rest, out var key, out _))
            return Say("Pull what?");
        if (!_things.TryGetValue(key, out var thing))
            return Say(_variables.ContainsKey(key)
                ? "You can't pull that."
                : $"You don't know the word '{key}'.");
        if (thing.Kind != MaterialKind.Lever)
            return Say("You can't pull that.");
        if (thing.Home != _here)
            return Say($"{thing.DisplayName} isn't here.");
        var wire = thing.Signal("o");
        wire.Value = wire.Value == 0 ? -1L : 0L;
        return Spend(wire.Value == 0 ? "Off." : "On.");
    }

    /// <summary>One tick of the live circuit, two-phase: every gate
    /// computes from current inputs and every link copies its current
    /// source, then everything commits at once. Returns what is heard -
    /// each bell whose input changed, distant ones as one far-off
    /// line.</summary>
    private List<string> Tick()
    {
        foreach (var thing in _order)
        {
            if (thing.Kind != MaterialKind.Nand)
                continue;
            var fold = -1L;
            foreach (var (name, wire) in thing.Signals)
                if (name[0] == 'i')
                    fold &= wire.Value;
            foreach (var (name, wire) in thing.Signals)
                if (name[0] == 'o')
                {
                    wire.Next = ~fold;
                    wire.Pending = true;
                }
        }
        foreach (var link in _links)
        {
            var wire = link.Target.Signal(link.TargetSignal);
            wire.Next = link.Source.Signal(link.SourceSignal).Value;
            wire.Pending = true;
        }
        List<Material>? rang = null;
        foreach (var thing in _order)
            foreach (var (name, wire) in thing.Signals)
            {
                if (!wire.Pending)
                    continue;
                wire.Pending = false;
                if (wire.Value == wire.Next)
                    continue;
                wire.Value = wire.Next;
                if (thing.Kind == MaterialKind.Bell && name[0] == 'i')
                    (rang ??= new List<Material>()).Add(thing);
            }
        var lines = new List<string>();
        if (rang is null)
            return lines;
        var distant = false;
        foreach (var bell in rang.Distinct())
            if (bell.Home == _here)
                lines.Add($"{bell.DisplayName} rings.");
            else
                distant = true;
        if (distant)
            lines.Add("Somewhere far off, a bell rings.");
        return lines;
    }

    // ── Plumbing ──

    private bool Known(string key) =>
        _variables.ContainsKey(key) || _things.ContainsKey(key);

    /// <summary>An endpoint of link, unlink, or links: a thing, with an
    /// optional dotted signal. Signals name wires: they start with i or
    /// o.</summary>
    private bool TryEndpoint(string text, out Material thing, out string? signal, out string refusal)
    {
        thing = null!;
        signal = null;
        refusal = "";
        var dot = text.IndexOf('.');
        var namePart = dot < 0 ? text : text[..dot];
        var signalPart = dot < 0 ? null : text[(dot + 1)..];
        if (!TryName(namePart, out var key, out var display))
        {
            refusal = "You can't make sense of that.";
            return false;
        }
        if (!_things.TryGetValue(key, out thing!))
        {
            refusal = _variables.ContainsKey(key)
                ? $"{display} has no wires."
                : $"You don't know the word '{key}'.";
            return false;
        }
        if (signalPart is not null)
        {
            var sig = string.Concat(signalPart.Split((char[]?)null,
                StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            if (sig.Length == 0 || !char.IsAsciiLetter(sig[0])
                || !sig.All(char.IsAsciiLetterOrDigit) || sig[0] is not ('i' or 'o'))
            {
                refusal = "A wire's name starts with i or o.";
                return false;
            }
            signal = sig;
        }
        return true;
    }

    /// <summary>The first input slot nothing drives yet: ia, then ib,
    /// and so on.</summary>
    private string? FirstOpenInput(Material thing)
    {
        for (var c = 'a'; c <= 'z'; c++)
        {
            var sig = "i" + c;
            if (!_links.Any(l => l.Target == thing && l.TargetSignal == sig))
                return sig;
        }
        return null;
    }

    private static int FindWord(string[] words, string word)
    {
        for (var i = 0; i < words.Length; i++)
            if (string.Equals(words[i], word, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    // ── The expression layer's view of the world ──

    private Value Evaluate(string source) => Expressions.Evaluate(source, this);

    /// <summary>A bare word in an expression: a variable's value; a
    /// thing refuses - its wires are read, not it.</summary>
    internal Value? ResolveWord(string key)
    {
        if (_variables.TryGetValue(key, out var value))
            return value;
        if (_things.TryGetValue(key, out var thing))
            throw new RoadError($"{thing.DisplayName} is a thing, not a value.");
        return null;
    }

    /// <summary>A dotted read. Reading creates nothing: a wire that
    /// isn't there is a refusal, per create-on-link,
    /// refuse-on-read.</summary>
    internal Value ReadSignal(string key, string signal) =>
        _things.TryGetValue(key, out var thing)
            && thing.Signals.TryGetValue(signal, out var wire)
            ? new Value.Int(wire.Value)
            : throw new RoadError("You see no such wire.");

    internal IReadOnlyCollection<string> WordKeys()
    {
        var keys = new HashSet<string>(_variables.Keys);
        keys.UnionWith(_things.Keys);
        return keys;
    }

    // ── Turns and speech ──

    private IReadOnlyList<string> Spend(string said) => Spend(new[] { said });

    private IReadOnlyList<string> Spend(IReadOnlyList<string> said)
    {
        _ticks++;
        var lines = new List<string>(said);
        lines.AddRange(Tick());
        return lines;
    }

    private static IReadOnlyList<string> Say(string line) => new[] { line };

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

    private static Direction? ParseDirection(string word) => word.ToLowerInvariant() switch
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
