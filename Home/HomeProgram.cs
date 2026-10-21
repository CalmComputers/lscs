using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

[assembly: ProgramAssembly(typeof(Lightspeed.Home.HomeEntry))]

namespace Lightspeed.Home;

/// <summary>
/// Home - the shell root: the launcher and task switcher. It is never
/// listed (it is where listing happens) and never closes. The search
/// hub fronts everything (programs, recent and frequent paths, taught
/// picks - the filesystem when the index arrives); picking a result
/// teaches the query so the same ask surfaces it first next time. The
/// programs and tasks lists behind it are the browsable fallbacks.
/// </summary>
public sealed class HomeEntry : IProgramEntry
{
    /// <inheritdoc/>
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[] { HomeProgram.Create(services.Index) };
}

public static partial class HomeProgram
{
    /// <summary>Home's registration. The index feeds filesystem search
    /// and readiness announcements; without one, the hub searches
    /// programs and history only.</summary>
    public static ProgramDefinition Create(FileIndexService? index = null) => Definition(
        index,
        index is null
            ? Array.Empty<IStreamingSearchProvider>()
            : new IStreamingSearchProvider[] { new FilesystemSearchProvider(index) });

    /// <summary>The test seam: arbitrary streaming sources.</summary>
    internal static ProgramDefinition CreateWithStreaming(
        IReadOnlyList<IStreamingSearchProvider> streaming) => Definition(null, streaming);

    private static ProgramDefinition Definition(
        FileIndexService? index, IReadOnlyList<IStreamingSearchProvider> streaming) => new()
    {
        Name = "Home",
        UserVisible = false,
        Closable = false,
        SingleInstance = true,
        Build = context => Build(context, index, streaming),
    };

    private static void Build(
        ProgramContext context,
        FileIndexService? index,
        IReadOnlyList<IStreamingSearchProvider> streaming)
    {
        var shell = context.Shell;
        var app = context.App;

        // The session is built from the registry, so it is rebuilt
        // when the registry changes (RefreshPrograms, below): a
        // provider from a reloaded program's old assembly must not
        // outlive it.
        SearchSession BuildSession()
        {
            // Provider order is dedup precedence (the first claimant of
            // a key owns it): the SearchPrecedence ladder, highest
            // first, stable within a rung.
            var ranked = new List<(int Precedence, ISearchProvider Provider)>
            {
                (SearchPrecedence.Learned, new LearnedProvider(
                    shell.Learned, shell.Definitions, startMenu: shell.StartMenu)),
                (SearchPrecedence.Programs, new ProgramProvider(shell.Definitions, shell.Recency)),
                (SearchPrecedence.Programs, new StartMenuProvider(shell.StartMenu, shell.Recency)),
                (SearchPrecedence.Recents, new RecentProvider(shell.Recency)),
                (SearchPrecedence.Recents, new FrequentProvider(shell.Recency)),
            };
            foreach (var definition in shell.Definitions)
                foreach (var contributed in definition.Capabilities
                    .OfType<Capability.ContributesSearch>())
                    ranked.Add((contributed.Precedence, contributed.Factory(shell)));
            var providers = ranked
                .OrderByDescending(entry => entry.Precedence)
                .Select(entry => entry.Provider)
                .ToList();

            var streamers = new List<IStreamingSearchProvider>(streaming);
            foreach (var definition in shell.Definitions)
                foreach (var contributed in definition.Capabilities
                    .OfType<Capability.ContributesStreamingSearch>())
                    streamers.Add(contributed.Factory(shell));
            var built = new SearchSession(providers, streamers);
            built.Warning += app.Announce;
            return built;
        }

        var hub = new SearchList(app, "Search", BuildSession());
        hub.AddShortcut(KeyCombo.WithAlt(Key.Char('s')));
        // Quick Search: from anywhere - another program, or with the
        // system-wide default, another window - to Home with an empty
        // search box under the cursor. Ctrl+Shift+H goes home where the
        // user left it; this one goes home to search. The jump is a
        // task switch through the shell, which is what brings the
        // window forward when the press came from outside it.
        context.AppCommands.Add(new Command
        {
            Name = "Quick Search",
            Category = "Navigation",
            Description = "Go home and search",
            Scope = CommandScope.Global,
            Binding = KeyCombo.CtrlShift(Key.Char('f')),
            SystemBinding = KeyCombo.WinAlt(Key.Space),
            Execute = () =>
            {
                hub.Reset();
                shell.Activate(context.Hosted, SwitchAnnouncement.FocusOnly);
                hub.Focus();
            },
        });
        // Cancels any stream still out, which is what lets a worker
        // release the instance. Home does not close in practice; it
        // closes clean all the same.
        context.Hosted.Closed += () => hub.Session.Dispose();
        hub.Activated += () =>
        {
            if (hub.SelectedResult is not { } result)
                return;
            if (result.Action is null)
            {
                app.Announce($"{result.Title} is unavailable");
                return;
            }
            shell.Learned.Learn(hub.Filter, result);
            // Enter that did something leaves a blank box for the next
            // search; one that was refused keeps the query for
            // correction. Focus loss (below) would cover the switches,
            // but not an activation that stays on Home: a download, the
            // install dialog, an external program that did not take
            // the window's focus.
            if (Dispatch(shell, result))
                hub.Reset();
        };
        // The hub also resets when focus truly leaves Home - an
        // in-shell switch backgrounds it, an external launch takes the
        // OS window's focus - so a pick in the Open With chooser comes
        // back to a blank box, while a canceled chooser keeps the query.
        app.FocusLost = hub.Reset;
        // Shift+Enter offers Open With - but only for path-backed
        // results (folders included, so folder-capable programs are
        // listed). A program has no such menu, and an unavailable pick
        // has no target; both say so rather than doing nothing.
        hub.OpenWithRequested += result =>
        {
            switch (result.Action)
            {
                case SearchAction.OpenPath(var path):
                    shell.OpenWithChooser?.Invoke(path, shell.IsDirectory(path));
                    break;
                case null:
                    app.Announce($"{result.Title} is unavailable");
                    break;
                default:
                    app.Announce("Programs do not have an Open With menu");
                    break;
            }
        };

        var programs = new ListBox<ProgramItem>(
            app, "Programs", Array.Empty<ProgramItem>(), activateItems: true);
        programs.AddShortcut(KeyCombo.WithAlt(Key.Char('p')));
        // Polled like the task list: the registry changes when a
        // program is dropped, and a list still naming it would keep
        // its definition - and so its assembly - alive. A program
        // that is still there under the same name keeps its item,
        // pointed at the new definition: an update installing while
        // the user is in this list changes nothing they can hear.
        List<ProgramItem> ProgramItems()
        {
            var kept = new Dictionary<string, ProgramItem>(StringComparer.Ordinal);
            foreach (var item in programs.Items)
                kept[item.Definition.Name] = item;
            var items = new List<ProgramItem>();
            foreach (var definition in shell.Definitions)
            {
                if (!definition.UserVisible)
                    continue;
                if (kept.TryGetValue(definition.Name, out var item))
                    item.Definition = definition;
                else
                    item = new ProgramItem(definition);
                items.Add(item);
            }
            return items;
        }
        programs.Items = ProgramItems();
        var seenDefinitions = shell.DefinitionsVersion;
        void RefreshPrograms()
        {
            if (seenDefinitions == shell.DefinitionsVersion)
                return;
            seenDefinitions = shell.DefinitionsVersion;
            // The list finds its selected item again by identity, so a
            // kept item keeps the cursor wherever it moved to.
            programs.Items = ProgramItems();
            hub.ReplaceSession(BuildSession());
        }
        programs.Activated += () =>
        {
            if (programs.SelectedItem is { } item
                && shell.Spawn(item.Definition.Name, announcement: SwitchAnnouncement.FocusOnly)
                    is not null)
                shell.Recency.TouchLaunch(SearchKeys.ForProgram(item.Definition.Name));
        };

        var tasks = new ListBox<TaskItem>(
            app, "Tasks", Array.Empty<TaskItem>(), activateItems: true);
        tasks.AddShortcut(KeyCombo.WithAlt(Key.Char('t')));
        tasks.Activated += () =>
        {
            if (tasks.SelectedItem is { } item && !item.Hosted.IsClosed)
                shell.Activate(item.Hosted, SwitchAnnouncement.FocusOnly);
        };

        // Names are read live as each item's line, so only membership
        // changes need a refresh - read off the host's version rather
        // than subscribed to: the host outlives every instance, and a
        // handler left in it would keep this one alive (section 4.7).
        // Polled on the pulse below for closes that happen while Home
        // is in front, and on activation so a switch back to Home
        // never shows a list the pulse has not caught up with yet.
        var seenApps = -1L;
        void RefreshTasks()
        {
            if (seenApps == shell.Host.AppsVersion)
                return;
            seenApps = shell.Host.AppsVersion;
            tasks.Items = shell.Host.Apps
                .Where(hosted => !ReferenceEquals(hosted, context.Hosted))
                .Select(hosted => new TaskItem(hosted))
                .ToList();
        }
        RefreshTasks();
        context.Hosted.Activated += RefreshTasks;

        // The pulse: drain index announcements, keep the task list
        // current, and while a search is streaming, feed arrived
        // batches to the hub.
        var ticker = app.StartTicker(100);
        ticker.Tick += () =>
        {
            if (index is not null)
                foreach (var message in index.DrainAnnouncements())
                    app.Announce(message);
            RefreshTasks();
            RefreshPrograms();
            if (hub.Searching)
                hub.PollAndRefresh();
        };
    }

