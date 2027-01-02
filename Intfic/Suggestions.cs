using Srui;

namespace Lightspeed.Intfic;

/// <summary>Whether Tab is a box's to use, rather than for moving out of
/// it: one lock for the console's input, and one for all of a game's
/// files.</summary>
internal sealed class KeyLock
{
    public bool On { get; set; }
}

/// <summary>The names offered in a source box as they are typed, and what
/// goes in the parentheses of a call. The focus stays in the box: this
/// sees its keys first and speaks through it. A list is of one word, or of
/// one Dialog predicate, and is up while the cursor is at the end of what
/// is typed of it and that is enough.</summary>
/// <param name="offer">What can be written at the cursor, or null while
/// nothing is to be offered at all.</param>
/// <param name="wanted">What the call around the cursor takes there, or
/// null for nothing to say.</param>
/// <param name="language">What a name is in this language, and how one
/// goes in.</param>
internal sealed class Suggestions(SourceBox box, Func<List<CompletionItem>?> offer, Func<string?> wanted, Completer language)
{
    // The word the names were asked for, by where it starts, and all of
    // them; what is typed after that only narrows them.
    private int _start = -1;
    private List<CompletionItem> _names = [];

    private List<CompletionItem> _shown = [];
    private int _at;

    /// <summary>What is called by the whole name that is typed. It is no
    /// list, and has only Tab, which puts in the rest of the call.</summary>
    private CompletionItem? _whole;

    /// <summary>Where the cursor and the end of the text were when the
    /// list was put up: a program may have moved either since.</summary>
    private (int Cursor, int Length) _place;

    /// <summary>The start of the word that Escape was pressed on.</summary>
    private int? _dismissed;

    /// <summary>Where the name then offered began, which can be before that
    /// word. It isn't offered again in the words after.</summary>
    private int? _dismissedName;

    /// <summary>The start of the line with a call we closed the
    /// parentheses of.</summary>
    private int? _called;

    /// <summary>Whether the focus is away only to read about a name, and
    /// the list is to be there when it is back.</summary>
    private bool _held;

    private bool Here => _place == (box.CursorPosition, box.Length) && box.Selection is null;
    private bool Up => _shown.Count > 0 && Here;

    /// <summary>The name that Tab would put in.</summary>
    public CompletionItem? Offered => Up ? _shown[_at] : null;

    public void Close()
    {
        _start = -1;
        _names = [];
        _shown = [];
        _whole = null;
        _held = false;
    }

    public void Hold() => _held = true;

    /// <summary>A command has run, which is the end of a list that it does
    /// not hold.</summary>
    public void Commanded()
    {
        if (!_held) Close();
    }

    public void Focused()
    {
        if (_held) _held = false;
        else Close();
    }

    /// <summary>A key that is the list's while it is up.</summary>
    public bool Take(in InputEvent input)
    {
        if (_whole is { } whole && Here && input.Kind == InputKind.NavigateNext) { Accept(whole); return true; }
        if (!Up) return false;
        switch (input.Kind)
        {
            case InputKind.MoveUp or InputKind.MoveLineUp: Step(-1); return true;
            case InputKind.MoveDown or InputKind.MoveLineDown: Step(1); return true;
            case InputKind.NavigateNext: Accept(_shown[_at]); return true;
            case InputKind.Dismiss:
                _dismissed = _start;
                _dismissedName = _start - _shown[_at].Back;
                Close();
                return true;
            default: return false;
        }
    }

    private void Step(int by)
    {
        var to = _at + by;
        var edge = to < 0 ? "top, " : to >= _shown.Count ? "bottom, " : "";
        if (edge.Length == 0) _at = to;
        box.Say(edge + _shown[_at].Value);
    }

    private void Accept(CompletionItem item) => Accept(item, _start, box.CursorPosition, item.Name);

