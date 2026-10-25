using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

namespace Lightspeed.Organizer;

/// <summary>A file attached to an item, read by its name; the full
/// path is its description.</summary>
public sealed partial class FileRow : Element
{
    public FileRow(string path) => Path = path;

    public string Path { get; }

    [Field] public string? Value => System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;
}

/// <summary>The item's files: Enter opens one as Explorer would,
/// Shift+Enter offers the programs to open it with, Delete takes it off
/// the item (the file itself is untouched).</summary>
public sealed class FileList : ListBox<FileRow>
{
    public FileList(IWidgetContainer parent) : base(parent, "Files", [], activateItems: true)
    {
    }

    public event Action<FileRow>? OpenWithRequested;
    public event Action<FileRow>? RemoveRequested;

    public override bool ReservesKey(KeyCombo combo) =>
        combo == KeyCombo.Plain(Key.Delete) || combo == KeyCombo.WithShift(Key.Enter) || base.ReservesKey(combo);

    protected override bool OnInput(in InputEvent input)
    {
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
/// An item, opened from the sort list: its line, editable and parsed
/// again as the Add box would (so "tomorrow" can become "friday"), its
/// notes, and its files. The user opened it on purpose, so there is no
/// title and the line has no label of its own (the repository
/// CLAUDE.md, section 6). Escape closes it and keeps what was changed;
/// a line that is only metadata is refused and the dialog stays.
/// </summary>
internal static class ItemDialog
{
    public static void Push(SruiApp app, Shell shell, Session session, Item item, FileDialogs files,
        Action changed)
    {
        var dialog = app.OpenDialog();
        // Opened to be read as often as edited: the cursor at the end,
        // nothing selected.
        var line = new EditBox(dialog, null, Reading.Line(item.ContentTexts, item.Schedule, item.Priority, session.Now))
        {
            SelectAllOnFocus = false,
        };
        line.CursorPosition = line.Length;
        var notes = new EditBox(dialog, "Notes", item.Notes, multiline: true);
        var list = new FileList(dialog);
        list.Items = item.Files.Select(p => new FileRow(p)).ToList();
        var add = new Button(dialog, "Add file");
        var close = new Button(dialog, "Close");
        var originalLine = line.Text;
        item.Touched = session.Now;

        void Save()
        {
            if (line.Text != originalLine && session.Edit(item, line.Text) is { } problem)
            {
                app.Announce(problem);
                return;
            }
            item.Notes = notes.Text;
            item.Files = list.Items.Select(r => r.Path).ToList();
            session.Store.Update(item);
            changed();
            dialog.Close();
        }

        close.Activated += Save;
        app.SetCancel(close);

        list.Activated += () =>
        {
            if (list.SelectedItem is { } row && !shell.OpenPath(row.Path))
                app.Announce($"Could not open {row.Value}");
        };
        list.OpenWithRequested += row => OpenWithDialog.Push(app, shell, row.Path, isDirectory: false);
        list.RemoveRequested += row =>
        {
            list.RemoveAt(list.Items.ToList().IndexOf(row));
            item.Files = list.Items.Select(r => r.Path).ToList();
            session.Store.Update(item);
            app.Announce($"Removed {row.Value}");
        };
        add.Activated += () => files.PushOpenFile(StartFolder(item), picked =>
        {
            if (picked is null)
                return;
            if (item.Files.Contains(picked, StringComparer.OrdinalIgnoreCase))
            {
                app.Announce($"{System.IO.Path.GetFileName(picked)} is already here");
                return;
            }
            list.Add(new FileRow(picked));
            list.SelectedIndex = list.Items.Count - 1;
            item.Files = list.Items.Select(r => r.Path).ToList();
            session.Store.Update(item);
            list.Focus();
        });

        line.Focus();
        dialog.AnnounceOpened();
    }

    private static string StartFolder(Item item) =>
        item.Files.Count > 0 && System.IO.Path.GetDirectoryName(item.Files[^1]) is { Length: > 0 } folder
            ? folder
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
}
