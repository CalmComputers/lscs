using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.Testing;
using Srui.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Drives that stay connected (docs/architecture.md,
/// section 5.6).</summary>
public sealed class DriveConnectionsTests
{
    private readonly FakeDrive _remote = new("nas");
    private readonly RemoteDriveSettings _row = new() { Name = "nas", Provider = "sftp", StayConnected = true };
    private readonly Drives _drives;
    private int _forgotten;

    public DriveConnectionsTests()
    {
        _drives = new Drives(new DriveSettings { Remotes = { _row } });
        _drives.Add(_remote);
    }

    private DriveConnections Connections(int intervalMs) => new(_drives, () =>
    {
        _forgotten++;
        _remote.Release();
    })
    { IntervalMs = intervalMs };

    private static void Until(Func<bool> done) =>
        Assert.True(SpinWait.SpinUntil(done, TimeSpan.FromSeconds(10)));

    [Fact]
    public void ItConnectsAtOnceAndAsksAgainOnlyWhenDue()
    {
        var connections = Connections(intervalMs: 60_000);
        connections.Poll();
        Until(() => connections.IsConnected("nas"));
        connections.Poll();
        Assert.Equal(["stat:"], _remote.Calls);

        connections = Connections(intervalMs: 0);
        connections.Poll();
        Until(() => connections.IsConnected("nas"));
        Until(() =>
        {
            connections.Poll();
            return _remote.Calls.Count >= 3;
        });
    }

    [Fact]
    public void ADriveNotMarkedIsLeftAlone()
    {
        _row.StayConnected = false;
        Connections(intervalMs: 0).Poll();
        Thread.Sleep(50);
        Assert.Empty(_remote.Calls);
    }

    [Fact]
    public void AConnectionThatDiedQuietlyIsReplaced()
    {
        var connections = Connections(intervalMs: 0);
        connections.Poll();
        Until(() => connections.IsConnected("nas"));
        _remote.TimeoutMs = 50;
        _remote.HoldsStats = true;
        _remote.Hold();
        Until(() =>
        {
            connections.Poll();
            return _forgotten > 0;
        });
        Until(() => connections.IsConnected("nas"));
        Assert.Equal(1, _forgotten);
    }

    [Theory]
    [InlineData("sftp", true)]
    [InlineData("webdav", false)]
    public void TheEditDialogOffersItWhereThereIsAConnectionToKeep(string provider, bool offered)
    {
        _row.Provider = provider;
        _row.StayConnected = false;
        using var ui = new TestApp();
        DriveDialogs.PushEdit(ui.App, _drives, _remote);
        ui.Drain();
        ui.Press("tab");
        ui.Press("tab");
        if (offered)
        {
            ui.Press("space");
            ui.Press("enter");
        }
        else
        {
            ui.Expect("Save button");
        }
        Assert.Equal(offered, _row.StayConnected);
    }
}
