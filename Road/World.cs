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
/// statement at a time, over one dataflow graph - a thing's wire is a
/// located node carrying a bundle, a variable a placeless node
/// carrying any value, and links copy node to node without caring
/// which is which. <see cref="Run"/> takes the line the user entered
/// and returns what the world says back, one utterance per line. A
/// statement that does something spends the turn and the world ticks
/// once - the live circuit advances - while a refusal costs
/// nothing.</summary>
public sealed partial class World
{
    /// <summary>Words the language got to first, which a name may not
    /// claim.</summary>
    private static readonly string[] StatementWords =
    {
        "look", "north", "east", "south", "west",
        "wait", "dig", "describe", "echo", "scrap", "help",
        "make", "link", "unlink", "links", "pull", "to", "from",
        "collapse", "transcend", "as", "copy", "fuse", "with", "scale",
        "press", "type", "on", "off", "rename", "know",
        "order", "before", "after",
        // The shell's verbs: files and presets are outside the world,
        // so the instance intercepts these before Run ever sees them.
        // Reserved here so no name can claim them.
        "export", "import", "keep",
        "nand", "nor", "and", "or", "xor", "not",
    };

    /// <summary>Alias to statement. An alias is a convenience, not the
    /// statement's name, so unlike the words above it is free to take:
    /// a definition (s = 0) or a thing (collapse x as m) that claims
    /// one shadows it - the full word still runs - and scrap gives it
    /// back. echo and describe carry raw text, where an abbreviation
    /// would fight the definition voice, so they have none; nor do the
    /// shell's verbs, which never reach Run.</summary>
    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["l"] = "look",
        ["n"] = "north",
        ["e"] = "east",
        ["s"] = "south",
        ["w"] = "west",
        ["z"] = "wait",
        ["d"] = "dig",
        ["h"] = "help",
        ["m"] = "make",
        ["li"] = "link",
        ["u"] = "unlink",
        ["pu"] = "pull",
        ["pr"] = "press",
        ["t"] = "type",
        ["c"] = "collapse",
        ["co"] = "copy",
        ["f"] = "fuse",
        ["sca"] = "scale",
        ["tr"] = "transcend",
        ["k"] = "know",
        ["r"] = "rename",
        ["o"] = "order",
        ["sc"] = "scrap",
    };

    private readonly Dictionary<string, Wire> _variables = new();
    private readonly Dictionary<string, Material> _things = new();
    private readonly List<Material> _order = new();
    private readonly List<Link> _links = new();
    private Room _here;
    private ulong _ticks;

    public World()
    {
        _here = new Room("The Roadside")
        {
            Description = "Welcome to your new pocket dimension! This is colloquially known"
                + " as the roadside, but the technical term is (of course) realspace. It is"
                + " the physical abstraction over the computational wiring that sits at the"
                + " core of ROAD. Type `help' for a list of commands, as well as some tricks"
                + " to try.",
        };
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
        // An alias speaks for its statement - unless a name has taken
        // it, in which case the line is that name's.
        if (Aliases.TryGetValue(verb, out var statement) && !Known(verb))
            verb = statement;
        switch (verb)
        {
            case "look":
                return rest.Length == 0 ? Spend(Look()) : LookAt(rest);
            case "north":
                return Go(Direction.North);
            case "east":
                return Go(Direction.East);
            case "south":
                return Go(Direction.South);
            case "west":
                return Go(Direction.West);
            case "wait":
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
            case "rename":
                return Rename(rest);
            case "know":
                return Know(rest);
            case "order":
                return Order(rest);
            case "make":
                return Make(rest);
            case "link":
                return LinkNodes(rest);
            case "unlink":
                return UnlinkNodes(rest);
            case "links":
                return LinksListing(rest);
            case "pull":
                return Pull(rest);
            case "press":
                return Press(rest);
            case "type":
                return TypeOn(rest);
            case "collapse":
                return Collapse(rest);
            case "copy":
                return Copy(rest);
            case "fuse":
                return Fuse(rest);
            case "scale":
                return Scale(rest);
            case "transcend":
                return Transcend(rest);
            case "help":
                // Meta, not action: reading the manual spends no turn.
                return Help.For(rest);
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
        if (equals >= 0 && DriveWire(line[..equals], line[(equals + 1)..]) is { } drove)
            return drove;
        return Guarded(() => Spend(Evaluate(line).Print()));
    }

    /// <summary>thing.wire = expr - drives an open input wire with an
    /// ephemeral constant: the value lands, and nothing holds it
    /// there. Outputs refuse, and so does a wire something already
    /// drives. Null when the prefix is not a dotted wire at all, so
    /// the line falls through to the expression voice.</summary>
    private IReadOnlyList<string>? DriveWire(string prefix, string source)
    {
        var dot = prefix.IndexOf('.');
        if (dot < 0)
            return null;
        if (!TryName(prefix[..dot], out var key, out var display))
            return null;
        if (!_things.TryGetValue(key, out var thing))
            return _variables.ContainsKey(key) ? Say($"{display} has no wires.") : null;
        var sig = string.Concat(prefix[(dot + 1)..].Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
        if (sig.Length == 0 || !char.IsAsciiLetter(sig[0])
            || !sig.All(char.IsAsciiLetterOrDigit) || sig[0] is not ('i' or 'o'))
            return Say("A wire's name starts with i or o.");
        if (sig[0] == 'o')
            return Say("You can't drive an output.");
        var wire = thing.Signal(sig);
        if (_links.FirstOrDefault(l => l.Target.Node == wire) is { } driver)
            return Say($"{thing.DisplayName}.{sig} is driven by {driver.Source.Label}.");
        return Guarded(() =>
        {
            var value = Evaluate(source);
            // Two-phase like everything else, so a sense hears the
            // write the turn it lands.
            wire.Next = value;
            wire.Pending = true;
            return Spend(value.Print());
        });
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
            if (_variables.TryGetValue(key, out var node))
            {
                if (_links.FirstOrDefault(l => l.Target.Node == node) is { } driver)
                    return Say($"{key} is driven by {driver.Source.Label}.");
                node.Value = value;
            }
            else
                _variables[key] = new Wire { Value = value };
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

    private string LookThing(Material thing)
    {
        switch (thing.Kind)
        {
            case MaterialKind.Lamp:
                var lit = thing.Signals.Any(s => s.Key[0] == 'i' && s.Value.Value.Truthy);
                return lit ? $"{thing.DisplayName} is lit." : $"{thing.DisplayName} is dark.";
            case MaterialKind.Lever:
                return $"{thing.DisplayName}, a lever: {(thing.Signal("o").Value.Truthy ? "on" : "off")}.";
            default:
                // A machine's line carries its size and standing; a
                // driven wire names its driver, the one fact a wire's
                // value alone cannot say.
                var kind = thing.Circuit is { } circuit
                    ? $"a {(thing.Home is null ? "transcended " : "")}"
                        + $"{(circuit.Humming ? "humming " : "")}machine"
                        + $" of {circuit.NandCount} {(circuit.NandCount == 1 ? "nand" : "nands")}"
                    : thing.KindWord;
                if (thing.Signals.Count == 0)
                    return $"{thing.DisplayName}, {kind}: no wires yet.";
                var wires = thing.Signals.Select(s =>
                    _links.FirstOrDefault(l => l.Target.Node == s.Value) is { } driver
                        ? $"{s.Key} {s.Value.Value.Print()} from {driver.Source.Label}"
                        : $"{s.Key} {s.Value.Value.Print()}");
                return $"{thing.DisplayName}, {kind}: {string.Join(", ", wires)}.";
        }
    }

    private IReadOnlyList<string> Scrap(string rest)
    {
        if (!TryName(rest, out var key, out _))
            return Say("Scrap what?");
        if (_things.Remove(key, out var thing))
        {
            _links.RemoveAll(l => l.Source.Thing == thing || l.Target.Thing == thing);
            thing.Home?.Things.Remove(thing);
            _order.Remove(thing);
            return Spend("Scrapped.");
        }
        if (_variables.Remove(key, out var node))
        {
            _links.RemoveAll(l => l.Source.Node == node || l.Target.Node == node);
            return Spend("Scrapped.");
        }
        return Say("You have nothing by that name.");
    }

    /// <summary>rename old to new - a thing or a variable takes the
    /// new name, and every link's spoken label follows. Naming is
    /// language, not touch: it works from anywhere, transcended
    /// machines included.</summary>
    private IReadOnlyList<string> Rename(string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = FindWord(words, "to");
        if (at <= 0 || at >= words.Length - 1)
            return Say("Rename what to what?");
        if (!TryName(string.Join(' ', words[..at]), out var oldKey, out _))
            return Say("You can't make sense of that.");
        if (!TryName(string.Join(' ', words[(at + 1)..]), out var newKey, out var newDisplay))
            return Say("You can't call something that.");
        if (StatementWords.Contains(newKey))
            return Say("That word is already spoken for.");
        if (newKey != oldKey && Known(newKey))
            return Say("That name is taken.");
        if (_things.Remove(oldKey, out var thing))
        {
            thing.Key = newKey;
            thing.DisplayName = newDisplay;
            _things[newKey] = thing;
            RelabelLinks();
            return Spend("Renamed.");
        }
        if (_variables.Remove(oldKey, out var node))
        {
            _variables[newKey] = node;
            RelabelLinks();
            return Spend("Renamed.");
        }
        return Say($"You don't know the word '{oldKey}'.");
    }

    /// <summary>Labels are baked into links when they are made; a
    /// rename rebuilds every one from the graph's current
    /// names.</summary>
    private void RelabelLinks()
    {
        string VarName(Wire node) => _variables.First(v => v.Value == node).Key;
        End Relabel(End end) => end.Thing is { } thing
            ? end with { Label = $"{thing.DisplayName}.{end.Signal}" }
            : end with { Label = VarName(end.Node) };
        for (var i = 0; i < _links.Count; i++)
            _links[i] = new Link(Relabel(_links[i].Source), Relabel(_links[i].Target));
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
            case "button": kind = MaterialKind.Button; break;
            case "panel": kind = MaterialKind.Panel; break;
            case "gauge": kind = MaterialKind.Gauge; break;
            default:
                return Say("You can't make that.");
        }
        if (MintName(name, kindWord, out var key, out var display) is { } refusal)
            return Say(refusal);
        var thing = new Material(key, display, kind, _here);
        _things[key] = thing;
        _order.Add(thing);
        _here.Things.Add(thing);
        return Spend($"Made {display}.");
    }

    private IReadOnlyList<string> LinkNodes(string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = FindWord(words, "to");
        if (at <= 0 || at >= words.Length - 1)
            return Say("Link what to what?");
        if (!TryEndpoint(string.Join(' ', words[..at]), out var src, out var refusal)
            || !TryEndpoint(string.Join(' ', words[(at + 1)..]), out var dst, out refusal))
            return Say(refusal);
        var source = ResolveEnd(src, "o");
        var targetSignal = dst.Thing is null ? null : dst.Signal ?? FirstOpenInput(dst.Thing);
        if (dst.Thing is not null && targetSignal is null)
            return Say($"{dst.Thing.DisplayName} has no open input.");
        if (targetSignal is not null && targetSignal[0] == 'o')
            return Say("You can't drive an output.");
        var target = ResolveEnd(dst, targetSignal);
        if (_links.Any(l => l.Target.Node == target.Node))
            return Say($"{target.Label} is already driven.");
        _links.Add(new Link(source, target));
        // The line names both ends as resolved, so an auto-chosen or
        // newly made wire is heard the moment it exists.
        return Spend($"Linked {source.Label} to {target.Label}.");
    }

    private IReadOnlyList<string> UnlinkNodes(string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = FindWord(words, "from");
        if (at <= 0 || at >= words.Length - 1)
            return Say("Unlink what from what?");
        if (!TryEndpoint(string.Join(' ', words[..at]), out var a, out var refusal)
            || !TryEndpoint(string.Join(' ', words[(at + 1)..]), out var b, out refusal))
            return Say(refusal);
        // Either orientation: the wire between the two, whichever way
        // it was strung.
        var removed = _links.RemoveAll(l =>
            (Matches(a, l.Source) && Matches(b, l.Target))
            || (Matches(b, l.Source) && Matches(a, l.Target)));
        return removed == 0 ? Say("They're not linked.") : Spend("Unlinked.");
    }

    private IReadOnlyList<string> LinksListing(string rest)
    {
        var space = rest.IndexOf(' ');
        var word = (space < 0 ? rest : rest[..space]).ToLowerInvariant();
        var target = space < 0 ? "" : rest[(space + 1)..].TrimStart();
        if (word is not ("from" or "to") || target.Length == 0)
            return Say("Links from what, or to what?");
        if (!TryEndpoint(target, out var spec, out var refusal))
            return Say(refusal);
        var matches = _links.Where(l => Matches(spec, word == "from" ? l.Source : l.Target))
            .Select(l => $"{l.Source.Label} to {l.Target.Label}.")
            .ToList();
        if (matches.Count > 0)
            return Spend(matches);
        var label = spec.Thing is null ? spec.Key
            : spec.Signal is null ? spec.Thing.DisplayName
            : $"{spec.Thing.DisplayName}.{spec.Signal}";
        return Spend($"Nothing links {word} {label}.");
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
        wire.Value = new Value.Int(wire.Value.Bits == 0 ? -1L : 0L);
        return Spend(wire.Value.Bits == 0 ? "Off." : "On.");
    }

    /// <summary>press button - the one-tick pulse: o goes to -1 for
    /// this turn's tick, and the release lands before the next tick
    /// reads. The clock's edge.</summary>
    private IReadOnlyList<string> Press(string rest)
    {
        if (!TryName(rest, out var key, out _))
            return Say("Press what?");
        if (!_things.TryGetValue(key, out var thing))
            return Say(_variables.ContainsKey(key)
                ? "You can't press that."
                : $"You don't know the word '{key}'.");
        if (thing.Kind != MaterialKind.Button)
            return Say("You can't press that.");
        if (thing.Home != _here)
            return Say($"{thing.DisplayName} isn't here.");
        thing.Signal("o").Value = new Value.Int(-1L);
        thing.Pressed = true;
        return Spend("Click.");
    }

    /// <summary>type expr on panel - the material keyboard: the value
    /// lands on the panel's o wire and is spoken. Ints only; the
    /// material world is bundles.</summary>
    private IReadOnlyList<string> TypeOn(string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = FindWord(words, "on");
        if (at <= 0 || at >= words.Length - 1)
            return Say("Type what on what?");
        var exprText = string.Join(' ', words[..at]);
        if (!TryName(string.Join(' ', words[(at + 1)..]), out var key, out _))
            return Say("Type what on what?");
        if (!_things.TryGetValue(key, out var thing))
            return Say(_variables.ContainsKey(key)
                ? "You can't type on that."
                : $"You don't know the word '{key}'.");
        if (thing.Kind != MaterialKind.Panel)
            return Say("You can't type on that.");
        if (thing.Home != _here)
            return Say($"{thing.DisplayName} isn't here.");
        return Guarded(() =>
        {
            var value = Evaluate(exprText);
            if (value is not Value.Int)
                return Say($"You can't put {value.Kind} on a panel.");
            thing.Signal("o").Value = value;
            return Spend(value.Print());
        });
    }

    /// <summary>collapse expr [as name] - an invocation out of
    /// computational space: the expression becomes a machine in the
    /// room, its operators real nand networks, its free names sampled
    /// into ports and its dotted wires pre-linked to them.</summary>
    private IReadOnlyList<string> Collapse(string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = Array.FindLastIndex(words, w =>
            string.Equals(w, "as", StringComparison.OrdinalIgnoreCase));
        var exprText = at > 0 ? string.Join(' ', words[..at]) : rest;
        var name = at > 0 ? string.Join(' ', words[(at + 1)..]) : "";
        if (rest.Length == 0 || at == 0)
            return Say("Collapse what?");
        if (MintName(name, "machine", out var key, out var display) is { } refusal)
            return Say(refusal);
        return Guarded(() =>
        {
            var built = Collapser.Build(exprText, this);
            var thing = new Material(key, display, MaterialKind.Machine, _here)
            {
                Circuit = built.Circuit,
            };
            thing.Signal("o");
            foreach (var port in built.Ports)
            {
                var wire = thing.Signal(port.Name);
                wire.Value = port.Sample;
                if (port.WireThing is not null && _things.TryGetValue(port.WireThing, out var source))
                    _links.Add(new Link(
                        new End(source.Signal(port.WireSignal!), source, port.WireSignal,
                            $"{source.DisplayName}.{port.WireSignal}"),
                        new End(wire, thing, port.Name, $"{display}.{port.Name}")));
            }
            _things[key] = thing;
            _order.Add(thing);
            _here.Things.Add(thing);
            // The optimizer's work is read out of the difference
            // between the gates a naive build would lay and the gates
            // that survived.
            var nands = built.Circuit.NandCount;
            var count = $"Made {display}, {nands} {(nands == 1 ? "nand" : "nands")}";
            return Spend(built.Requested > nands
                ? $"{count}, distilled from {built.Requested}."
                : $"{count}.");
        });
    }

    /// <summary>copy thing [as name] - a duplicate of a machine: the
    /// same circuit, wires holding what the original's hold, linked to
    /// nothing. It appears here, wherever the original sits.</summary>
    private IReadOnlyList<string> Copy(string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = Array.FindLastIndex(words, w =>
            string.Equals(w, "as", StringComparison.OrdinalIgnoreCase));
        var sourceText = at > 0 ? string.Join(' ', words[..at]) : rest;
        var name = at > 0 ? string.Join(' ', words[(at + 1)..]) : "";
        if (rest.Length == 0 || at == 0)
            return Say("Copy what?");
        if (!TryName(sourceText, out var sourceKey, out _))
            return Say("You can't make sense of that.");
        if (!_things.TryGetValue(sourceKey, out var original))
            return Say(_variables.ContainsKey(sourceKey)
                ? "You can't copy that."
                : $"You don't know the word '{sourceKey}'.");
        if (original.Circuit is not { } circuit)
            return Say("You can't copy that.");
        if (MintName(name, "machine", out var key, out var display) is { } refusal)
            return Say(refusal);
        var (pairs, outputs, ports) = circuit.Encode();
        var clone = MachineCircuit.Decode(pairs, outputs, ports);
        // The copy holds what the original holds, its memory included.
        if (circuit.State is { } state)
            clone.Seed(state);
        var thing = new Material(key, display, MaterialKind.Machine, _here)
        {
            Circuit = clone,
        };
        foreach (var (signalName, wire) in original.Signals)
            thing.Signal(signalName).Value = wire.Value;
        _things[key] = thing;
        _order.Add(thing);
        _here.Things.Add(thing);
        var nands = clone.NandCount;
        return Spend($"Made {display}, {nands} {(nands == 1 ? "nand" : "nands")}.");
    }

    /// <summary>fuse a with b [as name] - welds two linked things into
    /// one machine: every link between them becomes internal wiring,
    /// free of tick delay, and a loop between them becomes memory. The
    /// parts are consumed, their state carries, and every outside link
    /// follows onto the weld's renamed wires.</summary>
    private IReadOnlyList<string> Fuse(string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = FindWord(words, "with");
        if (at <= 0 || at >= words.Length - 1)
            return Say("Fuse what with what?");
        var asAt = Array.FindLastIndex(words, w =>
            string.Equals(w, "as", StringComparison.OrdinalIgnoreCase));
        var secondWords = asAt > at ? words[(at + 1)..asAt] : words[(at + 1)..];
        var name = asAt > at ? string.Join(' ', words[(asAt + 1)..]) : "";
        if (secondWords.Length == 0 || (asAt > at && name.Length == 0))
            return Say("Fuse what with what?");
        var a = Fusable(string.Join(' ', words[..at]), out var refusal);
        if (a is null)
            return Say(refusal);
        var b = Fusable(string.Join(' ', secondWords), out refusal);
        if (b is null)
            return Say(refusal);
        if (a == b)
            return Say("You can't fuse something with itself.");
        if (MintName(name, "machine", out var key, out var display) is { } nameRefusal)
            return Say(nameRefusal);
        return Guarded(() =>
        {
            var result = Fuser.Fuse(a, b, _links);
            var thing = new Material(key, display, MaterialKind.Machine, _here)
            {
                Circuit = result.Circuit,
            };
            foreach (var (wireName, value) in result.WireValues)
                thing.Signal(wireName).Value = value;
            result.Circuit.Seed(result.Seed);
            // Outside links follow onto the weld; the welded ones are
            // gone.
            var rewired = _links
                .Where(l => !result.Spliced.Contains(l))
                .Select(l => new Link(
                    Reend(l.Source, a, b, thing, result),
                    Reend(l.Target, a, b, thing, result)))
                .ToList();
            _links.Clear();
            _links.AddRange(rewired);
            Consume(a);
            Consume(b);
            _things[key] = thing;
            _order.Add(thing);
            _here.Things.Add(thing);
            var nands = result.Circuit.NandCount;
            return Spend($"Made {display}, {nands} {(nands == 1 ? "nand" : "nands")}.");
        });
    }

    /// <summary>scale name n - the machine again, n times over: n
    /// independent replicas in one shell, in place. Replica r's wires
    /// are numbered (ia1, oa1); the original's wires become replica
    /// 1's, links following, and the other replicas arrive as copies -
    /// values, memory and all.</summary>
    private IReadOnlyList<string> Scale(string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2 || words[^1].Length == 0 || !words[^1].All(char.IsAsciiDigit))
            return Say("Scale what, and by how much?");
        if (!long.TryParse(words[^1], out var factor) || factor > int.MaxValue)
            return Say("That would be too much machine.");
        if (!TryName(string.Join(' ', words[..^1]), out var key, out _))
            return Say("Scale what, and by how much?");
        if (!_things.TryGetValue(key, out var original))
            return Say(_variables.ContainsKey(key)
                ? "You can't scale that."
                : $"You don't know the word '{key}'.");
        if (original.Circuit is not { } circuit)
            return Say("You can't scale that.");
        if (original.Home != _here)
            return Say($"{original.DisplayName} isn't here.");
        if (factor < 2)
            return Say("Scale by at least 2.");
        if (circuit.NandCount * factor > 1_000_000)
            return Say("That would be too much machine.");
        var result = Scaler.Scale(original, circuit, (int)factor);
        var thing = new Material(original.Key, original.DisplayName, MaterialKind.Machine, _here)
        {
            Circuit = result.Circuit,
        };
        foreach (var (wireName, value) in result.WireValues)
            thing.Signal(wireName).Value = value;
        if (result.Seed is { } seed)
            result.Circuit.Seed(seed);
        // Links follow onto replica 1.
        var rewired = _links.Select(l => new Link(
            Rescale(l.Source, original, thing, result.Renames),
            Rescale(l.Target, original, thing, result.Renames))).ToList();
        _links.Clear();
        _links.AddRange(rewired);
        Consume(original);
        _things[thing.Key] = thing;
        _order.Add(thing);
        _here.Things.Add(thing);
        var nands = result.Circuit.NandCount;
        return Spend($"Scaled: {nands} {(nands == 1 ? "nand" : "nands")}.");
    }

    private static End Rescale(End end, Material original, Material scaled,
        IReadOnlyDictionary<string, string> renames)
    {
        if (end.Thing != original)
            return end;
        var wire = renames[end.Signal!];
        return new End(scaled.Signal(wire), scaled, wire, $"{scaled.DisplayName}.{wire}");
    }

    /// <summary>One half of a weld: a machine or a nand, present in
    /// this room.</summary>
    private Material? Fusable(string text, out string refusal)
    {
        refusal = "";
        if (!TryName(text, out var key, out _))
        {
            refusal = "You can't make sense of that.";
            return null;
        }
        if (!_things.TryGetValue(key, out var thing))
        {
            refusal = _variables.ContainsKey(key)
                ? $"You can't fuse {key}."
                : $"You don't know the word '{key}'.";
            return null;
        }
        if (thing.Kind is not (MaterialKind.Machine or MaterialKind.Nand))
        {
            refusal = $"You can't fuse {thing.DisplayName}.";
            return null;
        }
        if (thing.Home != _here)
        {
            refusal = $"{thing.DisplayName} isn't here.";
            return null;
        }
        return thing;
    }

    private void Consume(Material thing)
    {
        _things.Remove(thing.Key);
        _order.Remove(thing);
        thing.Home?.Things.Remove(thing);
    }

    private static End Reend(End end, Material a, Material b, Material fused,
        Fuser.Result result)
    {
        if (end.Thing != a && end.Thing != b)
            return end;
        var wire = result.Renames[(end.Thing!, end.Signal!)];
        return new End(fused.Signal(wire), fused, wire, $"{fused.DisplayName}.{wire}");
    }

    /// <summary>know machine - reads its behaviour back as logic over
    /// its inputs, one line per output, best effort: constants read as
    /// themselves, a latch reads as its own recurrence, and what
    /// doesn't rhyme across the bundle - arithmetic - is honestly
    /// beyond knowing.</summary>
    private IReadOnlyList<string> Know(string rest)
    {
        if (!TryName(rest, out var key, out _))
            return Say("Know what?");
        if (!_things.TryGetValue(key, out var thing))
            return Say(_variables.ContainsKey(key)
                ? "You can't know that."
                : $"You don't know the word '{key}'.");
        if (thing.Circuit is not { } circuit)
            return Say("You can't know that.");
        return Spend(Knower.Know(circuit));
    }

    /// <summary>transcend name - the inverse of collapse: the machine
    /// leaves physical space and keeps running in computational space,
    /// in no room, reached only by its name.</summary>
    private IReadOnlyList<string> Transcend(string rest)
    {
        if (!TryName(rest, out var key, out _))
            return Say("Transcend what?");
        if (!_things.TryGetValue(key, out var thing))
            return Say(_variables.ContainsKey(key)
                ? "You can't transcend that."
                : $"You don't know the word '{key}'.");
        if (thing.Kind != MaterialKind.Machine)
            return Say("You can't transcend that.");
        if (thing.Home is null)
            return Say($"{thing.DisplayName} has already transcended.");
        thing.Home.Things.Remove(thing);
        thing.Home = null;
        return Spend("Transcended.");
    }

    /// <summary>One tick of the live graph, two-phase: every gate
    /// computes from current inputs and every link copies its current
    /// source, then everything commits at once. Returns what is heard -
    /// each bell in this room whose watched wire changed; a bell
    /// elsewhere rings unheard.</summary>
    private List<string> Tick()
    {
        foreach (var thing in _order)
        {
            if (thing.Kind != MaterialKind.Nand)
                continue;
            var fold = -1L;
            foreach (var (name, wire) in thing.Signals)
                if (name[0] == 'i')
                    fold &= wire.Value.Bits;
            foreach (var (name, wire) in thing.Signals)
                if (name[0] == 'o')
                {
                    wire.Next = new Value.Int(~fold);
                    wire.Pending = true;
                }
        }
        foreach (var link in _links)
        {
            // A sense's links wait for the observation phase below:
            // observers hear the turn's finished state, not its start.
            if (link.Target.Thing is { } observer && IsSense(observer))
                continue;
            link.Target.Node.Next = link.Source.Node.Value;
            link.Target.Node.Pending = true;
        }
        List<string>? rang = null;
        // Sense wires commit only in the observation phase, so even a
        // hand-written value is heard there.
        foreach (var thing in _order)
        {
            if (IsSense(thing))
                continue;
            foreach (var (_, wire) in thing.Signals)
                Commit(wire);
        }
        foreach (var node in _variables.Values)
            Commit(node);
        // Machines settle after everything commits: their internal
        // ticks are free, and their outputs reach links next tick.
        foreach (var thing in _order)
        {
            if (thing.Circuit is not { } circuit)
                continue;
            var inputs = new long[circuit.Ports.Count];
            for (var i = 0; i < inputs.Length; i++)
                inputs[i] = thing.Signal(circuit.Ports[i]).Value.Bits;
            if (circuit.Eval(inputs) is { } outs)
                for (var i = 0; i < outs.Length; i++)
                    thing.Signal(circuit.Outputs[i].Name).Value = new Value.Int(outs[i]);
            // An oscillator inside is heard starting and stopping, in
            // its own room, like the bell.
            if (circuit.Humming != thing.Humming)
            {
                thing.Humming = circuit.Humming;
                if (thing.Home == _here)
                    (rang ??= new List<string>()).Add(circuit.Humming
                        ? $"{thing.DisplayName} hums."
                        : $"{thing.DisplayName} falls silent.");
            }
        }
        // Senses perceive the end of the turn: bells, gauges, and
        // lamps are observers, not circuit elements, so their links
        // copy only now, after everything has computed - a bell rings
        // the turn its wire truly changed, wherever in the graph the
        // change came from, and a gauge speaks what is, not what was.
        // Computation keeps its one-hop-per-tick clock.
        foreach (var link in _links)
        {
            if (link.Target.Thing is not { } observer || !IsSense(observer))
                continue;
            link.Target.Node.Next = link.Source.Node.Value;
            link.Target.Node.Pending = true;
        }
        foreach (var thing in _order)
        {
            if (!IsSense(thing))
                continue;
            var heard = false;
            foreach (var (name, wire) in thing.Signals)
            {
                if (!Commit(wire) || name[0] != 'i' || thing.Home != _here)
                    continue;
                // A bell rings - once - when a watched wire lands on
                // nonzero; falling silent to zero is not news. A gauge
                // speaks what a wire became, zero included.
                if (thing.Kind == MaterialKind.Bell && wire.Value.Truthy && !heard)
                {
                    heard = true;
                    (rang ??= new List<string>()).Add($"{thing.DisplayName} rings.");
                }
                else if (thing.Kind == MaterialKind.Gauge)
                    (rang ??= new List<string>()).Add($"{thing.DisplayName}: {wire.Value.Print()}.");
            }
        }
        // A button's pulse ends with its turn: the release lands here,
        // after every read - the observation included, so a bell on a
        // button still rings - and the next tick copies the 0.
        foreach (var thing in _order)
            if (thing.Kind == MaterialKind.Button && thing.Pressed)
            {
                thing.Pressed = false;
                thing.Signal("o").Value = new Value.Int(0L);
            }
        return rang ?? new List<string>();
    }

    /// <summary>order a before b / order a after b - repositions a
    /// thing in the world's running order. The circuit is indifferent
    /// - signals cross links one tick per hop regardless - but the
    /// order decides what speaks first when several senses have news
    /// in one turn, and how a room lists its things.</summary>
    private IReadOnlyList<string> Order(string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = FindWord(words, "before");
        var after = false;
        if (at < 0)
        {
            at = FindWord(words, "after");
            after = true;
        }
        if (at <= 0 || at >= words.Length - 1)
            return Say("Order what, before or after what?");
        var a = Orderable(string.Join(' ', words[..at]), out var refusal);
        if (a is null)
            return Say(refusal);
        var b = Orderable(string.Join(' ', words[(at + 1)..]), out refusal);
        if (b is null)
            return Say(refusal);
        if (a == b)
            return Say("You can't order something against itself.");
        _order.Remove(a);
        _order.Insert(_order.IndexOf(b) + (after ? 1 : 0), a);
        // The room's listing follows the world's order, exactly as a
        // reload would rebuild it.
        if (a.Home is { } home)
        {
            home.Things.Clear();
            home.Things.AddRange(_order.Where(t => t.Home == home));
        }
        return Spend("Ordered.");
    }

    private Material? Orderable(string text, out string refusal)
    {
        refusal = "";
        if (!TryName(text, out var key, out _))
        {
            refusal = "You can't make sense of that.";
            return null;
        }
        if (_things.TryGetValue(key, out var thing))
            return thing;
        refusal = _variables.ContainsKey(key)
            ? "You can't order that."
            : $"You don't know the word '{key}'.";
        return null;
    }

    /// <summary>A sense is an observer, not a circuit element: it
    /// perceives the end of the turn.</summary>
    private static bool IsSense(Material thing) =>
        thing.Kind is MaterialKind.Bell or MaterialKind.Gauge or MaterialKind.Lamp;

    private static bool Commit(Wire wire)
    {
        if (!wire.Pending)
            return false;
        wire.Pending = false;
        var next = wire.Next!;
        wire.Next = null;
        if (wire.Value.Equals(next))
            return false;
        wire.Value = next;
        return true;
    }

    // ── Plumbing ──

    private bool Known(string key) =>
        _variables.ContainsKey(key) || _things.ContainsKey(key);

    /// <summary>The name a new thing takes: the given one, or prefixN,
    /// first free. The refusal, or null with the key and display
    /// set.</summary>
    private string? MintName(string name, string prefix, out string key, out string display)
    {
        if (name.Length == 0)
        {
            var n = 1;
            while (Known(prefix + n))
                n++;
            key = display = prefix + n;
            return null;
        }
        if (!TryName(name, out key, out display))
            return "You can't call something that.";
        if (StatementWords.Contains(key))
            return "That word is already spoken for.";
        if (Known(key))
            return "That name is taken.";
        return null;
    }

    /// <summary>An endpoint as parsed: a thing with an optional dotted
    /// signal, or a variable's node.</summary>
    private sealed record EndSpec(Material? Thing, string? Signal, Wire? VarNode, string Key);

    /// <summary>An endpoint of link, unlink, or links: a thing with an
    /// optional dotted signal (wires start with i or o), or a bare
    /// variable - one namespace, so nothing needs disambiguating.</summary>
    private bool TryEndpoint(string text, out EndSpec spec, out string refusal)
    {
        spec = null!;
        refusal = "";
        var dot = text.IndexOf('.');
        var namePart = dot < 0 ? text : text[..dot];
        var signalPart = dot < 0 ? null : text[(dot + 1)..];
        if (!TryName(namePart, out var key, out var display))
        {
            refusal = "You can't make sense of that.";
            return false;
        }
        if (_things.TryGetValue(key, out var thing))
        {
            string? signal = null;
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
            spec = new EndSpec(thing, signal, null, key);
            return true;
        }
        if (_variables.TryGetValue(key, out var node))
        {
            if (signalPart is not null)
            {
                refusal = $"{display} has no wires.";
                return false;
            }
            spec = new EndSpec(null, null, node, key);
            return true;
        }
        refusal = $"You don't know the word '{key}'.";
        return false;
    }

    /// <summary>The spec as a concrete end: a thing's wire (created
    /// now, per create-on-link) with the given fallback signal, or the
    /// variable's own node.</summary>
    private static End ResolveEnd(EndSpec spec, string? fallbackSignal)
    {
        if (spec.Thing is null)
            return new End(spec.VarNode!, null, null, spec.Key);
        var signal = spec.Signal ?? fallbackSignal!;
        return new End(spec.Thing.Signal(signal), spec.Thing, signal,
            $"{spec.Thing.DisplayName}.{signal}");
    }

    /// <summary>Whether a parsed endpoint means this end of a link. A
    /// thing without a signal means any of its wires.</summary>
    private static bool Matches(EndSpec spec, End end) => spec.Thing is null
        ? end.Node == spec.VarNode
        : end.Thing == spec.Thing && (spec.Signal is null || end.Signal == spec.Signal);

    /// <summary>The first input slot nothing drives yet: ia, then ib,
    /// and so on.</summary>
    private string? FirstOpenInput(Material thing)
    {
        for (var c = 'a'; c <= 'z'; c++)
        {
            var sig = "i" + c;
            if (!_links.Any(l => l.Target.Thing == thing && l.Target.Signal == sig))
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
        if (_variables.TryGetValue(key, out var node))
            return node.Value;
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
            ? wire.Value
            : throw new RoadError("You see no such wire.");

    internal Material? Thing(string key) => _things.GetValueOrDefault(key);

    internal bool HasVariable(string key) => _variables.ContainsKey(key);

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

    /// <summary>The first = outside any quoted text that is a
    /// definition's =, not half of a comparison (==, &gt;=, &lt;=).</summary>
    private static int TopLevelEquals(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                quoted = !quoted;
                continue;
            }
            if (line[i] != '=' || quoted)
                continue;
            var operatorHalf = (i + 1 < line.Length && line[i + 1] == '=')
                || (i > 0 && line[i - 1] is '=' or '<' or '>');
            if (!operatorHalf)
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
