using Lightspeed.Core;
using Lightspeed.Wikipedia;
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

    /// <summary>A shell wired the way the entry point wires it: a
    /// package activated anywhere opens the dialog on the active app.</summary>
    private ShellTestUi Open(PackageTrust? trust = null)
    {
        var ui = new ShellTestUi(TestPrograms.Program("Home"), TestPrograms.Program("Explorer"));
        ui.Shell.PackageOpened = (hosted, path) => ProgramInstallDialog.Push(
            hosted.App, path, _root, trust ?? TestSigning.Trust, _report);
        return ui;
    }

    /// <summary>The package's uncompressed size as the dialog says it,
    /// which depends on the assembly this test run built.</summary>
    private static string Size() =>
        ProgramInstallDialog.Size(new FileInfo(typeof(WikipediaEntry).Assembly.Location).Length);

    private string Package(string version = "1.2.3", System.Security.Cryptography.ECDsa? signer = null,
        bool unsigned = false)
    {
        var path = Path.Combine(_dir, "wick-" + version + ProgramPackage.Extension);
        TestSigning.Pack(
            path, typeof(WikipediaEntry).Assembly.Location, "wikipedia", version, "Wick",
            signer, unsigned: unsigned);
        return path;
    }

    [Fact]
    public void ActivatingAPackageOpensTheDialogWhereTheUserIsAndInstallCommits()
    {
        using var ui = Open();
        ui.Spawn("Home");
        var explorer = ui.Spawn("Explorer")!;
        ui.Expect("Explorer", "Explorer list list empty");

        ui.Shell.OpenPath(Package(), isDirectory: false);
        // No switch: the dialog is on Explorer, and the first line is
        // the program and version - no title to hear first.
        Assert.True(explorer.IsActive);
        ui.Expect("list Wick 1.2.3");

        // The facts, one per line.
        ui.Press("down");
        ui.Expect("By CalmComputers");
        ui.Press("down");
        ui.Expect("Key wikipedia");
        ui.Press("down");
        ui.Expect("1 file, " + Size());
        ui.Press("down");
        ui.Expect("Not installed yet");

        // Enter anywhere in the dialog is Install, the primary.
        ui.Press("enter");
        ui.Expect("Installed. Restart Lightspeed to use it.", "Explorer list list empty");
        Assert.True(File.Exists(Path.Combine(
            _root, "wikipedia", "1.2.3", ProgramPackage.ManifestFileName)));
        Assert.True(explorer.IsActive);
    }

    [Fact]
    public void TheDialogSaysWhatAnUpdateReplaces()
    {
        _report.Add(new ProgramRecord("Wick", ProgramSource.Installed, "wikipedia", "1.0.0", @"C:\x"));
        using var ui = Open();
        ui.Spawn("Home");

        ui.Shell.OpenPath(Package("2.0.0"), isDirectory: false);
        ui.Press("down");
        ui.Press("down");
        ui.Press("down");
        ui.Press("down");
        ui.Expect("Replaces Wick 1.0.0");
    }

    [Fact]
    public void AnUnsignedPackageOpensOnTheWarningAndEnterCancels()
    {
        var trust = TestSigning.FreshTrust();
        using var ui = Open(trust);
        ui.Spawn("Home");
        ui.Expect("Home", "Home list list empty");

        ui.Shell.OpenPath(Package(unsigned: true), isDirectory: false);
        ui.Expect("list Warning: unsigned. Nothing shows who made this");
        ui.Press("down");
        ui.Expect("It would run inside Lightspeed and could do anything your account can. "
            + "Install it only if you trust whoever gave it to you");
        ui.Press("down");
        ui.Expect("Wick 1.2.3");
        ui.Press("down");
        ui.Expect("Says it is by CalmComputers");

        ui.Press("enter");
        ui.Expect("Home list list empty");
        Assert.False(Directory.Exists(_root));
        Assert.Empty(trust.Approvals.Unsigned);
    }

    [Fact]
    public void InstallAnywayInstallsAndRemembersTheWord()
    {
        var trust = TestSigning.FreshTrust();
        using var ui = Open(trust);
        ui.Spawn("Home");
        ui.Expect("Home", "Home list list empty");

        ui.Shell.OpenPath(Package(signer: TestSigning.StrangerKey), isDirectory: false);
        ui.Expect("list Warning: not from CalmComputers, and signed by a key you have not trusted");
        ui.Press("tab");
        ui.Expect("Install anyway button");
        ui.Press("space");
        ui.Expect("Installed. Restart Lightspeed to use it.", "Home list list empty");
        Assert.Equal(new[] { "wikipedia" }, Assert.Single(trust.Approvals.Keys).Programs);

        // The next version from the same key is an ordinary install.
        ui.Shell.OpenPath(Package("2.0.0", signer: TestSigning.StrangerKey), isDirectory: false);
        ui.Expect("list Wick 2.0.0");
        ui.Press("down");
        ui.Expect("By CalmComputers");
        ui.Press("down");
        ui.Expect("Signed by a key you trusted");
    }

    [Fact]
    public void AKeyChangeOnATrustedProgramSaysSo()
    {
        var trust = TestSigning.FreshTrust();
        ProgramPackage.Install(Package(signer: TestSigning.StrangerKey), _root, trust, approved: true);
        var before = PackageTrust.KeyId(TestSigning.StrangerKey.ExportSubjectPublicKeyInfo());
        using var other = System.Security.Cryptography.ECDsa.Create(
            System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using var ui = Open(trust);
        ui.Spawn("Home");
        ui.Expect("Home", "Home list list empty");

        ui.Shell.OpenPath(Package("2.0.0", signer: other), isDirectory: false);
        ui.Expect($"list Warning: signed by a different key from the one you trusted for Wick ({before})");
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
        ui.Spawn("Home");

        ui.Shell.OpenPath(Package(), isDirectory: false);
        ui.Press("tab");
        ui.Expect("Install button");
        ui.Press("tab");
        ui.Expect("Cancel button");
        ui.Press("enter");
        ui.Expect("Home list list empty");
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public void APackageThatFailsVerificationGetsNoDialog()
    {
        using var ui = Open();
        ui.Spawn("Home");
        var junk = Path.Combine(_dir, "junk" + ProgramPackage.Extension);
        File.WriteAllText(junk, "not a zip");

        ui.Drain();
        ui.Shell.OpenPath(junk, isDirectory: false);
        ui.Expect("Could not read junk.lsi: Central Directory corrupt.");
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public void WithoutTheHookAPackageIsRoutedLikeAnyFile()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Home"));
        ui.Spawn("Home");
        ui.Drain();
        ui.Shell.OpenPath(Package(), isDirectory: false);
        ui.Expect("No program can open wick-1.2.3.lsi");
    }
}
