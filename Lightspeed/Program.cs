// Lightspeed's entry point: services, the program registry, and one
// MultiAppHost with Home as the shell root.

using System.Reflection;
using System.Runtime.InteropServices;
using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.Home;
using Lightspeed.Settings;
using Srui;

// The executable is WinExe: no console, so a failure before the window
// exists has nowhere of ours to land. The catch at the bottom is the
// answer - without it the process would exit with no output anywhere,
// which reads as "I ran it and nothing happened".
try
{
    // Everything Lightspeed keeps lives in one folder, .lightspeed in
    // the home directory. What the old application-data folders held
    // moves in before anything reads a setting; after the first run
    // this is a few existence checks.
    var profile = Profile.User;
    var migrationProblems = profile.MigrateFrom(Profile.OldRoaming, Profile.OldLocal);

    var store = SettingsStore.ForUser();
    // The one settings service for the whole process: every consumer
    // shares its document cache, so nothing is ever loaded twice.
    var settings = new SettingsService(store);
    var log = new IndexLog(profile.Logs);
    foreach (var problem in migrationProblems)
        log.Append(problem);

    // The index covers what the user subscribed (Settings → Indexed
    // folders; empty by default) plus whatever find pulls in for the
    // session. Browsing needs no coverage at all.
    // The drive registry is one object shared by the index (remote
    // listings) and the shell (routing, transfers).
    using var rclone = new RcloneHost(profile.Rclone);
    var drives = new Drives(
        settings.Get(DriveSettings.Key, DriveJsonContext.Default.DriveSettings),
        profile.DriveCache, rclone);
    using var index = new FileIndexService(log: log.Append, drives: drives);
    var subscriptions = new IndexSubscriptions(index, settings);
    index.Start();
    subscriptions.Startup();

#if DEBUG
    // From-source runs carry when they were built in the window title,
    // so "which build am I on?" is answerable from the title bar, and
    // the answer means the same on every machine.
    using var host = new MultiAppHost(BuildStamp.OfShell() is { } built
        ? $"Lightspeed, built {BuildStamp.Format(built)}"
        : "Lightspeed");
#else
    using var host = new MultiAppHost("Lightspeed");
#endif

    // What every program may ask the shell for. Compiled-in programs come
    // through the same entry points loaded ones do, so there is one path
    // rather than two.
    var services = new ProgramServices
    {
        Index = index,
        Subscriptions = subscriptions,
        IndexLog = log,
        Settings = settings,
        // CalmComputers' keys, plus what the user chose to trust,
        // saved the moment they choose it.
        Trust = PackageTrust.Default.WithApprovals(TrustApprovals.From(settings), settings.Flush),
    };
    IProgramEntry[] builtIn =
    {
        new HomeEntry(),
        new SettingsEntry(),
    };
    var definitions = builtIn.SelectMany(entry => entry.Programs(services)).ToList();

    // Installed programs: every root in order, first to claim a key wins.
    // A program that fails to load is refused and reported, and the shell
    // starts without it - it must start, reach Home, and be usable with
    // an empty or damaged programs folder.
    var loader = new ProgramLoader(services);
    loader.AddBuiltIn(definitions);
    var loaded = loader.LoadAll(ProgramRoots());
    foreach (var program in loaded)
        definitions.AddRange(program.Definitions);
    // Stale versions go now, while nothing but the loaded ones is held.
    // Only the user's root: programs-dev\ is the build's to manage.
    ProgramPackage.Sweep(
        services.ProgramsRoot, loader.DirectoriesToKeep(services.ProgramsRoot, loaded));

    var shell = new Shell(host, definitions, settings, new WindowsFileOpener(), drives: drives);
    // Reloads go through the loader; it hears when a program's last
    // instance closes, which is when a deferred update applies.
    loader.Attach(shell);
    // Listed now, off this thread, so the first search finds it there.
    shell.StartMenu.RefreshInBackground();
    shell.HomeProgram = "Home";
    shell.OpenWithChooser = (path, isDirectory) =>
    {
        if (shell.Active is { } active)
            OpenWithDialog.Push(active.App, shell, path, isDirectory);
    };
    shell.PackageOpened = (hosted, path) => ProgramInstallDialog.Push(
        hosted.App, path, services.ProgramsRoot, services.Trust, services.Programs);
    shell.InstallRequested = program => services.Installer.Install(shell, program);

    // Index announcements should be heard wherever the user is. Home is
    // the one program whose failure is not survivable - there would be no
    // shell root to fall back to and nowhere to say so - so it is the one
    // spawn that refuses to carry on.
    if (shell.Spawn("Home") is not { } home)
        throw new InvalidOperationException("Home failed to start; there is no shell without it.");
    home.AnnouncesInBackground = true;

    // An announcement is heard once; a refusal needs somewhere to be read.
    // The same list is on Settings' Programs page afterwards.
    if (services.Programs.Refused.Count > 0)
        home.App.ShowMessage(
            "Did not load: " + string.Join(" ", services.Programs.Refused.Select(r => r + ".")));

    host.Run();
    // The guarded quit already flushed while the apps were alive. This
    // catches the paths that bypass it - a killed window, a host that
    // stops for its own reasons - where a silent failure is the best
    // available outcome because there is no longer anywhere to speak.
    shell.SaveState();
}
catch (Exception e)
{
    // Everything to a file, because a message box holds one sentence
    // and a stack trace is not it; then the box, which a screen reader
    // reads without anything of ours running.
    var line = $"Lightspeed failed to start: {e.Message}";
    try
    {
        var dir = Profile.User.Logs;
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "crash.txt");
        File.WriteAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n{e}\r\n");
        line += $" Details are in {file}.";
    }
    catch
    {
        line += " " + e;
    }
    _ = Native.MessageBoxW(0, line, "Lightspeed", Native.MB_ICONERROR);
    return 1;
}
return 0;

/// <summary>Where programs are looked for, in precedence order: the
/// repository's programs-dev\ when this is a Debug build (stamped into
/// the assembly by the project file; the build's own output, so not
/// signed), then the user's installed programs, which must be.</summary>
static IEnumerable<ProgramRoot> ProgramRoots()
{
    foreach (var metadata in Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>())
        if (metadata.Key == "DevProgramsRoot" && metadata.Value is { Length: > 0 } dev)
            yield return new ProgramRoot(Path.GetFullPath(dev), Signed: false);
    yield return new ProgramRoot(ProgramPackage.DefaultRoot, Signed: true);
}

/// <summary>The crash reporter's one import. Everything else the shell
/// shows goes through SRUI; this box exists for when SRUI never came
/// up.</summary>
internal static partial class Native
{
    internal const uint MB_ICONERROR = 0x10;

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int MessageBoxW(nint hwnd, string text, string caption, uint type);
}
