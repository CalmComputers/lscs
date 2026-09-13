using Srui;

namespace Lightspeed.Core;

/// <summary>A search result as a list line: "title, category",
/// composed once - the result is immutable. The score is the
/// engine's, and the list is ranked, so the widget's order is the
/// session's order.</summary>
public sealed partial class SearchResultItem : Element
{
    public SearchResult Result { get; }

    public SearchResultItem(SearchResult result)
    {
        Result = result;
        Value = result.Category.Length == 0 ? result.Title : $"{result.Title}, {result.Category}";
    }

    [Field]
    public string Value { get; }
}

/// <summary>A filter list over a live SearchSession - the launcher's
/// hub and the in-folder overlay are both this widget. The items are
/// the session's results mapped onto one item per result key, the
/// same object for the same key across pool changes, so the cursor
/// follows its result through re-ranking; the mapping is redone where
/// the pool changes (a query set, a batch polled), never per read,
/// and the list is ranked, so what is spoken is what the engine
/// ranked and nothing is copied or re-sorted on the way. Enter
/// activates the selection (via the widget's Activated event, raised
/// at drain time); the owner reads <see cref="SelectedResult"/> and
/// acts. While streaming, the owner's ticker drives
/// <see cref="PollAndRefresh"/>, and the tick end reads whatever the
/// arrivals changed under the cursor - the landed result, a moved
/// position, a grown total - and nothing that did not change.</summary>
public partial class SearchList : FilterListBox<SearchResultItem>
{
    /// <summary>The search box's role: spoken "list" like any filter
    /// list, with its own words for the query - a box with nothing
    /// typed is "blank", since "no filter" is for lists that happen to
    /// be filterable, not for a widget whose whole point is the query -
    /// and none for an empty pool while nothing is typed, where "no
    /// results" would only repeat it.</summary>
    public static readonly Role SearchRole = new("search");

    static SearchList()
    {
        var speech = SpeechRenderer.Default;
        speech.SetRoleName(SearchRole, "list");
        speech.Register(SearchRole, Fields.Filter,
            static (_, v) => v.Length == 0 ? "blank" : $"filter {v}");
        speech.Register(SearchRole, Fields.Count,
            static (ctx, v) => v == 0 && ctx.Get(Fields.Filter) is { Length: > 0 } ? "no results" : null);
        // "complete" when the streaming stops under the cursor - the
        // tick that finishes says so beside whatever else the arrivals
        // changed - never on arrival, and not over "no results", which
        // already is the verdict.
        speech.Register(SearchingField,
            static (ctx, v) => v || ctx.IsArrival || ctx.Get(Fields.Count) == 0 ? null : "complete");
    }

    private SearchSession _session;
    private readonly Dictionary<string, SearchResultItem> _items = new(StringComparer.Ordinal);
    private readonly List<SearchResultItem> _list = new();

    public SearchList(IWidgetContainer parent, string name, SearchSession session)
        : base(parent, name, Array.Empty<SearchResultItem>())
    {
        _session = session;
        Role = SearchRole;
        Ranked = true;
        Score = static (item, _) => item.Result.Score;
        session.SetQuery("");
        Remap();
        BindItems(() => _list);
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
        Remap();
        Suppress();
    }

    /// <summary>Re-run the current query on the session - what an
    /// owner does when the world the session searches has changed
    /// under it (a folder's index just finished). The pool follows;
    /// the tick end reads what moved under the cursor.</summary>
    public void Requery()
    {
        _session.SetQuery(Filter);
        Remap();
        Touch();
    }

    /// <summary>Shift+Enter on the selection: the owner's opt-in "Open
    /// With" request, carrying the cursor's result at drain time. Home
    /// subscribes and routes it (the chooser for a file, an
    /// announcement otherwise); the in-folder overlay leaves it
    /// unsubscribed, so Shift+Enter stays inert there.</summary>
    public event Action<SearchResult>? OpenWithRequested;

    /// <summary>Whether async sources are still streaming into the
    /// pool. A field, always present: a query whose sources all
    /// answered at once never reads as having "completed" - only a
    /// stream that was running and stopped does, which the tick end
    /// hears as the field turning false.</summary>
    [Field(After = nameof(Position))]
    public bool Searching => _session.Searching;

    /// <summary>While async sources still stream, an empty pool is not
    /// a verdict - stay silent; completion speaks the count. A blank
    /// box has no results by definition, and says "blank" for itself.</summary>
    protected override bool ReportEmptyResults => Filter.Length != 0 && !_session.Searching;

    private static bool IsNavigation(InputKind kind) => kind is InputKind.MoveDown
        or InputKind.MoveUp or InputKind.MoveRight or InputKind.MoveLeft
        or InputKind.MoveToDocStart or InputKind.MoveToLineStart
        or InputKind.MoveToDocEnd or InputKind.MoveToLineEnd;

    /// <summary>The query changed: re-run it. A keystroke is not
    /// echoed, but the one that empties the box leaves nothing else
    /// to read, so the box says "blank" for itself.</summary>
    protected override void OnFilterChanged(string filter)
    {
        _session.SetQuery(filter);
        Remap();
        if (filter.Length == 0)
            Reread(Fields.Filter);
    }

    /// <summary>Back to blank: no results, filter cleared. Silent -
    /// the reset runs when the user's attention is elsewhere (Home
    /// clears its hub once focus leaves it), so speaking would land
    /// over whatever took over.</summary>
    public void Reset()
    {
        _session.SetQuery("");
        Remap();
        ClearFilter();
        Suppress();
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
            Reread(Fields.Filter);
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

    /// <summary>Drain async batches into the session; the bound items
    /// follow, the cursor stays on its result, and the tick end reads
    /// the difference - the landed result, a moved position, a grown
    /// total, and "complete" when the streaming field turns off. An
    /// empty pool is spoken ("no results") only once streaming is
    /// done. Driven by the owner's ticker while the session is
    /// searching.</summary>
    public void PollAndRefresh()
    {
        var wasSearching = _session.Searching;
        if (!_session.Poll())
            return;
        Remap();
        Touch();
        if (Filter.Length != 0 && wasSearching && !_session.Searching && _session.Results.Count == 0)
            Reread(Fields.Count);
    }

    /// <summary>Map the session's results onto the item list, one per
    /// result key and the same object for the same key across pool
    /// changes, so the cursor's item survives a re-ranking. The list
    /// is refilled in place: it is what the widget is bound to, and
    /// what it hands out as its results. Called where the pool
    /// changes, never per read.</summary>
    private void Remap()
    {
        _list.Clear();
        foreach (var result in _session.Results)
        {
            if (!_items.TryGetValue(result.Key, out var item) || !ReferenceEquals(item.Result, result))
                _items[result.Key] = item = new SearchResultItem(result);
            _list.Add(item);
        }
        // Keys of past queries accumulate; once they outnumber the
        // live ones, the table is rebuilt from the list.
        if (_items.Count > _list.Count * 2 + 64)
        {
            _items.Clear();
            foreach (var item in _list)
                _items[item.Result.Key] = item;
        }
    }
}
