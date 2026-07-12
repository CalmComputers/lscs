using Lightspeed.Files;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class SearchOverlayTests : IDisposable
{
    private readonly string _root;
    private readonly FileIndexService _index;
    private readonly AppTestUi _ui = new();
    private readonly DirectoryPane _pane;

    public SearchOverlayTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "lightspeed-find-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "inside", "deeper"));
        Directory.CreateDirectory(Path.Combine(_root, "outside"));
        File.WriteAllText(Path.Combine(_root, "inside", "deeper", "target.txt"), "x");
        File.WriteAllText(Path.Combine(_root, "outside", "target.txt"), "x");
        _index = new FileIndexService(new[] { _root });
        _index.Start();
        for (var i = 0; i < 500 && !_index.IsReady; i++)
            Thread.Sleep(10);

        _pane = new DirectoryPane(_ui.App, _index, Path.Combine(_root, "inside"));
        _pane.Focus();
        _ui.Drain();
    }

    public void Dispose()
    {
        _ui.Dispose();
        _index.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>Ticks the app until something matching lands or time
    /// runs out, accumulating everything spoken.</summary>
    private List<string> TickUntil(Func<List<string>, bool> done)
    {
        var heard = new List<string>();
        for (var i = 0; i < 500 && !done(heard); i++)
        {
            Thread.Sleep(10);
            _ui.App.Tick();
            heard.AddRange(_ui.Spoken());
        }
        return heard;
    }

    [Fact]
    public void FindIsScopedToTheSubtree()
    {
        _ui.Combo(KeyCombo.WithCtrl(Key.Char('f')));
        Assert.Contains(_ui.Spoken(), s => s.Contains("Search in inside"));

        foreach (var c in "target")
            _ui.Type(c);

        // Two files match the name; only the one under "inside" counts.
        var heard = TickUntil(h => h.Any(s => s.Contains("1 result")));
        Assert.Contains(heard, s => s.Contains("1 result"));
    }

    [Fact]
    public void PickingARevealFocusesItInThePane()
    {
        _ui.Combo(KeyCombo.WithCtrl(Key.Char('f')));
        _ui.Drain();
        foreach (var c in "target")
            _ui.Type(c);
        TickUntil(h => h.Any(s => s.Contains("1 result")));

        _ui.Input(InputKind.Activate);
        var spoken = _ui.Spoken();

        Assert.Equal(Path.Combine(_root, "inside", "deeper"), _pane.CurrentDirectory);
        Assert.Equal("target.txt", _pane.SelectedItem?.Name);
        // The close's focus restore reads the revealed selection.
        Assert.Contains(spoken, s => s.Contains("target.txt"));
    }

    [Fact]
    public void EscapeLeavesThePaneWhereItWas()
    {
        _ui.Combo(KeyCombo.WithCtrl(Key.Char('f')));
        _ui.Drain();

        _ui.Input(InputKind.Dismiss);
        _ui.Drain();

        Assert.Equal(Path.Combine(_root, "inside"), _pane.CurrentDirectory);
    }
}
