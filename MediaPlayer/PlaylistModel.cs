using System.Globalization;
using System.Text.Json.Serialization;
using Srui.Audio;

namespace Lightspeed.MediaPlayer;

/// <summary>One playlist entry - a whole file (StartMs 0, title = file
/// name) or a chapter within one. Persisted whole in saved playlists so
/// reopening needs no rescan, chapter extraction, or duration probe.</summary>
public sealed record PlaylistEntry(string Path, string Title, ulong StartMs, ulong DurationMs);

public sealed record SavedPosition(int Track, ulong PositionMs);

/// <summary>The persisted media_player settings document. Defaults
/// match the spec: volume 50, playlist positions on, file positions
/// Never, playback announcements on.</summary>
public sealed class MediaPlayerSettings
{
    public int Volume { get; set; } = 50;
    public bool SavePositionPlaylists { get; set; } = true;
    public int SavePositionFilesIndex { get; set; }
    public bool AnnouncePlayback { get; set; } = true;
    /// <summary>The mode a new player starts in; see
    /// <see cref="OpeningMode"/>.</summary>
    public OpeningMode DefaultOpeningMode { get; set; } = OpeningMode.Ignore;
    public string LastFolder { get; set; } = "";
    public Dictionary<string, List<PlaylistEntry>> SavedPlaylists { get; set; } = new();
    public Dictionary<string, SavedPosition> PlaylistPositions { get; set; } = new();
    public Dictionary<string, SavedPosition> FilePositions { get; set; } = new();
    public Dictionary<string, List<FxDef>> PlaylistFxChains { get; set; } = new();
    public Dictionary<string, List<FxDef>> SavedFxPresets { get; set; } = new();
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true, WriteIndented = true)]
[JsonSerializable(typeof(MediaPlayerSettings))]
public sealed partial class MediaPlayerJsonContext : JsonSerializerContext
{
}

/// <summary>What a running player does with a file, folder, or saved
/// playlist opened while it runs - its answer to the shell's
/// <see cref="Lightspeed.Core.ProgramContext.OpenClaim"/>. Per
/// instance, switched from the palette; the settings document holds
/// the default a new player starts in.</summary>
public enum OpeningMode
{
    /// <summary>Decline: a new player opens, as without the feature.</summary>
    Ignore,
    /// <summary>Append to the playlist; play only if it was empty.</summary>
    Add,
    /// <summary>Append and start playing the first appended track.</summary>
    AddAndPlay,
    /// <summary>Discard the playlist and load the new one, as an
    /// initial spawn would.</summary>
    Replace,
}

public enum FxKind
{
    Band,
    Lowpass,
    Highpass,
    Bandpass,
    LowShelf,
    HighShelf,
    Binauralizer,
    Positional,
    Disperser,
    Reverb,
    Delay,
    Distortion,
    Eq,
}

/// <summary>A persisted effect: one flat shape for every kind (unused
/// fields ignored), converted to <see cref="SoundEffect"/> at apply
/// time. Labels and summaries are the spec's exact strings.</summary>
public sealed record FxDef
{
    public FxKind Kind { get; init; }
    public double Frequency { get; init; } = 1000;
    public double GainDb { get; init; }
    public double Q { get; init; } = 1;
    public double Slope { get; init; } = 0.707;
    public int Order { get; init; } = 2;
    public double WidthDeg { get; init; } = 30;
    public double AzimuthDeg { get; init; }
    public double ElevationDeg { get; init; }
    public double DistanceM { get; init; } = 2;
    public int Count { get; init; } = 8;

    // Wet/dry, shared by reverb, delay, and distortion.
    public double Wet { get; init; } = 0.3;
    public double Dry { get; init; } = 0.7;

    // Reverb.
    public double PredelayMs { get; init; }
    public double IrGain { get; init; } = 1;
    public double StereoWidth { get; init; } = 1;
    public double Decay { get; init; } = 1;
    public double LowcutHz { get; init; } = 20;
    public double HighcutHz { get; init; } = 20_000;
    public double Diffuse { get; init; }

    /// <summary>The impulse response file; null plays the built-in
    /// one. A file the audio engine cannot load also falls back to
    /// the built-in.</summary>
    public string? IrPath { get; init; }

