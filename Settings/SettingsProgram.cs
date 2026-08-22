using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

[assembly: ProgramAssembly(typeof(Lightspeed.Settings.SettingsEntry))]

namespace Lightspeed.Settings;

/// <summary>
/// Settings — one searchable list over every program's declared
/// configuration (see <see cref="Capability.DeclaresSettings"/>), the
/// way an editor's unified settings page works: type to filter across
/// names, descriptions, and keywords, activate to edit. Editors open
/// as dialogs, so Escape always walks back out. Toggles flip in place.
/// The indexing log rides along as a page item — not a setting, but
/// findable the same way.
/// </summary>
public sealed class SettingsEntry : IProgramEntry
{
    /// <inheritdoc/>
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[]
        {
            SettingsProgram.Create(
                services.Subscriptions, services.IndexLog, services.Programs,
                services.ProgramsRoot, services.Trust),
        };
}

public static class SettingsProgram
{
    /// <summary>Settings declares no document of its own: every entry
    /// on its screen edits someone else's — the index's folder list,
    /// the shell's audio settings, other programs' declarations —
    /// which is the whole job. Its own two descriptors cover the
    /// shell-owned documents no program declares.</summary>
    public static ProgramDefinition Create(
        IndexSubscriptions subscriptions, IndexLog log, ProgramReport? programs = null,
        string? programsRoot = null, PackageTrust? trust = null) => new()
    {
        Name = "Settings",
        SingleInstance = true,
        Capabilities = new Capability[]
        {
            new Capability.DeclaresSettings(shell => new SettingDescriptor[]
            {
                IndexedFolders(subscriptions),
                BufferSize(shell),
            }),
            // A package activated anywhere — Explorer, Home's search —
            // arrives here as the launch argument, or as a message when
            // Settings is already open.
            new Capability.OpensFiles(ProgramPackage.Extension.TrimStart('.')),
        },
        Build = context => Build(
            context,
            new FileDialogs(context.App, subscriptions.Index, context.Shell.Bindings),
            log,
            programs ?? new ProgramReport(),
            programsRoot ?? ProgramPackage.DefaultRoot,
            trust ?? PackageTrust.Default),
    };

    /// <summary>The indexed-folder list: what filesystem search
    /// covers. Add queues a walk (its outcome speaks through the
    /// index's announcements); Remove honors coverage — an entry
    /// inside a broader one is list-only either way. Pump reaps
    /// refused adds while the editor is open to see it happen.</summary>
    private static SettingDescriptor IndexedFolders(IndexSubscriptions subscriptions) =>
        new SettingDescriptor.PathList(
            "Indexed folders",
            "The folders filesystem search covers.",
            Get: () => subscriptions.Folders,
            Add: path => subscriptions.Add(path) switch
            {
                SubscriptionChange.Added => (true, $"Added {path}"),
                SubscriptionChange.AlreadyListed => (false, "Already listed"),
                _ => (false, "Not a valid folder path"),
            },
            Remove: path => subscriptions.Remove(path) switch
            {
                SubscriptionChange.Removed => $"Removed {path}",
                _ => $"{path} is not listed",
            },
            Poll: subscriptions.Pump)
        {
            Keywords = new[] { "index", "search", "folders" },
        };

    /// <summary>The buffer sizes offered, matching what devices
    /// typically grant.</summary>
    private static readonly uint[] Periods = { 8, 16, 32, 64, 128, 256, 512, 1024 };

