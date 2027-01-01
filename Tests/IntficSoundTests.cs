using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.Intfic;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The sound of stories: what an interpreter can say of it, the
/// files it comes from, and the volumes. Then each real interpreter on a
/// story made here with the real compilers.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficSoundTests
{
    private sealed class FakeStory : IStoryProcess
    {
        public Queue<StoryEvent> Events { get; } = new();
        public List<JsonElement> Sent { get; } = new();
        public bool TryRead(out StoryEvent? item) => Events.TryDequeue(out item);
        public void Send(string json) => Sent.Add(JsonDocument.Parse(json).RootElement.Clone());
        public void Dispose() { }
    }

    /// <summary>A story with a fake interpreter, and what it plays.</summary>
    private sealed class Playing : IDisposable
    {
        public readonly IndexSandbox Sandbox = new();
        public readonly FakeStory Story = new();
        public readonly ShellTestUi Ui;
        private int _gen;

        public Playing(string name, byte[]? story = null, params string[] files)
        {
            var path = Sandbox.Path(name);
            File.WriteAllBytes(path, story ?? []);
            foreach (var file in files) File.WriteAllText(Sandbox.Path(file), "");
            Ui = new ShellTestUi(IntficProgram.Create(Sandbox.Index, (_, _) => throw new Exception("No MUD here"), _ => Story));
            Ui.Spawn("Intfic", path);
            Ui.Expect($"{Path.GetFileNameWithoutExtension(name)}, Intfic", "console input blank");
            Ui.Wait(1);
        }

        /// <summary>An update with some sound in it, and a command wanted.</summary>
        public void Update(string sound)
        {
            Story.Events.Enqueue(new StoryEvent.Output($$"""{"type":"update","gen":{{++_gen}},"windows":[{"id":26,"type":"buffer"}],{{sound}},"input":[{"id":26,"gen":{{_gen}},"type":"line"}]}"""));
            Ui.Wait(10);
        }

        public List<FakeAudioChannel> Channels => Ui.Audio.Channels;

        /// <summary>The names of the files sounding now, in the order of
        /// their channels.</summary>
        public string[] Heard => [.. Channels.Where(c => c.IsPlaying).Select(c => Path.GetFileName(c.Loaded[^1]))];

        public void EndOf(string file)
        {
            Channels.Single(c => c.IsPlaying && Path.GetFileName(c.Loaded[^1]) == file).AtEnd = true;
            Ui.Wait(20);
        }

        public void Dispose() { Ui.Dispose(); Sandbox.Dispose(); }
    }

    private static byte[] SoundBlorb(IndexSandbox sandbox)
    {
        var (ogg, aiff) = (sandbox.Path("theme.ogg"), sandbox.Path("bell.aiff"));
        File.WriteAllBytes(ogg, "theme"u8.ToArray());
        File.WriteAllBytes(aiff, Aiff());
        return SoundFiles.MakeBlorb(new byte[64], glulx: true, [(3, ogg), (4, aiff), (9, sandbox.Path("gone.ogg"))]);
    }

    /// <summary>Two 16-bit samples at 22050 Hz.</summary>
    private static byte[] Aiff()
    {
        byte[] rate = [0x40, 0x0D, 0xAC, 0x44, 0, 0, 0, 0, 0, 0];
        byte[] common = [.. "COMM"u8, 0, 0, 0, 18, 0, 1, 0, 0, 0, 2, 0, 16, .. rate];
        byte[] samples = [.. "SSND"u8, 0, 0, 0, 12, 0, 0, 0, 0, 0, 0, 0, 0, 0x12, 0x34, 0xAB, 0xCD];
        var whole = new byte[] { 0, 0, 0, (byte)(4 + common.Length + samples.Length) };
        return [.. "FORM"u8, .. whole, .. "AIFF"u8, .. common, .. samples];
    }

    [Fact]
    public void AnAiffBecomesAWave()
    {
        var wave = SoundFiles.Wave(Aiff())!;
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wave, 0, 4));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(22)));
        Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(34)));
        Assert.Equal([0x34, 0x12, 0xCD, 0xAB], wave[44..]);
        Assert.Null(SoundFiles.Wave("not one at all"u8.ToArray()));
    }

    [Fact]
    public void GlkChannelsPlayRepeatFadeAndSayWhenTheyEnd()
    {
        using var made = new IndexSandbox();
        using var game = new Playing("cave.gblorb", SoundBlorb(made));
        Assert.Contains("sound", game.Story.Sent[0].GetProperty("support").EnumerateArray().Select(s => s.GetString()));
        game.Update("""
            "schannels":[{"id":1,"op":"play","snd":3,"repeats":-1,"notify":0},{"id":2,"op":"volume","vol":32768,"dur":0,"notify":0},
            {"id":2,"op":"play","snd":4,"repeats":2,"notify":7}]
            """);
        // A loop is music, at half until it is turned up. The bell is not.
        var (theme, bell) = (game.Channels[0], game.Channels[1]);
        Assert.Equal(("theme", ".ogg"), (File.ReadAllText(theme.Loaded[0]), Path.GetExtension(theme.Loaded[0])));
        Assert.Equal(".wav", Path.GetExtension(bell.Loaded[0]));
        Assert.Equal((true, 50, false, 50), (theme.Looping, theme.VolumePercent, bell.Looping, bell.VolumePercent));
        // Twice, and then the story is told, once.
        bell.AtEnd = true; game.Ui.Wait(20);
        Assert.True(bell.IsPlaying);
        Assert.Equal(2, bell.Loaded.Count);
        Assert.Single(game.Story.Sent);
        bell.AtEnd = true; game.Ui.Wait(50);
        Assert.Equal(2, game.Story.Sent.Count);
        var told = game.Story.Sent[1];
        Assert.Equal("""{"type":"sound","gen":1,"snd":4,"notify":7}""", told.GetRawText());
        // A fade: half way, then there.
        game.Update("""  "schannels":[{"id":1,"op":"volume","vol":0,"dur":1000,"notify":8}]  """);
        game.Ui.Wait(500);
        Assert.InRange(theme.VolumePercent, 20, 30);
        game.Ui.Wait(600);
        Assert.Equal(0, theme.VolumePercent);
        Assert.Equal("""{"type":"volume","gen":2,"notify":8}""", game.Story.Sent[^1].GetRawText());
        // Paused and gone on with; one that is stopped says nothing.
        game.Update("""  "schannels":[{"id":1,"op":"pause"},{"id":2,"op":"play","snd":4,"repeats":1,"notify":9}]  """);
        Assert.False(theme.IsPlaying);
        game.Update("""  "schannels":[{"id":1,"op":"unpause"},{"id":2,"op":"stop"}]  """);
        Assert.True(theme.IsPlaying);
        Assert.False(bell.IsPlaying);
        game.Ui.Wait(50);
        Assert.Equal(3, game.Story.Sent.Count);
        // One the blorb hasn't got has ended already.
        game.Update("""  "schannels":[{"id":2,"op":"play","snd":77,"repeats":1,"notify":5}]  """);
        game.Ui.Wait(20);
        Assert.Equal(77, game.Story.Sent[^1].GetProperty("snd").GetInt32());
        // The files go with the story.
        var folder = Path.GetDirectoryName(theme.Loaded[0])!;
        Assert.True(Directory.Exists(folder));
        game.Ui.Press("ctrl+w"); game.Ui.Wait(10);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void AStoryWithNoBlorbHasTheOneOfItsNameBesideIt()
    {
        using var made = new IndexSandbox();
        var story = made.Path("lurking.z3");
        File.WriteAllBytes(made.Path("lurking.blb"), SoundBlorb(made));
        using var files = new SoundFiles(story, null);
        Assert.Equal("theme", File.ReadAllText(files.Numbered(3, out var sampled)!));
        Assert.False(sampled);
        files.Numbered(4, out sampled);
        Assert.True(sampled);
        Assert.Null(files.Numbered(9, out _));
    }

    [Fact]
    public void ATads2GamesResourcesAreInItAndTheFilesBesideIt()
    {
        static byte[] Game(string kind, params (string Name, string Data)[] resources)
        {
            var made = new MemoryStream();
            var w = new BinaryWriter(made);
            w.Write(Encoding.ASCII.GetBytes($"TADS2 {kind}\n\r\x1A\0v2.2.0\0"));
            w.Write(new byte[2 + 26]);
            void Section(string name, byte[] data)
            {
                w.Write((byte)name.Length);
                w.Write(Encoding.ASCII.GetBytes(name));
                w.Write((int)made.Position + 4 + data.Length);
                w.Write(data);
            }
            Section("XSI", new byte[5]);
            var index = new MemoryStream();
            var i = new BinaryWriter(index);
            i.Write(resources.Length); i.Write(0);
            var at = 0;
            foreach (var (name, data) in resources)
            {
                i.Write(at); i.Write(data.Length); i.Write((short)name.Length); i.Write(Encoding.ASCII.GetBytes(name));
                at += data.Length;
            }
            i.Write(Encoding.ASCII.GetBytes(string.Concat(resources.Select(r => r.Data))));
            Section("HTMLRES", index.ToArray());
            Section("$EOF", []);
            return made.ToArray();
        }
        using var sandbox = new IndexSandbox();
        var story = sandbox.Path("deep.gam");
        File.WriteAllBytes(story, Game("bin", ("Sounds/a.wav", "first"), ("b.wav", "second")));
        File.WriteAllBytes(sandbox.Path("deep.rs0"), Game("rsc", ("c.wav", "third")));
        File.WriteAllText(sandbox.Path("d.wav"), "loose");
        using var files = new SoundFiles(story, Path.GetDirectoryName(story));
        Assert.Equal(["first", "second", "third", "loose"],
            new[] { "sounds/A.wav", "b.wav", "c.wav", "d.wav" }.Select(name => File.ReadAllText(files.Named(name)!)));
        Assert.Null(files.Named("e.wav"));
    }

    [Fact]
    public void TadsLayersEachPlayOneSoundAtATime()
    {
        using var game = new Playing("ditch.t3", null, "a.ogg", "b.ogg", "c.ogg", "song.ogg", "next.ogg");
        game.Update("""  "soundtags":[{"src":"a.ogg"},{"src":"b.ogg","volume":"30"},{"src":"song.ogg","layer":"BACKGROUND","repeat":"loop"},{"src":"gone.ogg"}]  """);
        Assert.Equal(["a.ogg", "song.ogg"], game.Heard);
        Assert.Equal((100, 50), (game.Channels[0].VolumePercent, game.Channels[1].VolumePercent));
        game.EndOf("a.ogg");
        Assert.Equal(["b.ogg", "song.ogg"], game.Heard);
        Assert.Equal(30, game.Channels[0].VolumePercent);
        // At once, and the one it cut off doesn't come back.
        game.Update("""  "soundtags":[{"src":"c.ogg","interrupt":"interrupt"}]  """);
        Assert.Equal(["c.ogg", "song.ogg"], game.Heard);
        game.EndOf("c.ogg");
        Assert.Equal(["song.ogg"], game.Heard);
        // The next music waits for the loop to come round, and replaces it.
        game.Update("""  "soundtags":[{"src":"next.ogg","layer":"background","repeat":"2"}]  """);
        Assert.Equal(["song.ogg"], game.Heard);
        game.EndOf("song.ogg");
        Assert.Equal(["next.ogg"], game.Heard);
        game.EndOf("next.ogg");
        Assert.Equal(["next.ogg"], game.Heard);
        game.EndOf("next.ogg");
        Assert.Empty(game.Heard);
        // One layer, and then all of them.
        game.Update("""  "soundtags":[{"src":"a.ogg","repeat":"loop"},{"src":"song.ogg","layer":"background","repeat":"loop"},{"cancel":"background"}]  """);
        Assert.Equal(["a.ogg"], game.Heard);
        game.Update("""  "soundtags":[{"cancel":""}]  """);
        Assert.Empty(game.Heard);
        // By chance, which at a hundred is certain, again and again.
        game.Update("""  "soundtags":[{"src":"b.ogg","random":"100"}]  """);
        Assert.Equal(["b.ogg"], game.Heard);
        game.EndOf("b.ogg");
        game.Ui.Wait(1100);
        Assert.Equal(["b.ogg"], game.Heard);
        game.Update("""  "soundtags":[{"cancel":"ambient","fadeout":"0.5"}]  """);
        Assert.Equal(["b.ogg"], game.Heard);
        game.Ui.Wait(600);
        Assert.Empty(game.Heard);
    }

    [Fact]
    public void CalmAdventureNamesTheFilesBesideTheStory()
    {
        using var game = new Playing("cave.cax", null, "door.ogg", "drip.ogg", "den.ogg", "dance.ogg");
        game.Update("""  "sounds":[{"file":"door.ogg","volume":100},{"file":"drip.ogg","volume":50},{"file":"../out.ogg","volume":50}],"music":{"file":"den.ogg","volume":100}  """);
        Assert.Equal(["door.ogg", "drip.ogg", "den.ogg"], game.Heard);
        Assert.Equal([100, 50, 50], game.Channels.Select(c => c.VolumePercent));
        // The same music at another volume plays on.
        game.Update("""  "music":{"file":"den.ogg","volume":40}  """);
        Assert.Equal((20, 1), (game.Channels[2].VolumePercent, game.Channels[2].Loaded.Count));
        game.Update("""  "sounds":[{"stop":true}],"music":{"file":"dance.ogg","volume":100}  """);
        Assert.Equal(["dance.ogg"], game.Heard);
        // The story ends with a sound, which is heard out; the music stops.
        game.Update("""  "sounds":[{"file":"door.ogg","volume":100}]  """);
        game.Story.Events.Enqueue(new StoryEvent.Exited(null));
        game.Ui.Wait(20); game.Ui.Expect("The story has ended.");
        Assert.Equal(["door.ogg"], game.Heard);
    }

    [Fact]
    public void TheKeysTurnEverythingTheMusicOrTheEffectsUpAndDown()
    {
        using var game = new Playing("cave.cax", null, "door.ogg", "den.ogg");
        game.Update("""  "sounds":[{"file":"door.ogg","volume":100}],"music":{"file":"den.ogg","volume":100}  """);
        void Levels(int door, int den) => Assert.Equal((door, den), (game.Channels[0].VolumePercent, game.Channels[1].VolumePercent));
        Levels(100, 50);
        game.Ui.Press("ctrl+f9"); game.Ui.Expect("Master 90%"); Levels(90, 45);
        game.Ui.Press("ctrl+f9"); game.Ui.Expect("Master 80%"); Levels(80, 40);
        game.Ui.Press("ctrl+f10"); game.Ui.Expect("Master 90%");
        game.Ui.Press("ctrl+f10"); game.Ui.Press("ctrl+f10"); game.Ui.Expect("Master 100%");
        game.Ui.Press("shift+f9"); game.Ui.Expect("Effects 90%"); Levels(90, 50);
        game.Ui.Press("shift+f10"); game.Ui.Expect("Effects 100%"); Levels(100, 50);
        game.Ui.Press("f10"); game.Ui.Expect("Music 60%"); Levels(100, 60);
        game.Ui.Press("f9"); game.Ui.Expect("Music 50%"); Levels(100, 50);
    }

    [Fact]
    public void AMudsEffectsVolumeIsInItsFile()
    {
        using var sandbox = new IndexSandbox();
        File.WriteAllText(sandbox.Path("a.ogg"), "");
        var path = sandbox.Path("world.mud");
        new WorldFile { Host = "localhost", Name = "Wolf", Sounds = Path.GetDirectoryName(path)! }.Save(path);
        var session = new Session();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => session));
        ui.Spawn("Intfic", path); ui.Wait(1);
        session.Events.Enqueue(new SessionEvent.Connected());
        ui.Wait(10); ui.Expect("Connected.");
        ui.Press("shift+f9"); ui.Press("shift+f9"); ui.Expect("Effects 80%");
        ui.Press("ctrl+f9"); ui.Expect("Master 90%");
        session.Events.Enqueue(new SessionEvent.Data("<<play<<a.ogg<<0<<50\r\n"u8.ToArray()));
        ui.Wait(10);
        Assert.Equal(36, (int)Math.Round(Assert.Single(ui.Audio.OneShots).Volume * 100));
        Assert.Equal((80, 50), (WorldFile.Open(path).EffectsVolume, WorldFile.Open(path).MusicVolume));
    }

    private sealed class Session : IMudSession
    {
        public Queue<SessionEvent> Events { get; } = new();
        public bool TryRead(out SessionEvent? item) => Events.TryDequeue(out item);
        public bool Send(byte[] bytes) => true;
        public void Dispose() { }
    }

    // ── The real ones ──

    private static ShellTestUi Real(IndexSandbox sandbox, string story)
    {
        var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index));
        ui.Spawn("Intfic", story);
        return ui;
    }

    private static string Built(IndexSandbox sandbox, GameLanguage language, string path, string source, string? export = null)
    {
        language.Write(path, source);
        var built = new GameCompiler(sandbox.Path("data")).Build(
            new BuildRequest(path, language.Settings(path, source), language.BuildFolder(path, sandbox.Path("data")), export), default);
        Assert.Null(built.Failure);
        Assert.Empty(built.Problems);
        return built.Story!;
    }

    private static string Blorbed(IndexSandbox sandbox, string story, string name, bool glulx)
    {
        var sound = sandbox.Path("theme.ogg");
        File.WriteAllText(sound, "theme");
        var blorb = sandbox.Path(name);
        File.WriteAllBytes(blorb, SoundFiles.MakeBlorb(File.ReadAllBytes(story), glulx, [(3, sound)]));
        return blorb;
    }

    [Fact]
    public void GitPlaysABlorbsSoundAndHearsThatItEnded()
    {
        using var sandbox = new IndexSandbox();
        var story = Built(sandbox, new Inform6Language(), sandbox.Path("Song.inf"), """
            !% -G
            Array event --> 4;
            [ Main win chan;
              @setiosys 2 0;
              win = glk($0023, 0, 0, 0, 3, 0);
              glk($002F, win);
              print "Sound ", glk($0004, 8, 0), "^";
              chan = glk($00F2, 0);
              glk($00F9, chan, 3, 1, 7);
              glk($00D2, win);
              while (event-->0 ~= 7) glk($00C0, event);
              print "Ended ", event-->2, " ", event-->3, "^";
              glk($00C0, event);
            ];
            """);
        using var ui = Real(sandbox, Blorbed(sandbox, story, "song.gblorb", glulx: true));
        ui.UntilHeard(l => l == "Sound 1", "the game to say it has sound");
        ui.Until(() => ui.Audio.Channel is { IsPlaying: true }, "the sound");
        Assert.Equal("theme", File.ReadAllText(ui.Audio.Channel!.Loaded[0]));
        ui.Audio.Channel.AtEnd = true;
        ui.UntilHeard(l => l == "Ended 3 7", "the game to hear that it ended");
    }

    /// <summary>Not sound, but it needs the same real compiler and
    /// interpreter: what our startup code gives Git, which is undo for
    /// hundreds of turns, and a fatal error after the text of its
    /// turn.</summary>
    [Fact]
    public void GitUndoesHundredsOfTurnsAndShowsAFatalErrorAfterItsTurnsText()
    {
        using var sandbox = new IndexSandbox();
        var story = Built(sandbox, new Inform6Language(), sandbox.Path("Undo.inf"), """
            !% -G
            Global turn;
            [ Main win i r;
              @setiosys 2 0;
              win = glk($0023, 0, 0, 0, 3, 0);
              glk($002F, win);
              for (i=1 : i<=500 : i++) {
                turn = i;
                @saveundo r;
                if (r == -1) {
                  if (i ~= turn) print "Turn ", turn, " came back as ", i, "^";
                  if (i == 1) jump Start;
                  break;
                }
              }
              @restoreundo r;
              print "No undo past turn ", i, "^";
              .Start;
              print "Back at turn ", turn, "^";
              r = $7FFFFFF0;
              @aload r 0 r;
              print "Not reached", r, "^";
            ];
            """);
        using var ui = Real(sandbox, story);
        ui.UntilHeard(l => l == "The story has ended.", "the end");
        ui.Expect("Back at turn 1", "Git fatal error: Out-of-bounds memory access", "The story has ended.");
    }

    [Theory]
    [InlineData("song.zblorb")]
    [InlineData("song.blb")]
    public void BocfelPlaysABlorbsSound(string name)
    {
        using var sandbox = new IndexSandbox();
        var story = Built(sandbox, new Inform6Language(), sandbox.Path("Song.inf"), """
            !% -v5
            [ Main key;
              print "Flags ", (0-->8) & $0080, "^";
              @sound_effect 3 2 8;
              @read_char 1 -> key;
            ];
            """);
        var blorb = Blorbed(sandbox, story, name, glulx: false);
        if (name == "song.blb")
        {
            // Beside a story that isn't in it, as Infocom's are.
            File.Copy(story, sandbox.Path("song.z5"));
            blorb = sandbox.Path("song.z5");
        }
        using var ui = Real(sandbox, blorb);
        ui.Until(() => ui.Audio.Channel is { IsPlaying: true }, "the sound");
        Assert.Equal("theme", File.ReadAllText(ui.Audio.Channel!.Loaded[0]));
    }

    [Fact]
    public void TadsrPlaysASoundTagFromTheGameOrItsFolder()
    {
        using var sandbox = new IndexSandbox();
        var language = new Tads3Language();
        var template = language.Templates.Single(t => t.Tads == TadsLibrary.None);
        File.WriteAllText(sandbox.Path("bell.ogg"), "bell");
        File.WriteAllText(sandbox.Path("main.t"), template.Source.Replace("\"I'm thinking",
            "\"<sound src='bell.ogg' layer=background repeat=loop><sound src='gone.ogg'>\";\n\"I'm thinking"));
        var project = TadsProject.New("Song", "main", TadsLibrary.None) + "\n-res\nbell.ogg\n";
        var export = sandbox.Path("song.t3");
        Built(sandbox, language, sandbox.Path("Song.t3m"), project, export);
        // Somewhere else, so that it can only be in the game.
        using var elsewhere = new IndexSandbox();
        File.Copy(export, elsewhere.Path("song.t3"));
        foreach (var story in new[] { elsewhere.Path("song.t3"), Built(sandbox, language, sandbox.Path("Song.t3m"), project) })
        {
            if (story != elsewhere.Path("song.t3")) File.Copy(story, export, overwrite: true);
            using var ui = Real(sandbox, story == elsewhere.Path("song.t3") ? story : export);
            ui.UntilHeard(l => l.Contains("I'm thinking of a number"), "the game to start");
            ui.Until(() => ui.Audio.Channel is { IsPlaying: true }, "the music");
            var channel = Assert.Single(ui.Audio.Channels);
            Assert.True(channel.Looping);
            Assert.Equal(50, channel.VolumePercent);
            Assert.Equal("bell", File.ReadAllText(channel.Loaded[0]));
        }
    }

    [Fact]
    public void CalmAdventurePlaysItsSoundsAndUndoPutsTheMusicBack()
    {
        using var sandbox = new IndexSandbox();
        foreach (var name in new[] { "den.ogg", "dance.ogg", "bell.ogg" }) File.WriteAllText(sandbox.Path(name), "");
        var export = sandbox.Path("Song.cax");
        Built(sandbox, new CalmAdventureLanguage(), sandbox.Path("Song.cas"),
            "use stdlib.cai\nThe den is a room\nplay begins here\nplay music \"den.ogg\"\nThe bell is an item in the den\n"
            + "when taking the bell {\n  play sound \"bell.ogg\" at volume 50\n  play music \"dance.ogg\"\n}\n", export);
        using var ui = Real(sandbox, export);
        string? Music() => ui.Audio.Channels.SingleOrDefault(c => c.IsPlaying && c.Looping) is { } music ? Path.GetFileName(music.Loaded[^1]) : null;
        ui.Until(() => Music() == "den.ogg", "the music of the den");
        ui.Type("take bell"); ui.Press("enter");
        ui.Until(() => Music() == "dance.ogg", "the music to change");
        Assert.Equal("bell.ogg", Path.GetFileName(ui.Audio.Channels.Single(c => c.IsPlaying && !c.Looping).Loaded[^1]));
        ui.Type("undo"); ui.Press("enter");
        ui.Until(() => Music() == "den.ogg", "the music of the den again");
    }

    /// <summary>On Glulx: Inform 7's phrase does nothing on the Z-machine.</summary>
    [Fact]
    public void ATestRunOfAnInform7GameHasItsSounds()
    {
        using var sandbox = new IndexSandbox();
        var project = sandbox.Path("Song.inform");
        InformProject.Write(project, "\"Song\" by Viv\n\nThe Lab is a room. Sound of bell is the file \"bell.ogg\".\n\nWhen play begins: play the sound of bell.\n");
        var sounds = sandbox.Path("Song.materials/Sounds");
        Directory.CreateDirectory(sounds);
        File.WriteAllText(Path.Combine(sounds, "bell.ogg"), "bell");
        var settings = new GameSettings { Glulx = true };
        InformProject.WriteSettings(project, settings);
        var built = new GameCompiler(sandbox.Path("data")).Build(new BuildRequest(project, settings, Path.Combine(project, "Build")), default);
        Assert.Null(built.Failure);
        Assert.Empty(built.Problems);
        var story = sandbox.Path("song.ulx");
        File.Copy(built.Story!, story);
        using var ui = Real(sandbox, story);
        ui.Until(() => ui.Audio.Channel is { IsPlaying: true }, "the bell");
        Assert.Equal("bell", File.ReadAllText(ui.Audio.Channel!.Loaded[0]));
    }

    /// <summary>A project called Song, with sounds that say their own
    /// names.</summary>
    private static string Inform7Project(IndexSandbox sandbox, string source, params string[] sounds)
    {
        var project = sandbox.Path("Song.inform");
        InformProject.Write(project, source);
        var folder = sandbox.Path("Song.materials/Sounds");
        Directory.CreateDirectory(folder);
        foreach (var sound in sounds) File.WriteAllText(Path.Combine(folder, sound), Path.GetFileNameWithoutExtension(sound));
        return project;
    }

    private static string Build7(IndexSandbox sandbox, string project, GameSettings settings, string? export = null)
    {
        var built = new GameCompiler(sandbox.Path("data")).Build(new BuildRequest(project, settings, Path.Combine(project, "Build"), export), default);
        Assert.Null(built.Failure);
        Assert.Empty(built.Problems);
        return built.Story!;
    }

    /// <summary>The example in the documentation of our own extension.</summary>
    [Fact]
    public void BackgroundMusicLoopsUnderTheEffectsAndUndoPutsItBack()
    {
        using var sandbox = new IndexSandbox();
        var project = Inform7Project(sandbox, "\"Song\"", "tower.ogg", "garden.ogg", "bell.ogg");
        var story = sandbox.Path("song.ulx");
        // It has to be unpacked before it can be read.
        Build7(sandbox, Inform7Project(sandbox, "\"Song\"\n\nThe Lab is a room.\n"), new GameSettings());
        var extension = Directory.GetFiles(sandbox.Path("data"), "Background Music.i7x", SearchOption.AllDirectories).Single();
        InformProject.Write(project, InformExtension.Test(File.ReadAllText(extension).ReplaceLineEndings("\n"), null).Source);
        File.Copy(Build7(sandbox, project, new GameSettings()), story);
        using var ui = Real(sandbox, story);
        static string Name(FakeAudioChannel channel) => File.ReadAllText(channel.Loaded[^1]);
        FakeAudioChannel? Music() => ui.Audio.Channels.SingleOrDefault(c => c.IsPlaying && c.Looping);
        int Starts(string name) => ui.Audio.Channels.Sum(c => c.Loaded.Count(l => File.ReadAllText(l) == name));
        void Say(string command) { ui.Drain(); ui.Type(command); ui.Press("enter"); }

        ui.Until(() => Music() is { } m && Name(m) == "tower", "the tower's music");
        var full = Music()!.Volume;
        Say("push bell");
        ui.Until(() => ui.Audio.Channels.Any(c => c.IsPlaying && !c.Looping && Name(c) == "bell"), "the bell");
        Assert.True(Music()!.Volume < full / 2);
        ui.Wait(4100);
        Assert.Equal(full, Music()!.Volume, 3);
        Say("undo");
        ui.UntilHeard(l => l.Contains("undone", StringComparison.Ordinal), "the undo");
        // It is the same track, so it carries on.
        Assert.Equal("tower", Name(Music()!));
        Assert.Equal(1, Starts("tower"));
        Say("out");
        ui.Until(() => Music() is { } m && Name(m) == "garden", "the garden's music");
        Say("undo");
        ui.Until(() => Music() is { } m && Name(m) == "tower", "the tower's music again");
        Say("out");
        ui.Until(() => Music() is { } m && Name(m) == "garden", "the garden's music again");
        Say("restart");
        ui.UntilHeard(l => l.StartsWith("Are you sure", StringComparison.Ordinal), "the question");
        Say("yes");
        ui.Until(() => Music() is { } m && Name(m) == "tower", "the tower's music from the start");
    }

    [Fact]
    public void AnExportHasSoundsOfEveryKind()
    {
        using var sandbox = new IndexSandbox();
        var project = Inform7Project(sandbox, "\"Song\" by Viv\n\nThe Lab is a room. Sound of a1 is the file \"one.ogg\". Sound of a2 is the file \"two.mp3\". Sound of a3 is the file \"three.wav\".\n",
            "one.ogg", "two.mp3");
        var wav = Wav(1, 1, 16, [1, 2, 3, 4]);
        File.WriteAllBytes(sandbox.Path("Song.materials/Sounds/three.wav"), wav);
        // A test run and an export have the same.
        foreach (var story in new[] { Build7(sandbox, project, new GameSettings()), Build7(sandbox, project, new GameSettings(), sandbox.Path("Song.gblorb")) })
        {
            using var files = new SoundFiles(story, null);
            Assert.Equal("one", File.ReadAllText(files.Numbered(3, out _)!));
            Assert.Equal("two", File.ReadAllText(files.Numbered(4, out _)!));
            // An AIFF, which every interpreter plays, and turned back for us.
            Assert.Equal(wav, File.ReadAllBytes(files.Numbered(5, out var aiff)!));
            Assert.True(aiff);
        }
        // One that is compressed is said, and not left out.
        File.WriteAllBytes(sandbox.Path("Song.materials/Sounds/three.wav"), Wav(2, 1, 4, [1, 2]));
        var refused = new GameCompiler(sandbox.Path("data")).Build(new BuildRequest(project, new GameSettings(), Path.Combine(project, "Build")), default);
        Assert.Equal("three.wav is a kind of WAV that can't go in a game. Save it as an uncompressed WAV, or as Ogg Vorbis.", refused.Failure);
    }

    private static byte[] Wav(int kind, int channels, int bits, byte[] samples)
    {
        var file = new MemoryStream();
        var w = new BinaryWriter(file);
        w.Write("RIFF"u8); w.Write(36 + samples.Length); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)kind); w.Write((short)channels);
        w.Write(44100); w.Write(44100 * channels * bits / 8); w.Write((short)(channels * bits / 8)); w.Write((short)bits);
        w.Write("data"u8); w.Write(samples.Length); w.Write(samples);
        return file.ToArray();
    }

    /// <summary>There and back leaves the samples as they were; a WAV of
    /// floating point comes back as 24 bits.</summary>
    [Fact]
    public void AWavGoesInABlorbAsAnAiff()
    {
        foreach (var bits in new[] { 8, 16, 24, 32 })
        {
            var wav = Wav(1, 2, bits, [.. Enumerable.Range(0, 24).Select(i => (byte)(i * 11))]);
            Assert.Equal(wav, SoundFiles.Wave(SoundFiles.Aiff(wav)!));
        }
        var floats = new[] { 0f, 1f, -1f, 2f }.SelectMany(BitConverter.GetBytes).ToArray();
        Assert.Equal(Wav(1, 1, 24, [0, 0, 0, 0xFF, 0xFF, 0x7F, 0x01, 0, 0x80, 0xFF, 0xFF, 0x7F]), SoundFiles.Wave(SoundFiles.Aiff(Wav(3, 1, 32, floats))!));
        Assert.Null(SoundFiles.Aiff(Wav(2, 1, 4, [1, 2])));
        Assert.Null(SoundFiles.Aiff("no WAV at all"u8.ToArray()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWebPageHasTheGameInIt(bool sounds)
    {
        using var sandbox = new IndexSandbox();
        var project = Inform7Project(sandbox, "\"Bits & </script> Bobs\" by Viv\n\nThe Lab is a room.\n"
            + (sounds ? "Sound of bell is the file \"bell.ogg\".\n" : ""), "bell.ogg");
        var page = File.ReadAllText(Build7(sandbox, project, new GameSettings { Web = true }, sandbox.Path("Song.html")));
        Assert.Contains("<title>Bits &amp; &lt;/script&gt; Bobs by Viv</title>", page);
        var options = System.Text.RegularExpressions.Regex.Match(page, @"<script>parchment_options = (.*?)</script>").Groups[1].Value;
        var read = JsonDocument.Parse(options).RootElement;
        Assert.Equal("Bits & </script> Bobs by Viv", read.GetProperty("story").GetProperty("title").GetString());
        Assert.Equal(sounds, read.TryGetProperty("autoplay", out _));
        var packed = System.Text.RegularExpressions.Regex.Match(page, "id=\"story.gblorb\">([^<]*)<").Groups[1].Value;
        using var gzip = new System.IO.Compression.GZipStream(new MemoryStream(Convert.FromBase64String(packed)), System.IO.Compression.CompressionMode.Decompress);
        using var story = new MemoryStream();
        gzip.CopyTo(story);
        Assert.Equal(File.ReadAllBytes(Path.Combine(project, "Build", "output.gblorb")), story.ToArray());
        Assert.DoesNotContain("[GAME]", page);
        Assert.DoesNotContain("[TITLE]", page);
    }
}
