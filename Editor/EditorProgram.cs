using System.Text;
using System.Text.Json.Serialization;
using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

[assembly: ProgramAssembly(typeof(Lightspeed.Editor.EditorEntry))]

namespace Lightspeed.Editor;

public sealed class EditorSettings
{
    public string LastFolder { get; set; } = "";
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(EditorSettings))]
public sealed partial class EditorJsonContext : JsonSerializerContext
{
}

/// <summary>The document surface: SRUI's multiline EditBox plus the
/// editor's commands - which are ontologically this widget's, so a
/// file dialog layered over it hides them along with the text.</summary>
internal sealed class EditorBox : EditBox, ICommandOwner
{
    public CommandSet Commands { get; }

    // Nameless: the task's name (the document) carries the identity.
    public EditorBox(IWidgetContainer parent, CommandBindings? bindings = null)
        : base(parent, "", multiline: true)
    {
        Commands = new CommandSet(bindings, "Editor");
    }

    /// <summary>Replace the document programmatically - silent, cursor
    /// at the start (a freshly opened file reads from the top).</summary>
    public void LoadText(string text)
    {
        Text = text;
        CursorPosition = 0;
        Suppress(Fields.Value, Fields.SelectedText);
    }

    protected override bool OnInput(in InputEvent input) =>
        Commands.TryHandle(input) || base.OnInput(input);

    public override bool ReservesKey(KeyCombo combo) =>
        Commands.Reserves(combo) || base.ReservesKey(combo);
}

/// <summary>
/// Editor - a text editor over one document. Save/Save As/Open ride
/// the shared file dialogs; find keeps its query across the bar's
/// openings and wraps with a spoken position; unsaved changes block
/// the close behind a save/discard/cancel dialog. The task renames
/// itself after its document ("*name, Editor" while dirty).
/// </summary>
public sealed class EditorEntry : IProgramEntry
{
    /// <inheritdoc/>
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[] { EditorProgram.Create(services.Index) };
}

public static class EditorProgram
{
    public static ProgramDefinition Create(FileIndexService index) => new()
    {
        Name = "Editor",
        SettingsKey = "editor",
        Capabilities = new Capability[]
        {
            new Capability.OpensFiles(
                "txt", "md", "markdown", "log", "cs", "rs", "py", "js", "ts",
                "html", "css", "json", "xml", "yml", "yaml", "toml", "ini",
                "cfg", "conf", "csv", "sh", "ps1", "bat", "cmd", "sql")
            {
                Remote = RemoteFiles.Bytes,
            },
            new Capability.OpensAnyFile { Remote = RemoteFiles.Bytes },
        },
        Build = context => new EditorInstance(context, index),
    };

    /// <summary>A name with no dot at all gets ".txt"; dotted names
    /// (including leading-dot ones like .gitignore) are left alone.</summary>
    internal static string DefaultTxtExtension(string path) =>
        Path.GetFileName(path).Contains('.') ? path : path + ".txt";

    /// <summary>The line ending a file uses, read off its first line:
    /// CRLF, or LF when the first line ends in LF or there is none. A
    /// new document is LF. The buffer holds LF only; the ending goes
    /// back on at save.</summary>
    internal static string DetectNewline(string text)
    {
        var lf = text.IndexOf('\n');
        return lf > 0 && text[lf - 1] == '\r' ? "\r\n" : "\n";
    }

    /// <summary>One editor task's state and behavior.</summary>
    private sealed class EditorInstance
    {
        private readonly ProgramContext _context;
        private readonly FileIndexService _index;
        private readonly FileDialogs _dialogs;
        private readonly EditorBox _box;
        private readonly EditorSettings _settings;

        private string? _path;
        private string _newline = "\n";
        private bool _dirty;
        private bool _loading;
        private string _findQuery = "";

        private Shell Shell => _context.Shell;
        private SruiApp App => _context.App;

        public EditorInstance(ProgramContext context, FileIndexService index)
        {
            _context = context;
            _index = index;
            _dialogs = new FileDialogs(App, index, context.Shell.Bindings);
            _settings = context.Settings(EditorJsonContext.Default.EditorSettings);
            _box = new EditorBox(App, context.Shell.Bindings);
            _box.Changed += () =>
            {
                if (!_loading)
                    SetDirty(true);
            };
            BuildCommands();
            context.CloseGuard = OnCloseRequested;
            UpdateTaskName();
            if (context.Argument is string path && ExistsQuietly(path))
                Load(path);
        }

        // -- Naming and dirt --

        private string DocumentName => _path is null ? "Untitled" : Path.GetFileName(_path);

        private void UpdateTaskName() =>
            _context.Hosted.Name = $"{(_dirty ? "*" : "")}{DocumentName}, Editor";

        private void SetDirty(bool dirty)
        {
            if (_dirty == dirty)
                return;
            _dirty = dirty;
            UpdateTaskName();
        }

