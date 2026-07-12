using Lightspeed.Core;
using Srui;

namespace Lightspeed.Home;

/// <summary>
/// Home — the shell root: the launcher and task switcher. It is never
/// listed (it is where listing happens) and never closes. The search
/// hub joins it when the search engine exists; until then it is the
/// programs list and the live task list.
/// </summary>
public static class HomeProgram
{
    public static ProgramDefinition Definition { get; } = new()
    {
        Name = "Home",
        UserVisible = false,
        Closable = false,
        SingleInstance = true,
        Build = Build,
    };

    private static void Build(ProgramContext context)
    {
        var shell = context.Shell;
        var app = context.App;

        var programs = new ListBox<ProgramItem>(
            app, "Programs",
            shell.Definitions
                .Where(definition => definition.UserVisible)
                .Select(definition => new ProgramItem(definition))
                .ToList(),
            numbered: true, activateItems: true);
        programs.Activated += () =>
        {
            if (programs.SelectedItem is { } item)
                shell.Spawn(item.Definition.Name, announcement: SwitchAnnouncement.FocusOnly);
        };

        var tasks = new ListBox<TaskItem>(
            app, "Tasks", Array.Empty<TaskItem>(), numbered: true, activateItems: true);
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
    }

    private sealed class ProgramItem : IListItem
    {
        public ProgramDefinition Definition { get; }

        public ProgramItem(ProgramDefinition definition) => Definition = definition;

        public string Text => Definition.Name;
    }

    private sealed class TaskItem : IListItem
    {
        public HostedApp Hosted { get; }

        public TaskItem(HostedApp hosted) => Hosted = hosted;

        public string Text => Hosted.Name;
    }
}
