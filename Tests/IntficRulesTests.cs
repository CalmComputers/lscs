using System.Text;
using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.Intfic;
using Xunit;

namespace Lightspeed.Tests;

public sealed class IntficRulesTests
{
    [Fact]
    public void WildcardsMatchTheWholeLineAndRegexesFindAnywhere()
    {
        var wild = Patterns.Compile("* tells you, \"*\"", false, out _)!;
        var match = Patterns.Find(wild, "Sam TELLS YOU, \"hi there\"")!;
        Assert.Equal("Sam said hi there, 100%", Patterns.Expand("%1 said %2, 100%%", match));
        Assert.Null(Patterns.Find(wild, "Sam tells you, \"hi\" twice over."));
        Assert.Null(Patterns.Find(Patterns.Compile("k *", false, out _)!, "look"));
        Assert.NotNull(Patterns.Find(Patterns.Compile("a.b", false, out _)!, "a.b"));
        Assert.Null(Patterns.Find(Patterns.Compile("a.b", false, out _)!, "axb"));
        var regex = Patterns.Compile(@"(\d+) gold", true, out _)!;
        Assert.Equal("12", Patterns.Expand("%1", Patterns.Find(regex, "You find 12 gold coins.")!));
        Assert.Null(Patterns.Compile("(", true, out var error));
        Assert.StartsWith("Not a regular expression", error);
        Assert.Null(Patterns.Compile("", false, out error));
        Assert.Equal("Enter a pattern.", error);
        Assert.Equal(["kill orc", "look"], Patterns.Commands("kill orc\r\n\n  look  "));
    }

    [Fact]
    public void TheWorldsOwnRulesComeBeforeTheOnesForEveryWorld()
    {
        var engine = new RuleEngine();
        engine.Use(
            new RuleSet { Aliases = [new Alias { Pattern = "k *", Send = "kill %1" }], Triggers = [new Trigger { Pattern = "*", Show = Showing.Silent }] },
            new RuleSet { Aliases = [new Alias { Pattern = "k *", Send = "kick %1" }, new Alias { Pattern = "l", Send = "look" }],
                Triggers = [new Trigger { Pattern = "*", Show = Showing.Hidden }], });
        Assert.Equal(["kill orc"], engine.Expand("k orc"));
        Assert.Equal(["look"], engine.Expand("L"));
        Assert.Null(engine.Expand("north"));
        Assert.Equal(Showing.Silent, engine.Match("anything")!.Value.Trigger.Show);
        // A pattern that is not one is left out, not fatal.
        engine.Use(new RuleSet { Aliases = [new Alias { Pattern = "(", Regex = true, Send = "x" }] }, new RuleSet());
        Assert.Null(engine.Expand("("));
    }

