using Lightspeed.Core;
using Lightspeed.Files;
using Xunit;

namespace Lightspeed.Tests;

public sealed class FileIndexServiceTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();
    private readonly string _root;

    public FileIndexServiceTests()
    {
        _root = _sandbox.Root;
        _sandbox.File("docs/notes.txt", "x");
        _sandbox.File("docs/deep/plan.md", "x");
        _sandbox.File("music/song.ogg", "x");
    }

    public void Dispose() => _sandbox.Dispose();

    /// <summary>The index over the sandbox, walked and ready.</summary>
    private FileIndexService BuiltIndex() => _sandbox.Index;

    /// <summary>Real time until a condition holds - for work the index
    /// does on its own threads (a walk, the watcher) - or a failure
    /// naming what never happened.</summary>
    [Fact]
    public void AFileBornBetweenWalkAndSpliceIsStillSeen()
    {
        // Regression: the watcher used to arm only after the walk
        // landed, so a file created in that window was never indexed -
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
            Poll.Until(() => index.IsReady, "the index to walk the root");

            // The watcher's delivery is asynchronous; it must land,
            // not merely may.
            Poll.Until(
                () => index.ListChildren(_root)?.Any(hit => hit.Name == "latecomer.txt") ?? false,
                "latecomer.txt to appear in the listing");
        }
    }

    [Fact]
    public void BuildsAndAnnouncesReadiness()
    {
        var index = BuiltIndex();
        var announcement = Assert.Single(index.DrainAnnouncements());
        // The old-Lightspeed shape: "<root> indexed, <count> files."
        Assert.Contains(_root, announcement);
        Assert.Contains("indexed, 3 files.", announcement);
        Assert.Empty(index.DrainAnnouncements());
    }

    [Fact]
    public void EachRootAnnouncesAsItLands()
    {
        using var other = new IndexSandbox();
        other.File("solo.txt", "x");
        using var index = new FileIndexService(new[] { _root, other.Root });
        index.Start();
        var announcements = new List<string>();
        Poll.Until(() =>
        {
            announcements.AddRange(index.DrainAnnouncements());
            return announcements.Count >= 2;
        }, "both roots to announce");
        Assert.Equal(2, announcements.Count);
        Assert.Contains(_root, announcements[0]);
        Assert.Contains(other.Root, announcements[1]);
        Assert.Contains("indexed, 1 file.", announcements[1]);

        // Both forests answer queries after the second lands.
        Assert.Single(index.Search("solo", 10, CancellationToken.None));
        Assert.Single(index.Search("notes", 10, CancellationToken.None));
    }

    [Fact]
    public void SearchFindsBySubstringAnywhere()
    {
        var index = BuiltIndex();
        var hits = index.Search("otes", 10, CancellationToken.None);
        var hit = Assert.Single(hits);
        Assert.Equal("notes.txt", hit.Name);
        Assert.Equal(Path.Combine(_root, "docs", "notes.txt"), hit.Path);
        Assert.False(hit.IsDirectory);
    }

    [Fact]
    public void SearchFallsBackToFuzzyWhenSubstringFindsNothing()
    {
        var index = BuiltIndex();
        // "pln" is not a substring of anything, but is a subsequence
        // of plan.md.
        var hits = index.Search("pln", 10, CancellationToken.None);
        Assert.Contains(hits, h => h.Name == "plan.md");
    }

    [Fact]
    public void ScopedSearchOnlyCountsTheSubtree()
    {
        var index = BuiltIndex();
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
        var index = BuiltIndex();
        var children = index.ListChildren(Path.Combine(_root, "docs"))!;
        Assert.Equal(2, children.Count);
        Assert.Contains(children, c => c.Name == "deep" && c.IsDirectory);
        Assert.Contains(children, c => c.Name == "notes.txt" && !c.IsDirectory);
        Assert.Null(index.ListChildren(Path.Combine(_root, "nowhere")));
    }

    [Fact]
    public void LookupDistinguishesFilesDirectoriesAndMissing()
    {
        var index = BuiltIndex();
        Assert.Equal(PathState.Directory, index.Lookup(Path.Combine(_root, "music")));
        Assert.Equal(PathState.File, index.Lookup(Path.Combine(_root, "docs", "notes.txt")));
        Assert.Equal(PathState.Missing, index.Lookup(Path.Combine(_root, "docs", "gone.txt")));
    }

    [Fact]
    public void ListingsAndHitsCarryTheFiguresTheWalkSaw()
    {
        var index = BuiltIndex();
        var notes = new FileInfo(Path.Combine(_root, "docs", "notes.txt"));

        var listed = Assert.Single(index.ListChildren(Path.Combine(_root, "docs"))!,
            e => e.Name == "notes.txt");
        Assert.Equal(1, listed.Size);
        Assert.Equal(notes.LastWriteTimeUtc, listed.Modified);
        Assert.Equal(notes.CreationTimeUtc, listed.Created);
        var folder = Assert.Single(index.ListChildren(_root)!, e => e.Name == "docs");
        Assert.Null(folder.Size);
        Assert.NotNull(folder.Modified);

        var hit = Assert.Single(index.Search("notes", 10, CancellationToken.None));
        Assert.Equal(1, hit.Size);
        Assert.Equal(notes.LastWriteTimeUtc, hit.Modified);
    }

    [Fact]
    public void AWriteThroughLandsWithItsFigures()
    {
        using var index = EmptyIndex();
        Ensure(index, _root);
        index.DisposeWatcher(_root);
        var fresh = _sandbox.File("docs/fresh.txt", "seven b");
        index.ApplyCreate(fresh, isDirectory: false);

        var hit = Assert.Single(index.Search("fresh", 10, CancellationToken.None));
        Assert.Equal(7, hit.Size);
        Assert.Equal(new FileInfo(fresh).LastWriteTimeUtc, hit.Modified);
    }

    [Fact]
    public void TheWatcherKeepsTheFiguresTrue()
    {
        var index = BuiltIndex();
        var notes = Path.Combine(_root, "docs", "notes.txt");
        // Several writes in quick succession: one restat when the
        // window closes, and the figures are the last write's.
        for (var i = 0; i < 5; i++)
            File.AppendAllText(notes, "y");

        Poll.Until(
            () => index.ListChildren(Path.Combine(_root, "docs"))!
                .Single(e => e.Name == "notes.txt").Size == 6,
            "the watcher to restat notes.txt");
        Assert.Equal((8L, 3, 3), index.SubtreeTotals(_root));
        var hit = Assert.Single(index.Search("notes", 10, CancellationToken.None));
        Assert.Equal(new FileInfo(notes).LastWriteTimeUtc, hit.Modified);
    }

    [Fact]
    public void SubtreeTotalsAnswerOnlyForFullCoverage()
    {
        using var index = EmptyIndex();
        // A crumb: one level known, nothing below it.
        Assert.NotNull(index.ListChildren(_root));
        Assert.Null(index.SubtreeTotals(_root));

        Ensure(index, _root);
        Assert.Equal((3L, 3, 3), index.SubtreeTotals(_root));
        Assert.Equal((2L, 2, 1), index.SubtreeTotals(Path.Combine(_root, "docs")));
        Assert.Null(index.SubtreeTotals(Path.Combine(_root, "nowhere")));
        Assert.Null(index.SubtreeTotals("nas:/music"));
    }

    [Fact]
    public void WriteThroughCreateRemoveRename()
    {
        var index = BuiltIndex();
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
        var index = BuiltIndex();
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

    /// <summary>A tree the sandbox does not watch, to move into it.</summary>
    private static string ArrivingTree(IndexSandbox home)
    {
        home.File("arrival/inner/leaf.txt", "x");
        home.File("arrival/top.txt", "x");
        return Path.Combine(home.Root, "arrival");
    }

    [Fact]
    public void AFolderMovedInListsAtOnceAndSearchesWhenItsFillLands()
    {
        var index = BuiltIndex();
        using var elsewhere = new IndexSandbox();
        var arrived = Path.Combine(_root, "arrival");
        Directory.Move(ArrivingTree(elsewhere), arrived);
        index.ApplyCreate(arrived, isDirectory: true);

        // The patch is synchronous: the folder is in its parent's
        // listing before any walk, and its contents are honestly
        // Unknown rather than Missing.
        Assert.Contains(index.ListChildren(_root)!, e => e.Name == "arrival" && e.IsDirectory);
        Assert.NotEqual(PathState.Missing, index.Lookup(Path.Combine(arrived, "top.txt")));

        // The walk lands on the builder thread and search sees the
        // whole tree.
        Poll.Until(
            () => index.Search("leaf", 10, CancellationToken.None).Count == 1,
            "the moved-in folder's fill to land");
        Assert.Equal(PathState.File, index.Lookup(Path.Combine(arrived, "inner", "leaf.txt")));
        Assert.Equal(PathState.Missing, index.Lookup(Path.Combine(arrived, "ghost.txt")));
    }

    [Fact]
    public void AMoveWithinTheForestCarriesTheSubtreeWithoutTouchingTheDisk()
    {
        using var index = EmptyIndex();
        Ensure(index, _root);
        index.DisposeWatcher(_root);
        // The disk goes elsewhere entirely: only memory can answer
        // for the destination.
        Directory.Move(Path.Combine(_root, "docs"), Path.Combine(_root, "music", "docs"));
        index.ApplyRename(Path.Combine(_root, "docs"), Path.Combine(_root, "music", "docs"));

        var hit = Assert.Single(index.Search("plan", 10, CancellationToken.None));
        Assert.Equal(Path.Combine(_root, "music", "docs", "deep", "plan.md"), hit.Path);
        Assert.Equal(PathState.Missing, index.Lookup(Path.Combine(_root, "docs")));
        Assert.Equal(PathState.Directory,
            index.Lookup(Path.Combine(_root, "music", "docs", "deep")));
        Assert.Contains(index.ListChildren(Path.Combine(_root, "music"))!, e => e.Name == "docs");
    }

    [Fact]
    public void ChangesDuringASubtreeWalkReplayAfterItsSplice()
    {
        var index = BuiltIndex();
        using var elsewhere = new IndexSandbox();
        var arrived = Path.Combine(_root, "arrival");
        // Inside the window between the walk's enumeration and its
        // splice: one change the watcher reports, one the UI writes
        // through. Both are held and replayed, so neither is wiped by
        // the splice.
        index.SubtreeWalkedForTest = _ =>
        {
            File.WriteAllText(Path.Combine(arrived, "inner", "watched.txt"), "x");
            File.WriteAllText(Path.Combine(arrived, "written.txt"), "x");
            index.ApplyCreate(Path.Combine(arrived, "written.txt"), isDirectory: false);
        };
        Directory.Move(ArrivingTree(elsewhere), arrived);
        index.ApplyCreate(arrived, isDirectory: true);

        Poll.Until(
            () => index.Search("watched", 10, CancellationToken.None).Count == 1
                && index.Search("written", 10, CancellationToken.None).Count == 1,
            "the changes made mid-walk to be indexed");
        Assert.Single(index.Search("leaf", 10, CancellationToken.None));
    }

    [Fact]
    public void AFolderRenamedMidWalkLandsUnderItsNewName()
    {
        using var index = EmptyIndex();
        Ensure(index, _root);
        index.DisposeWatcher(_root);
        using var elsewhere = new IndexSandbox();
        var arrived = Path.Combine(_root, "arrival");
        var renamed = Path.Combine(_root, "renamed");
        var walks = 0;
        index.SubtreeWalkedForTest = _ =>
        {
            // The walk by the old name is thrown away and done again.
            if (++walks > 1) return;
            Directory.Move(arrived, renamed);
            index.ApplyRename(arrived, renamed);
            // The new name does not wait for the walk, and neither does
            // what is made under it now.
            Assert.Contains(index.ListChildren(_root)!, e => e.Name == "renamed");
            Assert.DoesNotContain(index.ListChildren(_root)!, e => e.Name == "arrival");
            File.WriteAllText(Path.Combine(renamed, "later.txt"), "x");
            index.ObserveCreate(Path.Combine(renamed, "later.txt"));
        };
        Directory.Move(ArrivingTree(elsewhere), arrived);
        index.ApplyCreate(arrived, isDirectory: true);

        Poll.Until(
            () => index.Search("leaf", 10, CancellationToken.None).Count == 1,
            "the fill to land");
        var hit = Assert.Single(index.Search("leaf", 10, CancellationToken.None));
        Assert.Equal(Path.Combine(renamed, "inner", "leaf.txt"), hit.Path);
        Assert.Equal(PathState.Missing, index.Lookup(arrived));
        Assert.Single(index.Search("later", 10, CancellationToken.None));
        Assert.Equal(2, walks);
    }

    [Fact]
    public void AFolderRemovedMidWalkIsGoneAtOnceAndForGood()
    {
        using var index = EmptyIndex();
        Ensure(index, _root);
        index.DisposeWatcher(_root);
        using var elsewhere = new IndexSandbox();
        var arrived = Path.Combine(_root, "arrival");
        using var removed = new ManualResetEventSlim();
        index.SubtreeWalkedForTest = _ =>
        {
            Directory.Delete(arrived, recursive: true);
            index.ApplyRemove(arrived);
            Assert.DoesNotContain(index.ListChildren(_root)!, e => e.Name == "arrival");
            removed.Set();
        };
        Directory.Move(ArrivingTree(elsewhere), arrived);
        index.ApplyCreate(arrived, isDirectory: true);
        Assert.True(removed.Wait(5000), "the folder was never walked");
        // Serial with the fill, so it has ended.
        Ensure(index, _root);
        Assert.Empty(index.Search("leaf", 10, CancellationToken.None));
        Assert.Equal(PathState.Missing, index.Lookup(arrived));
    }

    [Fact]
    public void AFolderBeingWalkedKeepsTheIdentityOfWhatWasBrowsed()
    {
        using var index = EmptyIndex();
        Ensure(index, _root);
        index.DisposeWatcher(_root);
        using var elsewhere = new IndexSandbox();
        var arrived = Path.Combine(_root, "arrival");
        long Id() => index.ListChildren(arrived)!.Single(e => e.Name == "top.txt").Id;
        long before = 0;
        index.SubtreeWalkedForTest = _ => before = Id();
        Directory.Move(ArrivingTree(elsewhere), arrived);
        index.ApplyCreate(arrived, isDirectory: true);
        // Listing it is one level; the walk is still owed.
        Poll.Until(() => index.Search("leaf", 10, CancellationToken.None).Count == 1, "the fill to land");
        Assert.Equal(before, Id());
    }

    [Fact]
    public void RemovedDirectoriesTombstoneTheirDescendants()
    {
        var index = BuiltIndex();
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
        var index = BuiltIndex();
        index.DrainAnnouncements();
        // Break watching, then change the tree behind the index's
        // back - the situation a watcher error leaves us in.
        index.DisposeWatcher(_root);
        File.WriteAllText(Path.Combine(_root, "music", "appeared.txt"), "x");
        File.Delete(Path.Combine(_root, "docs", "notes.txt"));
        Assert.Empty(index.Search("appeared", 10, CancellationToken.None));

        index.Recover(_root);

        Assert.Single(index.Search("appeared", 10, CancellationToken.None));
        Assert.Empty(index.Search("notes", 10, CancellationToken.None));
        // Exactly one hit - the old forest is gone, not shadowed.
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
        Poll.Until(() => index.IsReady, "the index to walk the doomed root");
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

    // -- The subscription model: shallow fill, coverage, triage --

    private static FileIndexService EmptyIndex(Action<string>? log = null)
    {
        var index = new FileIndexService(Array.Empty<string>(), log);
        index.Start();
        Poll.Until(() => index.IsReady, "the empty index to become ready");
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
    public void ARefreshKeepsTheNodesOfEntriesStillThereEvenRenamed()
    {
        // Creation times are stamped coarsely, so the sandbox can give
        // docs and music the same one - and a time that names two
        // entries matches neither. Apart, the match is the case under
        // test rather than a coin toss.
        Directory.SetCreationTimeUtc(Path.Combine(_root, "music"),
            Directory.GetCreationTimeUtc(Path.Combine(_root, "docs")).AddSeconds(-10));
        using var index = EmptyIndex();
        var docs = Assert.Single(index.ListChildren(_root)!, e => e.Name == "docs");
        var music = Assert.Single(index.ListChildren(_root)!, e => e.Name == "music");
        // The crumb below docs, which a refresh of the root must not
        // throw away with the rename.
        Assert.NotNull(index.ListChildren(Path.Combine(_root, "docs")));
        Assert.Equal(PathState.File, index.Lookup(Path.Combine(_root, "docs", "notes.txt")));

        Directory.Move(Path.Combine(_root, "docs"), Path.Combine(_root, "papers"));
        Directory.Delete(Path.Combine(_root, "music"), recursive: true);
        _sandbox.File("fresh.txt", "x");
        Assert.True(index.Refresh(_root));

        var listing = index.ListChildren(_root)!;
        // Matched by creation time: the same node, under its new name,
        // with its subtree re-keyed beneath it.
        var papers = Assert.Single(listing, e => e.Name == "papers");
        Assert.Equal(docs.Id, papers.Id);
        Assert.Equal(PathState.File, index.Lookup(Path.Combine(_root, "papers", "notes.txt")));
        Assert.Equal(PathState.Missing, index.Lookup(Path.Combine(_root, "docs")));
        // Gone is gone, new is new.
        Assert.DoesNotContain(listing, e => e.Id == music.Id);
        Assert.Contains(listing, e => e.Name == "fresh.txt");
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
    public void ARecoveredRootStaysInItsParentsListing()
    {
        using var index = EmptyIndex();
        var docs = Path.Combine(_root, "docs");
        Ensure(index, docs);
        // The parent is a crumb, listed after the root landed.
        Assert.Contains(index.ListChildren(_root)!, e => e.Name == "docs");

        index.Recover(docs);

        Assert.Contains(index.ListChildren(_root)!, e => e.Name == "docs");
        Assert.Contains(index.ListChildren(docs)!, e => e.Name == "notes.txt");
        Assert.Single(index.Search("notes", 10, CancellationToken.None));
    }

    [Fact]
    public void ARemovedRootStaysInItsParentsListing()
    {
        using var index = EmptyIndex();
        var docs = Path.Combine(_root, "docs");
        Ensure(index, docs);
        Assert.Contains(index.ListChildren(_root)!, e => e.Name == "docs");

        Assert.True(index.RemoveRoot(docs));

        // The folder is still on the disk; only its coverage went.
        Assert.Contains(index.ListChildren(_root)!, e => e.Name == "docs");
    }

    [Fact]
    public void TheWatcherPicksUpOutsideChanges()
    {
        var index = BuiltIndex();
        _sandbox.File("music/watched.flac", "x");

        Poll.Until(
            () => index.Search("watched", 10, CancellationToken.None).Count > 0,
            "the watcher to index the new file");
    }
}
