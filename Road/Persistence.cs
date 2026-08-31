using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lightspeed.Road;

// The world document: rooms, things, variables, links, the clock. The
// format is versioned from day one and evolves additively - old worlds
// must keep opening. Source-generated JSON per house rules; no
// reflection near user data.

internal sealed class WorldDoc
{
    public int Version { get; set; } = WorldStore.CurrentVersion;
    public ulong Ticks { get; set; }
    public int Here { get; set; }
    public List<RoomDoc> Rooms { get; set; } = new();
    public List<VariableDoc> Variables { get; set; } = new();
    public List<ThingDoc> Things { get; set; } = new();
    public List<LinkDoc> Links { get; set; } = new();
}

internal sealed class RoomDoc
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public Dictionary<string, int> Exits { get; set; } = new();
}

internal sealed class VariableDoc
{
    public string Key { get; set; } = "";
    public ValueDoc Value { get; set; } = new();
}

internal sealed class ThingDoc
{
    public string Key { get; set; } = "";
    public string Display { get; set; } = "";
    public string Kind { get; set; } = "";
    public int? Home { get; set; }
    public List<SignalDoc> Signals { get; set; } = new();
    public CircuitDoc? Circuit { get; set; }
}

internal sealed class SignalDoc
{
    public string Name { get; set; } = "";
    public ValueDoc Value { get; set; } = new();
}

/// <summary>A value as spelled on disk: K is the kind (i, r, t), V the
/// invariant spelling - a string either way, so a decimal keeps its
/// scale and nothing depends on JSON number parsing.</summary>
internal sealed class ValueDoc
{
    public string K { get; set; } = "i";
    public string V { get; set; } = "0";

    public static ValueDoc From(Value value) => value switch
    {
        Value.Int i => new ValueDoc { K = "i", V = i.Number.ToString(CultureInfo.InvariantCulture) },
        Value.Real r => new ValueDoc { K = "r", V = r.Number.ToString(CultureInfo.InvariantCulture) },
        Value.Text t => new ValueDoc { K = "t", V = t.Content },
        _ => new ValueDoc { K = "op", V = ((Value.Op)value).Symbol },
    };

    public Value ToValue() => K switch
    {
        "i" => new Value.Int(long.Parse(V, CultureInfo.InvariantCulture)),
        "r" => new Value.Real(decimal.Parse(V, CultureInfo.InvariantCulture)),
        "t" => new Value.Text(V),
        "op" => new Value.Op(V),
        _ => throw new FormatException($"unknown value kind '{K}'"),
    };
}

internal sealed class LinkDoc
{
    public EndDoc Source { get; set; } = new();
    public EndDoc Target { get; set; } = new();
}

/// <summary>An end by name: a thing's wire when Signal is set, a
/// variable when it is null.</summary>
internal sealed class EndDoc
{
    public string Key { get; set; } = "";
    public string? Signal { get; set; }
}

internal sealed class CircuitDoc
{
    public int[] Nodes { get; set; } = Array.Empty<int>();

    /// <summary>Version 1's single anonymous output, read as o; never
    /// written since.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? Output { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<OutputDoc>? Outputs { get; set; }

    public string[] Ports { get; set; } = Array.Empty<string>();

    /// <summary>A cyclic circuit's node state, packed bit per node,
    /// base64 - where a latch's memory lives between sessions. Absent
    /// for acyclic circuits, whose state is recomputed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? State { get; set; }
}

internal sealed class OutputDoc
{
    public string Name { get; set; } = "o";
    public int[] Bits { get; set; } = Array.Empty<int>();
}

/// <summary>A machine alone, as a .rm file carries it: circuit,
/// wires, memory. Links stay behind - they are the world's, not the
/// machine's.</summary>
internal sealed class MachineDoc
{
    public int Version { get; set; } = MachineStore.CurrentVersion;
    public string Name { get; set; } = "machine";
    public CircuitDoc Circuit { get; set; } = new();
    public List<SignalDoc> Signals { get; set; } = new();
}

