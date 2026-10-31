using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

namespace Lightspeed.Organizer;

/// <summary>A file attached to an item, read by its name.</summary>
public sealed partial class FileRow : Element
{
    public FileRow(string path) => Path = path;

    public string Path { get; }

    [Field] public string? Value => System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;
}

/// <summary>The item's files: Enter opens one as Explorer would,
/// Shift+Enter offers the programs to open it with, Ctrl+V attaches the
/// files on the file clipboard, Delete takes one off the item (the file
/// itself is untouched).</summary>
public sealed class FileList : ListBox<FileRow>
{
    public FileList(IWidgetContainer parent) : base(parent, "Files", [], activateItems: true)
    {
    }

    public event Action<FileRow>? OpenWithRequested;
    public event Action<FileRow>? RemoveRequested;
    public event Action? PasteRequested;

    public override bool ReservesKey(KeyCombo combo) =>
        combo == KeyCombo.Plain(Key.Delete) || combo == KeyCombo.WithShift(Key.Enter)
        || combo == KeyCombo.WithCtrl(Key.Char('v')) || base.ReservesKey(combo);

    protected override bool OnInput(in InputEvent input)
    {
        if (input.Kind == InputKind.Paste)
        {
            Post(() => PasteRequested?.Invoke());
            return true;
        }
        if (SelectedItem is { } row)
        {
            if (input.Kind == InputKind.SecondaryActivate)
            {
                Post(() => OpenWithRequested?.Invoke(row));
                return true;
            }
            if (input.Kind == InputKind.DeleteForward)
            {
                Post(() => RemoveRequested?.Invoke(row));
                return true;
            }
        }
        return base.OnInput(input);
    }
}

/// <summary>
/// An item, opened from the sort list. In tab order: what it is (its
/// concepts, commas between them, nothing parsed), its notes, when it
/// is (date, time, recurrence, duration, and reminders, in the Add
/// box's words and parsed the same way), its priority, and its files.
/// The user opened it on purpose, so there is no title and the first box
/// has no label of its own (the repository CLAUDE.md, section 6).
/// Escape, or Enter outside the notes and the files, closes it and
/// keeps what was changed; a When that does not parse, or an item left
/// with no text, is refused and the dialog stays. Opened to reschedule
/// (Ctrl+R), it starts in the When box with its date and time
/// selected, so typing "friday 3 pm" and Enter moves the item and
/// keeps its duration and reminders.
/// </summary>
internal static class ItemDialog
{
    private static readonly string[] Priorities = ["none", "low", "medium", "high"];

    public static void Push(SruiApp app, Shell shell, Session session, Item item, FileDialogs files,
        Action changed, bool reschedule = false)
    {
        var dialog = app.OpenDialog();
        // Opened to be read as often as edited: the cursor at the end,
        // nothing selected. A concept holding a comma is quoted, so it
        // comes back as one.
        var line = new EditBox(dialog, null, string.Join(", ", item.ContentTexts.Select(Quote)))
        {
            SelectAllOnFocus = false,
        };
        line.CursorPosition = line.Length;
        var notes = new EditBox(dialog, "Notes", item.Notes, multiline: true);
        var when = new EditBox(dialog, "When", session.When(item.Schedule)) { SelectAllOnFocus = false };
        var priority = new ListBox(dialog, "Priority", Priorities) { SelectedIndex = (int)item.Priority };
        var list = new FileList(dialog);
        list.Items = item.Files.Select(p => new FileRow(p)).ToList();
        var add = new Button(dialog, "Add file");
        var close = new Button(dialog, "Close");
        item.Touched = session.Now;

        void Save()
        {
            var content = Concepts.Split(line.Text).Select(c => c.Text).ToList();
            if (content.Count == 0)
            {
                app.Announce("An item needs some text");
                line.Focus();
                return;
            }
            var (schedule, problem) = session.ParseWhen(when.Text);
            if (schedule is null)
            {
                app.Announce(problem!);
                when.Focus();
                return;
            }
            item.Notes = notes.Text;
            item.Files = list.Items.Select(r => r.Path).ToList();
            session.Edit(item, content, schedule, (Priority)Math.Max(0, priority.SelectedIndex));
            changed();
            dialog.Close();
        }

        close.Activated += Save;
        app.SetPrimary(close);
        app.SetCancel(close);

        void Attach(IEnumerable<string> paths)
        {
            var added = new List<FileRow>();
            foreach (var path in paths)
            {
                if (list.Items.Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var row = new FileRow(path);
                list.Add(row);
                added.Add(row);
            }
            item.Files = list.Items.Select(r => r.Path).ToList();
            session.Store.Update(item);
            if (added.Count == 0)
            {
                app.Announce("Already here");
                return;
            }
            list.SelectedIndex = list.Items.Count - 1;
            list.Focus();
        }

        list.Activated += () =>
        {
            if (list.SelectedItem is { } row && !shell.OpenPath(row.Path))
                app.Announce($"Could not open {row.Value}");
        };
        list.OpenWithRequested += row => OpenWithDialog.Push(app, shell, row.Path, isDirectory: false);
        list.PasteRequested += () =>
        {
            if (FileClipboard.Shared.IsEmpty)
                app.Announce("No files to paste");
            else
                Attach(FileClipboard.Shared.Paths);
        };
        list.RemoveRequested += row =>
        {
            list.RemoveAt(list.Items.ToList().IndexOf(row));
            item.Files = list.Items.Select(r => r.Path).ToList();
            session.Store.Update(item);
        };
        add.Activated += () => files.PushOpenFile(StartFolder(item), picked =>
        {
            if (picked is not null)
                Attach([picked]);
        });

        if (reschedule)
        {
            when.Focus();
            // The When box leads with the date, time, and recurrence.
            var date = Reading.Metadata(item.Schedule, Priority.None, session.Now).Length;
            when.Selection = (0, date > 0 ? date : when.Length);
        }
        else
            line.Focus();
        dialog.AnnounceOpened();
    }

    private static string Quote(string concept) => concept.Contains(',') ? $"\"{concept}\"" : concept;

    private static string StartFolder(Item item) =>
        item.Files.Count > 0 && System.IO.Path.GetDirectoryName(item.Files[^1]) is { Length: > 0 } folder
            ? folder
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
}
