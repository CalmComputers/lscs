using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

namespace Lightspeed.Intfic;

/// <summary>The source: a multiline box with the editor's commands,
/// and Inform's indentation, which is in tabs and means something. Tab
/// itself moves to the console, so Enter keeps the line's indent and
/// adds one after a colon, and two commands change it.</summary>
internal sealed class SourceBox : EditBox, ICommandOwner
{
    public CommandSet Commands { get; }

    public SourceBox(IWidgetContainer parent, CommandBindings? bindings) : base(parent, "Source", multiline: true) =>
        Commands = new CommandSet(bindings, "Inform 7");

    private static string Spoken(int tabs) => tabs switch { 0 => "No tabs", 1 => "1 tab", _ => $"{tabs} tabs" };

    private static int TabsOf(string line) => line.Length - line.TrimStart('\t').Length;

    protected override bool OnInput(in InputEvent input)
    {
        if (Commands.TryHandle(input)) return true;
        if (input.Kind != InputKind.Activate || Selection is not null) return base.OnInput(input);
        var line = LineTextAt(CursorPosition);
        var start = LineStartAt(CursorPosition);
        var before = line[..Math.Min(CursorPosition - start, line.Length)];
        var was = TabsOf(before);
        var tabs = was;
        // Enter on a line of nothing but its indent ends the paragraph,
        // as a blank line does in Inform.
        if (line.Length > 0 && string.IsNullOrWhiteSpace(line))
        {
            ReplaceRange(start, start + line.Length, "");
            tabs = 0;
        }
        else if (before.TrimEnd().EndsWith(':')) tabs++;
        if (!base.OnInput(input)) return false;
        if (tabs > 0)
        {
            // A splice at the cursor leaves the cursor before it.
            var at = CursorPosition;
            ReplaceRange(at, at, new string('\t', tabs));
            CursorPosition = at + tabs;
        }
        if (tabs != was) Announce(Spoken(tabs));
        return true;
    }

    /// <summary>One tab more or less on the cursor's line, or on every
    /// line the selection touches.</summary>
    public void Indent(int by)
    {
        var (from, to) = Selection is var (anchor, cursor)
            ? (Math.Min(anchor, cursor), Math.Max(anchor, cursor)) : (CursorPosition, CursorPosition);
        var first = LineColumnAt(from).Line;
        var last = LineColumnAt(to).Line;
        if (last > first && LineColumnAt(to).Column == 0) last--;
        var changed = false;
        var atStart = Selection is null && LineColumnAt(CursorPosition).Column == 0;
        for (var line = last; line >= first; line--)
        {
            var start = PositionAt(line, 0);
            if (by > 0) ReplaceRange(start, start, "\t");
            else if (LineTextAt(start).StartsWith('\t')) ReplaceRange(start, start + 1, "");
            else continue;
            changed = true;
        }
        // Typing goes on after the tab, not before it.
        if (by > 0 && atStart) CursorPosition++;
        if (changed) PostChanged();
        Announce(Spoken(TabsOf(LineTextAt(PositionAt(first, 0)))));
    }

    public override bool ReservesKey(KeyCombo combo) => Commands.Reserves(combo) || base.ReservesKey(combo);
}

/// <summary>The Inform 7 game creator: a source box beside Intfic's
/// console. It owns the project, its files, and its builds; a build
/// that works is handed to the instance, which plays it.</summary>
internal sealed class GameEditor
{
    private readonly ProgramContext _context;
    private readonly FileIndexService _index;
    private readonly FileDialogs _files;
    private readonly IntficSettings _settings;
    private readonly IInformCompiler _compiler;
    private readonly ConsolePane _console;
    private readonly Action<string, string, bool> _play;
    private readonly CancellationTokenSource _closing = new();

    private string? _project;
    private string _newline = "\n";
    private InformSettings _build = new();
    private bool _dirty;
    private int _dialogs;
    private Task<BuildResult>? _building;
    private string _find = "";

    /// <summary>The last build's problems, each with the text of its
    /// line then, which finds it again once the lines have moved.</summary>
    private List<(Problem Problem, string? Text)> _errors = [];
    private int _error = -1;

    private SruiApp App => _context.App;

    public SourceBox Source { get; }

    /// <summary>Whether a dialog of ours is open.</summary>
    public bool InDialog => _dialogs > 0;

    private string Name => _project is null ? "Untitled" : InformProject.NameOf(_project);

