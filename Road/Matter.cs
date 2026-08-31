namespace Lightspeed.Road;

/// <summary>What a material thing can be. A closed set, switched
/// exhaustively: the nand is the quantum, and the lever, bell, and
/// lamp are the I/O vocabulary - a lever drives a wire, a bell
/// announces when its wire changes, a lamp reports its level when
/// looked at.</summary>
internal enum MaterialKind
{
    Nand,
    Lever,
    Bell,
    Lamp,
}

/// <summary>One signal: a 64-wire bundle. Two-phase - during a tick
/// everything reads before anything commits, so feedback settles or
/// oscillates and both are legitimate.</summary>
internal sealed class Wire
{
    public long Value;
    public long Next;
    public bool Pending;
}

/// <summary>A material thing. Unlike a variable it sits in a room and
/// is perceived there. Its signals are named wires - inputs start with
/// i, outputs with o - created by linking, never by reading.</summary>
internal sealed class Material
{
    public Material(string key, string displayName, MaterialKind kind, Room home)
    {
        Key = key;
        DisplayName = displayName;
        Kind = kind;
        Home = home;
        // A lever always has its handle.
        if (kind == MaterialKind.Lever)
            Signal("o");
    }

    public string Key { get; }

    public string DisplayName { get; }

    public MaterialKind Kind { get; }

    public Room Home { get; }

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
        _ => "a lamp",
    };

    /// <summary>Every input wire folded together with or - what a lamp
    /// shows and a look reports as the thing's input level.</summary>
    public long InputsOr()
    {
        var fold = 0L;
        foreach (var (name, wire) in Signals)
            if (name[0] == 'i')
                fold |= wire.Value;
        return fold;
    }
}

/// <summary>One wire of the world: a source signal feeding a target
/// signal, copied every tick. A target signal takes one link at
/// most.</summary>
internal sealed record Link(Material Source, string SourceSignal, Material Target, string TargetSignal);
