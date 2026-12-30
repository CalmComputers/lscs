using Lightspeed.Core;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>
/// What a build does to an indexed folder, delivered the way a busy
/// watcher delivers it: late, after the disk has moved on. The index
/// here arms no watcher, so each test feeds the events itself. The
/// cases come from a cargo build under an indexed folder, which lost
/// whole subtrees and, through a rename the watcher reports with an
/// empty old name, moved the root under its own descendant - a loop
/// that filled memory every time a path was asked of it.
/// </summary>
public sealed class FileIndexChurnTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();
    private readonly List<string> _log = new();
    private readonly FileIndexService _index;

    public FileIndexChurnTests()
    {
        _sandbox.File("docs/notes.txt", "x");
        _sandbox.File("docs/deep/plan.md", "x");
        _index = new FileIndexService(new[] { _sandbox.Root }, Log) { WatchesDisk = false };
        _index.Start();
        Poll.Until(() => _index.IsReady, "the index to walk the root");
    }

    public void Dispose()
    {
        _index.Dispose();
        _sandbox.Dispose();
    }

    private void Log(string line)
    {
        lock (_log)
            _log.Add(line);
    }

    private string[] Logged()
    {
        lock (_log)
            return _log.ToArray();
    }

    private string P(string relative) => _sandbox.Path(relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Where a name is indexed: the search over the forest,
    /// which a disk listing cannot stand in for.</summary>
    private string[] Found(string name) =>
        _index.Search(name, 10, CancellationToken.None).Select(h => h.Path).ToArray();

    [Fact]
    public void AFolderMadeAndRenamedBeforeItsCreateIsReadLandsWithItsContents()
    {
        // Cargo's target: made under a temporary name, filled, renamed.
        _sandbox.File(".tmp1/CACHEDIR.TAG", "x");
        Directory.Move(P(".tmp1"), P("target"));

        _index.ObserveCreate(P(".tmp1"));
        _index.ObserveCreate(P(".tmp1/CACHEDIR.TAG"));
        _index.ObserveRename(P(".tmp1"), P("target"), ".tmp1", "target");

        Assert.True(_index.ListChildren(_sandbox.Root)!.Single(h => h.Name == "target").IsDirectory);
        Poll.Until(() => Found("CACHEDIR").Length == 1, "the folder's contents to be walked in");
        Assert.Equal(P("target/CACHEDIR.TAG"), Found("CACHEDIR").Single());
    }

    [Fact]
    public void WhatWasMadeInAFolderBeforeItWasRenamedIsWalkedIn()
    {
        // rustc's session folder: "-working" while it is written, then
        // renamed. Its creates are applied after the rename.
        _sandbox.Folder("inc/s-1-working");
        _index.ObserveCreate(P("inc"));
        Poll.Until(() => _index.IsCovered(P("inc/s-1-working"))
            && _index.ListChildren(_sandbox.Root)!.Any(h => h.Name == "inc"), "inc to land");
        _index.ObserveCreate(P("inc/s-1-working"));
        _sandbox.File("inc/s-1-working/metadata.rmeta", "x");
        Directory.Move(P("inc/s-1-working"), P("inc/s-1-done"));

        _index.ObserveCreate(P("inc/s-1-working/metadata.rmeta"));
        _index.ObserveRename(P("inc/s-1-working"), P("inc/s-1-done"), "inc\\s-1-working", "inc\\s-1-done");

        Poll.Until(() => Found("metadata").Length == 1, "the renamed folder to be walked in");
        Assert.Equal(P("inc/s-1-done/metadata.rmeta"), Found("metadata").Single());
    }

    [Fact]
    public void ARenameFromOutsideTheTreeIsAnArrival()
    {
        using var elsewhere = new IndexSandbox();
        File.Move(elsewhere.File("moved.txt", "x"), P("docs/moved.txt"));

        // What the watcher raises: no old name, so the old full path is
        // the watched folder itself.
        _index.ObserveRename(_sandbox.Root, P("docs/moved.txt"), "", "docs\\moved.txt");

        Assert.Equal(P("docs/moved.txt"), Found("moved").Single());
        Assert.Equal(P("docs/deep/plan.md"), Found("plan").Single());
        Assert.DoesNotContain(Logged(), line => line.Contains("inconsistency"));
    }

    [Fact]
    public void ARenameOutOfTheTreeIsADeparture()
    {
        using var elsewhere = new IndexSandbox();
        File.Move(P("docs/notes.txt"), elsewhere.Path("notes.txt"));

        _index.ObserveRename(P("docs/notes.txt"), _sandbox.Root, "docs\\notes.txt", "");

        Assert.Empty(Found("notes"));
        Assert.Equal(P("docs/deep/plan.md"), Found("plan").Single());
    }

    [Fact]
    public void AStaleKeyIsNeverActedOnAndTheRootIsRewalked()
    {
        // A key naming a node that is somewhere else: acted on, this
        // rename moved docs under its own descendant.
        _index.MisdirectForTest(P("gone"), P("docs"));

        _index.ApplyRename(P("gone"), P("docs/deep/gone"));

        Assert.Equal(P("docs/deep/plan.md"), Found("plan").Single());
        Assert.Contains(Logged(), line => line.StartsWith("index inconsistency: ") && line.Contains("gone"));
        Poll.Until(() => Logged().Any(line => line.StartsWith("recovered")), "the root to be rewalked");
        Assert.Equal(P("docs/deep/plan.md"), Found("plan").Single());
    }

    [Fact]
    public void EventsLostDuringARewalkAreARewalkOfTheirOwn()
    {
        // The buffer overflows again while the first overflow is being
        // put right: what this walk missed, nothing else will tell of.
        var walks = 0;
        _index.WalkLandedForTest = root =>
        {
            if (++walks > 1) return;
            _sandbox.File("docs/missed.txt", "x");
            _index.BeginRecovery(root);
        };
        _index.BeginRecovery(_sandbox.Root);
        Poll.Until(() => Found("missed").Length == 1, "the second rewalk");
        Assert.Equal(P("docs/missed.txt"), Found("missed").Single());
    }

    [Fact]
    public void TombstonesDoNotOutgrowTheLiving()
    {
        // A build directory filled and emptied all day: every removal
        // leaves a tombstone, and they are compacted away once they
        // outnumber what is alive.
        for (var round = 0; round < 20_000; round++)
        {
            var path = P($"docs/t{round}.o");
            _index.ApplyCreate(path, isDirectory: false);
            _index.ApplyRemove(path);
        }
        Assert.True(_index.NodeCountForTest < 10_000, $"{_index.NodeCountForTest} nodes held");
        Assert.Equal(P("docs/deep/plan.md"), Found("plan").Single());
    }
}