    /// <param name="play">The story built, the file to keep it as, and
    /// whether the last session's commands are to be sent again.</param>
    public GameEditor(ProgramContext context, FileIndexService index, FileDialogs files, IntficSettings settings,
        IInformCompiler compiler, ConsolePane console, Action<string, string, bool> play)
    {
        _context = context;
        _index = index;
        _files = files;
        _settings = settings;
        _compiler = compiler;
        _console = console;
        _play = play;
        Source = new SourceBox(App, context.Shell.Bindings)
        {
            KeyHelp = "F5 saves the game, compiles it, and starts it in the console. Shift+F5 does the same and then repeats the commands from your last session.\n"
                + "F6 exports a finished game. F7 opens the project's settings.\n"
                + "F8 and Shift+F8 move through the errors from the last compile.\n"
                + "Tab moves to the console, and Tab or Shift+Tab brings you back.\n"
                + "Inform uses tabs to show what belongs to a rule. Enter keeps the current indentation, and adds a tab after a colon. "
                + "Control with the right and left brackets adds or removes a tab.\n"
                + "Control+H lists the headings.",
        };
        Source.Changed += () => SetDirty(true);
        Load(InformProject.NewSource);
        AddCommands();
        context.CloseGuard = CloseRequested;
        context.Hosted.Closed += _closing.Cancel;
        NameTask();
    }

    private void AddCommands()
    {
        void Edit(string name, Action execute, KeyCombo binding, string description, Func<bool>? enabled = null, string category = "Edit") =>
            Source.Commands.Add(new Command { Name = name, Category = category, Execute = execute, Binding = binding, Description = description, Enabled = enabled });
        Edit("Save Project", () => Save(), KeyCombo.WithCtrl(Key.Char('s')),
            "Save your source text. A new project asks for a name and a place first.", () => _dirty || _project is null, "File");
        Edit("Save Project As", () => SaveAs(null), KeyCombo.CtrlShift(Key.Char('s')),
            "Save a copy of this project under another name, with its pictures, sounds, and extensions, and work on the copy from now on", category: "File");
        Edit("Open Project", AskOpen, KeyCombo.WithCtrl(Key.Char('o')),
            "Open another Inform 7 project in place of this one. Choose the project's folder, which ends in .inform, or the story.ni file inside it.", category: "File");
        Edit("Find", FindDialog, KeyCombo.WithCtrl(Key.Char('f')), "Search the source text for a word or phrase");
        Edit("Find Next", () => FindStep(1), KeyCombo.Plain(Key.F(3)), "Go to the next place your last search was found", () => _find.Length > 0);
        Edit("Find Previous", () => FindStep(-1), KeyCombo.WithShift(Key.F(3)), "Go to the previous place your last search was found", () => _find.Length > 0);
        Edit("Go To Line", GoToLine, KeyCombo.WithCtrl(Key.Char('g')), "Go to a line by its number");
        Edit("Headings", HeadingsDialog, KeyCombo.WithCtrl(Key.Char('h')),
            "List the volumes, books, parts, chapters, and sections in your source text, and go to the one you choose");
        Edit("Indent", () => Source.Indent(1), KeyCombo.WithCtrl(Key.Char(']')),
            "Add a tab to the start of this line, or of every selected line. Inform uses tabs to show which lines belong to a rule.");
        Edit("Outdent", () => Source.Indent(-1), KeyCombo.WithCtrl(Key.Char('[')),
            "Remove a tab from the start of this line, or of every selected line");

        // From the console too, where the last build is being played.
        void Project(string name, Action execute, KeyCombo binding, string description) =>
            _context.AppCommands.Add(new Command { Name = name, Category = "Game Creator", Execute = execute, Binding = binding, Description = description, Enabled = () => !InDialog });
        Project("Run", () => Run(replay: false), KeyCombo.Plain(Key.F(5)),
            "Save your game, compile it, and start it in the console. If there are errors, they are listed and the last version that worked stays loaded.");
        Project("Run and Replay", () => Run(replay: true), KeyCombo.WithShift(Key.F(5)),
            "Save, compile, and start your game, then repeat every command from your last session to bring you back to where you were. "
            + "If your game uses chance, turn on fixed random numbers in Project Settings so that it plays out the same way.");
        Project("Export", Export, KeyCombo.Plain(Key.F(6)),
            "Create a finished game file to give to other people. The testing commands are left out unless Project Settings says to keep them.");
        Project("Project Settings", SettingsDialog, KeyCombo.Plain(Key.F(7)),
            "Change the title and author, choose the kind of file Export creates, and set how your game behaves while you test it");
        Project("Next Error", () => ErrorStep(1), KeyCombo.Plain(Key.F(8)),
            "Go to the line with the next error from the last compile, and read what is wrong with it");
        Project("Previous Error", () => ErrorStep(-1), KeyCombo.WithShift(Key.F(8)),
            "Go to the line with the previous error from the last compile, and read what is wrong with it");
    }

    private Dialog Track(Dialog dialog)
    {
        _dialogs++;
        dialog.Closed += () => _dialogs--;
        return dialog;
    }

    // ── The project ──