[JsonSourceGenerationOptions]
[JsonSerializable(typeof(WorldDoc))]
[JsonSerializable(typeof(MachineDoc))]
internal sealed partial class WorldJsonContext : JsonSerializerContext
{
}

/// <summary>Reads and writes .rm machine files, atomically, the way
/// worlds are written. Also the shelf's cheap gate count, read
/// straight off a document.</summary>
internal static class MachineStore
{
    public const int CurrentVersion = 1;

    public static void Save(MachineDoc doc, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = JsonSerializer.Serialize(doc, WorldJsonContext.Default.MachineDoc);
        var staging = path + ".tmp";
        File.WriteAllText(staging, json);
        File.Move(staging, path, overwrite: true);
    }

    public static (MachineDoc? Doc, string? Refusal) Open(string path)
    {
        try
        {
            var doc = JsonSerializer.Deserialize(File.ReadAllText(path),
                WorldJsonContext.Default.MachineDoc) ?? throw new FormatException("empty file");
            if (doc.Version > CurrentVersion)
                return (null, "That machine was written by a newer Road.");
            return (doc, null);
        }
        catch (Exception)
        {
            return (null, "That file couldn't be read as a machine.");
        }
    }

    /// <summary>Gates are the node pairs whose first half is a node
    /// index rather than a marker.</summary>
    public static int GateCount(CircuitDoc circuit)
    {
        var count = 0;
        for (var i = 0; i < circuit.Nodes.Length; i += 2)
            if (circuit.Nodes[i] >= 0)
                count++;
        return count;
    }
}

/// <summary>Reads and writes world files. A save is atomic - written
/// beside the file and moved over it, so a half-written world is never
/// what the next launch finds. A file that cannot be read is set aside
/// rather than clobbered; a file from a newer Road is left exactly as
/// it is, with saving disabled.</summary>
internal static class WorldStore
{
    // 2: a circuit's outputs are named (Outputs), where version 1 had
    // the one anonymous Output.
    public const int CurrentVersion = 2;

    public static (World World, string? Warning, bool CanSave) Open(string path)
    {
        if (!File.Exists(path))
            return (new World(), null, true);
        try
        {
            var doc = JsonSerializer.Deserialize(File.ReadAllText(path),
                WorldJsonContext.Default.WorldDoc) ?? throw new FormatException("empty file");
            if (doc.Version > CurrentVersion)
                return (new World(),
                    "This world was written by a newer Road; nothing here will be saved.", false);
            return (World.FromDoc(doc), null, true);
        }
        catch (Exception)
        {
            try
            {
                File.Move(path, $"{path}.bad-{Guid.NewGuid():N}");
            }
            catch (Exception)
            {
                // If even setting it aside fails, saving over it is the
                // remaining option; the warning still says what happened.
            }
            return (new World(),
                "The world file couldn't be read; it was set aside, and this is a fresh one.", true);
        }
    }

    public static void Save(World world, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = JsonSerializer.Serialize(world.ToDoc(), WorldJsonContext.Default.WorldDoc);
        var staging = path + ".tmp";
        File.WriteAllText(staging, json);
        File.Move(staging, path, overwrite: true);
    }
}

