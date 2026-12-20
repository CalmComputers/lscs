using System.Text.Json.Serialization.Metadata;
using Srui;

namespace Lightspeed.Core;

/// <summary>The search-provider ladder, highest first. A provider's
/// precedence decides its place in the session's provider order -
/// which is dedup precedence: the first provider to claim a result
/// key owns it. Contributed providers may pick any value; these are
/// the built-ins' rungs.</summary>
public static class SearchPrecedence
{
    /// <summary>Taught picks - a learned choice outranks everything.</summary>
    public const int Learned = 100;

    /// <summary>The program registry.</summary>
    public const int Programs = 80;

    /// <summary>Where a contributed provider lands by default.</summary>
    public const int Contributed = 60;

    /// <summary>Recent and frequent paths.</summary>
    public const int Recents = 40;
}

/// <summary>
/// Something a program declares it can do. Capabilities are how the
/// rest of Lightspeed discovers programs: the router asks who can open
/// an extension or a folder, and future capability kinds (contributing
/// search providers, handling media, answering global commands) slot in
/// as new derived records - programs may define their own. A program's
/// capabilities are data, fixed at registration.
/// </summary>
/// <summary>What a file-opening program does with a path on a remote
/// drive; the shell fetches accordingly before it spawns (the
/// repository CLAUDE.md, sections 5.3 and 5.4).</summary>
public enum RemoteFiles
{
    /// <summary>Nothing: the program opens paths with System.IO, where
    /// a remote path names nothing. The shell refuses in its name. The
    /// default, because the other side fails silently.</summary>
    Refused,

    /// <summary>Reads it through <see cref="DriveTransfers.Read"/> and
    /// parses the bytes itself. The shell reads first and hands the
    /// bytes to that read; nothing touches the disk.</summary>
    Bytes,

    /// <summary>Needs a real file, through
    /// <see cref="DriveTransfers.Materialize"/> - a decoder. The shell
    /// fetches into the cache first, where the program's own
    /// materialize finds it.</summary>
    CachedFile,
}

public abstract record Capability
{
    /// <summary>I can open files with these extensions (dotless,
    /// matched case-insensitively). Among programs claiming the same
    /// extension, the highest <paramref name="Priority"/> wins;
    /// registration order breaks ties. <see cref="Remote"/> says what
    /// the program does with a file on a remote drive.</summary>
    public sealed record OpensFiles(IReadOnlyList<string> Extensions, int Priority = 0)
        : Capability
    {
        public RemoteFiles Remote { get; init; } = RemoteFiles.Refused;

        public OpensFiles(params string[] extensions)
            : this((IReadOnlyList<string>)extensions)
        {
        }
    }

    /// <summary>I can open any file at all, as a fallback - a text
    /// editor reads whatever bytes it is given. Never routed: Enter on
    /// a file goes by <see cref="OpensFiles"/> claims alone. Open With
    /// offers me for every file, below every program that claims its
    /// type, internal or external, so I am first only for a type
    /// nothing else opens. A program claiming the extension as well
    /// is listed as a claimant, not here. <see cref="Remote"/> is as
    /// on <see cref="OpensFiles"/>.</summary>
    public sealed record OpensAnyFile : Capability
    {
        public RemoteFiles Remote { get; init; } = RemoteFiles.Refused;
    }

    /// <summary>I can open folders. Activated directories go to the
    /// claimant with the highest <paramref name="Priority"/>;
    /// registration order breaks ties. <see cref="Remote"/> says I
    /// list a folder on a remote drive through the drive layer; a
    /// program that hands the folder to <c>System.IO</c> or a child
    /// process (Terminal's working directory) leaves it false and is
    /// neither routed nor offered one.</summary>
    public sealed record OpensFolders(int Priority = 0) : Capability
    {
        public bool Remote { get; init; }
    }

    /// <summary>I can open folders with these extensions (dotless,
    /// matched case-insensitively), which are documents in the shape of
    /// a folder - an Inform project, "Cave.inform". Such a folder comes
    /// to me ahead of the programs that open any folder. Local ones
    /// only.</summary>
    public sealed record OpensFolderTypes(IReadOnlyList<string> Extensions) : Capability;