    /// <summary>Run the result's action; true when it did something,
    /// false when it was refused and the refusal announced. Starting a
    /// program by name is a launch, and counts towards where it ranks
    /// (<see cref="RecencyService.TouchLaunch"/>); a spawn that carries
    /// an argument - a playlist, an article - is that thing's, not the
    /// program's.</summary>
    private static bool Dispatch(Shell shell, SearchResult result)
    {
        switch (result.Action)
        {
            case SearchAction.LaunchApp(var appId):
                if (shell.Opener.LaunchStartMenuApp(appId))
                {
                    shell.Recency.TouchLaunch(SearchKeys.ForApp(appId));
                    return true;
                }
                shell.Announce($"Could not start {result.Title}");
                return false;
            case SearchAction.Spawn(var program, var argument):
                if (shell.Spawn(program, argument, SwitchAnnouncement.FocusOnly) is null)
                    return false;
                if (argument is null)
                    shell.Recency.TouchLaunch(SearchKeys.ForProgram(program));
                return true;
            case SearchAction.OpenPath(var path):
                return shell.OpenPath(path);
            case SearchAction.Install(var program):
                if (shell.InstallRequested is { } install)
                {
                    install(program);
                    return true;
                }
                shell.Announce("Installing is unavailable");
                return false;
            default:
                return false;
        }
    }

    private sealed partial class ProgramItem : Element
    {
        public ProgramDefinition Definition { get; set; }

        public ProgramItem(ProgramDefinition definition) => Definition = definition;

        [Field]
        public string Value => Definition.Tagline is { } tagline
            ? $"{Definition.Name} ({tagline})"
            : Definition.Name;
    }

    private sealed partial class TaskItem : Element
    {
        public HostedApp Hosted { get; }

        public TaskItem(HostedApp hosted) => Hosted = hosted;

        [Field] public string Value => Hosted.Name;
    }
}
