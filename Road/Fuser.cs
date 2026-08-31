namespace Lightspeed.Road;

/// <summary>Welds two things - machines and nands - into one machine.
/// Every link between the two becomes internal wiring, settling free
/// of world time; a loop between them becomes memory, or an
/// oscillator, inside the weld. Surviving inputs are renamed ia
/// onward and outputs oa onward, and every wire of both parts maps to
/// a wire of the weld - a welded-away input to the wire of the output
/// that drove it - so outside links can follow. The parts' current
/// state seeds the weld: a set latch stays set.</summary>
internal static class Fuser
{
    internal sealed record Result(
        MachineCircuit Circuit,
        bool[] Seed,
        IReadOnlyDictionary<(Material Thing, string Wire), string> Renames,
        IReadOnlyList<(string Wire, Value Value)> WireValues,
        IReadOnlySet<Link> Spliced);

    /// <summary>One part in circuit form: nodes, port names in port
    /// index order, outputs, and the node state it brings.</summary>
    private sealed record Block(Material Thing, IReadOnlyList<MachineCircuit.Node> Nodes,
        IReadOnlyList<string> Ports, IReadOnlyList<OutputSpec> Outputs, IReadOnlyList<bool> Seed);

    public static Result Fuse(Material a, Material b, IReadOnlyList<Link> links)
    {
        // The upstream part lays first, so a one-way weld keeps its
        // gates in settling order and stays loop-free.
        var aFeedsB = links.Any(l => l.Source.Thing == a && l.Target.Thing == b);
        var bFeedsA = links.Any(l => l.Source.Thing == b && l.Target.Thing == a);
        var (first, second) = bFeedsA && !aFeedsB ? (b, a) : (a, b);
        var blocks = new[] { ToBlock(first), ToBlock(second) };
        var offsets = new[] { 0, blocks[0].Nodes.Count };
        var total = offsets[1] + blocks[1].Nodes.Count;

        // Where each wire lives, in combined node indices.
        var portBits = new Dictionary<(Material, string), int[]>();
        var outputBits = new Dictionary<(Material, string), int[]>();
        for (var blockIndex = 0; blockIndex < 2; blockIndex++)
        {
            var block = blocks[blockIndex];
            var offset = offsets[blockIndex];
            foreach (var output in block.Outputs)
                outputBits[(block.Thing, output.Name)] =
                    output.Bits.Select(bit => bit + offset).ToArray();
            for (var i = 0; i < block.Nodes.Count; i++)
                if (block.Nodes[i] is MachineCircuit.Node.Port p)
                {
                    var wire = (block.Thing, block.Ports[p.Index]);
                    if (!portBits.TryGetValue(wire, out var bits))
                        portBits[wire] = bits = new int[64];
                    bits[p.Bit] = i + offset;
                }
        }

        // The welds: a link between the two whose target is a port and
        // whose source is a port or output becomes internal wiring;
        // any other link between them survives, re-pointed.
        var spliced = new HashSet<Link>();
        var redirect = new Dictionary<int, int>();
        var splicedPorts = new HashSet<(Material, string)>();
        foreach (var link in links)
        {
            if (link.Source.Thing is not { } st || link.Target.Thing is not { } tt)
                continue;
            if (!((st == a && tt == b) || (st == b && tt == a)))
                continue;
            if (!portBits.TryGetValue((tt, link.Target.Signal!), out var targetBits))
                continue;
            var sourceBits =
                outputBits.TryGetValue((st, link.Source.Signal!), out var fromOutput) ? fromOutput
                : portBits.TryGetValue((st, link.Source.Signal!), out var fromPort) ? fromPort
                : null;
            if (sourceBits is null)
                continue;
            spliced.Add(link);
            splicedPorts.Add((tt, link.Target.Signal!));
            for (var bit = 0; bit < 64; bit++)
                redirect[targetBits[bit]] = sourceBits[bit];
        }

        int Follow(int index)
        {
            var steps = 0;
            while (redirect.TryGetValue(index, out var next))
            {
                index = next;
                if (++steps > redirect.Count)
                    throw new RoadError("Those wires chase each other; you can't fuse that.");
            }
            return index;
        }

        // New indices: welded-away port bits vanish, everything else
        // keeps its order.
        var newIndex = new int[total];
        var kept = 0;
        for (var i = 0; i < total; i++)
            newIndex[i] = redirect.ContainsKey(i) ? -1 : kept++;

        // Surviving ports, renamed ia onward in block order.
        var portOrder = new List<(Material Thing, string Wire)>();
        foreach (var block in blocks)
            foreach (var port in block.Ports)
                if (!splicedPorts.Contains((block.Thing, port)))
                    portOrder.Add((block.Thing, port));
        if (portOrder.Count > 26)
            throw new RoadError("That has too many inputs to fuse.");
        var renames = new Dictionary<(Material, string), string>();
        var wireValues = new List<(string, Value)>();
        var newPortIndex = new Dictionary<(Material, string), int>();
        var portNames = new List<string>();
        for (var i = 0; i < portOrder.Count; i++)
        {
            var name = "i" + (char)('a' + i);
            portNames.Add(name);
            newPortIndex[portOrder[i]] = i;
            renames[portOrder[i]] = name;
            wireValues.Add((name, portOrder[i].Thing.Signal(portOrder[i].Wire).Value));
        }

        // Every output of both parts is kept, renamed oa onward - the
        // weld keeps both terminals, so nothing a bell watched is lost.
        var outputSpecs = new List<OutputSpec>();
        var outputCount = 0;
        foreach (var block in blocks)
            foreach (var output in block.Outputs)
            {
                if (outputCount == 26)
                    throw new RoadError("That has too many outputs to fuse.");
                var name = "o" + (char)('a' + outputCount++);
                renames[(block.Thing, output.Name)] = name;
                wireValues.Add((name, block.Thing.Signal(output.Name).Value));
                outputSpecs.Add(new OutputSpec(name,
                    outputBits[(block.Thing, output.Name)]
                        .Select(bit => newIndex[Follow(bit)])
                        .ToArray()));
            }

        // Inert wires - linked into existence, neither port nor output
        // - carry over under the next free names.
        var inertI = portOrder.Count;
        foreach (var block in blocks)
            foreach (var wireName in block.Thing.Signals.Keys)
            {
                if (renames.ContainsKey((block.Thing, wireName))
                    || splicedPorts.Contains((block.Thing, wireName)))
                    continue;
                if (wireName[0] == 'i' && inertI == 26
                    || wireName[0] == 'o' && outputCount == 26)
                    throw new RoadError(wireName[0] == 'i'
                        ? "That has too many inputs to fuse."
                        : "That has too many outputs to fuse.");
                var name = wireName[0] == 'i'
                    ? "i" + (char)('a' + inertI++)
                    : "o" + (char)('a' + outputCount++);
                renames[(block.Thing, wireName)] = name;
                wireValues.Add((name, block.Thing.Signals[wireName].Value));
            }

        // A welded-away port reads as the wire that drove it, live.
        foreach (var link in spliced)
        {
            var source = (link.Source.Thing!, link.Source.Signal!);
            var steps = 0;
            while (!renames.ContainsKey(source))
            {
                var driver = spliced.First(l =>
                    l.Target.Thing == source.Item1 && l.Target.Signal == source.Item2);
                source = (driver.Source.Thing!, driver.Source.Signal!);
                if (++steps > spliced.Count)
                    throw new RoadError("Those wires chase each other; you can't fuse that.");
            }
            renames[(link.Target.Thing!, link.Target.Signal!)] = renames[source];
        }

        // The welded node list, references followed through the welds.
        var nodes = new List<MachineCircuit.Node>(kept);
        var seed = new List<bool>(kept);
        for (var blockIndex = 0; blockIndex < 2; blockIndex++)
        {
            var block = blocks[blockIndex];
            var offset = offsets[blockIndex];
            for (var i = 0; i < block.Nodes.Count; i++)
            {
                if (newIndex[offset + i] < 0)
                    continue;
                nodes.Add(block.Nodes[i] switch
                {
                    MachineCircuit.Node.Gate g => new MachineCircuit.Node.Gate(
                        newIndex[Follow(g.A + offset)], newIndex[Follow(g.B + offset)]),
                    MachineCircuit.Node.Port p => new MachineCircuit.Node.Port(
                        newPortIndex[(block.Thing, block.Ports[p.Index])], p.Bit),
                    var other => other,
                });
                seed.Add(block.Seed[i]);
            }
        }
        return new Result(new MachineCircuit(nodes, outputSpecs, portNames),
            seed.ToArray(), renames, wireValues, spliced);
    }

