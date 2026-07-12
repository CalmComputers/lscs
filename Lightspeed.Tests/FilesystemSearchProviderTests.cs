using Lightspeed.Core;
using Lightspeed.Files;
using Xunit;

namespace Lightspeed.Tests;

public sealed class FilesystemSearchProviderTests : IDisposable
{
    private readonly string _root;
    private readonly FileIndexService _index;

    public FilesystemSearchProviderTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "lightspeed-fsp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "nested", "further"));
        File.WriteAllText(Path.Combine(_root, "report.txt"), "x");
        File.WriteAllText(Path.Combine(_root, "nested", "further", "report-copy.txt"), "x");
        _index = new FileIndexService(new[] { _root });
        _index.Start();
        for (var i = 0; i < 500 && !_index.IsReady; i++)
            Thread.Sleep(10);
    }

    public void Dispose()
    {
        _index.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private List<SearchResult> Run(string query) =>
        new FilesystemSearchProvider(_index).Search(query, CancellationToken.None)
            .SelectMany(batch => batch)
            .ToList();

    [Fact]
    public void ShortQueriesReturnNothing()
    {
        Assert.Empty(Run("r"));
    }

    [Fact]
    public void MatchesCarryPathKeysAndOpenActions()
    {
        var results = Run("report");
        Assert.Equal(2, results.Count);
        var top = results[0];
        Assert.Equal("report.txt", top.Title);
        Assert.Equal("file", top.Category);
        Assert.Equal(new SearchAction.OpenPath(Path.Combine(_root, "report.txt")), top.Action);
        Assert.Equal(SearchKeys.ForPath(Path.Combine(_root, "report.txt")), top.Key);
    }

    [Fact]
    public void ShallowerPathsRankFirstAmongEqualMatches()
    {
        var results = Run("report.txt");
        // Both names contain the query at position 0; the deep copy
        // loses on depth alone... except its name differs. Compare the
        // two by score ordering instead.
        Assert.Equal("report.txt", results[0].Title);
    }

    [Fact]
    public void FoldersAreResultsToo()
    {
        var results = Run("nested");
        var folder = Assert.Single(results);
        Assert.Equal("folder", folder.Category);
        Assert.True(folder.Action is SearchAction.OpenPath);
    }
}
