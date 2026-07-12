using Lightspeed.Core;
using Lightspeed.Home;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class HomeProgramTests
{
    private static ProgramDefinition Dummy(string name) => new()
    {
        Name = name,
        Build = context => _ = new ListBox(context.App, name + " list", Array.Empty<string>()),
    };

    private static ShellTestUi HomeWith(params ProgramDefinition[] others)
    {
        var definitions = new List<ProgramDefinition> { HomeProgram.Definition };
        definitions.AddRange(others);
        return new ShellTestUi(definitions.ToArray());
    }

    [Fact]
    public void HomeFocusLandsOnTheSearchHub()
    {
        using var ui = HomeWith(Dummy("Editor"));
        ui.Shell.Spawn("Home");

        // Browse mode: the hub's first result is the Editor program.
        Assert.Contains(ui.Spoken(), s => s.Contains("Search") && s.Contains("Editor, program"));
    }

    [Fact]
    public void BrowseModeShowsRecentsBehindPrograms()
    {
        using var ui = HomeWith(Dummy("Editor"));
        ui.Shell.Recency.Touch(@"C:\notes.txt", false);
        ui.Shell.Spawn("Home");
        ui.Drain();

        Assert.True(ui.Input(InputKind.MoveDown));
        Assert.Contains(ui.Spoken(), s => s.Contains("notes.txt, recent file"));
    }

    [Fact]
    public void TypingReQueriesAndSpeaksTheFreshResults()
    {
        using var ui = HomeWith(Dummy("Editor"), Dummy("Player"));
        ui.Shell.Spawn("Home");
        ui.Drain();

        Assert.True(ui.Host.HandleInput(InputEvent.TypeChar('p')));
        Assert.Contains(ui.Spoken(), s => s.Contains("Player, program"));
    }

    [Fact]
    public void EnterOnAResultSpawnsTeachesAndResets()
    {
        using var ui = HomeWith(Dummy("Editor"));
        var home = ui.Shell.Spawn("Home");
        ui.Drain();

        ui.Host.HandleInput(InputEvent.TypeChar('e'));
        Assert.True(ui.Input(InputKind.Activate));
        ui.Drain();

        Assert.True(ui.Shell.InstancesOf("Editor").Single().IsActive);
        Assert.Equal("Editor", Assert.Single(ui.Shell.Learned.For("e")).Title);

        // Back home, the hub is in browse mode again.
        ui.Host.Activate(home);
        ui.Drain();
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("no filter"));
    }

    [Fact]
    public void TaughtPicksSurfaceFirstForTheirQuery()
    {
        using var ui = HomeWith(Dummy("Editor"), Dummy("Ed2"));
        var home = ui.Shell.Spawn("Home");
        ui.Drain();

        // Untaught, "Ed2" sorts first (equal scores, ordinal title
        // tie-break). Teach "e" → Editor by arrowing past it.
        ui.Host.HandleInput(InputEvent.TypeChar('e'));
        Assert.Contains(ui.Spoken(), s => s.Contains("Ed2") && s.Contains("1 of 2"));
        ui.Input(InputKind.MoveDown);
        ui.Input(InputKind.Activate);
        ui.Drain();
        Assert.Single(ui.Shell.InstancesOf("Editor"));

        ui.Host.Activate(home);
        ui.Drain();
        ui.Host.HandleInput(InputEvent.TypeChar('e'));
        Assert.Contains(ui.Spoken(), s => s.Contains("Editor") && s.Contains("1 of 2"));
    }

    [Fact]
    public void UnavailableLearnedPicksAnnounceInsteadOfActivating()
    {
        using var ui = HomeWith(Dummy("Editor"));
        ui.Shell.Learned.Learn("gone", new SearchResult(
            SearchKeys.ForPath(@"C:\definitely\not\here-" + Guid.NewGuid() + ".txt"),
            "here.txt", "recent file", 1, new SearchAction.OpenPath(@"C:\x")));
        ui.Shell.Spawn("Home");
        ui.Drain();

        foreach (var c in "gone")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Drain();
        ui.Input(InputKind.Activate);

        Assert.Contains(ui.Spoken(), s => s.Contains("unavailable"));
        Assert.Single(ui.Host.Apps); // nothing spawned
    }

    [Fact]
    public void ProgramsAndTasksListsSitBehindTheHub()
    {
        using var ui = HomeWith(Dummy("Editor"));
        var home = ui.Shell.Spawn("Home");
        var editor = ui.Shell.Spawn("Editor");
        ui.Host.Activate(home);
        ui.Drain();

        Assert.True(ui.Input(InputKind.NavigateNext));
        Assert.Contains(ui.Spoken(), s => s.Contains("Programs"));

        Assert.True(ui.Input(InputKind.NavigateNext));
        Assert.Contains(ui.Spoken(), s => s.Contains("Tasks") && s.Contains("Editor"));

        Assert.True(ui.Input(InputKind.Activate));
        ui.Drain();
        Assert.True(editor.IsActive);
    }

    [Fact]
    public void ClosedTasksLeaveTheList()
    {
        using var ui = HomeWith(Dummy("Editor"));
        var home = ui.Shell.Spawn("Home");
        var editor = ui.Shell.Spawn("Editor");
        editor.Close();
        ui.Host.Activate(home);
        ui.Drain();

        ui.Input(InputKind.NavigateNext);
        Assert.True(ui.Input(InputKind.NavigateNext));
        Assert.Contains(ui.Spoken(), s => s.Contains("Tasks") && s.Contains("empty"));
    }
}
