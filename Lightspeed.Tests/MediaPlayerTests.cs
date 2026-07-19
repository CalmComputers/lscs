using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.MediaPlayer;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The Media Player against docs/media-player-spec.md, over a
/// fake audio surface. One collection: the test seams are static.</summary>
[Collection("media-player")]
[CollectionDefinition("media-player", DisableParallelization = true)]
public sealed class MediaPlayerTests : IDisposable
{
    private readonly string _root;
    private readonly FileIndexService _index;
    private readonly Dictionary<string, ulong> _durations = new(StringComparer.OrdinalIgnoreCase);
    private FakeAudio? _audio;

    public MediaPlayerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "lightspeed-mp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _index = new FileIndexService(new[] { _root });
        _index.Start();
        PlayerInstance.AudioFactoryForTest = _ => _audio = new FakeAudio();
        PlayerInstance.ProbeForTest = path =>
            _durations.TryGetValue(path, out var ms) ? ms : 0;
    }

    public void Dispose()
    {
        PlayerInstance.AudioFactoryForTest = null;
        PlayerInstance.ProbeForTest = null;
        PlayerInstance.LastCreatedForTest = null;
        _index.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private string MakeTrack(string name, ulong durationMs)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, new byte[] { 1 });
        _durations[path] = durationMs;
        return path;
    }

    private ShellTestUi Ui() => new(MediaPlayerProgram.Create(_index));

    private PlayerInstance Player => PlayerInstance.LastCreatedForTest!;

    private sealed class FakeAudio : IPlayerAudio
    {
        public List<string> Loaded { get; } = new();
        public List<string> Calls { get; } = new();
        public List<IReadOnlyList<FxDef>> Chains { get; } = new();
        public int Volume { get; private set; } = -1;
        public bool IsLoaded { get; private set; }
        public bool AtEnd { get; set; }
        public ulong PositionMs { get; set; }
        public bool PhononAvailable => false;
        public bool FailNextLoad { get; set; }

        public void Load(string path)
        {
            if (FailNextLoad)
            {
                FailNextLoad = false;
                throw new Srui.Audio.AudioException("fake load failure");
            }
            Loaded.Add(path);
            IsLoaded = true;
            AtEnd = false;
            PositionMs = 0;
        }

        public void Play() => Calls.Add("play");

        public void Pause() => Calls.Add("pause");

        public void Stop() => Calls.Add("stop");

        public void SetVolume(int volume) => Volume = volume;

        public void ApplyFxChain(IReadOnlyList<FxDef> chain) => Chains.Add(chain.ToList());

        public void Dispose()
        {
        }
    }

    // ── Loading ──

    [Fact]
    public void FolderLoadsSortedWithProbedDurations()
    {
        MakeTrack("b.mp3", 60_000);
        MakeTrack("a.mp3", 30_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        Assert.Equal(Path.Combine(_root, "a.mp3"), _audio!.Loaded.Single());
        Assert.Contains("play", _audio.Calls);
        Assert.Equal("a.mp3, Media Player", ui.Host.Apps[0].Name);
    }

    [Fact]
    public void ZeroByteFilesAreRefusedAloud()
    {
        var path = Path.Combine(_root, "empty.mp3");
        File.WriteAllBytes(path, Array.Empty<byte>());
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: path);
        var heard = TickUntilHeard(ui, "0 bytes");
        Assert.Contains(heard, s => s.Contains("empty.mp3 is 0 bytes"));
        Assert.Null(_audio);
    }

    [Fact]
    public void M3uSkipsCommentsAndMissingFiles()
    {
        var real = MakeTrack("song.mp3", 45_000);
        var m3u = Path.Combine(_root, "list.m3u");
        File.WriteAllLines(m3u, new[]
        {
            "# a comment", "", real, Path.Combine(_root, "missing.mp3"),
        });
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: m3u);
        ui.Drain();

        Assert.Equal(real, _audio!.Loaded.Single());
        // The playlist id is the file stem — a name, not a path, so it
        // persists in the playlist store.
        Player.SavePosition();
        Assert.True(Player.Settings.PlaylistPositions.ContainsKey("list"));
    }

    [Fact]
    public void UnknownSavedPlaylistNameWarns()
    {
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: "no such playlist");
        var heard = TickUntilHeard(ui, "No saved playlist");
        Assert.Contains(heard, s => s.Contains("No saved playlist named no such playlist"));
    }

    // ── Transport ──

    [Fact]
    public void PlayPauseCycleSpeaksTheSpecStrings()
    {
        MakeTrack("tune.mp3", 90_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: Path.Combine(_root, "tune.mp3"));
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('p'))));
        Assert.Contains("Paused", ui.Spoken());
        ui.Combo(KeyCombo.WithCtrl(Key.Char('p')));
        Assert.Contains("Playing tune.mp3", ui.Spoken());
    }

    [Fact]
    public void EmptyPlaylistRefusesTransport()
    {
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName);
        ui.Drain();

        ui.Combo(KeyCombo.WithCtrl(Key.Char('p')));
        Assert.Contains("Playlist is empty", ui.Spoken());
    }

    [Fact]
    public void StopSpeaksAndForcesReloadOnNextPlay()
    {
        MakeTrack("tune.mp3", 90_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: Path.Combine(_root, "tune.mp3"));
        ui.Drain();

        ui.Combo(KeyCombo.CtrlShift(Key.Char('x')));
        Assert.Contains("Stopped", ui.Spoken());
        Assert.Contains("stop", _audio!.Calls);

        ui.Combo(KeyCombo.WithCtrl(Key.Char('p')));
        Assert.Equal(2, _audio.Loaded.Count); // reloaded, not resumed
        Assert.Contains("Playing tune.mp3", ui.Spoken());
    }

    [Fact]
    public void SkipAtTheEdgesSpeaksBoundaries()
    {
        MakeTrack("a.mp3", 10_000);
        MakeTrack("b.mp3", 10_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        ui.Combo(KeyCombo.CtrlShift(Key.Left));
        Assert.Contains("first track", ui.Spoken());
        ui.Combo(KeyCombo.CtrlShift(Key.Right));
        Assert.Contains("Playing b.mp3", ui.Spoken());
        ui.Combo(KeyCombo.CtrlShift(Key.Right));
        Assert.Contains("last track", ui.Spoken());
    }

    [Fact]
    public void VolumeStepsClampAndSpeakPercent()
    {
        MakeTrack("tune.mp3", 90_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: Path.Combine(_root, "tune.mp3"));
        ui.Drain();

        ui.Combo(KeyCombo.CtrlShift(Key.Up));
        Assert.Contains("60%", ui.Spoken());
        Assert.Equal(60, _audio!.Volume);
        for (var i = 0; i < 6; i++)
            ui.Combo(KeyCombo.CtrlShift(Key.Up));
        Assert.Contains("100%", ui.Spoken());
        Assert.Equal(100, _audio.Volume);
    }

    // ── Auto-advance ──

    [Fact]
    public void AutoAdvanceAnnouncesAndStopsAtPlaylistEnd()
    {
        MakeTrack("a.mp3", 10_000);
        MakeTrack("b.mp3", 10_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        _audio!.AtEnd = true;
        Player.OnTick();
        Assert.Contains("Now playing b.mp3", ui.Spoken());
        Assert.Equal(2, _audio.Loaded.Count);

        _audio.AtEnd = true;
        Player.OnTick();
        Assert.Contains("End of playlist", ui.Spoken());
        Assert.Contains("pause", _audio.Calls);
    }

    [Fact]
    public void AutoAdvanceHonorsTheAnnouncementSetting()
    {
        MakeTrack("a.mp3", 10_000);
        MakeTrack("b.mp3", 10_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();
        Player.Settings.AnnouncePlayback = false;

        _audio!.AtEnd = true;
        Player.OnTick();
        Assert.DoesNotContain(ui.Spoken(), s => s.Contains("Now playing"));
        Assert.Equal(2, _audio.Loaded.Count); // still advanced, silently
    }

    [Fact]
    public void SeekToEndHoldsAgainstAutoAdvance()
    {
        MakeTrack("a.mp3", 10_000);
        MakeTrack("b.mp3", 10_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        // Step up to "beginning or end" (index 6), then seek forward.
        for (var i = 0; i < 6; i++)
            ui.Combo(KeyCombo.WithCtrl(Key.Up));
        ui.Drain();
        ui.Combo(KeyCombo.WithCtrl(Key.Right));
        ui.Drain();

        _audio!.AtEnd = true;
        Player.OnTick();
        Assert.Single(_audio.Loaded); // no advance: hold-at-end
    }

    // ── The merged timeline ──

    [Fact]
    public void TimeSeekSpeaksGlobalPosition()
    {
        MakeTrack("a.mp3", 60_000);
        MakeTrack("b.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        ui.Combo(KeyCombo.WithCtrl(Key.Right)); // +10 s
        Assert.Contains("10 seconds of 2 minutes 0 seconds", ui.Spoken());
        Assert.Equal(10_000UL, _audio!.PositionMs);
    }

    [Fact]
    public void SeekAcrossTheFileBoundaryLoadsTheNextFile()
    {
        MakeTrack("a.mp3", 15_000);
        MakeTrack("b.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        // Step to 1 minute, seek forward: 60 s lands 45 s into b.
        ui.Combo(KeyCombo.WithCtrl(Key.Up));
        ui.Combo(KeyCombo.WithCtrl(Key.Up));
        ui.Drain();
        ui.Combo(KeyCombo.WithCtrl(Key.Right));

        Assert.Equal(2, _audio!.Loaded.Count);
        Assert.EndsWith("b.mp3", _audio.Loaded[1]);
        Assert.Equal(45_000UL, _audio.PositionMs);
        Assert.Contains("1 minute 0 seconds of 1 minute 15 seconds", ui.Spoken());
    }

    [Fact]
    public void ChapterSeeksStayInTheSameFile()
    {
        // A chaptered playlist: same path, two chapters.
        var book = MakeTrack("book.m4a", 0);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName);
        ui.Drain();
        Player.Settings.SavedPlaylists["Book"] = new List<PlaylistEntry>
        {
            new(book, "Chapter One", 0, 60_000),
            new(book, "Chapter Two", 60_000, 60_000),
        };
        Player.LoadSavedPlaylist("Book");
        ui.Drain();

        ui.Combo(KeyCombo.CtrlShift(Key.Right)); // next chapter
        Assert.Contains("Playing Chapter Two", ui.Spoken());
        // One load only: the chapter transition was an in-place seek
        // to the chapter's absolute offset.
        Assert.Single(_audio!.Loaded);
        Assert.Equal(60_000UL, _audio.PositionMs);
    }

    [Fact]
    public void SeekBackFromTheEndUsesTheEntryDuration()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: Path.Combine(_root, "a.mp3"));
        ui.Drain();

        _audio!.AtEnd = true; // backend position now unreliable
        _audio.PositionMs = 0;
        ui.Combo(KeyCombo.WithCtrl(Key.Left)); // -10 s from the END

        // 60 s (entry duration) - 10 s = 50 s, and a reload (the
        // consumed channel cannot seek in place), and playback resumed.
        Assert.Equal(2, _audio.Loaded.Count);
        Assert.Equal(50_000UL, _audio.PositionMs);
        Assert.Contains("50 seconds of 1 minute 0 seconds", ui.Spoken());
    }

    [Fact]
    public void SeekStepChangesSpeakTheStep()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        ui.Combo(KeyCombo.WithCtrl(Key.Up));
        Assert.Contains("30 seconds", ui.Spoken());
        ui.Combo(KeyCombo.WithCtrl(Key.Down));
        Assert.Contains("10 seconds", ui.Spoken());
        ui.Combo(KeyCombo.WithCtrl(Key.Down)); // clamped at the bottom
        Assert.Contains("10 seconds", ui.Spoken());
    }

    // ── Persistence ──

    [Fact]
    public void FilePositionsHonorTheThreshold()
    {
        var shortTrack = MakeTrack("short.mp3", 30_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: shortTrack);
        ui.Drain();
        Player.Settings.SavePositionFilesIndex = 2; // Longer than 1 minute

        _audio!.PositionMs = 20_000;
        Player.SavePosition();
        Assert.Empty(Player.Settings.FilePositions); // 30 s < 1 min

        Player.Settings.SavePositionFilesIndex = 1; // Always
        Player.SavePosition();
        var saved = Assert.Single(Player.Settings.FilePositions);
        Assert.Equal(shortTrack, saved.Key);
        Assert.Equal(new SavedPosition(0, 20_000), saved.Value);
    }

    [Fact]
    public void NeverMeansNever()
    {
        var track = MakeTrack("t.mp3", 600_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: track);
        ui.Drain();

        _audio!.PositionMs = 100_000;
        Player.SavePosition(); // default index 0 = Never
        Assert.Empty(Player.Settings.FilePositions);
    }

    [Fact]
    public void SavedPlaylistRoundTripRestoresPositionAndPlays()
    {
        var a = MakeTrack("a.mp3", 60_000);
        var b = MakeTrack("b.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        Player.SavePlaylistAs("My Mix");
        Assert.Contains("Saved My Mix", ui.Spoken());
        _audio!.PositionMs = 70_000; // 10 s into b
        Player.SavePosition();
        Player.SaveAll();

        // A second instance resumes it by name. Its "Playing …"
        // announcement was stashed during construction (the app was
        // not yet foreground) and flushes on the first tick.
        var second = ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: "My Mix");
        Player.OnTick();
        Assert.Contains(ui.Spoken(), s => s.Contains("Playing b.mp3"));
        Assert.EndsWith("b.mp3", _audio!.Loaded.Last());
        // Restored offset: 10 s into the entry.
        Assert.Equal(10_000UL, _audio.PositionMs);
        _ = second;
        _ = a;
        _ = b;
    }

    [Fact]
    public void SavedPlaylistsSurfaceInSearch()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();
        Player.SavePlaylistAs("Evening Jazz");

        var provider = new PlaylistSearchProvider(ui.Shell.Settings);
        var result = Assert.Single(provider.Search("jazz"));
        Assert.Equal("Evening Jazz", result.Title);
        Assert.Equal("playlist", result.Category);
        Assert.Equal(new SearchAction.Spawn(MediaPlayerProgram.ProgramName, "Evening Jazz"),
            result.Action);
    }

    // ── FX ──

    [Fact]
    public void AddEffectAppendsTheTransparentBandAndApplies()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        ui.Combo(KeyCombo.WithCtrl(Key.Char('e')));
        var spokenOnAdd = ui.Spoken();

        var fx = Assert.Single(Player.FxChain);
        Assert.Equal(FxKind.Band, fx.Kind);
        Assert.Equal(20, fx.Frequency);
        Assert.Equal(0, fx.GainDb);
        Assert.Contains(_audio!.Chains, chain => chain.Count == 1);
        // The editor dialog opened.
        Assert.Contains(spokenOnAdd, s => s.Contains("Edit Effect"));
    }

    [Fact]
    public void FxManagementIsGatedOnTheEffectsList()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();
        ui.Combo(KeyCombo.WithCtrl(Key.Char('e')));
        ui.Drain();
        ui.Input(InputKind.Dismiss); // close the editor
        ui.Drain();

        // Focus is not on the effects list.
        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        ui.Drain();
        foreach (var c in "remove")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Input(InputKind.Activate);

        Assert.Contains(ui.Spoken(),
            s => s.Contains("These commands can only be used from the effects list."));
        Assert.Single(Player.FxChain);
    }

    [Fact]
    public void RemovingTheLastEffectFromTheEffectsListSpeaksAndSurvives()
    {
        // Regression: with the effects list focused, removing the last
        // effect shrank the chain before the list swap, and the list
        // engine's spoken-delta read of the outgoing selection indexed
        // past the end.
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();
        ui.Combo(KeyCombo.WithCtrl(Key.Char('e')));
        ui.Drain();
        ui.Input(InputKind.Dismiss); // close the editor
        ui.Drain();

        // Walk focus onto the effects list.
        var landed = false;
        for (var i = 0; i < 12 && !landed; i++)
        {
            ui.Input(InputKind.NavigateNext);
            landed = ui.Spoken().Any(s => s.Contains("Effects"));
        }
        Assert.True(landed, "never reached the effects list");

        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        ui.Drain();
        foreach (var c in "remove")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Input(InputKind.Activate);

        Assert.Contains(ui.Spoken(), s => s.Contains("Removed"));
        Assert.Empty(Player.FxChain);
    }

    [Fact]
    public void FxChainPersistsUnderThePlaylistName()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();
        Player.SavePlaylistAs("Mix");
        ui.Combo(KeyCombo.WithCtrl(Key.Char('e')));
        ui.Drain();

        Assert.True(Player.Settings.PlaylistFxChains.ContainsKey("Mix"));

        // Reloading the playlist restores the chain and re-applies it.
        Player.LoadSavedPlaylist("Mix");
        ui.Drain();
        Assert.Single(Player.FxChain);
        Assert.Contains(_audio!.Chains, chain => chain.Count == 1);
    }

    [Fact]
    public void LoadFailureSpeaksAndClearsPlaying()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName);
        ui.Drain();
        Player.Settings.SavedPlaylists["Mix"] = new List<PlaylistEntry>
        {
            new(Path.Combine(_root, "a.mp3"), "a.mp3", 0, 60_000),
        };
        _audio = new FakeAudio { FailNextLoad = true };
        PlayerInstance.AudioFactoryForTest = _ => _audio;

        Player.LoadSavedPlaylist("Mix");
        Assert.Contains(ui.Spoken(), s => s.Contains("fake load failure"));
    }

    // ── Helpers ──

    private List<string> TickUntilHeard(ShellTestUi ui, string fragment)
    {
        var heard = new List<string>();
        for (var i = 0; i < 100 && !heard.Any(s => s.Contains(fragment)); i++)
        {
            Player.OnTick();
            heard.AddRange(ui.Spoken());
        }
        return heard;
    }
}
