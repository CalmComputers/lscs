using Lightspeed.Core;
using Srui;

namespace Lightspeed.Wikipedia;

/// <summary>A launch argument naming a page: which wiki, which title.
/// Search results carry one; a bare spawn starts at the lookup
/// field instead.</summary>
public sealed record WikiPageRef(WikiSite Site, string Title);

/// <summary>The article surface: a read-only document loaded
/// programmatically, cursor at the top so a fresh page reads from the
/// start. Nameless — the content is self-evident — and hidden until
/// something is loaded, so an empty reader is just the lookup
/// controls.</summary>
internal sealed class ArticleBox : EditBox
{
    public ArticleBox(IWidgetContainer parent)
        : base(parent, "", multiline: true)
    {
        ReadOnly = true;
        Hidden = true;
    }

    public void Load(string text)
    {
        SetTextSilently(text);
        SetCursorSilently(0);
        Hidden = false;
    }
}

/// <summary>
/// Wikipedia — a reader over the MediaWiki APIs. One instance is one
/// page view: a lookup field and site list on top, the article text
/// (plain-text extract) below. Home's search streams title matches
/// from Wikipedia and Wiktionary; activating one spawns a reader on
/// that page. Fetches run on worker threads and land through the
/// instance's ticker.
/// </summary>
public static class WikipediaProgram
{
    public const string ProgramName = "Wick";

    public static ProgramDefinition Create(IWikiApi? api = null)
    {
        var wiki = api ?? new WikiHttpApi();
        return new ProgramDefinition
        {
            Name = ProgramName,
            Tagline = "Wikipedia and Wiktionary reader",
            Capabilities = new Capability[]
            {
                new Capability.ContributesStreamingSearch(_ => new WikiSearchProvider(wiki)),
            },
            Build = context => _ = new WikiInstance(context, wiki),
        };
    }

    private sealed class WikiInstance
    {
        private readonly ProgramContext _context;
        private readonly IWikiApi _api;
        private readonly EditBox _lookup;
        private readonly ListBox _site;
        private readonly ArticleBox _article;

        private CancellationTokenSource? _cancel;
        private Task<string?>? _pending;
        private WikiSite _pendingSite;
        private string _pendingTitle = "";

        private SruiApp App => _context.App;

        public WikiInstance(ProgramContext context, IWikiApi api)
        {
            _context = context;
            _api = api;

            _lookup = new EditBox(App, "Look up");
            _site = new ListBox(App, "Site",
                new[] { WikiSite.Wikipedia.DisplayName(), WikiSite.Wiktionary.DisplayName() });
            var open = new Button(App, "Open");
            _article = new ArticleBox(App);
            open.Activated += () => StartFetch(
                (WikiSite)_site.SelectedIndex, _lookup.Text.Trim());
            App.SetPrimary(open);

            var ticker = App.StartTicker(100);
            ticker.Tick += OnTick;
            context.Hosted.Closed += () =>
            {
                _cancel?.Cancel();
                _cancel?.Dispose();
                _cancel = null;
            };

            if (context.Argument is WikiPageRef page)
            {
                // The lookup field stays blank — prefilling it would
                // make the spawn's focus announcement read the title
                // back as edit-box content, on top of the loading
                // announcement.
                _site.SelectedIndex = (int)page.Site;
                StartFetch(page.Site, page.Title);
            }
        }

        private void StartFetch(WikiSite site, string title)
        {
            if (title.Length == 0)
            {
                App.Announce("Nothing to look up");
                return;
            }
            _cancel?.Cancel();
            _cancel?.Dispose();
            _cancel = new CancellationTokenSource();
            _pendingSite = site;
            _pendingTitle = title;
            _pending = _api.FetchExtractAsync(site, title, _cancel.Token);
            App.Announce("Loading article.");
        }

        private void OnTick()
        {
            // The fetch completes on a worker; the ticker moves its
            // outcome onto the app thread.
            if (_pending is not { IsCompleted: true } done)
                return;
            _pending = null;
            if (done.IsCanceled)
                return;
            if (done.IsFaulted)
            {
                var reason = done.Exception?.GetBaseException().Message ?? "unknown error";
                App.Announce($"Could not load {_pendingTitle}: {reason}");
                return;
            }
            if (done.Result is not { } text || text.Length == 0)
            {
                App.Announce($"No {_pendingSite.Category()} named {_pendingTitle}");
                return;
            }
            _article.Load(WikiTextFormatter.Format(text));
            _context.Hosted.Name = $"{_pendingTitle}, {_pendingSite.DisplayName()}";
            // Land on the article; the focus announcement reads from
            // the top.
            _article.Focus();
        }
    }
}
