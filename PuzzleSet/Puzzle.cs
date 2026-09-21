using System.Globalization;
using Srui;

namespace Lightspeed.PuzzleSet;

/// <summary>The program's whole audio vocabulary.</summary>
public enum PuzzleSound
{
    None,
    Move,
    Success,
    Fail,
}

/// <summary>What a move came to: whether it was one at all, the lines
/// to say, and the sound, pitched in semitones from the file's own
/// pitch. A refused move (not a number, out of range) is said and
/// forgotten; only accepted moves are recorded, because a save is the
/// list of them.</summary>
public sealed record MoveResult(
    bool Accepted, IReadOnlyList<string> Lines,
    PuzzleSound Sound = PuzzleSound.None, double Semitones = 0)
{
    public static MoveResult Refused(string line) => new(false, new[] { line });

    public static MoveResult Played(PuzzleSound sound, double semitones, params string[] lines) =>
        new(true, lines, sound, semitones);
}

/// <summary>
/// One puzzle. A puzzle is deterministic: what it does depends on its
/// settings, its streams, and the moves applied, and on nothing else -
/// no clock, no System.Random, no state outside the object. That is
/// the whole price of being saveable, because a save is the settings,
/// the seed, and the moves, replayed into a fresh puzzle, and the
/// program above writes it; a puzzle holds no serialization code.
/// <see cref="Version"/> moves whenever a change would make an old
/// list of moves play out differently, and a save from another version
/// is declined.
///
/// Settings are inherited by overriding <see cref="Settings"/> and
/// putting the base's after one's own, which leaves the root's seed
/// last in the tab order.
/// </summary>
public abstract class Puzzle
{
    /// <summary>The stable identity: in saves, in search results, in
    /// the settings document. Never changes once shipped.</summary>
    public abstract string Key { get; }

    public abstract string Name { get; }

    public abstract string Instructions { get; }

    public virtual int Version => 1;

    /// <summary>Blank draws one. Never remembered between games: a
    /// remembered seed would quietly make every game the same one.</summary>
    public TextSetting Seed { get; } = new("seed", "Seed")
    {
        Description = "The same seed gives the same game. Blank for a random one.",
    };

    public virtual IEnumerable<PuzzleSetting> Settings()
    {
        yield return Seed;
    }

    /// <summary>Begin a game under the current settings. Returns the
    /// opening lines, not including <see cref="Status"/>.</summary>
    public abstract IReadOnlyList<string> Start(Streams streams);

    /// <summary>Where the game stands, in a line: said after the
    /// opening, after a load, and on an empty entry.</summary>
    public abstract string Status { get; }

    public abstract MoveResult Apply(string move);

    public bool Finished { get; protected set; }

    /// <summary>What the default input box is called: what is typed
    /// into it ("Bet", "Number").</summary>
    protected virtual string InputName => "Move";

    /// <summary>Whether an accepted move is put in the output list as
    /// "> move". A typed move belongs there; a board puzzle's slides
    /// would be a hundred lines of noise.</summary>
    protected internal virtual bool TranscribesMoves => true;

    /// <summary>Build what the game is played with into
    /// <paramref name="parent"/>, and return the widgets built, in
    /// order: a game opens on the first, and the program removes them
    /// all when the game goes. The program puts the output list after
    /// them, so every puzzle has one. The default is a box for typing a move into; a puzzle
    /// with a board builds that instead. Whatever is built, a move
    /// still reaches the game as a string through
    /// <paramref name="submit"/>, because a save is the list of them,
    /// and an empty one asks where things stand. A sound the widgets
    /// want of their own - a click as a cursor moves - goes through
    /// <paramref name="play"/>; the program owns the sounds. Widgets
    /// here may read the puzzle but hold no state of their own that a
    /// replay would not rebuild: a loaded game arrives with its moves
    /// already applied.</summary>
    public virtual IReadOnlyList<Widget> BuildInput(
        IWidgetContainer parent, Action<string> submit, Action<PuzzleSound, double> play)
    {
        var box = new LineBox(parent, InputName);
        box.Submitted += submit;
        return new Widget[] { box };
    }
}