    private static Block ToBlock(Material thing)
    {
        if (thing.Circuit is not { } circuit)
            return NandBlock(thing);
        var inputs = new long[circuit.Ports.Count];
        for (var i = 0; i < inputs.Length; i++)
            inputs[i] = thing.Signals.TryGetValue(circuit.Ports[i], out var wire)
                ? wire.Value.Bits : 0L;
        return new Block(thing, circuit.Nodes, circuit.Ports, circuit.Outputs,
            circuit.State ?? circuit.ComputePass(inputs));
    }

    /// <summary>A nand thing as a circuit: every i-wire a port, the
    /// and-fold inverted, every o-wire the same output. The weld
    /// freezes its port set - a loose nand grows inputs by linking, a
    /// welded one no longer can - and the output keeps what the thing's
    /// o held, so a hand-wired latch's memory survives.</summary>
    private static Block NandBlock(Material thing)
    {
        var ports = thing.Signals.Keys.Where(k => k[0] == 'i').ToList();
        var outs = thing.Signals.Keys.Where(k => k[0] == 'o').ToList();
        if (outs.Count == 0)
            outs.Add("o");
        var nodes = new List<MachineCircuit.Node>();
        var seed = new List<bool>();

        int Gate(int x, int y)
        {
            nodes.Add(new MachineCircuit.Node.Gate(x, y));
            seed.Add(!(seed[x] && seed[y]));
            return nodes.Count - 1;
        }

        var portBits = new int[ports.Count][];
        for (var p = 0; p < ports.Count; p++)
        {
            portBits[p] = new int[64];
            var bits = thing.Signal(ports[p]).Value.Bits;
            for (var bit = 0; bit < 64; bit++)
            {
                nodes.Add(new MachineCircuit.Node.Port(p, bit));
                seed.Add(((bits >> bit) & 1) != 0);
                portBits[p][bit] = nodes.Count - 1;
            }
        }
        var held = thing.Signal(outs[0]).Value.Bits;
        var outputBits = new int[64];
        for (var bit = 0; bit < 64; bit++)
        {
            if (ports.Count == 0)
            {
                // No inputs: the fold is all high, the output all low.
                nodes.Add(new MachineCircuit.Node.Const(false));
                seed.Add(false);
                outputBits[bit] = nodes.Count - 1;
                continue;
            }
            int gate;
            if (ports.Count == 1)
                gate = Gate(portBits[0][bit], portBits[0][bit]);
            else
            {
                var acc = portBits[0][bit];
                for (var p = 1; p < ports.Count - 1; p++)
                {
                    var half = Gate(acc, portBits[p][bit]);
                    acc = Gate(half, half);
                }
                gate = Gate(acc, portBits[^1][bit]);
            }
            seed[gate] = ((held >> bit) & 1) != 0;
            outputBits[bit] = gate;
        }
        return new Block(thing, nodes, ports,
            outs.Select(o => new OutputSpec(o, outputBits)).ToList(), seed);
    }
}