    /// <summary>I contribute results to the launcher's search (saved
    /// playlists, and whatever else a program wants findable). The
    /// factory runs once per search session; the provider slots into
    /// the <see cref="SearchPrecedence"/> ladder at
    /// <paramref name="Precedence"/>.</summary>
    public sealed record ContributesSearch(
        Func<Shell, ISearchProvider> Factory,
        int Precedence = SearchPrecedence.Contributed) : Capability;

    /// <summary>I contribute a streaming provider to the launcher's
    /// search - for sources that answer on their own time (network,
    /// slow stores). Batches merge through the session's keyed pool
    /// like any other streamed results.</summary>
    public sealed record ContributesStreamingSearch(
        Func<Shell, IStreamingSearchProvider> Factory) : Capability;

    /// <summary>I have user-facing configuration, declared as
    /// descriptors for the Settings screen to list, search, and edit -
    /// with no instance of me running. The factory runs when the
    /// screen builds; it takes the shell because applying a setting
    /// may reach shell state (the audio page resizes the shared
    /// device), and the descriptors it returns close over my own
    /// settings document.</summary>
    public sealed record DeclaresSettings(
        Func<Shell, IReadOnlyList<SettingDescriptor>> Factory) : Capability;

    /// <summary>I have background work: the shell calls
    /// <paramref name="Tick"/> once per host loop iteration, whether
    /// or not any instance of me is running, and passes itself so the
    /// work reaches every service without the program holding the
    /// shell. Program-level, not instance-level - an instance that
    /// wants a pulse starts its own app ticker. Throttling is the
    /// program's own (compare against <c>Environment.TickCount64</c>);
    /// the call itself must be cheap. A tick that throws is announced
    /// and never called again for this program.</summary>
    public sealed record Ticks(Action<Shell> Tick) : Capability;

    /// <summary>I send notifications (<see cref="ProgramContext.Notify"/>,
    /// <see cref="Shell.Notifications"/>), so the Settings screen's
    /// Notifications page offers my level, sound, and volume before
    /// I have sent anything. Opening one of mine comes back to me
    /// through <see cref="ProgramContext.NotificationClaim"/> or as
    /// <see cref="ProgramContext.Notification"/> on a new instance.</summary>
    public sealed record SendsNotifications : Capability;
}

/// <summary>
/// A program's registration: identity, launcher visibility, lifecycle
/// flags, declared capabilities, and the factory that builds its widget
/// tree into a freshly hosted app. One definition, any number of
/// running instances - unless <see cref="SingleInstance"/>, in which
/// case a second spawn activates the existing instance and delivers the
/// launch argument to its mailbox instead.
/// </summary>
public sealed class ProgramDefinition
{
    public required string Name { get; init; }

    /// <summary>A short elaboration for programs whose name alone
    /// does not say what they do - the launcher's programs list shows
    /// "Name (tagline)", and the search hub matches queries against it
    /// (typing "wikipedia" finds Wick). Null for self-evident names.</summary>
    public string? Tagline { get; init; }

    /// <summary>Whether the launcher lists it. The shell root (Home)
    /// is not listed; it is where the listing happens.</summary>
    public bool UserVisible { get; init; } = true;

    /// <summary>Whether the user may close it. The shell root refuses.</summary>
    public bool Closable { get; init; } = true;

    public bool SingleInstance { get; init; }

    /// <summary>The program's settings-store document name ("editor",
    /// "media-player"). Declared here so the shell can refuse
    /// collisions at startup; access it through
    /// <see cref="ProgramContext.Settings{T}"/>. Null when the program
    /// keeps no settings.</summary>
    public string? SettingsKey { get; init; }

    public IReadOnlyList<Capability> Capabilities { get; init; } = Array.Empty<Capability>();

    /// <summary>Builds the program's widgets into
    /// <see cref="ProgramContext.App"/>. Runs once per instance,
    /// before the app is first activated.</summary>
    public required Action<ProgramContext> Build { get; init; }

    public bool OpensFolders => Capabilities.OfType<Capability.OpensFolders>().Any();

    /// <summary>Whether the program can open this folder: it claims
    /// folders, and remote ones when the path is remote, or it claims
    /// this kind of folder.</summary>
    public bool CanOpenFolder(string path) => ClaimsFolder(path) || Capabilities
        .OfType<Capability.OpensFolders>()
        .Any(c => c.Remote || Drives.IsLocal(path));

