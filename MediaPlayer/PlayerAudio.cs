using Srui;
using Srui.Audio;

namespace Lightspeed.MediaPlayer;

/// <summary>The player's audio surface — one live channel. The
/// production implementation wraps a Srui.Audio Sound; the headless
/// tests substitute a fake through <see cref="PlayerInstance"/>'s
/// factory seam and pin the spec against it.</summary>
internal interface IPlayerAudio : IDisposable
{
    bool IsLoaded { get; }
    bool AtEnd { get; }
    ulong PositionMs { get; set; }
    bool PhononAvailable { get; }

    /// <summary>Load a file (streamed for native formats, Media
    /// Foundation otherwise). Throws AudioException on failure.</summary>
    void Load(string path);

    void Play();
    void Pause();
    void Stop();
    void SetVolume(int volume);
    void ApplyFxChain(IReadOnlyList<FxDef> chain);
}

internal sealed class SoundPlayerAudio : IPlayerAudio
{
    private readonly SruiApp _app;
    private Sound? _sound;

    public SoundPlayerAudio(SruiApp app) => _app = app;

    private Sound Sound => _sound ??= _app.Audio.CreateSound();

    public bool IsLoaded => _sound is { IsLoaded: true };

    public bool AtEnd => _sound is { IsLoaded: true, AtEnd: true };

    public ulong PositionMs
    {
        get => _sound is { IsLoaded: true } sound ? sound.PlaybackPosition : 0;
        set
        {
            if (_sound is { IsLoaded: true } sound)
                sound.PlaybackPosition = value;
        }
    }

    public bool PhononAvailable => _app.Audio.IsHrtfAvailable;

    public void Load(string path)
    {
        if (AudioFiles.IsNativeFormat(path))
            Sound.LoadStreamed(path);
        else
            Sound.LoadPull(MediaFoundationAudioSource.Open(path));
    }

    public void Play()
    {
        if (IsLoaded)
            Sound.Play();
    }

    public void Pause()
    {
        if (IsLoaded)
            Sound.Pause();
    }

    public void Stop()
    {
        if (IsLoaded)
            Sound.Stop();
    }

    public void SetVolume(int volume)
    {
        if (IsLoaded)
            Sound.BaseVolume = volume / 100f;
    }

    public void ApplyFxChain(IReadOnlyList<FxDef> chain)
    {
        if (IsLoaded)
            Sound.SetFxChain(chain.Count == 0
                ? null
                : chain.Select(fx => fx.ToSoundEffect()).ToList());
    }

    public void Dispose()
    {
        _sound?.Dispose();
        _sound = null;
    }
}
