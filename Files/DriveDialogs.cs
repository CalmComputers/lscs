using Lightspeed.Core;
using Srui;

namespace Lightspeed.Files;

/// <summary>
/// Adding, editing, and removing remote drives (the repository
/// CLAUDE.md, section 5.6). The add flow is two dialogs: the backend
/// type, chosen from rclone's provider list, then a form generated
/// from that backend's options with the rows every drive has - name,
/// dialog budget, timeout. Results arrive through callbacks; Escape
/// means nothing changed.
/// </summary>
public static class DriveDialogs
{
    /// <summary>Add a remote. When rclone is missing, offers to fetch
    /// it first. <paramref name="onAdded"/> runs with the new drive
    /// before the dialogs close, so the picker can list it.</summary>
    public static void PushAdd(SruiApp app, Drives drives, Action<IDrive> onAdded)
    {
        if (drives.Rclone is not { } rclone)
        {
            app.ShowMessage("Remote drives need rclone, which this build does not configure.");
            return;
        }
        if (!rclone.IsAvailable)
        {
            app.Confirm("Remote drives need rclone, a free program of about thirty megabytes. Download it now?",
                onYes: () => drives.For(app).Background("Downloading rclone",
                    (progress, token) =>
                    {
                        rclone.Download(progress, token);
                        return true;
                    },
                    outcome =>
                    {
                        if (outcome.Completed)
                            PushChooseType(app, drives, rclone, onAdded);
                    },
                    // Known to be long: the dialog opens at once, under
                    // the confirmation, so nothing beneath is re-read.
                    dialogAfterMs: 0));
            return;
        }
        PushChooseType(app, drives, rclone, onAdded);
    }

