using Lightspeed.Core;
using Lightspeed.Wikipedia;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class WikipediaProgramTests
{
    /// <summary>A wiki with two pages: "Cat" on Wikipedia, "cat" on
    /// Wiktionary. Searches match by substring.</summary>
    private sealed class FakeWiki : IWikiApi
    {
        public string WikipediaExtract { get; set; } =
            "The cat is a small domesticated carnivorous mammal.";

        public string WiktionaryExtract { get; set; } = "cat: an animal.";

        public Task<IReadOnlyList<WikiHit>> SearchAsync(
            WikiSite site, string query, CancellationToken cancellation)
        {
            IReadOnlyList<WikiHit> hits =
                query.Contains("cat", StringComparison.OrdinalIgnoreCase)
                    ? new[]
                    {
                        site == WikiSite.Wikipedia
                            ? new WikiHit("Cat", "domesticated mammal")
                            : new WikiHit("cat", ""),
                    }
                    : Array.Empty<WikiHit>();
            return Task.FromResult(hits);
        }

        public Task<string?> FetchExtractAsync(
            WikiSite site, string title, CancellationToken cancellation) =>
            Task.FromResult<string?>(
                title.Equals("cat", StringComparison.OrdinalIgnoreCase)
                    ? site == WikiSite.Wikipedia ? WikipediaExtract : WiktionaryExtract
                    : null);
    }

    private static ShellTestUi Ui(FakeWiki wiki) => new(
        Home.HomeProgram.Create(), WikipediaProgram.Create(wiki));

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
    public void BothWikisStreamIntoHomeSearch()
    {
        using var ui = Ui(new FakeWiki());
        ui.Shell.Spawn("Home");
        ui.Drain();

        foreach (var c in "cat")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        var heard = TickUntilHeard(
            ui, new List<string>(), s => s.Contains("complete"));

        // Both sites landed as distinct results; the streaming
        // announcement read the arrivals.
        Assert.Contains(heard, s =>
            s.Contains("Wikipedia article") || s.Contains("Wiktionary entry"));

        // Walk the results: both categories are present.
        var walked = new List<string>(ui.Spoken());
        for (var i = 0; i < 5; i++)
        {
            ui.Input(InputKind.MoveDown);
            walked.AddRange(ui.Spoken());
        }
        var all = heard.Concat(walked).ToList();
        Assert.Contains(all, s => s.Contains("Wikipedia article"));
        Assert.Contains(all, s => s.Contains("Wiktionary entry"));
    }

    [Fact]
    public void ActivatingAResultOpensTheReaderOnThePage()
    {
        using var ui = Ui(new FakeWiki());
        ui.Shell.Spawn("Home");
        ui.Drain();

        foreach (var c in "cat")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        TickUntilHeard(ui, new List<string>(), s => s.Contains("complete"));

        // Both wikis matched; walk the cursor onto the Wikipedia one.
        var onWikipedia = false;
        for (var i = 0; i < 5 && !onWikipedia; i++)
        {
            ui.Input(InputKind.SpeakFocus);
            onWikipedia = ui.Spoken().Any(s => s.Contains("Wikipedia article"));
            if (!onWikipedia)
                ui.Input(InputKind.MoveDown);
        }
        Assert.True(onWikipedia, "never reached the Wikipedia result");

        ui.Input(InputKind.Activate);
        var heard = TickUntilHeard(
            ui, new List<string>(), s => s.Contains("domesticated"));

        Assert.Contains(heard, s => s.Contains("domesticated"));
        Assert.Contains(ui.Host.Apps, hosted => hosted.Name == "Cat, Wikipedia");
        // The lookup field is not prefilled, so the spawn never reads
        // the title back as edit-box content.
        Assert.DoesNotContain(heard, s => s.Contains("edit Cat"));
    }

    [Fact]
    public void BareSpawnLooksUpTypedTitles()
    {
        using var ui = Ui(new FakeWiki());
        ui.Shell.Spawn(WikipediaProgram.ProgramName);
        ui.Drain();

        // Nothing loaded yet: the article box is hidden, so walking
        // the widgets never lands on an empty read-only box.
        for (var i = 0; i < 4; i++)
            ui.Input(InputKind.NavigateNext);
        Assert.DoesNotContain(ui.Spoken(), s => s.Contains("read only"));

        // Walk back onto the lookup field.
        var onLookup = false;
        for (var i = 0; i < 4 && !onLookup; i++)
        {
            ui.Input(InputKind.NavigateNext);
            onLookup = ui.Spoken().Any(s => s.Contains("Look up"));
        }
        Assert.True(onLookup, "never returned to the lookup field");

        foreach (var c in "Cat")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Input(InputKind.Activate); // primary: Open
        var heard = TickUntilHeard(
            ui, new List<string>(), s => s.Contains("domesticated"));

        // The loading announcement is the placeholder's focus read.
        Assert.Contains(heard, s => s.Contains("Loading article"));
        Assert.Contains(heard, s => s.Contains("domesticated"));
    }

    [Fact]
    public void TheLookupControlsHideWhileAFetchRuns()
    {
        using var ui = Ui(new FakeWiki());
        ui.Shell.Spawn(WikipediaProgram.ProgramName);
        ui.Drain();

        foreach (var c in "Cat")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Input(InputKind.Activate);
        ui.Drain();

        // Mid-fetch (no ticks yet): focus sits on the placeholder…
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("Loading article"));

        // …and the lookup controls have left the tab ring entirely.
        var walked = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            ui.Input(InputKind.NavigateNext);
            walked.AddRange(ui.Spoken());
        }
        Assert.DoesNotContain(walked, s =>
            s.Contains("Look up") || s.Contains("Site") || s.Contains("Open"));

        // Completion lands on the article and restores the controls.
        TickUntilHeard(ui, new List<string>(), s => s.Contains("domesticated"));
        var back = false;
        for (var i = 0; i < 5 && !back; i++)
        {
            ui.Input(InputKind.NavigateNext);
            back = ui.Spoken().Any(s => s.Contains("Look up"));
        }
        Assert.True(back, "the lookup field never returned");
    }

    [Fact]
    public void AFailedLookupRestoresTheControlsOntoTheField()
    {
        using var ui = Ui(new FakeWiki());
        ui.Shell.Spawn(WikipediaProgram.ProgramName);
        ui.Drain();

        foreach (var c in "Dog")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Input(InputKind.Activate);
        var heard = TickUntilHeard(ui, new List<string>(),
            s => s.Contains("No Wikipedia article named Dog"));
        Assert.Contains(heard, s => s.Contains("No Wikipedia article named Dog"));

        // Hiding the focused placeholder recovered onto the lookup
        // field, whose text survives for correction.
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("Look up") && s.Contains("Dog"));
    }

    [Fact]
    public void MissingPagesAnnounceInsteadOfLoading()
    {
        using var ui = Ui(new FakeWiki());
        ui.Shell.Spawn(WikipediaProgram.ProgramName);
        ui.Drain();

        foreach (var c in "Dog")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Input(InputKind.Activate);
        var heard = TickUntilHeard(
            ui, new List<string>(), s => s.Contains("No Wikipedia article"));

        Assert.Contains(heard, s => s.Contains("No Wikipedia article named Dog"));
    }

    [Fact]
    public void TheTaglineListsVerboselyAndMatchesQueries()
    {
        using var ui = Ui(new FakeWiki());
        ui.Shell.Spawn("Home");
        ui.Drain();

        // The programs list spells out what Wick is.
        ui.Input(InputKind.NavigateNext);
        Assert.Contains(ui.Spoken(),
            s => s.Contains("Wick (Wikipedia and Wiktionary reader)"));

        // Back on the hub, the tagline matches: "wikipedia" finds Wick.
        ui.Input(InputKind.NavigatePrev);
        ui.Drain();
        foreach (var c in "wikipedia")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        Assert.Contains(ui.Spoken(), s => s.Contains("Wick, program"));
    }

    [Fact]
    public void FormatterNumbersHeadingsAndDropsBlankLines()
    {
        var extract = "The cat is an animal.\n\n\n== History ==\n\nOld.\n"
            + "=== Antiquity ===\n\nVery old.\n==== Details ====\nTiny.\n"
            + "== Uses ==\nStuff.\n";
        var formatted = WikiTextFormatter.Format(extract);
        Assert.Equal(new[]
        {
            "The cat is an animal.",
            "1 History",
            "Old.",
            "1.1 Antiquity",
            "Very old.",
            "1.1.1 Details",
            "Tiny.",
            "2 Uses",
            "Stuff.",
        }, formatted.Split('\n'));
    }

    [Fact]
    public void ShortQueriesNeverReachTheWiki()
    {
        var provider = new WikiSearchProvider(new FakeWiki(), debounceMs: 0);
        Assert.Empty(provider.Search("ca", CancellationToken.None));
    }
}
