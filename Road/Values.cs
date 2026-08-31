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

    /// <summary>The kind with its article, as refusals and look speak
    /// it: "an int", "a real", "a text".</summary>
    public string Kind => this switch
    {
        Int => "an int",
        Real => "a real",
        _ => "a text",
    };

    /// <summary>The value as printed and spoken. Text prints bare -
    /// quotes are for typing one, not for hearing one.</summary>
    public string Print() => this switch
    {
        Int i => i.Number.ToString(CultureInfo.InvariantCulture),
        Real r => r.Number.ToString(CultureInfo.InvariantCulture),
        _ => ((Text)this).Content,
    };

    /// <summary>The value as a gate sees it: an int is its 64-wire
    /// bundle; anything else reads as all-low.</summary>
    public long Bits => this is Int i ? i.Number : 0L;

    /// <summary>What a lamp lights on: a nonzero number, a nonempty
    /// text.</summary>
    public bool Truthy => this switch
    {
        Int i => i.Number != 0,
        Real r => r.Number != 0,
        _ => ((Text)this).Content.Length > 0,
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