    // Delay.
    public double DelayMs { get; init; } = 300;
    public double Feedback { get; init; } = 0.35;

    // Distortion.
    public double Drive { get; init; } = 0.5;
    public double ToneHz { get; init; } = 4_000;

    // Three-band EQ.
    public double LowGainDb { get; init; }
    public double MidGainDb { get; init; }
    public double HighGainDb { get; init; }
    public double LowFreq { get; init; } = 200;
    public double MidFreq { get; init; } = 1_000;
    public double HighFreq { get; init; } = 5_000;
    public double MidQ { get; init; } = 0.7;

    public string Label => Kind switch
    {
        FxKind.Band => "Band",
        FxKind.Lowpass => "Lowpass",
        FxKind.Highpass => "Highpass",
        FxKind.Bandpass => "Bandpass",
        FxKind.LowShelf => "Low Shelf",
        FxKind.HighShelf => "High Shelf",
        FxKind.Binauralizer => "Binauralizer",
        FxKind.Positional => "Positional",
        FxKind.Reverb => "Reverb",
        FxKind.Delay => "Delay",
        FxKind.Distortion => "Distortion",
        FxKind.Eq => "3-Band EQ",
        _ => "Disperser",
    };

    /// <summary>The impulse response as spoken: the file's stem, or
    /// "built-in IR".</summary>
    public string IrName => IrPath is { } path
        ? Path.GetFileNameWithoutExtension(path)
        : "built-in IR";

    public string Summary => Kind switch
    {
        FxKind.Lowpass => $"Lowpass: {N(Frequency)} Hz, {Order * 6} dB/oct",
        FxKind.Highpass => $"Highpass: {N(Frequency)} Hz, {Order * 6} dB/oct",
        FxKind.Bandpass => $"Bandpass: {N(Frequency)} Hz, {Order * 6} dB/oct",
        FxKind.LowShelf => $"Low Shelf: {N(Frequency)} Hz, {N(GainDb)} dB, slope {N(Slope)}",
        FxKind.HighShelf => $"High Shelf: {N(Frequency)} Hz, {N(GainDb)} dB, slope {N(Slope)}",
        FxKind.Band => $"Band: {N(Frequency)} Hz, {N(GainDb)} dB, Q {N(Q)}",
        FxKind.Binauralizer => $"Binauralizer: width {N(WidthDeg)} degrees",
        FxKind.Positional => $"Positional: az {N(AzimuthDeg)} degrees, el {N(ElevationDeg)} degrees, {N(DistanceM)} m",
        FxKind.Reverb => $"Reverb: {IrName}, wet {N(Wet)}, decay {N(Decay)}",
        FxKind.Delay => $"Delay: {N(DelayMs)} ms, feedback {N(Feedback)}, wet {N(Wet)}",
        FxKind.Distortion => $"Distortion: drive {N(Drive)}, tone {N(ToneHz)} Hz, wet {N(Wet)}",
        FxKind.Eq => $"EQ: low {N(LowGainDb)} dB, mid {N(MidGainDb)} dB, high {N(HighGainDb)} dB",
        _ => $"Disperser: {N(Frequency)} Hz, {Count} stages, Q {N(Q)}",
    };

    /// <summary>Whether the effect needs Steam Audio to do anything.</summary>
    public bool NeedsPhonon => Kind is FxKind.Binauralizer or FxKind.Positional;

    public SoundEffect ToSoundEffect() => Kind switch
    {
        FxKind.Band => new SoundEffect.Peaking(Frequency, GainDb, Q),
        FxKind.Lowpass => new SoundEffect.Lowpass(Frequency, Order),
        FxKind.Highpass => new SoundEffect.Highpass(Frequency, Order),
        FxKind.Bandpass => new SoundEffect.Bandpass(Frequency, 2),
        FxKind.LowShelf => new SoundEffect.LowShelf(Frequency, GainDb, Slope),
        FxKind.HighShelf => new SoundEffect.HighShelf(Frequency, GainDb, Slope),
        FxKind.Binauralizer => new SoundEffect.Binauralizer(WidthDeg),
        FxKind.Positional => new SoundEffect.Positional(AzimuthDeg, ElevationDeg, DistanceM),
        FxKind.Reverb => new SoundEffect.Reverb(
            Wet, Dry, PredelayMs, IrGain, StereoWidth, Decay, LowcutHz, HighcutHz,
            Diffuse, IrPath),
        FxKind.Delay => new SoundEffect.Delay(DelayMs, Feedback, Wet, Dry),
        FxKind.Distortion => new SoundEffect.Distortion(Drive, ToneHz, Wet, Dry),
        FxKind.Eq => new SoundEffect.Eq(
            LowGainDb, MidGainDb, HighGainDb, LowFreq, MidFreq, HighFreq, MidQ),
        _ => new SoundEffect.Disperser(Frequency, Count, Q),
    };

