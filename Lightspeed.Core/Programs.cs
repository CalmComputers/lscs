using Srui;

namespace Lightspeed.Core;

/// <summary>
/// Something a program declares it can do. Capabilities are how the
/// rest of Lightspeed discovers programs: the router asks who can open
/// an extension or a folder, and future capability kinds (contributing
/// search providers, handling media, answering global commands) slot in
/// as new derived records — programs may define their own. A program's
/// capabilities are data, fixed at registration.
/// </summary>
public abstract record Capability
{
    /// <summary>I can open files with these extensions (dotless,
    /// matched case-insensitively).</summary>
    public sealed record OpensFiles(IReadOnlyList<string> Extensions) : Capability
    {
        public OpensFiles(params string[] extensions)
            : this((IReadOnlyList<string>)extensions)
        {
        }
    }

    /// <summary>I can open folders. The first registered program with
    /// this capability is where activated directories go.</summary>
    public sealed record OpensFolders : Capability;

    /// <summary>I contribute results to the launcher's search (saved
    /// playlists, and whatever else a program wants findable). The
    /// factory runs once per search session, after the program
    /// providers and before recents in precedence.</summary>
    public sealed record ContributesSearch(Func<Shell, ISearchProvider> Factory) : Capability;
}

/// <summary>
/// A program's registration: identity, launcher visibility, lifecycle
/// flags, declared capabilities, and the factory that builds its widget
/// tree into a freshly hosted app. One definition, any number of
/// running instances — unless <see cref="SingleInstance"/>, in which
/// case a second spawn activates the existing instance and delivers the
/// launch argument to its mailbox instead.
/// </summary>
public sealed class ProgramDefinition
{
    public required string Name { get; init; }

    /// <summary>Whether the launcher lists it. The shell root (Home)
    /// is not listed; it is where the listing happens.</summary>
    public bool UserVisible { get; init; } = true;

    /// <summary>Whether the user may close it. The shell root refuses.</summary>
    public bool Closable { get; init; } = true;

    public bool SingleInstance { get; init; }

    public IReadOnlyList<Capability> Capabilities { get; init; } = Array.Empty<Capability>();

    /// <summary>Builds the program's widgets into
    /// <see cref="ProgramContext.App"/>. Runs once per instance,
    /// before the app is first activated.</summary>
    public required Action<ProgramContext> Build { get; init; }

    public bool OpensFolders => Capabilities.OfType<Capability.OpensFolders>().Any();

    public bool CanOpen(string extension) => Capabilities
        .OfType<Capability.OpensFiles>()
        .Any(c => c.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
}

/// <summary>What a program factory receives: its hosted app, the shell
/// (services, other programs, spawning and opening), and the launch
/// argument, if any — a path for file-opening spawns, or whatever a
/// program-specific action carried (a playlist name). Arguments sent to
/// an already-running single instance arrive through
/// <see cref="HostedApp.MessageReceived"/> instead.</summary>
public sealed class ProgramContext
{
    public required Shell Shell { get; init; }
    public required HostedApp Hosted { get; init; }
    public object? Argument { get; init; }

    /// <summary>The instance's app-owned commands: alive while the app
    /// runs, visible through any dialog layer (unlike widget-owned
    /// commands, which die with their widget's reachability). Their
    /// bindings dispatch after the app's widgets decline the input.</summary>
    public required CommandSet AppCommands { get; init; }

    /// <summary>Consulted before the shell closes the instance. Return
    /// true to allow the close; return false after taking over — an
    /// editor with unsaved changes pushes its save/discard/cancel
    /// dialog here and closes itself from the dialog's choices.</summary>
    public Func<bool>? CloseGuard { get; set; }

    public SruiApp App => Hosted.App;
}
