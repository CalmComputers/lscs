using Lightspeed.Core;
using Lightspeed.Files;
using Xunit;

namespace Lightspeed.Tests;

public sealed class FileIndexServiceTests : IDisposable
{
    private readonly string _root;

    public FileIndexServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "lightspeed-index-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "docs", "deep"));
        Directory.CreateDirectory(Path.Combine(_root, "music"));
        File.WriteAllText(Path.Combine(_root, "docs", "notes.txt"), "x");
        File.WriteAllText(Path.Combine(_root, "docs", "deep", "plan.md"), "x");
        File.WriteAllText(Path.Combine(_root, "music", "song.ogg"), "x");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private FileIndexService BuiltIndex()
    {
        var index = new FileIndexService(new[] { _root });
        index.Start();
        for (var i = 0; i < 500 && !index.IsReady; i++)
            Thread.Sleep(10);
        Assert.True(index.IsReady);
        return index;
    }

    [Fact]
    public void AFileBornBetweenWalkAndSpliceIsStillSeen()
    {
        // Regression: the watcher used to arm only after the walk
        // landed, so a file created in that window was never indexed —
        // and the enumerated root then served the stale listing
        // forever. The watcher now arms first and buffers across the
        // splice, so the create replays; the seam below runs exactly
        // inside the old blind spot.
        var index = new FileIndexService(new[] { _root });
        index.WalkLandedForTest = _ =>
            File.WriteAllText(Path.Combine(_root, "latecomer.txt"), "x");
        using (index)
        {
            index.Start();
            for (var i = 0; i < 500 && !index.IsReady; i++)
                Thread.Sleep(10);
            Assert.True(index.IsReady);

            // The watcher's delivery is asynchronous; it must land,
            // not merely may.
            var seen = false;
            for (var i = 0; i < 500 && !seen; i++)
            {
                seen = index.ListChildren(_root)?
                    .Any(hit => hit.Name == "latecomer.txt") ?? false;
                if (!seen)
                    Thread.Sleep(10);
            }
            Assert.True(seen, "latecomer.txt never appeared in the listing");
        }
    }

    [Fact]
    public void BuildsAndAnnouncesReadiness()
    {
        using var index = BuiltIndex();
        var announcement = Assert.Single(index.DrainAnnouncements());
        // The old-Lightspeed shape: "<root> indexed, <count> files."
        Assert.Contains(_root, announcement);
        Assert.Contains("indexed, 3 files.", announcement);
        Assert.Empty(index.DrainAnnouncements());
    }

