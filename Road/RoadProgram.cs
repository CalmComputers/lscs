using Lightspeed.Core;

// The loader reads this one attribute rather than scanning every type.
[assembly: ProgramAssembly(typeof(Lightspeed.Road.RoadEntry))]

namespace Lightspeed.Road;

/// <summary>
/// Road - a turn-based world of rooms, wires, and expressions. It
/// speaks like interactive fiction: "You can't do x." rather than
/// "Error: can't x."
/// </summary>
public sealed class RoadEntry : IProgramEntry
{
    /// <inheritdoc/>
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[] { RoadProgram.Create() };
}

public static class RoadProgram
{
    public const string ProgramName = "Road";

    /// <summary>The registration: what the launcher lists and what the
    /// shell builds an instance from. Tests call this directly and hand
    /// the result to <c>ShellTestUi</c>.</summary>
    public static ProgramDefinition Create() => new()
    {
        Name = ProgramName,
        Tagline = "A turn-based world of rooms, wires, and expressions",
        SettingsKey = "road",
        Build = context => _ = new Instance(context),
    };

    /// <summary>One running instance: a console over a world. Arriving
    /// is an implicit look, spoken; each entered line is echoed into
    /// the transcript silently and answered aloud.</summary>
    private sealed class Instance
    {
        private readonly World _world = new();
        private readonly ConsolePane _pane;

        public Instance(ProgramContext context)
        {
            _pane = new ConsolePane(context.App)
            {
                HostClaims = context.Shell.HostClaims,
            };
            _pane.Submitted += OnSubmitted;
            // The arrival look, on a one-shot tick so the spawn speaks
            // the program and the focus first, then the room.
            var arrival = context.App.StartTicker(1);
            arrival.Tick += () =>
            {
                arrival.Stop();
                foreach (var line in _world.Look())
                    _pane.Append(line);
            };
        }

        private void OnSubmitted(string line)
        {
            if (line.Trim().Length == 0)
                return;
            _pane.Append("> " + line, speak: false);
            foreach (var said in _world.Run(line))
                _pane.Append(said);
        }
    }
}
