namespace Lightspeed.Road;

/// <summary>A named output of a machine: the wire it lands on, and the
/// node index of each of its 64 bits.</summary>
internal sealed record OutputSpec(string Name, int[] Bits);

/// <summary>A machine's insides: a real nand network. Collapse builds
/// it acyclic - nodes in creation order, every gate referencing
/// earlier ones, one index-order sweep settling it - while a weld may
/// close a loop, which is how memory and oscillators get inside.
/// Either way a machine burns its internal ticks without spending
/// world time, as any expression may.</summary>
internal sealed class MachineCircuit
{
    internal abstract record Node
    {
        public sealed record Const(bool High) : Node;
        public sealed record Port(int Index, int Bit) : Node;
        public sealed record Gate(int A, int B) : Node;
    }

    private const int SettleCap = 256;

    private readonly IReadOnlyList<Node> _nodes;
    private readonly bool _cyclic;
    private bool[]? _buffer;
    private bool[]? _next;
    private long[]? _lastInputs;

    public MachineCircuit(IReadOnlyList<Node> nodes, IReadOnlyList<OutputSpec> outputs,
        IReadOnlyList<string> ports)
    {
        _nodes = nodes;
        Outputs = outputs;
        Ports = ports;
        for (var i = 0; i < nodes.Count; i++)
            if (nodes[i] is Node.Gate gate && (gate.A >= i || gate.B >= i))
                _cyclic = true;
    }

    /// <summary>The input port names, in port index order.</summary>
    public IReadOnlyList<string> Ports { get; }

    /// <summary>The nodes, for welding into a larger machine.</summary>
    public IReadOnlyList<Node> Nodes => _nodes;

    /// <summary>Whether a gate feeds an earlier one - the welded shape
    /// that can hold memory, settled by passes rather than one
    /// sweep.</summary>
    public bool Cyclic => _cyclic;

    /// <summary>True after an evaluation hit the settle cap: an
    /// oscillator is inside, churning on from where it stopped.</summary>
    public bool Humming { get; private set; }

    /// <summary>The internal node state - where a cyclic circuit's
    /// memory lives; recomputable for an acyclic one. Null before the
    /// first evaluation or seeding.</summary>
    public bool[]? State => _buffer;

    /// <summary>Adopt internal state: a loaded latch's held bit, a
    /// copy's, a weld's. Ignored when it does not fit the nodes.</summary>
    public void Seed(bool[] state)
    {
        if (state.Length == _nodes.Count)
            _buffer = (bool[])state.Clone();
    }

    /// <summary>The outputs, in the order <see cref="Eval"/> answers
    /// them. Collapse makes one, o; fusing is what makes more.</summary>
    public IReadOnlyList<OutputSpec> Outputs { get; }

    public int NandCount => _nodes.Count(n => n is Node.Gate);

    /// <summary>The circuit as flat arrays, for the world document:
    /// two ints per node - a gate's two operands, (-1, level) for a
    /// constant, (-2, port*64+bit) for a port bit.</summary>
    public (int[] Pairs, OutputSpec[] Outputs, string[] Ports) Encode()
    {
        var pairs = new int[_nodes.Count * 2];
        for (var i = 0; i < _nodes.Count; i++)
        {
            (pairs[i * 2], pairs[i * 2 + 1]) = _nodes[i] switch
            {
                Node.Const c => (-1, c.High ? 1 : 0),
                Node.Port p => (-2, p.Index * 64 + p.Bit),
                Node.Gate g => (g.A, g.B),
                _ => (-1, 0),
            };
        }
        var outputs = Outputs
            .Select(o => new OutputSpec(o.Name, (int[])o.Bits.Clone()))
            .ToArray();
        return (pairs, outputs, Ports.ToArray());
    }

    public static MachineCircuit Decode(int[] pairs, IReadOnlyList<OutputSpec> outputs,
        string[] ports)
    {
        var nodes = new List<Node>(pairs.Length / 2);
        for (var i = 0; i < pairs.Length; i += 2)
            nodes.Add(pairs[i] switch
            {
                -1 => new Node.Const(pairs[i + 1] != 0),
                -2 => new Node.Port(pairs[i + 1] / 64, pairs[i + 1] % 64),
                _ => new Node.Gate(pairs[i], pairs[i + 1]),
            });
        return new MachineCircuit(nodes, outputs, ports);
    }

