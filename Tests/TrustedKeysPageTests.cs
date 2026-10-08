using Lightspeed.Core;
using Lightspeed.Settings;
using Lightspeed.Wikipedia;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Settings' Trusted keys page: what the user let in beyond
/// CalmComputers, and taking it back.</summary>
public sealed class TrustedKeysPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "lightspeed-trustpage-" + Guid.NewGuid().ToString("N"));

    private readonly string _root;
    private readonly FileIndexService _index = new(Array.Empty<string>());
    private readonly IndexSubscriptions _subscriptions;
    private readonly IndexLog _log;
    private readonly PackageTrust _trust;
    private int _saves;

    public TrustedKeysPageTests()
    {
        Directory.CreateDirectory(_dir);
        _root = Path.Combine(_dir, "programs");
        _index.Start();
        _subscriptions = new IndexSubscriptions(
            _index, new SettingsService(new SettingsStore(Path.Combine(_dir, "settings"))));
        _log = new IndexLog(_dir);
        _trust = TestSigning.Trust.WithApprovals(new TrustApprovals(), () => _saves++);
    }

    public void Dispose()
    {
        _index.Dispose();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private void Install(string key, System.Security.Cryptography.ECDsa? signer, bool unsigned = false)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ProgramPackage.Extension);
        TestSigning.Pack(path, typeof(WikipediaEntry).Assembly.Location, key, "1.0.0", key,
            signer, unsigned: unsigned, publisher: "Someone");
        ProgramPackage.Install(path, _root, _trust, approved: true);
    }

    private ShellTestUi Open()
    {
        var ui = new ShellTestUi(SettingsProgram.Create(
            _subscriptions, _log, new ProgramReport(), _root, _trust));
        ui.Spawn("Settings");
        ui.Type("trusted keys");
        Assert.True(ui.Press("enter"));
        return ui;
    }

    [Fact]
    public void WithNothingTrustedThePageSaysSo()
    {
        using var ui = Open();
        ui.Expect("list Nothing trusted beyond CalmComputers");
        ui.Press("tab");
        ui.Press("space");
        ui.Expect("Nothing to remove");
    }

    [Fact]
    public void EachApprovalIsALineAndRemoveTakesItBack()
    {
        Install("timer", TestSigning.StrangerKey);
        Install("dice", signer: null, unsigned: true);
        var id = PackageTrust.KeyId(TestSigning.StrangerKey.ExportSubjectPublicKeyInfo());
        _saves = 0;
        using var ui = Open();
        ui.Expect($"list Someone, key {id}, for timer");
        ui.Press("down");
        ui.Expect("Unsigned dice 1.0.0");

        ui.Press("up");
        ui.Press("tab");
        ui.Expect("Remove button");
        ui.Press("space");
        ui.Expect("Removed. What it covered stops loading when Lightspeed next starts.");
        Assert.Empty(_trust.Approvals.Keys);
        Assert.Equal(1, _saves);

        // The shell's next scan refuses what the key covered.
        var refused = Assert.Single(ProgramPackage.Scan(_root, _trust).Refused);
        Assert.Equal("timer", refused.Key);
    }
}
