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
    public void BuildsAndAnnouncesReadiness()
    {
        using var index = BuiltIndex();
        Assert.Contains(index.DrainAnnouncements(), a => a.Contains("Indexed"));
        Assert.Empty(index.DrainAnnouncements());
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