    private void NameTask() => _context.Hosted.Name = $"{(_dirty ? "*" : "")}{Name}, Intfic";

    private void SetDirty(bool dirty)
    {
        if (_dirty == dirty) return;
        _dirty = dirty;
        NameTask();
    }

    private void Load(string text)
    {
        _newline = text.IndexOf('\n') is > 0 and var at && text[at - 1] == '\r' ? "\r\n" : "\n";
        Source.Text = text.ReplaceLineEndings("\n");
        Source.CursorPosition = 0;
        Source.Suppress(Fields.Value, Fields.SelectedText);
        _errors = [];
        _error = -1;
    }

    /// <summary>Open a project, or a source file that is in none, which
    /// becomes a new project's text. Null on success, else why not.</summary>
    public string? Open(string path)
    {
        try
        {
            var project = InformProject.Locate(path);
            Load(File.ReadAllText(project is null ? path : InformProject.SourceOf(project)));
            _project = project;
            _build = project is null ? new() : InformProject.ReadSettings(project);
            _dirty = project is null;
            NameTask();
            if (project is not null) Remember(project);
            return null;
        }
        catch (Exception e) when (FileError(e))
        {
            return $"Couldn't open project: {(e is FileNotFoundException or DirectoryNotFoundException ? "no source text found." : e.Message)}";
        }
    }

    private static bool FileError(Exception e) => e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private void Remember(string project)
    {
        _settings.LastFolder = Path.GetDirectoryName(project) ?? "";
        _context.Shell.Recency.Touch(project, isDirectory: true);
    }

    private string Folder() => FileDialogs.StartFolder(Path.GetDirectoryName(_project), _settings.LastFolder, FileDialogs.Documents);

