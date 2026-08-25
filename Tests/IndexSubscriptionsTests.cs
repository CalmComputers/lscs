using Lightspeed.Core;
using Lightspeed.Files;
using Xunit;

namespace Lightspeed.Tests;

public sealed class IndexSubscriptionsTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();
    private readonly string _root;
    private readonly string _settingsDir;
    private readonly SettingsService _settings;
    private readonly FileIndexService _index;
    private readonly IndexSubscriptions _subscriptions;

    public IndexSubscriptionsTests()
    {
        _root = _sandbox.Root;
        _sandbox.File("docs/notes.txt", "x");
        _sandbox.File("music/song.ogg", "x");
        _settingsDir = Path.Combine(
            Path.GetTempPath(), "lightspeed-subs-settings-" + Guid.NewGuid().ToString("N"));
        _settings = new SettingsService(new SettingsStore(_settingsDir));
        // An index with no roots: the subscriptions are what add them.
        _index = new FileIndexService(Array.Empty<string>());
        _index.Start();
        _subscriptions = new IndexSubscriptions(_index, _settings);
    }

    public void Dispose()
    {
        _index.Dispose();
        _sandbox.Dispose();
        if (Directory.Exists(_settingsDir))
            Directory.Delete(_settingsDir, recursive: true);
    }

    /// <summary>Root-level work is serial FIFO: once a sentinel walk
    /// completes, everything queued before it has been processed.</summary>
    private void DrainWalks(string sentinel)
    {
        Assert.True(
            _index.EnsureIndexed(sentinel, announce: false).Wait(TimeSpan.FromSeconds(10)),
            "walks never drained");
    }

    /// <summary>Real time until a condition holds - for a walk the
    /// index runs on its own thread - or a failure naming what never
    /// happened.</summary>
    [Fact]
    public void AddListsPersistsAndIndexes()
    {
        Assert.Equal(SubscriptionChange.Added, _subscriptions.Add(_root));
        Assert.Contains(_root, _subscriptions.Folders);
        DrainWalks(_root);

        Assert.True(_index.IsCovered(_root));
        Assert.Single(_index.Search("notes", 10, CancellationToken.None));
        Assert.Contains(_index.DrainAnnouncements(), a => a.Contains("indexed, 2 files."));

        // The list persisted: a fresh view over the same settings
        // sees it.
        var again = new IndexSubscriptions(_index, _settings);
        Assert.Contains(_root, again.Folders);
    }

    [Fact]
    public void GarbagePathsAreInvalid()
    {
        Assert.Equal(SubscriptionChange.Invalid, _subscriptions.Add("bad\0path"));
        Assert.Empty(_subscriptions.Folders);
    }

    [Fact]
    public void ANestedAddIsListOnly()
    {
        _subscriptions.Add(_root);
        DrainWalks(_root);
        Assert.Equal(SubscriptionChange.Added, _subscriptions.Add(Path.Combine(_root, "docs")));
        Assert.Equal(
            SubscriptionChange.AlreadyListed, _subscriptions.Add(Path.Combine(_root, "docs")));
        DrainWalks(_root);

        Assert.Equal(2, _subscriptions.Folders.Count);
        Assert.Equal(new[] { _root }, _index.FullRoots);
    }

    [Fact]
    public void RemovingABroadRootPromotesListedSurvivors()
    {
        _subscriptions.Add(_root);
        _subscriptions.Add(Path.Combine(_root, "docs"));
        DrainWalks(_root);

        Assert.Equal(SubscriptionChange.Removed, _subscriptions.Remove(_root));
        DrainWalks(Path.Combine(_root, "docs"));

        Assert.Equal(new[] { Path.Combine(_root, "docs") }, _subscriptions.Folders);
        Assert.True(_index.IsCovered(Path.Combine(_root, "docs")));
        Assert.False(_index.IsCovered(Path.Combine(_root, "music")));
        Assert.Single(_index.Search("notes", 10, CancellationToken.None));
        Assert.Empty(_index.Search("song", 10, CancellationToken.None));
    }

    [Fact]
    public void RemovingACoveredEntryLeavesTheIndexAlone()
    {
        _subscriptions.Add(_root);
        _subscriptions.Add(Path.Combine(_root, "docs"));
        DrainWalks(_root);

        Assert.Equal(
            SubscriptionChange.Removed, _subscriptions.Remove(Path.Combine(_root, "docs")));
        Assert.Equal(new[] { _root }, _index.FullRoots);
        Assert.Single(_index.Search("notes", 10, CancellationToken.None));
        Assert.Equal(
            SubscriptionChange.NotListed, _subscriptions.Remove(Path.Combine(_root, "docs")));
    }

    [Fact]
    public void ARefusedAddLeavesTheListWhenPumped()
    {
        var missing = Path.Combine(_root, "no-such-folder");
        Assert.Equal(SubscriptionChange.Added, _subscriptions.Add(missing));
        Assert.Contains(missing, _subscriptions.Folders);
        DrainWalks(_root);

        _subscriptions.Pump();
        Assert.DoesNotContain(missing, _subscriptions.Folders);
        Assert.Contains(_index.DrainAnnouncements(), a => a.Contains("was not indexed"));
    }

    [Fact]
    public void StartupIndexesTheMaximalMembersOnly()
    {
        _subscriptions.Add(_root);
        _subscriptions.Add(Path.Combine(_root, "docs"));
        DrainWalks(_root);

        // A next launch: fresh index, same settings.
        using var fresh = new FileIndexService(Array.Empty<string>());
        fresh.Start();
        var again = new IndexSubscriptions(fresh, _settings);
        again.Startup();
        Poll.Until(() => fresh.IsCovered(_root), "startup to index the root");

        Assert.Equal(new[] { _root }, fresh.FullRoots);
        Assert.Single(fresh.Search("song", 10, CancellationToken.None));
    }
}
