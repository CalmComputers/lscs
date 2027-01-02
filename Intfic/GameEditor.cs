using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

namespace Lightspeed.Intfic;

/// <summary>The source: a multiline box with the editor's commands,
/// and indentation, which in Inform 7 is in tabs and means something.
/// Tab itself moves to the console unless the keys are locked, so Enter
/// keeps the line's indent and adds to it after what opens a block, and
/// two commands change it. Shift+Enter makes a line below and leaves this
/// one whole, or the two are the other way around.</summary>
internal sealed class SourceBox : EditBox, ICommandOwner
{
    public CommandSet Commands { get; }

    private readonly GameLanguage _language;
    private readonly Func<bool> _autoIndent;
    private readonly Func<bool> _alternate;
    private readonly KeyLock _lock;

    /// <summary>The names offered while the keys are locked, in a
    /// language that has any.</summary>
    private Suggestions? Suggestions { get; }

    /// <param name="autoIndent">Whether Enter indents, asked at each one,
    /// so the Settings screen's toggle applies to a box already open.</param>
    /// <param name="alternate">Whether Enter and Shift+Enter have changed
    /// places, asked at each one.</param>
    public SourceBox(IWidgetContainer parent, CommandBindings? bindings, GameLanguage language, Func<bool> autoIndent, Func<bool> alternate, KeyLock keys, string name) : base(parent, name, multiline: true)
    {
        _language = language;
        _autoIndent = autoIndent;
        _alternate = alternate;
        _lock = keys;
        SkipIndentation = true;
        Commands = new CommandSet(bindings, "Game Creator");
        if (language.Completer is { } completer) Suggestions = new Suggestions(this, () => Offered?.Invoke(completer), () => Wanted?.Invoke(completer), completer);
    }

    /// <summary>What the text is in: in an Inform 7 game, an extension's
    /// is not the game's.</summary>
    public GameLanguage Language => _language;

    /// <summary>What can be written at the cursor, or null while nothing
    /// is to be offered.</summary>
    public Func<Completer, List<CompletionItem>?>? Offered { get; init; }

    /// <summary>What the call around the cursor takes there, or null for
    /// nothing to say.</summary>
    public Func<Completer, string?>? Wanted { get; init; }

    /// <summary>The name being offered, if one is.</summary>
    public CompletionItem? Offering => _lock.On ? Suggestions?.Offered : null;

    /// <summary>Keep what is offered while the focus is in a dialog about
    /// it.</summary>
    public void HoldOffer() => Suggestions?.Hold();

    /// <summary>One step of indent, as this source has it: a tab, unless
    /// the line has spaces, or has nothing and more of the others have
    /// spaces. Then it is as many as its blocks most often go in by.</summary>
    private string Step(string indent)
    {
        if (indent.Contains('\t')) return "\t";
        var lines = Text.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (indent.Length == 0 && lines.Count(l => l.StartsWith("  ", StringComparison.Ordinal)) <= lines.Count(l => l[0] == '\t')) return "\t";
        var depths = lines.Select(l => l.Length - l.TrimStart(' ').Length).ToList();
        var usual = depths.Zip(depths.Skip(1), (a, b) => b - a).Where(by => by is >= 2 and <= 8).GroupBy(by => by).MaxBy(g => g.Count())?.Key;
        return new string(' ', usual ?? 4);
    }

    /// <summary>An indent with a step less to it.</summary>
    private string Less(string indent) => indent.Length == 0 ? ""
        : indent[(indent[0] == '\t' ? 1 : Math.Min(Step(indent).Length, indent.TakeWhile(c => c == ' ').Count()))..];

    private static string IndentOf(string line) => line[..(line.Length - line.TrimStart('\t', ' ').Length)];

    private static string Spoken(string indent) => indent.Contains(' ')
        ? indent.Length == 1 ? "1 space" : $"{indent.Length} spaces"
        : indent.Length switch { 0 => "No tabs", 1 => "1 tab", _ => $"{indent.Length} tabs" };

    /// <summary>Say an indent this box changed, as heard: the next line
    /// read says its own only if it differs. The words are ours whatever
    /// Settings has for indentation, and its tone plays with them.</summary>
    private void Tell(string indent)
    {
        HeardIndent = Indentation.Of(indent);
        Promulgate(new AccessibilityEvent.Announce(Spoken(indent), this) { Indent = HeardIndent });
    }

    // ── For the suggestions, which speak and write as the box ──

    public void Say(string text) => Announce(text);

    public void Put(int start, int end, string text, int cursor)
    {
        ReplaceRange(start, end, text);
        CursorPosition = cursor;
        PostChanged();
    }

    protected override void OnFocusGained()
    {
        base.OnFocusGained();
        Suggestions?.Focused();
    }

    protected override bool OnInput(in InputEvent input)
    {
        if (!_lock.On) Suggestions?.Close();
        if (Commands.TryHandle(input))
        {
            Suggestions?.Commanded();
            return true;
        }
        if (_lock.On && Suggestions?.Take(input) == true) return true;
        if (_lock.On && Suggestions?.Leaves(input) == true) return true;
        var handled = true;
        if (_lock.On && input.Kind is (InputKind.NavigateNext or InputKind.NavigatePrev)) TabKey(input.Kind == InputKind.NavigateNext ? 1 : -1);
        else if (Suggestions?.Closes(input) == true)
        {
            var at = CursorPosition - LineStartAt(CursorPosition);
            Echo(")", LineTextAt(CursorPosition)[..at]);
            CursorPosition++;
            Suppress(Fields.Value, Fields.SelectedText);
        }
        else handled = Write(input);
        if (_lock.On) Suggestions?.Follow(input);
        else Suggestions?.Unlocked();
        return handled;
    }

    /// <summary>Put in a name chosen from the list of them.</summary>
    public void PutName(CompletionItem item, int start, int end) => Suggestions?.Accept(item, start, end, null);

    /// <summary>Tab, or Shift+Tab, while the keys are locked: the indent of
    /// the line, from anywhere in it. Past the start of a row's text in an
    /// Inform 7 table, Tab is what separates the columns.</summary>
    private void TabKey(int by)
    {
        var column = CursorPosition - LineStartAt(CursorPosition);
        if (by > 0 && Selection is null && column > IndentOf(LineTextAt(CursorPosition)).Length && _language.InTable(LinesUp()))
            base.OnInput(InputEvent.TypeChar('\t'));
        else Indent(by);
    }

    /// <summary>A new line below the cursor's, from anywhere in it and
    /// without breaking it, indented as Enter at its end would. With
    /// Autoindent off it has the same indent.</summary>
    private void LineBelow()
    {
        var line = LineTextAt(CursorPosition);
        var end = LineStartAt(CursorPosition) + line.Length;
        var was = IndentOf(line);
        var (from, indent) = _autoIndent() ? NextLine(end) : (end, was);
        // The last word is news only to someone who was at the end of it.
        Echo("\n", CursorPosition == end && Selection is null ? line : "");
        Put(from, end, "\n" + indent, from + 1 + indent.Length);
        if (indent != was) Tell(indent);
    }

    /// <summary>The indent of a line started at a place, and where the
    /// break before it goes: there, or for a line of nothing but its
    /// indent, in place of that.</summary>
    private (int From, string Indent) NextLine(int at)
    {
        var line = LineTextAt(at);
        var start = LineStartAt(at);
        // Enter on a line of nothing but its indent ends the paragraph,
        // as a blank line does in Inform.
        if (line.Length > 0 && string.IsNullOrWhiteSpace(line)) return (start, _language.Margin(Text[..start]));
        var indent = IndentOf(line[..(at - start)]);
        if (_language.Begins(Text[..at])) indent += Step(indent);
        else if (_language.Ended(Text[..at]) is { } ended) indent = IndentOf(LineTextAt(ended));
        return (at, indent);
    }

    /// <summary>Say a character as typed after this, with the word it
    /// finishes, as the box does for one it types itself.</summary>
    private void Echo(string character, string before)
    {
        var from = before.Length;
        while (from > 0 && (char.IsLetterOrDigit(before[from - 1]) || before[from - 1] == '_')) from--;
        // An underscore at the end has had the word said already.
        var word = before.EndsWith('_') ? "" : before[from..];
        Promulgate(new AccessibilityEvent.Typing(this, character, word.Length == 0 ? null : word, TypingKind.Insert));
    }

    private IEnumerable<string> LinesUp()
    {
        for (var line = LineColumnAt(CursorPosition).Line; line >= 0; line--) yield return LineTextAt(PositionAt(line, 0));
    }

    /// <summary>What a key does that is neither a command nor the lock's.</summary>
    private bool Write(in InputEvent input)
    {
        if (input.Kind is not (InputKind.Activate or InputKind.SecondaryActivate)) return Typed(input);
        if (input.Kind == InputKind.SecondaryActivate == _alternate()) return Typed(InputEvent.Simple(InputKind.Activate));
        LineBelow();
        return true;
    }

    private bool Typed(in InputEvent input)
    {
        if (Selection is not null || !_autoIndent()) return base.OnInput(input);
        if (input.Kind == InputKind.TypeChar)
        {
            if (!base.OnInput(input)) return false;
            Close();
            return true;
        }
        if (input.Kind != InputKind.Activate) return base.OnInput(input);
        var line = LineTextAt(CursorPosition);
        var start = LineStartAt(CursorPosition);
        var before = line[..Math.Min(CursorPosition - start, line.Length)];
        var was = IndentOf(before);
        var (from, indent) = NextLine(CursorPosition);
        var to = line.Length > 0 && string.IsNullOrWhiteSpace(line) ? start + line.Length : from;
        if (indent.Length == 0 && from == to)
        {
            // A line break alone is typing, and is undone with the rest of it.
            if (!base.OnInput(input)) return false;
        }
        else
        {
            // The line and its indent as one edit, for one undo.
            Echo("\n", before);
            Put(from, to, "\n" + indent, from + 1 + indent.Length);
        }
        if (indent != was) Tell(indent);
        return true;
    }

    /// <summary>Line up the line, if what was just typed ends a block,
    /// with the one that opened the block.</summary>
    private void Close()
    {
        var cursor = CursorPosition;
        var start = LineStartAt(cursor);
        var line = LineTextAt(cursor)[..(cursor - start)];
        if (!_language.Closes(line) || _language.Opened(Text[..cursor]) is not { } opened) return;
        var was = IndentOf(line);
        var indent = IndentOf(LineTextAt(opened));
        if (indent == was) return;
        Put(start, start + was.Length, indent, cursor - was.Length + indent.Length);
        Tell(indent);
    }

