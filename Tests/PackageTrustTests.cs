using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.Wikipedia;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>
/// Packages that are not CalmComputers': unsigned, or signed by a key
/// the shell does not hold. Each installs only on the user's word, and
/// the word is scoped - to those exact bytes for an unsigned package,
/// to the one program for a key - and is checked again at every load.
/// </summary>
public sealed class PackageTrustTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));

    private readonly string _root;
    private readonly PackageTrust _trust = TestSigning.FreshTrust();

    public PackageTrustTests()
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
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static readonly ECDsa ThirdKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private static string StrangerId =>
        PackageTrust.KeyId(TestSigning.StrangerKey.ExportSubjectPublicKeyInfo());

    private string Packed(
        string key = "wikipedia", string version = "1.0.0", ECDsa? signer = null, bool unsigned = false,
        IReadOnlyDictionary<string, byte[]>? extra = null)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ProgramPackage.Extension);
        TestSigning.Pack(path, typeof(WikipediaEntry).Assembly.Location, key, version, "Wick",
            signer, extra, unsigned, publisher: "Someone");
        return path;
    }

    [Fact]
    public void AnUnsignedPackageInstallsOnlyOnTheUsersWord()
    {
        var package = Packed(unsigned: true);
        var (_, origin) = ProgramPackage.Inspect(package, _trust);
        Assert.Equal(OriginKind.Unsigned, origin.Kind);
        Assert.Contains("unsigned",
            Assert.Throws<InvalidDataException>(() => ProgramPackage.Install(package, _root, _trust)).Message);

        ProgramPackage.Install(package, _root, _trust, approved: true);

        var approval = Assert.Single(_trust.Approvals.Unsigned);
        Assert.Equal("wikipedia", approval.Program);
        Assert.Equal("1.0.0", approval.Version);
        Assert.Single(ProgramPackage.Scan(_root, _trust).Installed);
        // A shell without that approval refuses the same folder.
        Assert.Contains("unsigned", Assert.Single(ProgramPackage.Scan(_root, TestSigning.Trust).Refused).Reason);
    }

    [Fact]
    public void AnUnsignedApprovalCoversThoseBytesAndNoOthers()
    {
        ProgramPackage.Install(Packed(unsigned: true), _root, _trust, approved: true);

        var update = Packed(version: "2.0.0", unsigned: true);
        Assert.Equal(OriginKind.Unsigned, ProgramPackage.Inspect(update, _trust).Origin.Kind);
        var changed = Packed(unsigned: true, extra: new Dictionary<string, byte[]> { ["x.txt"] = [1] });
        Assert.Equal(OriginKind.Unsigned, ProgramPackage.Inspect(changed, _trust).Origin.Kind);
    }

    [Fact]
    public void AnUnsignedInstallEditedAfterApprovalIsRefusedAtLoad()
    {
        var directory = ProgramPackage.Install(Packed(unsigned: true), _root, _trust, approved: true);
        File.WriteAllBytes(Path.Combine(directory, "Lightspeed.Wikipedia.dll"), [0]);

        Assert.Equal("Lightspeed.Wikipedia.dll does not match its manifest hash",
            Assert.Single(ProgramPackage.Scan(_root, _trust).Refused).Reason);
    }

    [Fact]
    public void AKeyTrustedForAProgramSignsItsUpdatesAndNothingElse()
    {
        var first = Packed(signer: TestSigning.StrangerKey);
        Assert.Equal(OriginKind.UnknownKey, ProgramPackage.Inspect(first, _trust).Origin.Kind);
        ProgramPackage.Install(first, _root, _trust, approved: true);

        var key = Assert.Single(_trust.Approvals.Keys);
        Assert.Equal(StrangerId, key.KeyId);
        Assert.Equal("Someone", key.Publisher);
        Assert.Equal(new[] { "wikipedia" }, key.Programs);

        // Its update installs with no question asked.
        var update = Packed(version: "2.0.0", signer: TestSigning.StrangerKey);
        Assert.Equal("2.0.0", ProgramPackage.ReadManifest(update, _trust).Version);
        Assert.Equal(OriginKind.TrustedByUser, ProgramPackage.Inspect(update, _trust).Origin.Kind);

        // The same key on another program is a stranger again.
        var other = Packed(key: "editor", signer: TestSigning.StrangerKey);
        Assert.Equal($"signed by an untrusted key ({StrangerId})",
            Assert.Throws<InvalidDataException>(() => ProgramPackage.ReadManifest(other, _trust)).Message);
    }

    [Fact]
    public void TrustingANewKeyForAProgramMovesThePin()
    {
        var old = ProgramPackage.Install(Packed(signer: TestSigning.StrangerKey), _root, _trust, approved: true);
        var replacement = Packed(version: "2.0.0", signer: ThirdKey);
        Assert.Equal(OriginKind.UnknownKey, ProgramPackage.Inspect(replacement, _trust).Origin.Kind);
        Assert.Equal(StrangerId, _trust.ApprovedFor("wikipedia")!.KeyId);

        ProgramPackage.Install(replacement, _root, _trust, approved: true);

        // The old key held nothing else, so it is gone, and its install
        // with it.
        var key = Assert.Single(_trust.Approvals.Keys);
        Assert.Equal(PackageTrust.KeyId(ThirdKey.ExportSubjectPublicKeyInfo()), key.KeyId);
        var (installed, refused) = ProgramPackage.Scan(_root, _trust);
        Assert.Equal("2.0.0", Assert.Single(installed).Version.ToString(3));
        var refusal = Assert.Single(refused);
        Assert.Equal(Path.GetFileName(old), refusal.Version);
    }

    [Fact]
    public void ABrokenSignatureCannotBeApproved()
    {
        // Sign a manifest, then alter it: the package carries a key and
        // a signature, and they do not agree with the bytes.
        var package = Packed(signer: TestSigning.StrangerKey);
        var forged = Path.Combine(_dir, "forged" + ProgramPackage.Extension);
        File.Copy(package, forged);
        using (var archive = ZipFile.Open(forged, ZipArchiveMode.Update))
        {
            var entry = archive.GetEntry(ProgramPackage.ManifestFileName)!;
            string text;
            using (var reader = new StreamReader(entry.Open()))
                text = reader.ReadToEnd();
            entry.Delete();
            using var writer = new StreamWriter(archive.CreateEntry(ProgramPackage.ManifestFileName).Open());
            writer.Write(text.Replace("Someone", "CalmComputers"));
        }

        Assert.Equal("the signature does not match the manifest",
            Assert.Throws<InvalidDataException>(
                () => ProgramPackage.Install(forged, _root, _trust, approved: true)).Message);
        Assert.Empty(_trust.Approvals.Keys);
    }

    [Fact]
    public void ASignatureCarryingAnotherKeyThanItNamesIsRefused()
    {
        var package = Packed(signer: TestSigning.StrangerKey);
        var forged = Path.Combine(_dir, "forged" + ProgramPackage.Extension);
        File.Copy(package, forged);
        using (var archive = ZipFile.Open(forged, ZipArchiveMode.Update))
        {
            var entry = archive.GetEntry(ProgramPackage.SignatureFileName)!;
            PackageSignature signature;
            using (var stream = entry.Open())
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                signature = PackageTrust.Deserialize(buffer.ToArray());
            }
            signature.PublicKey = Convert.ToBase64String(ThirdKey.ExportSubjectPublicKeyInfo());
            entry.Delete();
            using var output = archive.CreateEntry(ProgramPackage.SignatureFileName).Open();
            output.Write(PackageTrust.Serialize(signature));
        }

        Assert.Equal("the signature names a different key from the one it carries",
            Assert.Throws<InvalidDataException>(() => ProgramPackage.Inspect(forged, _trust)).Message);
    }

    [Fact]
    public void CalmComputersPackagesNeedNoApprovalAndRecordNone()
    {
        var (_, origin) = ProgramPackage.Inspect(Packed(), _trust);
        Assert.Equal(OriginKind.CalmComputers, origin.Kind);
        ProgramPackage.Install(Packed(), _root, _trust);
        Assert.Empty(_trust.Approvals.Keys);
        Assert.Empty(_trust.Approvals.Unsigned);
    }

    [Fact]
    public void AnApprovalIsSavedTheMomentItIsMade()
    {
        var saves = 0;
        var trust = TestSigning.Trust.WithApprovals(new TrustApprovals(), () => saves++);
        ProgramPackage.Install(Packed(unsigned: true), _root, trust, approved: true);
        Assert.Equal(1, saves);
    }

    [Fact]
    public void TheApprovalsRoundTripThroughTheirDocument()
    {
        ProgramPackage.Install(Packed(signer: TestSigning.StrangerKey), _root, _trust, approved: true);
        var json = JsonSerializer.Serialize(_trust.Approvals, TrustJsonContext.Default.TrustApprovals);
        var reloaded = TestSigning.Trust.WithApprovals(
            JsonSerializer.Deserialize(json, TrustJsonContext.Default.TrustApprovals)!);
        Assert.Single(ProgramPackage.Scan(_root, reloaded).Installed);
    }
}
