using System.Text.Json.Serialization;
using Lightspeed.Core;
using Srui;

namespace Lightspeed.Home;

/// <summary>How Home's task list is ordered. Ctrl+Tab always walks
/// the order of use; the list is a place to find a task by position,
/// so its order is the user's choice.</summary>
public enum TaskOrder
{
    /// <summary>The order the tasks were opened in: stable, so a task
    /// stays where it was learned.</summary>
    Opened,

    /// <summary>The task last used first, as Ctrl+Tab walks them.</summary>
    Recent,

    /// <summary>By name.</summary>
    Alphabetical,
}

/// <summary>Home's settings document.</summary>
public sealed class HomeSettings
{
    public const string Key = "home";

    [JsonConverter(typeof(JsonStringEnumConverter<TaskOrder>))]
    public TaskOrder TaskOrder { get; set; } = TaskOrder.Opened;

    public static HomeSettings From(SettingsService settings) =>
        settings.Get(Key, HomeJsonContext.Default.HomeSettings);

    /// <summary>The orders in the order the editor offers them.</summary>
    private static readonly TaskOrder[] Orders =
        { TaskOrder.Opened, TaskOrder.Recent, TaskOrder.Alphabetical };

    internal static SettingDescriptor TaskOrderChoice(Shell shell) =>
        new SettingDescriptor.Choice(
            "Task list order",
            "How Home's task list is ordered: as the tasks were opened, the last used first, or by name.",
            Options: () => new[] { "As opened", "Last used first", "Alphabetical" },
            Get: () => Math.Max(0, Array.IndexOf(Orders, From(shell.Settings).TaskOrder)),
            Set: index =>
            {
                From(shell.Settings).TaskOrder = Orders[index];
                return null;
            })
        {
            Keywords = new[] { "tasks", "home", "switch", "recent", "sort" },
        };

    /// <summary>The tasks to list, Home's own instance left out.</summary>
    internal static IEnumerable<HostedApp> Ordered(
        MultiAppHost host, TaskOrder order, HostedApp home)
    {
        IEnumerable<HostedApp> apps = order switch
        {
            TaskOrder.Recent => host.RecentApps,
            TaskOrder.Alphabetical => host.Apps.OrderBy(
                hosted => hosted.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => host.Apps,
        };
        return apps.Where(hosted => !ReferenceEquals(hosted, home));
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(HomeSettings))]
public sealed partial class HomeJsonContext : JsonSerializerContext
{
}
