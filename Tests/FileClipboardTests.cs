using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.Testing;
using Srui.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The file clipboard as one with Windows' own, over a fake of
/// the latter (docs/architecture.md, section 5.10). No test touches the
/// real clipboard, which is the user's.</summary>
public sealed class FileClipboardTests : IDisposable
{
    private sealed class FakeSystem : ISystemFileClipboard
    {
        private (IReadOnlyList<string> Paths, bool Cut)? _files;
        public int ForeignCopies { get; private set; }
        public bool HasFiles => _files is not null;
        public bool IsEmpty => _files is null && !Text;
        public bool Text { get; private set; }
        public int Reads { get; private set; }
        public bool Busy { get; set; }

        public (IReadOnlyList<string> Paths, bool Cut)? Read()
        {
            Reads++;
            return Busy ? null : _files;
        }

        public void Write(IReadOnlyList<string> paths, bool cut)
        {
            _files = (paths, cut);
            Text = false;
        }

        public void Clear() => _files = null;

        public void CopyElsewhere(bool cut, params string[] paths)
        {
            Write(paths, cut);
            ForeignCopies++;
        }

        public void CopyText()
        {
            _files = null;
            Text = true;
        }
    }

    private readonly IndexSandbox _sandbox = new();
    private readonly FakeSystem _system = new();
    private readonly FileClipboard _clipboard;

    public FileClipboardTests() => _clipboard = new FileClipboard { System = _system };

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void FilesCopiedHereGoToWindows()
    {
        _clipboard.SetCut([@"C:\a.txt"]);
        var (paths, cut) = _system.Read()!.Value;
        Assert.Equal([@"C:\a.txt"], paths);
        Assert.True(cut);
        Assert.Equal([@"C:\a.txt"], _clipboard.Paths);
    }

    [Fact]
    public void FilesCopiedElsewhereReplaceOursAndAreReadOnlyWhenAskedFor()
    {
        _clipboard.SetCopy(["nas:/a.txt"]);
        _system.CopyElsewhere(cut: true, @"C:\b.txt");
        Assert.False(_clipboard.IsEmpty);
        Assert.Equal(0, _system.Reads);
        Assert.Equal([@"C:\b.txt"], _clipboard.Paths);
        Assert.True(_clipboard.Cut);
        Assert.Equal(1, _system.Reads);
    }

    [Fact]
    public void TextLeavesOurFilesAndReplacesTheirs()
    {
        _clipboard.SetCopy(["nas:/a.txt"]);
        _system.CopyText();
        Assert.Equal(["nas:/a.txt"], _clipboard.Paths);

        _system.CopyElsewhere(cut: false, @"C:\b.txt");
        Assert.Equal([@"C:\b.txt"], _clipboard.Paths);
        _system.CopyText();
        Assert.True(_clipboard.IsEmpty);
        Assert.Empty(_clipboard.Paths);
    }

    [Fact]
    public void ACutSomethingElsePastedIsGoneAndACopyIsNot()
    {
        _clipboard.SetCut([@"C:\a.txt"]);
        _system.Clear();
        Assert.True(_clipboard.IsEmpty);

        _clipboard.SetCopy([@"C:\a.txt"]);
        _system.Clear();
        Assert.False(_clipboard.IsEmpty);
    }

    [Fact]
    public void ThePanePastesACutFromElsewhereOntoARemoteAndConsumesIt()
    {
        var remote = new FakeDrive("nas");
        _sandbox.Drives.Add(remote);
        var source = _sandbox.File("song.wav", "la");
        using var ui = new TestApp();
        var pane = new DirectoryPane(ui.App, _sandbox.Index, "nas:/") { Clipboard = _clipboard };
        pane.Focus();
        ui.Drain();

        _system.CopyElsewhere(cut: true, source);
        ui.Press("ctrl+v");
        ui.Expect("Moved 1", "song.wav 1 of 1");
        Assert.True(remote.Has("song.wav"));
        Assert.False(File.Exists(source));
        Assert.False(_system.HasFiles);
        Assert.True(_clipboard.IsEmpty);
    }

    [Fact]
    public void AClipboardThatCannotBeReadIsSaid()
    {
        using var ui = new TestApp();
        var pane = new DirectoryPane(ui.App, _sandbox.Index, _sandbox.Root) { Clipboard = _clipboard };
        pane.Focus();
        ui.Drain();
        _system.CopyElsewhere(cut: false, @"C:\b.txt");
        _system.Busy = true;
        ui.Press("ctrl+v");
        ui.Expect("Couldn't read the clipboard");
    }

    // -- What Windows is handed --

    private static readonly FormatEtc FileList = new()
    {
        Format = (ushort)WindowsFileClipboard.CF_HDROP, Aspect = 1, Index = -1, Medium = 1,
    };

    [Fact]
    public void ARemoteFileIsFetchedWhenAskedForAndOnce()
    {
        var fetches = 0;
        var data = new FileDataObject(["nas:/a.txt"], cut: false, () =>
        {
            fetches++;
            return Task.FromResult<IReadOnlyList<string>>([@"C:\cache\a.txt"]);
        }, _ => { });
        Assert.Equal(0, data.QueryGetData(in FileList));
        Assert.Equal(0, fetches);
        Assert.Equal(0, data.GetData(in FileList, out var first));
        Assert.Equal(0, data.GetData(in FileList, out var second));
        System.Runtime.InteropServices.Marshal.FreeHGlobal(first.Handle);
        System.Runtime.InteropServices.Marshal.FreeHGlobal(second.Handle);
        Assert.Equal(1, fetches);
    }

