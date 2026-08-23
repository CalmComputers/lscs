using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.MediaPlayer;
using Srui;
using Srui.Audio;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The Media Player against docs/media-player-spec.md, over a
/// fake audio surface. One collection: the test seams are static.</summary>
[Collection("media-player")]
[CollectionDefinition("media-player", DisableParallelization = true)]
public sealed class MediaPlayerTests : IDisposable
{
    private readonly string _root;
    private FileIndexService? _index;
    private readonly Dictionary<string, ulong> _durations = new(StringComparer.OrdinalIgnoreCase);
    private ShellTestUi? _ui;
    private PlayerInstance? _player;

    public MediaPlayerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "lightspeed-mp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        PlayerInstance.CreatedForTest = player => _player = player;
        PlayerInstance.ProbeForTest = path =>
            _durations.TryGetValue(path, out var ms) ? ms : 0;
    }

    public void Dispose()
    {
        PlayerInstance.CreatedForTest = null;
        PlayerInstance.ProbeForTest = null;
        _index?.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private string MakeTrack(string name, ulong durationMs)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, new byte[] { 1 });
        _durations[path] = durationMs;
        return path;
    }

    /// <summary>Build the shell UI, starting the index over whatever
    /// the test has put in the sandbox by now - production ordering
    /// (roots have their content before indexing starts); starting it
    /// in the constructor put MakeTrack's files into the walk-to-
    /// watcher gap, where they were sometimes never seen.</summary>
    private ShellTestUi Ui()
    {
        _index = new FileIndexService(new[] { _root });
        _index.Start();
        return _ui = new ShellTestUi(MediaPlayerProgram.Create(_index));
    }

    private PlayerInstance Player => _player!;

    /// <summary>The channel the player opened on the shell's fake audio
    /// service, or null when it never opened one.</summary>
    private FakeAudioChannel? Audio => _ui?.Audio.Channel;

    // -- Loading --

    [Fact]
    public void FolderLoadsSortedWithProbedDurations()
    {
        MakeTrack("b.mp3", 60_000);
        MakeTrack("a.mp3", 30_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        Assert.Equal(Path.Combine(_root, "a.mp3"), Audio!.Loaded.Single());
        Assert.Contains("play", Audio.Calls);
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
        Assert.Null(Audio);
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

        Assert.Equal(real, Audio!.Loaded.Single());
        // The playlist id is the file stem - a name, not a path, so it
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

    // -- Transport --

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
        Assert.Contains("stop", Audio!.Calls);

        ui.Combo(KeyCombo.WithCtrl(Key.Char('p')));
        Assert.Equal(2, Audio.Loaded.Count); // reloaded, not resumed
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
        Assert.Equal(60, Audio!.VolumePercent);
        for (var i = 0; i < 6; i++)
            ui.Combo(KeyCombo.CtrlShift(Key.Up));
        Assert.Contains("100%", ui.Spoken());
        Assert.Equal(100, Audio.VolumePercent);
    }

    // -- Auto-advance --

    [Fact]
    public void AutoAdvanceAnnouncesAndStopsAtPlaylistEnd()
    {
        MakeTrack("a.mp3", 10_000);
        MakeTrack("b.mp3", 10_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        Audio!.AtEnd = true;
        Player.OnTick();
        Assert.Contains("Now playing b.mp3", ui.Spoken());
        Assert.Equal(2, Audio.Loaded.Count);

        Audio.AtEnd = true;
        Player.OnTick();
        Assert.Contains("End of playlist", ui.Spoken());
        Assert.Contains("pause", Audio.Calls);
    }

    [Fact]
    public void BackgroundedPlayerAdvancesSilentlyAndSpeaksOnReturn()
    {
        MakeTrack("a.mp3", 10_000);
        MakeTrack("b.mp3", 10_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        // Background the player behind a second hosted app.
        var player = ui.Host.Apps[0];
        var other = ui.Host.Add("Other");
        _ = new ListBox(other.App, "Elsewhere", new[] { "item" });
        ui.Host.Activate(other);
        ui.Drain();

        // The track ends while backgrounded: the advance still
        // happens, but the announcement is held.
        Audio!.AtEnd = true;
        Player.OnTick();
        Assert.Equal(2, Audio.Loaded.Count);
        Assert.DoesNotContain(ui.Spoken(), s => s.Contains("Now playing"));

        // Returning to the player flushes it on the next tick.
        ui.Host.Activate(player);
        ui.Drain();
        Player.OnTick();
        Assert.Contains("Now playing b.mp3", ui.Spoken());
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

        Audio!.AtEnd = true;
        Player.OnTick();
        Assert.DoesNotContain(ui.Spoken(), s => s.Contains("Now playing"));
        Assert.Equal(2, Audio.Loaded.Count); // still advanced, silently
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

        Audio!.AtEnd = true;
        Player.OnTick();
        Assert.Single(Audio.Loaded); // no advance: hold-at-end
    }

    // -- The merged timeline --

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
        Assert.Equal(10_000UL, Audio!.PositionMs);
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

        Assert.Equal(2, Audio!.Loaded.Count);
        Assert.EndsWith("b.mp3", Audio.Loaded[1]);
        Assert.Equal(45_000UL, Audio.PositionMs);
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
        Assert.Single(Audio!.Loaded);
        Assert.Equal(60_000UL, Audio.PositionMs);
    }

    [Fact]
    public void SeekBackFromTheEndUsesTheEntryDuration()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: Path.Combine(_root, "a.mp3"));
        ui.Drain();

        Audio!.AtEnd = true; // backend position now unreliable
        Audio.PositionMs = 0;
        ui.Combo(KeyCombo.WithCtrl(Key.Left)); // -10 s from the END

        // 60 s (entry duration) - 10 s = 50 s, and a reload (the
        // consumed channel cannot seek in place), and playback resumed.
        Assert.Equal(2, Audio.Loaded.Count);
        Assert.Equal(50_000UL, Audio.PositionMs);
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

    // -- Persistence --

    [Fact]
    public void FilePositionsHonorTheThreshold()
    {
        var shortTrack = MakeTrack("short.mp3", 30_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: shortTrack);
        ui.Drain();
        Player.Settings.SavePositionFilesIndex = 2; // Longer than 1 minute

        Audio!.PositionMs = 20_000;
        Player.SavePosition();
        Assert.Empty(Player.Settings.FilePositions); // 30 s < 1 min

        Player.Settings.SavePositionFilesIndex = 1; // Always
        Player.SavePosition();
        var saved = Assert.Single(Player.Settings.FilePositions);
        Assert.Equal(shortTrack, saved.Key);
        Assert.Equal(new SavedPosition(0, 20_000), saved.Value);
    }

    /// <summary>Close-time state is written while the channel is still
    /// alive: the shell reclaims a program's audio only after the
    /// instance's own close handlers have run, and the position comes
    /// out of the channel.</summary>
    [Fact]
    public void ClosingSavesThePositionBeforeTheChannelGoes()
    {
        var track = MakeTrack("long.mp3", 600_000);
        using var ui = Ui();
        var hosted = ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: track)!;
        ui.Drain();
        Player.Settings.SavePositionFilesIndex = 1; // Always
        Audio!.PositionMs = 100_000;

        hosted.Close();

        var saved = Assert.Single(Player.Settings.FilePositions);
        Assert.Equal(new SavedPosition(0, 100_000), saved.Value);
        Assert.True(Audio.IsDisposed);
    }

    [Fact]
    public void NeverMeansNever()
    {
        var track = MakeTrack("t.mp3", 600_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: track);
        ui.Drain();

        Audio!.PositionMs = 100_000;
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
        Audio!.PositionMs = 70_000; // 10 s into b
        Player.SavePosition();
        Player.SyncSettings();

        // A second instance resumes it by name. Its "Playing …"
        // announcement was stashed during construction (the app was
        // not yet foreground) and flushes on the first tick.
        var second = ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: "My Mix")!;
        Player.OnTick();
        Assert.Contains(ui.Spoken(), s => s.Contains("Playing b.mp3"));
        Assert.EndsWith("b.mp3", Audio!.Loaded.Last());
        // Restored offset: 10 s into the entry.
        Assert.Equal(10_000UL, Audio.PositionMs);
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

    // -- FX --

    [Fact]
    public void AddEffectAppendsTheTransparentBandAndApplies()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        FocusEffectsList(ui);
        ui.Host.HandleInput(InputEvent.TypeChar(' '));
        var spokenOnAdd = ui.Spoken();

        var fx = Assert.Single(Player.FxChain);
        Assert.Equal(FxKind.Band, fx.Kind);
        Assert.Equal(20, fx.Frequency);
        Assert.Equal(0, fx.GainDb);
        Assert.Contains(Audio!.Chains, chain => chain.Count == 1);
        // The editor dialog opened.
        Assert.Contains(spokenOnAdd, s => s.Contains("Edit Effect"));
    }

    [Fact]
    public void FxCommandKeysAreScopedToTheEffectsList()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();
        FocusEffectsList(ui);
        ui.Host.HandleInput(InputEvent.TypeChar(' '));
        ui.Drain();
        ui.Input(InputKind.Dismiss); // close the editor
        ui.Drain();

        // Off the list, Delete is not a chain command.
        ui.Input(InputKind.NavigatePrev);
        ui.Drain();
        ui.Input(InputKind.DeleteForward);
        ui.Drain();
        Assert.Single(Player.FxChain);

        // Back on it, Delete removes - no "Removed" announcement; the
        // list swap speaks the landing, here the now-empty chain.
        ui.Input(InputKind.NavigateNext);
        ui.Drain();
        ui.Input(InputKind.DeleteForward);
        var spoken = ui.Spoken();
        Assert.DoesNotContain(spoken, s => s.Contains("Removed"));
        Assert.Contains(spoken, s => s.Contains("empty"));
        Assert.Empty(Player.FxChain);
    }

    [Fact]
    public void ShiftArrowsReorderTheChain()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();
        FocusEffectsList(ui);
        foreach (var _ in "ab")
        {
            ui.Host.HandleInput(InputEvent.TypeChar(' '));
            ui.Drain();
            ui.Input(InputKind.Dismiss);
            ui.Drain();
        }
        Player.SetFxAt(1, new FxDef { Kind = FxKind.Lowpass, Frequency = 800, Order = 4 });
        ui.Input(InputKind.MoveToDocStart); // select the first effect
        ui.Drain();

        ui.Combo(KeyCombo.WithShift(Key.Down));
        Assert.Contains(ui.Spoken(), s => s.Contains("Moved to 2 of 2"));
        Assert.Equal(FxKind.Lowpass, Player.FxChain[0].Kind);
        Assert.Equal(FxKind.Band, Player.FxChain[1].Kind);

        // The selection rode along; the boundary refuses politely.
        ui.Combo(KeyCombo.WithShift(Key.Down));
        Assert.Contains(ui.Spoken(), s => s.Contains("Already last"));

        ui.Combo(KeyCombo.WithShift(Key.Up));
        Assert.Contains(ui.Spoken(), s => s.Contains("Moved to 1 of 2"));
        Assert.Equal(FxKind.Band, Player.FxChain[0].Kind);
    }

    [Fact]
    public void AltShortcutsJumpToTransportAndVolume()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('v'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Volume"));

        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('p'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Pause"));

        // The list jumps: seek step (still resting-named - no tick has
        // relabeled it with the position), playlist, and effects.
        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('t'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Seek Step"));

        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('l'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Playlist"));

        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('f'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Effects"));
    }

    [Fact]
    public void FxEditorAltShortcutsJumpToVisibleParametersOnly()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();
        FocusEffectsList(ui);
        ui.Host.HandleInput(InputEvent.TypeChar(' ')); // add Band, open editor
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('f'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Frequency"));
        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('g'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Gain"));
        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('q'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Q"));

        // A Band shows no wet field; its shortcut is inert.
        ui.Combo(KeyCombo.WithAlt(Key.Char('w')));
        Assert.DoesNotContain(ui.Spoken(), s => s.Contains("Wet"));
    }

    [Fact]
    public void PlainPAnnouncesThePosition()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        ui.Host.HandleInput(InputEvent.TypeChar('p'));
        Assert.Contains(ui.Spoken(), s => s.Contains("0 seconds of 1 minute"));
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
        FocusEffectsList(ui);
        ui.Host.HandleInput(InputEvent.TypeChar(' '));
        ui.Drain();
        ui.Input(InputKind.Dismiss); // close the editor
        ui.Drain();

        ui.Input(InputKind.DeleteForward);

        // The list swap does the speaking (the chain is now empty).
        Assert.Contains(ui.Spoken(), s => s.Contains("empty"));
        Assert.Empty(Player.FxChain);
    }

    [Fact]
    public void NewFxKindsMapToSoundEffects()
    {
        var reverb = new FxDef { Kind = FxKind.Reverb, IrPath = @"C:\irs\hall.wav", Wet = 0.5 };
        var soundReverb = Assert.IsType<SoundEffect.Reverb>(reverb.ToSoundEffect());
        Assert.Equal(@"C:\irs\hall.wav", soundReverb.IrPath);
        Assert.Equal(0.5, soundReverb.Wet);
        Assert.Equal("Reverb: hall, wet 0.5, decay 1", reverb.Summary);
        Assert.Equal(
            "Reverb: built-in IR, wet 0.3, decay 1",
            new FxDef { Kind = FxKind.Reverb }.Summary);

        var delay = new FxDef { Kind = FxKind.Delay, DelayMs = 250 };
        Assert.Equal(250, Assert.IsType<SoundEffect.Delay>(
            delay.ToSoundEffect()).DelayMs);
        Assert.IsType<SoundEffect.Distortion>(
            new FxDef { Kind = FxKind.Distortion }.ToSoundEffect());
        Assert.IsType<SoundEffect.Eq>(
            new FxDef { Kind = FxKind.Eq }.ToSoundEffect());
    }

    [Fact]
    public void ReverbAppliesLiveWithItsImpulseResponse()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        Player.AddEffect();
        ui.Drain();
        Player.SetFxAt(0, new FxDef { Kind = FxKind.Reverb, IrPath = @"C:\irs\hall.wav" });

        var applied = Assert.IsType<SoundEffect.Reverb>(
            Assert.Single(Audio!.Chains.Last()));
        Assert.Equal(@"C:\irs\hall.wav", applied.IrPath);
    }

    [Fact]
    public void TheIrPickerFeedsTheReverbFromTheOpenDialog()
    {
        MakeTrack("a.mp3", 60_000);
        MakeTrack("hall.wav", 1_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();

        // Add an effect and switch its type to Reverb (index 9).
        FocusEffectsList(ui);
        ui.Host.HandleInput(InputEvent.TypeChar(' '));
        ui.Drain();
        for (var i = 0; i < 9; i++)
            ui.Input(InputKind.MoveDown);
        ui.Drain();

        // Walk to the IR picker and open the shared file dialog.
        var onPicker = false;
        for (var i = 0; i < 20 && !onPicker; i++)
        {
            ui.Input(InputKind.NavigateNext);
            onPicker = ui.Spoken().Any(s => s.Contains("Impulse response"));
        }
        Assert.True(onPicker, "never reached the IR picker");
        ui.Input(InputKind.Activate);
        Assert.Contains(ui.Spoken(), s => s.Contains("Open file"));

        // Pick hall.wav; the editor applies it live.
        ui.Host.HandleInput(InputEvent.TypeChar('h'));
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("hall.wav"));
        ui.Input(InputKind.Activate);
        ui.Drain();

        var applied = Assert.IsType<SoundEffect.Reverb>(
            Assert.Single(Audio!.Chains.Last()));
        Assert.Equal(Path.Combine(_root, "hall.wav"), applied.IrPath);
        Assert.Contains(Player.FxChain, fx => fx.IrPath is not null);
    }

    [Fact]
    public void FxChainPersistsUnderThePlaylistName()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();
        Player.SavePlaylistAs("Mix");
        Player.AddEffect();
        ui.Drain();

        Assert.True(Player.Settings.PlaylistFxChains.ContainsKey("Mix"));

        // Reloading the playlist restores the chain and re-applies it.
        Player.LoadSavedPlaylist("Mix");
        ui.Drain();
        Assert.Single(Player.FxChain);
        Assert.Contains(Audio!.Chains, chain => chain.Count == 1);
    }

    [Fact]
    public void FxChainPersistsUnderAFolderAndLoadsWithIt()
    {
        MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();
        Player.AddEffect();
        ui.Drain();
        Assert.True(Player.Settings.PlaylistFxChains.ContainsKey(_root));

        // The next open of the folder is a new instance on the same
        // document; the chain comes back and is applied.
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: _root);
        ui.Drain();
        Assert.Single(Player.FxChain);
        Assert.Contains(Audio!.Chains, chain => chain.Count == 1);
    }

    [Fact]
    public void ASingleFileKeepsNoFxChain()
    {
        var track = MakeTrack("a.mp3", 60_000);
        using var ui = Ui();
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName, argument: track);
        ui.Drain();
        Player.AddEffect();
        ui.Drain();

        Assert.Single(Player.FxChain);
        Assert.Contains(Audio!.Chains, chain => chain.Count == 1);
        Assert.Empty(Player.Settings.PlaylistFxChains);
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
        ui.Audio.FailNextLoad = true;

        Player.LoadSavedPlaylist("Mix");
        Assert.Contains(ui.Spoken(), s => s.Contains("fake load failure"));
    }

    [Fact]
    public void AddFilesOpensInAndRemembersTheLastFolder()
    {
        var albums = Path.Combine(_root, "albums");
        Directory.CreateDirectory(albums);
        var track = Path.Combine(albums, "song.mp3");
        File.WriteAllBytes(track, new byte[] { 1 });
        _durations[track] = 30_000;
        using var ui = Ui();
        for (var i = 0; i < 500 && !_index!.IsReady; i++)
            Thread.Sleep(10);
        ui.Shell.Spawn(MediaPlayerProgram.ProgramName);
        ui.Drain();
        Player.Settings.LastFolder = _root;

        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('o'))));
        ui.Drain();
        // The dialog opened in the remembered root, whose only entry
        // is the albums folder: Enter browses in, Enter picks song.mp3.
        ui.Input(InputKind.Activate);
        ui.Drain();
        ui.Input(InputKind.Activate);
        ui.Drain();

        Assert.Equal(track, Audio!.Loaded.Single());
        // The picked file's folder is the next start folder.
        Assert.Equal(albums, Player.Settings.LastFolder);
    }

    // -- Helpers --

    /// <summary>Walk focus onto the effects list.</summary>
    private static void FocusEffectsList(ShellTestUi ui)
    {
        var landed = false;
        for (var i = 0; i < 12 && !landed; i++)
        {
            ui.Input(InputKind.NavigateNext);
            landed = ui.Spoken().Any(s => s.Contains("Effects"));
        }
        Assert.True(landed, "never reached the effects list");
    }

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