    /// <summary>The shared device's buffer size. The audio service
    /// applies it live — the device rebuilds in place with every open
    /// sound surviving — and persists it in the shell's audio
    /// document; Settings only names the offered sizes. Options render
    /// at editor open, because the millisecond labels need the live
    /// sample rate and the listing must not touch the device.</summary>
    private static SettingDescriptor BufferSize(Shell shell) =>
        new SettingDescriptor.Choice(
            "Buffer size",
            "The audio device's period. Smaller answers faster; larger resists dropouts.",
            Options: () =>
            {
                var rate = shell.Audio.SampleRate;
                return Periods
                    .Select(p => $"{p} frames, {p * 1000.0 / rate:0.#} milliseconds")
                    .ToList();
            },
            Get: () =>
            {
                var index = Array.IndexOf(Periods, shell.Audio.PeriodFrames);
                return index >= 0
                    ? index
                    : Array.IndexOf(Periods, AudioSettings.DefaultPeriodFrames);
            },
            Set: index =>
            {
                var requested = Periods[index];
                shell.Audio.PeriodFrames = requested;
                var granted = shell.Audio.GrantedPeriodFrames;
                return granted != requested ? $"Device granted {granted} frames." : null;
            })
        {
            Keywords = new[] { "audio", "latency", "period" },
        };

    /// <summary>One line of the screen: a descriptor, or a plain page
    /// (the log). Value-bearing kinds render their current value in
    /// the line, read live, so the list is the answer to "what is it
    /// set to" without opening anything.</summary>
    private sealed class ScreenItem : IListItem
    {
        private readonly SettingDescriptor? _descriptor;
        private readonly string _name;
        private readonly string _description;

        public Action Open { get; }

        public ScreenItem(SettingDescriptor descriptor, Action open)
        {
            _descriptor = descriptor;
            _name = descriptor.Name;
            _description = descriptor.Description;
            Open = open;
        }

        public ScreenItem(string name, string description, Action open)
        {
            _name = name;
            _description = description;
            Open = open;
        }

        public string Text => _descriptor switch
        {
            SettingDescriptor.Toggle t => $"{_name}: {(t.Get() ? "on" : "off")}",
            SettingDescriptor.WholeNumber n => $"{_name}: {n.Get()}",
            SettingDescriptor.Text t when t.Get() is { Length: > 0 } value =>
                $"{_name}: {value}",
            SettingDescriptor.PathList p => $"{_name}: {p.Get().Count}",
            _ => _name,
        };

        public int? FilterScore(string query) =>
            _descriptor?.MatchScore(query)
                ?? ((IListItem)new ListItem($"{_name} {_description}")).FilterScore(query);
    }

    /// <summary>The screen's list: a filter list whose Enter opens the
    /// selection — the same claim <c>SearchList</c> makes, which the
    /// base deliberately does not.</summary>
    private sealed class SettingsList : FilterListBox<ScreenItem>
    {
        public SettingsList(IWidgetContainer parent, IReadOnlyList<ScreenItem> items)
            : base(parent, "Settings", items)
        {
        }

        protected override bool OnInput(in InputEvent input)
        {
            if (input.Kind == InputKind.Activate && SelectedItem is not null)
            {
                PostActivated();
                return true;
            }
            return base.OnInput(input);
        }
    }

    private static void Build(
        ProgramContext context, FileDialogs dialogs, IndexLog log, ProgramReport programs,
        string programsRoot, PackageTrust trust)
    {
        var app = context.App;
        var shell = context.Shell;

        // The descriptors are delegates into their programs, so the
        // screen is rebuilt from the registry whenever it changes —
        // a reloaded program's old descriptors must not be kept.
        List<ScreenItem> Items()
        {
            var items = new List<ScreenItem>();
            foreach (var definition in shell.Definitions)
                foreach (var declared in definition.Capabilities
                    .OfType<Capability.DeclaresSettings>())
                    foreach (var descriptor in declared.Factory(shell))
                        items.Add(new ScreenItem(
                            descriptor, () => Push(app, dialogs, descriptor)));
            items.Add(new ScreenItem(
                "Programs", "What is installed, and what did not load.",
                () => PushPrograms(app, programs)));
            items.Add(new ScreenItem(
                "Install a program", $"Pick an {ProgramPackage.Extension} package to install.",
                () => dialogs.PushOpenFile(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    path =>
                    {
                        if (path is not null)
                            PushInstall(app, path, programsRoot, programs, trust);
                    })));
            items.Add(new ScreenItem(
                "Indexing log", "What the index did and why.", () => PushLog(app, log)));
            return items;
        }

        var list = new SettingsList(app, Items());
        list.Activated += () => list.SelectedItem?.Open();
        var seenDefinitions = shell.DefinitionsVersion;
        app.StartTicker(200).Tick += () =>
        {
            if (seenDefinitions == shell.DefinitionsVersion)
                return;
            seenDefinitions = shell.DefinitionsVersion;
            list.Items = Items();
        };

        // A package routed here: at spawn as the argument, or while
        // already open as a message. The subscription is to the
        // instance's own hosted app, which dies with it.
        if (context.Argument is { } package)
            PushInstall(app, package, programsRoot, programs, trust);
        context.Hosted.MessageReceived += message =>
        {
            if (message is string path)
                PushInstall(app, path, programsRoot, programs, trust);
        };
    }