    /// <summary>Whether the folder is one of the program's own kind
    /// (<see cref="Capability.OpensFolderTypes"/>).</summary>
    public bool ClaimsFolder(string path) => Drives.IsLocal(path) && Capabilities
        .OfType<Capability.OpensFolderTypes>()
        .Any(c => c.Extensions.Contains(Executables.ExtensionOf(path.TrimEnd('\\', '/')), StringComparer.OrdinalIgnoreCase));

    public bool CanOpen(string extension) => Capabilities
        .OfType<Capability.OpensFiles>()
        .Any(c => c.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase));

    /// <summary>The most the program does with a remote file, over all
    /// its file claims - the program's, not an extension's, since Open
    /// With can route it a type it never claimed.</summary>
    public RemoteFiles RemoteFiles => Capabilities
        .OfType<Capability.OpensFiles>()
        .Select(c => c.Remote)
        .Concat(Capabilities.OfType<Capability.OpensAnyFile>().Select(c => c.Remote))
        .DefaultIfEmpty(RemoteFiles.Refused)
        .Max();

    /// <summary>Whether Open With offers the program for any file, as
    /// a fallback below the extension's claimants.</summary>
    public bool OpensAnyFile => Capabilities.OfType<Capability.OpensAnyFile>().Any();

    /// <summary>The strongest folder claim, or null without one.</summary>
    public int? FolderPriority => Capabilities
        .OfType<Capability.OpensFolders>()
        .Select(c => (int?)c.Priority)
        .Max();

    /// <summary>The strongest claim on an extension, or null without
    /// one.</summary>
    public int? FilePriority(string extension) => Capabilities
        .OfType<Capability.OpensFiles>()
        .Where(c => c.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        .Select(c => (int?)c.Priority)
        .Max();
}

/// <summary>What a program factory receives: its hosted app, the shell
/// (services, other programs, spawning and opening), and the launch
/// argument, if any - a path for file-opening spawns, or whatever a
/// program-specific action carried (a playlist name). Arguments sent to
/// an already-running single instance arrive through
/// <see cref="HostedApp.MessageReceived"/> instead.</summary>
public sealed class ProgramContext
{
    public required Shell Shell { get; init; }
    public required ProgramDefinition Definition { get; init; }
    public required HostedApp Hosted { get; init; }

    /// <summary>The launch argument - a path for file-opening spawns,
    /// or whatever a program-specific action carried (a playlist name,
    /// a page reference). Always a string: it may have come from
    /// another assembly, or from a previous generation of this one
    /// after a reload, and only data crosses those lines. Programs
    /// format and parse their own.</summary>
    public string? Argument { get; init; }

    /// <summary>The notification the user opened, when that is what
    /// made this instance - no running instance took it through its
    /// <see cref="NotificationClaim"/>. The instance takes the user to
    /// what it is about.</summary>
    public Notification? Notification { get; init; }

    /// <summary>The program's settings document, under its declared
    /// <see cref="ProgramDefinition.SettingsKey"/>. Loaded on first
    /// ask, shared across instances. Mutate it freely - the shell
    /// flushes changed documents automatically; there is nothing to
    /// call after a change. Throws when the program declared no key -
    /// declare one rather than inventing a name at the call
    /// site.</summary>
    public T Settings<T>(JsonTypeInfo<T> type) where T : class, new() =>
        Shell.Settings.Get(RequiredSettingsKey, type);

    private string RequiredSettingsKey => Definition.SettingsKey
        ?? throw new InvalidOperationException(
            $"{Definition.Name} declares no SettingsKey");

    /// <summary>A private directory for the program's own files - saves,
    /// caches, anything beyond the settings document itself - in the
    /// settings store's data folder, named for the same <see
    /// cref="ProgramDefinition.SettingsKey"/> as <see
    /// cref="Settings{T}"/>'s document. A program that keeps such files
    /// reaches them here instead of inventing a location of its own, so
    /// a headless test's isolated settings store (a temp directory)
    /// isolates this too. Throws when the program declared no key, same
    /// as <see cref="Settings{T}"/>.</summary>
    public string DataDirectory => Path.Combine(Shell.Settings.DataPath, RequiredSettingsKey);

