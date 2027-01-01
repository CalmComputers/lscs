using System.Diagnostics;
using Lightspeed.Core;
using Lightspeed.Intfic;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The debug tools on a CalmDialog game, with the real compiler and
/// evaluator. What a CalmAdventure one shares with it is in
/// <see cref="IntficDebugToolsTests"/>.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficCalmDialogDebugTests
{
    private const string Changer = "Information Changer tree view ";
    private static readonly CalmDialogLanguage Calm = new();

    private sealed class Bench : IDisposable
    {
        public IndexSandbox Sandbox { get; } = new();
        public ShellTestUi Ui { get; }
        public string Main { get; }

        public Bench()
        {
            var compiler = new GameCompiler(Sandbox.Path("data"));
            Ui = new ShellTestUi(IntficProgram.Create(Sandbox.Index, (_, _) => throw new Exception("No MUD here"), null, _ => compiler));
            // In a folder whose name is not in the system's code page.
            var folder = Sandbox.Path("Łódź Ж");
            Main = Path.Combine(folder, "Łódź Ж.cd");
            var project = IntficTemplateTests.Write(Calm, folder, Calm.Templates[0], Calm.Templates[0].Source
                + "\n(global variable (purse 10))\n\n#lamp\n(name *)\tbrass lamp\n(item *)\n(* is #in #location)\n(descr *)\t(purse -= 4) Shiny.\n\n#box\n(name *)\tbox\n(container *)\n(* is #in #location)\n(descr *)\tPlain.\n");
            Ui.Spawn("Intfic", project);
        }

        public void Start(bool tools)
        {
            if (tools) Hear("ctrl+d", "Popped up debug tools");
            Ui.Press("f5");
            Ui.UntilHeard(s => s == "An empty room.", "the game to start", timeoutMs: 30000);
            Go();
        }

        /// <summary>Press a key, or type what is after a colon, and hear
        /// exactly this, though some of it waits for the game.</summary>
        public void Hear(string key, params string[] expected) =>
            Assert.Equal(expected, Heard(key, heard => heard.Count >= expected.Length));

        /// <summary>The same, where what is said depends on how soon the
        /// game answers: exactly one of these.</summary>
        public void HearEither(string key, string[] one, string[] other)
        {
            var heard = Heard(key, heard => heard.SequenceEqual(one) || heard.SequenceEqual(other));
            Assert.Equal(heard.SequenceEqual(one) ? one : other, heard);
        }

        private List<string> Heard(string key, Func<List<string>, bool> enough)
        {
            Do(key);
            var heard = Ui.Spoken().Select(Steady).ToList();
            var time = Stopwatch.StartNew();
            for (var quiet = 0; quiet < 5 || !enough(heard) && time.ElapsedMilliseconds < 10000; quiet++)
            {
                Thread.Sleep(5);
                Ui.Wait(10);
                heard.AddRange(Ui.Spoken().Select(Steady));
            }
            return heard;
        }

        /// <summary>Without the numbers that change with the library.</summary>
        private static string Steady(string said) => System.Text.RegularExpressions.Regex.Replace(
            said, @"variables \(\d+\)|(?<=stdlib\.cd:)\d+", m => m.Value.StartsWith('v') ? "variables (#)" : "#");

        public void Go(params string[] keys)
        {
            foreach (var key in keys.DefaultIfEmpty(""))
            {
                if (key.Length > 0) Do(key);
                for (var i = 0; i < 10; i++) { Thread.Sleep(5); Ui.Wait(10); }
                Ui.Drain();
            }
        }

        private void Do(string key)
        {
            if (key.StartsWith(':')) Ui.Type(key[1..]); else Ui.Press(key);
        }

        public void Dispose() { Ui.Dispose(); Sandbox.Dispose(); }
    }

    [CalmDialogFact]
    public void EachToolIsThereWithoutTheListOfGroups()
    {
        using var bench = new Bench();
        bench.Start(tools: true);
        bench.Hear("alt+c", $"{Changer}variables (#) with help");
        bench.Hear("tab", "Query Log tree view (program entry point), waiting, stdlib.cd:# (5) with help");
        bench.Hear("tab", "Mock Command Parser edit blank Find out how the game would read a command, without playing it");
        bench.Hear("tab", "Executor edit blank with help");
        bench.Hear("tab", "Files list Łódź Ж.cd with help");
    }

    /// <summary>With the tools up a game isn't the story that was made, but it
    /// has the same ID, for its aliases and triggers.</summary>
    [CalmDialogFact]
    public void WhatIsPlayedIsAListOfTheSources()
    {
        using var sandbox = new IndexSandbox();
        var project = IntficTemplateTests.Write(Calm, sandbox.Path("Cave"), Calm.Templates[0], Calm.Templates[0].Source);
        var text = File.ReadAllText(project);
        File.WriteAllText(project, text.Insert(text.IndexOf('{') + 1, "\"dialogcOptions\": [\"-v\", \"-W\", \".,\"],"));
        BuildResult Build(bool debug) => new GameCompiler(sandbox.Path("data")).Build(
            new BuildRequest(project, DialogProject.Calm.Defaults with { Dialog = "gblorb" }, sandbox.Path("build")) { Debug = debug }, default);
        var story = Build(debug: false);
        Assert.Null(story.Failure);
        var list = Build(debug: true);
        Assert.Equal(".gblorb", Path.GetExtension(story.Story));
        Assert.Equal(".cdrun", Path.GetExtension(list.Story));
        Assert.Equal(StoryId.Of(story.Story!), StoryId.Of(list.Story!));
        var lines = File.ReadAllLines(list.Story!);
        Assert.Equal(["-W", ".,", "Cave.cd", "stddebug.cd", "stdlib.cd"], lines[1..].Select(Path.GetFileName));
        Assert.All(lines[3..], line => Assert.True(File.Exists(line)));
    }

    [CalmDialogFact]
    public void AValueCanBeChangedAndTheChangeUndone()
    {
        using var bench = new Bench();
        bench.Start(tools: true);
        bench.Go("alt+c");
        bench.Hear(":purse", "purse, 10");
        bench.Hear("enter", "Value edit selected 10");
        bench.Hear("tab", "Type list Automatic Automatic works out the type from the value");
        bench.Go("shift+tab", ":-25");
        bench.Hear("enter", $"{Changer}purse, -25 with help");
        bench.Go("alt+i", ":undo");
        bench.Hear("enter", "Undoing the change.");
        bench.Hear("alt+c", $"{Changer}purse, 10 with help");
        bench.Ui.Wait(600);
        // A flag is one thing or the other, with no type.
        bench.Hear(":score not", "score notifications are on, false");
        bench.Hear("enter", "Value list false");
        bench.Hear("down", "true");
        bench.Hear("tab", "Save button");
        bench.Hear("enter", $"{Changer}score notifications are on, true with help");
    }

    [CalmDialogFact]
    public void AnObjectIsInWhateverItIsInAndCanBeMoved()
    {
        using var bench = new Bench();
        bench.Start(tools: true);
        bench.Go("alt+c");
        bench.Hear(":location", "location (6)");
        bench.Hear("right", "is visited, true");
        bench.Hear("down", "player (3)");
        bench.Hear("down", "lamp (4)");
        bench.Hear("right", "has parent, #location (6)");
        bench.Hear("enter", "Value list location");
        bench.Hear(":box", "box");
        // It isn't in the location now, which was the way here. The tree
        // may have heard so by the time the dialog has closed.
        bench.HearEither("enter",
            [$"{Changer}has parent, #box (6) with help", "box (5)"],
            [$"{Changer}box (5) with help"]);
        bench.Go("alt+i", ":take lamp");
        bench.Hear("enter", "You take the brass lamp out of the box.");
    }

    [CalmDialogFact]
    public void TheLastTurnIsLoggedAndALineCanBeTried()
    {
        using var bench = new Bench();
        bench.Start(tools: true);
        bench.Go("alt+m", ":x box");
        bench.Hear("enter", "[examine #box]");
        bench.Hear("tab", "Readings tree view [examine #box]");
        bench.Go("alt+m", ":wibble");
        bench.Hear("enter", "Not understood");
        bench.Go("alt+i", ":x lamp");
        bench.Hear("enter", "Shiny.");
        bench.Go("alt+c", "tab");
        bench.Hear(":parse c", "(parse commandline [x lamp] with choices []), stdlib.cd:# (4)");
        bench.Ui.Wait(600);
        bench.Hear(":descr", $"(descr #lamp), Łódź Ж.cd:{File.ReadLines(bench.Main).ToList().FindIndex(l => l.Contains("Shiny")) + 1} (3)");
    }

    [CalmDialogFact]
    public void CodeCanBeRun()
    {
        using var bench = new Bench();
        bench.Start(tools: true);
        bench.Go("alt+e", ":(purse $X)");
        bench.Hear("enter", "(purse 10)");
        bench.Hear("tab", "Returned edit read only selected (purse 10)");
        bench.Go("alt+e", ":*($X is #in #location)");
        bench.Hear("enter", "(#player is #in #location)\n(#lamp is #in #location)\n(#box is #in #location)");
        bench.Hear("tab", "Returned edit read only multi line (#player is #in #location)");
        bench.Go("alt+e", ":(purse += 1)");
        bench.Hear("enter", "Done.");
        bench.Go(":(if) (purse 11) (then) Eleven. (endif)");
        bench.Hear("enter", "Eleven.");
        bench.Go(":(nonsense)");
        bench.Hear("enter", "Failed. Nothing defines (nonsense).");
        bench.Go("ctrl+a", ":(purse");
        bench.Hear("enter", "Nested rules are only allowed inside rule heads.");
        bench.Go("alt+i", ":undo");
        bench.Hear("enter", "Undoing the change.");
        bench.Go("alt+e", "ctrl+a", ":(purse $X)");
        bench.Hear("enter", "(purse 10)");
    }

    /// <summary>A game started without the tools is a Glulx one.</summary>
    [CalmDialogFact]
    public void ItHasToBeStartedWithTheToolsUp()
    {
        using var bench = new Bench();
        bench.Start(tools: false);
        bench.Hear("ctrl+d", "Popped up debug tools. Press F5 to start your game again with them.");
        bench.Go("alt+e", ":(purse $X)");
        bench.Hear("enter", "Press F5 to start your game with the debug tools.");
        bench.Ui.Press("f5");
        bench.Ui.UntilHeard(s => s == "An empty room.", "the game to start", timeoutMs: 30000);
        bench.Go("alt+e");
        bench.Hear("enter", "(purse 10)");
    }
}
