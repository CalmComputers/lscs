using System.Net;
using System.Net.Sockets;
using System.Text;
using Lightspeed.Core;
using Lightspeed.Intfic;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class IntficTests
{
    [Fact]
    public void EveryPacketSplitPreservesTextNegotiationAndPrompts()
    {
        byte[] wire = [.. Encoding.UTF8.GetBytes("\x1b[32mCafÃ©\x1b[0m\r\nName: "),
            255, 249, 255, 251, 1, 255, 252, 1, 255, 253, 24,
            255, 250, 24, 1, 255, 240, .. Encoding.UTF8.GetBytes("\r\nNext\r\0Last\n")];
        for (var split = 0; split <= wire.Length; split++)
        {
            var lines = new List<string>();
            var writes = new List<byte[]>();
            var echoes = new List<bool>();
            var parser = new Telnet(writes.Add, lines.Add, echoes.Add);
            parser.Feed(wire.AsSpan(0, split));
            parser.Feed(wire.AsSpan(split));
            parser.Finish();
            Assert.Equal(new[] { "CafÃ©", "Name:", "Next", "Last" }, lines);
            Assert.Equal(new[] { true, false }, echoes);
            byte[] expected = [255, 253, 1, 255, 254, 1, 255, 251, 24,
                255, 250, 24, 0, .. Encoding.ASCII.GetBytes("LIGHTSPEED"), 255, 240];
            Assert.Equal(expected, writes.SelectMany(x => x));
        }
    }

    [Fact]
    public void BytewiseUtf8AndAnsiAndQuietPromptAreSpokenOnce()
    {
        var lines = new List<string>();
        var parser = new Telnet(_ => { }, lines.Add, _ => { });
        foreach (var b in Encoding.UTF8.GetBytes("\x1b]0;title\x1b\\\x1b[31mHello ðŸŒ\x1b[0m"))
            parser.Feed([b]);
        parser.Flush();
        parser.Flush();
        parser.Feed([13, 10]);
        Assert.Equal(new[] { "Hello ðŸŒ" }, lines);
    }

    [Fact]
    public void OptionsDoNotLoopAndUnsupportedSubnegotiationNeverLeaks()
    {
        var writes = new List<byte>();
        var lines = new List<string>();
        var parser = new Telnet(b => writes.AddRange(b), lines.Add, _ => { });
        parser.Feed([255, 251, 25, 255, 251, 25, 255, 253, 31, 255, 253, 31,
            255, 251, 86, 255, 252, 86, 255, 253, 201, 255, 254, 201,
            255, 250, 201, 65, 255, 255, 66, 255, 240, 65, 255, 239]);
        Assert.Equal(new byte[] { 255, 253, 25, 255, 251, 31, 255, 250, 31, 0, 220, 0, 50, 255, 240,
            255, 254, 86, 255, 252, 201 }, writes);
        Assert.Equal(new[] { "A" }, lines);
    }

    [Fact]
    public void WorldFilesRoundTripAndRejectInvalidDocuments()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("test.mud");
        var world = new WorldFile { Host = "localhost", Port = 4000, Name = "Utopia" };
        world.Save(path);
        Assert.Equal(world, WorldFile.Open(path));
        File.WriteAllText(path, "{\"Version\":2}");
        Assert.Throws<InvalidDataException>(() => WorldFile.Open(path));
        File.WriteAllText(path, "{\"Host\":null}");
        Assert.Throws<InvalidDataException>(() => WorldFile.Open(path));
        Assert.Throws<InvalidDataException>(() => (world with { Port = 0 }).Save(path));
        Assert.Equal("{\"Host\":null}", File.ReadAllText(path));
    }

    [Fact]
    public void PasswordSubmissionIsAbsentFromHistoryTranscriptAndUndo()
    {
        using var ui = new TestApp();
        var pane = new ConsolePane(ui.App) { RecordHistory = false };
        string? sent = null;
        pane.Submitted += text => sent = text;
        pane.Input.Focus();
        ui.Type("secret");
        ui.Press("up");
        ui.ExpectNoSpeech();
        ui.Press("enter");
        ui.ExpectNoSpeech();
        Assert.Equal("secret", sent);
        Assert.Empty(pane.History);
        Assert.Empty(pane.Output.Text);
        ui.Press("ctrl+z");
        ui.Expect("Nothing to undo");
        Assert.Empty(pane.Input.Text);
    }

    [Fact]
    public void ConnectDialogWalkAndValidation()
    {
        using var sandbox = new IndexSandbox();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => new FakeSession()));
        ui.Spawn("Intfic");
        ui.Expect("Intfic", "console input blank");
        ui.Press("ctrl+shift+p"); ui.Type("Connect");
        ui.Press("enter"); ui.Expect("Host edit blank");
        ui.Press("tab"); ui.Expect("Port edit selected 4000");
        ui.Press("tab"); ui.Expect("MUD name edit blank");
        ui.Press("tab"); ui.Expect("Login commands edit multi line blank These are sent each time you connect. Put each command on its own line. They are saved in the world file as plain text, including any password.");
        ui.Press("tab"); ui.Expect("Reconnect automatically check box not checked");
        ui.Press("tab"); ui.Expect("Connect button");
        ui.Press("tab"); ui.Expect("Cancel button");
        ui.Press("shift+tab");
        ui.Press("enter"); ui.Expect("Enter a host name or IP address.");
        ui.Press("escape"); ui.Expect("input blank");
    }

    [Fact]
    public void ConnectFromAnOpenWorldAsksAfreshAndLeavesThatOneRunning()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("utopia.mud");
        new WorldFile { Host = "first", Name = "Utopia" }.Save(path);
        var sessions = new List<(string Host, int Port, FakeSession Session)>();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (host, port) =>
        { var session = new FakeSession(); sessions.Add((host, port, session)); return session; }));
        var first = ui.Spawn("Intfic", path)!;
        ui.Wait(1); ui.Drain();
        ui.Shell.AppCommandsOf(ui.Shell.Active!)!.Commands.Single(c => c.Name == "Connect").Execute();
        ui.Expect("Host edit blank");
        ui.Type("second"); ui.Press("tab"); ui.Type("23"); ui.Press("tab"); ui.Type("Wolf");
        ui.Press("enter"); ui.Expect("Wolf, Intfic", "console input blank");
        ui.Wait(1); ui.Expect("Connecting...");
        Assert.Equal(("second", 23), (sessions[1].Host, sessions[1].Port));
        Assert.Equal("Utopia, Intfic", first.Name);
        Assert.False(first.IsClosed);
        // The first has closed its dialog, and takes commands again.
        ui.Shell.Activate(first);
        ui.Type("look"); ui.Press("enter");
        Assert.Empty(sessions[1].Session.Writes);
    }

    [Fact]
    public void OpeningConnectsAndCommandsEchoSilentlyAndCloseDisposes()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("utopia.mud");
        new WorldFile { Host = "localhost", Name = "Utopia" }.Save(path);
        var session = new FakeSession();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (host, port) =>
        { Assert.Equal("localhost", host); Assert.Equal(4000, port); return session; }));
        var app = ui.Spawn("Intfic", path)!;
        ui.Expect("Utopia, Intfic", "console input blank");
        ui.Wait(1); ui.Expect("Connecting...");
        session.Events.Enqueue(new SessionEvent.Connected());
        session.Events.Enqueue(new SessionEvent.Data(Encoding.UTF8.GetBytes("Welcome\r\nName: ")));
        ui.Wait(10); ui.Expect("Connected.", "Welcome");
        ui.Wait(60); ui.Expect("Name:");
        ui.Type("look"); ui.Press("enter"); ui.ExpectNoSpeech();
        Assert.Equal("look\r\n", Encoding.UTF8.GetString(Assert.Single(session.Writes)));
        ui.Press("enter"); ui.ExpectNoSpeech();
        Assert.Equal("\r\n", Encoding.UTF8.GetString(session.Writes[1]));
        ui.Type("connect player secret");
        ui.Press("ctrl+shift+enter"); ui.ExpectNoSpeech();
        Assert.Equal("connect player secret\r\n", Encoding.UTF8.GetString(session.Writes[2]));
        ui.Press("ctrl+z"); ui.Expect("Nothing to undo");
        ui.Press("up"); ui.Expect("look");
        ui.Press("tab"); ui.Expect("output > look");
        ui.Press("ctrl+s"); ui.Expect("Saved.");
        Assert.Equal("Utopia", WorldFile.Open(path).Name);
        app.Close();
        Assert.True(session.Disposed);
    }

    [Fact]
    public void ConnectingFromDialogAndSavingAddsExtensionAndAsksBeforeOverwrite()
    {
        using var sandbox = new IndexSandbox();
        var session = new FakeSession();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => session));
        ui.Spawn("Intfic"); ui.Wait(1);
        ui.Shell.AppCommandsOf(ui.Shell.Active!)!.Commands.Single(c => c.Name == "Connect").Execute();
        ui.Type("localhost"); ui.Press("tab"); ui.Press("tab"); ui.Type("Utopia");
        ui.Press("enter"); ui.Expect("Connecting...", "input blank");
        ui.Press("ctrl+s"); ui.Press("tab");
        var path = sandbox.Path("saved");
        ui.Type(path); ui.Press("enter");
        Assert.Equal("Utopia", WorldFile.Open(path + ".mud").Name);
        // Save As another name without its extension, whose final path exists.
        var other = sandbox.Path("existing");
        File.WriteAllText(other + ".mud", "kept");
        ui.Press("ctrl+shift+s"); ui.Press("tab");
        ui.Type(other); ui.Press("enter");
        ui.Expect("existing.mud already exists. Overwrite? Yes button alt y");
        ui.Press("escape");
        Assert.Equal("kept", File.ReadAllText(other + ".mud"));
    }

    [Fact]
    public void ReconnectDisposesOldSessionAndIgnoresItsLateOutput()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("world.mud");
        new WorldFile { Host = "localhost", Name = "Utopia" }.Save(path);
        var sessions = new List<FakeSession>();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) =>
        { var session = new FakeSession(); sessions.Add(session); return session; }));
        var app = ui.Spawn("Intfic", path)!;
        ui.Wait(1); ui.Expect("Connecting...");
        var commands = ui.Shell.AppCommandsOf(app)!.Commands;
        commands.Single(c => c.Name == "Reconnect").Execute();
        ui.Expect("Connecting...");
        Assert.True(sessions[0].Disposed);
        sessions[0].Events.Enqueue(new SessionEvent.Data(Encoding.UTF8.GetBytes("stale\n")));
        sessions[1].Events.Enqueue(new SessionEvent.Connected());
        sessions[1].Events.Enqueue(new SessionEvent.Data(Encoding.UTF8.GetBytes("new\n")));
        ui.Wait(10); ui.Expect("Connected.", "new");
        sessions[1].Events.Enqueue(new SessionEvent.Ended("Connection reset"));
        ui.Wait(10); ui.Expect("Connection failed: Connection reset");
        ui.Press("enter"); ui.Expect("Not connected.");
        Assert.True(sessions[1].Disposed);
    }

    [Fact]
    public void LoginCommandsAreSentOnConnectAndNeverShown()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("world.mud");
        new WorldFile { Host = "localhost", Name = "Wolf", Login = "connect rory secret\n\n  sounds on  " }.Save(path);
        var session = new FakeSession();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => session));
        ui.Spawn("Intfic", path); ui.Wait(1);
        Assert.Empty(session.Writes);
        session.Events.Enqueue(new SessionEvent.Connected());
        ui.Wait(10); ui.Expect("Connected.");
        Assert.Equal(new[] { "connect rory secret\r\n", "sounds on\r\n" }, session.Writes.Select(Encoding.UTF8.GetString));
        ui.Press("up"); ui.Expect("Top, blank");
        ui.Press("tab"); ui.Expect("output Connected.");
    }

    [Fact]
    public void EditWorldSavesTheFileAndLeavesTheConnectionAlone()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("world.mud");
        new WorldFile { Host = "localhost", Name = "Wolf", Sounds = "kept" }.Save(path);
        var session = new FakeSession();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => session));
        var app = ui.Spawn("Intfic", path)!; ui.Wait(1);
        session.Events.Enqueue(new SessionEvent.Connected());
        ui.Wait(10);
        ui.Shell.AppCommandsOf(app)!.Commands.Single(c => c.Name == "Edit World").Execute();
        ui.Press("tab"); ui.Press("tab"); ui.Press("tab");
        ui.Type("connect rory secret"); ui.Press("enter"); ui.Type("sounds on");
        ui.Press("tab"); ui.Press("space"); ui.Expect("checked");
        ui.Press("enter"); ui.Expect("Saved.", "input blank");
        Assert.False(session.Disposed);
        Assert.Equal(new WorldFile { Host = "localhost", Name = "Wolf", Sounds = "kept", Login = "connect rory secret\nsounds on", Reconnect = true },
            WorldFile.Open(path));
    }

    [Fact]
    public void ADroppedConnectionIsRemadeQuietlyAndLogsInAgain()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("world.mud");
        new WorldFile { Host = "localhost", Name = "Wolf", Login = "connect rory secret", Reconnect = true }.Save(path);
        var sessions = new List<FakeSession>();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) =>
        { var session = new FakeSession(); sessions.Add(session); return session; }));
        var app = ui.Spawn("Intfic", path)!; ui.Wait(1);
        // A first connect that fails is not retried.
        sessions[0].Events.Enqueue(new SessionEvent.Ended("refused"));
        ui.Wait(10); ui.Expect("Connection failed: refused");
        ui.Wait(120000); ui.ExpectNoSpeech();
        Assert.Single(sessions);
        var commands = ui.Shell.AppCommandsOf(app)!.Commands;
        commands.Single(c => c.Name == "Reconnect").Execute();
        ui.Expect("Connecting...");
        sessions[1].Events.Enqueue(new SessionEvent.Connected());
        ui.Wait(10); ui.Expect("Connected.");
        // It drops: said once, then the attempts are silent, each wait twice the last.
        sessions[1].Events.Enqueue(new SessionEvent.Ended("reset"));
        ui.Wait(10); ui.Expect("Connection lost: reset. Reconnecting.");
        Assert.Equal(2, sessions.Count);
        ui.Wait(3000); ui.ExpectNoSpeech();
        Assert.Equal(3, sessions.Count);
        sessions[2].Events.Enqueue(new SessionEvent.Ended("refused"));
        ui.Wait(10); ui.ExpectNoSpeech();
        ui.Wait(5000); ui.ExpectNoSpeech();
        Assert.Equal(3, sessions.Count);
        ui.Wait(1000); ui.ExpectNoSpeech();
        Assert.Equal(4, sessions.Count);
        sessions[3].Events.Enqueue(new SessionEvent.Connected());
        ui.Wait(10); ui.Expect("Connected.");
        Assert.Equal("connect rory secret\r\n", Encoding.UTF8.GetString(Assert.Single(sessions[3].Writes)));
        // Disconnect calls off a reconnection that is waiting.
        sessions[3].Events.Enqueue(new SessionEvent.Ended(null));
        ui.Wait(10); ui.Expect("Disconnected. Reconnecting.");
        commands.Single(c => c.Name == "Disconnect").Execute();
        ui.Expect("Disconnected.");
        ui.Wait(120000); ui.ExpectNoSpeech();
        Assert.Equal(4, sessions.Count);
    }

    [Fact]
    public void InvalidWorldDoesNotConnectOrOverwriteItsFile()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("future.mud");
        File.WriteAllText(path, "{\"Version\":999}");
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("Must not connect")));
        ui.Spawn("Intfic", path); ui.Wait(1);
        ui.Expect("Couldn't open world: Unsupported world file version.");
        ui.Press("ctrl+s");
        Assert.Equal("{\"Version\":999}", File.ReadAllText(path));
    }

    [Fact]
    public void RemoteEchoProtectsSubmissionAndDiscardsAnUnsentDraftOnDisconnect()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("world.mud");
        new WorldFile { Host = "localhost", Name = "Utopia" }.Save(path);
        var session = new FakeSession();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => session));
        ui.Spawn("Intfic", path); ui.Wait(1);
        session.Events.Enqueue(new SessionEvent.Connected());
        session.Events.Enqueue(new SessionEvent.Data([255, 251, 1]));
        ui.Wait(10); ui.Expect("Connected.");
        // Under remote echo the input is a password field.
        ui.Type("s"); ui.Expect("star");
        ui.Type("ecret"); ui.Press("enter"); ui.ExpectNoSpeech();
        Assert.Equal("secret\r\n", Encoding.UTF8.GetString(session.Writes[1]));
        ui.Press("up"); ui.ExpectNoSpeech();
        ui.Type("unfinished");
        session.Events.Enqueue(new SessionEvent.Ended(null));
        ui.Wait(10); ui.Expect("Disconnected.");
        ui.Press("ctrl+z"); ui.Expect("Nothing to undo");
        ui.Press("up"); ui.Expect("Top, blank");
        ui.Press("tab"); ui.Expect("output Disconnected.");
        // The field is plain again once the connection is gone.
        ui.Press("shift+tab"); ui.Type("p"); ui.Expect("p");
    }

    [Fact]
    public void ClientMessagesParseAndSoundNamesStayInsideTheFolder()
    {
        Assert.Null(ClientMessage.Parse("You say, \"<<play<<\""));
        Assert.Equal(new ClientMessage.Play("welcome.wav", 0, 50), ClientMessage.Parse("<<play<<welcome.wav<<0<<50"));
        Assert.Equal(new ClientMessage.Play("a<<b.ogg", -100, 100), ClientMessage.Parse("<<play<<a<<b.ogg<<-180<<400"));
        Assert.IsType<ClientMessage.Malformed>(ClientMessage.Parse("<<play<<ding.ogg<<loud"));
        Assert.Equal(new ClientMessage.Buffer("chat", "Sam: a << b"), ClientMessage.Parse("<<buffer<<chat<<Sam: a << b"));
        Assert.Equal(new ClientMessage.Music("mainzone1.ogg"), ClientMessage.Parse("<<music<<mainzone1.ogg"));
        Assert.Equal(new ClientMessage.Music(""), ClientMessage.Parse("<<music<<"));
        Assert.IsType<ClientMessage.Malformed>(ClientMessage.Parse("<<buffer<<chat"));

        using var sandbox = new IndexSandbox();
        var pack = sandbox.Path("pack");
        Directory.CreateDirectory(Path.Combine(pack, "channels"));
        File.WriteAllText(Path.Combine(pack, "channels", "chat.ogg"), "");
        File.WriteAllText(sandbox.Path("outside.ogg"), "");
        Assert.Equal(Path.Combine(pack, "channels", "chat.ogg"), ClientMessage.Resolve(pack, "channels\\chat.ogg"));
        Assert.Equal(Path.Combine(pack, "channels", "chat.ogg"), ClientMessage.Resolve(pack, "channels/chat.ogg"));
        Assert.Null(ClientMessage.Resolve(pack, "missing.ogg"));
        Assert.Null(ClientMessage.Resolve(pack, "..\\outside.ogg"));
        Assert.Null(ClientMessage.Resolve(pack, sandbox.Path("outside.ogg")));
        Assert.Null(ClientMessage.Resolve(pack, "\\outside.ogg"));
    }

    [Fact]
    public void SoundsPlayFromTheWorldsFolderAndBuffersAreKeptForReview()
    {
        using var sandbox = new IndexSandbox();
        var pack = sandbox.Path("pack");
        Directory.CreateDirectory(pack);
        File.WriteAllText(Path.Combine(pack, "ding.ogg"), "");
        var path = sandbox.Path("world.mud");
        new WorldFile { Host = "localhost", Name = "Wolf", Sounds = pack }.Save(path);
        Assert.Equal(pack, WorldFile.Open(path).Sounds);
        var session = new FakeSession();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => session));
        ui.Spawn("Intfic", path); ui.Wait(1);
        ui.Press("ctrl+b"); ui.Expect("No buffers.");
        session.Events.Enqueue(new SessionEvent.Connected());
        session.Events.Enqueue(new SessionEvent.Data(Encoding.UTF8.GetBytes(
            "<<play<<ding.ogg<<-20<<80\r\n<<play<<missing.ogg<<0<<50\r\n[chat] Sam: hello\r\n"
            + "<<buffer<<chat<<Sam: hello\r\n<<buffer<<news<<Rain\r\n<<buffer<<chat<<Sam: bye\r\n")));
        // Neither kind of message is shown or spoken.
        ui.Wait(10); ui.Expect("Connected.", "[chat] Sam: hello");
        Assert.Equal(new FakeOneShot("Intfic", Path.Combine(pack, "ding.ogg"), 1f, 0.8f, -0.2f), Assert.Single(ui.Audio.OneShots));
        // The dialog opens on the buffer written last, its newest line under the cursor.
        ui.Press("ctrl+b"); ui.Expect("Buffers tab control chat");
        ui.Press("tab"); ui.Expect("Messages list Sam: bye");
        ui.Press("up"); ui.Expect("Sam: hello");
        // A line arriving while the dialog is open joins its list.
        session.Events.Enqueue(new SessionEvent.Data(Encoding.UTF8.GetBytes("<<buffer<<chat<<Sam: back\r\n")));
        ui.Wait(10); ui.ExpectNoSpeech();
        ui.Press("end"); ui.Expect("Sam: back");
        ui.Press("escape"); ui.Expect("input blank");
    }

    [Fact]
    public void MusicLoopsATrackUntilAnotherSilenceOrADisconnectAndF9AndF10SetItsVolume()
    {
        using var sandbox = new IndexSandbox();
        var pack = sandbox.Path("pack");
        Directory.CreateDirectory(pack);
        File.WriteAllText(Path.Combine(pack, "a.ogg"), "");
        File.WriteAllText(Path.Combine(pack, "b.ogg"), "");
        var path = sandbox.Path("world.mud");
        new WorldFile { Host = "localhost", Name = "Wolf", Sounds = pack }.Save(path);
        var session = new FakeSession();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => session));
        ui.Spawn("Intfic", path); ui.Wait(1);
        session.Events.Enqueue(new SessionEvent.Connected());
        // The same track again, as a world sends on each connect, plays on.
        session.Events.Enqueue(new SessionEvent.Data(Encoding.UTF8.GetBytes("<<music<<a.ogg\r\n<<music<<a.ogg\r\n")));
        ui.Wait(10); ui.Expect("Connected.");
        var music = Assert.Single(ui.Audio.Channels);
        Assert.Equal([Path.Combine(pack, "a.ogg")], music.Loaded);
        Assert.True(music.Looping);
        Assert.True(music.IsPlaying);
        Assert.Equal(50, music.VolumePercent);
        ui.Press("f10"); ui.Expect("Music 60%");
        ui.Press("f9"); ui.Press("f9"); ui.Expect("Music 40%");
        Assert.Equal(40, music.VolumePercent);
        Assert.Equal(40, WorldFile.Open(path).MusicVolume);
        session.Events.Enqueue(new SessionEvent.Data(Encoding.UTF8.GetBytes("<<music<<b.ogg\r\n")));
        ui.Wait(10);
        Assert.Equal(Path.Combine(pack, "b.ogg"), music.Loaded[^1]);
        Assert.Equal(40, music.VolumePercent);
        session.Events.Enqueue(new SessionEvent.Data(Encoding.UTF8.GetBytes("<<music<<\r\n")));
        ui.Wait(10);
        Assert.False(music.IsPlaying);
        // Back on, then the world goes: the music goes with it.
        session.Events.Enqueue(new SessionEvent.Data(Encoding.UTF8.GetBytes("<<music<<a.ogg\r\n")));
        ui.Wait(10);
        Assert.True(music.IsPlaying);
        session.Events.Enqueue(new SessionEvent.Ended(null));
        ui.Wait(10); ui.Expect("Disconnected.");
        Assert.False(music.IsPlaying);
    }

    [Fact]
    public void AWorldWithNoSoundFolderSaysSoOnce()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("world.mud");
        new WorldFile { Host = "localhost", Name = "Wolf" }.Save(path);
        var session = new FakeSession();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => session));
        ui.Spawn("Intfic", path); ui.Wait(1);
        session.Events.Enqueue(new SessionEvent.Data(Encoding.UTF8.GetBytes("<<play<<a.ogg<<0<<50\r\n<<play<<b.ogg<<0<<50\r\n")));
        ui.Wait(10); ui.Expect("No sound folder set.");
        Assert.Empty(ui.Audio.OneShots);
    }

    [Fact]
    public void LinesAreSpokenFromTheBackgroundUnlessTheSettingIsOff()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("world.mud");
        new WorldFile { Host = "localhost", Name = "Wolf" }.Save(path);
        var session = new FakeSession();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => session), TestPrograms.Program("Other"));
        ui.Spawn("Intfic", path); ui.Wait(1);
        ui.Spawn("Other");
        session.Events.Enqueue(new SessionEvent.Data(Encoding.UTF8.GetBytes("Sam arrives.\r\n")));
        ui.Wait(10); ui.Expect("Sam arrives.");
        ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).SpeakInBackground = false;
        session.Events.Enqueue(new SessionEvent.Data(Encoding.UTF8.GetBytes("Sam leaves.\r\n")));
        ui.Wait(10); ui.ExpectNoSpeech();
    }

    [Fact]
    public async Task RemoteCloseDeliversFinalDataBeforeDisconnect()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var session = new MudSession("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port);
        using var server = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await server.GetStream().WriteAsync(Encoding.UTF8.GetBytes("goodbye\n"));
        server.Dispose();
        await session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        var events = new List<SessionEvent>();
        while (session.TryRead(out var item)) events.Add(item!);
        Assert.IsType<SessionEvent.Connected>(events[0]);
        Assert.Equal("goodbye\n", Encoding.UTF8.GetString(events.OfType<SessionEvent.Data>().SelectMany(d => d.Bytes).ToArray()));
        Assert.Equal(new SessionEvent.Ended(null), events[^1]);
    }

    [Fact]
    public async Task SocketDisablesNagleSendsInOrderAndDisposesBlockedRead()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var session = new MudSession("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port);
        using var server = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsType<SessionEvent.Connected>(await FirstEvent(session));
        Assert.True(session.NoDelay);
        Assert.True(session.Send(Telnet.EncodeLine("one")));
        Assert.True(session.Send(Telnet.EncodeLine("two")));
        var bytes = new byte[10];
        await server.GetStream().ReadExactlyAsync(bytes).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("one\r\ntwo\r\n", Encoding.UTF8.GetString(bytes));
        session.Dispose();
        await session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task LocalhostWithAnIpv4OnlyServerDoesNotWaitOnIpv6()
    {
        // localhost resolves to ::1 before 127.0.0.1, and Windows takes two seconds to
        // report ::1 refused. Here the ::1 attempt never answers at all, so a race that
        // waited on it would never connect: the property is held without a clock. (It
        // was a wall-clock bound, which under the rest of the suite measured the
        // thread pool's load as often as the race.)
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var silent = new TaskCompletionSource();
        async Task<Socket> Attempt(IPAddress address, CancellationToken token)
        {
            if (address.Equals(IPAddress.IPv6Loopback))
            {
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { silent.TrySetResult(); throw; }
                throw new OperationCanceledException(token);
            }
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(new IPEndPoint(address, port), token);
            return socket;
        }
        var connecting = MudSession.Race([IPAddress.IPv6Loopback, IPAddress.Loopback], Attempt, CancellationToken.None);
        // Only a guard against a hang, which is the failure; never near it otherwise.
        using var socket = await connecting.WaitAsync(TimeSpan.FromSeconds(30));
        using var server = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(AddressFamily.InterNetwork, socket.AddressFamily);
        // The loser is called off once IPv4 wins.
        await silent.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static async Task<SessionEvent?> FirstEvent(MudSession session)
    {
        for (var waited = 0; waited < 5000; waited += 10)
        {
            if (session.TryRead(out var item)) return item;
            await Task.Delay(10);
        }
        return null;
    }

    private sealed class FakeSession : IMudSession
    {
        public Queue<SessionEvent> Events { get; } = new();
        public List<byte[]> Writes { get; } = new();
        public bool Disposed { get; private set; }
        public bool TryRead(out SessionEvent? item) => Events.TryDequeue(out item);
        public bool Send(byte[] bytes) { Writes.Add(bytes); return true; }
        public void Dispose() => Disposed = true;
    }
}
