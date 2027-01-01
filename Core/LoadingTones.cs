using Srui;
using Srui.Audio;

namespace Lightspeed.Core;

/// <summary>
/// How far along a launch is, as notes like the indentation ones: A3
/// (220 Hz) at the start, A5 (880 Hz) when it is done, by semitones
/// between. They play on a thread and a device of their own, since the
/// shell's sound comes with its window and the launching thread is
/// busy. Without a sound device the launch is silent.
/// </summary>
public sealed class LoadingTones : IDisposable
{
    private const double BaseHz = 220;
    private const int Semitones = 24;
    // Close enough to sound like one run, far enough to hear each.
    private const int SpacingMs = 80;
    private const int NoteMs = 100;

    private readonly ManualResetEventSlim _stop = new();
    private double _progress;
    private volatile bool _finished;

    public LoadingTones() =>
        new Thread(Play) { IsBackground = true, Name = "Loading tones" }.Start();

    /// <summary>How much is done, 0 to 1. Any thread.</summary>
    public void Report(double progress) => Volatile.Write(ref _progress, progress);

    /// <summary>Loaded: the last note plays, and nothing waits for
    /// it.</summary>
    public void Finish()
    {
        _finished = true;
        _stop.Set();
    }

    /// <summary>Stop without the last note, unless it is already on
    /// its way: a launch that failed did not finish.</summary>
    public void Dispose() => _stop.Set();

    /// <summary>The note for an amount done. The top one is kept for
    /// <see cref="Finish"/>.</summary>
    internal static int Step(double progress) =>
        Math.Clamp((int)(progress * Semitones), 0, Semitones - 1);

    internal static double Frequency(int step) => BaseHz * Math.Pow(2, step / 12.0);

    private void Play()
    {
        try
        {
            using var manager = new SoundManager(AudioSettings.DefaultPeriodFrames);
            // Two voices, so a note is not cut short by the next.
            var voices = new[] { manager.CreateSound(), manager.CreateSound() };
            var next = 0;
            void Sound(int step)
            {
                var voice = voices[next];
                next = 1 - next;
                voice.LoadPull(IndentTones.Tone(Frequency(step), manager.SampleRate));
                voice.Play();
            }

            var last = -1;
            do
            {
                var step = Step(Volatile.Read(ref _progress));
                if (step == last)
                    continue;
                last = step;
                Sound(step);
            }
            while (!_stop.Wait(SpacingMs));
            if (!_finished)
                return;
            Thread.Sleep(SpacingMs);
            Sound(Semitones);
            Thread.Sleep(NoteMs * 2);
        }
        catch (Exception)
        {
            // No device, or one that went away. Nothing about a launch
            // may depend on its tones.
        }
    }
}
