using Lightspeed.Core;
using Lightspeed.Wikipedia;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The install dialog: opened where the user is when a
/// package is activated, one fact per line, Install or Cancel, and the
/// outcome spoken.</summary>
public sealed class ProgramInstallDialogTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));

    private readonly string _root;
    private readonly ProgramReport _report = new();

    public ProgramInstallDialogTests()
    {
        _root = Path.Combine(_dir, "programs");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static ProgramDefinition Dummy(string name) => new()
    {
        Name = name,
        Build = context => _ = new ListBox(context.App, name + " list", Array.Empty<string>()),
    };

    /// <summary>A shell wired the way the entry point wires it: a
    /// package activated anywhere opens the dialog on the active app.</summary>
    private ShellTestUi Open()
    {
        var ui = new ShellTestUi(Dummy("Home"), Dummy("Explorer"));
        ui.Shell.PackageOpened = (hosted, path) => ProgramInstallDialog.Push(
            hosted.App, path, _root, TestSigning.Trust, _report);
        return ui;
    }

    private string Package(string version = "1.2.3")
    {
        var path = Path.Combine(_dir, "wick-" + version + ProgramPackage.Extension);
        TestSigning.Pack(
            path, typeof(WikipediaEntry).Assembly.Location, "wikipedia", version, "Wick");
        return path;
    }

    [Fact]
    public void ActivatingAPackageOpensTheDialogWhereTheUserIsAndInstallCommits()
    {
        using var ui = Open();
        ui.Shell.Spawn("Home");
        var explorer = ui.Shell.Spawn("Explorer")!;
        ui.Drain();

        ui.Shell.OpenPath(Package(), isDirectory: false);
        var opened = ui.Spoken();
        // No switch: the dialog is on Explorer, and the first line is
        // the program and version - no title to hear first.
        Assert.True(explorer.IsActive);
        Assert.Contains(opened, s => s.Contains("Wick 1.2.3"));
        Assert.DoesNotContain(opened, s => s.Contains("Install a program"));

        // The facts, one per line.
        Assert.True(ui.Input(InputKind.MoveDown));
        Assert.Contains(ui.Spoken(), s => s.Contains("By CalmComputers"));
        Assert.True(ui.Input(InputKind.MoveDown));
        Assert.Contains(ui.Spoken(), s => s.Contains("Key wikipedia"));
        Assert.True(ui.Input(InputKind.MoveDown));
        Assert.Contains(ui.Spoken(), s => s.Contains("1 file, ") && s.Contains(" KB"));
        Assert.True(ui.Input(InputKind.MoveDown));
        Assert.Contains(ui.Spoken(), s => s.Contains("Not installed yet"));

        // Enter anywhere in the dialog is Install, the primary.
        Assert.True(ui.Input(InputKind.Activate));
        Assert.Contains(ui.Spoken(),
            s => s.Contains("Installed Wick 1.2.3. Restart Lightspeed to use it."));
        Assert.True(File.Exists(Path.Combine(
            _root, "wikipedia", "1.2.3", ProgramPackage.ManifestFileName)));
        Assert.True(explorer.IsActive);
    }

    [Fact]
    public void TheDialogSaysWhatAnUpdateReplaces()
    {
        _report.Add(new ProgramRecord("Wick", ProgramSource.Installed, "wikipedia", "1.0.0", @"C:\x"));
        using var ui = Open();
        ui.Shell.Spawn("Home");
        ui.Drain();

        ui.Shell.OpenPath(Package("2.0.0"), isDirectory: false);
        ui.Drain();
        for (var i = 0; i < 4; i++)
            ui.Input(InputKind.MoveDown);
        Assert.Contains(ui.Spoken(), s => s.Contains("Replaces Wick 1.0.0"));
    }

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(900, "900 bytes")]
    [InlineData(28_160, "28 KB")]
    [InlineData(1_500_000, "1.4 MB")]
    [InlineData(40_000_000, "38.1 MB")]
    public void SizesAreSpokenAtAHumanPrecision(long bytes, string spoken) =>
        Assert.Equal(spoken, ProgramInstallDialog.Size(bytes));

    [Fact]
    public void CancelInstallsNothing()
    {
        using var ui = Open();
        ui.Shell.Spawn("Home");
        ui.Drain();

        ui.Shell.OpenPath(Package(), isDirectory: false);
        ui.Drain();
        Assert.True(ui.Input(InputKind.NavigateNext)); // Install
        Assert.True(ui.Input(InputKind.NavigateNext)); // Cancel
        Assert.True(ui.Input(InputKind.Activate));
        ui.Drain();
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public void APackageThatFailsVerificationGetsNoDialog()
    {
        using var ui = Open();
        ui.Shell.Spawn("Home");
        ui.Drain();
        var junk = Path.Combine(_dir, "junk" + ProgramPackage.Extension);
        File.WriteAllText(junk, "not a zip");

        ui.Shell.OpenPath(junk, isDirectory: false);
        var spoken = ui.Spoken();
        Assert.Contains(spoken, s => s.Contains("Could not read junk.lsi"));
        Assert.DoesNotContain(spoken, s => s.Contains("Install a program"));
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public void WithoutTheHookAPackageIsRoutedLikeAnyFile()
    {
        using var ui = new ShellTestUi(Dummy("Home"));
        ui.Shell.Spawn("Home");
        ui.Drain();
        ui.Shell.OpenPath(Package(), isDirectory: false);
        Assert.Contains(ui.Spoken(), s => s.Contains("No program can open wick-1.2.3.lsi"));
    }
}