    /// <summary>Evaluate against the port values - one long per
    /// output, in <see cref="Outputs"/> order - or return null when
    /// they match the last evaluation and nothing can have changed. An
    /// acyclic circuit settles in one index-order sweep. A cyclic one
    /// runs passes - each is one two-phase tick of the hand-wired
    /// original, time compressed - until a pass changes nothing;
    /// hitting the cap instead is the hum, and the churn resumes from
    /// here next tick, so a humming circuit is never skipped.</summary>
    public long[]? Eval(long[] inputs)
    {
        if (!Humming && _lastInputs is not null && inputs.SequenceEqual(_lastInputs))
            return null;
        _lastInputs = inputs;
        var v = _buffer ??= new bool[_nodes.Count];
        if (!_cyclic)
        {
            for (var i = 0; i < _nodes.Count; i++)
                v[i] = Compute(_nodes[i], v, inputs);
            return Read(v);
        }
        var next = _next ??= new bool[_nodes.Count];
        var passes = 0;
        bool changed;
        do
        {
            changed = false;
            for (var i = 0; i < _nodes.Count; i++)
            {
                var value = Compute(_nodes[i], v, inputs);
                next[i] = value;
                changed |= value != v[i];
            }
            (v, next) = (next, v);
            passes++;
        }
        while (changed && passes < SettleCap);
        (_buffer, _next) = (v, next);
        Humming = changed;
        return Read(v);
    }

    /// <summary>One settling sweep from the given port values, off the
    /// live state: the seed of a machine that has never run.</summary>
    public bool[] ComputePass(long[] inputs)
    {
        var v = new bool[_nodes.Count];
        for (var i = 0; i < _nodes.Count; i++)
            v[i] = Compute(_nodes[i], v, inputs);
        return v;
    }

    private static bool Compute(Node node, bool[] v, long[] inputs) => node switch
    {
        Node.Const c => c.High,
        Node.Port p => ((inputs[p.Index] >> p.Bit) & 1) != 0,
        Node.Gate g => !(v[g.A] && v[g.B]),
        _ => false,
    };

    private long[] Read(bool[] v)
    {
        var result = new long[Outputs.Count];
        for (var o = 0; o < Outputs.Count; o++)
        {
            var bits = Outputs[o].Bits;
            for (var bit = 0; bit < 64; bit++)
                if (v[bits[bit]])
                    result[o] |= 1L << bit;
        }
        return result;
    }
}

/// <summary>Compiles an expression into a machine. Every operator
/// becomes its textbook nand network - the ripple-carry adder, the
/// shift-add multiplier, the restoring divider with its sign handling,
/// the comparators - and only ints may enter: a real or a text refuses,
/// as decimal never collapses. Each distinct free name or dotted wire
/// becomes an input port (ia, ib, ... by first appearance): a name's
/// port holds the value sampled now, per independence; a dotted wire's
/// port arrives pre-linked to that wire instead.</summary>
internal static class Collapser
{
    internal sealed record PortSpec(string Name, Value Sample, string? WireThing, string? WireSignal);

    /// <summary>Requested counts the gates a naive build would have
    /// laid; the speech reads the optimizer's work out of the
    /// difference.</summary>
    internal sealed record Result(MachineCircuit Circuit, IReadOnlyList<PortSpec> Ports,
        int Requested);

    public static Result Build(string source, World world)
    {
        var expr = Expressions.Parse(source, world);
        var builder = new Builder(world);
        // A lone operator collapses to its general machine: fresh
        // ports for its operands, nothing sampled.
        var bits = expr is Expressions.Expr.Lit { Value: Value.Op op }
            ? builder.EmitOperator(op.Symbol)
            : builder.Emit(expr);
        var (nodes, output) = Sweep(builder.Nodes, bits);
        return new Result(
            new MachineCircuit(nodes, new[] { new OutputSpec("o", output) },
                builder.Ports.Select(p => p.Name).ToList()),
            builder.Ports, builder.Requested);
    }

