using System.Globalization;
using System.Text.Json;

namespace Lightspeed.Intfic;

/// <summary>What a running story plays, as its interpreter's updates tell
/// it. There are three ways of telling. Glk has sound channels
/// (<c>schannels</c>), each with one sound at a time from a blorb. TADS has
/// SOUND tags in its text (<c>soundtags</c>), which go to four layers.
/// CalmAdventure names files to play, and what the music is now
/// (<c>sounds</c> and <c>music</c>). The first two are ours, added to
/// RemGlk and tadsr: native\PATCHES.md.</summary>
internal sealed class StorySounds(SoundPlayer player, SoundFiles files, Func<ulong> now) : IDisposable
{
    /// <summary>Something to tell the story: a sound that ended, or a
    /// volume that was reached.</summary>
    internal sealed record Notice(string Type, long Channel, long Sound, long Number);

    private readonly List<Notice> _notices = new();

    /// <summary>The next thing to tell the story, which has then been
    /// told.</summary>
    public Notice? Next()
    {
        if (_notices.Count == 0) return null;
        var next = _notices[0];
        _notices.RemoveAt(0);
        return next;
    }

    public void Receive(JsonElement update)
    {
        foreach (var op in Items(update, "schannels")) Channel(op);
        foreach (var tag in Items(update, "soundtags")) Tag(tag);
        foreach (var sound in Items(update, "sounds")) Effect(sound);
        if (update.TryGetProperty("music", out var music)) Music(music);
    }

