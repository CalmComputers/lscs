using System.Reflection;
using Lightspeed.Core;
using Lightspeed.Editor;
using Lightspeed.Explorer;
using Lightspeed.Home;
using Lightspeed.MediaPlayer;
using Lightspeed.Settings;
using Lightspeed.Wikipedia;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The program contract, asserted the way the loader will read
/// it: through the assembly attribute rather than by naming the entry
/// types. A program that grows an entry point but forgets to stamp its
/// assembly is invisible to discovery, and would be missing from the
/// launcher with nothing to explain why.</summary>
public sealed class ProgramEntryTests : IDisposable
{
    private static readonly Assembly[] ProgramAssemblies =
    {
        typeof(HomeEntry).Assembly,
        typeof(ExplorerEntry).Assembly,
        typeof(EditorEntry).Assembly,
        typeof(MediaPlayerEntry).Assembly,
        typeof(SettingsEntry).Assembly,
        typeof(WikipediaEntry).Assembly,
    };

    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));

    private readonly FileIndexService _index = new();

    public void Dispose()
    {
        _index.Dispose();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private ProgramServices Services()
    {
        var settings = new SettingsService(new SettingsStore(_dir));
        return new ProgramServices
        {
            Index = _index,
            Subscriptions = new IndexSubscriptions(_index, settings),
            IndexLog = new IndexLog(_dir),
            Settings = settings,
        };
    }

    public static TheoryData<Assembly> Assemblies()
    {
        var data = new TheoryData<Assembly>();
        foreach (var assembly in ProgramAssemblies)
            data.Add(assembly);
        return data;
    }

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void EveryProgramAssemblyIsStampedWithAConstructibleEntry(Assembly assembly)
    {
        var stamp = assembly.GetCustomAttribute<ProgramAssemblyAttribute>();
        Assert.NotNull(stamp);
        Assert.Equal(
            ProgramAssemblyAttribute.CurrentContractVersion, stamp.ContractVersion);

        // The loader constructs this type by itself, so a missing
        // parameterless constructor is a refusal at run time.
        Assert.True(stamp.Entry.IsAssignableTo(typeof(IProgramEntry)));
        var entry = Activator.CreateInstance(stamp.Entry);
        Assert.IsAssignableFrom<IProgramEntry>(entry);
    }

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void EveryEntryContributesAtLeastOneNamedProgram(Assembly assembly)
    {
        var stamp = assembly.GetCustomAttribute<ProgramAssemblyAttribute>()!;
        var entry = (IProgramEntry)Activator.CreateInstance(stamp.Entry)!;

        var definitions = entry.Programs(Services()).ToList();

        Assert.NotEmpty(definitions);
        Assert.All(definitions, d => Assert.False(string.IsNullOrWhiteSpace(d.Name)));
    }

    [Fact]
    public void TheStampedEntriesTogetherBuildAShell()
    {
        // The whole registry, assembled the way the entry point does it:
        // no duplicate settings keys, none reserved, and every name
        // distinct - the conditions Shell refuses to start without.
        var services = Services();
        var definitions = ProgramAssemblies
            .Select(a => a.GetCustomAttribute<ProgramAssemblyAttribute>()!)
            .Select(stamp => (IProgramEntry)Activator.CreateInstance(stamp.Entry)!)
            .SelectMany(entry => entry.Programs(services))
            .ToList();

        using var host = MultiAppHost.Headless();
        var shell = new Shell(host, definitions, services.Settings, new FakeOpener());

        Assert.Equal(definitions.Count, shell.Definitions.Count);
        Assert.Equal(
            definitions.Select(d => d.Name).Distinct().Count(), definitions.Count);
        Assert.Contains(shell.Definitions, d => d.Name == "Home");
    }
}
