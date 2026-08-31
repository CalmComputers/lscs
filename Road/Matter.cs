namespace Lightspeed.Road;

/// <summary>What a material thing can be. A closed set, switched
/// exhaustively: the nand is the quantum, and the lever, bell, and
/// lamp are the I/O vocabulary - a lever drives a wire, a bell
/// announces when a watched node changes, a lamp reports its level
/// when looked at.</summary>
internal enum MaterialKind
{
    Nand,
    Lever,
    Bell,
    Lamp,
    Machine,
    Button,
    Panel,
    Gauge,
}

/// <summary>One node of the world's dataflow graph: a thing's wire or
/// a variable. It carries a value - on a wire usually an int, read as
/// a 64-wire bundle - and commits two-phase: during a tick everything
/// reads before anything lands, so feedback settles or oscillates and
/// both are legitimate.</summary>
internal sealed class Wire
{
    public Value Value = new Value.Int(0);
    public Value? Next;
    public bool Pending;
}

/// <summary>A material thing. Unlike a variable it sits in a room and
/// is perceived there. Its signals are named wires - inputs start with
/// i, outputs with o - created by linking, never by reading.</summary>
internal sealed class Material
{
    public Material(string key, string displayName, MaterialKind kind, Room? home)
    {
        Key = key;
        DisplayName = displayName;
        Kind = kind;
        Home = home;
        // A lever has its handle, a button its contact, a panel its
        // readout: born with o.
        if (kind is MaterialKind.Lever or MaterialKind.Button or MaterialKind.Panel)
            Signal("o");
    }

    /// <summary>Settable for rename; the world moves its dictionary
    /// entry and relabels links in the same act.</summary>
    public string Key { get; set; }

    public string DisplayName { get; set; }

    public MaterialKind Kind { get; }

    /// <summary>Where it sits - null once transcended: dismissed back
    /// into computational space, in no room, still running.</summary>
    public Room? Home { get; set; }

    /// <summary>A machine's compiled insides; null for every other
    /// kind.</summary>
    public MachineCircuit? Circuit { get; init; }

    /// <summary>Whether its circuit was heard humming last tick, so
    /// the change is spoken once.</summary>
    public bool Humming;

    /// <summary>A pressed button's pulse is live this turn; the tick's
    /// end releases it. Never saved - a pulse cannot outlast its
    /// turn.</summary>
    public bool Pressed;

    /// <summary>Sorted so listings and computations read in one stable
    /// order: the inputs, then the outputs.</summary>
    public SortedDictionary<string, Wire> Signals { get; } = new(StringComparer.Ordinal);

    public Wire Signal(string name) =>
        Signals.TryGetValue(name, out var wire) ? wire : Signals[name] = new Wire();

    public string KindWord => Kind switch
    {
        MaterialKind.Nand => "a nand",
        MaterialKind.Lever => "a lever",
        MaterialKind.Bell => "a bell",
        MaterialKind.Lamp => "a lamp",
        MaterialKind.Button => "a button",
        MaterialKind.Panel => "a panel",
        MaterialKind.Gauge => "a gauge",
        _ => "a machine",
    };
}

/// <summary>One end of a link: the node, and how to say it - a wire as
/// thing.signal, a variable as its bare name.</summary>
internal sealed record End(Wire Node, Material? Thing, string? Signal, string Label);

/// <summary>A wire of the world: a source node feeding a target node,
/// copied every tick. A target node takes one link at most.</summary>
internal sealed record Link(End Source, End Target);