    /// <summary>Dead-gate elimination: only what an output bit reaches
    /// survives, so a masked-off carry chain vanishes. Ports keep
    /// their places in the port list even when every node of theirs is
    /// swept.</summary>
    private static (List<MachineCircuit.Node> Nodes, int[] Output) Sweep(
        List<MachineCircuit.Node> nodes, int[] bits)
    {
        var live = new bool[nodes.Count];
        var pending = new Stack<int>(bits);
        while (pending.Count > 0)
        {
            var i = pending.Pop();
            if (live[i])
                continue;
            live[i] = true;
            if (nodes[i] is MachineCircuit.Node.Gate gate)
            {
                pending.Push(gate.A);
                pending.Push(gate.B);
            }
        }
        var map = new int[nodes.Count];
        var kept = new List<MachineCircuit.Node>();
        for (var i = 0; i < nodes.Count; i++)
        {
            if (!live[i])
                continue;
            map[i] = kept.Count;
            kept.Add(nodes[i] is MachineCircuit.Node.Gate g
                ? new MachineCircuit.Node.Gate(map[g.A], map[g.B])
                : nodes[i]);
        }
        return (kept, bits.Select(bit => map[bit]).ToArray());
    }

    private sealed class Builder
    {
        private readonly World _world;
        private readonly Dictionary<string, int[]> _portBits = new();
        private readonly Dictionary<(int, int), int> _gates = new();
        private int _low = -1;
        private int _high = -1;

        public Builder(World world) => _world = world;

        public List<MachineCircuit.Node> Nodes { get; } = new();

        public List<PortSpec> Ports { get; } = new();

        /// <summary>Gates requested of the quantum - what a naive
        /// build would have laid, one per call.</summary>
        public int Requested { get; private set; }

        // ── The expression, bit by bit ──

        public int[] Emit(Expressions.Expr expr)
        {
            switch (expr)
            {
                case Expressions.Expr.Lit lit:
                    if (lit.Value is not Value.Int number)
                        throw new RoadError($"You can't collapse {lit.Value.Kind}.");
                    return ConstBits(number.Number);
                case Expressions.Expr.Name name:
                    return PortFor(name.Key, null);
                case Expressions.Expr.Signal signal:
                    return PortFor(signal.ThingKey, signal.Wire);
                case Expressions.Expr.Negate negate:
                    return Negate(Emit(negate.Operand));
                case Expressions.Expr.Invert invert:
                    return Emit(invert.Operand).Select(Not).ToArray();
                case Expressions.Expr.Binary binary:
                    var left = Emit(binary.Left);
                    var right = Emit(binary.Right);
                    return binary.Op switch
                    {
                        "+" => Add(left, right, Low()).Sum,
                        "-" => Add(left, right.Select(Not).ToArray(), High()).Sum,
                        "*" => Multiply(left, right),
                        "/" => Divide(left, right),
                        "nand" => Zip(left, right, Nand),
                        "nor" => Zip(left, right, Nor),
                        "and" => Zip(left, right, And),
                        "or" => Zip(left, right, Or),
                        "xor" => Zip(left, right, Xor),
                        _ => Compare(binary.Op, left, right),
                    };
                default:
                    throw new RoadError("You can't make sense of that.");
            }
        }

        /// <summary>The circuit of a bare operator: its operands as
        /// fresh, unsampled ports.</summary>
        public int[] EmitOperator(string symbol)
        {
            var a = FreePort();
            if (symbol == "not")
                return a.Select(Not).ToArray();
            var b = FreePort();
            return symbol switch
            {
                "+" => Add(a, b, Low()).Sum,
                "-" => Add(a, b.Select(Not).ToArray(), High()).Sum,
                "*" => Multiply(a, b),
                "/" => Divide(a, b),
                "nand" => Zip(a, b, Nand),
                "nor" => Zip(a, b, Nor),
                "and" => Zip(a, b, And),
                "or" => Zip(a, b, Or),
                "xor" => Zip(a, b, Xor),
                _ => Compare(symbol, a, b),
            };
        }

