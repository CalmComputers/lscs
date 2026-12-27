using Lightspeed.Core;

namespace Lightspeed.Intfic;

/// <summary>What a world plays: any number of voices at once, each music
/// or an effect, under a master volume and one for each of the two.
/// Everything is done on the app thread, in <see cref="Tick"/>.</summary>
internal sealed class SoundPlayer(Func<IAudioChannel> open, Func<ulong> now, Func<(int Master, int Music, int Effects)> volumes) : IDisposable
{
    /// <summary>A finite sound this long is music, when nothing else says
    /// which it is.</summary>
    internal const ulong MusicMs = 30_000;

    private readonly List<Voice> _voices = new();
    // Channels between sounds, used again before another is opened.
    private readonly Stack<IAudioChannel> _idle = new();
    private readonly List<Action> _ended = new();

    /// <summary>While on, an effect that would end by itself is passed
    /// over as if it had: a replay goes by in an instant.</summary>
    public bool Quiet { get; set; }

    /// <summary>One sound, from when it starts until it ends or is
    /// stopped, after which nothing done to it matters.</summary>
    internal sealed class Voice(SoundPlayer player, IAudioChannel channel, string path, bool music, int times, Action<bool>? ended)
    {
        internal IAudioChannel Channel => channel;
        internal readonly Action<bool>? Ended = ended;
        internal readonly string Path = path;
        internal int Left = times;
        internal bool Paused, StopsWhenFaded;
        private float _from = 1, _to = 1;
        private ulong _since, _over;

        public bool Music => music;
        public bool Loops => Left < 0;

        /// <summary>How long is left of this time through, or null when
        /// the length isn't known.</summary>
        public ulong? RemainingMs => channel.LengthMs is > 0 and var length ? length - Math.Min(length, channel.PositionMs) : null;

        /// <summary>How loud it is itself, 0 to 1, before the volumes.</summary>
        public float Level
        {
            get
            {
                var gone = player.Now - _since;
                return gone >= _over ? _to : _from + (_to - _from) * gone / _over;
            }
            set { (_from, _to, _over) = (value, value, 0); Apply(); }
        }

        public void Fade(float from, float to, ulong ms)
        {
            (_from, _to, _since, _over) = (from, to, player.Now, ms);
            Apply();
        }

        internal bool Fading => _over > 0;

        internal void Apply()
        {
            channel.Volume = Math.Clamp(Level * player.Share(music), 0f, 1f);
            if (player.Now - _since >= _over) _over = 0;
        }

        /// <summary>Let a loop end with this time through.</summary>
        public void Finish()
        {
            if (!Loops) return;
            Left = 1;
            channel.Looping = false;
        }

        public void Pause()
        {
            if (Paused || !player._voices.Contains(this)) return;
            Paused = true;
            channel.Pause();
        }

        public void Resume()
        {
            if (!Paused || !player._voices.Contains(this)) return;
            Paused = false;
            channel.Play();
        }

        /// <summary>Stop it, over some time if any is given.</summary>
        public void Stop(ulong fade = 0)
        {
            if (!player._voices.Contains(this)) return;
            if (fade == 0 || Paused) { player.Drop(this); return; }
            StopsWhenFaded = true;
            Fade(Level, 0, fade);
        }
    }

    private ulong Now => now();

    /// <summary>The volumes over an effect or music, 0 to 1.</summary>
    public float Share(bool music)
    {
        var (master, forMusic, forEffects) = volumes();
        return master / 100f * ((music ? forMusic : forEffects) / 100f);
    }

    /// <summary>Play a file so many times, or for ever if that is less
    /// than none.</summary>
    /// <param name="music">Null for one that nobody has said: a loop, or
    /// one that is long, is music.</param>
    /// <param name="ended">Told once it has ended by itself, never when it
    /// was stopped: true if it played, false if it couldn't.</param>
    public Voice? Play(string path, bool? music, float level = 1, int times = 1, ulong fadeIn = 0, Action<bool>? ended = null)
    {
        IAudioChannel? channel = null;
        try
        {
            channel = _idle.Count > 0 ? _idle.Pop() : open();
            channel.Load(path);
            var isMusic = music ?? (times < 0 || channel.LengthMs >= MusicMs);
            if (Quiet && !isMusic && times > 0)
            {
                Rest(channel);
                if (ended is not null) _ended.Add(() => ended(true));
                return null;
            }
            var voice = new Voice(this, channel, path, isMusic, times, ended);
            channel.Looping = voice.Loops;
            if (fadeIn > 0) voice.Fade(0, level, fadeIn); else voice.Level = level;
            channel.Play();
            _voices.Add(voice);
            return voice;
        }
        catch (Exception)
        {
            // No device, or a file it will not open.
            channel?.Dispose();
            if (ended is not null) _ended.Add(() => ended(false));
            return null;
        }
    }

    private void Drop(Voice voice)
    {
        if (_voices.Remove(voice)) Rest(voice.Channel);
    }

    private void Rest(IAudioChannel channel)
    {
        channel.Stop();
        _idle.Push(channel);
    }

    /// <summary>Stop everything, or all but the effects that will end by
    /// themselves.</summary>
    public void Silence(bool butEffects = false)
    {
        _ended.Clear();
        foreach (var voice in _voices.ToList())
            if (!butEffects || voice.Music || voice.Loops || voice.Paused) Drop(voice);
    }

    /// <summary>Close the files of sounds that have stopped.</summary>
    public void Release()
    {
        while (_idle.TryPop(out var channel)) channel.Dispose();
    }

    /// <summary>Have a change of the volumes heard.</summary>
    public void Apply()
    {
        foreach (var voice in _voices) voice.Apply();
    }

    public void Tick()
    {
        foreach (var voice in _voices.ToList())
        {
            if (voice.Fading) voice.Apply();
            if (voice.StopsWhenFaded && !voice.Fading) { Drop(voice); continue; }
            if (voice.Paused || !voice.Channel.AtEnd) continue;
            if (voice.Left > 1)
            {
                voice.Left--;
                try
                {
                    voice.Channel.Load(voice.Path);
                    voice.Channel.Play();
                    continue;
                }
                catch (Exception) { /* It has gone since: that was the last time. */ }
            }
            Drop(voice);
            if (voice.Ended is { } ended) _ended.Add(() => ended(true));
        }
        // These can play something else, or stop everything.
        var done = _ended.ToList();
        _ended.Clear();
        foreach (var ended in done) ended();
    }

    public void Dispose()
    {
        Silence();
        Release();
    }
}
