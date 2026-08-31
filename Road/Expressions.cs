using System.Globalization;

namespace Lightspeed.Road;

/// <summary>The expression layer. Spaces are ignored: "net income"
/// reaches the same name as "netincome", and "1 2" is 12. Runs of
/// letters and digits are segmented greedily from the left against the
/// words the world knows - the reserved operator words and every
/// declared name, longest match first. Precedence, loosest to
/// tightest: the gate words (nand, nor, and, or, xor, one level,
/// left-associative), then + and -, then * and /, then unary - and
/// not. Gates act bitwise on ints, 64 wires in parallel; every failure
/// is a <see cref="RoadError"/> in the fiction's voice.</summary>
internal static class Expressions
{
    internal static readonly string[] GateWords = { "nand", "nor", "and", "or", "xor" };
    private static readonly string[] Reserved = { "nand", "nor", "xor", "and", "not", "or" };

    /// <summary>Evaluate a whole expression against the world's names
    /// and wires. Throws <see cref="RoadError"/> for anything it cannot
    /// lex, parse, or compute.</summary>
    public static Value Evaluate(string source, World world)
    {
        var expr = Parse(source, world);
        try
        {
            return Eval(expr, world);
        }
        catch (OverflowException)
        {
            throw new RoadError("That number is too big to hold.");
        }
    }

    /// <summary>Parse without evaluating - what the collapser compiles
    /// from. A lone operator is a valid expression: it evaluates to
    /// itself, to be printed, looked at, or collapsed.</summary>
    internal static Expr Parse(string source, World world)
    {
        var tokens = Lex(source, world.WordKeys());
        if (LoneOperator(tokens) is { } symbol)
            return new Expr.Lit(new Value.Op(symbol));
        var cursor = 0;
        var expr = ParseGates(tokens, ref cursor);
        if (cursor < tokens.Count)
            throw new RoadError("You can't make sense of that.");
        return expr;
    }

    private static string? LoneOperator(List<Token> tokens) => tokens.Count != 1
        ? null
        : tokens[0] switch
        {
            Token.Punct { Char: '+' or '-' or '*' or '/' } punct => punct.Char.ToString(),
            Token.Cmp cmp => cmp.Op,
            Token.Word { IsReserved: true } word => word.Name,
            _ => null,
        };

    // ── Tokens ──

    private abstract record Token
    {
        public sealed record Number(Value Value) : Token;
        public sealed record Str(string Content) : Token;
        public sealed record Word(string Name, bool IsReserved) : Token;
        public sealed record Sig(string Name) : Token;
        public sealed record Punct(char Char) : Token;
        public sealed record Cmp(string Op) : Token;
    }

