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

/// <summary>A filter list over a live SearchSession - the launcher's
/// hub and the in-folder overlay are both this widget. Every filter
/// change re-queries the session and swaps the items before the
/// results are reported, so what is spoken is what the engine ranked.
/// Enter activates the selection (via the widget's Activated event,
/// raised at drain time); the owner reads <see cref="SelectedResult"/>
/// and acts. While streaming, the owner's ticker drives
/// <see cref="PollAndRefresh"/>.</summary>
public class SearchList : FilterListBox<SearchResultItem>
{
    private SearchSession _session;

    public SearchList(IWidgetContainer parent, string name, SearchSession session)
        : base(parent, name, Array.Empty<SearchResultItem>())
    {
        _session = session;
        session.SetQuery("");
        Items = Rebuild();
    }

    /// <summary>The engine result under the cursor.</summary>
    public SearchResult? SelectedResult => SelectedItem?.Result;

    /// <summary>The session behind the list; the owner disposes it.</summary>
    public SearchSession Session => _session;

    /// <summary>Swap in a session built over fresh providers - what an
    /// owner does when the program registry changes, since a provider
    /// from a reloaded program's old assembly must not be kept. The
    /// old session is disposed; the current query re-runs on the new
    /// one, silently: a registry change is not something the user
    /// typed.</summary>
    public void ReplaceSession(SearchSession session)
    {
        _session.Dispose();
        _session = session;
        session.SetQuery(Filter);
        SetItemsSilently(Rebuild());
        CommitSpeechBaseline();
    }

    /// <summary>Shift+Enter on the selection: the owner's opt-in "Open
    /// With" request, carrying the cursor's result at drain time. Home
    /// subscribes and routes it (the chooser for a file, an
    /// announcement otherwise); the in-folder overlay leaves it
    /// unsubscribed, so Shift+Enter stays inert there.</summary>
    public event Action<SearchResult>? OpenWithRequested;

    public bool Searching => _session.Searching;

    /// <summary>While async sources still stream, an empty pool is not
    /// a verdict - stay silent; completion speaks the count. A blank
    /// box has no results by definition, and says "blank" for itself
    /// (<see cref="OnFilterChanged"/>) rather than "no results".</summary>
    protected override bool ReportEmptyResults => Filter.Length > 0 && !_session.Searching;

    /// <summary>A search box with nothing typed is "blank" - "no
    /// filter" is for lists that happen to be filterable, not for a
    /// widget whose whole point is the query.</summary>
    protected override string StateText =>
        Filter.Length == 0 ? "blank" : $"filter {Filter}";

    /// <summary>"Blank" already says there is nothing here; the
    /// list's "empty" would only repeat it. Focus reads "Search blank",
    /// and the arrows answer "blank" rather than "empty".</summary>
    protected override string ValueText => Filter.Length == 0 ? "" : base.ValueText;

    private static bool IsNavigation(InputKind kind) => kind is InputKind.MoveDown
        or InputKind.MoveUp or InputKind.MoveRight or InputKind.MoveLeft
        or InputKind.MoveToDocStart or InputKind.MoveToLineStart
        or InputKind.MoveToDocEnd or InputKind.MoveToLineEnd;

    protected override void OnFilterChanged(string filter)
    {
        _session.SetQuery(filter);
        SetItemsSilently(Rebuild());
        if (filter.Length == 0)
            Announce("blank");
        // The base resets the selection to 0 and reports these results
        // itself; baseline the speech diff to match, so polling speaks
        // only what streaming changes afterward.
        var results = Results;
        _prevCount = results.Count;
        _prevCursorPosition = results.Count == 0 ? null : 0;
        _prevCursorKey = results.Count == 0 ? null : results[0].Result.Key;
    }

    /// <summary>Back to blank: no results, filter cleared. Silent -
    /// the reset runs when the user's attention is elsewhere (Home
    /// clears its hub once focus leaves it), so speaking would land
    /// over whatever took over.</summary>
    public void Reset()
    {
        _session.SetQuery("");
        SetItemsSilently(Rebuild());
        ClearFilterSilently();
        CommitSpeechBaseline();
    }

    protected override bool OnInput(in InputEvent input)
    {
        if (input.Kind == InputKind.Activate && SelectedItem is not null)
        {
            PostActivated();
            return true;
        }
        if (Filter.Length == 0 && IsNavigation(input.Kind))
        {
            Announce("blank");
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

    // The speech-diff baseline: what the user last heard about the
    // pool. Announcements from polling speak only the delta against
    // it, so streaming arrivals never re-read what typing or
    // navigation already said.
    private int _prevCount;
    private int? _prevCursorPosition;
    private string? _prevCursorKey;

    /// <summary>Drains async batches into the list: the swap is silent
    /// and the cursor stays on its item, so arriving results never
    /// yank the user. What is spoken is the diff against the last
    /// announcement: the first results landing in an empty pool read
    /// in full ("item, 3 of 20"), a cursor displaced by a resort says
    /// "3 of 20", a grown total alone says "of 20", and the tick that
    /// finishes streaming appends ", complete" - or says a bare
    /// "complete" when nothing else changed. An empty pool is spoken
    /// ("no results") only once streaming is done. Driven by the
    /// owner's ticker while the session is searching.</summary>
    public void PollAndRefresh()
    {
        var wasSearching = _session.Searching;
        if (!_session.Poll())
        {
            // Nothing arrived: fold any user navigation into the
            // baseline so the next delta is against what was heard.
            CommitSpeechBaseline();
            return;
        }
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
        var justCompleted = wasSearching && !_session.Searching;
        if (Filter.Length > 0 && BuildSpeechDiff(justCompleted) is { } speech)
            Announce(speech);
        CommitSpeechBaseline();
    }

    private string? BuildSpeechDiff(bool justCompleted)
    {
        var count = Results.Count;
        if (count == 0)
            return justCompleted || !_session.Searching ? "no results" : null;
        if (SelectedItem is not { } item)
            return null;
        var suffix = justCompleted ? ", complete" : "";
        var position = SelectedResultIndex;
        if (item.Result.Key != _prevCursorKey)
            return $"{item.Text} {position + 1} of {count}{suffix}";
        if (_prevCursorPosition != position)
            return $"{position + 1} of {count}{suffix}";
        if (_prevCount != count)
            return $"of {count}{suffix}";
        return justCompleted ? "complete" : null;
    }

    private void CommitSpeechBaseline()
    {
        var count = Results.Count;
        _prevCount = count;
        _prevCursorPosition = count == 0 ? null : SelectedResultIndex;
        _prevCursorKey = SelectedItem?.Result.Key;
    }

    private List<SearchResultItem> Rebuild() =>
        _session.Results.Select(result => new SearchResultItem(result)).ToList();
}