public sealed partial class World
{
    internal WorldDoc ToDoc()
    {
        // Every room is reachable from here: exits are dug both ways
        // and never deleted.
        var rooms = new List<Room>();
        var index = new Dictionary<Room, int>();
        var queue = new Queue<Room>();
        index[_here] = 0;
        rooms.Add(_here);
        queue.Enqueue(_here);
        while (queue.Count > 0)
            foreach (var exit in queue.Dequeue().Exits.Values)
                if (index.TryAdd(exit, rooms.Count))
                {
                    rooms.Add(exit);
                    queue.Enqueue(exit);
                }
        var doc = new WorldDoc { Ticks = _ticks, Here = 0 };
        doc.Rooms.AddRange(rooms.Select(room => new RoomDoc
        {
            Name = room.Name,
            Description = room.Description,
            Exits = room.Exits.ToDictionary(e => Word(e.Key), e => index[e.Value]),
        }));
        doc.Variables.AddRange(_variables.Select(v => new VariableDoc
        {
            Key = v.Key,
            Value = ValueDoc.From(v.Value.Value),
        }));
        doc.Things.AddRange(_order.Select(thing => new ThingDoc
        {
            Key = thing.Key,
            Display = thing.DisplayName,
            Kind = KindName(thing.Kind),
            Home = thing.Home is { } home ? index[home] : null,
            Signals = thing.Signals
                .Select(s => new SignalDoc { Name = s.Key, Value = ValueDoc.From(s.Value.Value) })
                .ToList(),
            Circuit = thing.Circuit is { } circuit ? EncodeCircuit(circuit) : null,
        }));
        doc.Links.AddRange(_links.Select(link => new LinkDoc
        {
            Source = EncodeEnd(link.Source),
            Target = EncodeEnd(link.Target),
        }));
        return doc;
    }

    internal static World FromDoc(WorldDoc doc)
    {
        var world = new World();
        var rooms = doc.Rooms
            .Select(r => new Room(r.Name) { Description = r.Description })
            .ToList();
        for (var i = 0; i < rooms.Count; i++)
            foreach (var (word, target) in doc.Rooms[i].Exits)
                rooms[i].Exits[ParseDirection(word)
                    ?? throw new FormatException($"unknown direction '{word}'")] = rooms[target];
        world._here = rooms[doc.Here];
        world._ticks = doc.Ticks;
        foreach (var variable in doc.Variables)
            world._variables[variable.Key] = new Wire { Value = variable.Value.ToValue() };
        foreach (var thingDoc in doc.Things)
        {
            var home = thingDoc.Home is { } h ? rooms[h] : null;
            var thing = new Material(thingDoc.Key, thingDoc.Display, ParseKind(thingDoc.Kind), home)
            {
                Circuit = thingDoc.Circuit is { } c ? DecodeCircuit(c) : null,
            };
            foreach (var signal in thingDoc.Signals)
                thing.Signal(signal.Name).Value = signal.Value.ToValue();
            world._things[thing.Key] = thing;
            world._order.Add(thing);
            home?.Things.Add(thing);
        }
        foreach (var link in doc.Links)
            world._links.Add(new Link(world.DecodeEnd(link.Source), world.DecodeEnd(link.Target)));
        return world;
    }

    private static EndDoc EncodeEnd(End end) => end.Thing is { } thing
        ? new EndDoc { Key = thing.Key, Signal = end.Signal }
        : new EndDoc { Key = end.Label };

    private End DecodeEnd(EndDoc end)
    {
        if (end.Signal is { } signal)
        {
            var thing = _things[end.Key];
            return new End(thing.Signal(signal), thing, signal,
                $"{thing.DisplayName}.{signal}");
        }
        return new End(_variables[end.Key], null, null, end.Key);
    }

    private static CircuitDoc EncodeCircuit(MachineCircuit circuit)
    {
        var (pairs, outputs, ports) = circuit.Encode();
        return new CircuitDoc
        {
            Nodes = pairs,
            Outputs = outputs.Select(o => new OutputDoc { Name = o.Name, Bits = o.Bits }).ToList(),
            Ports = ports,
            State = circuit.Cyclic && circuit.State is { } state ? PackState(state) : null,
        };
    }

    private static MachineCircuit DecodeCircuit(CircuitDoc c)
    {
        var circuit = MachineCircuit.Decode(c.Nodes, DecodeOutputs(c), c.Ports);
        if (c.State is { } packed)
            circuit.Seed(UnpackState(packed, c.Nodes.Length / 2));
        return circuit;
    }

