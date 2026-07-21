using System.Text.Json.Serialization;
using Lightspeed.Core;
using Xunit;

namespace Lightspeed.Tests;

public sealed class TestSettings
{
    public string LastFolder { get; set; } = "";
    public int Volume { get; set; } = 70;
    public List<string> Pinned { get; set; } = new();
}

[JsonSerializable(typeof(TestSettings))]
public sealed partial class TestSettingsContext : JsonSerializerContext
{
}

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly SettingsStore _store;
    private readonly List<string> _warnings = new();

    public SettingsStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));
        _store = new SettingsStore(_dir);
        _store.Warning += _warnings.Add;
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void MissingFileLoadsDefaults()
    {
        var loaded = _store.Load("editor", TestSettingsContext.Default.TestSettings);
        Assert.Equal(70, loaded.Volume);
        Assert.Equal("", loaded.LastFolder);
        Assert.Empty(_warnings);
    }

    [Fact]
    public void RoundTripPreservesValues()
    {
        var settings = new TestSettings
        {
            LastFolder = @"C:\Users\Rory\Documents",
            Volume = 45,
            Pinned = new List<string> { "a.txt", "b.md" },
        };
        Assert.True(_store.Save("editor", settings, TestSettingsContext.Default.TestSettings));

        var loaded = _store.Load("editor", TestSettingsContext.Default.TestSettings);
        Assert.Equal(settings.LastFolder, loaded.LastFolder);
        Assert.Equal(settings.Volume, loaded.Volume);
        Assert.Equal(settings.Pinned, loaded.Pinned);
        Assert.Empty(_warnings);
    }

    [Fact]
    public void SaveCreatesTheDirectory()
    {
        Assert.False(Directory.Exists(_dir));
        Assert.True(_store.Save("editor", new TestSettings(), TestSettingsContext.Default.TestSettings));
        Assert.True(File.Exists(_store.PathFor("editor")));
    }

    [Fact]
    public void SaveLeavesNoTempFile()
    {
        _store.Save("editor", new TestSettings(), TestSettingsContext.Default.TestSettings);
        _store.Save("editor", new TestSettings { Volume = 1 }, TestSettingsContext.Default.TestSettings);
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void CorruptFileYieldsDefaultsAndSidecar()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_store.PathFor("editor"), "{ not json");

        var loaded = _store.Load("editor", TestSettingsContext.Default.TestSettings);

        Assert.Equal(70, loaded.Volume);
        Assert.Equal("{ not json", File.ReadAllText(_store.PathFor("editor") + ".corrupt"));
        Assert.Contains(_warnings, w => w.Contains("corrupt"));
    }

    [Fact]
    public void SaveAfterCorruptLoadKeepsTheSidecar()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_store.PathFor("editor"), "{ not json");
        _store.Load("editor", TestSettingsContext.Default.TestSettings);

        Assert.True(_store.Save("editor", new TestSettings { Volume = 5 }, TestSettingsContext.Default.TestSettings));

        Assert.Equal("{ not json", File.ReadAllText(_store.PathFor("editor") + ".corrupt"));
        Assert.Equal(5, _store.Load("editor", TestSettingsContext.Default.TestSettings).Volume);
    }

    [Fact]
    public void StoresAreIndependentPerName()
    {
        _store.Save("editor", new TestSettings { Volume = 1 }, TestSettingsContext.Default.TestSettings);
        _store.Save("player", new TestSettings { Volume = 2 }, TestSettingsContext.Default.TestSettings);

        Assert.Equal(1, _store.Load("editor", TestSettingsContext.Default.TestSettings).Volume);
        Assert.Equal(2, _store.Load("player", TestSettingsContext.Default.TestSettings).Volume);
    }
}
