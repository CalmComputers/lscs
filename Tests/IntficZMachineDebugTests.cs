using System.Diagnostics;
using System.Text.RegularExpressions;
using Lightspeed.Core;
using Lightspeed.Intfic;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The Information Changer on a Z-machine game, with the real Bocfel:
/// what is in one, and what changing it does. The game is written without a
/// library, so that all of it is known.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficZMachineDebugTests
{
    private const string Changer = "Information Changer tree view ";

    private const string Lab = """
        Global location; Global score = 5; Global turns = 0;
        Array buf -> 100; Array parse -> 100;
        Property size; Property alias;
        Attribute lit; Attribute shut;
        Object room "Lab" with size 5 has lit;
        Object lamp "lamp" room with alias 'lamp' 'light' 'brass';
        Object pin "pin" lamp with size 1;
        [ Main w;
          location = room;
          for (::) {
            print "^Score ", score, ". In the lab: ";
            objectloop (w in room) print (name) w, " ";
            if (pin has shut) print "(shut) ";
            print "^>";
            buf->0 = 60; parse->0 = 10;
            #IfV5; buf->1 = 0; @aread buf parse -> w; #Ifnot; @sread buf parse; #Endif;
            turns++;
          }
        ];
        """;

    private sealed class Bench : IDisposable
    {
        public IndexSandbox Sandbox { get; } = new();
        public ShellTestUi Ui { get; }

        public Bench(int version, string source = Lab)
        {
            var path = Sandbox.Path("lab.inf");
            File.WriteAllText(path, source.ReplaceLineEndings("\n"));
            var story = Sandbox.Path($"lab.z{version}");
            using (var inform = Process.Start(new ProcessStartInfo(
                Path.Combine(Path.GetDirectoryName(Interpreters.Folder)!, "inform", "inform6.exe"), [$"-v{version}", path, story])
                { CreateNoWindow = true, RedirectStandardOutput = true })!)
            {
                var said = inform.StandardOutput.ReadToEnd();
                inform.WaitForExit();
                Assert.True(File.Exists(story), said);
            }
            Ui = new ShellTestUi(IntficProgram.Create(Sandbox.Index));
            Ui.Spawn("Intfic", story);
            Ui.UntilHeard(s => s == "Score 5. In the lab: lamp", "the game to start");
            Ui.Drain();
        }

        /// <summary>Press a key, or type what is after a colon, and hear
        /// exactly this, though some of it waits for the game.</summary>
        public void Hear(string key, params string[] expected)
        {
            var heard = Do(key, expected.Length);
            Assert.Equal(expected, heard);
        }

        public List<string> Do(string key, int expected = 0)
        {
            if (key.StartsWith(':')) Ui.Type(key[1..]); else Ui.Press(key);
            var heard = Ui.Spoken();
            var time = Stopwatch.StartNew();
            for (var quiet = 0; quiet < 5 || heard.Count < expected && time.ElapsedMilliseconds < 10000; quiet++)
            {
                Thread.Sleep(5);
                Ui.Wait(10);
                heard.AddRange(Ui.Spoken());
            }
            return heard;
        }

        public void Settle()
        {
            for (var i = 0; i < 20; i++) { Thread.Sleep(5); Ui.Wait(10); }
            Ui.Drain();
        }

        public void Go(params string[] keys) { foreach (var key in keys) Do(key); }

        public void Dispose() { Ui.Dispose(); Sandbox.Dispose(); }
    }

    [Theory]
    [InlineData(3, 128)]
    [InlineData(5, 256)]
    [InlineData(8, 512)]
    public void ItHasTheMemoryInPartsThatAddUp(int version, int limit)
    {
        using var bench = new Bench(version);
        bench.Hear("ctrl+d", "Popped up debug tools");
        bench.Go("tab");
        var root = Assert.Single(bench.Do("tab", 1));
        Assert.Matches($@"^{Changer}memory, [\d.]+ KB of {limit} KB, [\d.]+% \(10\) with help$", root);
        var parts = new[] { "right", "down", "down" }.Select(key => Assert.Single(bench.Do(key, 1))).ToList();
        Assert.Matches(@"^dynamic memory, [\d.]+ KB, [\d.]+% \(6\)$", parts[0]);
        Assert.Matches(@"^static memory, \d+ bytes, [\d.]+% \(\d\)$", parts[1]);
        Assert.Matches(@"^code and text, [\d.]+ (KB|bytes), [\d.]+%$", parts[2]);
        var whole = parts.Sum(p => double.Parse(Regex.Match(p, @"([\d.]+)%").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.InRange(whole, 99.8, 100.2);
        bench.Go("up", "up");
        Assert.Matches(@"^header, 64 bytes, [\d.]+%$", Assert.Single(bench.Do("right", 1)));
    }

    [Fact]
    public void AVariableCanBeChanged()
    {
        using var bench = new Bench(3);
        bench.Go("alt+c");
        bench.Go(":variables", "right");
        bench.Hear("down", "global 1, score, 5");
        bench.Hear("enter", "Value edit selected 5");
        bench.Go(":lots");
        bench.Hear("enter", "lots isn't a number.");
        bench.Go("ctrl+a", ":42");
        bench.Hear("enter", $"{Changer}global 1, score, 42 with help");
        bench.Hear("up", "global 0, location, Lab, object 5");
        bench.Go("alt+i", ":wait");
        bench.Hear("enter", "Score 42. In the lab: lamp");
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public void AnObjectIsFoundChangedAndMoved(int version)
    {
        using var bench = new Bench(version);
        bench.Go("alt+c");
        bench.Hear(":lamp", "lamp, object 6 (4)");
        bench.Hear("right", "pin, object 7 (3)");
        bench.Hear("down", "property 5, \"lamp\" \"light\" \"brass\"");
        bench.Hear("enter", "Value edit selected \"lamp\" \"light\" \"brass\"");
        bench.Go(":\"lamp\"");
        bench.Hear("enter", "It has to be 3 values, with spaces between them.");
        bench.Go("ctrl+a", ":\"brass\" \"brass\" \"lamp\"");
        bench.Hear("enter", $"{Changer}property 5, \"brass\" \"brass\" \"lamp\" with help");
        bench.Hear("up", "pin, object 7 (3)");
        bench.Go("right");
        bench.Hear("down", "attributes, none on (" + (version == 3 ? 32 : 48) + ")");
        bench.Go("right");
        bench.Hear("down", "attribute 1, off");
        bench.Hear("enter", "Value list off");
        bench.Go("down");
        bench.Hear("enter", $"{Changer}attribute 1, on with help");
        // The tree is asked for again, a level at a time.
        bench.Settle();
        bench.Hear("left", "attributes, 1 on (" + (version == 3 ? 32 : 48) + ")");
        bench.Hear("left", "pin, object 7 (3)");
        bench.Hear("enter", "Inside list lamp, object 6");
        bench.Hear(":lab", "Lab, object 5");
        bench.Go("enter", "alt+i", ":wait");
        bench.Hear("enter", "Score 5. In the lab: pin lamp (shut)");
        // It can't be put in itself, by way of what is in it.
        bench.Go("alt+c", ":lab");
        bench.Go("enter", ":pin");
        bench.Hear("enter", "It can't be inside itself.");
    }

    [Fact]
    public void TheOtherToolsAreNotThere()
    {
        using var bench = new Bench(5);
        bench.Hear("alt+m", "A Z-machine game only has the Information Changer.");
        bench.Hear("alt+e", "A Z-machine game only has the Information Changer.");
        bench.Go("alt+c");
        bench.Hear("tab", "console input blank");
        bench.Hear("ctrl+d", "Packed away debug tools");
    }

    /// <summary>One that the settings name, perhaps. RemGlk takes a message it
    /// doesn't know for a mistake, and ends the game.</summary>
    [Fact]
    public void AnInterpreterThatHasNotSaidItCanBeAskedIsNot()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("old.z5");
        File.WriteAllText(path, "");
        var story = new Silent();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), _ => story));
        ui.Spawn("Intfic", path);
        ui.UntilHeard(s => s == "Hello.", "the game to start");
        ui.Drain();
        ui.Press("ctrl+d");
        ui.Expect("The interpreter that is playing this game has nothing to tell the debug tools.");
        Assert.DoesNotContain(story.Sent, s => s.Contains("debug"));
    }

    private sealed class Silent : IStoryProcess
    {
        private readonly Queue<StoryEvent> _events = new([new StoryEvent.Output("""
            {"type":"update","gen":1,"windows":[{"id":26,"type":"buffer","rock":0}],
            "content":[{"id":26,"text":[{"content":[{"style":"normal","text":"Hello."}]}]}],"input":[{"id":26,"gen":1,"type":"line","maxlen":256}]}
            """)]);
        public List<string> Sent { get; } = [];
        public bool TryRead(out StoryEvent? item) => _events.TryDequeue(out item);
        public void Send(string json) => Sent.Add(json);
        public void Dispose() { }
    }
}