        // -- Loading and saving --

        private bool ExistsQuietly(string path)
        {
            try
            {
                return _index.Drives.Stat(path) is { IsDirectory: false };
            }
            catch (DriveException)
            {
                return false;
            }
        }

        /// <summary>Read the document through the drive layer. The
        /// transfer speaks its own failure; the callback only has the
        /// success to handle.</summary>
        private void Load(string path) => _index.Drives.For(App).Read(path, outcome =>
        {
            if (!outcome.Completed)
                return;
            var text = Decode(outcome.Value);
            _newline = DetectNewline(text);
            _loading = true;
            _box.LoadText(text.Replace("\r\n", "\n"));
            _loading = false;
            _path = path;
            SetDirty(false);
            UpdateTaskName();
            RememberFolder(path);
            // A document that landed from a worker arrives after the
            // spawn has already read an empty box: read it again now
            // that it is full, if the user is still on it. A hand-off
            // from the shell lands inline, before that read.
            if (outcome.Deferred && _box.IsFocused)
                App.HandleInput(InputEvent.Simple(InputKind.SpeakFocus));
        });

        /// <summary>Text from bytes the way File.ReadAllText reads it:
        /// a byte-order mark decides, UTF-8 otherwise.</summary>
        private static string Decode(byte[] bytes)
        {
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        /// <summary>Write the document through the drive layer, then
        /// run <paramref name="afterSave"/>. An aborted save - failed
        /// or cancelled - leaves the document dirty and runs nothing:
        /// a close that was waiting on it does not happen.</summary>
        private void SaveTo(string path, Action? afterSave)
        {
            var bytes = Encoding.UTF8.GetBytes(_box.Text.Replace("\n", _newline));
            _index.Drives.For(App).Write(path, bytes, outcome =>
            {
                if (!outcome.Completed)
                    return;
                var isNew = !string.Equals(_path, path, StringComparison.OrdinalIgnoreCase);
                _path = path;
                SetDirty(false);
                UpdateTaskName();
                RememberFolder(path);
                if (isNew)
                    _index.ApplyCreate(path, isDirectory: false);
                // Saves count toward Home's recent/frequent files, same
                // as opens routed through the shell.
                Shell.Recency.Touch(path, isDirectory: false);
                App.Announce($"Saved {DocumentName}");
                afterSave?.Invoke();
            });
        }

        private void RememberFolder(string path) =>
            _settings.LastFolder = Drives.Parent(path) ?? "";

        private string StartFolder() => FileDialogs.StartFolder(
            _path is null ? null : Drives.Parent(_path), _settings.LastFolder, FileDialogs.Documents);

        private void Save(Action? afterSave = null)
        {
            if (_path is { } path)
                SaveTo(path, afterSave);
            else
                SaveAs(afterSave);
        }

        private void SaveAs(Action? afterSave = null) => _dialogs.PushSaveFile(
            StartFolder(), DocumentName == "Untitled" ? "" : DocumentName, picked =>
            {
                if (picked is null)
                    return;
                SaveTo(DefaultTxtExtension(picked), afterSave);
            }, allowRemote: true);

        private void Open()
        {
            void PushDialog() => _dialogs.PushOpenFile(StartFolder(), picked =>
            {
                if (picked is not null)
                {
                    Load(picked);
                    // Dialog opens bypass Shell.OpenPath; record the
                    // recency it would have.
                    Shell.Recency.Touch(picked, isDirectory: false);
                }
            }, allowRemote: true);
            if (_dirty)
                App.Confirm($"Discard unsaved changes to {DocumentName}?", PushDialog);
            else
                PushDialog();
        }

        // -- Find --

        private List<int> FindMatches() => _findQuery.Length == 0
            ? new List<int>()
            : AllIndexesOf(_box.Text, _findQuery);

        private static List<int> AllIndexesOf(string text, string query)
        {
            var matches = new List<int>();
            var at = 0;
            while ((at = text.IndexOf(query, at, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                matches.Add(at);
                at++;
            }
            return matches;
        }

        private void PushFindBar()
        {
            var dialog = App.OpenDialog();
            var query = new EditBox(dialog, "") { Text = _findQuery };
            query.SelectAll();
            var find = new Button(dialog, "Find");
            find.Activated += () =>
            {
                _findQuery = query.Text;
                if (_findQuery.Length == 0)
                {
                    App.Announce("Nothing to find");
                    dialog.Close();
                    return;
                }
                var matches = FindMatches();
                if (matches.Count == 0)
                {
                    App.Announce($"No matches for {_findQuery}");
                    dialog.Close();
                    return;
                }
                // First match at or after the cursor; wrap to the top.
                var from = _box.CursorPosition;
                var index = matches.FindIndex(m => m >= from);
                if (index < 0)
                    index = 0;
                // Jump before closing: the close restores focus to the
                // box and reads it as it stands, which must already be
                // the match ("selected beta"), not the cursor the user
                // was leaving.
                JumpToMatch(matches, index, wrapped: false);
                dialog.Close();
            };
            App.SetPrimary(find);
            query.Focus();
            dialog.AnnounceOpened();
        }

        private void PushGoToLine()
        {
            var dialog = App.OpenDialog();
            var number = new EditBox(dialog, "");
            var go = new Button(dialog, "Go");
            go.Activated += () =>
            {
                var count = _box.LineCount;
                if (!int.TryParse(number.Text.Trim(), out var line) || line < 1)
                    App.Announce("Not a line number");
                else if (line > count)
                    App.Announce(count == 1 ? "Only 1 line" : $"Only {count} lines");
                else
                    // Move before closing, as Find does: the closing
                    // restore reads the box at the new line.
                    _box.CursorPosition = _box.PositionAt(line - 1, 0);
                dialog.Close();
            };
            App.SetPrimary(go);
            number.Focus();
            dialog.AnnounceOpened();
        }

        private void FindStep(int direction)
        {
            var matches = FindMatches();
            if (matches.Count == 0)
            {
                App.Announce(_findQuery.Length == 0 ? "Nothing to find" : "No matches");
                return;
            }
            var cursor = _box.CursorPosition;
            int index;
            var wrapped = false;
            if (direction > 0)
            {
                index = matches.FindIndex(m => m > cursor);
                if (index < 0)
                {
                    index = 0;
                    wrapped = true;
                }
            }
            else
            {
                index = matches.FindLastIndex(m => m < cursor);
                if (index < 0)
                {
                    index = matches.Count - 1;
                    wrapped = true;
                }
            }
            JumpToMatch(matches, index, wrapped);
        }

        private void JumpToMatch(List<int> matches, int index, bool wrapped)
        {
            var start = matches[index];
            // Select the match (cursor at its start, so the next
            // FindStep measures from here); typing replaces it. The
            // find announcement below does all the speaking.
            _box.Selection = (start + _findQuery.Length, start);
            _box.Suppress(Fields.Value, Fields.SelectedText);
            var line = _box.LineTextAt(start).Trim();
            var prefix = wrapped ? "wrapped, " : "";
            App.Announce($"{prefix}{index + 1} of {matches.Count}, {line}");
        }

        // -- Commands --

        private void BuildCommands()
        {
            _box.Commands.Add(new Command
            {
                Name = "Save",
                Category = "File",
                Binding = KeyCombo.WithCtrl(Key.Char('s')),
                Execute = () => Save(),
                Enabled = () => _dirty || _path is null,
            });
            _box.Commands.Add(new Command
            {
                Name = "Save As",
                Category = "File",
                Binding = KeyCombo.CtrlShift(Key.Char('s')),
                Execute = () => SaveAs(),
            });
            _box.Commands.Add(new Command
            {
                Name = "Open",
                Category = "File",
                Binding = KeyCombo.WithCtrl(Key.Char('o')),
                Execute = Open,
            });
            _box.Commands.Add(new Command
            {
                Name = "Find",
                Category = "Edit",
                Binding = KeyCombo.WithCtrl(Key.Char('f')),
                Execute = PushFindBar,
            });
            _box.Commands.Add(new Command
            {
                Name = "Find Next",
                Category = "Edit",
                Binding = KeyCombo.Plain(Key.F(3)),
                Execute = () => FindStep(1),
                Enabled = () => _findQuery.Length > 0,
            });
            _box.Commands.Add(new Command
            {
                Name = "Find Previous",
                Category = "Edit",
                Binding = KeyCombo.WithShift(Key.F(3)),
                Execute = () => FindStep(-1),
                Enabled = () => _findQuery.Length > 0,
            });
            _box.Commands.Add(new Command
            {
                Name = "Go To Line",
                Category = "Edit",
                Binding = KeyCombo.WithCtrl(Key.Char('g')),
                Execute = PushGoToLine,
            });
        }

        // -- Closing --

        private bool OnCloseRequested()
        {
            if (!_dirty)
                return true;
            var dialog = App.OpenDialog();
            _ = new Label(dialog, $"{DocumentName} has unsaved changes.");
            var save = new Button(dialog, "Save");
            var discard = new Button(dialog, "Don't Save");
            var cancel = new Button(dialog, "Cancel");
            save.Activated += () =>
            {
                // A Save As this opens defers the close (the cascade);
                // once the app itself closes, the trailing Close is
                // moot - the dialogs died with the instance.
                Save(afterSave: () => _context.Hosted.Close());
                dialog.Close();
            };
            discard.Activated += () =>
            {
                _context.Hosted.Close();
                dialog.Close();
            };
            cancel.Activated += dialog.Close;
            App.SetPrimary(save);
            App.SetCancel(cancel);
            dialog.AnnounceOpened();
            return false;
        }
    }
}
