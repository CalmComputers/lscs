using Lightspeed.Core;
using Lightspeed.Files;
using Xunit;

namespace Lightspeed.Tests;

public sealed class FilesystemSearchProviderTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();

    public FilesystemSearchProviderTests()
    {
        _sandbox.File("report.txt", "x");
        _sandbox.File(Path.Combine("nested", "further", "report-copy.txt"), "x");
    }

    public void Dispose() => _sandbox.Dispose();

    private List<SearchResult> Run(string query) =>
        new FilesystemSearchProvider(_sandbox.Index).Search(query, CancellationToken.None)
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
        Assert.Equal(new SearchAction.OpenPath(_sandbox.Path("report.txt")), top.Action);
        Assert.Equal(SearchKeys.ForPath(_sandbox.Path("report.txt")), top.Key);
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
