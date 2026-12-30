using Srui;

namespace Lightspeed.Intfic;

/// <summary>Whether Tab is a source's to use, rather than for moving out
/// of it: one lock for all of a game's files. The console's input has its
/// own, in the instance.</summary>
internal sealed class KeyLock
{
    public bool On { get; set; }
}

/// <summary>The names offered in a source box as they are typed. The focus
/// stays in the box: this sees its keys first and speaks through it. A
/// list is of one word, or of one Dialog predicate, and is up while the
/// cursor is at the end of what is typed of it and that is enough.</summary>
/// <param name="offer">What can be written at the cursor, or null while
/// nothing is to be offered at all.</param>
/// <param name="language">What a name is in this language, and how one
/// goes in.</param>
internal sealed class Suggestions(SourceBox box, Func<List<CompletionItem>?> offer, Completer language)
{
    // The word the names were asked for, by where it starts, and all of
    // them; what is typed after that only narrows them.
    private int _start = -1;
    private List<CompletionItem> _names = [];

    private List<CompletionItem> _shown = [];
    private int _at;

    /// <summary>Where the cursor and the end of the text were when the
    /// list was put up: a program may have moved either since.</summary>
    private (int Cursor, int Length) _place;

    /// <summary>The start of the line that Escape was pressed on.</summary>
    private int? _dismissed;

    /// <summary>The start of the line with a call we closed the
    /// parentheses of.</summary>
    private int? _called;

    private bool Up => _shown.Count > 0 && _place == (box.CursorPosition, box.Length) && box.Selection is null;

    public void Close()
    {
        _start = -1;
        _names = [];
        _shown = [];
    }

    /// <summary>A key that is the list's while it is up.</summary>
    public bool Take(in InputEvent input)
    {
        if (!Up) return false;
        switch (input.Kind)
        {
            case InputKind.MoveUp or InputKind.MoveLineUp: Step(-1); return true;
            case InputKind.MoveDown or InputKind.MoveLineDown: Step(1); return true;
            case InputKind.NavigateNext: Accept(); return true;
            case InputKind.Dismiss:
                _dismissed = box.LineStartAt(box.CursorPosition);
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

    private void Accept()
    {
        var item = _shown[_at];
        var cursor = box.CursorPosition;
        var line = box.LineStartAt(cursor);
        var put = language.Insert(item, box.LineTextAt(cursor), _start - line, cursor - line);
        var closed = item.Call?.Parameter is not null && put.Text.EndsWith("()", StringComparison.Ordinal);
        Close();
        box.Put(line + put.From, line + put.To, put.Text, line + put.SelectTo);
        if (put.SelectFrom != put.SelectTo) box.Selection = (line + put.SelectFrom, line + put.SelectTo);
        _called = closed ? line : null;
        box.Say(string.Join(", ", new[] { item.Name, item.Call?.Parameter, item.Call is null ? null : item.About }.Where(s => !string.IsNullOrEmpty(s))));
    }

    /// <summary>Whether this types the parenthesis we put in already,
    /// which it then only goes past.</summary>
    public bool Closes(in InputEvent input)
    {
        if (input.Kind != InputKind.TypeChar || input.Ch != ')' || box.Selection is not null) return false;
        var line = box.LineStartAt(box.CursorPosition);
        var text = box.LineTextAt(line);
        var column = box.CursorPosition - line;
        return line == _called && column < text.Length && text[column] == ')' && text.Count(c => c == '(') == text.Count(c => c == ')');
    }

    /// <summary>The box has acted on a key: put the list up, narrow it, or
    /// take it away.</summary>
    public void Follow(in InputEvent input)
    {
        _shown = [];
        var cursor = box.CursorPosition;
        var line = box.LineStartAt(cursor);
        if (_dismissed != line) _dismissed = null;
        if (_called != line) _called = null;
        var typed = input.Kind == InputKind.TypeChar;
        if (!typed && input.Kind != InputKind.DeleteBackward) { Close(); return; }
        if (_dismissed is not null) return;

        var text = box.LineTextAt(cursor);
        var (start, end) = language.Target(text, cursor - line);
        var word = text[start..end];
        if (line + end != cursor || !language.Worth(word)) return;
        if (_start != line + start)
        {
            // Taking a character off an old word is not writing one.
            if (!typed || offer() is not { } names) { Close(); return; }
            (_start, _names) = (line + start, names);
        }
        // With all of a name there, the arrows are for the lines again.
        if (_names.Exists(n => language.Whole(n, word))) return;
        _shown = _names.FindAll(n => language.Matches(n, word));
        _at = 0;
        _place = (cursor, box.Length);
        if (_shown.Count > 0) box.Say(language.Hint(_shown[0], word));
    }
}