        private int[] FreePort() =>
            MintPort(new PortSpec("i" + (char)('a' + Ports.Count), new Value.Int(0), null, null));

        private int[] MintPort(PortSpec spec)
        {
            var index = Ports.Count;
            Ports.Add(spec);
            var bits = new int[64];
            for (var bit = 0; bit < 64; bit++)
            {
                Nodes.Add(new MachineCircuit.Node.Port(index, bit));
                bits[bit] = Nodes.Count - 1;
            }
            return bits;
        }

        private int[] PortFor(string key, string? signal)
        {
            var id = signal is null ? key : key + "." + signal;
            if (_portBits.TryGetValue(id, out var known))
                return known;
            if (Ports.Count == 26)
                throw new RoadError("That has too many inputs to collapse.");
            Value sample;
            string? wireThing = null;
            string? wireSignal = null;
            if (signal is null)
            {
                sample = _world.ResolveWord(key)
                    ?? throw new RoadError($"You don't know the word '{key}'.");
                if (sample is not Value.Int)
                    throw new RoadError($"You can't collapse {sample.Kind}.");
            }
            else if (_world.Thing(key) is { } thing)
            {
                wireThing = key;
                wireSignal = signal;
                sample = new Value.Int(thing.Signals.TryGetValue(signal, out var wire)
                    ? wire.Value.Bits : 0L);
            }
            else
                throw new RoadError(_world.HasVariable(key)
                    ? $"{key} has no wires."
                    : $"You don't know the word '{key}'.");
            var bits = MintPort(new PortSpec(
                "i" + (char)('a' + Ports.Count), sample, wireThing, wireSignal));
            _portBits[id] = bits;
            return bits;
        }

        // ── Arithmetic as circuits ──

        /// <summary>Ripple-carry, any width; carry out is no-borrow
        /// when used as a subtractor.</summary>
        private (int[] Sum, int Carry) Add(int[] a, int[] b, int carryIn)
        {
            var sum = new int[a.Length];
            var carry = carryIn;
            for (var i = 0; i < a.Length; i++)
            {
                var half = Xor(a[i], b[i]);
                sum[i] = Xor(half, carry);
                carry = Or(And(a[i], b[i]), And(carry, half));
            }
            return (sum, carry);
        }

        private int[] Negate(int[] a) =>
            Add(a.Select(Not).ToArray(), ConstBits(0), High()).Sum;

        /// <summary>Shift-add: the low 64 bits of the product, where
        /// signed and unsigned agree.</summary>
        private int[] Multiply(int[] a, int[] b)
        {
            var acc = ConstBits(0);
            for (var i = 0; i < 64; i++)
            {
                var row = new int[64];
                for (var j = 0; j < 64; j++)
                    row[j] = j < i ? Low() : And(b[i], a[j - i]);
                acc = Add(acc, row, Low()).Sum;
            }
            return acc;
        }

        /// <summary>Signs off, restoring division on 65-bit remainders,
        /// signs back on - truncation toward zero, as the host divides.
        /// A zero divisor forces all ones, the defined garbage.</summary>
        private int[] Divide(int[] a, int[] b)
        {
            var signA = a[63];
            var signB = b[63];
            var absA = CondNegate(a, signA);
            var absB = CondNegate(b, signB);
            var absB65 = absB.Append(Low()).ToArray();
            var remainder = Enumerable.Repeat(Low(), 65).ToArray();
            var quotient = new int[64];
            for (var i = 63; i >= 0; i--)
            {
                var shifted = new int[65];
                shifted[0] = absA[i];
                for (var j = 1; j < 65; j++)
                    shifted[j] = remainder[j - 1];
                var (difference, fits) = Add(shifted, absB65.Select(Not).ToArray(), High());
                quotient[i] = fits;
                remainder = Mux(fits, difference, shifted);
            }
            var signed = CondNegate(quotient, Xor(signA, signB));
            var divisorZero = Not(OrFold(b));
            return signed.Select(bit => Or(bit, divisorZero)).ToArray();
        }

