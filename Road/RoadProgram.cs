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
        new[] { RoadProgram.Create(RoadProgram.DefaultWorldPath) };
}

public static class RoadProgram
{
    public const string ProgramName = "Road";

    /// <summary>Where the shell keeps the world. Only the entry point
    /// passes this; a definition made without a path (as tests make
    /// them) holds an ephemeral world and never touches disk.</summary>
    public static string DefaultWorldPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Lightspeed", "road", "world.json");

    /// <summary>The registration: what the launcher lists and what the
    /// shell builds an instance from. Tests call this directly and hand
    /// the result to <c>ShellTestUi</c>. Every instance of one
    /// definition shares one world - two windows are two views of the
    /// same place.</summary>
    public static ProgramDefinition Create(string? worldPath = null)
    {
        var session = new WorldSession(worldPath);
        return new()
        {
            Name = ProgramName,
            Tagline = "A turn-based world of rooms, wires, and expressions",
            SettingsKey = "road",
            Build = context => _ = new Instance(context, session),
        };
    }

    /// <summary>One world behind however many instances: opened on the
    /// first, saved after any turn that spent - the end of a turn is
    /// always a consistent snapshot.</summary>
    private sealed class WorldSession
    {
        private readonly string? _path;
        private World? _world;
        private bool _canSave;
        private ulong _savedTicks;

        public WorldSession(string? path) => _path = path;

        public World Open(out string? warning)
        {
            warning = null;
            if (_world is null)
            {
                if (_path is null)
                    _world = new World();
                else
                {
                    (_world, warning, _canSave) = WorldStore.Open(_path);
                    _savedTicks = _world.Ticks;
                }
            }
            return _world;
        }

        /// <summary>Save when the clock moved; a refusal changed
        /// nothing. Returns the trouble to speak, or null.</summary>
        public string? SaveIfChanged()
        {
            if (!_canSave || _world is null || _world.Ticks == _savedTicks)
                return null;
            try
            {
                WorldStore.Save(_world, _path!);
                _savedTicks = _world.Ticks;
                return null;
            }
            catch (Exception trouble)
            {
                return $"Couldn't save the world: {trouble.Message}";
            }
        }
    }

    /// <summary>One running instance: a console over the shared world.
    /// Arriving is an implicit look, spoken; each entered line is
    /// echoed into the transcript silently and answered aloud.</summary>
    private sealed class Instance
    {
        private readonly WorldSession _session;
        private readonly World _world;
        private readonly ConsolePane _pane;

        public Instance(ProgramContext context, WorldSession session)
        {
            _session = session;
            _world = session.Open(out var warning);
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
                if (warning is not null)
                    _pane.Append(warning);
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
            if (_session.SaveIfChanged() is { } trouble)
                _pane.Append(trouble);
        }
    }
}
