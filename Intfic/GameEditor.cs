using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

namespace Lightspeed.Intfic;

/// <summary>The source: a multiline box with the editor's commands,
/// and indentation, which in Inform 7 is in tabs and means something.
/// Tab itself moves to the console, so Enter keeps the line's indent and
/// adds to it after what opens a block, and two commands change it.</summary>
internal sealed class SourceBox : EditBox, ICommandOwner
{
    public CommandSet Commands { get; }

    private readonly char _opener;

    /// <param name="opener">What ends a line that the next belongs to.</param>
    public SourceBox(IWidgetContainer parent, CommandBindings? bindings, char opener) : base(parent, "Source", multiline: true)
    {
        _opener = opener;
        Commands = new CommandSet(bindings, "Game Creator");
    }

    /// <summary>One step of indent in a source that uses spaces.</summary>
    private const string Spaces = "    ";

    private static string IndentOf(string line) => line[..(line.Length - line.TrimStart('\t', ' ').Length)];

    private static string Spoken(string indent) => indent.Contains(' ')
        ? indent.Length == 1 ? "1 space" : $"{indent.Length} spaces"
        : indent.Length switch { 0 => "No tabs", 1 => "1 tab", _ => $"{indent.Length} tabs" };

    protected override bool OnInput(in InputEvent input)
    {
        if (Commands.TryHandle(input)) return true;
        if (input.Kind != InputKind.Activate || Selection is not null) return base.OnInput(input);
        var line = LineTextAt(CursorPosition);
        var start = LineStartAt(CursorPosition);
        var before = line[..Math.Min(CursorPosition - start, line.Length)];
        var was = IndentOf(before);
        var indent = was;
        // Enter on a line of nothing but its indent ends the paragraph,
        // as a blank line does in Inform.
        if (line.Length > 0 && string.IsNullOrWhiteSpace(line))
        {
            ReplaceRange(start, start + line.Length, "");
            indent = "";
        }
        else if (before.TrimEnd().EndsWith(_opener)) indent += was.Contains(' ') ? Spaces : "\t";
        if (!base.OnInput(input)) return false;
        if (indent.Length > 0)
        {
            // A splice at the cursor leaves the cursor before it.
            var at = CursorPosition;
            ReplaceRange(at, at, indent);
            CursorPosition = at + indent.Length;
        }
        if (indent != was) Announce(Spoken(indent));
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
            var indent = IndentOf(LineTextAt(start));
            if (by > 0) ReplaceRange(start, start, "\t");
            else if (indent.Length == 0) continue;
            else ReplaceRange(start, start + (indent[0] == '\t' ? 1 : Math.Min(Spaces.Length, indent.TakeWhile(c => c == ' ').Count())), "");
            changed = true;
        }
        // Typing goes on after the tab, not before it.
        if (by > 0 && atStart) CursorPosition++;
        if (changed) PostChanged();
        Announce(Spoken(IndentOf(LineTextAt(PositionAt(first, 0)))));
    }

    public override bool ReservesKey(KeyCombo combo) => Commands.Reserves(combo) || base.ReservesKey(combo);
}

/// <summary>The game creator: a source box for one language, beside Intfic's
/// console. It owns the project, its files, and its builds; a build
/// that works is handed to the instance, which plays it.</summary>
internal sealed class GameEditor
{
    private readonly ProgramContext _context;
    private readonly FileIndexService _index;
    private readonly FileDialogs _files;
    private readonly IntficSettings _settings;
    private readonly IInformCompiler _compiler;
    private readonly GameLanguage _language;
    private readonly ConsolePane _console;
    private readonly Action<string, string, bool> _play;
    private readonly CancellationTokenSource _closing = new();

    private string? _project;
    private string _newline = "\n";
    private InformSettings _build;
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

    public GameLanguage Language => _language;

    /// <summary>The folder the game being made is kept in.</summary>
    public string? Folder => Path.GetDirectoryName(_project);

