using Lightspeed.Core;
using Lightspeed.Files;
using Microsoft.Win32;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Lightspeed in Windows' menus, against a scratch key of the
/// user's registry rather than the classes Explorer reads: one Open
/// With entry for every claimed type, a context-menu line per program,
/// and a removal that takes everything of ours and nothing else.</summary>
public sealed class WindowsRegistrationTests : IDisposable
{
    private const string Scratch = @"Software\CalmComputers\LightspeedTests";
    private const string Exe = @"C:\Apps\Lightspeed\Lightspeed.exe";

    private readonly string _name = Guid.NewGuid().ToString("N");
    private readonly RegistryKey? _classes;

    public WindowsRegistrationTests()
    {
        if (OperatingSystem.IsWindows())
            _classes = Registry.CurrentUser.CreateSubKey($@"{Scratch}\{_name}", writable: true);
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
            return;
        _classes?.Dispose();
        using var scratch = Registry.CurrentUser.OpenSubKey(Scratch, writable: true);
        scratch?.DeleteSubKeyTree(_name, throwOnMissingSubKey: false);
    }

    private static ProgramDefinition Program(string name, params Capability[] capabilities) => new()
    {
        Name = name,
        Capabilities = capabilities,
        Build = context => _ = new ListBox(context.App, name, Array.Empty<string>()),
    };

    private static readonly ProgramDefinition Editor = Program(
        "Editor", new Capability.OpensFiles("txt", "md"), new Capability.OpensAnyFile());

    private static readonly ProgramDefinition Player = Program(
        "Media Player", new Capability.OpensFiles("mp3", "md"), new Capability.OpensFolders());

    private string? Value(string key, string name = "")
    {
        if (!OperatingSystem.IsWindows())
            return null;
        using var opened = _classes!.OpenSubKey(key);
        return opened?.GetValue(name) as string;
    }

    private bool Exists(string key)
    {
        if (!OperatingSystem.IsWindows())
            return false;
        using var opened = _classes!.OpenSubKey(key);
        return opened is not null;
    }

    [Fact]
    public void OpenWithGetsOneEntryForEveryClaimedType()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var registration = new WindowsRegistration(_classes!, Exe, notify: false);
        Assert.False(registration.IsRegistered);

        var (programs, types) = registration.Register(new[] { Editor, Player, Program("Home") });
        Assert.Equal(2, programs);
        Assert.Equal(3, types);
        Assert.True(registration.IsRegistered);

