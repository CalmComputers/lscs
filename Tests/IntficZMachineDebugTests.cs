using System.Diagnostics;
using System.Text.RegularExpressions;
using Lightspeed.Core;
using Lightspeed.Intfic;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The Information Changer on a Z-machine or Glulx game, with the real
/// Bocfel and Git: what is in one, and what changing it does. The game is written
/// without a library, so that all of it is known.</summary>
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

    /// <summary>The same, for Glulx, which has to open a window to be heard.
    /// Two of its three blocks of the heap are in use.</summary>
    private const string GlulxLab = """
        Global location; Global score = 5; Global turns = 0; Global win;
        Array buf -> 100; Array event --> 4; Array tally --> 250;
        Property size; Property alias;
        Attribute lit; Attribute shut;
        Object room "Lab" with size 5 has lit;
        Object lamp "lamp" room with alias 'lamp' 'light' 'brass';
        Object pin "pin" lamp with size 1;
        [ open_window _vararg_count ret; @glk $23 _vararg_count ret; return ret; ];
        [ set_window _vararg_count ret; @glk $2F _vararg_count ret; return ret; ];
        [ request_line _vararg_count ret; @glk $D0 _vararg_count ret; return ret; ];
        [ select _vararg_count ret; @glk $C0 _vararg_count ret; return ret; ];
        [ Main w a b;
          @setiosys 2 0;
          win = open_window(0, 0, 0, 3, 1);
          set_window(win);
          location = room;
          @malloc 2048 a; @malloc 1024 b; @malloc 1024 w; @mfree b;
          for (::) {
            print "^Score ", score, ". In the lab: ";
            objectloop (w in room) print (name) w, " ";
            if (pin has shut) print "(shut) ";
            print "^>";
            request_line(win, buf, 90, 0);
            do { select(event); } until (event-->0 == 3);
            turns++;
          }
        ];
        """;

    private sealed class Bench : IDisposable
    {
        public IndexSandbox Sandbox { get; } = new();
        public ShellTestUi Ui { get; }

        /// <summary>Version 0 is Glulx. Written here, it is compiled as the
        /// game creator does, and so has names.</summary>
        public Bench(int version, bool written = false)
        {
            var path = Sandbox.Path("lab.inf");
            var source = version == 0 ? GlulxLab : Lab;
            if (written)
            {
                File.WriteAllText(path, $"!% {(version == 0 ? "-G" : $"-v{version}")}\n{source}".ReplaceLineEndings("\n"));
                Ui = new ShellTestUi(IntficProgram.Create(Sandbox.Index));
                Ui.Spawn("Intfic", path);
                Ui.Press("f5");
                Ui.UntilHeard(s => s == "Score 5. In the lab: lamp", "the game to start");
                Settle();
                // The author's folder is left as it was.
                Assert.Equal(["lab.inf"], Directory.GetFiles(Path.GetDirectoryName(path)!).Select(Path.GetFileName).Where(f => f!.StartsWith("lab") || f.EndsWith(".dbg")));
                return;
            }
            File.WriteAllText(path, source.ReplaceLineEndings("\n"));
            var story = Sandbox.Path(version == 0 ? "lab.ulx" : $"lab.z{version}");
            using (var inform = Process.Start(new ProcessStartInfo(
                Path.Combine(Path.GetDirectoryName(Interpreters.Folder)!, "inform", "inform6.exe"), [version == 0 ? "-G" : $"-v{version}", path, story])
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

    [Fact]
    public void GlulxHasItsMemoryAndHeap()
    {
        using var bench = new Bench(0);
        bench.Hear("ctrl+d", "Popped up debug tools");
        bench.Go("tab");
        Assert.Matches($@"^{Changer}memory, [\d.]+ KB \(\d+\) with help$", Assert.Single(bench.Do("tab", 1)));
        bench.Go("right");
        // The free block is the one between the others, or after them both.
        Assert.Matches(@"^heap, [\d.]+ KB, [\d.]+% \(5\)$", Assert.Single(bench.Do(":heap", 1)));
        Assert.Matches(@"^used, 3 KB, [\d.]+%, in 2 blocks$", Assert.Single(bench.Do("right", 1)));
        Assert.Matches(@"^free, [\d.]+ KB, [\d.]+%$", Assert.Single(bench.Do("down", 1)));
        Assert.Matches(@"^largest free block, [\d.]+ KB, [\d.]+%$", Assert.Single(bench.Do("down", 1)));
        Assert.Matches(@"^block at \d+, 2 KB, [\d.]+%$", Assert.Single(bench.Do("down", 1)));
        Assert.Matches(@"^block at \d+, 1 KB, [\d.]+%$", Assert.Single(bench.Do("down", 1)));
        Assert.Matches(@"^stack, \d+ bytes of [\d.]+ KB, [\d.]+%$", Assert.Single(bench.Do(":stack", 1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(5)]
    public void AGameWrittenHereHasItsNames(int version)
    {
        using var bench = new Bench(version, written: true);
        bench.Go("alt+c");
        bench.Hear(":location", "location, Lab, object 5");
        bench.Hear("down", "score, 5");
        bench.Go("enter", ":42");
        bench.Hear("enter", $"{Changer}score, 42 with help");
        bench.Hear(":lamp", "lamp, object 6 (4)");
        bench.Go("right");
        bench.Hear("down", "alias, \"lamp\" \"light\" \"brass\"");
        bench.Go("up", "right");
        bench.Hear("down", "attributes, none on (" + (version == 0 ? 56 : version == 3 ? 32 : 48) + ")");
        bench.Hear(":shut", "shut, off");
        bench.Go("enter", "down");
        bench.Hear("enter", $"{Changer}shut, on with help");
        bench.Settle();
        bench.Go("alt+i", ":wait");
        bench.Hear("enter", "Score 42. In the lab: lamp (shut)");
    }

    [Fact]
    public void AnArrayIsInGroupsAndCanBeChanged()
    {
        using var bench = new Bench(0, written: true);
        bench.Go("alt+c");
        Assert.Matches(@"^tally, 1000 bytes, [\d.]+% \(3\)$", Assert.Single(bench.Do(":tally", 1)));
        bench.Hear("right", "0 to 99 (100)");
        bench.Hear("down", "100 to 199 (100)");
        bench.Hear("down", "200 to 249 (50)");
        bench.Hear("right", "200, 0");
        bench.Go("enter", "ctrl+a", ":lamp");
        bench.Hear("enter", $"{Changer}200, lamp, object 6 with help");
    }

    [Theory]
    [InlineData(0)]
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
        bench.Hear("down", "attributes, none on (" + (version == 0 ? 56 : version == 3 ? 32 : 48) + ")");
        bench.Go("right");
        bench.Hear("down", "attribute 1, off");
        bench.Hear("enter", "Value list off");
        bench.Go("down");
        bench.Hear("enter", $"{Changer}attribute 1, on with help");
        // The tree is asked for again, a level at a time.
        bench.Settle();
        bench.Hear("left", "attributes, 1 on (" + (version == 0 ? 56 : version == 3 ? 32 : 48) + ")");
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
        bench.Hear("alt+m", "Z-machine and Glulx games only have the Information Changer.");
        bench.Hear("alt+e", "Z-machine and Glulx games only have the Information Changer.");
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
