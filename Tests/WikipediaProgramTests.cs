using Lightspeed.Core;
using Lightspeed.Testing;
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

    [Fact]
    public void BothWikisStreamIntoHomeSearch()
    {
        using var ui = Ui(new FakeWiki());
        ui.Spawn("Home");

        ui.Type("cat");
        // Both sites landed as distinct results; the streaming
        // announcement read the arrivals.
        ui.UntilHeard(s => s.Contains("complete"), "the search to complete");
        // Equal scores: the session's order (title, then key) is the
        // list's, so Wikipedia's key sorts first.
        ui.Expect("Cat, Wikipedia article 1 of 2 complete");

        // Walk the results: both categories are present.
        ui.Press("down");
        ui.Expect("cat, Wiktionary entry 2 of 2");
    }

    [Fact]
    public void ActivatingAResultOpensTheReaderOnThePage()
    {
        using var ui = Ui(new FakeWiki());
        ui.Spawn("Home");

        ui.Type("cat");
        ui.UntilHeard(s => s.Contains("complete"), "the search to complete");

        // Both wikis matched; the Wikipedia one is first (equal
        // scores, its key sorts first), so the cursor is on it. Walk
        // away and back to be sure the landing is what activates.
        ui.Press("down");
        ui.Expect("cat, Wiktionary entry 2 of 2");
        ui.Press("up");
        ui.Expect("Cat, Wikipedia article 1 of 2");

        // The lookup field is not prefilled, so the spawn never reads
        // the title back as edit-box content.
        ui.Press("enter");
        ui.Expect("Loading article");
        ui.UntilHeard(s => s.Contains("domesticated"), "the article to load");
        ui.Expect("edit read only multi line The cat is a small domesticated carnivorous mammal.");
        Assert.Contains(ui.Host.Apps, hosted => hosted.Name == "Cat, Wikipedia");
    }

    [Fact]
    public void BareSpawnLooksUpTypedTitles()
    {
        using var ui = Ui(new FakeWiki());
        ui.Spawn(WikipediaProgram.ProgramName);

        // Nothing loaded yet: the article box is hidden, so walking
        // the widgets never lands on an empty read-only box.
        ui.Press("tab");
        ui.Expect("Site list Wikipedia");
        ui.Press("tab");
        ui.Expect("Open button");
        ui.Press("tab");
        ui.Expect("Look up edit blank");

        ui.Type("Cat");
        ui.Press("enter"); // primary: Open
        // The loading announcement is the placeholder's focus read.
        ui.Expect("Loading article");
        ui.UntilHeard(s => s.Contains("domesticated"), "the article to load");
        ui.Expect("edit read only multi line The cat is a small domesticated carnivorous mammal.");
    }

    [Fact]
    public void TheLookupControlsHideWhileAFetchRuns()
    {
        using var ui = Ui(new FakeWiki());
        ui.Spawn(WikipediaProgram.ProgramName);

        ui.Type("Cat");
        ui.Press("enter");

        // Mid-fetch (no ticks yet): focus sits on the placeholder…
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Loading article");

        // …and the lookup controls have left the tab ring entirely.
        ui.Press("tab");
        ui.ExpectNoSpeech();
        ui.Press("tab");
        ui.ExpectNoSpeech();

        // Completion lands on the article and restores the controls.
        ui.UntilHeard(s => s.Contains("domesticated"), "the article to load");
        ui.Expect("edit read only multi line The cat is a small domesticated carnivorous mammal.");
        ui.Press("tab");
        ui.Expect("Look up edit selected Cat");
    }

    [Fact]
    public void AFailedLookupRestoresTheControlsOntoTheField()
    {
        using var ui = Ui(new FakeWiki());
        ui.Spawn(WikipediaProgram.ProgramName);

        ui.Type("Dog");
        ui.Press("enter");
        // Hiding the focused placeholder recovered onto the lookup
        // field, whose text survives for correction.
        ui.UntilHeard(s => s.Contains("No Wikipedia article named Dog"), "the lookup to fail");
        ui.Expect("No Wikipedia article named Dog", "Look up edit selected Dog");
    }

    [Fact]
    public void MissingPagesAnnounceInsteadOfLoading()
    {
        using var ui = Ui(new FakeWiki());
        ui.Spawn(WikipediaProgram.ProgramName);

        ui.Type("Dog");
        ui.Press("enter");
        ui.UntilHeard(s => s.Contains("No Wikipedia article"), "the lookup to fail");
        ui.Expect("No Wikipedia article named Dog", "Look up edit selected Dog");
    }

    [Fact]
    public void TheTaglineListsVerboselyAndMatchesQueries()
    {
        using var ui = Ui(new FakeWiki());
        ui.Spawn("Home");

        // The programs list spells out what Wick is.
        ui.Press("tab");
        ui.Expect("Programs list Wick (Wikipedia and Wiktionary reader) alt p");

        // Descriptions off: the name alone, Alt+Space for the rest.
        ui.Shell.Speech.ProgramDescriptions = false;
        ui.Press("shift+tab");
        ui.Press("tab");
        ui.Expect("Programs list Wick alt p");
        Assert.True(ui.Press("alt+space"));
        ui.Expect("Wikipedia and Wiktionary reader");

        // Back on the hub, the tagline matches: "wikipedia" finds Wick.
        ui.Press("shift+tab");
        ui.Type("wikipedia");
        ui.Expect("Wick, program 1 of 1");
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
        // The length check precedes the debounce, so the real one is fine.
        var provider = new WikiSearchProvider(new FakeWiki());
        Assert.Empty(provider.Search("ca", CancellationToken.None));
    }
}
