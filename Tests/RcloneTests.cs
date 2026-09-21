using Lightspeed.Core;
using Srui.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>One rclone for the whole class: starting rcd is the
/// expensive part, and five at once starve the suite's real-time
/// tests. The profile and its encrypted config are the fixture's; each
/// test adds an alias remote of its own onto its own folder.</summary>
public sealed class RcloneFixture : IDisposable
{
    public string Root { get; } = Path.Combine(
        Path.GetTempPath(), "lightspeed-rclone-" + Guid.NewGuid().ToString("N"));

    public RcloneHost Host { get; }
    public Drives Drives { get; }

    public RcloneFixture()
    {
        var profile = Path.Combine(Root, "profile");
        Directory.CreateDirectory(profile);
        var installed = Path.Combine(Profile.User.Rclone, "rclone.exe");
        Host = new RcloneHost(profile, File.Exists(installed) ? installed : null);
        Drives = new Drives(new DriveSettings(), Path.Combine(Root, "cache"), Host);
    }

    public bool Available => Host.IsAvailable;

    public void Dispose()
    {
        Host.Dispose();
        if (Directory.Exists(Root))
            Directory.Delete(Root, recursive: true);
    }
}

/// <summary>The rclone host and drive against a real rclone - the one
/// in the Lightspeed profile, or one on the PATH - over an alias
/// remote onto a temp folder, so the whole rc protocol is exercised
/// with no server. Every test returns at once on a machine with no
/// rclone; the suite stays green there and says nothing.</summary>
public sealed class RcloneTests : IClassFixture<RcloneFixture>, IDisposable
{
    private readonly RcloneFixture _fixture;
    private readonly string _name = "t" + Guid.NewGuid().ToString("N")[..6];
    private readonly string _data;

    public RcloneTests(RcloneFixture fixture)
    {
        _fixture = fixture;
        _data = Path.Combine(fixture.Root, _name);
        Directory.CreateDirectory(Path.Combine(_data, "sub"));
        File.WriteAllText(Path.Combine(_data, "a.txt"), "hello");
        File.WriteAllText(Path.Combine(_data, "sub", "b.txt"), "inner");
    }

    private Drives Drives => _fixture.Drives;
    private string R(string relative) => _name + ":/" + relative;

    /// <summary>False, and nothing else, without an rclone.</summary>
    private bool Ready()
    {
        if (!_fixture.Available)
            return false;
        Drives.AddRclone(new RemoteDriveSettings { Name = _name, Provider = "alias", TimeoutMs = 20000 },
            new Dictionary<string, string> { ["remote"] = _data });
        return true;
    }

    public void Dispose() => Drives.RemoveRemote(_name);

    [Fact]
    public void TheHostStartsWithAnEncryptedConfigAndListsProviders()
    {
        if (!_fixture.Available)
            return;
        _fixture.Host.Start();
        Assert.True(_fixture.Host.IsRunning);
        Assert.StartsWith("# Encrypted rclone configuration File", File.ReadAllText(_fixture.Host.ConfigPath));
        var providers = _fixture.Host.Providers();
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
        Assert.Equal(new[] { "a.txt", "sub" }, Drives.List(R("")).Select(e => e.Name).OrderBy(n => n));
        var a = Drives.Stat(R("a.txt"))!;
        Assert.False(a.IsDirectory);
        Assert.Equal(5, a.Size);
        Assert.NotNull(a.Modified);
        Assert.True(Drives.IsDirectory(R("sub")));
        Assert.Null(Drives.Stat(R("missing")));
        Assert.Equal("Not found", Assert.Throws<DriveException>(() => Drives.List(R("missing"))).Message);

        Drives.CreateDirectory(R("made"));
        Assert.True(Directory.Exists(Path.Combine(_data, "made")));
        Drives.Rename(R("a.txt"), R("made/a.txt"));
        Assert.True(File.Exists(Path.Combine(_data, "made", "a.txt")));
        Drives.Rename(R("made"), R("moved"));
        Assert.True(File.Exists(Path.Combine(_data, "moved", "a.txt")));
        Drives.Delete(R("moved"));
        Assert.False(Directory.Exists(Path.Combine(_data, "moved")));
        Drives.Delete(R("sub/b.txt"));
        Assert.False(File.Exists(Path.Combine(_data, "sub", "b.txt")));
    }