/// <summary>The machine n times over: n independent replicas of its
/// circuit in one shell. Replica r's wires are numbered - its first
/// input ia-r, its first output oa-r (ia1, oa1, and from the
/// twenty-seventh port onward iaa-r, spreadsheet style) - so scaling a
/// scaled machine stays unambiguous. The original's wires become
/// replica 1's, and every replica starts as a copy: the same port
/// values, the same internal state, a held bit held n times.</summary>
internal static class Scaler
{
    internal sealed record Result(
        MachineCircuit Circuit,
        bool[]? Seed,
        IReadOnlyDictionary<string, string> Renames,
        IReadOnlyList<(string Wire, Value Value)> WireValues);

    public static Result Scale(Material thing, MachineCircuit circuit, int n)
    {
        var ports = circuit.Ports;
        var outputs = circuit.Outputs;
        var state = circuit.State;
        var nodeCount = circuit.Nodes.Count;
        var nodes = new List<MachineCircuit.Node>(nodeCount * n);
        var seed = state is null ? null : new bool[nodeCount * n];
        var portNames = new List<string>(ports.Count * n);
        var outputSpecs = new List<OutputSpec>(outputs.Count * n);
        var renames = new Dictionary<string, string>();
        var wireValues = new List<(string, Value)>();
        for (var r = 1; r <= n; r++)
        {
            var offset = (r - 1) * nodeCount;
            var portBase = (r - 1) * ports.Count;
            foreach (var node in circuit.Nodes)
                nodes.Add(node switch
                {
                    MachineCircuit.Node.Gate g =>
                        new MachineCircuit.Node.Gate(g.A + offset, g.B + offset),
                    MachineCircuit.Node.Port p =>
                        new MachineCircuit.Node.Port(p.Index + portBase, p.Bit),
                    var other => other,
                });
            if (seed is not null)
                Array.Copy(state!, 0, seed, offset, nodeCount);
            for (var i = 0; i < ports.Count; i++)
            {
                var name = "i" + Letters(i) + r;
                portNames.Add(name);
                if (r == 1)
                    renames[ports[i]] = name;
                wireValues.Add((name, thing.Signal(ports[i]).Value));
            }
            for (var i = 0; i < outputs.Count; i++)
            {
                var name = "o" + Letters(i) + r;
                outputSpecs.Add(new OutputSpec(name,
                    outputs[i].Bits.Select(bit => bit + offset).ToArray()));
                if (r == 1)
                    renames[outputs[i].Name] = name;
                wireValues.Add((name, thing.Signal(outputs[i].Name).Value));
            }
        }
        // Inert wires carry over as they are.
        foreach (var wireName in thing.Signals.Keys)
            if (!renames.ContainsKey(wireName))
            {
                renames[wireName] = wireName;
                wireValues.Add((wireName, thing.Signals[wireName].Value));
            }
        return new Result(new MachineCircuit(nodes, outputSpecs, portNames),
            seed, renames, wireValues);
    }

    /// <summary>0 to a, 25 to z, 26 to aa: the spreadsheet
    /// letters.</summary>
    private static string Letters(int index)
    {
        var s = "";
        for (var i = index; i >= 0; i = i / 26 - 1)
            s = (char)('a' + i % 26) + s;
        return s;
    }
}
