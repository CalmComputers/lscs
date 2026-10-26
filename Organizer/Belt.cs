using Srui;

namespace Lightspeed.Organizer;

/// <summary>An item as the list holds it: one per item for the
/// instance's life, so the cursor follows it by identity, with its line
/// read live.</summary>
public sealed partial class ItemRow : Element
{
    private readonly Func<Item, string> _line;

    public ItemRow(Item item, Func<Item, string> line)
    {
        Item = item;
        _line = line;
    }

    public Item Item { get; }

    [Field] public string? Value => _line(Item);
}

/// <summary>
/// The sort list: a conveyor belt of items, ranked by the concepts the
/// user is thinking about, typed straight into it (the knowledge base's
/// projects/organizer.md, section 3.2).
///
/// - Typing adds to the concept being typed, ranks with every committed
///   concept plus this one, and puts the cursor on the top item. The top
///   item is spoken only when it is not the item the cursor was on, so
///   a keystroke that changes nothing worth hearing is silent; nothing
///   matching is "no results".
/// - A comma commits the concept; Backspace on an empty concept deletes
///   the whole of the last committed one; Ctrl+Backspace clears them
///   all. With none left they say "Nothing to delete" and "Nothing to
///   clear", and the list stays put. A double quote toggles raw mode, "raw on" and "raw off": inside
///   it a comma is text and the concept is never a filter.
/// - Concepts fade by the system's half-life and are dropped once faint.
///   The fading is applied when the user next types, or when focus
///   arrives, never while they read: arrows move through a list that
///   stays put.
/// - Enter opens the item (<see cref="Widget.Activated"/>).
/// </summary>
public sealed partial class Belt : Widget
{
    private Session _session;
    private readonly Func<Item, ItemRow> _row;
    private readonly List<BeltConcept> _committed = [];
    private string _pending = "";
    private bool _pendingRaw;
    private bool _inRaw;
    private List<ItemRow> _results = [];
    private int _selected;

    public Belt(IWidgetContainer parent, Session session, Func<Item, ItemRow> row)
        : base(parent, "Items", Role.FilterList)
    {
        _session = session;
        _row = row;
        Rerank();
    }

    /// <summary>What the user is thinking about, read on arrival after
    /// the role: the committed concepts and the one being typed, or
    /// nothing at all when there are none.</summary>
    [Field(After = "Role")]
    public string? Thinking
    {
        get
        {
            var parts = _committed.Select(c => c.Text).ToList();
            if (_pending.Trim().Length > 0)
                parts.Add(_pending.Trim());
            return parts.Count == 0 ? null : "filter " + string.Join(", ", parts);
        }
    }

    [Field] public int Count => _results.Count;

    [Field]
    public Position? Position => _results.Count == 0 ? null : new Position(_selected, _results.Count);

    protected override Element? CurrentItem => SelectedRow;

    public ItemRow? SelectedRow => _results.Count == 0 ? null : _results[Math.Clamp(_selected, 0, _results.Count - 1)];

    public Item? SelectedItem => SelectedRow?.Item;

    public IReadOnlyList<BeltConcept> Committed => _committed;

    public string Pending => _pending;

    public IReadOnlyList<ItemRow> Results => _results;

    /// <summary>Shift+Enter on an item (drain time).</summary>
    public event Action? SecondaryActivated;

    /// <summary>Delete on an item (drain time).</summary>
    public event Action? DeleteRequested;

    /// <summary>Ctrl+V on an item (drain time).</summary>
    public event Action? PasteRequested;

    /// <summary>Show another system: its items, with nothing being
    /// thought about yet.</summary>
    public void Use(Session session)
    {
        _session = session;
        _committed.Clear();
        _pending = "";
        _pendingRaw = false;
        _inRaw = false;
        Rerank();
        Touch();
    }

    // ── Ranking ──

    /// <summary>Rank again and put the cursor on the top item, quietly:
    /// for changes the user did not type (an item added from the Add
    /// box, vectors landing), where the list is not being read.</summary>
    public void Refresh(bool keepCursor = false)
    {
        var held = SelectedRow;
        var place = _selected;
        Rerank();
        if (keepCursor && _results.Count > 0)
            // The row where it now is, or, when it went, the survivor
            // at its old place, read as an arrow move would read it.
            _selected = held is not null && _results.IndexOf(held) is var at and >= 0
                ? at
                : Math.Min(place, _results.Count - 1);
        Touch();
    }

    private void Rerank()
    {
        for (var i = 0; i < _committed.Count; i++)
            _committed[i] = _session.Vectorize(_committed[i]);
        _results = _session.Rank(_committed, _pending, NowMs)
            .Select(_row).ToList();
        _selected = 0;
    }

    /// <summary>A typed change: rank, cursor to the top, and speak the
    /// top item only if it is not the one the cursor was on.</summary>
    private void Typed()
    {
        var before = SelectedRow;
        Rerank();
        Suppress(ThinkingField, Fields.Position, Fields.Count);
        if (_results.Count == 0)
            Reread(Fields.Count);
        else if (ReferenceEquals(before, SelectedRow))
            Suppress();
        Touch();
        PostChanged();
    }

    /// <summary>Drop the concepts that have faded below the threshold.
    /// True when any went.</summary>
    private bool Expire()
    {
        var now = NowMs;
        return _committed.RemoveAll(c => _session.WeightOf(c, now) < Session.DropBelow) > 0;
    }

    protected override void OnFocusGained()
    {
        base.OnFocusGained();
        if (Expire())
            Rerank();
    }

    /// <summary>Keep the item under the cursor out of this tick's
    /// reading: an announcement already said what changed about it.</summary>
    public void Hush() => Suppress();

