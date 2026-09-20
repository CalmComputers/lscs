using Lightspeed.Core;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Remote files out with external programs (the repository
/// CLAUDE.md, section 5.9): the checked-out copy under the file's own
/// name, and the ticket that sends its saves back.</summary>
public sealed class DriveTicketsTests : IDisposable
{
    private const string Remote = "nas:/docs/report.pdf";

    private readonly IndexSandbox _sandbox = new();
    private readonly FakeDrive _remote = new("nas");
    private readonly ShellTestUi _ui;

    public DriveTicketsTests()
    {
        _sandbox.Drives.LocalDrivesForTest = () => new[] { new LocalDrive("C", "Windows") };
        _sandbox.Drives.Add(_remote);
        _sandbox.Drives.Tickets.PollIntervalMs = 0;
        _remote.File("docs/report.pdf", "one");
        _ui = new ShellTestUi(null, _sandbox.Drives, TestPrograms.Program("Editor"));
        _ui.Shell.Router.SetOverride("pdf",
            new SavedOpener { Kind = OpenerKind.External, Exe = @"C:\reader.exe" });
        _ui.Spawn("Editor"); // something to be active
        _ui.Drain();
    }

    public void Dispose()
    {
        _ui.Dispose();
        _sandbox.Dispose();
    }

    private DriveTickets Tickets => _sandbox.Drives.Tickets;
    private string Local => Tickets.LocalPathFor(Remote);

    private string? OnServer =>
        _remote.Contents("docs/report.pdf") is { } bytes ? System.Text.Encoding.UTF8.GetString(bytes) : null;

    [Fact]
    public void AnExternalProgramIsHandedACopyUnderTheFilesOwnName()
    {
        Assert.True(_ui.Shell.OpenPath(Remote, isDirectory: false));

        Assert.Equal("report.pdf", Path.GetFileName(Local));
        Assert.StartsWith(Tickets.Directory, Local);
        Assert.Equal("one", File.ReadAllText(Local));
        Assert.Equal(new[] { $@"exe:C:\reader.exe:{Local}" }, _ui.Opener.Calls);
        Assert.Equal(Remote, Assert.Single(Tickets.All).Remote);
        // Same name, another folder: another copy.
        Assert.NotEqual(Local, Tickets.LocalPathFor("nas:/other/report.pdf"));
    }

    [Fact]
    public void TheOpenWithChoosersPickFetchesARemoteFileToo()
    {
        // OpenVia is what the chooser dispatches through.
        _ui.Shell.OpenVia(new OpenRoute.External(@"C:\other.exe"), Remote, isDir: false);

        Assert.Equal(new[] { $@"exe:C:\other.exe:{Local}" }, _ui.Opener.Calls);
    }

    [Fact]
    public void EverySaveGoesBackUpAndIsSaid()
    {
        _ui.Shell.OpenPath(Remote, isDirectory: false);

        File.WriteAllText(Local, "two, saved");
        _ui.UntilHeard(u => u == "Uploaded report.pdf to nas", "the first save to go up");
        Assert.Equal("two, saved", OnServer);

        // The ticket is for the file, not for one save of it.
        File.WriteAllText(Local, "three, saved again");
        _ui.UntilHeard(u => u == "Uploaded report.pdf to nas", "the second save to go up");
        Assert.Equal("three, saved again", OnServer);
    }

    [Fact]
    public void AnUntouchedCopyUploadsNothingAndIsNotFetchedTwice()
    {
        _ui.Shell.OpenPath(Remote, isDirectory: false);
        _ui.Shell.OpenPath(Remote, isDirectory: false);
        _ui.Wait(50);
        _ui.Wait(50);

        Assert.Single(_remote.Calls, c => c.StartsWith("download:"));
        Assert.DoesNotContain(_remote.Calls, c => c.StartsWith("upload:"));
    }

    [Fact]
    public void ACopyWithASaveStillToSendIsNotFetchedOverOnReopening()
    {
        _ui.Shell.OpenPath(Remote, isDirectory: false);
        // No tick between the save and the reopen, so nothing has
        // gone up yet.
        File.WriteAllText(Local, "mine, unsent");
        _remote.File("docs/report.pdf", "theirs, newer");
        _ui.Shell.OpenPath(Remote, isDirectory: false);

        Assert.Equal("mine, unsent", File.ReadAllText(Local));
    }

    [Fact]
    public void AFileChangedOnTheServerMeanwhileIsAQuestionNotAnOverwrite()
    {
        _ui.Shell.OpenPath(Remote, isDirectory: false);
        _remote.File("docs/report.pdf", "theirs, and longer");

        File.WriteAllText(Local, "mine");
        _ui.UntilHeard(u => u.StartsWith("report.pdf changed on nas after you opened it."),
            "the conflict question");
        Assert.Equal("theirs, and longer", OnServer);

        _ui.Press("alt+y");
        _ui.UntilHeard(u => u == "Uploaded report.pdf to nas", "the forced upload");
        Assert.Equal("mine", OnServer);
    }

    [Fact]
    public void NoToTheQuestionLeavesTheServersFileAndStopsAsking()
    {
        _ui.Shell.OpenPath(Remote, isDirectory: false);
        _remote.File("docs/report.pdf", "theirs, and longer");
        File.WriteAllText(Local, "mine");
        _ui.UntilHeard(u => u.StartsWith("report.pdf changed on nas"), "the conflict question");

        _ui.Press("alt+n");
        _ui.Wait(50);
        _ui.Wait(50);
        _ui.Wait(50);

        Assert.Equal("theirs, and longer", OnServer);
        Assert.False(_ui.Shell.Active!.App.HasOpenDialog);
    }

    [Fact]
    public void AFailedUploadIsSaidOnceAndTheTicketSurvivesARestart()
    {
        _ui.Shell.OpenPath(Remote, isDirectory: false);
        _sandbox.Drives.RemoveRemote("nas");
        File.WriteAllText(Local, "saved while the drive was gone");
        _ui.UntilHeard(u => u.StartsWith("Could not upload report.pdf to nas:"), "the failure");

        // The document is on disk: another registry over the same
        // cache finds the ticket and its unsent save.
        var again = new Drives(new DriveSettings(), _sandbox.Drives.CacheDirectory);
        var ticket = Assert.Single(again.Tickets.All);
        Assert.Equal(Remote, ticket.Remote);
        Assert.NotEqual(new FileInfo(Local).Length, ticket.Length);
    }
}