    /// <summary>Put a name in place of what is typed of it, and say what
    /// goes next and where the cursor is. They have heard the name.</summary>
    /// <param name="name">What to say when there is nothing else, or null
    /// where the line is about to be read.</param>
    public void Accept(CompletionItem item, int start, int end, string? name)
    {
        var line = box.LineStartAt(start);
        var put = language.Insert(item, box.LineTextAt(start), start - line, end - line);
        var closed = item.Call?.Parameters.Count > 0 && put.Text.EndsWith("()", StringComparison.Ordinal);
        Close();
        box.Put(line + put.From, line + put.To, put.Text, line + put.SelectTo);
        if (put.SelectFrom != put.SelectTo) box.Selection = (line + put.SelectFrom, line + put.SelectTo);
        _called = closed ? line : null;
        var next = put.SelectFrom != put.SelectTo ? put.Text[(put.SelectFrom - put.From)..(put.SelectTo - put.From)].Trim('(', ')') : item.Call?.Parameters.FirstOrDefault();
        var said = string.Join(", ", new[] { next, put.Place }.OfType<string>());
        if (said.Length == 0) said = name ?? "";
        if (said.Length > 0) box.Say(said);
    }

    /// <summary>Whether this types the parenthesis we put in already,
    /// which it then only goes past.</summary>
    public bool Closes(in InputEvent input) => input.IsChar(')') && AtOurs();

    /// <summary>Tab right before that parenthesis goes past it too.</summary>
    public bool Leaves(in InputEvent input)
    {
        if (input.Kind != InputKind.NavigateNext || !AtOurs()) return false;
        box.CursorPosition++;
        box.Say("after autoparen");
        return true;
    }

    private bool AtOurs()
    {
        if (box.Selection is not null) return false;
        var line = box.LineStartAt(box.CursorPosition);
        var text = box.LineTextAt(line);
        var column = box.CursorPosition - line;
        return line == _called && column < text.Length && text[column] == ')' && text.Count(c => c == '(') == text.Count(c => c == ')');
    }

    /// <summary>A key has acted while the keys are not locked, when only a
    /// call from the list of names is still of interest.</summary>
    public void Unlocked()
    {
        if (_called != box.LineStartAt(box.CursorPosition)) _called = null;
    }

    /// <summary>Whether a key has put the cursor where a call wants
    /// something: it typed the parenthesis or a comma, or in assembly
    /// language a space, or moved in between
    /// two parentheses with nothing in them.</summary>
    private bool Enters(in InputEvent input, string text, int column)
    {
        if (box.Selection is not null || column == 0) return false;
        if (input.Kind == InputKind.TypeChar) return input.Ch is '(' or ',' || (input.Ch == ' ' && language.Separates(text[..column]));
        return input.Kind is >= InputKind.MoveUp and <= InputKind.MoveLineDown
            && text[column - 1] == '(' && text.AsSpan(column).TrimStart().StartsWith(")");
    }

    /// <summary>The box has acted on a key: put the list up, narrow it, or
    /// take it away.</summary>
    public void Follow(in InputEvent input)
    {
        _shown = [];
        _whole = null;
        var cursor = box.CursorPosition;
        var line = box.LineStartAt(cursor);
        var text = box.LineTextAt(cursor);
        if (_called != line) _called = null;
        if (Enters(input, text, cursor - line) && wanted() is { } said) box.Say(said);

        var (start, end) = language.Target(text, cursor - line);
        var word = text[start..end];
        var worth = language.Worth(text, start, end);
        // Escape is for the one word, until it is begun again.
        if (_dismissed != line + start || !worth) _dismissed = null;
        if (_dismissedName < line || _dismissedName > line + start || (_dismissedName == line + start && _dismissed is null)) _dismissedName = null;
        var typed = input.Kind is InputKind.TypeChar or InputKind.DeleteBackward or InputKind.DeleteWordBackward;
        if (!typed) { Close(); return; }
        if (_dismissed is not null || line + end != cursor || !worth) return;
        if (_start != line + start)
        {
            if (offer() is not { } names) { Close(); return; }
            (_start, _names) = (line + start, names);
        }
        _at = 0;
        _place = (cursor, box.Length);
        // With all of a name there, the arrows are for the lines again.
        if (_names.FindAll(n => language.Whole(n, word)) is { Count: > 0 } whole)
        {
            _whole = whole.Where(n => n.Call is not null || n.Head is not null).MinBy(n => n.Head?.Count ?? 0);
            return;
        }
        _shown = [.. _names.FindAll(n => language.Matches(n, word) && line + start - n.Back != _dismissedName).OrderBy(n => language.Distance(n, word))];
        if (_shown.Count > 0) box.Say(language.Hint(_shown[0], word));
    }
}
