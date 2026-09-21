using System.Text.Json.Serialization;

namespace Lightspeed.PuzzleSet;

/// <summary>A saved game: not the state but how the state came to be.
/// Loading makes a fresh puzzle from the settings and the seed and
/// replays the moves, so the document is this one shape of strings for
/// every puzzle there will ever be, and no puzzle's own types reach
/// the disk.</summary>
public sealed class SaveFile
{
    public const string Extension = "puzzle";

    /// <summary>The puzzle's <see cref="PuzzleSet.Puzzle.Key"/>.</summary>
    public string Puzzle { get; set; } = "";

    /// <summary>The puzzle's version when the moves were made. Another
    /// version might play them out differently, so it declines.</summary>
    public int Version { get; set; }

    public Dictionary<string, string> Settings { get; set; } = new();

    /// <summary>The seed text, drawn or typed; never blank.</summary>
    public string Seed { get; set; } = "";

    public List<string> Moves { get; set; } = new();

    /// <summary>Time spent in the game so far. A total, not a move: the
    /// clock is not part of how the state came to be.</summary>
    public long ElapsedMs { get; set; }
}

/// <summary>The program's settings document.</summary>
public sealed class PuzzleSetSettings
{
    /// <summary>Where the save and open dialogs start.</summary>
    public string LastFolder { get; set; } = "";

    /// <summary>Each puzzle's settings as last played, by puzzle key
    /// then setting key. The seed is never among them.</summary>
    public Dictionary<string, Dictionary<string, string>> LastPlayed { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(PuzzleSetSettings))]
[JsonSerializable(typeof(SaveFile))]
public sealed partial class PuzzleSetJsonContext : JsonSerializerContext
{
}