    private static void PushChooseType(SruiApp app, Drives drives, RcloneHost rclone, Action<IDrive> onAdded)
    {
        IReadOnlyList<RcloneProvider> providers;
        try
        {
            providers = rclone.Providers()
                .Where(p => p.Name is not ("local" or "alias" or "combine" or "compress" or "crypt"
                    or "chunker" or "hasher" or "union" or "memory"))
                .OrderBy(p => p.Description, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (DriveException e)
        {
            app.ShowMessage(e.Message);
            return;
        }
        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Kind of drive");
        var list = new ListBox(dialog, "",
            providers.Select(p => $"{p.Description}, {p.Name}").ToList());
        var next = new Button(dialog, "Next");
        next.Activated += () =>
        {
            var provider = providers[list.SelectedIndex];
            PushForm(app, drives, provider, drive =>
            {
                onAdded(drive);
                dialog.Close();
            });
        };
        app.SetPrimary(next);
        list.Focus();
        dialog.AnnounceOpened();
    }

    /// <summary>The generated form: name, the backend's non-advanced
    /// options in rclone's order, then the dialog budget and the
    /// timeout. Create tries a listing of the new drive's root before
    /// reporting, so a wrong host or password is heard here and not
    /// on the first browse.</summary>
    private static void PushForm(SruiApp app, Drives drives, RcloneProvider provider, Action<IDrive> onAdded)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, $"New {provider.Description} drive");
        var name = new EditBox(dialog, "Name")
        {
            Description = "Two or more letters; what the drive is called before the colon.",
        };
        var fields = new List<(RcloneOption Option, Widget Widget)>();
        foreach (var option in provider.Options)
        {
            if (option.Advanced)
                continue;
            Widget widget;
            if (option.Type == "bool")
            {
                widget = new CheckBox(dialog, option.Title,
                    string.Equals(option.Default, "true", StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                widget = new EditBox(dialog, option.Title)
                {
                    Text = option.Default,
                    Password = option.IsPassword,
                };
            }
            widget.Description = Describe(option);
            fields.Add((option, widget));
        }
        var budget = new EditBox(dialog, "Show a progress dialog after, milliseconds") { Text = "750" };
        var timeout = new EditBox(dialog, "Give up on a listing after, milliseconds") { Text = "10000" };
        var create = new Button(dialog, "Create");
        create.Activated += () =>
        {
            var trimmed = name.Text.Trim();
            if (trimmed.Length < 2)
            {
                app.Announce("The name needs two or more characters");
                name.Focus();
                return;
            }
            var parameters = new Dictionary<string, string>();
            foreach (var (option, widget) in fields)
            {
                var value = widget switch
                {
                    CheckBox box => box.Checked ? "true" : "false",
                    EditBox box => box.Text.Trim(),
                    _ => "",
                };
                if (option.Required && value.Length == 0)
                {
                    app.Announce($"{option.Title} is required");
                    widget.Focus();
                    return;
                }
                if (value.Length > 0 && value != option.Default)
                    parameters[option.Name] = value;
            }
            if (!int.TryParse(budget.Text.Trim(), out var budgetMs) || budgetMs < 0)
            {
                app.Announce("The progress dialog delay is not a number");
                budget.Focus();
                return;
            }
            if (!int.TryParse(timeout.Text.Trim(), out var timeoutMs) || timeoutMs < 100)
            {
                app.Announce("The timeout is not a number of at least 100");
                timeout.Focus();
                return;
            }
            var row = new RemoteDriveSettings
            {
                Name = trimmed,
                Provider = provider.Name,
                DialogAfterMs = budgetMs,
                TimeoutMs = timeoutMs,
            };
            IDrive drive;
            try
            {
                drive = drives.AddRclone(row, parameters);
            }
            catch (DriveException e)
            {
                app.Announce(e.Message);
                return;
            }
            // The first listing is the test of the details. A refusal
            // keeps the drive, so the user can inspect and remove it,
            // and says why.
            try
            {
                drives.List(drive.Root);
                app.Announce($"Added {trimmed}");
            }
            catch (DriveException e)
            {
                app.Announce($"Added {trimmed}, but it could not be listed: {e.Message}");
            }
            onAdded(drive);
            dialog.Close();
        };
        app.SetPrimary(create);
        name.Focus();
        dialog.AnnounceOpened();
    }

    /// <summary>The option's help past its title line, one paragraph,
    /// with its suggested values if any.</summary>
    private static string Describe(RcloneOption option)
    {
        var lines = option.Help.Split('\n').Select(l => l.Trim()).ToList();
        var body = string.Join(" ", lines.Skip(1).Where(l => l.Length > 0)).Trim();
        if (option.Examples.Count > 0)
        {
            var examples = string.Join("; ", option.Examples.Select(e =>
                e.Help.Length > 0 ? $"{e.Value}, {e.Help.TrimEnd('.')}" : e.Value));
            body = body.Length > 0 ? $"{body} For example: {examples}." : $"For example: {examples}.";
        }
        return body;
    }

    /// <summary>Change a remote's budget and timeout. The backend's
    /// own details cannot be re-read (passwords are obscured), so
    /// changing those is remove and add.</summary>
    public static void PushEdit(SruiApp app, Drives drives, IDrive drive)
    {
        if (drives.SettingsOf(drive.Name) is not { } row)
        {
            app.Announce($"{drive.Name} is not a remote drive");
            return;
        }
        var dialog = app.OpenDialog();
        _ = new Label(dialog, drive.Label);
        var budget = new EditBox(dialog, "Show a progress dialog after, milliseconds") { Text = row.DialogAfterMs.ToString() };
        var timeout = new EditBox(dialog, "Give up on a listing after, milliseconds") { Text = row.TimeoutMs.ToString() };
        var save = new Button(dialog, "Save");
        var login = new Button(dialog, "Change server or login details");
        login.AddShortcut(KeyCombo.WithAlt(Key.Char('c')), ShortcutAction.Activate);
        login.Activated += () => PushLoginForm(app, drives, drive, row);
        save.Activated += () =>
        {
            if (!int.TryParse(budget.Text.Trim(), out var budgetMs) || budgetMs < 0)
            {
                app.Announce("The progress dialog delay is not a number");
                budget.Focus();
                return;
            }
            if (!int.TryParse(timeout.Text.Trim(), out var timeoutMs) || timeoutMs < 100)
            {
                app.Announce("The timeout is not a number of at least 100");
                timeout.Focus();
                return;
            }
            row.DialogAfterMs = budgetMs;
            row.TimeoutMs = timeoutMs;
            app.Announce("Saved");
            dialog.Close();
        };
        app.SetPrimary(save);
        budget.Focus();
        dialog.AnnounceOpened();
    }

    /// <summary>The backend's own fields again, for a drive that
    /// exists: prefilled from rclone's config except the passwords,
    /// which rclone holds obscured and never shows back - a blank
    /// password keeps the current one. Update sends only what changed,
    /// then lists the root, so a wrong new password is heard here.</summary>
    private static void PushLoginForm(SruiApp app, Drives drives, IDrive drive, RemoteDriveSettings row)
    {
        if (drives.Rclone is not { } rclone)
        {
            app.Announce("rclone is not configured");
            return;
        }
        RcloneProvider? provider;
        IReadOnlyDictionary<string, string> current;
        try
        {
            provider = rclone.Providers().FirstOrDefault(p => p.Name == row.Provider);
            current = rclone.GetRemote(drive.Name);
        }
        catch (DriveException e)
        {
            app.Announce(e.Message);
            return;
        }
        if (provider is null)
        {
            app.Announce($"rclone no longer knows the kind {row.Provider}");
            return;
        }
        var dialog = app.OpenDialog();
        _ = new Label(dialog, $"{drive.Label} details");
        var fields = new List<(RcloneOption Option, Widget Widget, string Was)>();
        foreach (var option in provider.Options)
        {
            if (option.Advanced)
                continue;
            var was = option.IsPassword ? "" : current.GetValueOrDefault(option.Name, option.Default);
            Widget widget;
            if (option.Type == "bool")
            {
                widget = new CheckBox(dialog, option.Title,
                    string.Equals(was, "true", StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                widget = new EditBox(dialog, option.Title)
                {
                    Text = was,
                    Password = option.IsPassword,
                };
            }
            widget.Description = option.IsPassword
                ? "Leave blank to keep the current one. " + Describe(option)
                : Describe(option);
            fields.Add((option, widget, was));
        }
        var update = new Button(dialog, "Update");
        update.Activated += () =>
        {
            var changed = new Dictionary<string, string>();
            foreach (var (option, widget, was) in fields)
            {
                var value = widget switch
                {
                    CheckBox box => box.Checked ? "true" : "false",
                    EditBox box => box.Text.Trim(),
                    _ => "",
                };
                if (option.IsPassword)
                {
                    if (value.Length > 0)
                        changed[option.Name] = value;
                    continue;
                }
                if (option.Required && value.Length == 0)
                {
                    app.Announce($"{option.Title} is required");
                    widget.Focus();
                    return;
                }
                if (value != was)
                    changed[option.Name] = value;
            }
            if (changed.Count == 0)
            {
                app.Announce("Nothing changed");
                return;
            }
            try
            {
                rclone.UpdateRemote(drive.Name, changed);
            }
            catch (DriveException e)
            {
                app.Announce(e.Message);
                return;
            }
            try
            {
                drives.List(drive.Root);
                app.Announce($"Updated {drive.Name}");
            }
            catch (DriveException e)
            {
                app.Announce($"Updated {drive.Name}, but it could not be listed: {e.Message}");
            }
            dialog.Close();
        };
        app.SetPrimary(update);
        if (fields.Count > 0)
            fields[0].Widget.Focus();
        dialog.AnnounceOpened();
    }

    /// <summary>Remove a remote after a confirmation. The files on the
    /// server are untouched.</summary>
    public static void PushRemove(SruiApp app, Drives drives, IDrive drive, Action onRemoved)
    {
        if (drive.IsLocal)
        {
            app.Announce("Local drives cannot be removed");
            return;
        }
        app.Confirm($"Remove {drive.Name}? The files on the server stay as they are.", onYes: () =>
        {
            if (drives.RemoveRemote(drive.Name))
            {
                app.Announce($"Removed {drive.Name}");
                onRemoved();
            }
        });
    }
}