    /// <param name="play">The story built, the file to keep it as, and
    /// whether the last session's commands are to be sent again.</param>
    public GameEditor(ProgramContext context, FileIndexService index, FileDialogs files, IntficSettings settings,
        IInformCompiler compiler, GameLanguage language, ConsolePane console, Action<string, string, bool> play)
    {
        _context = context;
        _index = index;
        _files = files;
        _settings = settings;
        _compiler = compiler;
        _language = language;
        _build = language.Settings(null, language.NewSource);
        _console = console;
        _play = play;
        Source = new SourceBox(App, context.Shell.Bindings, language.Opener)
        {
            KeyHelp = "F5 saves the game, compiles it, and starts it in the console. Shift+F5 does the same and then repeats the commands from your last session.\n"
                + "F6 exports a finished game. F7 opens the project's settings.\n"
                + "F8 and Shift+F8 move through the errors or warnings from the last compile.\n"
                + "Tab moves to the console, and Tab or Shift+Tab brings you back.\n"
                + language.KeyHelp,
        };
        Source.Changed += () => SetDirty(true);
        Load(language.NewSource);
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
            "Save your source. A new project asks for a name and a place first.", () => _dirty || _project is null, "File");
        Edit("Save Project As", () => SaveAs(null), KeyCombo.CtrlShift(Key.Char('s')),
            _language.SaveAsDescription, category: "File");
        Edit("Open Project", AskOpen, KeyCombo.WithCtrl(Key.Char('o')),
            _language.OpenDescription, category: "File");
        Edit("Find", FindDialog, KeyCombo.WithCtrl(Key.Char('f')), "Search your source for a word or phrase");
        Edit("Find Next", () => FindStep(1), KeyCombo.Plain(Key.F(3)), "Go to the next place your last search was found", () => _find.Length > 0);
        Edit("Find Previous", () => FindStep(-1), KeyCombo.WithShift(Key.F(3)), "Go to the previous place your last search was found", () => _find.Length > 0);
        Edit("Go To Line", GoToLine, KeyCombo.WithCtrl(Key.Char('g')), "Go to a line by its number");
        Edit(_language.OutlineName, OutlineDialog, KeyCombo.WithCtrl(Key.Char('h')), _language.OutlineDescription);
        Edit("Indent", () => Source.Indent(1), KeyCombo.WithCtrl(Key.Char(']')), _language.IndentDescription);
        Edit("Outdent", () => Source.Indent(-1), KeyCombo.WithCtrl(Key.Char('[')),
            "Remove a tab from the start of this line, or of every selected line");