    /// <summary>The machine as a document to carry out of the world -
    /// or the refusal, in the asking verb's words. The snapshot is
    /// taken now; a dialog between here and the file changes
    /// nothing.</summary>
    internal (MachineDoc? Doc, string? Refusal) ExportMachine(string rest, string verb)
    {
        if (!TryName(rest, out var key, out _))
            return (null, $"{verb} what?");
        if (!_things.TryGetValue(key, out var thing))
            return (null, _variables.ContainsKey(key)
                ? $"You can't {verb.ToLowerInvariant()} that."
                : $"You don't know the word '{key}'.");
        if (thing.Circuit is not { } circuit)
            return (null, $"You can't {verb.ToLowerInvariant()} that.");
        return (new MachineDoc
        {
            Name = thing.DisplayName,
            Circuit = EncodeCircuit(circuit),
            Signals = thing.Signals
                .Select(s => new SignalDoc { Name = s.Key, Value = ValueDoc.From(s.Value.Value) })
                .ToList(),
        }, null);
    }

    /// <summary>A carried machine appears here, linked to nothing,
    /// under its own name when it is free and a minted one when not.
    /// Spends the turn - matter arrived.</summary>
    internal IReadOnlyList<string> ImportMachine(MachineDoc doc)
    {
        if (MintName(doc.Name, "machine", out var key, out var display) is not null)
            MintName("", "machine", out key, out display);
        Material thing;
        try
        {
            thing = new Material(key, display, MaterialKind.Machine, _here)
            {
                Circuit = DecodeCircuit(doc.Circuit),
            };
            foreach (var signal in doc.Signals)
                thing.Signal(signal.Name).Value = signal.Value.ToValue();
        }
        catch (Exception e) when (e is FormatException or OverflowException)
        {
            return Say("That machine doesn't make sense.");
        }
        _things[key] = thing;
        _order.Add(thing);
        _here.Things.Add(thing);
        var nands = thing.Circuit!.NandCount;
        return Spend($"Imported {display}, {nands} {(nands == 1 ? "nand" : "nands")}.");
    }

    private static string PackState(bool[] state)
    {
        var bytes = new byte[(state.Length + 7) / 8];
        for (var i = 0; i < state.Length; i++)
            if (state[i])
                bytes[i / 8] |= (byte)(1 << (i % 8));
        return Convert.ToBase64String(bytes);
    }

    private static bool[] UnpackState(string packed, int count)
    {
        var bytes = Convert.FromBase64String(packed);
        var state = new bool[count];
        for (var i = 0; i < count; i++)
            state[i] = i / 8 < bytes.Length && (bytes[i / 8] & (1 << (i % 8))) != 0;
        return state;
    }

    /// <summary>The named outputs, or version 1's bare Output as o. A
    /// malformed width is a FormatException, so the file is set aside
    /// at open rather than crashing a later tick.</summary>
    private static OutputSpec[] DecodeOutputs(CircuitDoc c)
    {
        var outputs = c.Outputs is { Count: > 0 }
            ? c.Outputs.Select(o => new OutputSpec(o.Name, o.Bits)).ToArray()
            : new[] { new OutputSpec("o", c.Output ?? Array.Empty<int>()) };
        foreach (var output in outputs)
            if (output.Bits.Length != 64)
                throw new FormatException($"output '{output.Name}' is not 64 bits");
        return outputs;
    }

    private static string KindName(MaterialKind kind) => kind switch
    {
        MaterialKind.Nand => "nand",
        MaterialKind.Lever => "lever",
        MaterialKind.Bell => "bell",
        MaterialKind.Lamp => "lamp",
        MaterialKind.Button => "button",
        MaterialKind.Panel => "panel",
        MaterialKind.Gauge => "gauge",
        _ => "machine",
    };

    private static MaterialKind ParseKind(string name) => name switch
    {
        "nand" => MaterialKind.Nand,
        "lever" => MaterialKind.Lever,
        "bell" => MaterialKind.Bell,
        "lamp" => MaterialKind.Lamp,
        "button" => MaterialKind.Button,
        "panel" => MaterialKind.Panel,
        "gauge" => MaterialKind.Gauge,
        "machine" => MaterialKind.Machine,
        _ => throw new FormatException($"unknown kind '{name}'"),
    };
}
