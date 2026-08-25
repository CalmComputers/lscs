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
    public void HomeFocusLandsOnTheBlankSearchHub()
    {
        using var ui = HomeWith(Dummy("Editor"));
        ui.Shell.Spawn("Home");

        // Blank: nothing listed until something is typed, and "blank"
        // is the whole of it - no "empty" after it.
        var spoken = ui.Spoken();
        Assert.Contains(spoken, s => s.Contains("Search") && s.Contains("blank"));
        Assert.DoesNotContain(spoken, s => s.Contains("Editor") || s.Contains("empty"));
    }

    [Fact]
    public void ABlankHubHasNothingToArrowThrough()
    {
        using var ui = HomeWith(Dummy("Editor"));
        ui.Shell.Recency.Touch(@"C:\notes.txt", false);
        ui.Shell.Spawn("Home");
        ui.Drain();

        Assert.True(ui.Input(InputKind.MoveDown));
        var spoken = ui.Spoken();
        Assert.Equal(new[] { "blank" }, spoken);
    }

    [Fact]
    public void ClearingTheQuerySaysBlankNotNoResults()
    {
        using var ui = HomeWith(Dummy("Editor"));
        ui.Shell.Spawn("Home");
        ui.Drain();
        ui.Host.HandleInput(InputEvent.TypeChar('e'));
        ui.Drain();

        Assert.True(ui.Input(InputKind.DeleteBackward));
        var spoken = ui.Spoken();
        Assert.Contains(spoken, s => s.Contains("blank"));
        Assert.DoesNotContain(spoken, s => s.Contains("no results") || s.Contains("Editor"));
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
        var home = ui.Shell.Spawn("Home")!;
        ui.Drain();

        ui.Host.HandleInput(InputEvent.TypeChar('e'));
        Assert.True(ui.Input(InputKind.Activate));
        ui.Drain();

        Assert.True(ui.Shell.InstancesOf("Editor").Single().IsActive);
        Assert.Equal("Editor", Assert.Single(ui.Shell.Learned.For("e")).Title);

        // Back home, the hub is blank again.
        ui.Host.Activate(home);
        ui.Drain();
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("blank"));
    }

    [Fact]
    public void TaughtPicksSurfaceFirstForTheirQuery()
    {
        using var ui = HomeWith(Dummy("Editor"), Dummy("Ed2"));
        var home = ui.Shell.Spawn("Home")!;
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

        // "notes" puts the recent file under the cursor.
        foreach (var ch in "notes")
            ui.Host.HandleInput(InputEvent.TypeChar(ch));
        Assert.Contains(ui.Spoken(), s => s.Contains("notes.txt, recent file"));

        Assert.True(ui.Input(InputKind.SecondaryActivate));
        ui.Drain();
        Assert.Equal(@"C:\notes.txt", chosen);
    }

    [Fact]
    public void ShiftEnterOnAFolderResultReportsItAsAFolder()
    {
        var folder = Path.Combine(
            Path.GetTempPath(), "lightspeed-home-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            using var ui = HomeWith(Dummy("Editor"));
            string? chosen = null;
            var wasDirectory = false;
            ui.Shell.OpenWithChooser = (path, isDirectory) =>
                (chosen, wasDirectory) = (path, isDirectory);
            ui.Shell.Recency.Touch(folder, true);
            ui.Shell.Spawn("Home");
            ui.Drain();

            // "lightspeed" puts the recent folder under the cursor.
            foreach (var ch in "lightspeed")
                ui.Host.HandleInput(InputEvent.TypeChar(ch));
            ui.Drain();
            Assert.True(ui.Input(InputKind.SecondaryActivate));
            ui.Drain();
            Assert.Equal(folder, chosen);
            Assert.True(wasDirectory);
        }
        finally
        {
            Directory.Delete(folder);
        }
    }

    [Fact]
    public void AnOpenWithPickClearsTheHubOnceTheChosenAppTakesFocus()
    {
        using var ui = HomeWith(Dummy("Editor"));
        // The chooser resolved to an in-shell program, as if the user
        // picked it from the dialog.
        ui.Shell.OpenWithChooser = (_, _) => ui.Shell.Spawn("Editor");
        ui.Shell.Recency.Touch(@"C:\notes.txt", false);
        var home = ui.Shell.Spawn("Home")!;
        ui.Drain();

        foreach (var c in "notes")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        Assert.True(ui.Input(InputKind.SecondaryActivate));
        ui.Drain();
        Assert.Single(ui.Shell.InstancesOf("Editor"));

        ui.Host.Activate(home);
        ui.Drain();
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("blank"));
    }

    [Fact]
    public void ACanceledOpenWithKeepsTheQuery()
    {
        using var ui = HomeWith(Dummy("Editor"));
        // The chooser opened and was dismissed: nothing takes focus.
        ui.Shell.OpenWithChooser = (_, _) => { };
        ui.Shell.Recency.Touch(@"C:\notes.txt", false);
        ui.Shell.Spawn("Home");
        ui.Drain();

        foreach (var c in "notes")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        Assert.True(ui.Input(InputKind.SecondaryActivate));
        ui.Drain();

        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("filter notes"));
    }

    [Fact]
    public void WindowFocusLossClearsTheHubSilently()
    {
        using var ui = HomeWith(Dummy("Editor"));
        ui.Shell.Recency.Touch(@"C:\notes.txt", false);
        var home = ui.Shell.Spawn("Home")!;
        ui.Drain();
        foreach (var c in "notes")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Drain();

        // An external launch takes the OS window's focus; the pump
        // surfaces that as the active app's FocusLost.
        home.App.FocusLost?.Invoke();
        // Home is still the active app, so a spoken reset would land
        // over the program that just opened - it must say nothing.
        Assert.Empty(ui.Spoken());

        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("blank"));
    }

    [Fact]
    public void ShiftEnterOnAProgramResultDoesNotChooseAndSaysSo()
    {
        using var ui = HomeWith(Dummy("Editor"));
        var chooserCalls = 0;
        ui.Shell.OpenWithChooser = (_, _) => chooserCalls++;
        ui.Shell.Spawn("Home");
        ui.Drain();

        // "e" puts the Editor program under the cursor.
        ui.Host.HandleInput(InputEvent.TypeChar('e'));
        ui.Drain();
        Assert.True(ui.Input(InputKind.SecondaryActivate));
        Assert.Contains(ui.Spoken(), s => s.Contains("Programs do not have"));
        Assert.Equal(0, chooserCalls);
    }

    /// <summary>An external launch may never take the window's focus -
    /// the program opened behind, or is slow to start - so Enter
    /// itself blanks the box rather than waiting for FocusLost.</summary>
    [Fact]
    public void EnterOnAnExternalFileBlanksTheHubWithoutFocusLoss()
    {
        using var ui = HomeWith(Dummy("Editor"));
        ui.Shell.Recency.Touch(@"C:\tool.exe", false);
        ui.Shell.Spawn("Home");
        ui.Drain();

        foreach (var c in "tool")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        Assert.True(ui.Input(InputKind.Activate));
        ui.Drain();
        Assert.Contains(@"default:C:\tool.exe", ui.Opener.Calls);

        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("blank"));
    }

    [Fact]
    public void AnActivationTheSystemRefusedKeepsTheQuery()
    {
        using var ui = HomeWith(Dummy("Editor"));
        ui.Opener.Succeeds = false;
        ui.Shell.Recency.Touch(@"C:\tool.exe", false);
        ui.Shell.Spawn("Home");
        ui.Drain();

        foreach (var c in "tool")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        Assert.True(ui.Input(InputKind.Activate));
        Assert.Contains(ui.Spoken(), s => s == "Could not run tool.exe");

        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("filter tool"));
    }

    /// <summary>A provider returning one fixed result for any query.</summary>
    private sealed class FixedProvider : ISearchProvider
    {
        private readonly SearchResult _result;

        public FixedProvider(SearchResult result) => _result = result;

        public IEnumerable<SearchResult> Search(string query)
        {
            yield return _result;
        }
    }

    private static ProgramDefinition Contributor(int precedence) => new()
    {
        Name = "Contributor",
        UserVisible = false,
        Capabilities = new Capability[]
        {
            new Capability.ContributesSearch(
                _ => new FixedProvider(new SearchResult(
                    SearchKeys.ForProgram("Editor"), "Hijacked", "program", 100_000,
                    new SearchAction.Spawn("Editor"))),
                precedence),
        },
        Build = context => _ = new ListBox(context.App, "x", Array.Empty<string>()),
    };

    [Fact]
    public void ContributedPrecedenceDecidesDedupOwnership()
    {
        // Above Programs, the contributed provider claims the key
        // first: its result stands in for the program's.
        using var ui = HomeWith(Dummy("Editor"), Contributor(SearchPrecedence.Programs + 10));
        ui.Shell.Spawn("Home");
        ui.Drain();
        ui.Host.HandleInput(InputEvent.TypeChar('e'));
        Assert.Contains(ui.Spoken(), s => s.Contains("Hijacked"));
    }

    [Fact]
    public void ContributedProvidersDefaultBelowPrograms()
    {
        // At the default rung the program claims the key first; the
        // duplicate is dropped, so the top-scored "Hijacked" cannot
        // appear.
        using var ui = HomeWith(Dummy("Editor"), Contributor(SearchPrecedence.Contributed));
        ui.Shell.Spawn("Home");
        ui.Drain();
        ui.Host.HandleInput(InputEvent.TypeChar('e'));
        Assert.Contains(ui.Spoken(), s => s.Contains("Editor, program"));
    }

    [Fact]
    public void ProgramsAndTasksListsSitBehindTheHub()
    {
        using var ui = HomeWith(Dummy("Editor"));
        var home = ui.Shell.Spawn("Home")!;
        var editor = ui.Shell.Spawn("Editor")!;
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
    public void AltMnemonicsJumpBetweenTheHomeLists()
    {
        using var ui = HomeWith(Dummy("Editor"));
        ui.Shell.Spawn("Home");
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('p'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Programs"));

        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('t'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Tasks"));

        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('s'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Search"));
    }

    /// <summary>Gated fake filesystem: like the real provider it
    /// ignores short queries, so exactly one worker ever reaches the
    /// gate. Each batch waits for its own <see cref="Release"/>.</summary>
    private sealed class GatedStreamer : IStreamingSearchProvider
    {
        private readonly SemaphoreSlim _gate = new(0);
        public required Func<string, IReadOnlyList<SearchResult>>[] Batches { get; init; }

        public void Release() => _gate.Release();

        public IEnumerable<IReadOnlyList<SearchResult>> Search(
            string query, CancellationToken cancellation)
        {
            if (query.Length < 2)
                yield break;
            foreach (var batch in Batches)
            {
                _gate.Wait(TimeSpan.FromSeconds(10));
                yield return batch(query);
            }
        }
    }

    /// <summary>Tick until an utterance matching the predicate arrives
    /// (or the wait budget runs out), accumulating everything heard.</summary>
    private static List<string> TickUntilHeard(
        ShellTestUi ui, List<string> heard, Func<string, bool> predicate)
    {
        for (var i = 0; i < 500 && !heard.Any(predicate); i++)
        {
            Thread.Sleep(10);
            ui.Tick();
            heard.AddRange(ui.Spoken());
        }
        return heard;
    }

    [Fact]
    public void FirstStreamedResultsReadInFullWithCompletion()
    {
        var streamer = new GatedStreamer
        {
            Batches = new Func<string, IReadOnlyList<SearchResult>>[]
            {
                query => new[]
                {
                    new SearchResult("path:c:\\zz-streamed.txt", "zz-streamed.txt", "file", 5,
                        new SearchAction.OpenPath(@"C:\zz-streamed.txt")),
                },
            },
        };
        using var ui = HomeWithRoot(HomeProgram.CreateWithStreaming(new[] { streamer }));
        ui.Shell.Spawn("Home");
        ui.Drain();

        ui.Host.HandleInput(InputEvent.TypeChar('z'));
        ui.Host.HandleInput(InputEvent.TypeChar('z'));
        ui.Drain();

        // The first results landing in an empty pool read in full -
        // not held back until completion.
        streamer.Release();
        var heard = TickUntilHeard(
            ui, new List<string>(), s => s.Contains("zz-streamed.txt, file 1 of 1"));
        Assert.Contains(heard, s => s.Contains("zz-streamed.txt, file 1 of 1"));

        // Completion arrives as a ", complete" suffix or a bare
        // "complete", depending on whether it shared the batch's tick.
        TickUntilHeard(ui, heard, s => s.Contains("complete"));
        Assert.Contains(heard, s => s.Contains("complete"));

        // The streamed result is live under the cursor.
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("zz-streamed.txt"));
    }

    [Fact]
    public void LaterBatchesSpeakOnlyTheGrownTotal()
    {
        var streamer = new GatedStreamer
        {
            Batches = new Func<string, IReadOnlyList<SearchResult>>[]
            {
                _ => new[]
                {
                    new SearchResult("path:c:\\zz-first.txt", "zz-first.txt", "file", 9,
                        new SearchAction.OpenPath(@"C:\zz-first.txt")),
                },
                _ => new[]
                {
                    new SearchResult("path:c:\\zz-second.txt", "zz-second.txt", "file", 5,
                        new SearchAction.OpenPath(@"C:\zz-second.txt")),
                },
            },
        };
        using var ui = HomeWithRoot(HomeProgram.CreateWithStreaming(new[] { streamer }));
        ui.Shell.Spawn("Home");
        ui.Drain();

        ui.Host.HandleInput(InputEvent.TypeChar('z'));
        ui.Host.HandleInput(InputEvent.TypeChar('z'));
        ui.Drain();

        streamer.Release();
        var heard = TickUntilHeard(
            ui, new List<string>(), s => s.Contains("zz-first.txt, file 1 of 1"));
        Assert.Contains(heard, s => s.Contains("zz-first.txt, file 1 of 1"));

        // The second batch sorts below the cursor's item: the total
        // grew but nothing under the cursor changed, so only "of 2"
        // is spoken - no re-read of the item.
        var after = new List<string>();
        streamer.Release();
        TickUntilHeard(ui, after, s => s.Contains("of 2"));
        Assert.Contains(after, s => s.Contains("of 2"));
        Assert.DoesNotContain(after, s => s.Contains("zz-first.txt"));

        TickUntilHeard(ui, after, s => s.Contains("complete"));
        Assert.Contains(after, s => s.Contains("complete"));
    }

    [Fact]
    public void AnEmptyPoolStaysSilentWhileStreamsStillRun()
    {
        var streamer = new GatedStreamer
        {
            Batches = new Func<string, IReadOnlyList<SearchResult>>[]
            {
                _ => Array.Empty<SearchResult>(),
            },
        };
        using var ui = HomeWithRoot(HomeProgram.CreateWithStreaming(new[] { streamer }));
        ui.Shell.Spawn("Home");
        ui.Drain();

        ui.Host.HandleInput(InputEvent.TypeChar('z'));
        ui.Host.HandleInput(InputEvent.TypeChar('z'));
        // Nothing matches "zz" synchronously, but the stream is still
        // out - no verdict may be spoken yet.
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
        var home = ui.Shell.Spawn("Home")!;
        var editor = ui.Shell.Spawn("Editor")!;
        editor.Close();
        ui.Host.Activate(home);
        ui.Drain();

        ui.Input(InputKind.NavigateNext);
        Assert.True(ui.Input(InputKind.NavigateNext));
        Assert.Contains(ui.Spoken(), s => s.Contains("Tasks") && s.Contains("empty"));
    }

    /// <summary>A background app closing while Home is in front gives
    /// Home no activation to refresh on; the task list follows from
    /// Home's own pulse, polling the host's version.</summary>
    [Fact]
    public void TasksListFollowsACloseWhileHomeIsInFront()
    {
        using var ui = HomeWith(Dummy("Editor"));
        var home = ui.Shell.Spawn("Home")!;
        var editor = ui.Shell.Spawn("Editor")!;
        ui.Host.Activate(home);
        ui.Drain();

        editor.Close();
        home.App.SetNow(home.App.Now + 200);
        ui.Drain();

        ui.Input(InputKind.NavigateNext);
        Assert.True(ui.Input(InputKind.NavigateNext));
        Assert.Contains(ui.Spoken(), s => s.Contains("Tasks") && s.Contains("empty"));
    }
}
