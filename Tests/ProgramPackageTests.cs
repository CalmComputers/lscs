using System.IO.Compression;
using Lightspeed.Core;
using Lightspeed.Wikipedia;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The <c>.lsi</c> container and the layout it installs into,
/// end to end: a package built the way the packer builds it, installed,
/// scanned, loaded. Signature cases are <see cref="PackageSigningTests"/>.</summary>
public sealed class ProgramPackageTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));

    private readonly string _root;

    public ProgramPackageTests()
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

    private string Pack(string name, string version = "1.0.0", string key = "wikipedia")
    {
        var path = Path.Combine(_dir, name + ProgramPackage.Extension);
        TestSigning.Pack(path, WikipediaAssembly, key, version, "Wick");
        return path;
    }

    [Fact]
    public void TheManifestIsReadWithoutExtracting()
    {
        var manifest = ProgramPackage.ReadManifest(Pack("wick", "2.1.0"), TestSigning.Trust);
        Assert.Equal("wikipedia", manifest.Key);
        Assert.Equal("2.1.0", manifest.Version);
        Assert.Equal("Wick", manifest.Name);
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public void InstallExtractsIntoTheLayoutAndTheResultLoads()
    {
        var directory = ProgramPackage.Install(Pack("wick", "1.2.3"), _root, TestSigning.Trust);

        Assert.Equal(ProgramPackage.VersionDirectory(_root, "wikipedia", "1.2.3"), directory);
        Assert.True(File.Exists(Path.Combine(directory, ProgramPackage.ManifestFileName)));
        Assert.False(Directory.Exists(directory + ".installing"));

        var (installed, refused) = ProgramPackage.Scan(_root, TestSigning.Trust);
        Assert.Empty(refused);
        var program = Assert.Single(installed);
        Assert.Equal(new Version(1, 2, 3), program.Version);
        Assert.Equal("Wick", program.Manifest.Name);
        Assert.True(File.Exists(program.AssemblyPath));
    }

    [Fact]
    public void ReinstallingAVersionNobodyHoldsReplacesIt()
    {
        var package = Pack("wick");
        var directory = ProgramPackage.Install(package, _root, TestSigning.Trust);
        File.WriteAllText(Path.Combine(directory, "stray.txt"), "old");

        ProgramPackage.Install(package, _root, TestSigning.Trust);
        Assert.False(File.Exists(Path.Combine(directory, "stray.txt")));
        Assert.Single(ProgramPackage.Scan(_root, TestSigning.Trust).Installed);
    }

    [Fact]
    public void TwoVersionsSitSideBySideAndTheHighestIsChosen()
    {
        ProgramPackage.Install(Pack("one", "1.0.0"), _root, TestSigning.Trust);
        ProgramPackage.Install(Pack("two", "1.10.0"), _root, TestSigning.Trust);
        ProgramPackage.Install(Pack("three", "1.9.0"), _root, TestSigning.Trust);

        var (installed, _) = ProgramPackage.Scan(_root, TestSigning.Trust);
        // Every version, highest first: the loader takes the first that
        // loads.
        Assert.Equal(
            new[] { new Version(1, 10, 0), new Version(1, 9, 0), new Version(1, 0, 0) },
            installed.Select(p => p.Version).ToArray());
        Assert.Equal(3, Directory.GetDirectories(Path.Combine(_root, "wikipedia")).Length);
    }

    [Fact]
    public void APackageWithoutAManifestIsRefused()
    {
        var path = Path.Combine(_dir, "bare" + ProgramPackage.Extension);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            archive.CreateEntryFromFile(WikipediaAssembly, Path.GetFileName(WikipediaAssembly));

        var e = Assert.Throws<InvalidDataException>(
            () => ProgramPackage.ReadManifest(path, TestSigning.Trust));
        Assert.Contains(ProgramPackage.ManifestFileName, e.Message);
        Assert.False(Directory.Exists(_root));
    }

    [Theory]
    [InlineData("", "1.0.0")]
    [InlineData("my program", "1.0.0")]
    [InlineData("up..there", "1.0.0")]
    [InlineData("wikipedia", "latest")]
    [InlineData("wikipedia", "")]
    public void ABadKeyOrVersionIsRefusedAtPacking(string key, string version)
    {
        // The packer validates before signing, so a bad manifest never
        // gets a signature.
        var path = Path.Combine(_dir, "bad" + ProgramPackage.Extension);
        Assert.Throws<InvalidDataException>(
            () => TestSigning.Pack(path, WikipediaAssembly, key, version, "Wick"));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void AManifestThatIsNotJsonIsRefused()
    {
        var path = Path.Combine(_dir, "broken" + ProgramPackage.Extension);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry(ProgramPackage.ManifestFileName).Open());
            writer.Write("{ not json");
        }
        var e = Assert.Throws<InvalidDataException>(
            () => ProgramPackage.ReadManifest(path, TestSigning.Trust));
        Assert.Contains("not valid", e.Message);
    }

    /// <summary>The case that bit: the version's assembly is loaded,
    /// so its file is locked, and the same version is installed again.
    /// Nothing is deleted in place; the old files are moved aside
    /// (renaming a mapped file is allowed, deleting it is not), the
    /// fresh ones land, and the loaded program keeps running off the
    /// renamed files until it is unloaded.</summary>
    [Fact]
    public void ReinstallingAVersionThatIsLoadedMovesTheOldFilesAside()
    {
        var package = Pack("wick");
        var directory = ProgramPackage.Install(package, _root, TestSigning.Trust);
        var services = Services();
        var loaded = new ProgramLoader(services).LoadAll(new[] { new ProgramRoot(_root, Signed: true) });
        Assert.Single(loaded);
        // Locked: the assembly is mapped by the loaded context.
        Assert.ThrowsAny<Exception>(() => File.Delete(Path.Combine(directory, "Lightspeed.Wikipedia.dll")));

        ProgramPackage.Install(package, _root, TestSigning.Trust);

        // A clean, verifiable install in place of the old one.
        var (installed, refused) = ProgramPackage.Scan(_root, TestSigning.Trust);
        Assert.Empty(refused);
        Assert.Single(installed);
        // The old files are in the stale bin, which the scan ignores
        // and the next launch's sweep removes.
        var stale = Path.Combine(_root, "wikipedia", ProgramPackage.StaleDirectoryName);
        Assert.True(Directory.Exists(stale));
        Assert.Contains(
            Directory.EnumerateFiles(stale, "*", SearchOption.AllDirectories),
            f => f.EndsWith("Lightspeed.Wikipedia.dll"));
        loaded[0].Unload();
    }

    [Fact]
    public void TheSweepClearsTheStaleBin()
    {
        var package = Pack("wick");
        ProgramPackage.Install(package, _root, TestSigning.Trust);
        ProgramPackage.Install(package, _root, TestSigning.Trust);
        var stale = Path.Combine(_root, "wikipedia", ProgramPackage.StaleDirectoryName);
        Assert.True(Directory.Exists(stale));

        var removed = ProgramPackage.Sweep(_root, new[] { ("wikipedia", new Version(1, 0, 0)) });
        Assert.Equal(stale, Assert.Single(removed));
        Assert.False(Directory.Exists(stale));
        Assert.Single(ProgramPackage.Scan(_root, TestSigning.Trust).Installed);
    }

    private ProgramServices Services()
    {
        var settings = new SettingsService(new SettingsStore(Path.Combine(_dir, "settings")));
        var index = new FileIndexService();
        return new ProgramServices
        {
            Index = index,
            Subscriptions = new IndexSubscriptions(index, settings),
            IndexLog = new IndexLog(_dir),
            Settings = settings,
            ProgramsRoot = _root,
            Trust = TestSigning.Trust,
        };
    }

    [Fact]
    public void AVersionDirectoryLeftOverFromAnInterruptedInstallIsIgnored()
    {
        ProgramPackage.Install(Pack("wick"), _root, TestSigning.Trust);
        Directory.CreateDirectory(
            ProgramPackage.VersionDirectory(_root, "wikipedia", "2.0.0") + ".installing");

        var (installed, refused) = ProgramPackage.Scan(_root, TestSigning.Trust);
        Assert.Empty(refused);
        Assert.Equal(new Version(1, 0, 0), Assert.Single(installed).Version);
    }
}
