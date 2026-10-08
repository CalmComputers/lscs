using System.IO.Compression;
using System.Security.Cryptography;
using Lightspeed.Core;
using Lightspeed.Wikipedia;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>
/// What the signature covers and what it refuses. Every case is the
/// same check at both ends - the package before install, the installed
/// folder at load - so each tamper is tried against both.
/// </summary>
public sealed class PackageSigningTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));

    private readonly string _root;

    public PackageSigningTests()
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

    private static string WikipediaAssembly => typeof(WikipediaEntry).Assembly.Location;

    private string Packed(ECDsa? key = null, IReadOnlyDictionary<string, byte[]>? extra = null)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ProgramPackage.Extension);
        TestSigning.Pack(path, WikipediaAssembly, "wikipedia", "1.0.0", "Wick", key, extra);
        return path;
    }

    /// <summary>Rewrite a package with one entry replaced, added, or
    /// removed - what an attacker does to a signed file.</summary>
    private string Tampered(string package, string entry, byte[]? bytes)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ProgramPackage.Extension);
        using var source = ZipFile.OpenRead(package);
        using var target = ZipFile.Open(path, ZipArchiveMode.Create);
        var seen = false;
        foreach (var item in source.Entries)
        {
            if (item.FullName == entry)
            {
                seen = true;
                if (bytes is null)
                    continue;
                using var stream = target.CreateEntry(entry).Open();
                stream.Write(bytes);
                continue;
            }
            using var from = item.Open();
            using var to = target.CreateEntry(item.FullName).Open();
            from.CopyTo(to);
        }
        if (!seen && bytes is not null)
        {
            using var stream = target.CreateEntry(entry).Open();
            stream.Write(bytes);
        }
        return path;
    }

    private string Refusal(string package) =>
        Assert.Throws<InvalidDataException>(
            () => ProgramPackage.Install(package, _root, TestSigning.Trust)).Message;

    [Fact]
    public void ASignedPackageInstallsAndScansClean()
    {
        var directory = ProgramPackage.Install(Packed(), _root, TestSigning.Trust);
        Assert.True(File.Exists(Path.Combine(directory, ProgramPackage.SignatureFileName)));

        var (installed, refused) = ProgramPackage.Scan(_root, TestSigning.Trust);
        Assert.Empty(refused);
        var program = Assert.Single(installed);
        Assert.Equal("Lightspeed.Wikipedia.dll", Assert.Single(program.Manifest.Files).Path);
    }

    [Fact]
    public void TheManifestListsEveryFileWithItsHash()
    {
        var extra = new Dictionary<string, byte[]> { ["data/words.txt"] = "hello"u8.ToArray() };
        var manifest = ProgramPackage.ReadManifest(Packed(extra: extra), TestSigning.Trust);
        Assert.Equal(
            new[] { "Lightspeed.Wikipedia.dll", "data/words.txt" }.Order(),
            manifest.Files.Select(f => f.Path).Order());
        var words = manifest.Files.Single(f => f.Path == "data/words.txt");
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("hello"u8)), words.Sha256);
        Assert.Equal(5, words.Size);
        Assert.Equal("CalmComputers", manifest.Publisher);
    }

    [Fact]
    public void AnUnsignedPackageIsRefused()
    {
        var reason = Refusal(Tampered(Packed(), ProgramPackage.SignatureFileName, null));
        Assert.Contains("unsigned", reason);
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public void APackageSignedByAStrangerIsRefusedByName()
    {
        var reason = Refusal(Packed(key: TestSigning.StrangerKey));
        var strangerId = PackageTrust.KeyId(TestSigning.StrangerKey.ExportSubjectPublicKeyInfo());
        Assert.Equal($"signed by an untrusted key ({strangerId})", reason);
    }

    [Fact]
    public void AnEditedManifestIsRefused()
    {
        var package = Packed();
        var manifest = ProgramPackage.ReadManifest(package, TestSigning.Trust);
        manifest.Description = "now with extra features";
        var edited = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            manifest, ProgramManifestJsonContext.Default.ProgramManifest);
        var reason = Refusal(Tampered(package, ProgramPackage.ManifestFileName, edited));
        Assert.Equal("the signature does not match the manifest", reason);
    }

    [Fact]
    public void AReplacedFileIsRefused()
    {
        var reason = Refusal(Tampered(
            Packed(), "Lightspeed.Wikipedia.dll", new byte[] { 0x4d, 0x5a, 0, 0 }));
        Assert.Equal("Lightspeed.Wikipedia.dll does not match its manifest hash", reason);
        // Nothing half-landed: no version directory, no staging.
        Assert.False(Directory.Exists(ProgramPackage.VersionDirectory(_root, "wikipedia", "1.0.0")));
        Assert.Empty(Directory.Exists(Path.Combine(_root, "wikipedia"))
            ? Directory.GetDirectories(Path.Combine(_root, "wikipedia"))
            : Array.Empty<string>());
    }

    [Fact]
    public void AnExtraFileIsRefused()
    {
        var reason = Refusal(Tampered(Packed(), "Helper.dll", new byte[] { 1, 2, 3 }));
        Assert.Equal("Helper.dll is not in the manifest", reason);
    }

    [Fact]
    public void AMissingFileIsRefused()
    {
        var extra = new Dictionary<string, byte[]> { ["notes.txt"] = "x"u8.ToArray() };
        var reason = Refusal(Tampered(Packed(extra: extra), "notes.txt", null));
        Assert.Equal("notes.txt is listed but missing", reason);
    }

    [Fact]
    public void AnOversizedManifestIsRefusedBeforeItIsRead()
    {
        // Zeros compress to almost nothing: a few kilobytes in the zip
        // that would be two megabytes in memory.
        var bloated = new byte[ProgramPackage.MaxManifestBytes * 2];
        var reason = Refusal(Tampered(Packed(), ProgramPackage.ManifestFileName, bloated));
        Assert.Equal("manifest.json is too large", reason);
    }

    [Fact]
    public void AFileLargerThanItsSignedSizeStopsTheExtraction()
    {
        var real = File.ReadAllBytes(WikipediaAssembly);
        var reason = Refusal(Tampered(Packed(), "Lightspeed.Wikipedia.dll", new byte[real.Length + 1]));
        Assert.Equal("Lightspeed.Wikipedia.dll is larger than its manifest says", reason);
        Assert.False(Directory.Exists(ProgramPackage.VersionDirectory(_root, "wikipedia", "1.0.0")));
    }

    [Fact]
    public void AnInstallMovedUnderAnotherKeyIsRefusedAtLoad()
    {
        var directory = ProgramPackage.Install(Packed(), _root, TestSigning.Trust);
        var moved = ProgramPackage.VersionDirectory(_root, "editor", "1.0.0");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        Directory.Move(directory, moved);

        var (installed, refused) = ProgramPackage.Scan(_root, TestSigning.Trust);
        Assert.Empty(installed);
        Assert.Equal("installed under editor but its manifest says wikipedia", Assert.Single(refused).Reason);
    }

    [Fact]
    public void AnInstallMovedUnderAHigherVersionIsRefusedAtLoad()
    {
        var directory = ProgramPackage.Install(Packed(), _root, TestSigning.Trust);
        Directory.Move(directory, ProgramPackage.VersionDirectory(_root, "wikipedia", "99.0.0"));

        var (installed, refused) = ProgramPackage.Scan(_root, TestSigning.Trust);
        Assert.Empty(installed);
        Assert.Equal(
            "installed as version 99.0.0 but its manifest says 1.0.0", Assert.Single(refused).Reason);
    }

    [Fact]
    public void AnInstalledFolderTamperedAfterInstallIsRefusedAtLoad()
    {
        var directory = ProgramPackage.Install(Packed(), _root, TestSigning.Trust);
        File.WriteAllBytes(Path.Combine(directory, "Lightspeed.Wikipedia.dll"), new byte[] { 0 });

        var (installed, refused) = ProgramPackage.Scan(_root, TestSigning.Trust);
        Assert.Empty(installed);
        Assert.Equal(
            "Lightspeed.Wikipedia.dll does not match its manifest hash",
            Assert.Single(refused).Reason);
    }

    [Fact]
    public void AFileDroppedIntoAnInstalledFolderIsRefusedAtLoad()
    {
        var directory = ProgramPackage.Install(Packed(), _root, TestSigning.Trust);
        File.WriteAllBytes(Path.Combine(directory, "Sneaky.dll"), new byte[] { 0 });

        var (installed, refused) = ProgramPackage.Scan(_root, TestSigning.Trust);
        Assert.Empty(installed);
        Assert.Equal("Sneaky.dll is not in the manifest", Assert.Single(refused).Reason);
    }

    [Fact]
    public void AnInstalledFolderWhoseSignatureIsGoneIsRefusedAtLoad()
    {
        var directory = ProgramPackage.Install(Packed(), _root, TestSigning.Trust);
        File.Delete(Path.Combine(directory, ProgramPackage.SignatureFileName));

        var (_, refused) = ProgramPackage.Scan(_root, TestSigning.Trust);
        Assert.Contains("unsigned", Assert.Single(refused).Reason);
    }

    [Fact]
    public void TheDeveloperLayoutIsReadWithoutTrust()
    {
        // What build/Program.targets writes: a manifest with no table,
        // no signature, beside the build output.
        var directory = ProgramPackage.VersionDirectory(_root, "wikipedia", "1.0.0");
        Directory.CreateDirectory(directory);
        File.Copy(WikipediaAssembly, Path.Combine(directory, "Lightspeed.Wikipedia.dll"));
        File.WriteAllText(Path.Combine(directory, ProgramPackage.ManifestFileName),
            """{ "key": "wikipedia", "version": "1.0.0", "assembly": "Lightspeed.Wikipedia.dll", "name": "Wick" }""");

        Assert.Single(ProgramPackage.Scan(_root, trust: null).Installed);
        Assert.Contains("unsigned", Assert.Single(ProgramPackage.Scan(_root, TestSigning.Trust).Refused).Reason);
    }

    [Theory]
    [InlineData("../escape.dll")]
    [InlineData("C:/absolute.dll")]
    [InlineData("sub/../up.dll")]
    public void AnUnsafePathInTheTableIsRefused(string path)
    {
        // Forge a table entry with an unsafe path, signed with the
        // trusted key: the path rules hold even for a trusted signer.
        var package = Packed();
        var manifest = ProgramPackage.ReadManifest(package, TestSigning.Trust);
        manifest.Files.Add(new ManifestFile { Path = path, Sha256 = new string('0', 64) });
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            manifest, ProgramManifestJsonContext.Default.ProgramManifest);
        var signature = PackageTrust.Serialize(PackageTrust.Sign(TestSigning.Key, bytes));
        var forged = Tampered(
            Tampered(package, ProgramPackage.ManifestFileName, bytes),
            ProgramPackage.SignatureFileName, signature);

        Assert.Contains("not a safe path", Refusal(forged));
    }

    [Fact]
    public void TrustIdentifiesKeysByTheirId()
    {
        var id = PackageTrust.KeyId(TestSigning.Key.ExportSubjectPublicKeyInfo());
        Assert.Equal(16, id.Length);
        Assert.Contains(id, TestSigning.Trust.KeyIds);
        Assert.Empty(PackageTrust.Default.KeyIds.Intersect(TestSigning.Trust.KeyIds));
    }
}