        /// <summary>Signed comparison: when the signs differ the
        /// negative one is less; otherwise the difference's sign says.
        /// The one answer bit fills all 64 wires - the material
        /// convention, -1 or 0.</summary>
        private int[] Compare(string op, int[] a, int[] b)
        {
            var difference = Add(a, b.Select(Not).ToArray(), High()).Sum;
            var less = MuxBit(Xor(a[63], b[63]), a[63], difference[63]);
            var equal = AndFold(Zip(a, b, Xnor));
            var answer = op switch
            {
                ">" => And(Not(less), Not(equal)),
                "<" => less,
                ">=" => Not(less),
                "<=" => Or(less, equal),
                "==" => equal,
                _ => Not(equal),
            };
            return Enumerable.Repeat(answer, 64).ToArray();
        }

        private int[] CondNegate(int[] a, int sign) => Mux(sign, Negate(a), a);

        private int[] Mux(int select, int[] whenHigh, int[] whenLow)
        {
            var inverse = Not(select);
            var result = new int[whenHigh.Length];
            for (var i = 0; i < whenHigh.Length; i++)
                result[i] = Or(And(select, whenHigh[i]), And(inverse, whenLow[i]));
            return result;
        }

        private int MuxBit(int select, int whenHigh, int whenLow) =>
            Or(And(select, whenHigh), And(Not(select), whenLow));

        private int OrFold(int[] bits) => bits.Aggregate(Or);

        private int AndFold(int[] bits) => bits.Aggregate(And);

        private static int[] Zip(int[] a, int[] b, Func<int, int, int> gate)
        {
            var result = new int[a.Length];
            for (var i = 0; i < a.Length; i++)
                result[i] = gate(a[i], b[i]);
            return result;
        }

        // ── The quantum, and what two of it make ──

        /// <summary>The quantum, optimized as it is built: constants
        /// fold, a double negation vanishes, and a gate already made
        /// is reused rather than remade. The reuse is what turns the
        /// textbook 15-nand adder bit into the textbook 9 - the carry
        /// shares the gates its neighbouring xors already built - and
        /// the folding is what makes a mask a width: the swept upper
        /// chain of (x + y) and 255 never survives to be counted.
        /// Every rule is a Boolean identity; the parity table is the
        /// net.</summary>
        private int Nand(int a, int b)
        {
            Requested++;
            return Weave(a, b);
        }

        private int Weave(int a, int b)
        {
            if (a > b)
                (a, b) = (b, a);
            if (a == _low || b == _low)
                return High();
            if (a == _high && b == _high)
                return Low();
            if (a == _high)
                return Weave(b, b);
            if (b == _high)
                return Weave(a, a);
            if (a == b && Nodes[a] is MachineCircuit.Node.Gate inner && inner.A == inner.B)
                return inner.A;
            if (_gates.TryGetValue((a, b), out var known))
                return known;
            Nodes.Add(new MachineCircuit.Node.Gate(a, b));
            return _gates[(a, b)] = Nodes.Count - 1;
        }

        private int Not(int a) => Nand(a, a);

        private int And(int a, int b) => Not(Nand(a, b));

        private int Or(int a, int b) => Nand(Not(a), Not(b));

        private int Nor(int a, int b) => Not(Or(a, b));

        private int Xor(int a, int b)
        {
            var shared = Nand(a, b);
            return Nand(Nand(a, shared), Nand(b, shared));
        }

        private int Xnor(int a, int b) => Not(Xor(a, b));

        private int Low()
        {
            if (_low < 0)
            {
                Nodes.Add(new MachineCircuit.Node.Const(false));
                _low = Nodes.Count - 1;
            }
            return _low;
        }

        private int High()
        {
            if (_high < 0)
            {
                Nodes.Add(new MachineCircuit.Node.Const(true));
                _high = Nodes.Count - 1;
            }
            return _high;
        }

        private int[] ConstBits(long value)
        {
            var bits = new int[64];
            for (var bit = 0; bit < 64; bit++)
                bits[bit] = ((value >> bit) & 1) != 0 ? High() : Low();
            return bits;
        }
    }
}
