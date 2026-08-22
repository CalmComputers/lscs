using System.Text.Json.Serialization;
using Lightspeed.Core;
using Srui;

// The loader reads this one attribute rather than scanning every type.
[assembly: ProgramAssembly(typeof(Lightspeed.MyProgram.MyProgramEntry))]

namespace Lightspeed.MyProgram;

/// <summary>
/// MyProgram — PROGRAM_DESCRIPTION
/// </summary>
public sealed class MyProgramEntry : IProgramEntry
{
    /// <inheritdoc/>
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[] { MyProgramProgram.Create() };
}

public static class MyProgramProgram
{
    public const string ProgramName = "MyProgram";

    /// <summary>The registration: what the launcher lists and what the
    /// shell builds an instance from. Tests call this directly and hand
    /// the result to <c>ShellTestUi</c>, so they do not depend on
    /// whether the program is loaded or compiled in.</summary>
    public static ProgramDefinition Create() => new()
    {
        Name = ProgramName,
        Tagline = "PROGRAM_DESCRIPTION",
        // The settings-store document name. Reached through
        // context.Settings below; the shell flushes it and, on a
        // reload, carries it to the next generation as JSON.
        SettingsKey = "myprogram",
        Build = context => _ = new Instance(context),
    };

    /// <summary>One running instance: its widgets hang off the hosted
    /// app and die with it. It may hold the shell and its services
    /// directly; what it must never do is push a delegate of its own
    /// into them (project guide, section 4.7).</summary>
    private sealed class Instance
    {
        public Instance(ProgramContext context)
        {
            var app = context.App;
            var settings = context.Settings(MyProgramJsonContext.Default.MyProgramSettings);
            settings.Opened++;

            _ = new Label(app, $"{ProgramName}, opened {settings.Opened} times");
            // activateItems: Enter on an item raises Activated; without
            // it a list is for choosing, not doing.
            var list = new ListBox(
                app, "Things", new[] { "First thing", "Second thing" }, activateItems: true);
            list.Activated += () => app.Announce($"{list.SelectedItem?.Text} activated");

            // The launch argument is a string: a path from the router,
            // or whatever a search result of ours carried. After a
            // reload the instance comes back with whatever Resume
            // returns, in the same format.
            if (context.Argument is { Length: > 0 } argument)
                app.Announce($"Opened with {argument}");
            context.Resume = () => context.Argument ?? "";
        }
    }
}

/// <summary>The program's settings document. Source-generated JSON,
/// like every document in Lightspeed: no reflection over user data.</summary>
public sealed class MyProgramSettings
{
    public int Opened { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(MyProgramSettings))]
public sealed partial class MyProgramJsonContext : JsonSerializerContext
{
}