    [Fact]
    public void ReadWriteDownloadUploadAndCopyGoThroughTheDrive()
    {
        if (!Ready())
            return;
        var drive = Drives.Of(R(""));
        var none = CancellationToken.None;
        Assert.Equal("hello", System.Text.Encoding.UTF8.GetString(drive.Read(R("a.txt"), null, none)));

        drive.Write(R("sub/new.txt"), System.Text.Encoding.UTF8.GetBytes("written"), none);
        Assert.Equal("written", File.ReadAllText(Path.Combine(_data, "sub", "new.txt")));
        // Over an existing file, through the temporary name.
        drive.Write(R("a.txt"), System.Text.Encoding.UTF8.GetBytes("replaced"), none);
        Assert.Equal("replaced", File.ReadAllText(Path.Combine(_data, "a.txt")));
        Assert.Empty(Directory.GetFiles(_data, "*.lspart"));

        var local = Path.Combine(_data, "fetched.txt");
        drive.Download(R("sub/b.txt"), local, null, none);
        Assert.Equal("inner", File.ReadAllText(local));

        var source = Path.Combine(_data, "up.txt");
        File.WriteAllText(source, "up");
        drive.Upload(source, R("sub/up.txt"), null, none);
        Assert.Equal("up", File.ReadAllText(Path.Combine(_data, "sub", "up.txt")));

        drive.CopyFile(R("sub/up.txt"), R("copy.txt"), none);
        Assert.Equal("up", File.ReadAllText(Path.Combine(_data, "copy.txt")));
    }

    [Fact]
    public void TheTransfersDeliverAndTheCacheHoldsAFetchedFile()
    {
        if (!Ready())
            return;
        using var ui = new TestApp();
        Outcome<byte[]>? read = null;
        Drives.For(ui.App).Read(R("a.txt"), o => read = o);
        ui.Until(() => read is not null, "the read to land", timeoutMs: 20000);
        Assert.Equal("hello", System.Text.Encoding.UTF8.GetString(read!.Value));

        Outcome<string>? fetched = null;
        Drives.For(ui.App).Materialize(R("sub/b.txt"), o => fetched = o);
        ui.Until(() => fetched is not null, "the fetch to land", timeoutMs: 20000);
        Assert.True(fetched!.Completed, fetched.Message);
        Assert.StartsWith(Drives.CacheDirectory, fetched.Value);
        Assert.Equal("inner", File.ReadAllText(fetched.Value));
    }

    [Fact]
    public void ARemotesParametersCanBeReadBackAndUpdated()
    {
        if (!Ready())
            return;
        var before = _fixture.Host.GetRemote(_name);
        Assert.Equal("alias", before["type"]);
        Assert.Equal(_data, before["remote"]);

        var elsewhere = Path.Combine(_data, "sub");
        _fixture.Host.UpdateRemote(_name, new Dictionary<string, string> { ["remote"] = elsewhere });
        Assert.Equal(elsewhere, _fixture.Host.GetRemote(_name)["remote"]);
        // The drive now lists the subfolder as its root.
        Assert.Equal(new[] { "b.txt" }, Drives.List(R("")).Select(e => e.Name));
    }

    /// <summary>No browser opens here: the login question is answered
    /// no, which leads to rclone's paste-a-token question instead.
    /// Dropbox, because its first question is the login: Google Drive's
    /// is, from rclone 1.75, a warning that the shared client id is
    /// being retired, which is rclone's to word and not ours to test.</summary>
    [Fact]
    public void AnOAuthBackendAsksItsQuestionsAndAnAbandonedOneLeavesNothing()
    {
        if (!_fixture.Available)
            return;
        var host = _fixture.Host;
        var row = new RemoteDriveSettings { Name = _name, Provider = "dropbox" };
        var login = Drives.BeginRclone(row, new Dictionary<string, string>())!;
        Assert.Equal(RcloneQuestion.BrowserLogin, login.Option.Name);
        Assert.Equal("bool", login.Option.Type);
        Assert.Contains(_name, host.RemoteNames());
        Assert.DoesNotContain(Drives.All, d => d.Name == _name);

        var token = host.AnswerRemote(_name, login, "false", CancellationToken.None)!;
        Assert.Equal("config_token", token.Option.Name);
        Assert.True(token.Option.Required);
        Assert.Equal("", token.Error);
        // A refused answer is the same question again, with the reason.
        var again = host.AnswerRemote(_name, token, "junk", CancellationToken.None)!;
        Assert.Equal(token.State, again.State);
        Assert.NotEqual("", again.Error);

        Drives.AbandonRclone(_name);
        Assert.DoesNotContain(_name, host.RemoteNames());

        // The one-call add refuses a backend with questions, and keeps nothing.
        Assert.Throws<DriveException>(() => Drives.AddRclone(row, new Dictionary<string, string>()));
        Assert.DoesNotContain(_name, host.RemoteNames());
        Assert.DoesNotContain(Drives.All, d => d.Name == _name);
    }

    [Fact]
    public void RemovingARemoteDropsItFromTheConfigAndTheRegistry()
    {
        if (!Ready())
            return;
        Assert.Contains(_name, _fixture.Host.RemoteNames());
        Assert.True(Drives.RemoveRemote(_name));
        Assert.DoesNotContain(_name, _fixture.Host.RemoteNames());
        Assert.DoesNotContain(Drives.All, d => d.Name == _name);
        Assert.Equal($"No drive named {_name}",
            Assert.Throws<DriveException>(() => Drives.List(R(""))).Message);
    }
}
