using Srui;

namespace Lightspeed.Organizer;

/// <summary>
/// The Add box: an edit box whose Enter adds the line as an item and
/// leaves the user in the box for the next. A double quote toggles raw
/// mode and says so, "raw on" and "raw off", in place of echoing the
/// character: inside quotes a comma is text and the parser does not
/// apply.
/// </summary>
public sealed class AddBox : EditBox
{
    public AddBox(IWidgetContainer parent, string name) : base(parent, name)
    {
        SelectAllOnFocus = false;
    }

    /// <summary>A line was entered. Raised after dispatch settles.</summary>
    public event Action<string>? Submitted;

    /// <summary>Put a refused line back, the cursor at its end, to be
    /// finished: what is said is why it was refused, not the line.</summary>
    public void Restore(string line)
    {
        Text = line;
        CursorPosition = line.Length;
        Suppress(Fields.Value);
    }

    /// <summary>Speak from the box: the add's confirmation.</summary>
    public void Say(string text) => Announce(text);

    protected override bool OnInput(in InputEvent input)
    {
        if (input.Kind == InputKind.TypeChar && input.Ch == '"')
        {
            var (from, to) = Selection is var (a, c) ? (Math.Min(a, c), Math.Max(a, c)) : (CursorPosition, CursorPosition);
            ReplaceRange(from, to, "\"");
            CursorPosition = from + 1;
            var raw = Text[..CursorPosition].Count(ch => ch == '"') % 2 == 1;
            Announce(raw ? "raw on" : "raw off");
            PostChanged();
            return true;
        }
        if (input.Kind != InputKind.Activate)
            return base.OnInput(input);
        var line = Text;
        if (Concepts.Collapse(line).Length == 0)
            return true;
        Text = "";
        // What the line came to is the news, not "blank".
        Suppress(Fields.Value);
        Post(() => Submitted?.Invoke(line));
        return true;
    }
}
