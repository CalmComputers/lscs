using Srui;

namespace Lightspeed.Core;

/// <summary>A search result as a list line: "title, category". The
/// score is precomputed by the engine, so the widget's ranking is the
/// session's ranking.</summary>
public sealed class SearchResultItem : IListItem
{
    public SearchResult Result { get; }

    public SearchResultItem(SearchResult result) => Result = result;

    public string Text =>
        Result.Category.Length == 0 ? Result.Title : $"{Result.Title}, {Result.Category}";

    public int? FilterScore(string query) => Result.Score;
}

/// <summary>A filter list over a live SearchSession — the launcher's
/// hub and the in-folder overlay are both this widget. Every filter
/// change re-queries the session and swaps the items before the
/// results are reported, so what is spoken is what the engine ranked.
/// Enter activates the selection (via the widget's Activated event,
/// raised at drain time); the owner reads <see cref="SelectedResult"/>
/// and acts. While streaming, the owner's ticker drives
/// <see cref="PollAndRefresh"/>.</summary>
public class SearchList : FilterListBox<SearchResultItem>
{
    private readonly SearchSession _session;

    public SearchList(IWidgetContainer parent, string name, SearchSession session)
        : base(parent, name, Array.Empty<SearchResultItem>())
    {
        _session = session;
        session.SetQuery("");
        Items = Rebuild();
    }

    /// <summary>The engine result under the cursor.</summary>
    public SearchResult? SelectedResult => SelectedItem?.Result;

    /// <summary>Shift+Enter on the selection: the owner's opt-in "Open
    /// With" request, carrying the cursor's result at drain time. Home
    /// subscribes and routes it (the chooser for a file, an
    /// announcement otherwise); the in-folder overlay leaves it
    /// unsubscribed, so Shift+Enter stays inert there.</summary>
    public event Action<SearchResult>? OpenWithRequested;

    public bool Searching => _session.Searching;

    /// <summary>While async sources still stream, an empty pool is not
    /// a verdict — stay silent; completion speaks the count.</summary>
    protected override bool ReportEmptyResults => !_session.Searching;

    /// <summary>A search box with nothing typed is "blank" — "no
    /// filter" is for lists that happen to be filterable, not for a
    /// widget whose whole point is the query.</summary>
    protected override string StateText =>
        Filter.Length == 0 ? "blank" : $"filter {Filter}";

    protected override void OnFilterChanged(string filter)
    {
        _session.SetQuery(filter);
        SetItemsSilently(Rebuild());
    }

    /// <summary>Back to browse mode: the empty query's results, filter
    /// cleared.</summary>
    public void Reset()
    {
        _session.SetQuery("");
        Items = Rebuild();
        ClearFilter();
    }

    protected override bool OnInput(in InputEvent input)
    {
        if (input.Kind == InputKind.Activate && SelectedItem is not null)
        {
            PostActivated();
            return true;
        }
        // Only claim Shift+Enter when an owner is listening, so the
        // in-folder overlay (no subscriber) leaves the key to fall
        // through unchanged.
        if (input.Kind == InputKind.SecondaryActivate
            && OpenWithRequested is not null && SelectedResult is { } result)
        {
            Post(() => OpenWithRequested?.Invoke(result));
            return true;
        }
        return base.OnInput(input);
    }

    public override bool ReservesKey(KeyCombo combo)
    {
        if (OpenWithRequested is not null && combo == KeyCombo.WithShift(Key.Enter))
            return true;
        return base.ReservesKey(combo);
    }

    /// <summary>Drains async batches into the list: the swap is silent
    /// and the cursor stays on its item, so arriving results never
    /// yank the user; completion speaks the final count. Driven by the
    /// owner's ticker while the session is searching.</summary>
    public void PollAndRefresh()
    {
        var wasSearching = _session.Searching;
        if (!_session.Poll())
            return;
        var kept = SelectedResult?.Key;
        SetItemsSilently(Rebuild());
        if (kept is not null)
        {
            var results = Results;
            for (var i = 0; i < results.Count; i++)
                if (results[i].Result.Key == kept)
                {
                    SelectedResultIndex = i;
                    break;
                }
        }
        if (wasSearching && !_session.Searching && Filter.Length > 0)
        {
            var count = Results.Count;
            Announce(count switch
            {
                0 => "no results",
                1 => "1 result",
                _ => $"{count} results",
            });
        }
    }

    private List<SearchResultItem> Rebuild() =>
        _session.Results.Select(result => new SearchResultItem(result)).ToList();
}
