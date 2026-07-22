using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.Settings;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class SettingsProgramTests : IDisposable
{
    private readonly string _root;
    private readonly string _settingsDir;
    private readonly FileIndexService _index;
    private readonly IndexSubscriptions _subscriptions;
    private readonly IndexLog _log;

    public SettingsProgramTests()
    {
        _root = Path.Combine(
            Path.GetTempPath(), "lightspeed-setapp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "thing.txt"), "x");
        _settingsDir = Path.Combine(
            Path.GetTempPath(), "lightspeed-setapp-settings-" + Guid.NewGuid().ToString("N"));
        _index = new FileIndexService(Array.Empty<string>());
        _index.Start();
        _subscriptions = new IndexSubscriptions(
            _index, new SettingsService(new SettingsStore(_settingsDir)));
        _log = new IndexLog(_settingsDir);
    }

    public void Dispose()
    {
        _index.Dispose();
        Directory.Delete(_root, recursive: true);
        if (Directory.Exists(_settingsDir))
            Directory.Delete(_settingsDir, recursive: true);
    }

    private ShellTestUi Open()
    {
        var ui = new ShellTestUi(SettingsProgram.Create(_subscriptions, _log));
        ui.Shell.Spawn("Settings");
        ui.Drain();
        return ui;
    }

    [Fact]
    public void TheSectionsListIsTheRoot()
    {
        using var ui = Open();
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("Sections") && s.Contains("Indexed folders"));
    }

    [Fact]
    public void FoldersPageAddsAndRemoves()
    {
        using var ui = Open();
        Assert.True(ui.Input(InputKind.Activate));
        Assert.Contains(ui.Spoken(), s => s.Contains("Indexed folders"));

        // The page: Folders list, Add, Remove. Add opens the path
        // prompt; typing a path and Enter (the dialog primary) lists
        // and indexes it.
        Assert.True(ui.Input(InputKind.NavigateNext)); // Add folder
        Assert.True(ui.Input(InputKind.Activate));
        ui.Drain();
        foreach (var c in _root)
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        Assert.True(ui.Input(InputKind.Activate));
        Assert.Contains(ui.Spoken(), s => s.Contains($"Added {_root}"));
        Assert.Contains(_root, _subscriptions.Folders);

        for (var i = 0; i < 500 && !_index.IsCovered(_root); i++)
            Thread.Sleep(10);
        Assert.True(_index.IsCovered(_root));

        // The add dialog closed onto the Add button; the refreshed
        // list is one step back, Remove one step forward.
        Assert.True(ui.Input(InputKind.NavigatePrev));
        ui.Drain();
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains(_root));
        Assert.True(ui.Input(InputKind.NavigateNext)); // Add folder
        Assert.True(ui.Input(InputKind.NavigateNext)); // Remove folder
        Assert.True(ui.Input(InputKind.Activate));
        Assert.Contains(ui.Spoken(), s => s.Contains($"Removed {_root}"));
        Assert.Empty(_subscriptions.Folders);
        Assert.False(_index.IsCovered(_root));
    }

    [Fact]
    public void TheSectionsIncludeAudio()
    {
        using var ui = Open();
        ui.Input(InputKind.MoveDown); // Indexing log
        ui.Input(InputKind.MoveDown); // Audio
        var spoken = ui.Spoken();
        Assert.Contains(spoken, s => s.Contains("Audio"));
    }

    // The audio page itself opens the real device (the millisecond
    // labels need the live sample rate), so headless tests stop at the
    // section; the default is pinned here instead.
    [Fact]
    public void TheBufferDefaultsToFiveHundredTwelveFrames()
    {
        Assert.Equal(512u, new AudioSettings().PeriodFrames);
        Assert.Equal(512u, AudioSettings.DefaultPeriodFrames);
    }

    [Fact]
    public void TheLogPageReadsNewestFirst()
    {
        _log.Append("older entry about indexing");
        _log.Append("newer entry about a refusal");
        using var ui = Open();
        ui.Input(InputKind.MoveDown); // Indexing log
        Assert.True(ui.Input(InputKind.Activate));

        var spoken = ui.Spoken();
        Assert.Contains(spoken, s => s.Contains("Indexing log"));
        // Newest first: the focused line is the refusal.
        Assert.Contains(spoken, s => s.Contains("newer entry about a refusal"));
    }
}