    /// <summary>The instance's app-owned commands: alive while the app
    /// runs, visible through any dialog layer (unlike widget-owned
    /// commands, which die with their widget's reachability). Their
    /// bindings dispatch after the app's widgets decline the input.</summary>
    public required CommandSet AppCommands { get; init; }

    /// <summary>A live sound on this program's bus, from the shell's
    /// audio service. Dispose it when the instance closes; the shell
    /// reclaims whatever is left when the program's last instance
    /// goes. Programs do not name themselves to the service - the
    /// owner is the definition, so the key the shell releases and the
    /// key the program opened under cannot drift apart.</summary>
    public IAudioChannel OpenAudioChannel() => Shell.Audio.OpenChannel(Definition.Name);

    /// <summary>Play a file once on this program's bus and forget it:
    /// the shell reaps the voice when it finishes, and any number may
    /// overlap. For channels the instance keeps and steers, see
    /// <see cref="OpenAudioChannel"/>.</summary>
    public void PlayOneShot(string path, float pitch = 1f, float volume = 1f) =>
        Shell.Audio.PlayOneShot(Definition.Name, path, pitch, volume);

    /// <summary>A one-shot placed between the speakers: -1 is hard
    /// left, 1 hard right.</summary>
    public void PlayOneShot(string path, float pitch, float volume, float pan) =>
        Shell.Audio.PlayOneShot(Definition.Name, path, pitch, volume, pan);

    /// <summary>Positioned sound on this program's bus: a listener and
    /// sources placed around it (<see cref="IAudioScene"/>), which is
    /// a game's world. One per instance; dispose it when the instance
    /// closes, and the shell reclaims it with the rest otherwise.</summary>
    public IAudioScene OpenAudioScene() => Shell.Audio.OpenScene(Definition.Name);

    /// <summary>Consulted before the shell closes the instance. Return
    /// true to allow the close; return false after taking over - an
    /// editor with unsaved changes pushes its save/discard/cancel
    /// dialog here and closes itself from the dialog's choices.</summary>
    public Func<bool>? CloseGuard { get; set; }

    /// <summary>Consulted when the program is spawned with an argument
    /// while this instance runs. Return true to take the argument -
    /// a player in a receiving mode appends the file, a knowledge base
    /// ingests it - and no new instance is made; return false to
    /// decline. Null, the default, never takes. The instance stays
    /// where it is: the user is feeding it from elsewhere, so the
    /// shell says where the argument went ("Sent to X") and the
    /// instance speaks on its own terms when it is next in the
    /// foreground. A program that wants to come forward calls
    /// <see cref="Shell.Activate"/> itself. Running instances are
    /// asked most recently active first; the first taker wins.
    /// Spawns without an argument never ask: launching a program by
    /// name means a new instance.</summary>
    public Func<string, bool>? OpenClaim { get; set; }

    /// <summary>Consulted when the user opens one of the program's
    /// notifications while this instance runs. Return true to take it -
    /// the instance holds what it is about - and the shell brings the
    /// instance forward; the instance then shows the thing, and need
    /// not activate itself. Return false to decline. Running instances
    /// are asked most recently active first; when none takes it, a new
    /// instance is made with it as <see cref="Notification"/>, or a
    /// single-instance program's running one is brought forward.</summary>
    public Func<Notification, bool>? NotificationClaim { get; set; }

    /// <summary>Send a notification under this program's name (<see
    /// cref="NotificationCenter.Send"/>). The program's tick, which has
    /// no instance, sends through <see cref="Shell.Notifications"/>
    /// under the program's name instead.</summary>
    public void Notify(Notification notification) =>
        Shell.Notifications.Send(Definition.Name, notification);

    /// <summary>Called each time the instance becomes the active task,
    /// its first time included, after the arrival is queued and before
    /// it is read. The argument is whether the user just heard the
    /// task's name (<see cref="HostedApp.Name"/>): a switching combo,
    /// Go Here, and a closing neighbour speak it, and a task-list pick
    /// read it off the list. A fresh spawn from a list of programs did
    /// not: what was heard there is the program's name. An instance
    /// whose name says what its focused widget's does - Explorer's
    /// folder - suppresses the widget's for the tick when it was.</summary>
    public Action<bool>? Arrived { get; set; }

    public SruiApp App => Hosted.App;
}