    private static (ShellTestUi Ui, IndexSandbox Sandbox, FakeMud Session, string Path) Mud(RuleSet rules)
    {
        var sandbox = new IndexSandbox();
        var path = sandbox.Path("world.mud");
        new WorldFile { Host = "localhost", Name = "Wolf", Rules = rules }.Save(path);
        var session = new FakeMud();
        var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => session));
        ui.Spawn("Intfic", path); ui.Wait(1);
        session.Events.Enqueue(new SessionEvent.Connected());
        ui.Wait(10); ui.Expect("Connected.");
        return (ui, sandbox, session, path);
    }

    private sealed class FakeMud : IMudSession
    {
        public Queue<SessionEvent> Events { get; } = new();
        public List<string> Writes { get; } = new();
        public bool TryRead(out SessionEvent? item) => Events.TryDequeue(out item);
        public bool Send(byte[] bytes) { Writes.Add(Encoding.UTF8.GetString(bytes).TrimEnd('\r', '\n')); return true; }
        public void Dispose() { }
        public void Say(string text) => Events.Enqueue(new SessionEvent.Data(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void AnAliasSendsItsCommandsAndTheTranscriptKeepsWhatWasTyped()
    {
        var (ui, sandbox, session, _) = Mud(new RuleSet { Aliases = [new Alias { Pattern = "k *", Send = "kill %1\nlook" }] });
        using var _1 = sandbox; using var _2 = ui;
        ui.Type("k orc"); ui.Press("enter"); ui.ExpectNoSpeech();
        Assert.Equal(["kill orc", "look"], session.Writes);
        ui.Type("north"); ui.Press("enter");
        Assert.Equal("north", session.Writes[^1]);
        ui.Press("tab"); ui.Expect("output > north");
        ui.Press("up"); ui.Expect("> k orc");
    }

    [Fact]
    public void TriggersHideSilenceReplaceFileSoundAndAnswer()
    {
        var (ui, sandbox, session, _) = Mud(new RuleSet
        {
            Triggers =
            [
                new Trigger { Pattern = "* tells you, *", Show = Showing.Silent, Buffer = "tells" },
                new Trigger { Pattern = "[OOC]*", Show = Showing.Hidden },
                new Trigger { Pattern = "* hits you for * damage.", Show = Showing.Replaced, Replacement = "%1 hit, %2", Sound = "hit.ogg" },
                new Trigger { Pattern = "* arrives.", Send = "wave %1" },
            ],
        });
        using var _1 = sandbox; using var _2 = ui;
        session.Say("Sam tells you, hello\r\n[OOC] Bob: lol\r\nThe orc hits you for 4 damage.\r\nSam arrives.\r\nA breeze.\r\n");
        ui.Wait(10); ui.Expect("The orc hit, 4", "Sam arrives.", "A breeze.");
        Assert.Equal("wave Sam", session.Writes[^1]);
        ui.Press("ctrl+b"); ui.Expect("Buffers tab control tells");
        ui.Press("tab"); ui.Expect("Messages list Sam tells you, hello");
        ui.Press("escape");
        ui.Press("tab");
        // Kept unspoken is still in the transcript; hidden is not.
        Assert.Equal("Connecting...\nConnected.\nSam tells you, hello\nThe orc hit, 4\nSam arrives.\nA breeze.",
            ((Srui.EditBox)ui.Shell.Active!.App.FocusedWidget!).Text);
    }

    [Fact]
    public void ATriggerThatSetsItselfOffIsHeldToItsRate()
    {
        var (ui, sandbox, session, _) = Mud(new RuleSet { Triggers = [new Trigger { Pattern = "echo *", Show = Showing.Hidden, Send = "say echo %1" }] });
        using var _1 = sandbox; using var _2 = ui;
        session.Say(string.Concat(Enumerable.Range(0, 30).Select(i => $"echo {i}\r\n")));
        ui.Wait(10); ui.Expect("Triggers sending too fast.");
        Assert.Equal(IntficProgram.TriggerSendsPerSecond, session.Writes.Count);
        ui.Wait(1100);
        session.Say("echo again\r\n");
        ui.Wait(10);
        Assert.Equal("say echo again", session.Writes[^1]);
    }

    [Fact]
    public void ALocalAliasIsKeptInTheWorldFileAndAGlobalOneInTheSettings()
    {
        var (ui, sandbox, session, path) = Mud(new RuleSet());
        using var _1 = sandbox; using var _2 = ui;
        var app = ui.Shell.Active!;
        ui.Drain();
        ui.Shell.AppCommandsOf(app)!.Commands.Single(c => c.Name == "Local Aliases").Execute();
        ui.Expect("Add button");
        ui.Press("enter"); ui.Expect("Pattern edit blank The text to match, which must be the whole line. Use a star to stand for any text. In the other fields, %1 is whatever the first star matched, %2 the second, and so on up to %9.");
        ui.Type("gg *");
        ui.Press("tab"); ui.Press("tab"); ui.Type("get %1 from corpse");
        ui.Press("tab"); ui.Expect("Save button");
        ui.Press("enter"); ui.Expect("list gg *: get %1 from corpse");
        Assert.Equal([new Alias { Pattern = "gg *", Send = "get %1 from corpse" }], WorldFile.Open(path).Rules.Aliases);
        ui.Press("escape");
        // The global ones are a list of their own, kept in the settings.
        ui.Drain();
        ui.Shell.AppCommandsOf(app)!.Commands.Single(c => c.Name == "Global Aliases").Execute();
        ui.Expect("Add button");
        ui.Press("enter"); ui.Type("gg *");
        ui.Press("tab"); ui.Press("tab"); ui.Type("grab %1");
        ui.Press("tab"); ui.Press("enter"); ui.Expect("list gg *: grab %1");
        Assert.Equal([new Alias { Pattern = "gg *", Send = "grab %1" }],
            ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).Everywhere.Aliases);
        Assert.Single(WorldFile.Open(path).Rules.Aliases);
        ui.Press("escape");
        // The local one wins.
        ui.Type("gg sword"); ui.Press("enter");
        Assert.Equal("get sword from corpse", session.Writes[^1]);
        ui.Drain();
        ui.Shell.AppCommandsOf(app)!.Commands.Single(c => c.Name == "Local Aliases").Execute();
        ui.Press("delete"); ui.Expect("Deleted", "Add button");
        Assert.Empty(WorldFile.Open(path).Rules.Aliases);
        ui.Press("escape");
        ui.Type("gg sword"); ui.Press("enter");
        Assert.Equal("grab sword", session.Writes[^1]);
        ui.Drain();
        ui.Shell.AppCommandsOf(app)!.Commands.Single(c => c.Name == "Global Aliases").Execute();
        ui.Press("delete"); ui.Expect("Deleted", "Add button");
        Assert.Empty(ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).Everywhere.Aliases);
        ui.Press("escape");
        ui.Type("gg sword"); ui.Press("enter");
        Assert.Equal("gg sword", session.Writes[^1]);
    }

    [Fact]
    public void ABadPatternIsRefusedInTheDialog()
    {
        var (ui, sandbox, _, _) = Mud(new RuleSet());
        using var _1 = sandbox; using var _2 = ui;
        ui.Shell.AppCommandsOf(ui.Shell.Active!)!.Commands.Single(c => c.Name == "Triggers").Execute();
        ui.Press("enter");
        ui.Type("(");
        ui.Press("tab"); ui.Press("space"); ui.Expect("checked");
        string reason;
        try { _ = new System.Text.RegularExpressions.Regex("("); reason = ""; }
        catch (ArgumentException e) { reason = e.Message; }
        ui.Press("enter"); ui.Expect($"Not a regular expression: {reason}");
    }

    /// <summary>A story's interpreter that waits for a line each turn.</summary>
    private sealed class FakeStory : IStoryProcess
    {
        public Queue<StoryEvent> Events { get; } = new();
        public List<string> Lines { get; } = new();
        private int _gen;
        public bool TryRead(out StoryEvent? item) => Events.TryDequeue(out item);
        public void Send(string json)
        {
            var root = JsonDocument.Parse(json).RootElement;
            if (root.GetProperty("type").GetString() == "line") Lines.Add(root.GetProperty("value").GetString()!);
        }
        public void Dispose() { }
        public void Turn(string text) => Events.Enqueue(new StoryEvent.Output($$"""
            {"type":"update","gen":{{++_gen}},"windows":[{"id":1,"type":"buffer"}],
            "content":[{"id":1,"text":[{"content":[{"style":"normal","text":{{JsonSerializer.Serialize(text)}}}]}]}],
            "input":[{"id":1,"gen":{{_gen}},"type":"line"}]}
            """));
    }

    [Fact]
    public void AStorysRulesAreKeptUnderItsIdAndItsAliasTakesATurnACommand()
    {
        using var sandbox = new IndexSandbox();
        var story = sandbox.Path("game.z5");
        File.WriteAllBytes(story, ZCode(release: 3, serial: "240101", checksum: 0xBEEF));
        var fake = new FakeStory();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception(), _ => fake));
        var app = ui.Spawn("Intfic", story)!; ui.Wait(1);
        fake.Turn("You are in a cave.");
        ui.Wait(10); ui.Expect("You are in a cave.");
        ui.Shell.AppCommandsOf(app)!.Commands.Single(c => c.Name == "Local Aliases").Execute();
        ui.Press("enter"); ui.Type("ll");
        ui.Press("tab"); ui.Press("tab"); ui.Type("look"); ui.Press("enter"); ui.Type("inventory");
        ui.Press("tab"); ui.Press("enter");
        ui.Press("escape");
        var kept = Path.Combine(ui.Shell.Settings.DataPath, "intfic", "stories", "ZCODE-3-240101-BEEF.json");
        Assert.True(File.Exists(kept));
        ui.Type("ll"); ui.Press("enter");
        Assert.Equal(["look"], fake.Lines);
        fake.Turn("A cave.");
        ui.Wait(10);
        Assert.Equal(["look", "inventory"], fake.Lines);
    }

    [Fact]
    public void AStorysIdIsTheSameInABlorbAndItsIfidWins()
    {
        using var sandbox = new IndexSandbox();
        var bare = sandbox.Path("game.z5");
        var code = ZCode(release: 7, serial: "991231", checksum: 0x1234);
        File.WriteAllBytes(bare, code);
        Assert.Equal("ZCODE-7-991231-1234", StoryId.Of(bare));
        var blorb = sandbox.Path("game.zblorb");
        File.WriteAllBytes(blorb, Form(("ZCOD", code)));
        Assert.Equal("ZCODE-7-991231-1234", StoryId.Of(blorb));
        File.WriteAllBytes(blorb, Form(("IFmd", Encoding.UTF8.GetBytes("<ifindex><story><identification><ifid>ZCODE-7-991231-1234-X</ifid></identification></story></ifindex>")), ("ZCOD", code)));
        Assert.Equal("ZCODE-7-991231-1234-X", StoryId.Of(blorb));
        // The treaty looks for a UUID only from 2006 on.
        var uuid = ZCode(release: 7, serial: "061231", checksum: 0x1234);
        Encoding.ASCII.GetBytes("UUID://0A1B2C3D-0000-4000-8000-123456789ABC//").CopyTo(uuid, 100);
        File.WriteAllBytes(bare, uuid);
        Assert.Equal("0A1B2C3D-0000-4000-8000-123456789ABC", StoryId.Of(bare));
        File.WriteAllText(bare, "");
        Assert.Null(StoryId.Of(bare));
    }

    [Theory]
    [InlineData("840726", "ZCODE-88-840726")]
    [InlineData("000000", "ZCODE-88-000000")]
    [InlineData("ab\0def", "ZCODE-88-ab-def")]
    [InlineData("970101", "ZCODE-88-970101-00AB")]
    public void AZCodeIdHasTheChecksumOnlyWhereTheTreatySays(string serial, string id)
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("game.z5");
        File.WriteAllBytes(path, ZCode(release: 88, serial, checksum: 0xAB));
        Assert.Equal(id, StoryId.Of(path));
    }

    [Fact]
    public void AVintageStoryIsNotSearchedForAUuid()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("game.z5");
        var code = ZCode(release: 1, serial: "840726", checksum: 0);
        Encoding.ASCII.GetBytes("UUID://0A1B2C3D-0000-4000-8000-123456789ABC//").CopyTo(code, 100);
        File.WriteAllBytes(path, code);
        Assert.Equal("ZCODE-1-840726", StoryId.Of(path));
    }

    [Fact]
    public void AGlulxStoryNotFromInformIsNamedByItsSizeAndChecksum()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("game.ulx");
        var code = new byte[256];
        Encoding.ASCII.GetBytes("Glul").CopyTo(code, 0);
        code[14] = 0x12; code[15] = 0x34;
        code[35] = 0xAB;
        File.WriteAllBytes(path, code);
        Assert.Equal("GLULX-00001234-000000AB", StoryId.Of(path));
    }

    [Fact]
    public void ATadsStorysIdIsItsGameInformationsOrTheFilesChecksum()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("game.t3");
        File.WriteAllText(path, "T3-image\r\n" + new string('x', 80) + "IFID: TADS3-84EC545A7D48EEF7377BD571B9CD8C9D\r\nName: Return to Ditch Day");
        Assert.Equal("TADS3-84EC545A7D48EEF7377BD571B9CD8C9D", StoryId.Of(path));
        File.WriteAllText(path, "T3-image\r\n" + new string('x', 80) + "IFID: 0a1b2c3d-0000-4000-8000-123456789abc\r\n");
        Assert.Equal("0a1b2c3d-0000-4000-8000-123456789abc", StoryId.Of(path));
        File.WriteAllText(path, "TADS2 bin\n\r" + new string('x', 80));
        Assert.Matches("^TADS2-[0-9A-F]{32}$", StoryId.Of(path));
    }

    [Fact]
    public void TheRulesOfAWorldFileSurviveAHandEditedNull()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("world.mud");
        File.WriteAllText(path, """{"Version":1,"Host":"h","Port":23,"Name":"N","Rules":{"Aliases":[{"Pattern":"x","Send":null}],"Triggers":null}}""");
        var world = WorldFile.Open(path);
        Assert.Equal([new Alias { Pattern = "x", Send = "" }], world.Rules.Aliases);
        Assert.Empty(world.Rules.Triggers);
        File.WriteAllText(path, """{"Version":1,"Host":"h","Port":23,"Name":"N","Rules":null}""");
        Assert.True(WorldFile.Open(path).Rules.IsEmpty);
    }

    private static byte[] ZCode(int release, string serial, int checksum)
    {
        var code = new byte[512];
        code[0] = 5;
        code[2] = (byte)(release >> 8); code[3] = (byte)release;
        Encoding.ASCII.GetBytes(serial).CopyTo(code, 0x12);
        code[0x1C] = (byte)(checksum >> 8); code[0x1D] = (byte)checksum;
        return code;
    }

    private static byte[] Form(params (string Type, byte[] Data)[] chunks)
    {
        static byte[] Be(int n) => [(byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n];
        var body = new List<byte>(Encoding.ASCII.GetBytes("IFRS"));
        foreach (var (type, data) in chunks)
        {
            body.AddRange(Encoding.ASCII.GetBytes(type));
            body.AddRange(Be(data.Length));
            body.AddRange(data);
            if (data.Length % 2 == 1) body.Add(0);
        }
        return [.. Encoding.ASCII.GetBytes("FORM"), .. Be(body.Count), .. body];
    }
}
