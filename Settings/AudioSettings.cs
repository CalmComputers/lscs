using System.Text.Json.Serialization;

namespace Lightspeed.Settings;

/// <summary>The shared audio device's settings document. Lightspeed
/// defaults the period to 512 frames (~10.7 milliseconds at 48kHz): a
/// shell mixing media playback and earcons wants dropout headroom, not
/// a rhythm game's trigger-to-ear latency.</summary>
public sealed class AudioSettings
{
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