    private static List<Token> Lex(string source, IReadOnlyCollection<string> names)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (true)
        {
            while (i < source.Length && char.IsWhiteSpace(source[i]))
                i++;
            if (i >= source.Length)
                return tokens;
            var c = source[i];
            if (char.IsAsciiDigit(c))
                tokens.Add(ReadNumber(source, ref i));
            else if (c == '"')
                tokens.Add(ReadText(source, ref i));
            else if (char.IsAsciiLetter(c))
                ReadWords(source, ref i, names, tokens);
            else if (c == '.')
            {
                // A dotted signal: the run after the dot is a wire's
                // own name, never vocabulary - nand1.ia works before
                // anyone has heard of ia.
                tokens.Add(new Token.Punct('.'));
                i++;
                while (i < source.Length && char.IsWhiteSpace(source[i]))
                    i++;
                var start = i;
                while (i < source.Length && char.IsAsciiLetterOrDigit(source[i]))
                    i++;
                if (i > start)
                    tokens.Add(new Token.Sig(source[start..i].ToLowerInvariant()));
            }
            else if (c is '<' or '>' or '=')
            {
                // Two-character comparisons must touch: >=, <=, <>, ==.
                var next = i + 1 < source.Length ? source[i + 1] : '\0';
                var op = (c, next) switch
                {
                    ('<', '=') => "<=",
                    ('<', '>') => "<>",
                    ('>', '=') => ">=",
                    ('=', '=') => "==",
                    ('<', _) => "<",
                    ('>', _) => ">",
                    _ => throw new RoadError("You can't make sense of that."),
                };
                tokens.Add(new Token.Cmp(op));
                i += op.Length;
            }
            else if (c is '+' or '-' or '*' or '/' or '(' or ')')
            {
                tokens.Add(new Token.Punct(c));
                i++;
            }
            else
                throw new RoadError("You can't make sense of that.");
        }
    }

    /// <summary>Digits with spaces ignored, one dot making it a
    /// real.</summary>
    private static Token ReadNumber(string source, ref int i)
    {
        var digits = "";
        var dotted = false;
        while (i < source.Length)
        {
            var c = source[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                digits += c;
                i++;
            }
            else if (c == '.' && !dotted && i + 1 < source.Length
                && NextNonSpaceIsDigit(source, i + 1))
            {
                digits += '.';
                dotted = true;
                i++;
            }
            else
                break;
        }
        return new Token.Number(dotted
            ? new Value.Real(decimal.Parse(digits, CultureInfo.InvariantCulture))
            : new Value.Int(long.Parse(digits, CultureInfo.InvariantCulture)));
    }

    private static bool NextNonSpaceIsDigit(string source, int i)
    {
        while (i < source.Length && char.IsWhiteSpace(source[i]))
            i++;
        return i < source.Length && char.IsAsciiDigit(source[i]);
    }

    /// <summary>From one quote to the next, spaces kept.</summary>
    private static Token ReadText(string source, ref int i)
    {
        var close = source.IndexOf('"', i + 1);
        if (close < 0)
            throw new RoadError("A quote is left open.");
        var content = source[(i + 1)..close];
        i = close + 1;
        return new Token.Str(content);
    }

    /// <summary>A run of letters and digits (spaces vanishing inside
    /// it), segmented greedily from the left: at each point the longest
    /// known word - reserved or declared - is taken, and a remainder no
    /// word fits is the word the user doesn't know.</summary>
    private static void ReadWords(string source, ref int i,
        IReadOnlyCollection<string> names, List<Token> tokens)
    {
        var run = "";
        while (i < source.Length)
        {
            var c = source[i];
            if (char.IsWhiteSpace(c))
            {
                // A space ends nothing when a letter follows - "net
                // income" is one run. A digit after a space is its own
                // number ("and 3"); a digit joins a word only when it
                // touches it ("profit2").
                var ahead = i;
                while (ahead < source.Length && char.IsWhiteSpace(source[ahead]))
                    ahead++;
                if (ahead >= source.Length || !char.IsAsciiLetter(source[ahead]))
                    break;
                i = ahead;
                continue;
            }
            if (!char.IsAsciiLetterOrDigit(c))
                break;
            run += char.ToLowerInvariant(c);
            i++;
        }
        var p = 0;
        while (p < run.Length)
        {
            if (char.IsAsciiDigit(run[p]))
            {
                // Digits a word match left behind stand as a number.
                var start = p;
                while (p < run.Length && char.IsAsciiDigit(run[p]))
                    p++;
                tokens.Add(new Token.Number(new Value.Int(
                    long.Parse(run[start..p], CultureInfo.InvariantCulture))));
                continue;
            }
            var word = LongestKnown(run, p, names);
            if (word is null)
                throw new RoadError($"You don't know the word '{run[p..]}'.");
            tokens.Add(new Token.Word(word, Reserved.Contains(word)));
            p += word.Length;
        }
    }

    private static string? LongestKnown(string run, int start,
        IReadOnlyCollection<string> names)
    {
        for (var length = run.Length - start; length > 0; length--)
        {
            var candidate = run.Substring(start, length);
            if (Reserved.Contains(candidate) || names.Contains(candidate))
                return candidate;
        }
        return null;
    }

    // ── Grammar ──

    internal abstract record Expr
    {
        public sealed record Lit(Value Value) : Expr;
        public sealed record Name(string Key) : Expr;
        public sealed record Signal(string ThingKey, string Wire) : Expr;
        public sealed record Negate(Expr Operand) : Expr;
        public sealed record Invert(Expr Operand) : Expr;
        public sealed record Binary(string Op, Expr Left, Expr Right) : Expr;
    }

    private static Expr ParseGates(List<Token> tokens, ref int cursor)
    {
        var left = ParseCompare(tokens, ref cursor);
        while (cursor < tokens.Count
            && tokens[cursor] is Token.Word { IsReserved: true } word
            && GateWords.Contains(word.Name))
        {
            cursor++;
            left = new Expr.Binary(word.Name, left, ParseCompare(tokens, ref cursor));
        }
        return left;
    }

    private static Expr ParseCompare(List<Token> tokens, ref int cursor)
    {
        var left = ParseSum(tokens, ref cursor);
        while (cursor < tokens.Count && tokens[cursor] is Token.Cmp cmp)
        {
            cursor++;
            left = new Expr.Binary(cmp.Op, left, ParseSum(tokens, ref cursor));
        }
        return left;
    }

    private static Expr ParseSum(List<Token> tokens, ref int cursor)
    {
        var left = ParseProduct(tokens, ref cursor);
        while (cursor < tokens.Count && tokens[cursor] is Token.Punct { Char: '+' or '-' } op)
        {
            cursor++;
            left = new Expr.Binary(op.Char.ToString(), left, ParseProduct(tokens, ref cursor));
        }
        return left;
    }

    private static Expr ParseProduct(List<Token> tokens, ref int cursor)
    {
        var left = ParseUnary(tokens, ref cursor);
        while (cursor < tokens.Count && tokens[cursor] is Token.Punct { Char: '*' or '/' } op)
        {
            cursor++;
            left = new Expr.Binary(op.Char.ToString(), left, ParseUnary(tokens, ref cursor));
        }
        return left;
    }

    private static Expr ParseUnary(List<Token> tokens, ref int cursor)
    {
        if (cursor < tokens.Count && tokens[cursor] is Token.Punct { Char: '-' })
        {
            cursor++;
            return new Expr.Negate(ParseUnary(tokens, ref cursor));
        }
        if (cursor < tokens.Count && tokens[cursor] is Token.Word { Name: "not" })
        {
            cursor++;
            return new Expr.Invert(ParseUnary(tokens, ref cursor));
        }
        return ParseAtom(tokens, ref cursor);
    }

    private static Expr ParseAtom(List<Token> tokens, ref int cursor)
    {
        if (cursor >= tokens.Count)
            throw new RoadError("You can't make sense of that.");
        switch (tokens[cursor])
        {
            case Token.Number number:
                cursor++;
                return new Expr.Lit(number.Value);
            case Token.Str str:
                cursor++;
                return new Expr.Lit(new Value.Text(str.Content));
            case Token.Word { IsReserved: false } word:
                cursor++;
                if (cursor + 1 < tokens.Count && tokens[cursor] is Token.Punct { Char: '.' }
                    && tokens[cursor + 1] is Token.Sig sig)
                {
                    cursor += 2;
                    return new Expr.Signal(word.Name, sig.Name);
                }
                return new Expr.Name(word.Name);
            case Token.Punct { Char: '(' }:
                cursor++;
                var inner = ParseGates(tokens, ref cursor);
                if (cursor >= tokens.Count || tokens[cursor] is not Token.Punct { Char: ')' })
                    throw new RoadError("A bracket is left open.");
                cursor++;
                return inner;
            default:
                throw new RoadError("You can't make sense of that.");
        }
    }

    // ── Evaluation ──

    private static Value Eval(Expr expr, World world) => expr switch
    {
        Expr.Lit lit => lit.Value,
        Expr.Name name => world.ResolveWord(name.Key)
            ?? throw new RoadError($"You don't know the word '{name.Key}'."),
        Expr.Signal signal => world.ReadSignal(signal.ThingKey, signal.Wire),
        Expr.Negate negate => Eval(negate.Operand, world) switch
        {
            Value.Int i => new Value.Int(-i.Number),
            Value.Real r => new Value.Real(-r.Number),
            var v => throw new RoadError($"You can't negate {v.Kind}."),
        },
        Expr.Invert invert => Eval(invert.Operand, world) switch
        {
            Value.Int i => new Value.Int(~i.Number),
            var v => throw new RoadError($"You can't invert {v.Kind}."),
        },
        Expr.Binary binary => Binary(binary.Op,
            Eval(binary.Left, world), Eval(binary.Right, world)),
        _ => throw new RoadError("You can't make sense of that."),
    };

    internal static readonly string[] CompareOps = { ">", "<", ">=", "<=", "==", "<>" };

    private static Value Binary(string op, Value left, Value right)
    {
        if (GateWords.Contains(op))
            return Gate(op, left, right);
        if (CompareOps.Contains(op))
            return Compare(op, left, right);
        if (left is Value.Text a && right is Value.Text b)
            return op == "+"
                ? new Value.Text(a.Content + b.Content)
                : throw new RoadError($"You can't {ArithmeticWord(op)} a text.");
        if (left is not (Value.Int or Value.Real) || right is not (Value.Int or Value.Real))
            throw new RoadError(op switch
            {
                "+" => $"You can't add {left.Kind} to {right.Kind}.",
                "-" => $"You can't subtract {right.Kind} from {left.Kind}.",
                _ => $"You can't {ArithmeticWord(op)} {left.Kind} by {right.Kind}.",
            });
        if (left is Value.Int x && right is Value.Int y)
            return new Value.Int(op switch
            {
                "+" => x.Number + y.Number,
                "-" => x.Number - y.Number,
                "*" => x.Number * y.Number,
                _ => y.Number == 0
                    ? throw new RoadError("You can't divide by zero.")
                    : x.Number / y.Number,
            });
        var l = AsReal(left);
        var r = AsReal(right);
        return new Value.Real(op switch
        {
            "+" => l + r,
            "-" => l - r,
            "*" => l * r,
            _ => r == 0
                ? throw new RoadError("You can't divide by zero.")
                : l / r,
        });
    }

    /// <summary>Comparisons answer in the material convention: -1 (all
    /// 64 wires high) for true, 0 for false, so gates combine them -
    /// (a &gt; 5) and (b &lt; 3) is logic, and not flips it. Numbers
    /// compare as numbers, texts compare to texts in ordinal order, and
    /// the kinds do not cross.</summary>
    private static Value Compare(string op, Value left, Value right)
    {
        int order;
        if (left is Value.Text a && right is Value.Text b)
            order = Math.Sign(string.CompareOrdinal(a.Content, b.Content));
        else if (left is not (Value.Int or Value.Real) || right is not (Value.Int or Value.Real))
            throw new RoadError($"You can't compare {left.Kind} to {right.Kind}.");
        else
            order = AsReal(left).CompareTo(AsReal(right));
        var truth = op switch
        {
            ">" => order > 0,
            "<" => order < 0,
            ">=" => order >= 0,
            "<=" => order <= 0,
            "==" => order == 0,
            _ => order != 0,
        };
        return new Value.Int(truth ? -1L : 0L);
    }

    /// <summary>The gate words act bitwise on ints - a bundle fans out
    /// across 64 gates in parallel - and on nothing else.</summary>
    private static Value Gate(string op, Value left, Value right)
    {
        if (left is not Value.Int a)
            throw new RoadError($"You can't {op} {left.Kind}.");
        if (right is not Value.Int b)
            throw new RoadError($"You can't {op} {right.Kind}.");
        return new Value.Int(op switch
        {
            "and" => a.Number & b.Number,
            "or" => a.Number | b.Number,
            "xor" => a.Number ^ b.Number,
            "nand" => ~(a.Number & b.Number),
            _ => ~(a.Number | b.Number),
        });
    }

    private static decimal AsReal(Value value) =>
        value is Value.Int i ? i.Number : ((Value.Real)value).Number;

    private static string ArithmeticWord(string op) => op switch
    {
        "+" => "add",
        "-" => "subtract",
        "*" => "multiply",
        _ => "divide",
    };
}
