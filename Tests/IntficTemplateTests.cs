using Lightspeed.Intfic;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Every template a new game can start from, compiled by the
/// real compiler and played by the real interpreter: the libraries that
/// are not the usual one, and the games with none, which read numbers
/// for themselves.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficTemplateTests
{
    /// <summary>The classes that run the real compilers, one at a time:
    /// three at once, each starting several, starved the suite's
    /// real-time tests.</summary>
    public const string Compilers = "Intfic compilers";

    private static GameTemplate Template(GameLanguage language, string name) => language.Templates.Single(t => t.Name.StartsWith(name, StringComparison.Ordinal));

    /// <summary>Run the game at a path, and play guess the number far
    /// enough to know it reads a line: nothing is below 1, or above 100.</summary>
    internal static void Guess(IndexSandbox sandbox, GameCompiler compiler, string path)
    {
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), null, _ => compiler));
        ui.Spawn("Intfic", path);
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("I'm thinking of a number"), "the game to start", timeoutMs: 30000);
        ui.Type("lots"); ui.Press("enter");
        ui.UntilHeard(s => s.Contains("That isn't a number."), "the game to refuse a word");
        ui.Type("0"); ui.Press("enter");
        ui.UntilHeard(s => s.Contains("Higher."), "the game to read a number");
        ui.Type("101"); ui.Press("enter");
        ui.UntilHeard(s => s.Contains("Lower."), "the game to read another");
    }

    /// <summary>Write a new game of a language with a project file, whose
    /// path it gives.</summary>
    internal static string Write(ListingLanguage language, string folder, GameTemplate template, string source)
    {
        var files = language.Begin(Path.GetFileName(folder), template, source);
        foreach (var file in files) language.Write(Path.Combine(folder, file.Name), file.Text);
        return Path.Combine(folder, files[^1].Name);
    }

    private static void Plays(IndexSandbox sandbox, GameCompiler compiler, string path)
    {
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), null, _ => compiler));
        ui.Spawn("Intfic", path);
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("An empty room."), "the game to start", timeoutMs: 30000);
        ui.Type("jump"); ui.Press("enter");
        ui.UntilHeard(s => s.Contains("jump", StringComparison.OrdinalIgnoreCase), "the library's answer");
    }

    [Fact]
    public void BasicInformReadsNumbersOnBothMachines()
    {
        using var sandbox = new IndexSandbox();
        var compiler = new GameCompiler(sandbox.Path("data"));
        var project = sandbox.Path("Guess.inform");
        InformProject.Write(project, Template(new Inform7Language(), "Basic Inform").Source);
        // The Z-machine's half of the routine, which the game below does not use.
        var z = new GameSettings { Glulx = false, Blorb = false, Basic = true };
        var built = compiler.Build(new BuildRequest(project, z, Path.Combine(project, "Build")), default);
        Assert.Null(built.Failure);
        Assert.Empty(built.Problems);
        InformProject.WriteSettings(project, new GameSettings { Basic = true });
        Guess(sandbox, compiler, project);
    }

    /// <summary>What a new game is with Autoindent off. Only Inform 7's
    /// and Dialog's are written another way, so they are the ones
    /// played, here and below.</summary>
    [Fact]
    public void EveryTemplateCompilesWithNoIndentation()
    {
        using var sandbox = new IndexSandbox();
        var compiler = new GameCompiler(sandbox.Path("data"));
        foreach (var language in GameLanguage.All)
            // One in another language is in that one's list too.
            foreach (var (template, i) in language.Templates.Where(t => t.Language is null).Select((t, i) => (t, i)))
            {
                Assert.DoesNotContain(template.Unindented.Split('\n'), l => l.StartsWith(' ') || l.StartsWith('\t'));
                var folder = $"{language.GetType().Name} {i}";
                var project = sandbox.Path($"{folder}\\Game{language.Extension}");
                if (language is ListingLanguage listing) project = Write(listing, sandbox.Path($"{folder}\\Game"), template, template.Unindented);
                else language.Write(project, template.Unindented);
                var settings = language.Settings(null, template.Unindented) with { Basic = template.Basic };
                if (template.Basic)
                {
                    InformProject.WriteSettings(project, settings);
                    Guess(sandbox, compiler, project);
                    continue;
                }
                var built = compiler.Build(new BuildRequest(project, settings, language.BuildFolder(project, sandbox.Path("data"))), default);
                Assert.Null(built.Failure);
                Assert.Empty(built.Problems);
                Assert.NotNull(built.Story);
            }
    }

    /// <summary>Written both ways, one on each machine.</summary>
    [Fact]
    public void DialogPlaysOnNothing()
    {
        using var sandbox = new IndexSandbox();
        var dialog = new DialogLanguage();
        var compiler = new GameCompiler(sandbox.Path("data"));
        var template = Template(dialog, "No library");
        Guess(sandbox, compiler, Write(dialog, sandbox.Path("Guess"), template, template.Source));
        var flat = Write(dialog, sandbox.Path("Flat"), template, template.Unindented);
        dialog.Write(flat, dialog.Change(flat, dialog.Read(flat), DialogProject.Dialog.Defaults with { Dialog = "z8" }));
        Guess(sandbox, compiler, flat);
    }

    /// <summary>To the end, for each of Dialog's games, both ways: the
    /// right number is a rule of its own in them.</summary>
    [Theory]
    [InlineData("Standard library, guess")]
    [InlineData("No library")]
    public void DialogsGuessTheNumberCanBeWon(string name)
    {
        using var sandbox = new IndexSandbox();
        var dialog = new DialogLanguage();
        var compiler = new GameCompiler(sandbox.Path("data"));
        var template = Template(dialog, name);
        Wins(sandbox, compiler, Write(dialog, sandbox.Path("Guess"), template, template.Source));
        var flat = Write(dialog, sandbox.Path("Flat"), template, template.Unindented);
        dialog.Write(flat, dialog.Change(flat, dialog.Read(flat), DialogProject.Dialog.Defaults with { Dialog = "z8" }));
        Wins(sandbox, compiler, flat);
    }

    /// <summary>And for CalmDialog's, which count, one in each format.</summary>
    [CalmDialogTheory]
    [InlineData("Standard library, guess")]
    [InlineData("No library")]
    public void CalmDialogsGuessTheNumberCanBeWon(string name)
    {
        using var sandbox = new IndexSandbox();
        var calm = new CalmDialogLanguage();
        var compiler = new GameCompiler(sandbox.Path("data"));
        var template = Template(calm, name);
        Wins(sandbox, compiler, Write(calm, sandbox.Path("Guess"), template, template.Source));
        var flat = Write(calm, sandbox.Path("Flat"), template, template.Unindented);
        calm.Write(flat, calm.Change(flat, calm.Read(flat), DialogProject.Calm.Defaults with { Dialog = "ulx" }));
        Wins(sandbox, compiler, flat);
    }

    private static void Wins(IndexSandbox sandbox, GameCompiler compiler, string path)
    {
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), null, _ => compiler));
        ui.Spawn("Intfic", path);
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("thinking of a number"), "the game to start", timeoutMs: 30000);
        var (low, high) = (1, 100);
        while (true)
        {
            Assert.True(low <= high, "The game's answers left no number.");
            var guess = (low + high) / 2;
            var answer = "";
            ui.Type(guess.ToString()); ui.Press("enter");
            ui.UntilHeard(s => (answer = new[] { "Higher.", "Lower.", "That's it" }.FirstOrDefault(s.Contains) ?? "") != "", $"the answer to {guess}");
            if (answer == "That's it") return;
            if (answer == "Higher.") low = guess + 1;
            else high = guess - 1;
        }
    }

    [Fact]
    public void Inform6PlaysOnPunyInformAndOnNothing()
    {
        using var sandbox = new IndexSandbox();
        var six = new Inform6Language();
        var compiler = new GameCompiler(sandbox.Path("data"));
        var puny = sandbox.Path("Puny.inf");
        six.Write(puny, Template(six, "PunyInform").Source);
        Plays(sandbox, compiler, puny);
        // Version 3 too, which it is made for.
        var three = six.Change(null, six.Read(puny), new GameSettings { Glulx = false, Blorb = false, Version = 3 });
        six.Write(puny, three);
        var built = compiler.Build(new BuildRequest(puny, six.Settings(puny, three), six.BuildFolder(puny, sandbox.Path("data"))), default);
        Assert.Null(built.Failure);
        Assert.Equal(3, File.ReadAllBytes(built.Story!)[0]);

        var none = sandbox.Path("Guess.inf");
        six.Write(none, Template(six, "No library").Source);
        Guess(sandbox, compiler, none);
    }

    [Fact]
    public void Tads3PlaysOnAdv3LiteAndOnNothing()
    {
        using var sandbox = new IndexSandbox();
        var tads = new Tads3Language();
        var compiler = new GameCompiler(sandbox.Path("data"));
        string Game(string name, GameTemplate template)
        {
            var project = sandbox.Path($"{name}\\{name}.t3m");
            tads.Write(project, TadsProject.New(name, template.File[..^2], template.Tads));
            tads.Write(sandbox.Path($"{name}\\{template.File}"), template.Source);
            return project;
        }
        Plays(sandbox, compiler, Game("Lite", Template(tads, "adv3Lite")));
        Guess(sandbox, compiler, Game("Guess", Template(tads, "No library")));
    }
}