    /// <summary>Clear every concept (Ctrl+Backspace).</summary>
    public void Clear()
    {
        if (Expire() is var faded && _committed.Count == 0 && _pending.Length == 0)
        {
            Nothing("Nothing to clear", faded);
            return;
        }
        _committed.Clear();
        _pending = "";
        _pendingRaw = false;
        _inRaw = false;
        Announce("Cleared");
        Typed();
    }

    /// <summary>Whether the list is showing the archive.</summary>
    public bool InArchive => _committed.Any(c => c.Filter?.Archived == true);

    /// <summary>Switch between the archive and the live items: the
    /// "archived" filter goes in, or every filter that says it comes
    /// out.</summary>
    public void ToggleArchive()
    {
        Expire();
        if (InArchive)
        {
            _committed.RemoveAll(c => c.Filter?.Archived == true);
            Announce("Active items");
        }
        else
        {
            CommitConcept("archived", raw: false);
            Announce("Archive");
        }
        Typed();
    }

    private void CommitConcept(string text, bool raw)
    {
        text = Concepts.Collapse(text);
        if (text.Length == 0)
            return;
        var filter = raw ? null : Parser.Parse(text, _session.Now, ParseMode.Query);
        _committed.Add(new BeltConcept(text, raw, NowMs, filter));
    }

    // ── Input ──

    public override bool ReservesKey(KeyCombo combo)
    {
        if (!combo.Ctrl && !combo.Alt)
        {
            if (!combo.Shift && (combo.Key == Key.Up || combo.Key == Key.Down || combo.Key == Key.Home
                                 || combo.Key == Key.End || combo.Key == Key.Enter || combo.Key == Key.Backspace))
                return true;
            if (combo.Key.IsChar(out _) || combo.Key == Key.Space)
                return true;
            if (combo.Shift && combo.Key == Key.Enter)
                return true;
            if (!combo.Shift && combo.Key == Key.Delete)
                return true;
        }
        if (combo == KeyCombo.WithCtrl(Key.Char('v')))
            return true;
        if (combo.Ctrl && !combo.Alt && !combo.Shift && combo.Key == Key.Backspace)
            return true;
        return base.ReservesKey(combo);
    }

    protected override bool OnInput(in InputEvent input)
    {
        switch (input.Kind)
        {
            case InputKind.MoveDown when _results.Count > 0:
                if (_selected + 1 < _results.Count)
                    Move(_selected + 1);
                else
                    AnnounceBoundary(Boundary.Bottom);
                return true;
            case InputKind.MoveUp when _results.Count > 0:
                if (_selected > 0)
                    Move(_selected - 1);
                else
                    AnnounceBoundary(Boundary.Top);
                return true;
            case InputKind.MoveToDocStart or InputKind.MoveToLineStart when _results.Count > 0:
                if (_selected != 0)
                    Move(0);
                return true;
            case InputKind.MoveToDocEnd or InputKind.MoveToLineEnd when _results.Count > 0:
                if (_selected != _results.Count - 1)
                    Move(_results.Count - 1);
                return true;
            case InputKind.MoveDown or InputKind.MoveUp or InputKind.MoveToDocStart or InputKind.MoveToLineStart
                or InputKind.MoveToDocEnd or InputKind.MoveToLineEnd:
                Reread(Fields.Count);
                return true;
            case InputKind.Activate when _results.Count > 0:
                PostActivated();
                return true;
            case InputKind.SecondaryActivate when _results.Count > 0:
                Post(() => SecondaryActivated?.Invoke());
                return true;
            case InputKind.DeleteForward when _results.Count > 0:
                Post(() => DeleteRequested?.Invoke());
                return true;
            case InputKind.Paste when _results.Count > 0:
                Post(() => PasteRequested?.Invoke());
                return true;
            case InputKind.TypeChar:
                Type(char.ConvertFromUtf32((int)input.Ch));
                return true;
            case InputKind.DeleteBackward:
                Backspace();
                return true;
            case InputKind.DeleteWordBackward:
                Clear();
                return true;
            default:
                return false;
        }
    }

    private void Move(int index)
    {
        _selected = index;
        Touch();
        PostChanged();
    }

    private void Type(string text)
    {
        Expire();
        if (text == "\"")
        {
            _inRaw = !_inRaw;
            _pendingRaw = true;
            Announce(_inRaw ? "raw on" : "raw off");
            Suppress();
            return;
        }
        if (text == "," && !_inRaw)
        {
            if (Concepts.Collapse(_pending).Length == 0)
            {
                _pending = "";
                return;
            }
            CommitConcept(_pending, _pendingRaw);
            _pending = "";
            _pendingRaw = false;
            Typed();
            return;
        }
        _pending += text;
        Typed();
    }

    private void Backspace()
    {
        var faded = Expire();
        if (_pending.Length > 0)
        {
            var cut = _pending.Length >= 2 && char.IsLowSurrogate(_pending[^1]) ? 2 : 1;
            _pending = _pending[..^cut];
            if (_pending.Length == 0)
                _pendingRaw = _inRaw;
            Typed();
            return;
        }
        if (_committed.Count > 0)
        {
            _committed.RemoveAt(_committed.Count - 1);
            Typed();
            return;
        }
        Nothing("Nothing to delete", faded);
    }

    /// <summary>A key with nothing to act on. The list stays as it is,
    /// unless concepts faded out as the key was pressed, when it is
    /// ranked again as for any typed change.</summary>
    private void Nothing(string speech, bool faded)
    {
        Announce(speech);
        if (faded)
            Typed();
        else
            Suppress();
    }
}
