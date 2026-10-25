using Lightspeed.Core;
using Srui;

// The loader reads this one attribute rather than scanning every type.
[assembly: ProgramAssembly(typeof(Lightspeed.Organizer.OrganizerEntry))]

namespace Lightspeed.Organizer;

/// <summary>Organizer - notes and tasks, ranked by what the user is
/// thinking about. The design is the knowledge base's
/// projects/organizer.md.</summary>
public sealed class OrganizerEntry : IProgramEntry
{
    /// <inheritdoc/>
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[] { OrganizerProgram.Create() };
}

public static class OrganizerProgram
{
    public const string ProgramName = "Organizer";

    public static ProgramDefinition Create() => new()
    {
        Name = ProgramName,
        Tagline = "notes and tasks",
        SettingsKey = "organizer",
        Build = context => _ = new Label(context.App, "Not built yet"),
    };
}