    /// <summary>The install flow: read the manifest, ask, extract, and
    /// hand the key to the reloader, which applies it now, defers it
    /// until the program is closed, or says why it did not load. The
    /// outcome is spoken. Without a reloader (tests), what is
    /// installed takes effect at the next launch, and the
    /// announcement says so.</summary>
    private static void PushInstall(
        SruiApp app, string packagePath, string programsRoot, ProgramReport programs,
        PackageTrust trust)
    {
        ProgramManifest manifest;
        try
        {
            manifest = ProgramPackage.ReadManifest(packagePath, trust);
        }
        catch (Exception e) when (e is InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            app.Announce($"Could not read {Path.GetFileName(packagePath)}: {e.Message}");
            return;
        }
        app.Confirm($"Install {manifest.Name} {manifest.Version}?", onYes: () =>
        {
            try
            {
                ProgramPackage.Install(packagePath, programsRoot, trust);
            }
            catch (Exception e) when (e is InvalidDataException or IOException
                or UnauthorizedAccessException)
            {
                app.Announce($"Could not install {manifest.Name}: {e.Message}");
                return;
            }
            if (programs.Reloader is not { } reloader)
            {
                app.Announce(
                    $"Installed {manifest.Name} {manifest.Version}. Restart Lightspeed to use it.");
                return;
            }
            var result = reloader.Reload(manifest.Key);
            app.Announce(result.Outcome switch
            {
                ReloadOutcome.Deferred =>
                    $"Installed {manifest.Name} {manifest.Version}; {result.Message}",
                ReloadOutcome.Refused =>
                    $"Installed {manifest.Name} {manifest.Version}, but {result.Message}",
                _ => result.Message,
            });
        });
    }