    private void AskOpen()
    {
        void Ask() => Track(PickProject(_files, Folder(), path =>
        {
            if (!InformProject.IsProject(path) && !InformProject.IsSource(path)) App.Announce("Not an Inform 7 project.");
            else if (Open(path) is { } failure) App.Announce(failure);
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
        var title = InformProject.TitleOf(Source.Text).Title;
        var suggested = _project is null ? title.Length == 0 ? "Untitled" : Safe(title) : Name;
        Track(_files.PushSaveFile(Folder(), suggested, path =>
        {
            if (path is null) return;
            var project = InformProject.IsProject(path) ? path : path + InformProject.Extension;
            if (Directory.Exists(project) && !project.Equals(_project, StringComparison.OrdinalIgnoreCase))
                Track(App.Confirm($"{InformProject.NameOf(project)} already exists. Overwrite?", () => SaveTo(project, then)));
            else SaveTo(project, then);
        }));
    }

    private static string Safe(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' ');

    /// <summary>Write the project, then go on to what was waiting for
    /// it, which a failure leaves undone.</summary>
    private void SaveTo(string project, Action? then)
    {
        try
        {
            var moved = !project.Equals(_project, StringComparison.OrdinalIgnoreCase);
            InformProject.Write(project, Source.Text.Replace("\n", _newline));
            if (moved)
            {
                InformProject.WriteSettings(project, _build);
                if (_project is not null) InformProject.CopyMaterials(_project, project);
                _index.ApplyCreate(project, isDirectory: true);
            }
            _project = project;
            _dirty = false;
            NameTask();
            Remember(project);
        }
        catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't save project: {e.Message}"); return; }
        if (then is null) App.Announce("Saved.");
        else then();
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
        void Start()
        {
            // Now, not when it is done: the user may be typing by then.
            _console.Input.Focus();
            App.Announce("Compiling");
            var project = _project!;
            Build(new BuildRequest(project, _build), story => _play(story,
                Path.Combine(project, "Build", InformProject.NameOf(project) + Path.GetExtension(story)), replay));
        }
        if (_dirty || _project is null) Save(Start);
        else Start();
    }

    private void Export()
    {
        if (_building is not null) { App.Announce("Still compiling."); return; }
        if (_dirty || _project is null) Save(AskExport);
        else AskExport();
    }

    private void AskExport()
    {
        var extension = _build.Extension;
        var title = InformProject.TitleOf(Source.Text).Title;
        var folder = FileDialogs.StartFolder(_settings.ExportFolder, Folder());
        Track(_files.PushSaveFile(folder, Safe(title.Length == 0 ? Name : title) + extension, path =>
        {
            if (path is null) return;
            var target = path.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? path : path + extension;
            // The dialog asked about the name as typed.
            if (target != path && File.Exists(target))
                Track(App.Confirm($"{Path.GetFileName(target)} already exists. Overwrite?", () => ExportTo(target)));
            else ExportTo(target);
        }));
    }

    private void ExportTo(string target)
    {
        _settings.ExportFolder = Path.GetDirectoryName(target) ?? "";
        App.Announce("Exporting");
        Build(new BuildRequest(_project!, _build, target), _ =>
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
                _errors = [];
                _error = -1;
                done(story);
            }
            else Failed(result);
        };
    }

    /// <summary>The errors, in a box to read through; closing it leaves
    /// the user on the first one's line.</summary>
    private void Failed(BuildResult result)
    {
        _errors = [.. result.Problems.Select(p => (p,
            p.Line is { } line && line <= Source.LineCount ? Source.LineTextAt(Source.PositionAt(line - 1, 0)) : null))];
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
        if (error.Problem.Line is not { } line) return;
        var at = line - 1;
        if (error.Text is { } text)
        {
            var lines = Source.Text.Split('\n');
            var same = Enumerable.Range(0, lines.Length).Where(i => lines[i] == text).ToList();
            if (same.Count > 0) at = same.MinBy(i => Math.Abs(i - (line - 1)));
        }
        Source.CursorPosition = Source.PositionAt(at, 0);
    }

    // ── Settings ──

    private static readonly (bool Glulx, bool Blorb, string Name)[] Formats =
    [
        (true, true, "Glulx with cover and details, .gblorb"), (true, false, "Glulx, .ulx"),
        (false, true, "Z-machine with cover and details, .zblorb"), (false, false, "Z-machine, .z8"),
    ];

    private void SettingsDialog()
    {
        var (title, author, _) = InformProject.TitleOf(Source.Text);
        var dialog = Track(App.OpenDialog());
        var titleBox = new EditBox(dialog, "Title", title);
        var authorBox = new EditBox(dialog, "Author", author);
        var format = new ListBox(dialog, "Export as", Formats.Select(f => f.Name).ToList())
        {
            Description = "The kind of file Export creates. Glulx has room for a game of any size. The Z-machine plays on older interpreters, but only holds smaller games. "
                + "Your game is tested in the same one it is exported for.",
        };
        format.SelectedIndex = Math.Max(0, Array.FindIndex(Formats, f => f.Glulx == _build.Glulx && f.Blorb == _build.Blorb));
        var random = new CheckBox(dialog, "Fixed random numbers while testing", _build.FixedRandom)
        { Description = "Anything left to chance turns out the same way each time you run the game. Exported games are always random." };
        var testing = new CheckBox(dialog, "Testing commands in exported games", _build.TestingCommands)
        { Description = "Keep commands such as showme, purloin, and test in the files you export. They are always available when you run the game here." };
        var save = new Button(dialog, "Save");
        var cancel = new Button(dialog, "Cancel");
        save.Activated += () =>
        {
            if (titleBox.Text.Trim().Length == 0) { App.Announce("Enter a title."); return; }
            var (glulx, blorb, _) = Formats[Math.Clamp(format.SelectedIndex, 0, Formats.Length - 1)];
            var build = new InformSettings { Glulx = glulx, Blorb = blorb, FixedRandom = random.Checked, TestingCommands = testing.Checked };
            try { if (_project is not null) InformProject.WriteSettings(_project, build); }
            catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't save settings: {e.Message}"); return; }
            _build = build;
            if (titleBox.Text.Trim() != title || authorBox.Text.Trim() != author)
            {
                // The title is the source's own first line, so this is
                // an edit of it, and can be undone as one.
                var length = InformProject.TitleOf(Source.Text).Length;
                Source.ReplaceRange(0, length, InformProject.TitleText(titleBox.Text, authorBox.Text) + (length == 0 ? "\n\n" : ""));
                SetDirty(true);
            }
            dialog.Close();
        };
        cancel.Activated += dialog.Close;
        App.SetPrimary(save);
        App.SetCancel(cancel);
        dialog.AnnounceOpened();
    }

    // ── Finding a place ──

    private void Prompt(string text, string button, Action<string> accept)
    {
        var dialog = Track(App.OpenDialog());
        var box = new EditBox(dialog, "", text);
        var go = new Button(dialog, button);
        // Move before closing: the restore reads the line landed on.
        go.Activated += () => { accept(box.Text); dialog.Close(); };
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

    private void HeadingsDialog()
    {
        var headings = InformProject.Headings(Source.Text);
        if (headings.Count == 0) { App.Announce("No headings."); return; }
        var dialog = Track(App.OpenDialog());
        var list = new ListBox(dialog, "", headings.Select(h => h.Text).ToList(), activateItems: true);
        // On the one the cursor is under.
        list.SelectedIndex = Math.Max(0, headings.FindLastIndex(h => h.Line <= Source.LineColumnAt(Source.CursorPosition).Line));
        list.Activated += () =>
        {
            Source.CursorPosition = Source.PositionAt(headings[list.SelectedIndex].Line, 0);
            dialog.Close();
        };
        dialog.AnnounceOpened();
    }
}