        Assert.Equal("Lightspeed", Value(WindowsRegistration.Mark));
        Assert.Equal(
            $"\"{Exe}\" \"%1\"", Value($@"{WindowsRegistration.Mark}\shell\open\command"));
        foreach (var extension in new[] { "txt", "md", "mp3" })
        {
            using var progIds = _classes!.OpenSubKey($@".{extension}\OpenWithProgids");
            Assert.Contains(WindowsRegistration.Mark, progIds!.GetValueNames());
        }
    }

    [Fact]
    public void EachProgramGetsAContextMenuLineWhereItOpensThings()
    {
        if (!OperatingSystem.IsWindows())
            return;
        new WindowsRegistration(_classes!, Exe, notify: false).Register(new[] { Editor, Player });
        var editor = WindowsRegistration.Mark + ".Editor";
        var player = WindowsRegistration.Mark + ".MediaPlayer";

        // The types each claims; a shared one gets both.
        Assert.Equal(
            "Open in Lightspeed Editor", Value($@"SystemFileAssociations\.txt\shell\{editor}"));
        Assert.Equal(
            $"\"{Exe}\" --with \"Editor\" \"%1\"",
            Value($@"SystemFileAssociations\.txt\shell\{editor}\command"));
        Assert.True(Exists($@"SystemFileAssociations\.md\shell\{editor}"));
        Assert.True(Exists($@"SystemFileAssociations\.md\shell\{player}"));
        Assert.False(Exists($@"SystemFileAssociations\.mp3\shell\{editor}"));
        Assert.Equal(
            $"\"{Exe}\" --with \"Media Player\" \"%1\"",
            Value($@"SystemFileAssociations\.mp3\shell\{player}\command"));

        // Any file, for the program that opens any; folders, for the
        // one that opens those.
        Assert.True(Exists($@"*\shell\{editor}"));
        Assert.False(Exists($@"*\shell\{player}"));
        Assert.Equal(
            $"\"{Exe}\" --with \"Media Player\" \"%V\"", Value($@"Directory\shell\{player}\command"));
        Assert.False(Exists($@"Directory\shell\{editor}"));
    }

    [Fact]
    public void RegisteringAgainClearsWhatAnOlderSetLeft()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var registration = new WindowsRegistration(_classes!, Exe, notify: false);
        registration.Register(new[] { Editor, Player });

        // The player was uninstalled.
        var (programs, types) = registration.Register(new[] { Editor });
        Assert.Equal(1, programs);
        Assert.Equal(2, types);
        Assert.False(Exists(".mp3"));
        Assert.False(Exists(@"SystemFileAssociations\.mp3"));
        Assert.False(Exists("Directory"));
        Assert.True(Exists($@"SystemFileAssociations\.txt\shell\{WindowsRegistration.Mark}.Editor"));
    }

    [Fact]
    public void RemovingTakesEverythingOfOursAndNothingElse()
    {
        if (!OperatingSystem.IsWindows())
            return;
        // What another program put there first.
        using (var theirs = _classes!.CreateSubKey(@".txt\OpenWithProgids"))
            theirs.SetValue("Other.Text", Array.Empty<byte>(), RegistryValueKind.None);
        using (var theirs = _classes.CreateSubKey(@"Directory\shell\OtherTool\command"))
            theirs.SetValue("", "other.exe \"%V\"");

        var registration = new WindowsRegistration(_classes, Exe, notify: false);
        registration.Register(new[] { Editor, Player });
        Assert.True(registration.Unregister());

        Assert.False(registration.IsRegistered);
        Assert.Equal(new[] { ".txt", "Directory" }, _classes.GetSubKeyNames().Order());
        using (var progIds = _classes.OpenSubKey(@".txt\OpenWithProgids"))
            Assert.Equal(new[] { "Other.Text" }, progIds!.GetValueNames());
        Assert.Equal(new[] { "OtherTool" }, _classes.OpenSubKey(@"Directory\shell")!.GetSubKeyNames());

        Assert.False(registration.Unregister());
    }

    [Fact]
    public void AFileWindowsHandsOverNeverGoesBackOutByTheRouter()
    {
        var opened = new List<string?>();
        var editor = new ProgramDefinition
        {
            Name = "Editor",
            Capabilities = new Capability[] { new Capability.OpensFiles("txt") },
            Build = context =>
            {
                opened.Add(context.Argument);
                _ = new ListBox(context.App, "Editor list", Array.Empty<string>());
            },
        };
        using var ui = new ShellTestUi(TestPrograms.Program("Home"), editor);
        ui.Spawn("Home");
        // The user routes text files to another program from inside
        // Lightspeed. Windows opening one "with Lightspeed" must not
        // bounce it there: were that program Windows' default, and the
        // default Lightspeed, it would never land.
        ui.Shell.Router.SetOverride("txt", new SavedOpener { Kind = OpenerKind.Executable, Exe = @"C:\other\other.exe" });
        var path = Path.Combine(Path.GetTempPath(), "notes.txt");

        ui.Shell.OpenFromOutside(new[] { path });
        Assert.Equal(new[] { path }, opened);
        Assert.Empty(ui.Opener.Calls);
    }

    [Fact]
    public void BeingTheFileManagerIsTheDefaultVerbOnFoldersAndDrives()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var registration = new WindowsRegistration(_classes!, Exe, notify: false);
        Assert.False(registration.IsFileManager);

        registration.SetFileManager(true);
        Assert.True(registration.IsFileManager);
        foreach (var name in new[] { "Directory", "Drive" })
        {
            Assert.Equal(WindowsRegistration.FileManagerVerb, Value($@"{name}\shell"));
            Assert.Equal(
                $"\"{Exe}\" \"%1\"",
                Value($@"{name}\shell\{WindowsRegistration.FileManagerVerb}\command"));
        }

        registration.SetFileManager(false);
        Assert.False(registration.IsFileManager);
        Assert.Empty(_classes!.GetSubKeyNames());
    }

    [Fact]
    public void ADefaultSomeoneElseSetIsPutBack()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using (var theirs = _classes!.CreateSubKey(@"Directory\shell"))
        {
            theirs.SetValue("", "openinother");
            using var command = theirs.CreateSubKey(@"openinother\command");
            command.SetValue("", "other.exe \"%1\"");
        }
        var registration = new WindowsRegistration(_classes, Exe, notify: false);

        registration.SetFileManager(true);
        // Turned on twice: what is remembered is still theirs, not ours.
        registration.SetFileManager(true);
        Assert.True(registration.IsFileManager);

        registration.SetFileManager(false);
        Assert.Equal("openinother", Value(@"Directory\shell"));
        Assert.False(Exists($@"Directory\shell\{WindowsRegistration.FileManagerVerb}"));
        Assert.False(Exists("Drive"));
    }

    [Fact]
    public void TheMenusAndTheFileManagerLeaveEachOtherAlone()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var registration = new WindowsRegistration(_classes!, Exe, notify: false);
        registration.SetFileManager(true);
        registration.Register(new[] { Editor, Player });

        Assert.True(registration.Unregister());
        Assert.True(registration.IsFileManager);
        Assert.True(Exists($@"Directory\shell\{WindowsRegistration.FileManagerVerb}\command"));

        registration.Register(new[] { Editor, Player });
        registration.SetFileManager(false);
        Assert.True(Exists($@"Directory\shell\{WindowsRegistration.Mark}.MediaPlayer"));
        Assert.Null(Value(@"Directory\shell"));
    }

    [Fact]
    public void AFolderWindowsHandsOverOpensInTheProgramThatOpensFolders()
    {
        var opened = new List<string?>();
        var browser = new ProgramDefinition
        {
            Name = "Explorer",
            Capabilities = new Capability[] { new Capability.OpensFolders() },
            Build = context =>
            {
                opened.Add(context.Argument);
                _ = new ListBox(context.App, "Explorer list", Array.Empty<string>());
            },
        };
        using var ui = new ShellTestUi(TestPrograms.Program("Home"), browser);
        ui.Spawn("Home");
        var folder = Path.GetTempPath();

        ui.Shell.OpenFromOutside(new[] { folder });
        Assert.Equal(new[] { folder }, opened);
        Assert.Equal(1, ui.Shell.WindowRaised);
    }
}
