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

    private static ShellTestUi HomeWith(params ProgramDefinition[] others) =>
        HomeWithRoot(HomeProgram.Create(), others);

    private static ShellTestUi HomeWithRoot(
        ProgramDefinition home, params ProgramDefinition[] others)
    {
        var definitions = new List<ProgramDefinition> { home };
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
        Assert.Contains(ui.Spoken(), s => s.Contains("blank"));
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
    public void ShiftEnterOnAFileResultRaisesTheOpenWithChooser()
    {
        using var ui = HomeWith(Dummy("Editor"));
        string? chosen = null;
        ui.Shell.OpenWithChooser = (path, _) => chosen = path;
        ui.Shell.Recency.Touch(@"C:\notes.txt", false);
        ui.Shell.Spawn("Home");
        ui.Drain();

        // Move past the Editor program onto the recent file.
        Assert.True(ui.Input(InputKind.MoveDown));
        Assert.Contains(ui.Spoken(), s => s.Contains("notes.txt, recent file"));

        Assert.True(ui.Input(InputKind.SecondaryActivate));
        ui.Drain();
        Assert.Equal(@"C:\notes.txt", chosen);
    }

    [Fact]
    public void ShiftEnterOnAProgramResultDoesNotChooseAndSaysSo()
    {
        using var ui = HomeWith(Dummy("Editor"));
        var chooserCalls = 0;
        ui.Shell.OpenWithChooser = (_, _) => chooserCalls++;
        ui.Shell.Spawn("Home");
        ui.Drain();

        // Browse mode's first result is the Editor program.
        Assert.True(ui.Input(InputKind.SecondaryActivate));
        Assert.Contains(ui.Spoken(), s => s.Contains("Programs do not have"));
        Assert.Equal(0, chooserCalls);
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

    /// <summary>Gated fake filesystem: like the real provider it
    /// ignores short queries (including the hub's browse-mode empty
    /// query), so exactly one worker ever reaches the gate.</summary>
    private sealed class GatedStreamer : IStreamingSearchProvider
    {
        private readonly SemaphoreSlim _gate = new(0);
        public required Func<string, IReadOnlyList<SearchResult>> Batch { get; init; }

        public void Release() => _gate.Release();

        public IEnumerable<IReadOnlyList<SearchResult>> Search(
            string query, CancellationToken cancellation)
        {
            if (query.Length < 2)
                yield break;
            _gate.Wait(TimeSpan.FromSeconds(10));
            yield return Batch(query);
        }
    }

    [Fact]
    public void StreamedResultsLandSilentlyAndCompletionSpeaksTheCount()
    {
        var streamer = new GatedStreamer
        {
            Batch = query => new[]
            {
                new SearchResult("path:c:\\zz-streamed.txt", "zz-streamed.txt", "file", 5,
                    new SearchAction.OpenPath(@"C:\zz-streamed.txt")),
            },
        };
        using var ui = HomeWithRoot(HomeProgram.CreateWithStreaming(new[] { streamer }));
        ui.Shell.Spawn("Home");
        ui.Drain();

        ui.Host.HandleInput(InputEvent.TypeChar('z'));
        ui.Host.HandleInput(InputEvent.TypeChar('z'));
        ui.Drain();

        streamer.Release();
        var heard = new List<string>();
        for (var i = 0; i < 500 && !heard.Any(s => s.Contains("1 result")); i++)
        {
            Thread.Sleep(10);
            ui.Tick();
            heard.AddRange(ui.Spoken());
        }
        Assert.Contains(heard, s => s.Contains("1 result"));
        // The arrival itself said nothing beyond the completion count.
        Assert.DoesNotContain(heard, s => s.Contains("zz-streamed") && !s.Contains("results"));

        // The streamed result is live under the cursor.
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("zz-streamed.txt"));
    }

    [Fact]
    public void AnEmptyPoolStaysSilentWhileStreamsStillRun()
    {
        var streamer = new GatedStreamer { Batch = _ => Array.Empty<SearchResult>() };
        using var ui = HomeWithRoot(HomeProgram.CreateWithStreaming(new[] { streamer }));
        ui.Shell.Spawn("Home");
        ui.Drain();

        ui.Host.HandleInput(InputEvent.TypeChar('z'));
        ui.Host.HandleInput(InputEvent.TypeChar('z'));
        // Nothing matches "zz" synchronously, but the stream is still
        // out — no verdict may be spoken yet.
        var premature = ui.Spoken();
        for (var i = 0; i < 30; i++)
        {
            Thread.Sleep(10);
            ui.Tick();
        }
        premature.AddRange(ui.Spoken());
        Assert.DoesNotContain(premature, s => s.Contains("result"));

        // Completion delivers the verdict.
        streamer.Release();
        var heard = new List<string>();
        for (var i = 0; i < 500 && !heard.Any(s => s.Contains("no results")); i++)
        {
            Thread.Sleep(10);
            ui.Tick();
            heard.AddRange(ui.Spoken());
        }
        Assert.Contains(heard, s => s.Contains("no results"));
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
