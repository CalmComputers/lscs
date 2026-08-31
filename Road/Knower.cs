namespace Lightspeed.Road;

/// <summary>know's engine: reads a machine's circuit back as logical
/// operators over its inputs, one line per output, best effort. It
/// works exactly when an output is bitwise - all 64 bits the same
/// shape, each at its own offset - or constant; arithmetic's bits
/// don't rhyme, and it is honestly beyond knowing. Ports speak with
/// the i prefix stripped, another output's driver speaks as that
/// output's name (which is what makes a latch read as its own
/// recurrence), and anything past the operator cap or around a
/// nameless loop is given up rather than guessed.</summary>
internal static class Knower
{
    private const int OperatorCap = 16;

    public static IReadOnlyList<string> Know(MachineCircuit circuit) =>
        circuit.Outputs.Select(output => Read(circuit, output)).ToList();

    private static string Read(MachineCircuit circuit, OutputSpec output)
    {
        var nodes = circuit.Nodes;
        if (output.Bits.All(bit => nodes[bit] is MachineCircuit.Node.Const))
        {
            var value = 0L;
            for (var bit = 0; bit < 64; bit++)
                if (((MachineCircuit.Node.Const)nodes[output.Bits[bit]]).High)
                    value |= 1L << bit;
            return $"{output.Name} = {value}.";
        }
        return TryRead(circuit, output) is { } text
            ? $"{output.Name} = {text}."
            : $"{output.Name} is beyond knowing.";
    }

    private static string? TryRead(MachineCircuit circuit, OutputSpec output)
    {
        var nodes = circuit.Nodes;
        var seen = new HashSet<(int, int)>();
        var budget = OperatorCap;
        var path = new HashSet<int>();

        // ── The bits must rhyme ──

        bool Iso(int a, int b, int offset, bool first)
        {
            if (!seen.Add((a, b)))
                return true;
            if (!first)
                foreach (var other in circuit.Outputs)
                    if (a == other.Bits[0])
                        return b == other.Bits[offset];
            return (nodes[a], nodes[b]) switch
            {
                (MachineCircuit.Node.Port pa, MachineCircuit.Node.Port pb) =>
                    pa.Index == pb.Index && pb.Bit == pa.Bit + offset,
                (MachineCircuit.Node.Const ca, MachineCircuit.Node.Const cb) =>
                    ca.High == cb.High,
                (MachineCircuit.Node.Gate ga, MachineCircuit.Node.Gate gb) =>
                    Iso(ga.A, gb.A, offset, false) && Iso(ga.B, gb.B, offset, false),
                _ => false,
            };
        }

        for (var bit = 1; bit < 64; bit++)
        {
            seen.Clear();
            if (!Iso(output.Bits[0], output.Bits[bit], bit, first: true))
                return null;
        }

        // ── Bit zero's cone, spoken ──

        static string Wrap(string s) => s.Contains(' ') ? "(" + s + ")" : s;

        string? PortName(int index)
        {
            var name = circuit.Ports[index];
            return name.Length > 1 && name[0] == 'i' ? name[1..] : name;
        }

        string? Render(int n, bool root)
        {
            if (!root)
                foreach (var other in circuit.Outputs)
                    if (n == other.Bits[0])
                        return other.Name;
            switch (nodes[n])
            {
                case MachineCircuit.Node.Port p:
                    return p.Bit == 0 ? PortName(p.Index) : null;
                case MachineCircuit.Node.Const c:
                    return c.High ? "-1" : "0";
                case MachineCircuit.Node.Gate g:
                    if (!path.Add(n))
                        return null;
                    try
                    {
                        if (--budget < 0)
                            return null;
                        return Gate(g);
                    }
                    finally
                    {
                        path.Remove(n);
                    }
                default:
                    return null;
            }
        }

        string? Gate(MachineCircuit.Node.Gate g)
        {
            // not, and and - through the shared quantum - xor.
            if (g.A == g.B)
            {
                if (nodes[g.A] is MachineCircuit.Node.Gate inner && inner.A != inner.B)
                    return Binary(inner.A, "and", inner.B);
                var operand = Render(g.A, root: false);
                return operand is null ? null : "not " + Wrap(operand);
            }
            if (nodes[g.A] is MachineCircuit.Node.Gate ta
                && nodes[g.B] is MachineCircuit.Node.Gate tb)
            {
                if (Xor(ta, tb) is { } xor)
                    return xor;
                // nand of two gates is an or of their negations.
                var left = Negated(g.A, ta);
                var right = Negated(g.B, tb);
                return left is null || right is null ? null : $"{left} or {right}";
            }
            return Binary(g.A, "nand", g.B);
        }

        string? Binary(int a, string op, int b)
        {
            var left = Render(a, root: false);
            var right = Render(b, root: false);
            return left is null || right is null
                ? null
                : $"{Wrap(left)} {op} {Wrap(right)}";
        }

        string? Negated(int index, MachineCircuit.Node.Gate g)
        {
            if (g.A == g.B)
            {
                var operand = Render(g.A, root: false);
                return operand is null ? null : Wrap(operand);
            }
            if (!path.Add(index))
                return null;
            try
            {
                if (--budget < 0)
                    return null;
                var inner = Binary(g.A, "and", g.B);
                return inner is null ? null : Wrap(inner);
            }
            finally
            {
                path.Remove(index);
            }
        }

        string? Xor(MachineCircuit.Node.Gate ta, MachineCircuit.Node.Gate tb)
        {
            // nand(nand(x, s), nand(y, s)) with s = nand(x, y).
            foreach (var (s, x) in new[] { (ta.A, ta.B), (ta.B, ta.A) })
                foreach (var (t, y) in new[] { (tb.A, tb.B), (tb.B, tb.A) })
                {
                    if (s != t || nodes[s] is not MachineCircuit.Node.Gate shared)
                        continue;
                    if ((shared.A == x && shared.B == y) || (shared.A == y && shared.B == x))
                        return Binary(x, "xor", y);
                }
            return null;
        }

        return Render(output.Bits[0], root: true);
    }
}