    /// <summary>The Programs page: every program the shell runs, with
    /// its version and where it came from, then every refusal with its
    /// reason — the on-demand reading of the launch dialog (section
    /// 4.5). Read live, so a page opened after a drop is current.</summary>
    private static void PushPrograms(SruiApp app, ProgramReport programs)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Programs");
        var lines = new List<string>();
        foreach (var record in programs.Programs)
            lines.Add(record.Source == ProgramSource.BuiltIn
                ? $"{record.Name}, built in"
                : $"{record.Name} {record.Version}, installed");
        foreach (var refusal in programs.Refused)
            lines.Add($"Did not load: {refusal}");
        if (lines.Count == 0)
            lines.Add("No programs");
        var list = new ListBox(dialog, "Programs", lines);
        list.Focus();
        dialog.AnnounceOpened();
    }

    /// <summary>Route one activated descriptor to its editor. Toggle
    /// is the exception: it flips here, in place, and the announcement
    /// is the new state.</summary>
    private static void Push(SruiApp app, FileDialogs dialogs, SettingDescriptor descriptor)
    {
        switch (descriptor)
        {
            case SettingDescriptor.Toggle toggle:
                var now = !toggle.Get();
                app.Announce(toggle.Set(now) ?? (now ? "On" : "Off"));
                break;
            case SettingDescriptor.Choice choice:
                PushChoice(app, choice);
                break;
            case SettingDescriptor.WholeNumber number:
                PushNumber(app, number);
                break;
            case SettingDescriptor.Text text:
                PushText(app, text);
                break;
            case SettingDescriptor.PathList paths:
                PushPathList(app, dialogs, paths);
                break;
        }
    }

    private static void PushChoice(SruiApp app, SettingDescriptor.Choice choice)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, choice.Name);
        var options = choice.Options();
        var box = new ListBox(dialog, choice.Name, options);
        var current = choice.Get();
        if (current >= 0 && current < options.Count)
            box.SelectedIndex = current;
        box.Changed += () =>
        {
            if (choice.Set(box.SelectedIndex) is { } outcome)
                app.Announce(outcome);
        };
        box.Focus();
        dialog.AnnounceOpened();
    }

    private static void PushNumber(SruiApp app, SettingDescriptor.WholeNumber number)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, number.Name);
        var slider = new Slider(
            dialog, number.Name, number.Get(), number.Min, number.Max);
        slider.Changed += () =>
        {
            if (number.Set(slider.Value) is { } outcome)
                app.Announce(outcome);
        };
        slider.Focus();
        dialog.AnnounceOpened();
    }

    private static void PushText(SruiApp app, SettingDescriptor.Text text)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, text.Name);
        var box = new EditBox(dialog, text.Name) { Text = text.Get() };
        var save = new Button(dialog, "Save");
        save.Activated += () =>
        {
            var outcome = text.Set(box.Text);
            dialog.Close();
            if (outcome is not null)
                app.Announce(outcome);
        };
        app.SetPrimary(save);
        box.Focus();
        dialog.AnnounceOpened();
    }

    private static void PushPathList(
        SruiApp app, FileDialogs dialogs, SettingDescriptor.PathList paths)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, paths.Name);
        var list = new ListBox(dialog, paths.Name, paths.Get());
        var add = new Button(dialog, "Add folder");
        var remove = new Button(dialog, "Remove folder");

        var shown = paths.Get();
        void Refresh()
        {
            var current = paths.Get();
            if (!current.SequenceEqual(shown))
            {
                shown = current;
                list.SetItems(current);
            }
        }
        // The ticker drives background settling (a refused add
        // un-listing itself); the verbs refresh directly.
        var ticker = app.StartTicker(200);
        ticker.Tick += () =>
        {
            paths.Poll?.Invoke();
            Refresh();
        };
        dialog.Closed += ticker.Stop;

        add.Activated += () => PushAddPath(app, dialogs, paths, Refresh);
        remove.Activated += () =>
        {
            if (list.SelectedItem is not { } selected)
            {
                app.Announce("Nothing to remove");
                return;
            }
            app.Announce(paths.Remove(selected.Text));
            Refresh();
        };

        list.Focus();
        dialog.AnnounceOpened();
    }

    private static void PushAddPath(
        SruiApp app, FileDialogs dialogs, SettingDescriptor.PathList paths, Action refresh)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, $"Add folder to {paths.Name}");
        var path = new EditBox(dialog, "Folder path");
        var browse = new Button(dialog, "Browse");
        var ok = new Button(dialog, "Add");

        browse.Activated += () => dialogs.PushPickFolder(
            StartDirectory(path.Text),
            chosen =>
            {
                if (chosen is not null)
                    path.Text = chosen;
            });

        ok.Activated += () =>
        {
            var (accepted, message) = paths.Add(path.Text);
            if (accepted)
            {
                dialog.Close();
                refresh();
            }
            app.Announce(message);
        };

        app.SetPrimary(ok);
        path.Focus();
        dialog.AnnounceOpened();
    }

    private static string StartDirectory(string typed)
    {
        if (typed.Length > 0 && Directory.Exists(typed))
            return typed;
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return documents.Length > 0 && Directory.Exists(documents) ? documents : @"C:\";
    }

    /// <summary>The indexing log, newest first — a read-only snapshot
    /// of the log file at open.</summary>
    private static void PushLog(SruiApp app, IndexLog log)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Indexing log");
        var lines = log.Read();
        var list = new ListBox(
            dialog, "Log",
            lines.Count > 0 ? lines : new[] { "The log is empty" });
        list.Focus();
        dialog.AnnounceOpened();
    }
}