/// <summary>A single-line edit box whose Enter hands over the line and
/// clears the box, where an ordinary one passes Enter to the layer's
/// primary widget.</summary>
public sealed class LineBox : EditBox
{
    public LineBox(IWidgetContainer parent, string name) : base(parent, name)
    {
    }

    /// <summary>A line was entered. Raised after dispatch settles.</summary>
    public event Action<string>? Submitted;

    protected override bool OnInput(in InputEvent input)
    {
        if (input.Kind != InputKind.Activate)
            return base.OnInput(input);
        var line = Text;
        Text = "";
        // The user emptied it by pressing Enter; what the line came to
        // is the news, not "blank".
        Suppress(Fields.Value);
        Post(() => Submitted?.Invoke(line));
        return true;
    }
}

/// <summary>A puzzle's setting: a value with a string form (what a save
/// and the settings document hold) and the widget that edits it in the
/// menu. The same get-and-set shape as the shell's SettingDescriptor,
/// but rendered inline, in tab order, where the Settings screen's
/// renderer is a list with its editors in dialogs.</summary>
public abstract class PuzzleSetting
{
    protected PuzzleSetting(string key, string name)
    {
        Key = key;
        Name = name;
    }

    public string Key { get; }
    public string Name { get; }
    public string? Description { get; init; }

    /// <summary>The value as text. A write that does not parse, or
    /// falls outside the range, is ignored: a save or a settings
    /// document from elsewhere must not be able to break a puzzle.</summary>
    public abstract string Text { get; set; }

    public Widget Build(IWidgetContainer parent)
    {
        var widget = BuildWidget(parent);
        if (Description is { } description)
            widget.Description = description;
        return widget;
    }

    protected abstract Widget BuildWidget(IWidgetContainer parent);
}

public sealed class WholeNumberSetting : PuzzleSetting
{
    private readonly int _min, _max, _step, _largeStep;

    public WholeNumberSetting(
        string key, string name, int value, int min, int max, int step = 1, int largeStep = 10)
        : base(key, name)
    {
        (_min, _max, _step, _largeStep) = (min, max, step, largeStep);
        Value = value;
    }

    public int Value { get; private set; }

    public override string Text
    {
        get => Value.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                && parsed >= _min && parsed <= _max)
                Value = parsed;
        }
    }

    protected override Widget BuildWidget(IWidgetContainer parent)
    {
        var slider = new Slider(parent, Name, Value, _min, _max, _step, _largeStep);
        slider.Changed += () => Value = (int)Math.Round(slider.Number);
        return slider;
    }
}

public sealed class ChoiceSetting : PuzzleSetting
{
    private readonly (string Key, string Label)[] _options;
    private int _index;

    public ChoiceSetting(string key, string name, params (string Key, string Label)[] options)
        : base(key, name) => _options = options;

    /// <summary>The chosen option's key.</summary>
    public string Value => _options[_index].Key;

    public override string Text
    {
        get => Value;
        set
        {
            var index = Array.FindIndex(_options, o => o.Key == value);
            if (index >= 0)
                _index = index;
        }
    }

    protected override Widget BuildWidget(IWidgetContainer parent)
    {
        var list = new ListBox(parent, Name, _options.Select(o => o.Label).ToArray())
        {
            SelectedIndex = _index,
        };
        list.Changed += () => _index = Math.Max(list.SelectedIndex, 0);
        return list;
    }
}

public sealed class ToggleSetting : PuzzleSetting
{
    public ToggleSetting(string key, string name, bool value = false)
        : base(key, name) => Value = value;

    public bool Value { get; private set; }

    public override string Text
    {
        get => Value ? "true" : "false";
        set
        {
            if (bool.TryParse(value, out var parsed))
                Value = parsed;
        }
    }

    protected override Widget BuildWidget(IWidgetContainer parent)
    {
        var box = new CheckBox(parent, Name, Value);
        box.Toggled += isChecked => Value = isChecked;
        return box;
    }
}

public sealed class TextSetting : PuzzleSetting
{
    public TextSetting(string key, string name, string value = "")
        : base(key, name) => Text = value;

    public override string Text { get; set; }

    protected override Widget BuildWidget(IWidgetContainer parent)
    {
        var box = new EditBox(parent, Name, Text);
        box.Changed += () => Text = box.Text;
        return box;
    }
}