    private static IEnumerable<JsonElement> Items(JsonElement update, string name) =>
        update.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object) : [];

    private static long Number(JsonElement from, string name, long without = 0) =>
        from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : without;

    private static string? Text(JsonElement from, string name) =>
        from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public void Tick()
    {
        foreach (var (id, channel) in _channels)
        {
            if (channel.Over == 0) continue;
            var gone = now() - channel.Since;
            if (gone >= channel.Over)
            {
                (channel.Level, channel.Over) = (channel.To, 0);
                if (channel.Reached != 0) _notices.Add(new("volume", id, 0, channel.Reached));
            }
            else channel.Level = channel.From + (channel.To - channel.From) * gone / channel.Over;
            if (channel.Voice is { } voice) voice.Level = channel.Level;
        }
        foreach (var layer in _layers.Values) Advance(layer);
    }

    /// <summary>The story is over. What was about to end does so, and the
    /// rest stops.</summary>
    public void End()
    {
        _channels.Clear();
        _layers.Clear();
        _notices.Clear();
        _music = null;
        player.Silence(butEffects: true);
    }

    public void Dispose()
    {
        End();
        player.Silence();
        // The files can't be deleted until they are closed.
        player.Release();
        files.Dispose();
    }

    // ── Glk ──

    private sealed class GlkChannel
    {
        public SoundPlayer.Voice? Voice;
        // What was last asked for, to know a late ending from this one's.
        public object? Playing;
        public bool Paused;
        // The volume is the channel's, playing or not, and so is a fade.
        public float Level = 1, From, To;
        public ulong Since, Over;
        public long Reached;
    }

    private readonly Dictionary<long, GlkChannel> _channels = new();

    private void Channel(JsonElement op)
    {
        var id = Number(op, "id");
        if (!_channels.TryGetValue(id, out var channel)) _channels[id] = channel = new();
        void Stop()
        {
            channel.Voice?.Stop();
            channel.Voice = null;
            // One that was stopped has not ended, so there is no saying so.
            _notices.RemoveAll(n => n.Channel == id && n.Type == "sound");
        }
        switch (Text(op, "op"))
        {
            case "play":
                Stop();
                var (sound, notify) = (Number(op, "snd"), Number(op, "notify"));
                var playing = new object();
                channel.Playing = playing;
                void Ended(bool played)
                {
                    if (channel.Playing != playing) return;
                    channel.Voice = null;
                    if (notify != 0) _notices.Add(new("sound", id, sound, notify));
                }
                if (files.Numbered(sound, out var sampled) is not { } path) { Ended(false); break; }
                channel.Voice = player.Play(path, sampled ? false : null, channel.Level, (int)Math.Clamp(Number(op, "repeats", 1), -1, int.MaxValue), ended: Ended);
                if (channel.Paused) channel.Voice?.Pause();
                break;
            case "stop":
                channel.Playing = null;
                Stop();
                break;
            case "pause":
                channel.Paused = true;
                channel.Voice?.Pause();
                break;
            case "unpause":
                channel.Paused = false;
                channel.Voice?.Resume();
                break;
            case "volume":
                var level = Math.Clamp(Number(op, "vol", 0x10000) / 65536f, 0f, 1f);
                var over = (ulong)Math.Max(0, Number(op, "dur"));
                // A fade that is replaced is never reached.
                (channel.From, channel.To, channel.Since, channel.Over, channel.Reached) = (channel.Level, level, now(), over, Number(op, "notify"));
                if (over > 0) break;
                channel.Level = level;
                if (channel.Voice is { } voice) voice.Level = level;
                if (channel.Reached != 0) _notices.Add(new("volume", id, 0, channel.Reached));
                break;
            case "destroy":
                channel.Playing = null;
                Stop();
                _notices.RemoveAll(n => n.Channel == id);
                _channels.Remove(id);
                break;
        }
    }

    // ── TADS ──

    /// <summary>A sound a tag asked for. Left is how many more times it
    /// plays, or less than none for ever.</summary>
    private sealed class Track
    {
        public required string Path;
        public int Left;
        public int? Chance;
        public string Sequence = "";
        public float Level = 1;
        public ulong FadeIn, FadeOut;
    }

    /// <summary>One of the four layers, which plays one sound at a time:
    /// those not heard yet, in turn, then those with times left.</summary>
    private sealed class Layer
    {
        public required bool Music;
        public readonly List<Track> Waiting = new(), Kept = new();
        public Track? Current;
        public SoundPlayer.Voice? Voice;
        public ulong ChanceAt;
    }

    private static readonly string[] LayerNames = ["foreground", "bgambient", "ambient", "background"];
    private readonly Dictionary<string, Layer> _layers = new();

    private Layer LayerOf(string name)
    {
        if (!_layers.TryGetValue(name, out var layer)) _layers[name] = layer = new() { Music = name == "background" };
        return layer;
    }

    private void Tag(JsonElement tag)
    {
        var attributes = new Dictionary<string, string>();
        foreach (var attribute in tag.EnumerateObject())
            if (attribute.Value.ValueKind == JsonValueKind.String) attributes[attribute.Name] = attribute.Value.GetString()!.Trim();
        var layerName = attributes.GetValueOrDefault("layer", "").ToLowerInvariant();
        var random = attributes.ContainsKey("random");
        if (!LayerNames.Contains(layerName)) layerName = random ? "ambient" : "foreground";

        // A duration in seconds, or CROSSFADE and one.
        ulong Fade(string name, out bool cross)
        {
            var value = attributes.GetValueOrDefault(name, "");
            cross = value.StartsWith("crossfade", StringComparison.OrdinalIgnoreCase);
            return double.TryParse(value.Split(',')[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                ? (ulong)(Math.Clamp(seconds, 0, 600) * 1000) : 0;
        }
        var fadeIn = Fade("fadein", out var crosses);
        var fadeOut = Fade("fadeout", out _);

        if (attributes.TryGetValue("cancel", out var cancel))
        {
            foreach (var (name, layer) in _layers)
            {
                if (LayerNames.Contains(cancel.ToLowerInvariant()) && !name.Equals(cancel, StringComparison.OrdinalIgnoreCase)) continue;
                layer.Waiting.Clear();
                layer.Kept.Clear();
                Cut(layer, fadeOut);
            }
        }
        // The time is up for MIDI: nothing here plays it.
        if (attributes.GetValueOrDefault("src", "") is not { Length: > 0 } source || files.Named(source) is not { } path
            || Path.GetExtension(path).ToLowerInvariant() is ".mid" or ".midi") return;
        var into = LayerOf(layerName);
        int Whole(string name, int without) => int.TryParse(attributes.GetValueOrDefault(name, ""), out var number) ? number : without;
        var track = new Track
        {
            Path = path,
            Left = attributes.GetValueOrDefault("repeat", random ? "loop" : "").Equals("loop", StringComparison.OrdinalIgnoreCase) ? -1 : Math.Max(1, Whole("repeat", 1)),
            Chance = random ? Math.Clamp(Whole("random", 100), 1, 100) : null,
            Sequence = attributes.GetValueOrDefault("sequence", "").ToLowerInvariant(),
            Level = Math.Clamp(Whole("volume", 100), 0, 100) / 100f,
            FadeIn = fadeIn, FadeOut = fadeOut,
        };
        if (track.Chance is not null) into.Kept.Add(track);
        else if (attributes.ContainsKey("interrupt"))
        {
            into.Waiting.Insert(0, track);
            Cut(into, crosses ? fadeIn : 0);
        }
        else into.Waiting.Add(track);
        // A loop gives way once it is through.
        if (into.Waiting.Count > 0) into.Voice?.Finish();
        Advance(into);
    }

    /// <summary>Stop what a layer is playing, for good.</summary>
    private static void Cut(Layer layer, ulong fade)
    {
        layer.Voice?.Stop(fade);
        if (layer.Current is { } current) layer.Kept.Remove(current);
        layer.Current = null;
        layer.Voice = null;
    }

    private void Advance(Layer layer)
    {
        if (layer.Current is { } playing)
        {
            // The last time through is the one that fades out.
            if (playing.FadeOut > 0 && layer.Voice is { Loops: false, StopsWhenFaded: false, RemainingMs: { } left } voice && left > 0
                && left <= playing.FadeOut && (playing.Left == 1 || layer.Waiting.Count > 0))
            {
                playing.FadeOut = 0;
                voice.Fade(voice.Level, 0, left);
            }
            return;
        }
        Track? next = null;
        if (layer.Waiting.Count > 0)
        {
            next = layer.Waiting[0];
            layer.Waiting.RemoveAt(0);
            // Ones that play now and then are not in the way of it
            if (next.Sequence is not ("random" or "cycle")) layer.Kept.RemoveAll(t => t.Chance is null);
            layer.Kept.Add(next);
        }
        else if (layer.Kept.Where(t => t.Chance is null).ToList() is { Count: > 0 } kept)
            next = kept[^1].Sequence == "random" ? kept[Random.Shared.Next(kept.Count)] : kept[0];
        else if (layer.Kept.Count > 0 && now() >= layer.ChanceAt)
        {
            // Once a second, each has its chance, in no order.
            layer.ChanceAt = now() + 1000;
            next = layer.Kept.OrderBy(_ => Random.Shared.Next()).FirstOrDefault(t => Random.Shared.Next(100) < t.Chance);
        }
        if (next is null) return;
        layer.Current = next;
        // Round and round without a gap when there is nothing else to play.
        var alone = next.Left < 0 && next.Chance is null && layer.Kept.Count == 1 && layer.Waiting.Count == 0;
        layer.Voice = player.Play(next.Path, layer.Music, next.Level, alone ? -1 : 1, next.FadeIn, played =>
        {
            if (layer.Current != next) return;
            layer.Current = null;
            layer.Voice = null;
            if (next.Left > 0) next.Left--;
            if (next.Left == 0 || !played) layer.Kept.Remove(next);
        });
        next.FadeIn = 0;
    }

    // ── CalmAdventure ──

    private SoundPlayer.Voice? _music;
    private string? _musicPath;
    private readonly List<SoundPlayer.Voice> _effects = new();

    private static float VolumeOf(JsonElement sound) => Math.Clamp(Number(sound, "volume", 100), 0, 100) / 100f;

    private void Effect(JsonElement sound)
    {
        if (sound.TryGetProperty("stop", out _))
        {
            foreach (var effect in _effects) effect.Stop();
            _effects.Clear();
            return;
        }
        if (Text(sound, "file") is not { } file || files.Named(file) is not { } path) return;
        SoundPlayer.Voice? voice = null;
        voice = player.Play(path, music: false, VolumeOf(sound), ended: _ => { if (voice is not null) _effects.Remove(voice); });
        if (voice is not null) _effects.Add(voice);
    }

    private void Music(JsonElement music)
    {
        var path = music.ValueKind == JsonValueKind.Object && Text(music, "file") is { } file ? files.Named(file) : null;
        // The same at another volume plays on.
        if (path is not null && path == _musicPath && _music is not null) { _music.Level = VolumeOf(music); return; }
        _music?.Stop();
        (_music, _musicPath) = (path is null ? null : player.Play(path, music: true, VolumeOf(music), times: -1), path);
    }
}