        // From the console too, where the last build is being played.
        void Project(string name, Action execute, KeyCombo binding, string description) =>
            _context.AppCommands.Add(new Command { Name = name, Category = "Game Creator", Execute = execute, Binding = binding, Description = description, Enabled = () => !InDialog });
        Project("Run", () => Run(replay: false), KeyCombo.Plain(Key.F(5)),
            "Save your game, compile it, and start it in the console. If there are errors, they are listed and the last version that worked stays loaded.");
        Project("Run and Replay", () => Run(replay: true), KeyCombo.WithShift(Key.F(5)),
            _language.ReplayDescription);
        Project("Export", Export, KeyCombo.Plain(Key.F(6)),
            "Create a finished game file to give to other people. The testing commands are left out unless Project Settings says to keep them.");
        Project("Project Settings", SettingsDialog, KeyCombo.Plain(Key.F(7)),
            _language.SettingsDescription);
        Project("Next Error", () => ErrorStep(1), KeyCombo.Plain(Key.F(8)),
            "Go to the line with the next error or warning from the last compile, and read what is wrong with it");
        Project("Previous Error", () => ErrorStep(-1), KeyCombo.WithShift(Key.F(8)),
            "Go to the line with the previous error or warning from the last compile, and read what is wrong with it");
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
            var project = _language.Locate(path);
            Load(_language.Read(project ?? path));
            _project = project;
            _build = _language.Settings(project, Source.Text);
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
        _context.Shell.Recency.Touch(project, isDirectory: _language.IsFolder);
    }

    private string StartFolder() => FileDialogs.StartFolder(Path.GetDirectoryName(_project), _settings.LastFolder, FileDialogs.Documents);

    private void AskOpen()
    {
        void Ask() => Track(PickProject(_files, StartFolder(), path =>
        {
            if (GameLanguage.Of(path) is not { } language) App.Announce("Not an Inform project.");
            else if (language != _language) _context.Shell.Spawn(IntficProgram.ProgramName, path);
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
        var title = _language.Details(Source.Text).Title;
        var suggested = _project is null ? title.Length == 0 ? "Untitled" : Safe(title) : Name;
        Track(_files.PushSaveFile(StartFolder(), suggested, path =>
        {
            if (path is null) return;
            var project = path.EndsWith(_language.Extension, StringComparison.OrdinalIgnoreCase) ? path : path + _language.Extension;
            // The dialog asked about a file of the name as typed.
            if ((Directory.Exists(project) || (project != path && File.Exists(project))) && !project.Equals(_project, StringComparison.OrdinalIgnoreCase))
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
            _language.Write(project, Source.Text.Replace("\n", _newline));
            if (moved)
            {
                _language.Change(project, Source.Text, _build);
                if (_project is not null) _language.Moved(_project, project);
                _index.ApplyCreate(project, isDirectory: _language.IsFolder);
            }
            _project = project;
            // They may be in the text just written.
            _build = _language.Settings(project, Source.Text);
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
            var folder = _language.BuildFolder(project, _context.DataDirectory);
            Build(new BuildRequest(project, _build, folder), story => _play(story,
                Path.Combine(folder, InformProject.NameOf(project) + Path.GetExtension(story)), replay));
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
        var title = _language.Details(Source.Text).Title;
        var folder = FileDialogs.StartFolder(_settings.ExportFolder, StartFolder());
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
        Build(new BuildRequest(_project!, _build, _language.BuildFolder(_project!, _context.DataDirectory), target), _ =>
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
        p.Line is { } line && line <= Source.LineCount ? Source.LineTextAt(Source.PositionAt(line - 1, 0)) : null))];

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

    private void SettingsDialog()
    {
        var (title, second) = _language.Details(Source.Text);
        // In the text, they may have been edited there.
        if (!_language.IsFolder) _build = _language.Settings(_project, Source.Text);
        var formats = _language.Formats(_build).ToList();
        var dialog = Track(App.OpenDialog());
        var titleBox = new EditBox(dialog, "Title", title);
        var secondBox = new EditBox(dialog, _language.SecondName, second, multiline: second.Contains('\n')) { Description = _language.SecondDescription };
        var format = new ListBox(dialog, "Export as", formats.Select(f => f.Name).ToList()) { Description = _language.FormatDescription };
        format.SelectedIndex = Math.Max(0, formats.FindIndex(f => f.Settings.Extension == _build.Extension));
        var random = !_language.HasFixedRandom ? null : new CheckBox(dialog, "Fixed random numbers while testing", _build.FixedRandom)
        { Description = "Anything left to chance turns out the same way each time you run the game. Exported games are always random." };
        var testing = new CheckBox(dialog, "Testing commands in exported games", _build.TestingCommands)
        { Description = _language.TestingDescription };
        var save = new Button(dialog, "Save");
        var cancel = new Button(dialog, "Cancel");
        save.Activated += () =>
        {
            var newTitle = titleBox.Text.Trim();
            var newSecond = secondBox.Text.ReplaceLineEndings("\n").Trim();
            if (newTitle.Length == 0) { App.Announce("Enter a title."); return; }
            var build = formats[Math.Clamp(format.SelectedIndex, 0, formats.Count - 1)].Settings with
            { FixedRandom = random is { Checked: true }, TestingCommands = testing.Checked };
            var text = Source.Text;
            try { text = _language.Change(_project, text, build); }
            catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't save settings: {e.Message}"); return; }
            _build = build;
            if (newTitle != title || newSecond != second) text = _language.ChangeDetails(text, newTitle, newSecond);
            Become(text);
            dialog.Close();
        };
        cancel.Activated += dialog.Close;
        App.SetPrimary(save);
        App.SetCancel(cancel);
        dialog.AnnounceOpened();
    }

    /// <summary>Change the source to this as one edit, of no more than
    /// differs, so that one undo takes it back.</summary>
    private void Become(string text)
    {
        var now = Source.Text;
        if (text == now) return;
        var start = now.AsSpan().CommonPrefixLength(text);
        var end = 0;
        while (end < Math.Min(now.Length, text.Length) - start && now[^(end + 1)] == text[^(end + 1)]) end++;
        Source.ReplaceRange(start, now.Length - end, text[start..^end]);
        SetDirty(true);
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

    private void OutlineDialog()
    {
        var headings = _language.Outline(Source.Text);
        if (headings.Count == 0) { App.Announce($"No {_language.OutlineName.ToLowerInvariant()}."); return; }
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
