using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

[assembly: ProgramAssembly(typeof(Lightspeed.Home.HomeEntry))]

namespace Lightspeed.Home;

/// <summary>
/// Home — the shell root: the launcher and task switcher. It is never
/// listed (it is where listing happens) and never closes. The search
/// hub fronts everything (programs, recent and frequent paths, taught
/// picks — the filesystem when the index arrives); picking a result
/// teaches the query so the same ask surfaces it first next time. The
/// programs and tasks lists behind it are the browsable fallbacks.
/// </summary>
public sealed class HomeEntry : IProgramEntry
{
    /// <inheritdoc/>
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[] { HomeProgram.Create(services.Index) };
}

public static class HomeProgram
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

        // Provider order is dedup precedence (the first claimant of a
        // key owns it): the SearchPrecedence ladder, highest first,
        // stable within a rung.
        var ranked = new List<(int Precedence, ISearchProvider Provider)>
        {
            (SearchPrecedence.Learned, new LearnedProvider(shell.Learned, shell.Definitions)),
            (SearchPrecedence.Programs, new ProgramProvider(shell.Definitions)),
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
        var session = new SearchSession(providers, streamers);
        session.Warning += app.Announce;
        var hub = new SearchList(app, "Search", session);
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
            Dispatch(shell, result.Action);
        };
        // The hub resets when focus truly leaves Home — an in-shell
        // switch backgrounds it, an external launch takes the OS
        // window's focus — so a successful activation (Enter, or a
        // pick in the Open With chooser) comes back to a blank box,
        // while one that opened nothing (an activation that failed, a
        // canceled chooser) keeps the query for correction.
        app.FocusLost = hub.Reset;
        // Shift+Enter offers Open With — but only for path-backed
        // results (folders included, so folder-capable programs are
        // listed). A program has no such menu, and an unavailable pick
        // has no target; both say so rather than doing nothing.
        hub.OpenWithRequested += result =>
        {
            switch (result.Action)
            {
                case SearchAction.OpenPath(var path):
                    shell.OpenWithChooser?.Invoke(path, Directory.Exists(path));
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
            app, "Programs",
            shell.Definitions
                .Where(definition => definition.UserVisible)
                .Select(definition => new ProgramItem(definition))
                .ToList(),
            activateItems: true);
        programs.Activated += () =>
        {
            if (programs.SelectedItem is { } item)
                shell.Spawn(item.Definition.Name, announcement: SwitchAnnouncement.FocusOnly);
        };

        var tasks = new ListBox<TaskItem>(
            app, "Tasks", Array.Empty<TaskItem>(), activateItems: true);
        tasks.Activated += () =>
        {
            if (tasks.SelectedItem is { } item && !item.Hosted.IsClosed)
                shell.Host.Activate(item.Hosted, SwitchAnnouncement.FocusOnly);
        };

        // Names render live through IListItem.Text, so only membership
        // changes need a refresh.
        void RefreshTasks() => tasks.Items = shell.Host.Apps
            .Where(hosted => !ReferenceEquals(hosted, context.Hosted))
            .Select(hosted => new TaskItem(hosted))
            .ToList();
        shell.Host.AppsChanged += RefreshTasks;
        RefreshTasks();
        // The host outlives every instance, so its subscribers keep
        // whatever they close over alive. Home never closes, but this
        // is the tree's one example of subscribing to something
        // process-lifetime, and an example is what gets copied.
        context.Hosted.Closed += () => shell.Host.AppsChanged -= RefreshTasks;

        // The pulse: drain index announcements, and while a search is
        // streaming, feed arrived batches to the hub.
        var ticker = app.StartTicker(100);
        ticker.Tick += () =>
        {
            if (index is not null)
                foreach (var message in index.DrainAnnouncements())
                    app.Announce(message);
            if (hub.Searching)
                hub.PollAndRefresh();
        };
    }

    private static void Dispatch(Shell shell, SearchAction action)
    {
        switch (action)
        {
            case SearchAction.Spawn(var program, var argument):
                shell.Spawn(program, argument, SwitchAnnouncement.FocusOnly);
                break;
            case SearchAction.OpenPath(var path):
                shell.OpenPath(path);
                break;
        }
    }

    private sealed class ProgramItem : IListItem
    {
        public ProgramDefinition Definition { get; }

        public ProgramItem(ProgramDefinition definition) => Definition = definition;

        public string Text => Definition.Tagline is { } tagline
            ? $"{Definition.Name} ({tagline})"
            : Definition.Name;
    }

    private sealed class TaskItem : IListItem
    {
        public HostedApp Hosted { get; }

        public TaskItem(HostedApp hosted) => Hosted = hosted;

        public string Text => Hosted.Name;
    }
}