    [Fact]
    public void EachRootAnnouncesAsItLands()
    {
        var second = Path.Combine(
            Path.GetTempPath(), "lightspeed-index2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(second);
        File.WriteAllText(Path.Combine(second, "solo.txt"), "x");
        try
        {
            using var index = new FileIndexService(new[] { _root, second });
            index.Start();
            var announcements = new List<string>();
            for (var i = 0; i < 500 && announcements.Count < 2; i++)
            {
                announcements.AddRange(index.DrainAnnouncements());
                Thread.Sleep(10);
            }
            Assert.Equal(2, announcements.Count);
            Assert.Contains(_root, announcements[0]);
            Assert.Contains(second, announcements[1]);
            Assert.Contains("indexed, 1 file.", announcements[1]);

            // Both forests answer queries after the second lands.
            Assert.Single(index.Search("solo", 10, CancellationToken.None));
            Assert.Single(index.Search("notes", 10, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(second, recursive: true);
        }
    }

    [Fact]
    public void SearchFindsBySubstringAnywhere()
    {
        using var index = BuiltIndex();
        var hits = index.Search("otes", 10, CancellationToken.None);
        var hit = Assert.Single(hits);
        Assert.Equal("notes.txt", hit.Name);
        Assert.Equal(Path.Combine(_root, "docs", "notes.txt"), hit.Path);
        Assert.False(hit.IsDirectory);
    }

    [Fact]
    public void SearchFallsBackToFuzzyWhenSubstringFindsNothing()
    {
        using var index = BuiltIndex();
        // "pln" is not a substring of anything, but is a subsequence
        // of plan.md.
        var hits = index.Search("pln", 10, CancellationToken.None);
        Assert.Contains(hits, h => h.Name == "plan.md");
    }

    [Fact]
    public void ScopedSearchOnlyCountsTheSubtree()
    {
        using var index = BuiltIndex();
        var scoped = index.Search("notes", 10, CancellationToken.None,
            underDirectory: Path.Combine(_root, "docs"));
        Assert.Single(scoped);
        var elsewhere = index.Search("notes", 10, CancellationToken.None,
            underDirectory: Path.Combine(_root, "music"));
        Assert.Empty(elsewhere);
        var unknown = index.Search("notes", 10, CancellationToken.None,
            underDirectory: Path.Combine(_root, "nowhere"));
        Assert.Empty(unknown);
    }

    [Fact]
    public void ListChildrenReflectsTheTree()
    {
        using var index = BuiltIndex();
        var children = index.ListChildren(Path.Combine(_root, "docs"))!;
        Assert.Equal(2, children.Count);
        Assert.Contains(children, c => c.Name == "deep" && c.IsDirectory);
        Assert.Contains(children, c => c.Name == "notes.txt" && !c.IsDirectory);
        Assert.Null(index.ListChildren(Path.Combine(_root, "nowhere")));
    }

    [Fact]
    public void LookupDistinguishesFilesDirectoriesAndMissing()
    {
        using var index = BuiltIndex();
        Assert.Equal(PathState.Directory, index.Lookup(Path.Combine(_root, "music")));
        Assert.Equal(PathState.File, index.Lookup(Path.Combine(_root, "docs", "notes.txt")));
        Assert.Equal(PathState.Missing, index.Lookup(Path.Combine(_root, "docs", "gone.txt")));
    }

    [Fact]
    public void WriteThroughCreateRemoveRename()
    {
        using var index = BuiltIndex();
        var fresh = Path.Combine(_root, "docs", "fresh.txt");
        index.ApplyCreate(fresh, isDirectory: false);
        Assert.Equal(PathState.File, index.Lookup(fresh));

        index.ApplyRename(fresh, Path.Combine(_root, "docs", "renamed.txt"));
        Assert.Equal(PathState.Missing, index.Lookup(fresh));
        Assert.Single(index.Search("renamed", 10, CancellationToken.None));

        index.ApplyRemove(Path.Combine(_root, "docs", "renamed.txt"));
        Assert.Empty(index.Search("renamed", 10, CancellationToken.None));
    }

    [Fact]
    public void DirectoryRenameCarriesTheWholeSubtree()
    {
        using var index = BuiltIndex();
        // The disk moves too: ListChildren consults it for anything
        // outside the forest, so a stale old path must really be gone.
        Directory.Move(Path.Combine(_root, "docs"), Path.Combine(_root, "papers"));
        index.ApplyRename(Path.Combine(_root, "docs"), Path.Combine(_root, "papers"));

        Assert.Equal(PathState.Directory, index.Lookup(Path.Combine(_root, "papers")));
        Assert.Equal(PathState.Directory, index.Lookup(Path.Combine(_root, "papers", "deep")));
        var hit = Assert.Single(index.Search("notes", 10, CancellationToken.None));
        Assert.Equal(Path.Combine(_root, "papers", "notes.txt"), hit.Path);
        Assert.Null(index.ListChildren(Path.Combine(_root, "docs")));
    }

    [Fact]
    public void RemovedDirectoriesTombstoneTheirDescendants()
    {
        using var index = BuiltIndex();
        index.ApplyRemove(Path.Combine(_root, "docs"));

        Assert.Empty(index.Search("notes", 10, CancellationToken.None));
        Assert.Empty(index.Search("plan", 10, CancellationToken.None));
        Assert.Equal(PathState.Missing, index.Lookup(Path.Combine(_root, "docs")));
        var remaining = index.ListChildren(_root)!;
        Assert.DoesNotContain(remaining, c => c.Name == "docs");
    }

    [Fact]
    public void RecoverRebuildsARootSilently()
    {
        using var index = BuiltIndex();
        index.DrainAnnouncements();
        // Break watching, then change the tree behind the index's
        // back — the situation a watcher error leaves us in.
        index.DisposeWatcher(_root);
        File.WriteAllText(Path.Combine(_root, "music", "appeared.txt"), "x");
        File.Delete(Path.Combine(_root, "docs", "notes.txt"));
        Assert.Empty(index.Search("appeared", 10, CancellationToken.None));

        index.Recover(_root);

        Assert.Single(index.Search("appeared", 10, CancellationToken.None));
        Assert.Empty(index.Search("notes", 10, CancellationToken.None));
        // Exactly one hit — the old forest is gone, not shadowed.
        Assert.Single(index.Search("song", 10, CancellationToken.None));
        Assert.Empty(index.DrainAnnouncements());
    }

    [Fact]
    public void ARootThatVanishedAnnouncesDroppedOnce()
    {
        var doomed = Path.Combine(
            Path.GetTempPath(), "lightspeed-drop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(doomed);
        File.WriteAllText(Path.Combine(doomed, "gone.txt"), "x");
        using var index = new FileIndexService(new[] { doomed });
        index.Start();
        for (var i = 0; i < 500 && !index.IsReady; i++)
            Thread.Sleep(10);
        index.DrainAnnouncements();

        index.DisposeWatcher(doomed);
        Directory.Delete(doomed, recursive: true);
        index.Recover(doomed);

        var announcement = Assert.Single(index.DrainAnnouncements());
        Assert.Equal($"{doomed} was dropped.", announcement);
        Assert.Empty(index.Search("gone", 10, CancellationToken.None));

        // A second recovery of the already-dropped root says nothing.
        index.Recover(doomed);
        Assert.Empty(index.DrainAnnouncements());
    }

    // ── The subscription model: shallow fill, coverage, triage ──

    private FileIndexService EmptyIndex(Action<string>? log = null)
    {
        var index = new FileIndexService(Array.Empty<string>(), log);
        index.Start();
        for (var i = 0; i < 500 && !index.IsReady; i++)
            Thread.Sleep(10);
        return index;
    }

    private static IndexOutcome Ensure(
        FileIndexService index, string root, bool announce = true)
    {
        var task = index.EnsureIndexed(root, announce);
        Assert.True(task.Wait(TimeSpan.FromSeconds(10)), "walk never completed");
        return task.Result;
    }

    [Fact]
    public void BrowsingFillsShallowlyAndCaches()
    {
        using var index = EmptyIndex();
        var listing = index.ListChildren(_root);
        Assert.NotNull(listing);
        Assert.Contains(listing!, e => e.Name == "docs" && e.IsDirectory);
        Assert.Contains(listing!, e => e.Name == "music" && e.IsDirectory);

        // One level only: the crumb's own children are known names,
        // their contents are not.
        Assert.Equal(PathState.Directory, index.Lookup(Path.Combine(_root, "docs")));
        Assert.Equal(PathState.Unknown, index.Lookup(Path.Combine(_root, "docs", "notes.txt")));
        // Absence IS a verdict where the fill listed everything.
        Assert.Equal(PathState.Missing, index.Lookup(Path.Combine(_root, "ghost.txt")));

        // Crumbs are never search-eligible.
        Assert.Empty(index.Search("docs", 10, CancellationToken.None));

        // Cached: no watcher covers a crumb, so an outside change is
        // invisible until something re-walks it.
        File.WriteAllText(Path.Combine(_root, "late.txt"), "x");
        Assert.DoesNotContain(index.ListChildren(_root)!, e => e.Name == "late.txt");
    }

    [Fact]
    public void FreeStandingCrumbsLinkIntoTheirParentsFill()
    {
        using var index = EmptyIndex();
        // Deep first: a free-standing fragment.
        Assert.NotNull(index.ListChildren(Path.Combine(_root, "docs")));
        // Parent fill links the fragment instead of duplicating it.
        var top = index.ListChildren(_root)!;
        Assert.Single(top, e => e.Name == "docs");
        var docs = index.ListChildren(Path.Combine(_root, "docs"))!;
        Assert.Contains(docs, e => e.Name == "notes.txt");
        Assert.Equal(PathState.Directory, index.Lookup(Path.Combine(_root, "docs", "deep")));
    }

    [Fact]
    public void EnsureIndexedGrantsCoverageAndSearch()
    {
        using var index = EmptyIndex();
        Assert.False(index.IsCovered(_root));

        Assert.Equal(IndexOutcome.Indexed, Ensure(index, _root));
        Assert.True(index.IsCovered(_root));
        Assert.True(index.IsCovered(Path.Combine(_root, "docs")));
        Assert.Single(index.Search("notes", 10, CancellationToken.None));
        var announcement = Assert.Single(index.DrainAnnouncements());
        Assert.Contains("indexed, 3 files.", announcement);

        Assert.Equal(IndexOutcome.AlreadyCovered, Ensure(index, Path.Combine(_root, "docs")));
    }

    [Fact]
    public void ABroaderRootAbsorbsNarrowerOnes()
    {
        using var index = EmptyIndex();
        Assert.Equal(IndexOutcome.Indexed, Ensure(index, Path.Combine(_root, "docs")));
        Assert.Single(index.Search("notes", 10, CancellationToken.None));
        Assert.Empty(index.Search("song", 10, CancellationToken.None));

        Assert.Equal(IndexOutcome.Indexed, Ensure(index, _root));
        Assert.Equal(new[] { _root }, index.FullRoots);
        // No duplicates from the absorbed forest.
        Assert.Single(index.Search("notes", 10, CancellationToken.None));
        Assert.Single(index.Search("song", 10, CancellationToken.None));
    }

    [Fact]
    public void CrumbsAreAbsorbedByAFullWalk()
    {
        using var index = EmptyIndex();
        Assert.NotNull(index.ListChildren(_root));

        Assert.Equal(IndexOutcome.Indexed, Ensure(index, _root));
        Assert.Equal(2, index.ListChildren(_root)!.Count);
        Assert.Single(index.Search("plan", 10, CancellationToken.None));
    }

    [Fact]
    public void AWalkDrowningInErrorsIsRefused()
    {
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var index = EmptyIndex(lines.Enqueue);
        var missing = Path.Combine(_root, "no-such-folder");

        Assert.Equal(IndexOutcome.Refused, Ensure(index, missing));
        Assert.False(index.IsCovered(missing));
        var announcement = Assert.Single(index.DrainAnnouncements());
        Assert.Contains("was not indexed", announcement);
        Assert.Contains(lines, l => l.Contains("refused") && l.Contains("no-such-folder"));
    }

    [Fact]
    public void SuccessfulWalksAreLogged()
    {
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var index = EmptyIndex(lines.Enqueue);
        Ensure(index, _root);
        Assert.Contains(lines, l => l.Contains("indexed") && l.Contains("3 files"));
    }

    [Fact]
    public void RemoveRootDropsCoverageButBrowsingSurvives()
    {
        using var index = EmptyIndex();
        Ensure(index, _root);
        Assert.True(index.RemoveRoot(_root));

        Assert.False(index.IsCovered(_root));
        Assert.Empty(index.Search("notes", 10, CancellationToken.None));
        Assert.Empty(index.FullRoots);
        // Browsing shrugs: the next listing is a fresh shallow fill.
        Assert.Contains(index.ListChildren(_root)!, e => e.Name == "docs");
        Assert.False(index.RemoveRoot(_root));
    }

    [Fact]
    public void TheWatcherPicksUpOutsideChanges()
    {
        using var index = BuiltIndex();
        File.WriteAllText(Path.Combine(_root, "music", "watched.flac"), "x");

        for (var i = 0; i < 500; i++)
        {
            if (index.Search("watched", 10, CancellationToken.None).Count > 0)
                return;
            Thread.Sleep(10);
        }
        Assert.Fail("the watcher never indexed the new file");
    }
}
