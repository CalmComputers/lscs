using Lightspeed.Core;
using Lightspeed.Files;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class SearchOverlayTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();
    private readonly TestApp _ui = new();
    private readonly DirectoryPane _pane;

    public SearchOverlayTests()
    {
        _sandbox.File(Path.Combine("inside", "deeper", "target.txt"), "x");
        _sandbox.File(Path.Combine("outside", "target.txt"), "x");

        _pane = new DirectoryPane(_ui.App, _sandbox.Index, _sandbox.Path("inside"));
        _pane.Focus();
        _ui.Drain();
    }

    public void Dispose()
    {
        _ui.Dispose();
        _sandbox.Dispose();
    }

    [Fact]
    public void FindIsScopedToTheSubtree()
    {
        _ui.Press("ctrl+f");
        _ui.Expect("list blank");

        _ui.Type("target");

        // Two files match the name; only the one under "inside" counts.
        _ui.UntilHeard(u => u.Contains("complete"), "the find result");
        _ui.Expect("target.txt, file 1 of 1, complete");
    }

    [Fact]
    public void PickingARevealFocusesItInThePane()
    {
        _ui.Press("ctrl+f");
        _ui.Type("target");
        _ui.UntilHeard(u => u.Contains("complete"), "the find result");

        _ui.Press("enter");

        Assert.Equal(_sandbox.Path(Path.Combine("inside", "deeper")), _pane.CurrentDirectory);
        Assert.Equal("target.txt", _pane.SelectedItem?.Name);
        // The close's focus restore reads the pane - now the revealed
        // folder - at the revealed selection.
        _ui.Expect("deeper list target.txt 1 of 1");
    }

    [Fact]
    public void FindOutsideCoverageIndexesTheFolderFirst()
    {
        // A separate index with no roots at all: the pane browses via
        // shallow fill, and find must build its own coverage.
        using var bare = new FileIndexService(Array.Empty<string>());
        bare.Start();
        using var ui = new TestApp();
        var pane = new DirectoryPane(ui.App, bare, _sandbox.Path("inside"));
        pane.Focus();

        ui.Press("ctrl+f");
        ui.Expect("Indexing inside", "list blank");

        ui.Type("target");

        ui.UntilHeard(u => u.Contains("complete"), "the folder indexed and the find result");
        // SPEECH: opening said "Indexing inside"; the completion drops the folder's name.
        ui.Expect("Indexed", "target.txt, file 1 of 1, complete");
        Assert.True(bare.IsCovered(_sandbox.Path("inside")));
    }

    [Fact]
    public void EscapeLeavesThePaneWhereItWas()
    {
        _ui.Press("ctrl+f");

        _ui.Press("escape");

        Assert.Equal(_sandbox.Path("inside"), _pane.CurrentDirectory);
    }
}