    /// <summary>One step more or less on the cursor's line, or on every
    /// line the selection touches, as one edit.</summary>
    public void Indent(int by)
    {
        var selection = Selection;
        var (anchor, cursor) = selection ?? (CursorPosition, CursorPosition);
        var (from, to) = (Math.Min(anchor, cursor), Math.Max(anchor, cursor));
        var first = LineColumnAt(from).Line;
        var last = LineColumnAt(to).Line;
        if (last > first && LineColumnAt(to).Column == 0) last--;
        var start = PositionAt(first, 0);
        var end = LineEndAt(PositionAt(last, 0));
        var lines = Text[start..end].Split('\n');
        // By the first with any, so that a block keeps to one kind.
        var step = Step(lines.Select(IndentOf).FirstOrDefault(i => i.Length > 0) ?? "");
        var changed = lines.Select(l => by < 0 ? Less(IndentOf(l)) + l[IndentOf(l).Length..]
            : lines.Length > 1 && l.Length == 0 ? l : step + l).ToArray();

        // The ends of the selection keep to their text; one at the start
        // of a line stays there, so that the line is still whole.
        int Moved(int place)
        {
            var (line, column) = LineColumnAt(place);
            if (line > last) return place + changed.Sum(l => l.Length) - lines.Sum(l => l.Length);
            var at = start + changed.Take(line - first).Sum(l => l.Length + 1);
            var more = changed[line - first].Length - lines[line - first].Length;
            return at + (column == 0 && selection is not null ? 0 : Math.Max(0, column + more));
        }
        var (movedAnchor, movedCursor) = (Moved(anchor), Moved(cursor));
        if (!changed.SequenceEqual(lines))
        {
            ReplaceRange(start, end, string.Join('\n', changed));
            if (selection is null) CursorPosition = movedCursor; else Selection = (movedAnchor, movedCursor);
            PostChanged();
        }
        Tell(IndentOf(changed[0]));
    }

    public override bool ReservesKey(KeyCombo combo) => Commands.Reserves(combo) || combo == KeyCombo.WithShift(Key.Enter) || base.ReservesKey(combo);
}

/// <summary>A game's files: a list, each with a source box that shows
/// while the cursor is on it. Enter goes to the box, as Tab does.</summary>
internal sealed class FileList : TabControl, ICommandOwner
{
    public CommandSet Commands { get; }
    private readonly Action _enter;

    public FileList(IWidgetContainer parent, CommandBindings? bindings, Action enter) : base(parent, "Files")
    {
        Role = Role.List;
        _enter = enter;
        Commands = new CommandSet(bindings, "Game Files");
    }

    protected override bool OnInput(in InputEvent input)
    {
        if (Commands.TryHandle(input)) return true;
        if (input.Kind != InputKind.Activate) return base.OnInput(input);
        // The box shows once this input has settled.
        Post(_enter);
        return true;
    }

    public override bool ReservesKey(KeyCombo combo) => Commands.Reserves(combo) || base.ReservesKey(combo);
}

/// <summary>One file of a game: its box, and the place in the list that
/// shows it. The path is null until the game is first saved.</summary>
internal sealed class SourceFile(SourceBox box, Tab tab, string name, string? path)
{
    public SourceBox Box => box;
    public Tab Tab => tab;
    public string Name { get; set; } = name;
    public string? Path { get; set; } = path;
    public string Newline { get; set; } = "\n";
    public bool Dirty { get; set; }

    /// <summary>One of the library's, in the list because it was asked
    /// for, and until it is taken out.</summary>
    public bool Library { get; set; }

    /// <summary>What we put in it, for one we made because the game named
    /// it, until it is written.</summary>
    public string? Made { get; set; }
}

/// <summary>The game creator: a source box for one language, or one for
/// each of a game's files, beside Intfic's console. It owns the project, its files, and its builds; a build
/// that works is handed to the instance, which plays it.</summary>
internal sealed class GameEditor
{
    private readonly ProgramContext _context;
    private readonly FileIndexService _index;
    private readonly FileDialogs _files;
    private readonly IntficSettings _settings;
    private readonly IGameCompiler _compiler;
    private GameLanguage _language;
    private readonly ConsolePane _console;
    private readonly Action<string, string, bool> _play;
    private readonly KeyLock _lock = new();
    private readonly CancellationTokenSource _closing = new();

    /// <summary>The game's files, with the project file last, or if there
    /// is none, the main source first.</summary>
    private readonly FileList _list;
    private List<SourceFile> _sources = [];

    private string? _project;

    /// <summary>Where a game with no project yet is written to be
    /// compiled: a project of its own in the data folder, made by the
    /// first build.</summary>
    private string? _draft;
    private GameSettings _build = new();
    private bool _dirty;
    private int _dialogs;
    private Task<BuildResult>? _building;
    private string _find = "";

    /// <summary>The title of the example an extension was last tried
    /// in.</summary>
    private string? _example;

    /// <summary>The last build's problems, each with the text of its
    /// line then, which finds it again once the lines have moved.</summary>
    private List<(Problem Problem, string? Text)> _errors = [];
    private int _error = -1;

    /// <summary>The lines of the game's files as they were in the build
    /// the index is of, for the same.</summary>
    private readonly Dictionary<string, string[]> _indexed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For an extension, where the lines of the game it was tried
    /// in are in it.</summary>
    private IReadOnlyList<int?> _exampleLines = [];

    private SruiApp App => _context.App;

    /// <summary>The box in view.</summary>
    public SourceBox Source => Current.Box;

    public void FocusFiles() => _list.Focus();

    private SourceFile Current => _sources.First(s => s.Tab == _list.ActiveTab);

    /// <summary>The project file, which is text like the rest, where the
    /// language has one.</summary>
    private SourceFile Makefile => _sources[^1];
    private ListingLanguage? Listing => _language as ListingLanguage;

    /// <summary>The sources and headers: every file but the project's.</summary>
    private IEnumerable<SourceFile> Parts => _sources.Take(PartCount);
    private int PartCount => _sources.Count - (_language.HasProjectFile ? 1 : 0);

    private SourceFile Main => _sources[0];

    /// <summary>The file that has the settings, where they are in the
    /// text, and that the list of files is worked out from.</summary>
    private SourceFile Configured => _language.HasProjectFile ? Makefile : Main;

    /// <summary>The file the title is in, or is to go in.</summary>
    private SourceFile Titled => _sources.FirstOrDefault(s => !s.Library && _language.Details(s.Box.Text).Title.Length > 0) ?? _sources[0];

    /// <summary>Whether a dialog of ours is open.</summary>
    public bool InDialog => _dialogs > 0;

    private string Name => _project is null ? "Untitled" : _language.NameOf(_project);

    public GameLanguage Language => _language;

    /// <summary>Whether the debug tools are up, and so what they can show
    /// is to be kept in a build.</summary>
    public Func<bool> Debugging { get; init; } = () => false;

    /// <summary>What Inform 7 knows of the game, from the last build that
    /// worked, or null before there is one.</summary>
    public GameIndex? Index { get; private set; }

    /// <summary>There is a new index.</summary>
    public event Action? Indexed;

    /// <summary>The folder the game being made is kept in.</summary>
    public string? Folder => Path.GetDirectoryName(_project);

    /// <param name="play">The story built, the file to keep it as, and
    /// whether the last session's commands are to be sent again.</param>
    public GameEditor(ProgramContext context, FileIndexService index, FileDialogs files, IntficSettings settings,
        IGameCompiler compiler, GameLanguage language, ConsolePane console, Action<string, string, bool> play)
    {
        _context = context;
        _index = index;
        _files = files;
        _settings = settings;
        _lock.On = settings.RememberLocks && settings.SourceLocked;
        _compiler = compiler;
        _language = language;
        _console = console;
        _play = play;
        _list = new FileList(App, context.Shell.Bindings, () => Source.Focus())
        {
            KeyHelp = "Up and Down Arrow choose a file, and Enter goes to its text.\n"
                + "Control+N makes a new file. Delete takes a file out of the game, and leaves it in the game's folder.\n"
                + (language is ListingLanguage listing
                    ? $"Alt+Up and Alt+Down change the order the files are put together in. {listing.OrderHelp}\n"
                        + "The last file is the project file, which lists the others and the libraries the game uses."
                    : "The first file is the main one. The others are the files it uses, and the files that those use."),
        };
        var first = language.Templates[0];
        Start(first, SourceOf(first), Defaults(first));
        AddCommands();
        context.CloseGuard = CloseRequested;
        context.Hosted.Closed += _closing.Cancel;
        NameTask();
    }

    /// <summary>A template's settings before anything is chosen.</summary>
    private GameSettings Defaults(GameTemplate template) => (template.Language ?? _language).Settings(null, template.Source) with { Basic = template.Basic };

    private bool IsExtension => _language is Inform7ExtensionLanguage;

    /// <summary>Whether a dialog that adds or takes away files is of no
    /// use, having said why.</summary>
    private bool IsOneFile()
    {
        if (IsExtension) App.Announce("An extension is a single file.");
        return IsExtension;
    }

    /// <summary>A template's source as this author indents.</summary>
    private string SourceOf(GameTemplate template) => _settings.AutoIndent ? template.Source : template.Unindented;

    /// <summary>Begin a new game from a template, with its source as given.</summary>
    private void Start(GameTemplate template, string source, GameSettings build)
    {
        _language = template.Language ?? _language;
        if (Listing is { } listing)
        {
            var files = listing.Begin("Untitled", template, source);
            files[^1] = files[^1] with { Text = listing.Change(null, files[^1].Text, build) };
            Load(files);
        }
        else Load([new(MainName(_language.ProjectFile("Untitled")), null, source)]);
        _build = build;
        WarmCompletion();
    }

    private string MainName(string project) => Path.GetFileName(_language.MainOf(project));

