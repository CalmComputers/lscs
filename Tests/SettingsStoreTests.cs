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
    public void WarningsRaisedBeforeAnyoneSubscribedReplayToTheFirstSubscriber()
    {
        // The entry point reads documents to size the audio device and
        // seed the index before the shell exists to listen, so a
        // corrupt file at launch must not be raised into nothing.
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "editor.json"), "{ not json");
        var service = new SettingsService(new SettingsStore(_dir));
        service.Get("editor", TestSettingsContext.Default.TestSettings);

        var heard = new List<string>();
        service.Warning += heard.Add;

        Assert.Contains(heard, w => w.Contains("editor") && w.Contains("corrupt"));

        // Replayed once, not on every later subscriber.
        var second = new List<string>();
        service.Warning += second.Add;
        Assert.Empty(second);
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

/// <summary>The write-behind service layer: mutate the shared
/// document, flush persists what changed.</summary>
public sealed class SettingsServiceTests : IDisposable
{
    private readonly string _dir;
    private readonly SettingsStore _store;
    private readonly SettingsService _service;

    public SettingsServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));
        _store = new SettingsStore(_dir);
        _service = new SettingsService(_store);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void GetReturnsTheSameObjectEveryTime()
    {
        var first = _service.Get("doc", TestSettingsContext.Default.TestSettings);
        var second = _service.Get("doc", TestSettingsContext.Default.TestSettings);
        Assert.Same(first, second);
    }

    [Fact]
    public void FlushPersistsAMutatedDocument()
    {
        _service.Get("doc", TestSettingsContext.Default.TestSettings).Volume = 33;
        _service.Flush();
        Assert.Equal(33, _store.Load("doc", TestSettingsContext.Default.TestSettings).Volume);
    }

    [Fact]
    public void FlushSeesCollectionMutations()
    {
        _service.Get("doc", TestSettingsContext.Default.TestSettings).Pinned.Add("a.txt");
        _service.Flush();
        Assert.Contains("a.txt", _store.Load("doc", TestSettingsContext.Default.TestSettings).Pinned);
    }

    [Fact]
    public void FlushWithoutChangesWritesNothing()
    {
        // An untouched default document never even creates its file.
        _ = _service.Get("doc", TestSettingsContext.Default.TestSettings);
        _service.Flush();
        Assert.False(File.Exists(_store.PathFor("doc")));

        // And an unchanged persisted one is not rewritten.
        _service.Get("doc", TestSettingsContext.Default.TestSettings).Volume = 33;
        _service.Flush();
        var stamp = File.GetLastWriteTimeUtc(_store.PathFor("doc"));
        _service.Flush();
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(_store.PathFor("doc")));
    }

    [Fact]
    public void ReplacePersistsAtTheNextFlush()
    {
        _service.Replace("doc", new TestSettings { Volume = 9 },
            TestSettingsContext.Default.TestSettings);
        _service.Flush();
        Assert.Equal(9, _store.Load("doc", TestSettingsContext.Default.TestSettings).Volume);
    }

    [Fact]
    public void ReplaceWithAnEquivalentDocumentWritesNothing()
    {
        _service.Get("doc", TestSettingsContext.Default.TestSettings).Volume = 33;
        _service.Flush();
        var stamp = File.GetLastWriteTimeUtc(_store.PathFor("doc"));

        _service.Replace("doc", new TestSettings { Volume = 33 },
            TestSettingsContext.Default.TestSettings);
        _service.Flush();
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(_store.PathFor("doc")));
    }

    [Fact]
    public void StoreWarningsSurfaceThroughTheService()
    {
        var warnings = new List<string>();
        _service.Warning += warnings.Add;
        Directory.CreateDirectory(_dir);
        File.WriteAllText(_store.PathFor("doc"), "{ not json");

        _ = _service.Get("doc", TestSettingsContext.Default.TestSettings);
        Assert.Contains(warnings, w => w.Contains("corrupt"));
    }
}
