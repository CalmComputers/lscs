using Lightspeed.Core;
using Srui.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The rclone host and drive against a real rclone - the one
/// in the Lightspeed profile, or one on the PATH - over an alias
/// remote onto a temp folder, so the whole rc protocol is exercised
/// with no server. Every test returns at once on a machine with no
/// rclone; the suite stays green there and says nothing.</summary>
public sealed class RcloneTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "lightspeed-rclone-" + Guid.NewGuid().ToString("N"));
    private readonly string _data;
    private readonly RcloneHost _host;
    private readonly Drives _drives;
    private readonly RemoteDriveSettings _row = new() { Name = "tt", Provider = "alias", TimeoutMs = 20000 };

    public RcloneTests()
    {
        _data = Path.Combine(_root, "data");
        Directory.CreateDirectory(Path.Combine(_data, "sub"));
        File.WriteAllText(Path.Combine(_data, "a.txt"), "hello");
        File.WriteAllText(Path.Combine(_data, "sub", "b.txt"), "inner");
        var profile = Path.Combine(_root, "profile");
        Directory.CreateDirectory(profile);
        var installed = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Lightspeed", "rclone", "rclone.exe");
        _host = new RcloneHost(profile, File.Exists(installed) ? installed : null);
        _drives = new Drives(new DriveSettings(), Path.Combine(_root, "cache"), _host);
    }

    private static bool Available(RcloneHost host) => host.IsAvailable;

    private bool Ready()
    {
        if (!Available(_host))
            return false;
        _drives.AddRclone(_row, new Dictionary<string, string> { ["remote"] = _data });
        return true;
    }

    public void Dispose()
    {
        _host.Dispose();
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void TheHostStartsWithAnEncryptedConfigAndListsProviders()
    {
        if (!Available(_host))
            return;
        _host.Start();
        Assert.True(_host.IsRunning);
        Assert.StartsWith("# Encrypted rclone configuration File", File.ReadAllText(_host.ConfigPath));
        var providers = _host.Providers();
        var sftp = Assert.Single(providers, p => p.Name == "sftp");
        var host = Assert.Single(sftp.Options, o => o.Name == "host");
        Assert.True(host.Required);
        Assert.Equal("SSH host to connect to", host.Title);
        Assert.True(sftp.Options.Single(o => o.Name == "pass").IsPassword);
    }

    [Fact]
    public void ListStatAndTheMetadataCallsRoundTrip()
    {
        if (!Ready())
            return;
        Assert.Equal(new[] { "a.txt", "sub" }, _drives.List("tt:/").Select(e => e.Name).OrderBy(n => n));
        var a = _drives.Stat("tt:/a.txt")!;
        Assert.False(a.IsDirectory);
        Assert.Equal(5, a.Size);
        Assert.NotNull(a.Modified);
        Assert.True(_drives.IsDirectory("tt:/sub"));
        Assert.Null(_drives.Stat("tt:/missing"));
        Assert.Equal("Not found", Assert.Throws<DriveException>(() => _drives.List("tt:/missing")).Message);

        _drives.CreateDirectory("tt:/made");
        Assert.True(Directory.Exists(Path.Combine(_data, "made")));
        _drives.Rename("tt:/a.txt", "tt:/made/a.txt");
        Assert.True(File.Exists(Path.Combine(_data, "made", "a.txt")));
        _drives.Rename("tt:/made", "tt:/moved");
        Assert.True(File.Exists(Path.Combine(_data, "moved", "a.txt")));
        _drives.Delete("tt:/moved");
        Assert.False(Directory.Exists(Path.Combine(_data, "moved")));
        _drives.Delete("tt:/sub/b.txt");
        Assert.False(File.Exists(Path.Combine(_data, "sub", "b.txt")));
    }

    [Fact]
    public void ReadWriteDownloadUploadAndCopyGoThroughTheDrive()
    {
        if (!Ready())
            return;
        var drive = _drives.Of("tt:/");
        var none = CancellationToken.None;
        Assert.Equal("hello", System.Text.Encoding.UTF8.GetString(drive.Read("tt:/a.txt", null, none)));

        drive.Write("tt:/sub/new.txt", System.Text.Encoding.UTF8.GetBytes("written"), none);
        Assert.Equal("written", File.ReadAllText(Path.Combine(_data, "sub", "new.txt")));
        // Over an existing file, through the temporary name.
        drive.Write("tt:/a.txt", System.Text.Encoding.UTF8.GetBytes("replaced"), none);
        Assert.Equal("replaced", File.ReadAllText(Path.Combine(_data, "a.txt")));
        Assert.Empty(Directory.GetFiles(_data, "*.lspart"));

        var local = Path.Combine(_root, "fetched.txt");
        drive.Download("tt:/sub/b.txt", local, null, none);
        Assert.Equal("inner", File.ReadAllText(local));

        var source = Path.Combine(_root, "up.txt");
        File.WriteAllText(source, "up");
        drive.Upload(source, "tt:/sub/up.txt", null, none);
        Assert.Equal("up", File.ReadAllText(Path.Combine(_data, "sub", "up.txt")));

        drive.CopyFile("tt:/sub/up.txt", "tt:/copy.txt", none);
        Assert.Equal("up", File.ReadAllText(Path.Combine(_data, "copy.txt")));
    }

    [Fact]
    public void TheTransfersDeliverAndTheCacheHoldsAFetchedFile()
    {
        if (!Ready())
            return;
        using var ui = new TestApp();
        Outcome<byte[]>? read = null;
        _drives.For(ui.App).Read("tt:/a.txt", o => read = o);
        ui.Until(() => read is not null, "the read to land", timeoutMs: 20000);
        Assert.Equal("hello", System.Text.Encoding.UTF8.GetString(read!.Value));

        Outcome<string>? fetched = null;
        _drives.For(ui.App).Materialize("tt:/sub/b.txt", o => fetched = o);
        ui.Until(() => fetched is not null, "the fetch to land", timeoutMs: 20000);
        Assert.True(fetched!.Completed, fetched.Message);
        Assert.StartsWith(_drives.CacheDirectory, fetched.Value);
        Assert.Equal("inner", File.ReadAllText(fetched.Value));
    }

    [Fact]
    public void RemovingARemoteDropsItFromTheConfigAndTheRegistry()
    {
        if (!Ready())
            return;
        Assert.Contains("tt", _host.RemoteNames());
        Assert.True(_drives.RemoveRemote("tt"));
        Assert.DoesNotContain("tt", _host.RemoteNames());
        Assert.DoesNotContain(_drives.All, d => d.Name == "tt");
        Assert.Equal("No drive named tt", Assert.Throws<DriveException>(() => _drives.List("tt:/")).Message);
    }
}
