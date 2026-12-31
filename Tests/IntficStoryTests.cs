using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.Intfic;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class IntficStoryTests
{
    /// <summary>An interpreter that says what the test queues and
    /// records what it is sent.</summary>
    private sealed class FakeStory : IStoryProcess
    {
        public Queue<StoryEvent> Events { get; } = new();
        public List<JsonElement> Sent { get; } = new();
        public bool Disposed { get; private set; }
        public bool TryRead(out StoryEvent? item) => Events.TryDequeue(out item);
        public void Send(string json) => Sent.Add(JsonDocument.Parse(json).RootElement.Clone());
        public void Dispose() => Disposed = true;
        public void Update(string json) => Events.Enqueue(new StoryEvent.Output(json));
    }

    private static string Text(params string[] lines) => string.Join(",",
        lines.Select(l => l == "" ? "{}" : $$"""{"content":[{"style":"normal","text":{{JsonSerializer.Serialize(l)}}}]}"""));

    private const string Windows = """
        "windows":[{"id":29,"type":"grid","rock":0,"gridwidth":80,"gridheight":1},{"id":26,"type":"buffer","rock":0}]
        """;

    private static string Status(string text) =>
        $$"""{"id":29,"lines":[{"line":0,"content":[{"style":"normal","text":{{JsonSerializer.Serialize(text)}}}]}]}""";

    private static string LineInput(int gen) => $$"""[{"id":26,"gen":{{gen}},"type":"line","maxlen":256}]""";

    private static (ShellTestUi Ui, FakeStory Story, IndexSandbox Sandbox, string Path) Open(string name = "advent.z5")
    {
        var sandbox = new IndexSandbox();
        var path = sandbox.Path(name);
        File.WriteAllText(path, "");
        var story = new FakeStory();
        var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), _ => story));
        return (ui, story, sandbox, path);
    }

    private static void Intro(FakeStory story) => story.Update($$"""
        {"type":"update","gen":1,{{Windows}},"content":[{{Status(" At End Of Road                    Score: 36    Moves: 1      ")}},
        {"id":26,"text":[{{Text("Welcome to Adventure!", "", "At End Of Road", "You are standing at the end of a road.", "")}},
        {"content":[{"style":"normal","text":">"}]}]}],"input":{{LineInput(1)}}}
        """);

    [Fact]
    public void AStoryStartsItsInterpreterAndSpeaksItsTextButNotTheBarePrompt()
    {
        var (ui, story, sandbox, path) = Open();
        using var _ = sandbox; using var __ = ui;
        ui.Spawn("Intfic", path);
        ui.Expect("advent, Intfic", "console input blank");
        ui.Wait(1); ui.ExpectNoSpeech();
        var init = Assert.Single(story.Sent);
        Assert.Equal("init", init.GetProperty("type").GetString());
        Assert.Equal(0, init.GetProperty("gen").GetInt32());
        Intro(story);
        ui.Wait(10); ui.Expect("Welcome to Adventure!", "At End Of Road", "You are standing at the end of a road.");
        ui.Press("ctrl+i"); ui.Expect("At End Of Road, Score: 36, Moves: 1");
    }

    [Fact]
    public void ACommandIsSentWithTheGenerationAndItsEchoIsKeptUnspoken()
    {
        var (ui, story, sandbox, path) = Open();
        using var _ = sandbox; using var __ = ui;
        ui.Spawn("Intfic", path); ui.Wait(1);
        Intro(story);
        ui.Wait(10);
        ui.Type("east"); ui.Press("enter"); ui.ExpectNoSpeech();
        var line = story.Sent[^1];
        Assert.Equal("line", line.GetProperty("type").GetString());
        Assert.Equal(1, line.GetProperty("gen").GetInt32());
        Assert.Equal(26, line.GetProperty("window").GetInt32());
        Assert.Equal("east", line.GetProperty("value").GetString());
        // Sent once: a second Enter before the story answers is not a command.
        ui.Press("enter"); ui.Expect("Not waiting for a command.");
        story.Update($$"""
            {"type":"update","gen":2,"content":[{{Status(" Inside Building      Score: 36    Moves: 2")}},
            {"id":26,"text":[{"append":true,"content":[{"style":"input","text":"east"}]},
            {{Text("", "Inside Building", "You are inside a building.", "")}},{"content":[{"style":"normal","text":">"}]}]}],"input":{{LineInput(2)}}}
            """);
        ui.Wait(10); ui.Expect("Inside Building", "You are inside a building.");
        Assert.EndsWith("> east\nInside Building\nYou are inside a building.", OutputOf(ui));
        ui.Press("ctrl+i"); ui.Expect("Inside Building, Score: 36, Moves: 2");
    }

    /// <summary>The transcript, reached from the input, which has the
    /// focus whenever a test asks.</summary>
    private static string OutputOf(ShellTestUi ui) =>
        ((ConsolePane)ui.Shell.Active!.App.FocusedWidget!.Parent!).Output.Text;

    [Fact]
    public void AQuestionPromptIsSaidAndTheAnswerFollowsIt()
    {
        var (ui, story, sandbox, path) = Open();
        using var _ = sandbox; using var __ = ui;
        ui.Spawn("Intfic", path); ui.Wait(1);
        story.Update($$"""
            {"type":"update","gen":1,{{Windows}},"content":[{"id":26,"text":[{"content":[{"style":"normal","text":"What is your name? "}]}]}],"input":{{LineInput(1)}}}
            """);
        ui.Wait(10); ui.Expect("What is your name?");
        ui.Type("Viv"); ui.Press("enter");
        story.Update($$"""
            {"type":"update","gen":2,"content":[{"id":26,"text":[{"append":true,"content":[{"style":"input","text":"Viv"}]},{{Text("Hello, Viv.")}}]}],"input":{{LineInput(2)}}}
            """);
        ui.Wait(10); ui.Expect("Hello, Viv.");
        Assert.EndsWith("What is your name?\n> Viv\nHello, Viv.", OutputOf(ui));
    }

    [Fact]
    public void AKeyIsSentAsPressedAndAMenusChoiceIsSaid()
    {
        var (ui, story, sandbox, path) = Open();
        using var _ = sandbox; using var __ = ui;
        ui.Spawn("Intfic", path); ui.Wait(1);
        story.Update("""
            {"type":"update","gen":1,"windows":[{"id":5,"type":"grid","gridwidth":80,"gridheight":3},{"id":6,"type":"buffer"}],
            "content":[{"id":5,"lines":[{"line":0,"content":[{"style":"normal","text":"         Help"}]},
            {"line":1,"content":[{"style":"normal","text":" > Introduction"}]},{"line":2,"content":[{"style":"normal","text":"   Credits"}]}]}],
            "input":[{"id":6,"gen":1,"type":"char"}]}
            """);
        ui.Wait(10); ui.Expect("Help", "Introduction", "Credits");
        ui.Press("down");
        var key = story.Sent[^1];
        Assert.Equal("char", key.GetProperty("type").GetString());
        Assert.Equal("down", key.GetProperty("value").GetString());
        story.Update("""
            {"type":"update","gen":2,"content":[{"id":5,"lines":[{"line":1,"content":[{"style":"normal","text":"   Introduction"}]},
            {"line":2,"content":[{"style":"normal","text":" > Credits"}]}]}],"input":[{"id":6,"gen":2,"type":"char"}]}
            """);
        // The marker moved off one line and onto another: only where it landed.
        ui.Wait(10); ui.Expect("Credits");
        ui.Type("q");
        Assert.Equal("q", story.Sent[^1].GetProperty("value").GetString());
        // Only one key per request: the story has not asked again yet.
        ui.Type("x");
        Assert.Equal(3, story.Sent.Count);
        // Back again, as the library draws it: the marker in a column
        // of its own, a space where it was.
        story.Update("""
            {"type":"update","gen":3,"content":[{"id":5,"lines":[{"line":1,"content":[{"style":"normal","text":" > Introduction"}]},
            {"line":2,"content":[{"style":"normal","text":"   Credits"}]}]}],"input":[{"id":6,"gen":3,"type":"char"}]}
            """);
        ui.Wait(10); ui.Expect("Introduction");
        ui.Press("enter");
        Assert.Equal("return", story.Sent[^1].GetProperty("value").GetString());
        // Tab still reaches the transcript while a key is wanted.
        story.Update("""{"type":"update","gen":4,"input":[{"id":6,"gen":4,"type":"char"}]}""");
        ui.Wait(10);
        ui.Press("tab"); ui.Expect("output Introduction");
        Assert.Equal(4, story.Sent.Count);
    }

    /// <summary>TADS 3 closes and reopens a menu's windows at every
    /// key, with new IDs and the same rocks.</summary>
    private static void TadsMenu(FakeStory story, int gen, string title, params string[] lines) => story.Update($$"""
        {"type":"update","gen":{{gen}},"windows":[{"id":{{gen * 100}},"type":"buffer","rock":1003,"height":23},
        {"id":{{gen * 100 + 1}},"type":"grid","rock":1002,"gridwidth":80,"gridheight":1,"height":2},{"id":20,"type":"buffer","rock":0,"height":0}],
        "content":[{"id":{{gen * 100}},"text":[{{Text(lines)}}]},
        {"id":{{gen * 100 + 1}},"lines":[{"line":0,"content":[{"style":"normal","text":{{JsonSerializer.Serialize(title + "      Q=Quit ")}}}]}]}],
        "input":[{"id":20,"gen":{{gen}},"type":"char"}]}
        """);

    [Fact]
    public void AMenuInAPaneSaysTheChoiceUnderTheCursorAndAPageOnlyWhatIsNew()
    {
        var (ui, story, sandbox, path) = Open("ditch3.t3");
        using var _ = sandbox; using var __ = ui;
        ui.Spawn("Intfic", path); ui.Wait(1);
        story.Update("""
            {"type":"update","gen":1,"windows":[{"id":20,"type":"buffer","rock":0,"height":25}],
            "content":[{"id":20,"text":[{"content":[{"style":"normal","text":"A cave."}]},{"content":[{"style":"normal","text":">"}]}]}],
            "input":[{"id":20,"gen":1,"type":"line"}]}
            """);
        ui.Wait(10); ui.Expect("A cave.");
        ui.Type("hint"); ui.Press("enter");
        TadsMenu(story, 2, "Hints", ">Overview", " Power Plant", " Campus");
        ui.Wait(10); ui.Expect("Hints, Q=Quit", "Overview");
        ui.Press("down");
        TadsMenu(story, 3, "Hints", " Overview", ">Power Plant", " Campus");
        ui.Wait(10); ui.Expect("Power Plant");
        // A page of hints is uncovered one at a time.
        ui.Press("enter");
        TadsMenu(story, 4, "Power Plant", "Look around. [1/2]");
        ui.Wait(10); ui.Expect("Power Plant, Q=Quit", "Look around. [1/2]");
        ui.Press("enter");
        TadsMenu(story, 5, "Power Plant", "Look around. [1/2]", "Look again. [2/2]");
        ui.Wait(10); ui.Expect("Look again. [2/2]");
        // A long page stands in front of the menu, which is said again
        // when it goes.
        ui.Press("escape");
        TadsMenu(story, 6, "Hints", " Overview", ">Power Plant", " Campus");
        ui.Wait(10); ui.Expect("Hints, Q=Quit", "Power Plant");
        ui.Press("up");
        story.Update("""
            {"type":"update","gen":7,"windows":[{"id":71,"type":"buffer","rock":1004,"height":25},{"id":70,"type":"buffer","rock":1003,"height":0},
            {"id":20,"type":"buffer","rock":0,"height":0}],"content":[{"id":71,"text":[{"content":[{"style":"normal","text":"A long page."}]}]}],
            "input":[{"id":20,"gen":7,"type":"char"}]}
            """);
        ui.Wait(10); ui.Expect("A long page.");
        ui.Press("escape");
        TadsMenu(story, 8, "Hints", " Overview", ">Power Plant", " Campus");
        ui.Wait(10); ui.Expect("Power Plant");
    }

    [Fact]
    public void ASaveAsksForAFileAndTheAnswerGoesBack()
    {
        var (ui, story, sandbox, path) = Open();
        using var _ = sandbox; using var __ = ui;
        ui.Spawn("Intfic", path); ui.Wait(1);
        Intro(story);
        ui.Wait(10);
        ui.Type("save"); ui.Press("enter");
        story.Update("""{"type":"update","gen":2,"specialinput":{"type":"fileref_prompt","filemode":"write","filetype":"save"}}""");
        ui.Wait(10);
        ui.Press("tab"); ui.Expect("File name edit selected advent.glksave");
        var target = sandbox.Path("first.glksave");
        ui.Type(target); ui.Press("enter");
        var response = story.Sent[^1];
        Assert.Equal("specialresponse", response.GetProperty("type").GetString());
        Assert.Equal(2, response.GetProperty("gen").GetInt32());
        Assert.Equal(target, response.GetProperty("value").GetString());
        // A restore cancelled is a null.
        story.Update("""{"type":"update","gen":3,"specialinput":{"type":"fileref_prompt","filemode":"read","filetype":"save"}}""");
        ui.Wait(10);
        ui.Press("escape");
        Assert.Equal(JsonValueKind.Null, story.Sent[^1].GetProperty("value").ValueKind);
    }

    [Fact]
    public void TheEndIsSaidAndRestartStartsAgain()
    {
        var (ui, story, sandbox, path) = Open();
        using var _ = sandbox; using var __ = ui;
        var app = ui.Spawn("Intfic", path)!; ui.Wait(1);
        Intro(story);
        ui.Wait(10);
        story.Events.Enqueue(new StoryEvent.Exited(null));
        ui.Wait(10); ui.Expect("The story has ended.");
        Assert.True(story.Disposed);
        ui.Press("enter"); ui.Expect("The story has ended.");
        ui.Shell.AppCommandsOf(app)!.Commands.Single(c => c.Name == "Restart Story").Execute();
        Assert.Equal("init", story.Sent[^1].GetProperty("type").GetString());
    }

    [Fact]
    public void ATimerTicksAtTheStorysRate()
    {
        var (ui, story, sandbox, path) = Open();
        using var _ = sandbox; using var __ = ui;
        ui.Spawn("Intfic", path); ui.Wait(1);
        story.Update($$"""{"type":"update","gen":1,{{Windows}},"timer":500,"input":{{LineInput(1)}}}""");
        ui.Wait(10);
        var before = story.Sent.Count;
        ui.Wait(400);
        Assert.Equal(before, story.Sent.Count);
        ui.Wait(200);
        Assert.Equal("timer", story.Sent[^1].GetProperty("type").GetString());
        story.Update("""{"type":"update","gen":2,"timer":null,"input":[{"id":26,"gen":2,"type":"line"}]}""");
        ui.Wait(10);
        var after = story.Sent.Count;
        ui.Wait(2000);
        Assert.Equal(after, story.Sent.Count);
    }

    /// <summary>RemGlk moves to the next generation as it answers, so
    /// nothing may be sent between an input and its update: a timer
    /// that comes due waits, and a key or line is held and sent with
    /// the new generation. Wumpus 2000's "Press any key" times out
    /// every tenth of a second, and a key pressed there was a fatal
    /// "Input generation number does not match".</summary>
    [Fact]
    public void NothingIsSentWhileAnInputsUpdateIsOnItsWay()
    {
        var (ui, story, sandbox, path) = Open();
        using var _ = sandbox; using var __ = ui;
        ui.Spawn("Intfic", path); ui.Wait(1);
        story.Update($$"""{"type":"update","gen":1,{{Windows}},"timer":100,"input":[{"id":26,"gen":1,"type":"char"}]}""");
        ui.Wait(10);
        ui.Type(" ");
        Assert.Equal("char", story.Sent[^1].GetProperty("type").GetString());
        Assert.Equal(1, story.Sent[^1].GetProperty("gen").GetInt32());
        // The timer comes due while the key's update is on its way.
        var sent = story.Sent.Count;
        ui.Wait(300);
        Assert.Equal(sent, story.Sent.Count);
        story.Update("""{"type":"update","gen":2,"input":[{"id":26,"gen":2,"type":"char"}]}""");
        ui.Wait(10);
        Assert.Equal("timer", story.Sent[^1].GetProperty("type").GetString());
        Assert.Equal(2, story.Sent[^1].GetProperty("gen").GetInt32());
        // A key pressed while the timer's update is on its way is held.
        sent = story.Sent.Count;
        ui.Type("q");
        Assert.Equal(sent, story.Sent.Count);
        story.Update("""{"type":"update","gen":3,"input":[{"id":26,"gen":3,"type":"char"}]}""");
        ui.Wait(10);
        var key = story.Sent[sent];
        Assert.Equal("q", key.GetProperty("value").GetString());
        Assert.Equal(3, key.GetProperty("gen").GetInt32());
        // And a line, the same.
        story.Update($$"""{"type":"update","gen":4,"input":{{LineInput(4)}}}""");
        ui.Wait(200);
        Assert.Equal("timer", story.Sent[^1].GetProperty("type").GetString());
        sent = story.Sent.Count;
        ui.Type("north"); ui.Press("enter"); ui.ExpectNoSpeech();
        Assert.Equal(sent, story.Sent.Count);
        story.Update($$"""{"type":"update","gen":5,"input":{{LineInput(5)}}}""");
        ui.Wait(10);
        var line = story.Sent[sent];
        Assert.Equal("north", line.GetProperty("value").GetString());
        Assert.Equal(5, line.GetProperty("gen").GetInt32());
    }

    [Fact]
    public void AnInterpreterIsChosenByWhatTheStoryIs()
    {
        Assert.Equal("bocfel.exe", Interpreters.For("a.z5"));
        Assert.Equal("bocfel.exe", Interpreters.For("a.Z8"));
        Assert.Equal("bocfel.exe", Interpreters.For("a.zblorb"));
        Assert.Equal("glulx-git.exe", Interpreters.For("a.gblorb"));
        Assert.Equal("glulx-git.exe", Interpreters.For("a.ulx"));
        Assert.Equal("tadsr.exe", Interpreters.For("a.gam"));
        Assert.Equal("tadsr.exe", Interpreters.For("a.T3"));
        Assert.Equal("aavm.exe", Interpreters.For("a.aastory"));
        Assert.Equal("ca.exe", Interpreters.For("a.cax"));
        Assert.Equal(["glk", "a.cax"], Interpreters.Arguments("a.cax"));
        Assert.Equal(["a.z5"], Interpreters.Arguments("a.z5"));
        Assert.Null(Interpreters.For("a.z9"));
        Assert.Null(Interpreters.For("a.mud"));
        using var sandbox = new IndexSandbox();
        var blorb = sandbox.Path("story.blorb");
        File.WriteAllBytes(blorb, Blorb("GLUL"));
        Assert.Equal("glulx-git.exe", Interpreters.For(blorb));
        File.WriteAllBytes(blorb, Blorb("ZCOD"));
        Assert.Equal("bocfel.exe", Interpreters.For(blorb));
        File.WriteAllText(blorb, "not a blorb");
        Assert.Null(Interpreters.For(blorb));
        Assert.Equal(" At End, Score: 3", " " + StoryWorld.Readable("  At End      Score: 3   "));
    }

    /// <summary>A blorb whose resource index names one executable
    /// chunk of the given type, right after the index.</summary>
    private static byte[] Blorb(string exec)
    {
        static byte[] Be(int n) => [(byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n];
        static byte[] A(string s) => System.Text.Encoding.ASCII.GetBytes(s);
        byte[] index = [.. A("RIdx"), .. Be(16), .. Be(1), .. A("Exec"), .. Be(0), .. Be(36)];
        byte[] chunk = [.. A(exec), .. Be(4), 0, 0, 0, 0];
        return [.. A("FORM"), .. Be(4 + index.Length + chunk.Length), .. A("IFRS"), .. index, .. chunk];
    }

    [Fact]
    public void TheJsonSplitterCutsObjectsAcrossReads()
    {
        var whole = """{"a":"}{\"x"} {"b":[{"c":1}]}""" + "\n\n" + """{"d":"\\"}""";
        var bytes = System.Text.Encoding.UTF8.GetBytes(whole);
        for (var split = 0; split <= bytes.Length; split++)
        {
            var splitter = new JsonSplitter();
            var objects = splitter.Feed(bytes.AsSpan(0, split)).Concat(splitter.Feed(bytes.AsSpan(split))).ToList();
            Assert.Equal(["""{"a":"}{\"x"}""", """{"b":[{"c":1}]}""", """{"d":"\\"}"""], objects);
        }
    }

    /// <summary>The real Bocfel on a real story: a few turns, the
    /// status line, and a save. Needs a story file, which this
    /// repository does not carry; on a machine without one it returns
    /// at once. INTFIC_STORY names it, else Adventure in the story
    /// folder Intfic was built against.</summary>
    [Fact]
    public void TheRealInterpreterPlaysAStory()
    {
        var source = Environment.GetEnvironmentVariable("INTFIC_STORY") is { Length: > 0 } named ? named : @"C:\admin\zcodegames\Advent.z5";
        if (!File.Exists(source)) return;
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("Advent" + Path.GetExtension(source));
        File.Copy(source, path);
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index));
        ui.Spawn("Intfic", path);
        ui.Expect("Advent, Intfic", "console input blank");
        ui.UntilHeard(l => l == "At End Of Road", "the first room");
        ui.Press("ctrl+i"); ui.Expect("At End Of Road, Score: 36, Moves: 0");
        ui.Type("east"); ui.Press("enter");
        ui.UntilHeard(l => l == "Inside Building", "the second room");
        Assert.Contains("> east", OutputOf(ui));
        ui.Type("save"); ui.Press("enter");
        ui.Until(() => ui.Shell.Active!.App.FocusedWidget is Lightspeed.Files.DirectoryPane, "the save dialog");
        ui.Press("tab");
        var save = sandbox.Path("one");
        ui.Type(save); ui.Press("enter");
        ui.UntilHeard(l => l == "Ok.", "the save");
        Assert.True(File.Exists(save + ".glksave"));
    }

    /// <summary>The real TADS interpreter on both versions of Ditch Day:
    /// the first room, a save under a name outside ASCII and its
    /// restore, and TADS 3's hint menu. The stories are not in this
    /// repository: INTFIC_TADS names the folder that has them, else the
    /// knowledge base's fileshare, and without them it returns at
    /// once.</summary>
    [Theory]
    [InlineData("ditch.gam", "Room 3", "Room 3, 0/0")]
    [InlineData("ditch3.t3", "Control Room", "Control Room, 0/0|Exits: west")]
    public void TheRealTadsInterpreterPlaysAStory(string file, string room, string status)
    {
        var folder = Environment.GetEnvironmentVariable("INTFIC_TADS") is { Length: > 0 } named ? named : @"C:\CalmComputersCentral\fileshare\tads";
        var source = Path.Combine(folder, file);
        if (!File.Exists(source)) return;
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path(file);
        File.Copy(source, path);
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index));
        ui.Spawn("Intfic", path);
        if (file == "ditch3.t3")
        {
            ui.UntilHeard(l => l.Contains("Copyright \u00a92004"), "the title");
            ui.Press("enter");
        }
        ui.UntilHeard(l => l == room, "the first room");
        ui.Press("ctrl+i");
        ui.Expect(status.Split('|'));
        ui.Type("save"); ui.Press("enter");
        ui.Until(() => ui.Shell.Active!.App.FocusedWidget is Lightspeed.Files.DirectoryPane, "the save dialog");
        ui.Press("tab");
        var save = sandbox.Path("s\u00e4v\u00e9 \u0436");
        ui.Type(save); ui.Press("enter");
        ui.UntilHeard(l => l == "Saved.", "the save");
        Assert.True(File.Exists(save + ".glksave"));
        if (file != "ditch3.t3") return;
        ui.Type("hint"); ui.Press("enter");
        ui.UntilHeard(l => l.Contains("type HINT"), "the warning");
        ui.Type("hint"); ui.Press("enter");
        ui.UntilHeard(l => l == "Hint System Overview", "the menu");
        ui.Press("down");
        ui.UntilHeard(l => l == "A Few Words of Advice", "the next choice");
    }
}