    [Fact]
    public void AProgramThatAsksDuringTheFetchSharesIt()
    {
        var fetches = 0;
        var source = new TaskCompletionSource<IReadOnlyList<string>>();
        FileDataObject? data = null;
        var inner = -1;
        data = new FileDataObject(["nas:/a.txt"], cut: false, () =>
        {
            fetches++;
            return source.Task;
        }, _ =>
        {
            if (source.Task.IsCompleted)
                return;
            source.SetResult([@"C:\cache\a.txt"]);
            inner = data!.GetData(in FileList, out var medium);
            System.Runtime.InteropServices.Marshal.FreeHGlobal(medium.Handle);
        });
        Assert.Equal(0, data.GetData(in FileList, out var outer));
        System.Runtime.InteropServices.Marshal.FreeHGlobal(outer.Handle);
        Assert.Equal(0, inner);
        Assert.Equal(1, fetches);
    }

    [Fact]
    public void AFailedFetchStandsForAMomentAndIsThenTriedAgain()
    {
        var fetches = 0;
        var data = new FileDataObject(["nas:/a.txt"], cut: false, () =>
        {
            fetches++;
            return Task.FromException<IReadOnlyList<string>>(new DriveException("Not found"));
        }, _ => { });
        Assert.NotEqual(0, data.GetData(in FileList, out _));
        Assert.NotEqual(0, data.GetData(in FileList, out _));
        Assert.Equal(1, fetches);
        data.RetryAfterMs = 0;
        Assert.NotEqual(0, data.GetData(in FileList, out _));
        Assert.Equal(2, fetches);
    }

    [Fact]
    public void TheFileListIsLaidOutAsWindowsReadsIt()
    {
        var bytes = FileDataObject.DropFiles([@"C:\a", @"C:\é"]);
        Assert.Equal(20, BitConverter.ToInt32(bytes, 0));
        Assert.Equal(1, BitConverter.ToInt32(bytes, 16));
        Assert.Equal("C:\\a\0C:\\é\0\0", System.Text.Encoding.Unicode.GetString(bytes, 20, bytes.Length - 20));
    }

    // -- The fetch --

    private (Drives Drives, FakeDrive Remote) Nas()
    {
        var remote = new FakeDrive("nas");
        var drives = new Drives(cacheDirectory: _sandbox.Root + "-cache");
        drives.Add(remote);
        return (drives, remote);
    }

    [Fact]
    public void AnExportKeepsNamesAndFoldersAndLeavesLocalPathsAlone()
    {
        var (drives, remote) = Nas();
        remote.File("readme.txt", "hello");
        remote.File("albums/one.txt", "1");
        var local = _sandbox.File("here.txt");
        var paths = drives.Exports.Fetch(["nas:/readme.txt", "nas:/albums", local]);
        Assert.Equal(["readme.txt", "albums", "here.txt"], paths.Select(Path.GetFileName));
        Assert.Equal("hello", File.ReadAllText(paths[0]));
        Assert.Equal("1", File.ReadAllText(Path.Combine(paths[1], "one.txt")));
        Assert.Equal(local, paths[2]);
        Assert.Empty(drives.Exports.Poll());
    }

    [Fact]
    public void AFailedExportIsSaidOnceAndLeavesNothing()
    {
        var (drives, remote) = Nas();
        remote.File("readme.txt", "hello");
        Assert.Throws<DriveException>(() => drives.Exports.Fetch(["nas:/readme.txt", "nas:/gone.txt"]));
        Assert.Equal(["Could not download 2 items: Not found"], drives.Exports.Poll());
        Assert.Empty(Directory.GetDirectories(drives.Exports.Directory));
    }

    [Fact]
    public void TheSweepTakesWhatIsAWeekOld()
    {
        var (drives, _) = Nas();
        var old = Directory.CreateDirectory(Path.Combine(drives.Exports.Directory, "old"));
        var recent = Directory.CreateDirectory(Path.Combine(drives.Exports.Directory, "new"));
        old.CreationTimeUtc = DateTime.UtcNow.AddDays(-8);
        drives.Exports.Sweep();
        Assert.False(Directory.Exists(old.FullName));
        Assert.True(Directory.Exists(recent.FullName));
    }

    [Fact]
    public void TheShellSaysWhatALongExportIsDoing()
    {
        var (drives, remote) = Nas();
        remote.File("song.wav", "la");
        drives.Exports.AnnounceAfterMs = 0;
        using var ui = new ShellTestUi(null, drives, TestPrograms.Program("One"));
        ui.Spawn("One");
        ui.Drain();
        remote.Hold();
        // A thread of its own: the suite keeps the pool busy.
        var fetch = new Thread(() => drives.Exports.Fetch(["nas:/song.wav"]));
        fetch.Start();
        ui.UntilHeard(s => s == "Downloading song.wav to paste", "the start");
        remote.Release();
        ui.UntilHeard(s => s == "Downloaded song.wav", "the end");
        Assert.True(fetch.Join(5000));
    }
}
