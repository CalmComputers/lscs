using System.Globalization;

namespace Lightspeed.Road;

/// <summary>A value at the behavioral level: host representation, host
/// speed, host semantics. The kinds are a closed set, switched
/// exhaustively wherever they are told apart.</summary>
internal abstract record Value
{
    public sealed record Int(long Number) : Value;

    public sealed record Real(decimal Number) : Value;

    public sealed record Text(string Content) : Value;

    /// <summary>An operator as a value: what a bare +, nand, or &gt;
    /// evaluates to. Mostly for looking at and collapsing.</summary>
    public sealed record Op(string Symbol) : Value;

    /// <summary>The kind with its article, as refusals and look speak
    /// it: "an int", "a real", "a text", "an operator".</summary>
    public string Kind => this switch
    {
        Int => "an int",
        Real => "a real",
        Text => "a text",
        _ => "an operator",
    };

    /// <summary>The value as printed and spoken. Text prints bare -
    /// quotes are for typing one, not for hearing one.</summary>
    public string Print() => this switch
    {
        Int i => i.Number.ToString(CultureInfo.InvariantCulture),
        Real r => r.Number.ToString(CultureInfo.InvariantCulture),
        Text t => t.Content,
        _ => ((Op)this).Symbol,
    };

    /// <summary>The value as a gate sees it: an int is its 64-wire
    /// bundle; anything else reads as all-low.</summary>
    public long Bits => this is Int i ? i.Number : 0L;

    /// <summary>What a lamp lights on: a nonzero number, a nonempty
    /// text, anything that is not a value at all.</summary>
    public bool Truthy => this switch
    {
        Int i => i.Number != 0,
        Real r => r.Number != 0,
        Text t => t.Content.Length > 0,
        _ => true,
    };
}

/// <summary>A refusal, in the fiction's voice: thrown from lexing,
/// parsing, or evaluation and spoken as-is. A refusal spends no
/// turn.</summary>
internal sealed class RoadError : Exception
{
    public RoadError(string message) : base(message)
    {
    }
}
