using Lightspeed.Core;
using Lightspeed.Intfic;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The game creator on CalmDialog, where it isn't what it is on
/// Dialog (<see cref="IntficDialogTests"/>): which files are its own, the
/// two formats, what its arithmetic does to completion, and the real
/// compiler and interpreter.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficCalmDialogTests
{
    private static readonly CalmDialogLanguage Calm = new();

    private sealed class NoStory : IStoryProcess
    {
        public bool TryRead(out StoryEvent? item) { item = null; return false; }
        public void Send(string json) { }
        public void Dispose() { }
    }

    private static ShellTestUi Ui(IndexSandbox sandbox, Func<string, IStoryProcess>? launch, IGameCompiler compiler) =>
        new(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), launch, _ => compiler));

    /// <summary>Run with the compiler and without it: in the palette and
    /// for .cd files only when it is here.</summary>
    [Fact]
    public void ItIsOfferedOnlyWhereItsCompilerIs()
    {
        var here = File.Exists(Path.Combine(DialogProject.Calm.Tools, "dialogc.exe"));
        using var sandbox = new IndexSandbox();
        var program = IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), _ => new NoStory());
        Assert.Equal(here, program.Capabilities.OfType<Capability.OpensFiles>().Single().Extensions.Contains("cd"));
        Assert.Equal(here, GameLanguage.Of("a.cd") is not null);
        using var ui = new ShellTestUi(program);
        ui.Spawn("Intfic");
        ui.Press("ctrl+shift+p"); ui.Drain(); ui.Type("IDE: CalmDialo");
        Assert.Equal(here, ui.Spoken().Any(s => s.Contains("IDE: CalmDialog")));
    }

    // ── Files ──

    [CalmDialogFact]
    public void EachLanguageHasItsOwnFiles()
    {
        Assert.Equal("CalmDialog", GameLanguage.Of("a.cd")?.Name);
        Assert.Equal("CalmDialog", GameLanguage.Of("a\\calmdialog.json")?.Name);
        Assert.Equal("Dialog", GameLanguage.Of("a.dg")?.Name);
        Assert.Equal("Dialog", GameLanguage.Of("a\\dialog.json")?.Name);
        Assert.Equal("Choose a file that ends in .cd.", Calm.Refusal("a.dg"));

        using var sandbox = new IndexSandbox();
        var project = IntficTemplateTests.Write(Calm, sandbox.Path("Cave"), Calm.Templates[0], Calm.Templates[0].Source);
        Assert.Equal(["calmdialog.json", "Cave.cd", "lib\\stddebug.cd", "lib\\stdlib.cd"], Directory.GetFiles(sandbox.Path("Cave"), "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(sandbox.Path("Cave"), f)).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(project, Calm.Locate(sandbox.Path("Cave\\lib\\stdlib.cd")));
        Assert.Equal(".gblorb", Calm.Settings(project, Calm.Read(project)).Extension);

        // For one format alone.
        File.WriteAllText(sandbox.Path("Cave\\a.ulx.cd"), "");
        var text = Calm.Add(project, Calm.Read(project), sandbox.Path("Cave\\a.ulx.cd"));
        Assert.Contains(sandbox.Path("Cave\\a.ulx.cd"), DialogProject.Calm.Build(project, text, "ulx", debug: false).Files);
        Assert.DoesNotContain(sandbox.Path("Cave\\a.ulx.cd"), DialogProject.Calm.Build(project, text, "gblorb", debug: false).Files);
    }

    [CalmDialogFact]
    public void ANewGameIsExportedAsEitherKindOfGlulx()
    {
        using var sandbox = new IndexSandbox();
        using var ui = Ui(sandbox, _ => new NoStory(), new GameCompiler(sandbox.Path("data")));
        ui.Spawn("Intfic", "ide:calmdialog");
        ui.Expect("Untitled, Intfic", "list Standard library");
        ui.Press("tab"); ui.Press("tab"); ui.Press("tab"); ui.Expect("Export as list Glulx with cover and details, .gblorb " + Calm.FormatDescription);
        ui.Press("down"); ui.Expect("Glulx, .ulx");
        ui.Press("enter"); ui.Expect("Untitled.cd edit multi line (story title)\tUntitled with help");
    }

    /// <summary>A blorb needs an IFID, which a few lines to try something
    /// out don't have.</summary>
    [CalmDialogFact]
    public void ALooseSourceWithNoIfidRuns()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("sum.cd");
        File.WriteAllText(path, "(program entry point)\n\t($X = (2 + 3) * -4)\n\tIt is $X. (get input $)\n");
        using var ui = Ui(sandbox, null, new GameCompiler(sandbox.Path("data")));
        ui.Spawn("Intfic", path);
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("It is -20."), "the answer", timeoutMs: 30000);
        File.WriteAllText(path, "(story ifid) 00000000-0000-0000-0000-000000000000\n(program entry point)\n\tHi.\n");
        Assert.Equal(".gblorb", Calm.Settings(null, Calm.Around(null, path)[^1].Text).Extension);
    }

    // ── Completion ──

    private static GameText Library => new("stdlib.cd", null,
        File.ReadAllText(Path.Combine(DialogProject.Calm.Tools, DialogProject.Calm.Library)));

    private static CompletionRequest Request(string marked)
    {
        var at = marked.IndexOf('|');
        return new([new("game.cd", null, marked.Remove(at, 1)), Library], 0, at, null, null);
    }

    [CalmDialogFact]
    public void WhatIsChangedIsAPredicateAndTheSumIsNot()
    {
        var names = Calm.Completer.Complete(Request("(foo)\n\t(now) (purse += 5)\n\t(now) (#box weighs $ -= $W * 2)\n\t(|")).Select(i => $"{i.Name}, {i.Value}").ToList();
        Assert.Contains("(purse $), (purse $), predicate", names);
        Assert.Contains("($ weighs $), ($ weighs $), predicate", names);
        Assert.DoesNotContain(names, n => n.Contains("+=") || n.Contains("-="));
        Assert.Contains("($A >= $B), ($A >= $B), intrinsic", names);
        Assert.Contains("($A = $B), ($A = $B), intrinsic", names);
        Assert.DoesNotContain(new DialogLanguage().Completer.Complete(Request("(foo)\n\t(|")), i => i.Name == "($A >= $B)");
    }

    [CalmDialogTheory]
    [InlineData("\t($Y = ($X + 1) * |2)", "($A = $B), intrinsic\nNow at: $B")]
    [InlineData("\t($Y = ($X |+ 1) * 2)", "($A = $B), intrinsic\nNow at: $B")]
    [InlineData("\t($Y - $|X >= 9)", "($A >= $B), intrinsic\nNow at: $A")]
    [InlineData("\t(now) (purse $ += |5)", "(purse $Coins), predicate\nWhat is in it.")]
    [InlineData("\t(purse += |5)", "(purse $Coins), predicate\nWhat is in it.")]
    [InlineData("\t(pur|se *= 2)", "(purse $Coins), predicate\nWhat is in it.")]
    public void F1IsAboutTheWholeCalculation(string marked, string said) =>
        Assert.Equal(said, Calm.Completer.Explain(Request("%% What is in it.\n(global variable (purse $Coins))\n\n(foo)\n" + marked)));

    // ── The real ones ──

    /// <summary>A picture one pixel across.</summary>
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    /// <summary>In a folder whose name is not in the system's code page:
    /// an error and its line, both exports, and a game played with its
    /// score, an undo, and a save.</summary>
    [CalmDialogFact]
    public void TheRealCompilerAndInterpreterMakeAGameAndPlayIt()
    {
        using var sandbox = new IndexSandbox();
        var compiler = new GameCompiler(sandbox.Path("data"));
        var folder = sandbox.Path("Łódź Ж (2)");
        var source = Calm.Templates[0].Source + "\n(global variable (purse 10))\n\n#lamp\n(name *)\tbrass lamp\n(item *)\n(* is #in #location)\n"
            + "(descr *)\n\t(purse -= 4 * 5)\n\t(purse $P)\n\tCafé — Ж. You have $P coins.\n";
        var project = IntficTemplateTests.Write(Calm, folder, Calm.Templates[0], source);
        var main = Path.Combine(folder, Path.GetFileName(folder) + ".cd");
        BuildResult Build(string format, string? export = null) =>
            compiler.Build(new BuildRequest(project, DialogProject.Calm.Defaults with { Dialog = format }, Calm.BuildFolder(project, sandbox.Path("data")), export), default);

        Calm.Write(main, source + "(descr *)\t(if) (x)\n");
        var bad = Build("gblorb");
        Assert.Null(bad.Story);
        Assert.Equal((source.Count(c => c == '\n') + 1, main), (Assert.Single(bad.Problems).Line, bad.Problems[0].File));
        Calm.Write(main, source);

        File.WriteAllBytes(Path.Combine(folder, "cover.png"), Convert.FromBase64String(Png));
        var id = source.Split('\n').First(l => l.StartsWith("(story ifid)")).Split('\t')[1];
        foreach (var (format, magic) in new[] { ("gblorb", "FORM"), ("ulx", "Glul") })
        {
            var target = sandbox.Path("Cave." + format);
            var built = Build(format, target);
            Assert.Null(built.Failure);
            Assert.Empty(built.Problems);
            Assert.Equal(target, built.Story);
            Assert.Equal(id, StoryId.Of(target));
            var bytes = File.ReadAllBytes(target);
            Assert.Equal(magic, System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
            Assert.Equal(format == "gblorb", bytes.AsSpan().IndexOf(Convert.FromBase64String(Png)) > 0);
        }
        // Nothing of a build's is left among the author's files.
        Assert.Equal(["calmdialog.json", "cover.png", "lib", Path.GetFileName(main)], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        using var ui = Ui(sandbox, null, compiler);
        ui.Spawn("Intfic", project);
        ui.Press("f5");
        ui.UntilHeard(s => s == "An empty room.", "the game to start", timeoutMs: 30000);
        void Say(string command, string answer)
        {
            ui.Type(command); ui.Press("enter");
            ui.UntilHeard(s => s.Contains(answer), answer);
        }
        ui.Press("ctrl+i");
        ui.Expect("Example Location");
        Say("x lamp", "Café — Ж. You have -10 coins.");
        Say("x lamp", "You have -30 coins.");
        Say("undo", "Undoing the last turn");
        Say("x lamp", "You have -30 coins.");
        // The debugging extension's.
        Say("allrooms", "All rooms:");
        var save = sandbox.Path("sävé ж");
        ui.Type("save"); ui.Press("enter");
        ui.UntilHeard(s => s.StartsWith("File name") || s.Contains("list"), "the file dialog");
        ui.Press("tab"); ui.Type(save); ui.Press("enter");
        ui.UntilHeard(s => s == "Game state saved successfully.", "the save");
        Assert.True(File.Exists(save + ".glksave"));
    }
}