    /// <param name="language">What the box's text is in.</param>
    private string Help(GameLanguage language) => _language.BuildHelp
        + "F8 and Shift+F8 move through the errors or warnings from the last compile.\n"
        + "Tab moves to the console, and Tab or Shift+Tab brings you back.\n"
        + "Control+Shift+Space locks the keys, so that Tab and Shift+Tab indent the line instead, and releases them again. While the keys are locked, Alt with the arrow keys or a letter still moves you around. The console has a lock of its own.\n"
        + "Shift+Enter starts a new line below this one, from anywhere in it. Control+Shift+Enter makes Enter do that and Shift+Enter break the line, or puts them back.\n"
        + "F1 reads about the name at the cursor or the closest one to it. Shift+F1 opens this help.\n"
        + (_language is Inform7Language ? "Shift+Space lists the names and phrases you can use. Once your game has compiled, Control+D pops up the index, which has everything in your game.\n"
            : _language is CalmAdventureLanguage ? "Shift+Space lists the names and phrases you can use, with what fits where you are first.\n"
            : _language.Completer is null ? "" : "Shift+Space lists the names you can use.\n")
        + language.KeyHelp;

    /// <summary>A file's box, and its line in the list.</summary>
    private SourceFile Make(string name, string? path, string text, int at)
    {
        var tab = _list.InsertTab(at, name);
        var language = _language is Inform7Language && _language.FilePath(Home, name) is { } place && InformExtension.IsSource(place) ? Inform7ExtensionLanguage.Instance : _language;
        var box = new SourceBox(tab.Panel!,_context.Shell.Bindings, language, () => _settings.AutoIndent, () => _settings.AlternateNewline, _lock, name)
        {
            Offered = Offer,
            Wanted = Want,
            KeyHelp = Help(language),
        };
        var file = new SourceFile(box, tab, name, path);
        box.Changed += () => SetDirty(file);
        Fill(file, text);
        SourceCommands(box.Commands);
        return file;
    }

    private static void Fill(SourceFile file, string text)
    {
        file.Newline = text.IndexOf('\n') is > 0 and var at && text[at - 1] == '\r' ? "\r\n" : "\n";
        file.Box.Text = text.ReplaceLineEndings("\n");
        file.Box.CursorPosition = 0;
        file.Box.Suppress(Fields.Value, Fields.SelectedText);
        file.Dirty = false;
    }

    private void SourceCommands(CommandSet commands)
    {
        void Edit(string name, Action execute, KeyCombo binding, string description, Func<bool>? enabled = null, string category = "Edit") =>
            commands.Add(new Command { Name = name, Category = category, Execute = execute, Binding = binding, Description = description, Enabled = enabled });
        Edit("Save Project", () => Save(), KeyCombo.WithCtrl(Key.Char('s')),
            "Save your source. A new project asks for a name and a place first.", () => _dirty || _project is null, "File");
        Edit("Save Project As", () => SaveAs(null), KeyCombo.CtrlShift(Key.Char('s')),
            _language.SaveAsDescription, category: "File");
        Edit("Open Project", AskOpen, KeyCombo.WithCtrl(Key.Char('o')),
            _language.OpenDescription, category: "File");
        Edit("Find", FindDialog, KeyCombo.WithCtrl(Key.Char('f')), "Search your source for a word or phrase");
        Edit("Find Next", () => FindStep(1), KeyCombo.Plain(Key.F(3)), "Go to the next place your last search was found", () => _find.Length > 0);
        Edit("Find Previous", () => FindStep(-1), KeyCombo.WithShift(Key.F(3)), "Go to the previous place your last search was found", () => _find.Length > 0);
        Edit("Go To Line", GoToLine, KeyCombo.WithCtrl(Key.Char('g')), "Go to a line by its number");
        Edit("Smart Jump", OutlineDialog, KeyCombo.WithCtrl(Key.Char('j')), _language.OutlineDescription + ". Type to narrow the list.");
        // In a string or a comment it is a space: Shift is often still
        // down between two capitals.
        // The box's own help is Shift+F1.
        if (_language.Completer is { } explainer)
            Edit("Explain", () =>
            {
                if (Explanation(explainer) is not { } text) { App.Announce("Nothing to explain"); return; }
                Source.HoldOffer();
                ExplainDialog(text);
            }, KeyCombo.Plain(Key.F(1)),
                "Read what the name at the cursor is, what it takes, and the comment written above it. Inside a call's parentheses, this includes what is being called. With neither at the cursor, it is about the closest name on the line, or on the lines beside it. While autocomplete is offering a name, it is about that one.");
        if (_language.Completer is { } completer)
            Edit("Complete", () => CompleteDialog(completer), KeyCombo.WithShift(Key.Space),
                "List the names you can use where the cursor is, from your game and its library, and put in the one you choose. Type to narrow the list.",
                () => (!_language.HasProjectFile || Current != Makefile) && !completer.InText(Source.Text, Source.CursorPosition));
        Edit("Newline Mode", () =>
        {
            _settings.AlternateNewline = !_settings.AlternateNewline;
            App.Announce(_settings.AlternateNewline ? "Alternate newline mode" : "Normal newline mode");
        }, KeyCombo.CtrlShift(Key.Enter),
            "Swap what Enter and Shift+Enter do. Normally Enter breaks the line where you are, and Shift+Enter starts a new line below it. This is remembered the next time you open Intfic.");
        Edit("Indent", () => Source.Indent(1), KeyCombo.WithCtrl(Key.Char(']')), _language.IndentDescription);
        Edit("Outdent", () => Source.Indent(-1), KeyCombo.WithCtrl(Key.Char('[')),
            "Remove a tab from the start of this line, or of every selected line. Where your source is indented with spaces, both commands use spaces.");
    }

    /// <summary>The lock that is for where the focus is, or null where it
    /// is the console's: not in a source or the list of them.</summary>
    public KeyLock? LockHere => App.FocusedWidget is SourceBox or FileList ? _lock : null;

    private void AddCommands()
    {
        FileCommands(_list);
        // From the console too, where the last build is being played.
        void Project(string name, Action execute, KeyCombo binding, string description, Func<string>? label = null) =>
            _context.AppCommands.Add(new Command { Name = name, Label = label, Category = "Game Creator", Execute = execute, Binding = binding, Description = description, Enabled = () => !InDialog });
        var extensions = _language is Inform7Language;
        Project("Run", () => Run(replay: false), KeyCombo.Plain(Key.F(5)),
            "Save your game, compile it, and start it in the console. If there are errors, they are listed and the last version that worked stays loaded. A new game runs without being saved until you save it yourself."
            + (extensions ? " For an extension, this starts the example the cursor is in, or else the last one you ran, or the first." : ""));
        Project("Run and Replay", () => Run(replay: true), KeyCombo.WithShift(Key.F(5)),
            _language.ReplayDescription);
        Project("Export", () => { if (IsExtension) WithSource(Install); else Export(); }, KeyCombo.Plain(Key.F(6)),
            "Create a finished game file to give to other people. The testing commands are left out unless Project Settings says to keep them."
            + (extensions ? " For an extension, this installs a copy, either for all of your games or for one that you choose." : ""),
            () => IsExtension ? "Install Extension" : "Export");
        Project("Project Settings", SettingsDialog, KeyCombo.Plain(Key.F(7)),
            _language.SettingsDescription);
        Project("Next Error", () => ErrorStep(1), KeyCombo.Plain(Key.F(8)),
            "Go to the line with the next error or warning from the last compile, and read what is wrong with it");
        Project("Previous Error", () => ErrorStep(-1), KeyCombo.WithShift(Key.F(8)),
            "Go to the line with the previous error or warning from the last compile, and read what is wrong with it");
        void Library(string name, Action execute, string description) =>
            _context.AppCommands.Add(new Command { Name = name, Category = "Game Creator", Execute = () => WithProject(execute), Description = description, Enabled = () => !InDialog });
        if (_language is Tads3Language)
            Library("Customize Library", CustomizeLibrary,
                "Copy adv3 or adv3Lite, whichever this game uses, into the game's folder, and use the copy from now on. You can change anything in it, and it stays the same when Intfic is updated. To go back to the original, delete the copy.");
        if (_language.HasOwnLibrary)
            Library("Open Library File", OpenLibraryFile,
                "Choose a file from this game's own library, to read or change it. It joins the list of files, and Delete there closes it again.");
        if (_language is CalmAdventureLanguage)
            _context.AppCommands.Add(new Command
            {
                Name = "Open Standard Library", Category = "Game Creator", Execute = OpenLibrary, Enabled = () => !InDialog,
                Description = "Open a folder with a copy of the files that define CalmAdventure's rooms, objects, actions, and patterns, to read how they work. Changing the copy changes nothing in your game.",
            });
    }