    private static string N(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);
}

public static class PlayerFormat
{
    /// <summary>"1 hour 1 minute 1 second" / "5 minutes 0 seconds" /
    /// "5 seconds" - the spec's spoken duration.</summary>
    public static string Duration(ulong ms)
    {
        var totalSeconds = ms / 1000;
        var hours = totalSeconds / 3600;
        var minutes = totalSeconds % 3600 / 60;
        var seconds = totalSeconds % 60;
        string Unit(ulong n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";
        if (hours > 0)
            return $"{Unit(hours, "hour", "hours")} {Unit(minutes, "minute", "minutes")} {Unit(seconds, "second", "seconds")}";
        if (minutes > 0)
            return $"{Unit(minutes, "minute", "minutes")} {Unit(seconds, "second", "seconds")}";
        return Unit(seconds, "second", "seconds");
    }
}

/// <summary>The seek steps, in order; the step list's lines.</summary>
public abstract record SeekStep
{
    public sealed record Time(ulong Ms, string Text) : SeekStep;
    public sealed record BeginningOrEnd : SeekStep;
    public sealed record Files(int Count) : SeekStep;

    public string Label => this switch
    {
        Time(_, var text) => text,
        BeginningOrEnd => "beginning or end",
        Files(1) => "1 file",
        Files(var n) => $"{n} files",
        _ => "",
    };

    public static readonly IReadOnlyList<SeekStep> All = new SeekStep[]
    {
        new Time(10_000, "10 seconds"),
        new Time(30_000, "30 seconds"),
        new Time(60_000, "1 minute"),
        new Time(300_000, "5 minutes"),
        new Time(600_000, "10 minutes"),
        new Time(3_600_000, "1 hour"),
        new BeginningOrEnd(),
        new Files(1),
        new Files(5),
    };
}

public static class AudioFiles
{
    /// <summary>Playable audio extensions (dotless), per the spec.</summary>
    public static readonly string[] Playable =
    {
        "mp3", "mp2", "mp1", "ogg", "opus", "m4a", "m4b", "aac",
        "weba", "webm", "wav", "flac", "aif", "aiff", "caf", "mkv", "mka",
    };

    /// <summary>Everything the program claims, playlists included.</summary>
    public static readonly string[] Claimed =
        Playable.Concat(new[] { "m3u" }).ToArray();

    public static bool IsPlayable(string extension) =>
        Playable.Contains(extension, StringComparer.OrdinalIgnoreCase);

    public static bool IsZeroByte(string path)
    {
        try
        {
            return new FileInfo(path).Length == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Real failures surface through the loader's own error
            // path, not an empty-file check.
            return false;
        }
    }

    /// <summary>Recursive scan for playable audio, zero-byte skipped
    /// silently, sorted by path.</summary>
    public static List<string> CollectAudioFiles(string directory)
    {
        var files = new List<string>();
        void Walk(string dir)
        {
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(dir).EnumerateFileSystemInfos();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;
            }
            foreach (var entry in entries)
            {
                if ((entry.Attributes & FileAttributes.Directory) != 0)
                    Walk(entry.FullName);
                else if (IsPlayable(Lightspeed.Core.Executables.ExtensionOf(entry.Name))
                    && !IsZeroByte(entry.FullName))
                    files.Add(entry.FullName);
            }
        }
        Walk(directory);
        files.Sort(StringComparer.OrdinalIgnoreCase);
        return files;
    }
}
