using System.Text.Json.Serialization;

namespace Lightspeed.Core;

/// <summary>The shared audio device's settings document. Shell state
/// rather than a program's: the device is one per process, sized by the
/// entry point before anything opens a sound, and Settings only edits
/// it. Lightspeed defaults the period to 512 frames (~10.7 milliseconds
/// at 48kHz): a shell mixing media playback and earcons wants dropout
/// headroom, not a rhythm game's trigger-to-ear latency.</summary>
public sealed class AudioSettings
{
    /// <summary>Its name in the settings store. Reserved by the shell,
    /// so no program may declare it.</summary>
    public const string Key = "audio";

    public const uint DefaultPeriodFrames = 512;

    /// <summary>The requested device period in frames; the device may
    /// align or clamp the grant.</summary>
    public uint PeriodFrames { get; set; } = DefaultPeriodFrames;
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AudioSettings))]
public sealed partial class AudioJsonContext : JsonSerializerContext
{
}