    private void OpenLibrary()
    {
        try
        {
            if (_language.Library(_context.DataDirectory, _settings) is { } folder) _context.Shell.OpenPath(folder, isDirectory: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            App.Announce($"Couldn't open the library: {e.Message}");
        }
    }

    // ── A library of the game's own ──

    private OwnLibrary OwnLibrary => _project is { } project ? _language.Own(project, Configured.Box.Text) : new([], []);

    private void CustomizeLibrary()
    {
        var home = Path.GetDirectoryName(_project)!;
        try
        {
            var (folders, text) = TadsProject.Customized(_project!, Makefile.Box.Text);
            if (folders.Count == 0)
            {
                App.Announce(OwnLibrary.Files.Count > 0 ? "This game already has its own library." : "This game doesn't use a library that can be copied.");
                return;
            }
            // What is there may be anything, and is not ours to replace.
            if (folders.Find(f => Path.Exists(Path.Combine(home, f.Name))) is { Name: { } taken })
            {
                App.Announce($"There is already something called {taken} in the game's folder.");
                return;
            }
            foreach (var (from, name) in folders)
            {
                GameFiles.CopyWhole(from, Path.Combine(home, name));
                _index.ApplyCreate(Path.Combine(home, name), isDirectory: true);
            }
            Remake(text);
            WarmCompletion();
            App.Announce($"Copied {string.Join(", ", folders.Select(f => f.Name))} to the game's folder.");
        }
        catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't copy the library: {e.Message}"); }
    }

    private void OpenLibraryFile()
    {
        List<string> files;
        try { files = [.. OwnLibrary.Files.OrderBy(f => NameOf(_project!, f), StringComparer.OrdinalIgnoreCase)]; }
        catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't read the library: {e.Message}"); return; }
        if (files.Count == 0)
        {
            App.Announce(_language is Tads3Language ? "This game doesn't have its own library. Customize Library can make one." : "This game doesn't have its own library.");
            return;
        }
        var dialog = Track(App.OpenDialog());
        // By the file's own name first, since typing goes to that.
        var list = new ListBox(dialog, "", files.Select(f => Path.GetFileName(f) is var name && Path.GetDirectoryName(NameOf(_project!, f)) is { Length: > 0 } folder
            ? $"{name}, {folder}" : name).ToList(), activateItems: true);
        list.Activated += () =>
        {
            if (Reveal(files[list.SelectedIndex]) is { } file) Show(file);
            else App.Announce("Couldn't open the file.");
            dialog.Close();
        };
        dialog.AnnounceOpened();
    }

    private void Show(SourceFile file)
    {
        _list.ActiveTab = file.Tab;
        Source.Focus();
    }

    /// <summary>A file in the list, put there if it is one of the game's
    /// own library's, or null when it is neither or can't be read.</summary>
    private SourceFile? Reveal(string path)
    {
        if (FileAt(path) is { } there) return there;
        try
        {
            if (_project is not { } project || !OwnLibrary.Has(path)) return null;
            var file = Make(NameOf(project, path), path, _language.Read(path), PartCount);
            file.Library = true;
            _sources.Insert(PartCount, file);
            return file;
        }
        catch (Exception e) when (FileError(e)) { return null; }
    }

    private Dialog Track(Dialog dialog)
    {
        _dialogs++;
        dialog.Closed += () => _dialogs--;
        return dialog;
    }

    // ── The project ──

    private void NameTask() => _context.Hosted.Name = $"{(_dirty ? "*" : "")}{Name}, Intfic";

    private void SetDirty(SourceFile file)
    {
        file.Dirty = true;
        if (_dirty) return;
        _dirty = true;
        NameTask();
    }

    /// <summary>Show these files in place of any there were.</summary>
    private void Load(IReadOnlyList<LoadedFile> files)
    {
        // The list is never without one, so that there is always a box.
        var old = _sources;
        _sources = [.. old, .. files.Select((f, i) => Make(f.Name, f.Path, f.Text, old.Count + i))];
        _list.ActiveTab = _sources[old.Count].Tab;
        foreach (var file in old) Drop(file);
        _errors = [];
        _error = -1;
    }

    private void Drop(SourceFile file)
    {
        _sources.Remove(file);
        _list.RemoveTab(file.Tab);
    }

    /// <summary>Open a project, or a source file that is in none, which
    /// becomes a new project's text. Null on success, else why not.</summary>
    public string? Open(string path)
    {
        try
        {
            var project = _language.Locate(path);
            if (Listing is { } listing) OpenFiles(listing, project, path);
            else
            {
                var text = _language.Read(project ?? path);
                Load(project is not null
                    ? [new(MainName(project), _language.MainOf(project), text), .. ReadAll(project, _language.Survey(project, text, _ => null, () => null).Files.Skip(1))]
                    : [new(MainName(_language.ProjectFile("Untitled")), project, text)]);
            }
            _project = project;
            _draft = null;
            _build = _language.Settings(project, Configured.Box.Text);
            LoadIndex();
            _dirty = project is null || _sources.Any(s => s.Dirty);
            if (Listing is not null && project is not null && Reveal(Path.GetFullPath(path)) is { } asked && asked != Makefile) _list.ActiveTab = asked.Tab;
            // One of the parts of an Inform 7 story opens the game too.
            if (Listing is null && FileAt(Path.GetFullPath(path)) is { } part) _list.ActiveTab = part.Tab;
            WarmCompletion();
            NameTask();
            if (project is not null) Remember(project);
            return null;
        }
        catch (Exception e) when (FileError(e))
        {
            return $"Couldn't open project: {(e is FileNotFoundException or DirectoryNotFoundException ? "no source text found." : e.Message)}";
        }
    }

    /// <summary>Files from disk, less any that can't be read.</summary>
    private List<LoadedFile> ReadAll(string project, IEnumerable<string> paths)
    {
        var files = new List<LoadedFile>();
        foreach (var path in paths)
        {
            try { files.Add(new(NameOf(project, path), path, _language.Read(path))); }
            catch (Exception e) when (FileError(e)) { }
        }
        return files;
    }

    private void OpenFiles(ListingLanguage listing, string? project, string path)
    {
        var full = Path.GetFullPath(path);
        // A source with no project, or none yet, gets one around it.
        if (project is null || !File.Exists(project))
        {
            Load(listing.Around(project, full));
            Makefile.Dirty = true;
            return;
        }
        var text = _language.Read(project);
        Load([.. _language.Survey(project, text, _ => null, () => null).Files.Select(f => new LoadedFile(NameOf(project, f), f, _language.Read(f))),
            new(Path.GetFileName(project), project, text)]);
    }

    private string NameOf(string project, string path) => _language.FileName(project, path);

    private SourceFile? FileAt(string path) => _sources.Find(s => path.Equals(s.Path, StringComparison.OrdinalIgnoreCase));

    private static bool FileError(Exception e) => e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private void Remember(string project)
    {
        _settings.LastFolder = Shelf(project) ?? "";
        _context.Shell.Recency.Touch(_language.OpenedBy(project), isDirectory: _language.IsFolder);
    }

    /// <summary>The folder a project is kept in, from the outside: a
    /// folder up, for one that has a folder of its own.</summary>
    private string? Shelf(string project)
    {
        var folder = Path.GetDirectoryName(project);
        return folder is not null && _language.Place(folder + _language.Extension).Equals(project, StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(folder) : folder;
    }

    private string StartFolder() => FileDialogs.StartFolder(_project is null ? null : Shelf(_project), _settings.LastFolder, FileDialogs.Documents);

    private void AskOpen()
    {
        void Ask() => Track(PickProject(_files, StartFolder(), path =>
        {
            if (GameLanguage.Of(path) is not { } language) App.Announce("Not the source of a game.");
            else if (language.Argument != _language.Argument) _context.Shell.Spawn(IntficProgram.ProgramName, path);
            else
            {
                var was = _language;
                _language = language;
                if (Open(path) is not { } failure)
                {
                    // The box the dialog was opened from is gone.
                    Source.Focus();
                    return;
                }
                _language = was;
                App.Announce(failure);
            }
        }));
        if (_dirty) Track(App.Confirm($"Discard unsaved changes to {Name}?", Ask));
        else Ask();
    }

    /// <summary>A file-open dialog in which a project's folder is
    /// picked like a file, where any other folder is entered.</summary>
    public static Dialog PickProject(FileDialogs files, string folder, Action<string> picked, Action? cancelled = null)
    {
        Dialog? dialog = null;
        dialog = files.PushOpenFile(folder, path => { if (path is null) cancelled?.Invoke(); else picked(path); }, configure: pane =>
        {
            void Follow() => pane.EnterOnFolder = pane.SelectedItem is { IsDirectory: true } entry && InformProject.IsProject(entry.Name)
                ? FolderActivation.Deliver : FolderActivation.Descend;
            pane.Changed += Follow;
            pane.DirectoryChanged += _ => Follow();
            Follow();
            pane.FolderActivated += path => { picked(path); dialog!.Close(); };
        });
        return dialog;
    }

    private void Save(Action? then = null)
    {
        if (_project is { } project) SaveTo(project, then);
        else SaveAs(then);
    }

    private void SaveAs(Action? then)
    {
        var title = _language.Details(Titled.Box.Text).Title;
        var suggested = _project is null ? title.Length == 0 ? "Untitled" : Safe(title) : Name;
        Track(_files.PushSaveFile(StartFolder(), suggested, path =>
        {
            if (path is null) return;
            var project = _language.Place(path.EndsWith(_language.Extension, StringComparison.OrdinalIgnoreCase) ? path : path + _language.Extension);
            var there = new List<string>();
            if (!project.Equals(_project, StringComparison.OrdinalIgnoreCase))
            {
                // The dialog asked about a file of the name as typed.
                if (Directory.Exists(_language.HasProjectFile ? Path.GetDirectoryName(project) : project) || (project != path && File.Exists(project)))
                    there.Add(_language.NameOf(project));
                // A folder of its own was asked about whole.
                if (!_language.HasProjectFile) there.AddRange(Replaced(project));
            }
            if (there.Count > 0)
                Track(App.Confirm($"{string.Join(", ", there)} already exist{(there.Count == 1 ? "s" : "")}. Overwrite?", () => SaveTo(project, then)));
            else SaveTo(project, then);
        }));
    }

    /// <summary>The other files that a save under this name would write
    /// over with something else.</summary>
    private List<string> Replaced(string project)
    {
        Follow();
        bool Differs(SourceFile file)
        {
            if (Destination(file, project) is not { } to || to.Equals(file.Path, StringComparison.OrdinalIgnoreCase) || !File.Exists(to) || file.Made == file.Box.Text) return false;
            try { return _language.Read(to).ReplaceLineEndings("\n") != file.Box.Text; }
            catch (Exception e) when (FileError(e)) { return true; }
        }
        return [.. Parts.Skip(1).Where(Differs).Select(f => f.Name)];
    }

    /// <summary>Where a file goes when the project is saved under another
    /// name, or null for one from outside its folder, which stays.</summary>
    private string? Destination(SourceFile file, string project) => _language.FilePath(project, file.Name)
        ?? (file.Path is null ? Path.Combine(Path.GetDirectoryName(project)!, file.Name) : null);

    private static string Safe(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' ');

    /// <summary>Write the project, then go on to what was waiting for
    /// it, which a failure leaves undone.</summary>
    private void SaveTo(string project, Action? then)
    {
        var made = "";
        try
        {
            var moved = !project.Equals(_project, StringComparison.OrdinalIgnoreCase);
            if (_project is null && _draft is not null) _language.Named(_draft, project);
            // One that is already where a new game is going is not missing.
            made = AddMissing(_project ?? project);
            WriteFiles(project, moved);
            if (moved)
            {
                _language.Change(project, Configured.Box.Text, _build);
                _index.ApplyCreate(project, isDirectory: _language.IsFolder);
            }
            _project = project;
            // They may be in the text just written.
            _build = _language.Settings(project, Configured.Box.Text);
            _sources.ForEach(s => s.Dirty = false);
            _dirty = false;
            NameTask();
            Remember(project);
            Follow();
        }
        catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't save project: {e.Message}"); return; }
        if (then is null) App.Announce($"Saved. {made}".TrimEnd());
        else
        {
            if (made.Length > 0) App.Announce(made);
            then();
        }
    }

    // ── A game not saved yet ──

    /// <summary>Drafts are kept this long after their last build. Not
    /// only until the game closes: its interpreter may still hold it.</summary>
    private static readonly TimeSpan DraftAge = TimeSpan.FromDays(7);

    /// <summary>Go on with a project on disk that is what is in the
    /// boxes: the game's own, saved, or its draft while it has none. A
    /// draft is not a save, so the game still counts as unsaved.</summary>
    private void WithSource(Action<string> then)
    {
        if (_project is null) { if (WriteDraft() is { } draft) then(draft); }
        else if (_dirty) Save(() => then(_project));
        else then(_project);
    }

    private string? WriteDraft()
    {
        try
        {
            if (_draft is null)
            {
                var drafts = Path.Combine(_context.DataDirectory, "drafts");
                SweepDrafts(drafts);
                _draft = Path.Combine(drafts, Guid.NewGuid().ToString("N")[..8], _language.ProjectFile("Untitled"));
            }
            var folder = Path.GetDirectoryName(_draft)!;
            Directory.CreateDirectory(folder);
            var made = AddMissing(Home);
            foreach (var file in _sources)
                _language.Write(DraftOf(file)!, file.Box.Text.Replace("\n", file.Newline));
            _language.Change(_draft, Configured.Box.Text, _build);
            // They may be in the text just written.
            _build = _language.Settings(_draft, Configured.Box.Text);
            Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);
            if (made.Length > 0) App.Announce(made);
            return _draft;
        }
        catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't compile: {e.Message}"); return null; }
    }

    /// <summary>Where one of the game's files is in its draft.</summary>
    private string? DraftOf(SourceFile file) => _draft is null ? null : PlaceOf(_draft, file.Name);

    /// <summary>Where a file is that has only a name so far.</summary>
    private string PlaceOf(string project, string name) => _language.FilePath(project, name) ?? Path.Combine(Path.GetDirectoryName(project)!, name);

    private static void SweepDrafts(string drafts)
    {
        if (!Directory.Exists(drafts)) return;
        foreach (var draft in Directory.GetDirectories(drafts))
        {
            try { if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(draft) > DraftAge) Directory.Delete(draft, recursive: true); }
            catch (Exception e) when (FileError(e)) { /* The next sweep has it. */ }
        }
    }

    /// <summary>Where a project's builds go: for a draft, in its own
    /// folder, so that they are swept with it.</summary>
    private string BuildFolder(string project) => project == _draft && !_language.IsFolder
        ? Path.Combine(Path.GetDirectoryName(project)!, "Build") : _language.BuildFolder(project, _context.DataDirectory);

    // ── A game's files ──

    /// <summary>The project, or for a game with none yet, one in a folder
    /// that is not there, for its files' names to be looked up from.</summary>
    private string Home => _project ?? Path.Combine(_context.DataDirectory, "drafts", "none", _language.ProjectFile("Untitled"));

    /// <summary>What the game's files are, by the text in the boxes.</summary>
    /// <param name="home">Where the project is, or is about to be.</param>
    private GameContents Survey(string home) => _language.Survey(home, Configured.Box.Text, path => Parts
        .FirstOrDefault(s => path.Equals(s.Path ?? PlaceOf(home, s.Name), StringComparison.OrdinalIgnoreCase))?.Box.Text, Library);

    /// <summary>What a new file is to go by.</summary>
    private string TextForNew => _language is Inform7Language ? string.Join("\n\n", Parts.Select(p => p.Box.Text)) : _sources[0].Box.Text;

    private string? _library;

    /// <summary>The language's own copy of its library, made once.</summary>
    private string? Library()
    {
        try { return _library ??= _language.Library(_context.DataDirectory, _settings); }
        catch (Exception e) when (FileError(e) || e is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }

    /// <summary>Put files the game names and does not have in the list,
    /// to be written with the rest, and give what to say of it.</summary>
    private string AddMissing(string home)
    {
        var names = new List<string>();
        foreach (var path in Survey(home).Missing)
        {
            var name = NameOf(home, path);
            var first = TextForNew;
            // From another folder, the game's own headers have other names.
            if (name.Contains('\\')) first = string.Join('\n', first.Split('\n').Where(l => !l.StartsWith("#include \"", StringComparison.Ordinal)));
            var file = Make(name, _project is null ? null : path, _language.NewFile(path, first), PartCount);
            file.Made = file.Box.Text;
            _sources.Insert(PartCount, file);
            SetDirty(file);
            names.Add(name);
        }
        return names.Count == 0 ? "" : $"Created {string.Join(", ", names)}.";
    }

    /// <summary>Write what has changed, or for a project going somewhere
    /// else, all of it there. A file from outside its folder stays.</summary>
    private void WriteFiles(string project, bool moved)
    {
        if (moved)
        {
            // With any file that came into the folder since.
            Follow();
            var named = Configured;
            var makefile = Listing?.Moved(_project ?? _language.Place(Path.GetFullPath("Untitled" + _language.Extension)), project, Makefile.Box.Text);
            Directory.CreateDirectory(Path.GetDirectoryName(project)!);
            if (_project is not null) _language.Moved(_project, project);
            // What is changed in the boxes is written over the copy.
            if (_project is not null) GameFiles.CopyLibrary(OwnLibrary, Path.GetDirectoryName(_project)!, Path.GetDirectoryName(project)!);
            foreach (var file in Parts.Where(f => f != named))
            {
                var was = file.Path ?? DraftOf(file);
                var renamed = makefile?.Names.GetValueOrDefault(file.Name);
                if (renamed is not null) Rename(file, renamed);
                var path = Destination(file, project) ?? file.Path!;
                // Its errors know it by its old name.
                if (renamed is not null && was is not null)
                    _errors = [.. _errors.Select(e => was.Equals(e.Problem.File, StringComparison.OrdinalIgnoreCase) ? (e.Problem with { File = path }, e.Text) : e)];
                // Under another name in the same folder, it is the same file.
                if (path.Equals(file.Path, StringComparison.OrdinalIgnoreCase) && !file.Dirty && File.Exists(path)) continue;
                // What is there already is what the game meant by the name.
                if (file.Made == file.Box.Text && File.Exists(path)) Fill(file, _language.Read(path));
                else Write(file, path);
                file.Path = path;
            }
            if (makefile is not null) Become(named, makefile.Value.Text);
            else if (_project is not null && _language is IncludingLanguage including) Become(named, including.Moved(_project, project, named.Box.Text));
            var main = _language.MainOf(project);
            Write(named, main);
            named.Path = main;
            Rename(named, MainName(project));
            return;
        }
        // One of a library that was deleted is not to be brought back.
        foreach (var file in _sources.Where(s => s.Dirty || (!s.Library && !File.Exists(s.Path)))) Write(file, file.Path!);
    }

    private void Write(SourceFile file, string path)
    {
        var made = !File.Exists(path);
        _language.Write(path, file.Box.Text.Replace("\n", file.Newline));
        file.Made = null;
        if (made) _index.ApplyCreate(path, isDirectory: false);
    }

    private static void Rename(SourceFile file, string name)
    {
        file.Name = name;
        file.Box.Name = name;
        file.Tab.Value = name;
    }

    /// <summary>Make the list what the project file and the sources say,
    /// which the user may have edited, and what is beside them. A file
    /// with something unsaved in it stays until that is dealt with.</summary>
    private void Follow()
    {
        if (_project is not { } project || Survey(project) is not { Known: true, Files: var wanted }) return;
        foreach (var (name, path, text) in ReadAll(project, wanted.Where(p => FileAt(p) is null)))
            _sources.Insert(PartCount, Make(name, path, text, PartCount));
        foreach (var gone in Parts.Where(s => !s.Dirty && !(s.Library && File.Exists(s.Path)) && !wanted.Contains(s.Path!, StringComparer.OrdinalIgnoreCase)).ToList())
            Drop(gone);
        var order = Parts.OrderBy(s => wanted.FindIndex(p => p.Equals(s.Path, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i ? i : int.MaxValue)
            .Concat(_sources.Skip(PartCount)).ToList();
        if (order.SequenceEqual(_sources)) return;
        _sources = order;
        _list.Items = [.. order.Select(s => s.Tab)];
    }

    private void FileCommands(FileList list)
    {
        void Everywhere(string name, Action execute, KeyCombo? binding, string description) =>
            _context.AppCommands.Add(new Command { Name = name, Category = "Game Files", Execute = execute, Binding = binding, Description = description, Enabled = () => !InDialog });
        Everywhere("New File", () => WithProject(NewFileDialog), KeyCombo.WithCtrl(Key.Char('n')),
            "Make a new file for part of your game, such as one area or one character. A large game is easier to find your way around in several files.");
        Everywhere("Add Existing File", () => WithProject(AddFileDialog), null,
            "Add a source file or a library that you already have to this game, such as an extension you have downloaded");
        Everywhere("Next File", () => StepFile(1), KeyCombo.WithCtrl(Key.PageDown), "Go to the text of the next file in this game");
        Everywhere("Previous File", () => StepFile(-1), KeyCombo.WithCtrl(Key.PageUp), "Go to the text of the previous file in this game");
        void Listed(string name, Action execute, KeyCombo binding, string description) =>
            list.Commands.Add(new Command { Name = name, Category = "Game Files", Execute = execute, Binding = binding, Description = description });
        Listed("Remove File", RemoveFile, KeyCombo.Plain(Key.Delete), "Take this file out of the game. The file itself stays in the game's folder, so you can add it again.");
        // With no project file, the order is that of the lines that use them.
        if (!_language.HasProjectFile) return;
        Listed("Move File Up", () => MoveFile(-1), KeyCombo.WithAlt(Key.Up), "Put this file before the one above it when the game is compiled");
        Listed("Move File Down", () => MoveFile(1), KeyCombo.WithAlt(Key.Down), "Put this file after the one below it when the game is compiled");
    }

    /// <summary>Go on with a project that is on disk, where its files
    /// are to be.</summary>
    private void WithProject(Action then)
    {
        if (IsOneFile()) return;
        if (_project is null || !File.Exists(_language.MainOf(_project))) Save(then);
        else then();
    }

    private void StepFile(int by)
    {
        var at = _sources.IndexOf(Current) + by;
        if (at < 0 || at >= _sources.Count) { App.Announce(by < 0 ? "First file" : "Last file"); return; }
        _list.ActiveTab = _sources[at].Tab;
        Source.Focus();
    }

    /// <summary>Change the project file's text, and the list with it.
    /// It is saved with the rest.</summary>
    private void Remake(string text)
    {
        Become(Makefile, text);
        Follow();
    }

    private void NewFileDialog() => Prompt("", "Create", typed =>
    {
        var name = typed.Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { App.Announce("That name can't be used for a file."); return false; }
        if (!IsPart(name)) name += _language.FileExtensions[0];
        var path = Path.Combine(Listing?.FolderForNew(_project!, Makefile.Box.Text) ?? Path.GetDirectoryName(_project)!, name);
        if (_language is Inform7Language)
        {
            var (place, refusal) = Inform7Language.PlaceNew(_project!, name, Main.Box.Text);
            if (place is null) { App.Announce(refusal!); return false; }
            path = place;
        }
        if (File.Exists(path)) { App.Announce($"{NameOf(_project!, path)} already exists."); return false; }
        try { _language.Write(path, _language.NewFile(path, TextForNew)); }
        catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't create the file: {e.Message}"); return false; }
        _index.ApplyCreate(path, isDirectory: false);
        Include(path);
        // An extension has a last line already.
        Source.CursorPosition = InformExtension.IsSource(path) ? Source.Text.IndexOf("\n\n", StringComparison.Ordinal) + 2 : Source.Length;
        return true;
    });

    private bool IsPart(string name) => _language.FileExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    private void AddFileDialog() => Track(_files.PushOpenFile(Path.GetDirectoryName(_project)!, path =>
    {
        if (path is null) return;
        var refusal = Listing is { } listing ? listing.Refusal(path)
            : IsPart(path) ? null : $"Choose a file that ends in {string.Join(" or ", _language.FileExtensions)}.";
        if (refusal is not null) { App.Announce(refusal); return; }
        try
        {
            if (_language is Inform7Language inform)
            {
                var (place, why) = inform.BringIn(_project!, path);
                if (place is null) { App.Announce(why!); return; }
                path = place;
                _index.ApplyCreate(path, isDirectory: false);
            }
            // Of a library the game has already, there is nothing to add.
            if (Listing is not null && FileAt(path) is null && Reveal(path) is { } library) { Show(library); return; }
            if (Listing?.Replacing(_project!, Makefile.Box.Text, path) is var (old, text))
            {
                Track(App.Confirm($"{Path.GetFileName(path)} can't be used together with {old}. Replace {old}?", () =>
                {
                    Remake(text);
                    Show(Makefile);
                    WarmCompletion();
                }));
                return;
            }
        }
        catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't add the file: {e.Message}"); return; }
        Include(path);
    }));

    /// <summary>Put a file in the game, and go to it.</summary>
    private void Include(string path)
    {
        if (_language is IncludingLanguage including)
        {
            // It may have been named already, and not been there.
            Follow();
            if (FileAt(path) is null)
            {
                try { Become(Main, including.With(Main.Box.Text, NameOf(_project!, path).Replace('\\', '/'), _language.Read(path).ReplaceLineEndings("\n"))); }
                catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't add the file: {e.Message}"); return; }
            }
            Follow();
            _list.ActiveTab = (FileAt(path) ?? Main).Tab;
            Source.Focus();
            return;
        }
        if (FileAt(path) is null) Remake(Listing!.Add(_project!, Makefile.Box.Text, path));
        else Follow();
        // A library's files are its own, so it shows in the project file.
        _list.ActiveTab = (FileAt(path) ?? Makefile).Tab;
        Source.Focus();
    }

    private void RemoveFile()
    {
        if (IsOneFile()) return;
        var file = Current;
        if (file.Library)
        {
            try { if (file.Dirty) Write(file, file.Path!); }
            catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't save {file.Name}: {e.Message}"); return; }
            Drop(file);
            return;
        }
        if (_language is IncludingLanguage including)
        {
            if (file == Main) { App.Announce("A game has to have its main file."); return; }
            if (file.Path is not { } path) { App.Announce("Save the game first."); return; }
            try { if (file.Dirty) Write(file, path); }
            catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't save {file.Name}: {e.Message}"); return; }
            file.Dirty = false;
            foreach (var other in Parts.Where(f => f != file && f.Path is not null).ToList())
                Become(other, including.Without(_project!, other.Path!, other.Box.Text, path));
            Follow();
            return;
        }
        if (file == Makefile) { App.Announce("A game has to have its project file."); return; }
        if (file.Path is null) { App.Announce("Save the game first."); return; }
        if (!Listing!.Lists(_project!, Makefile.Box.Text, file.Path)) { App.Announce(Listing.WhyIn(file.Name)); return; }
        if (PartCount == 1) { App.Announce("A game has to have at least one source file."); return; }
        try { if (file.Dirty) Write(file, file.Path); }
        catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't save {file.Name}: {e.Message}"); return; }
        file.Dirty = false;
        Remake(Listing.Remove(_project!, Makefile.Box.Text, file.Path));
    }

    private void MoveFile(int by)
    {
        var at = _sources.IndexOf(Current);
        bool Movable(int i) => i >= 0 && i < _sources.Count - 1 && _sources[i].Path is { } path && Listing!.Lists(_project!, Makefile.Box.Text, path);
        if (!Movable(at)) { App.Announce("Only source files that the project file lists can be moved."); return; }
        if (!Movable(at + by) || Listing!.Swap(_project!, Makefile.Box.Text, _sources[at].Path!, _sources[at + by].Path!) is not { } swapped)
        {
            App.Announce(by < 0 ? "Top" : "Bottom");
            return;
        }
        var other = _sources[at + by];
        Remake(swapped);
        App.Announce($"{(by < 0 ? "Above" : "Below")} {other.Name}");
    }

    private bool CloseRequested()
    {
        if (!_dirty) return true;
        var dialog = Track(App.OpenDialog());
        _ = new Label(dialog, $"{Name} has unsaved changes.");
        var save = new Button(dialog, "Save");
        var discard = new Button(dialog, "Don't Save");
        var cancel = new Button(dialog, "Cancel");
        save.Activated += () => { Save(() => _context.Hosted.Close()); dialog.Close(); };
        discard.Activated += () => { _context.Hosted.Close(); dialog.Close(); };
        cancel.Activated += dialog.Close;
        App.SetPrimary(save);
        App.SetCancel(cancel);
        dialog.AnnounceOpened();
        return false;
    }

    // ── Building ──

    private void Run(bool replay)
    {
        if (_building is not null) { App.Announce("Still compiling."); return; }
        WithSource(project =>
        {
            var quiet = _settings.QuietRun;
            if (!quiet) App.Announce("Compiling");
            var folder = BuildFolder(project);
            var example = IsExtension ? ExampleHere() : null;
            var tried = IsExtension ? InformExtension.Test(Main.Box.Text, example).Lines : [];
            // What is built, which may not be what is in the boxes after.
            var built = _language is Inform7Language ? Completing() : null;
            Build(new BuildRequest(project, _build, folder) { Debug = Debugging(), Example = example }, story =>
            {
                _exampleLines = tried;
                if (built is not null) Remember(built, folder);
                LoadIndex();
                // When it is done, not now: a build that fails leaves the
                // user in the source, under its errors.
                if (!InDialog)
                {
                    _console.Input.Focus();
                    // The game's own first line says where this is.
                    if (quiet && _errors.Count == 0) App.Quiet();
                }
                _play(story, Path.Combine(folder, Name + Path.GetExtension(story)), replay);
            });
        });
    }

    /// <summary>The example to try an extension in: the one the cursor is
    /// in, or else the last one.</summary>
    private string? ExampleHere()
    {
        var line = Source.LineColumnAt(Source.CursorPosition).Line;
        return _example = InformExtension.Examples(Source.Text).Find(e => line >= e.Start && line <= e.End)?.Title ?? _example;
    }

    /// <summary>Put a copy of an extension where every game's compile
    /// looks for them, or in the materials of one.</summary>
    private void Install(string path)
    {
        var text = Source.Text;
        var (title, author) = _language.Details(text);
        if (_language.Refusal(title, author) is not null)
        {
            App.Announce("The first line needs a title and an author, such as: Version 1 of My Title by My Name begins here.");
            return;
        }
        var dialog = Track(App.OpenDialog());
        var list = new ListBox(dialog, "Install for", ["All of your games", "One game"], activateItems: true);
        list.Activated += () =>
        {
            if (list.SelectedIndex == 0) InstallIn(InformExtension.Home, path, text, "");
            else Track(PickProject(_files, StartFolder(), picked =>
            {
                if (InformProject.Locate(picked) is { } project) InstallIn(InformProject.Materials(project), path, text, $" in {InformProject.NameOf(project)}");
                else App.Announce("Choose an Inform 7 project, which ends in .inform.");
            }));
            dialog.Close();
        };
        dialog.AnnounceOpened();
    }

    /// <param name="home">The folder with the Extensions folder.</param>
    /// <param name="where">Which game that is for, to say.</param>
    private void InstallIn(string home, string path, string text, string where)
    {
        var (title, author) = _language.Details(text);
        if (InformExtension.IsIn(home, path, text)) { App.Announce("This is the installed copy."); return; }
        void Copy()
        {
            try
            {
                InformExtension.CopyTo(home, path, text);
                var target = InformExtension.PlaceIn(home, path, text);
                _index.ApplyCreate(target, isDirectory: Directory.Exists(target));
                App.Announce($"Installed {title} by {author}{where}.");
            }
            catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't install the extension: {e.Message}"); }
        }
        if (Path.Exists(InformExtension.PlaceIn(home, path, text))) Track(App.Confirm($"{title} by {author} is already installed{where}. Replace it?", Copy));
        else Copy();
    }

    private void Export()
    {
        if (_building is not null) { App.Announce("Still compiling."); return; }
        WithSource(AskExport);
    }

    private void AskExport(string project)
    {
        var extension = _build.Extension;
        var title = _language.Details(Titled.Box.Text).Title;
        var folder = FileDialogs.StartFolder(_settings.ExportFolder, StartFolder());
        Track(_files.PushSaveFile(folder, Safe(title.Length == 0 ? Name : title) + extension, path =>
        {
            if (path is null) return;
            var target = path.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? path : path + extension;
            // The dialog asked about the name as typed.
            if (target != path && File.Exists(target))
                Track(App.Confirm($"{Path.GetFileName(target)} already exists. Overwrite?", () => ExportTo(project, target)));
            else ExportTo(project, target);
        }));
    }

    private void ExportTo(string project, string target)
    {
        _settings.ExportFolder = Path.GetDirectoryName(target) ?? "";
        App.Announce("Exporting");
        Build(new BuildRequest(project, _build, BuildFolder(project), target), _ =>
        {
            _index.ApplyCreate(target, isDirectory: false);
            App.Announce($"Exported {Path.GetFileName(target)}.");
        });
    }

    /// <summary>Compile on a worker, and go on here when it is done.</summary>
    private void Build(BuildRequest request, Action<string> done)
    {
        var compiler = _compiler;
        var cancel = _closing.Token;
        _building = Task.Run(() => compiler.Build(request, cancel), CancellationToken.None);
        var ticker = App.StartTicker(50);
        ticker.Tick += () =>
        {
            if (_building is not { IsCompleted: true } build) return;
            ticker.Stop();
            _building = null;
            var result = build.IsCompletedSuccessfully ? build.Result
                : new BuildResult(null, [], build.Exception?.InnerException?.Message ?? "Cancelled.");
            if (result.Story is { } story)
            {
                Keep(result.Problems);
                _error = -1;
                done(story);
                if (_errors.Count > 0) App.Announce(_errors.Count == 1 ? "1 warning." : $"{_errors.Count} warnings.");
            }
            else Failed(result);
        };
    }

    private void Keep(IReadOnlyList<Problem> problems) => _errors = [.. problems.Select(p => (p,
        p.Line is { } line && BoxOf(p) is { } box && line <= box.LineCount ? box.LineTextAt(box.PositionAt(line - 1, 0)) : null))];

    /// <summary>The box a problem is in, or null when it is in a file
    /// that is not listed. A draft's problems are still found once the
    /// game has been saved somewhere.</summary>
    private SourceBox? BoxOf(Problem problem) => problem.File is not { } path ? _sources[0].Box
        : (FileAt(path) ?? _sources.Find(s => path.Equals(DraftOf(s), StringComparison.OrdinalIgnoreCase)))?.Box;

    /// <summary>The errors, in a box to read through; closing it leaves
    /// the user on the first one's line.</summary>
    private void Failed(BuildResult result)
    {
        Keep(result.Problems);
        _error = _errors.FindIndex(e => e.Problem.Line is not null);
        if (!InDialog)
        {
            if (_error >= 0) GoTo(_errors[_error]);
            Source.Focus();
        }
        Track(_errors.Count == 0 ? App.ShowStatus("Couldn't compile", result.Failure ?? "")
            : App.ShowStatus(_errors.Count == 1 ? "1 error" : $"{_errors.Count} errors", string.Join("\n", _errors.Select(e => e.Problem))));
    }

    private void ErrorStep(int by)
    {
        if (_errors.Count == 0) { App.Announce("No errors."); return; }
        _error = _error < 0 ? by > 0 ? 0 : _errors.Count - 1 : (_error + by + _errors.Count) % _errors.Count;
        GoTo(_errors[_error]);
        Source.Focus();
        App.Announce(_errors[_error].Problem.ToString());
    }

    /// <summary>Put the cursor on an error's line: the one that reads as
    /// it did, nearest to where it was, since lines have come and gone.</summary>
    private void GoTo((Problem Problem, string? Text) error)
    {
        // One in the game's own library may not be open yet.
        if (error.Problem.Line is not { } line || (BoxOf(error.Problem) ?? Reveal(error.Problem.File!)?.Box) is not { } box) return;
        _list.ActiveTab = _sources.First(s => s.Box == box).Tab;
        var at = line - 1;
        if (error.Text is { } text)
        {
            var lines = Source.Text.Split('\n');
            var same = Enumerable.Range(0, lines.Length).Where(i => lines[i] == text).ToList();
            if (same.Count > 0) at = same.MinBy(i => Math.Abs(i - (line - 1)));
        }
        Source.CursorPosition = Source.PositionAt(at, 0);
    }

    // ── The index ──

    /// <summary>Keep the names that were in the source of a build beside
    /// its index. Without them the last ones would be wrong.</summary>
    private static void Remember(CompletionRequest built, string folder)
    {
        var path = InformRecord.In(folder);
        try { InformRecord.Of(InformCompleter.SourceOf(built.Files, built.Index)).Save(path); }
        catch (Exception e) when (FileError(e))
        {
            try { File.Delete(path); }
            catch (Exception again) when (FileError(again)) { }
        }
    }

    /// <summary>Read the index of the last build that worked, which may
    /// have been another day.</summary>
    private void LoadIndex()
    {
        if (_language is not Inform7Language || (_project ?? _draft) is not { } project) return;
        if (GameIndex.Load(BuildRequest.IndexIn(BuildFolder(project))) is not { } index) return;
        index.Record = InformRecord.Load(InformRecord.In(BuildFolder(project)));
        Index = index;
        _indexed.Clear();
        foreach (var file in index.Files)
            if (Own(new Place(file, 1)) is { File: var path } && BoxOf(new Problem(1, "", path)) is { } box) _indexed[path] = box.Text.Split('\n');
        Indexed?.Invoke();
        WarmCompletion();
    }

    /// <summary>A place as the author knows it: an extension is compiled
    /// as a copy, in a game made from one of its examples. Null for a line
    /// of that game which is not from the example.</summary>
    private Place? Own(Place place)
    {
        if (!IsExtension || (_project ?? _draft) is not { } project) return place;
        if (!place.File.StartsWith(Path.Combine(BuildFolder(project), "Test."), StringComparison.OrdinalIgnoreCase)) return place;
        if (InformProject.IsSource(place.File)) return _exampleLines.ElementAtOrDefault(place.Line - 1) is { } line ? new Place(project, line + 1) : null;
        return Path.GetFileName(place.File).Equals(Path.GetFileName(project), StringComparison.OrdinalIgnoreCase) ? place with { File = project } : place;
    }

    /// <summary>Go to a place in the source: in one of the game's files,
    /// or, for anything else, in a box to read it in.</summary>
    public void GoTo(Place place)
    {
        if (Own(place) is not { } own) { App.Announce("This isn't from your extension."); return; }
        var problem = new Problem(own.Line, "", own.File);
        if ((BoxOf(problem) ?? Reveal(own.File)?.Box) is not null)
        {
            GoTo((problem, _indexed.GetValueOrDefault(own.File)?.ElementAtOrDefault(own.Line - 1)));
            Source.Focus();
            return;
        }
        string text;
        try { text = File.ReadAllText(own.File).ReplaceLineEndings("\n"); }
        catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't open {Path.GetFileName(own.File)}: {e.Message}"); return; }
        var dialog = Track(App.OpenDialog());
        var box = new EditBox(dialog, Path.GetFileNameWithoutExtension(own.File), text, multiline: true) { ReadOnly = true };
        box.CursorPosition = box.PositionAt(own.Line - 1, 0);
        dialog.AnnounceOpened();
    }

    // ── Settings ──

    /// <summary>The project's settings as widgets in a dialog: the
    /// title and the line with it, then how it is built.</summary>
    private sealed class SettingsFields
    {
        public required EditBox Title { get; init; }
        public required EditBox Second { get; init; }
        public ListBox? Format { get; init; }
        public CheckBox? Random { get; init; }
        public CheckBox? Testing { get; init; }
        public List<GameFormat> Formats { get; set; } = [];
    }

    /// <param name="source">The one the settings are in.</param>
    /// <param name="titled">The one with the title, if it is another.</param>
    private SettingsFields AddSettings(Dialog dialog, string source, GameSettings build, string? titled = null)
    {
        var (title, second) = _language.Details(titled ?? source);
        var formats = _language.Formats(build, source).ToList();
        var fields = new SettingsFields
        {
            Title = new EditBox(dialog, "Title", title),
            Second = new EditBox(dialog, _language.SecondName, second, multiline: second.Contains('\n')) { Description = _language.SecondDescription },
            Format = formats.Count == 1 ? null : new ListBox(dialog, "Export as", formats.Select(f => f.Name).ToList()) { Description = _language.FormatDescription },
            Random = !_language.HasFixedRandom ? null : new CheckBox(dialog, "Fixed random numbers while testing", build.FixedRandom)
            { Description = "Anything left to chance turns out the same way each time you run the game. Exported games are always random." },
            Testing = !_language.HasTestingCommands ? null : new CheckBox(dialog, "Testing commands in exported games", build.TestingCommands)
            { Description = _language.TestingDescription },
        };
        ShowFormats(fields, source, build);
        return fields;
    }

    /// <summary>The formats a source can be made into, with the one it
    /// is made into now selected, or the first.</summary>
    private void ShowFormats(SettingsFields fields, string source, GameSettings build)
    {
        fields.Formats = [.. _language.Formats(build, source)];
        if (fields.Format is not { } format) return;
        var names = fields.Formats.Select(f => f.Name).ToList();
        if (!format.Items.Select(i => i.Value).SequenceEqual(names)) format.SetItems(names);
        format.SelectedIndex = Math.Max(0, fields.Formats.FindIndex(f => f.Settings.Extension == build.Extension));
    }

    /// <summary>What the fields say, over what is not theirs to say.</summary>
    private static GameSettings Chosen(SettingsFields fields, GameSettings now) =>
        fields.Formats[Math.Clamp(fields.Format?.SelectedIndex ?? 0, 0, fields.Formats.Count - 1)].Settings with
        { FixedRandom = fields.Random is { Checked: true }, TestingCommands = fields.Testing is { Checked: true }, Basic = now.Basic };

    /// <summary>A source with the fields' title and line, and its
    /// settings, in it; or null, said why, when it can't have that title.</summary>
    private string? Apply(SettingsFields fields, string? project, string source, GameSettings build, GameLanguage language)
    {
        if (Refused(fields, language)) return null;
        try { return Titling(fields, language.Change(project, source, build), language); }
        catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't save settings: {e.Message}"); return null; }
    }

    private static (string Title, string Second) Typed(SettingsFields fields) =>
        (fields.Title.Text.Trim(), fields.Second.Text.ReplaceLineEndings("\n").Trim());

    /// <summary>Whether the title can't be used, having said why.</summary>
    private bool Refused(SettingsFields fields, GameLanguage language)
    {
        var (title, second) = Typed(fields);
        if (language.Refusal(title, second) is not { } refusal) return false;
        App.Announce(refusal);
        return true;
    }

    private static string Titling(SettingsFields fields, string source, GameLanguage language)
    {
        var (title, second) = Typed(fields);
        return (title, second) == language.Details(source) ? source : language.ChangeDetails(source, title, second);
    }

    private void SettingsDialog()
    {
        var titled = Titled;
        // The settings are in one file, and the title may be in another.
        var file = Configured;
        // In the text, they may have been edited there.
        if (!_language.IsFolder) _build = _language.Settings(_project, file.Box.Text) with { Basic = _build.Basic };
        var dialog = Track(App.OpenDialog());
        var fields = AddSettings(dialog, file.Box.Text, _build, titled.Box.Text);
        var save = new Button(dialog, "Save");
        var cancel = new Button(dialog, "Cancel");
        save.Activated += () =>
        {
            var build = Chosen(fields, _build);
            if (file == titled)
            {
                if (Apply(fields, _project, file.Box.Text, build, _language) is not { } text) return;
                Become(file, text);
            }
            else
            {
                if (Refused(fields, _language)) return;
                Become(file, _language.Change(_project, file.Box.Text, build));
                Become(titled, Titling(fields, titled.Box.Text, _language));
            }
            _build = build;
            dialog.Close();
        };
        cancel.Activated += dialog.Close;
        App.SetPrimary(save);
        App.SetCancel(cancel);
        dialog.AnnounceOpened();
    }

    /// <summary>What a new game starts from, and its settings, chosen
    /// before anything is written. Cancel keeps the first template,
    /// which is in the editor already.</summary>
    public void ChooseTemplate()
    {
        var templates = _language.Templates;
        var dialog = Track(App.OpenDialog());
        var list = new ListBox(dialog, "", templates.Select(t => t.Name).ToList());
        GameTemplate Template() => templates[Math.Clamp(list.SelectedIndex, 0, templates.Count - 1)];
        var fields = AddSettings(dialog, templates[0].Source, Defaults(templates[0]));
        // The formats are a template's: PunyInform makes no Glulx.
        var shown = 0;
        void Follow()
        {
            if (list.SelectedIndex == shown) return;
            shown = list.SelectedIndex;
            var template = Template();
            // An extension has none of these, and they keep what was
            // chosen in case it isn't to be one after all.
            var language = template.Language ?? _language;
            if (fields.Format is { } format) format.Hidden = template.Language is not null;
            if (fields.Random is { } random) random.Hidden = !language.HasFixedRandom;
            if (fields.Testing is { } testing) testing.Hidden = !language.HasTestingCommands;
            if (template.Language is null) ShowFormats(fields, template.Source, Chosen(fields, Defaults(template)));
        }
        var follow = App.StartTicker(50);
        follow.Tick += Follow;
        dialog.Closed += follow.Stop;
        var create = new Button(dialog, "Create");
        var cancel = new Button(dialog, "Cancel");
        create.Activated += () =>
        {
            Follow();
            var template = Template();
            var build = template.Language is null ? Chosen(fields, Defaults(template)) : Defaults(template);
            if (Apply(fields, null, SourceOf(template), build, template.Language ?? _language) is not { } source) return;
            Start(template, source, build);
            Source.Focus();
            dialog.Close();
        };
        cancel.Activated += dialog.Close;
        App.SetPrimary(create);
        App.SetCancel(cancel);
        list.Focus();
        dialog.AnnounceOpened();
    }

    /// <summary>Change the source to this as one edit, of no more than
    /// differs, so that one undo takes it back.</summary>
    private void Become(SourceFile file, string text)
    {
        var now = file.Box.Text;
        if (text == now) return;
        var start = now.AsSpan().CommonPrefixLength(text);
        var end = 0;
        while (end < Math.Min(now.Length, text.Length) - start && now[^(end + 1)] == text[^(end + 1)]) end++;
        file.Box.ReplaceRange(start, now.Length - end, text[start..^end]);
        SetDirty(file);
    }

    // ── Finding a place ──

    private void Prompt(string text, string button, Action<string> accept) => Prompt(text, button, typed => { accept(typed); return true; });

    /// <param name="accept">Whether what was typed was taken; the box
    /// stays open when it was not.</param>
    private void Prompt(string text, string button, Func<string, bool> accept)
    {
        var dialog = Track(App.OpenDialog());
        var box = new EditBox(dialog, "", text);
        var go = new Button(dialog, button);
        // Move before closing: the restore reads the line landed on.
        go.Activated += () => { if (accept(box.Text)) dialog.Close(); };
        App.SetPrimary(go);
        box.Focus();
        dialog.AnnounceOpened();
    }

    private void FindDialog() => Prompt(_find, "Find", text =>
    {
        _find = text;
        var matches = Matches();
        if (matches.Count == 0) { App.Announce(text.Length == 0 ? "Nothing to find" : $"No matches for {text}"); return; }
        Land(matches, Math.Max(0, matches.FindIndex(m => m >= Source.CursorPosition)), wrapped: false);
    });

    private List<int> Matches()
    {
        var matches = new List<int>();
        if (_find.Length == 0) return matches;
        var text = Source.Text;
        for (var at = 0; (at = text.IndexOf(_find, at, StringComparison.OrdinalIgnoreCase)) >= 0; at++) matches.Add(at);
        return matches;
    }

    private void FindStep(int by)
    {
        var matches = Matches();
        if (matches.Count == 0) { App.Announce("No matches"); return; }
        var cursor = Source.CursorPosition;
        var index = by > 0 ? matches.FindIndex(m => m > cursor) : matches.FindLastIndex(m => m < cursor);
        var wrapped = index < 0;
        Land(matches, wrapped ? by > 0 ? 0 : matches.Count - 1 : index, wrapped);
    }

    private void Land(List<int> matches, int index, bool wrapped)
    {
        // Selected with the cursor at its start, where the next step
        // measures from; the announcement does the speaking.
        Source.Selection = (matches[index] + _find.Length, matches[index]);
        Source.Suppress(Fields.Value, Fields.SelectedText);
        App.Announce($"{(wrapped ? "wrapped, " : "")}{index + 1} of {matches.Count}, {Source.LineTextAt(matches[index]).Trim()}");
    }

    private void GoToLine() => Prompt("", "Go", text =>
    {
        var count = Source.LineCount;
        if (!int.TryParse(text.Trim(), out var line) || line < 1) App.Announce("Not a line number");
        else if (line > count) App.Announce(count == 1 ? "Only 1 line" : $"Only {count} lines");
        else Source.CursorPosition = Source.PositionAt(line - 1, 0);
    });

    // ── Completion ──

    private CompletionRequest Completing()
    {
        var files = Parts.ToList();
        return new CompletionRequest([.. files.Select(f => new GameText(f.Name, f.Path, f.Box.Text))],
            Math.Max(0, files.IndexOf(Current)), Source.CursorPosition, Folder, _language.HasProjectFile ? Makefile.Box.Text : null,
            Index ?? (_language is Inform7Language ? GameIndex.Standard(_build.Basic) : null), _settings);
    }

    /// <summary>Read the libraries while nobody waits for them. A
    /// failure is left for the list to meet.</summary>
    private void WarmCompletion()
    {
        if (_language.Completer is not { } completer) return;
        var request = Completing();
        _ = Task.Run(() => { try { completer.Warm(request); } catch (Exception e) when (FileError(e)) { } });
    }

    /// <summary>What to offer as it is typed: null while that is off. A
    /// library that can't be read offers nothing, and is met by whoever
    /// asks for the list.</summary>
    private List<CompletionItem>? Offer(Completer completer)
    {
        if (!_settings.Autocomplete) return null;
        if (_language.HasProjectFile && Current == Makefile) return [];
        try { return completer.Offer(Completing()); }
        catch (Exception e) when (FileError(e)) { return []; }
    }

    /// <summary>What to say of the call around the cursor, under the same
    /// setting as the names.</summary>
    private string? Want(Completer completer)
    {
        if (!_settings.Autocomplete || (_language.HasProjectFile && Current == Makefile)) return null;
        try { return completer.Wanted(Completing()); }
        catch (Exception e) when (FileError(e)) { return null; }
    }

    private string? Explanation(Completer completer)
    {
        if (_language.HasProjectFile && Current == Makefile) return null;
        if (Source.Offering is { } item) return item.Explained();
        try { return completer.Nearest(Completing()); }
        catch (Exception e) when (FileError(e)) { return null; }
    }

    private void ExplainDialog(string text)
    {
        var dialog = Track(App.OpenDialog());
        _ = new EditBox(dialog, "", text, multiline: true) { ReadOnly = true };
        dialog.AnnounceOpened();
    }

    private void CompleteDialog(Completer completer)
    {
        var file = Current;
        var cursor = file.Box.CursorPosition;
        var (start, end) = completer.Target(file.Box.Text, cursor);
        var typed = completer.Query(file.Box.Text[start..Math.Min(end, cursor)]);
        var items = completer.Complete(Completing());
        if (!items.Any(i => i.Score(typed) is not null)) { App.Announce(typed.Length == 0 ? "No names" : $"No names match {typed}"); return; }
        var dialog = Track(App.OpenDialog());
        var list = new CompletionList(dialog, items, typed) { Explain = item => ExplainDialog(item.Explained()) };
        list.Activated += () =>
        {
            if (list.SelectedItem is not { } chosen) return;
            // A Dialog predicate takes in what is before the cursor; the
            // others replace the word around it.
            file.Box.PutName(chosen, start, chosen.Head is null ? end : cursor);
            SetDirty(file);
            dialog.Close();
        };
        dialog.AnnounceOpened();
    }

    private void OutlineDialog()
    {
        var headings = Source.Language.Outline(Source.Text);
        if (headings.Count == 0) { App.Announce($"No {_language.OutlineName.ToLowerInvariant()}."); return; }
        var dialog = Track(App.OpenDialog());
        // On the one the cursor is under.
        var list = new JumpList(dialog, [.. headings.Select(h => new JumpItem(h.Text, h.Line))],
            headings.FindLastIndex(h => h.Line <= Source.LineColumnAt(Source.CursorPosition).Line));
        list.Activated += () =>
        {
            if (list.SelectedItem is not { } chosen) return;
            Source.CursorPosition = Source.PositionAt(chosen.Line, 0);
            dialog.Close();
        };
        dialog.AnnounceOpened();
    }
}

/// <summary>A place Smart Jump goes to.</summary>
internal partial class JumpItem(string text, int line) : Element
{
    public int Line => line;
    [Field] public string Value => text;
}

internal sealed class JumpList : FilterListBox<JumpItem>
{
    public JumpList(IWidgetContainer parent, IReadOnlyList<JumpItem> items, int selected) : base(parent, "", items) =>
        SelectedResultIndex = selected;

    protected override bool OnInput(in InputEvent input)
    {
        if (input.Kind != InputKind.Activate || SelectedItem is null) return base.OnInput(input);
        PostActivated();
        return true;
    }
}
