namespace Lightspeed.Core;

/// <summary>
/// Folders that programs install from by themselves: a developer's
/// build output. A Debug build of a program packs and signs it into
/// the repository's <c>artifacts\dev\</c>, which a Debug shell watches;
/// any shell also watches the folder in the server document's
/// <see cref="ServerSettings.InstallFolder"/>. A package lands when it
/// needs nobody's word - CalmComputers' key, or a key the user already
/// trusted for that program - and the installer itself decides whether
/// it is new: other bits or another version land, the same bits do
/// nothing. Anything else is ignored without a sound, because anyone
/// who can write to the folder could fill it with packages to be
/// warned about; why is a line in the indexing log, read on demand.
///
/// <see cref="InstallWaiting"/> runs once at startup, before the
/// loader, so a launch runs what the build just made without
/// announcing it. <see cref="Poll"/> runs every host iteration after
/// that and looks every two seconds, on a worker: a package whose size
/// and time held for two looks running is installed there, and the
/// reload and its announcement happen back on the app thread.
/// </summary>
public sealed class ProgramWatch
{
    public const int IntervalMs = 2000;

    private readonly Func<IReadOnlyList<string>> _folders;
    private readonly ProgramReport _programs;
    private readonly string _programsRoot;
    private readonly PackageTrust _trust;
    private readonly Action<string> _log;
    private readonly int _intervalMs;

    // Touched by one look at a time: InstallWaiting before any poll,
    // then one worker at a time.
    private readonly Dictionary<string, Stamp> _looked = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Stamp> _done = new(StringComparer.OrdinalIgnoreCase);

    private Task<IReadOnlyList<ProgramManifest>>? _pending;
    private long _nextLook;

    private readonly record struct Stamp(long Length, DateTime Written);

    public ProgramWatch(
        Func<IReadOnlyList<string>> folders, ProgramReport programs, string programsRoot,
        PackageTrust trust, Action<string> log, int intervalMs = IntervalMs)
    {
        _intervalMs = intervalMs;
        _folders = folders;
        _programs = programs;
        _programsRoot = programsRoot;
        _trust = trust;
        _log = log;
    }

    /// <summary>Install everything waiting, now and silently: the
    /// startup pass, ahead of the loader, which then loads the result
    /// and reports anything that refuses in the launch dialog. No
    /// version is skipped here - the loader runs the highest that
    /// loads.</summary>
    public void InstallWaiting() => InstallWaiting(check: null);

    /// <summary>The same, as part of a launch.</summary>
    public void InstallWaiting(StartupCheck? check) =>
        Look(_folders(), loaded: null, settled: false, check);

    /// <summary>Once per host iteration. Cheap between looks.</summary>
    public void Poll(Shell shell)
    {
        if (_pending is { IsCompleted: true } finished)
        {
            _pending = null;
            if (finished.IsCompletedSuccessfully)
                foreach (var manifest in finished.Result)
                    Apply(shell, manifest);
        }
        var now = Environment.TickCount64;
        if (_pending is not null || now < _nextLook)
            return;
        _nextLook = now + _intervalMs;
        var folders = _folders();
        if (folders.Count == 0)
            return;
        // What is running, read here on the app thread: the worker
        // must not read the report while a reload changes it.
        var loaded = _programs.Programs
            .Where(p => p.Key is not null && p.Version is not null)
            .GroupBy(p => p.Key!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Version!, StringComparer.OrdinalIgnoreCase);
        _pending = Task.Run(() => Look(folders, loaded, settled: true));
    }

    /// <summary>One look over every folder: what changed since it was
    /// last acted on, the highest version per key among it, installed.
    /// <paramref name="settled"/> holds a package back until it has
    /// looked the same twice, the end of a write the packer did not
    /// make (its own lands by a rename). Returns what was
    /// installed.</summary>
    private IReadOnlyList<ProgramManifest> Look(
        IReadOnlyList<string> folders, IReadOnlyDictionary<string, string>? loaded, bool settled,
        StartupCheck? check = null)
    {
        var candidates = new List<(string Path, ProgramManifest Manifest, Stamp Stamp)>();
        foreach (var (path, stamp) in Changed(folders, settled))
        {
            var name = System.IO.Path.GetFileName(path);
            try
            {
                candidates.Add((path, ProgramPackage.ReadManifest(path, _trust), stamp));
            }
            catch (IOException)
            {
                // Still being written, or held: asked again at the next
                // look, since it was not marked done.
                continue;
            }
            catch (Exception e) when (e is InvalidDataException or UnauthorizedAccessException
                or System.Text.Json.JsonException)
            {
                _log($"Program folder: {name} ignored: {e.Message}");
            }
            _done[path] = stamp;
        }

        var installed = new List<ProgramManifest>();
        var newest = candidates
            .GroupBy(c => c.Manifest.Key, StringComparer.OrdinalIgnoreCase)
            .Select(versions => versions
                .OrderByDescending(c => Version.Parse(c.Manifest.Version))
                .ThenByDescending(c => c.Stamp.Written)
                .First())
            .ToList();
        foreach (var (_, manifest, _) in newest)
            check?.ExpectInstall(manifest);
        foreach (var (path, manifest, _) in newest)
        {
            var name = System.IO.Path.GetFileName(path);
            if (loaded is not null && loaded.TryGetValue(manifest.Key, out var running)
                && ProgramInstaller.CompareVersions(manifest.Version, running) < 0)
            {
                _log($"Program folder: {name} ignored: older than the running {running}");
                continue;
            }
            try
            {
                ProgramPackage.Install(path, _programsRoot, _trust, approved: false, check);
                // The reload that follows verifies the install on the
                // app thread, and the first read of files only just
                // written is the slow one (ProgramPackage.Scan says
                // how slow). Read them once here, where nobody waits.
                // At startup the loader is next, and reads them itself.
                if (loaded is not null)
                    ProgramPackage.Scan(_programsRoot, _trust, manifest.Key);
                installed.Add(manifest);
            }
            catch (Exception e) when (e is InvalidDataException or IOException
                or UnauthorizedAccessException)
            {
                _log($"Program folder: {name} did not install: {e.Message}");
            }
        }
        return installed;
    }

    private List<(string Path, Stamp Stamp)> Changed(IReadOnlyList<string> folders, bool settled)
    {
        var changed = new List<(string, Stamp)>();
        foreach (var folder in folders)
        {
            IEnumerable<FileInfo> files;
            try
            {
                files = new DirectoryInfo(folder).EnumerateFiles("*" + ProgramPackage.Extension).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException
                or System.Security.SecurityException or ArgumentException)
            {
                // Not there yet - an artifacts folder before the first
                // build - or unreachable: nothing to install.
                continue;
            }
            foreach (var file in files)
            {
                var stamp = new Stamp(file.Length, file.LastWriteTimeUtc);
                var path = file.FullName;
                var steady = _looked.TryGetValue(path, out var last) && last == stamp;
                _looked[path] = stamp;
                if (_done.TryGetValue(path, out var did) && did == stamp)
                    continue;
                if (settled && !steady)
                    continue;
                changed.Add((path, stamp));
            }
        }
        return changed;
    }

    /// <summary>A package landed: apply it through the reloader and
    /// say so, naming the program, since nothing the user is looking
    /// at asked for it. The same bits again reload to "up to date" and
    /// say nothing.</summary>
    private void Apply(Shell shell, ProgramManifest manifest)
    {
        var name = manifest.Name.Length > 0 ? manifest.Name : manifest.Key;
        if (_programs.Reloader is not { } reloader)
        {
            shell.Announce($"Installed {name}. Restart Lightspeed to use it.");
            return;
        }
        var result = reloader.Reload(manifest.Key);
        var line = result.Outcome switch
        {
            ReloadOutcome.Started => $"Installed {name}",
            ReloadOutcome.Updated => $"Updated {name}",
            ReloadOutcome.Deferred => $"{name} will update when it is closed",
            ReloadOutcome.Refused => $"{name} did not load: {result.Reason}",
            ReloadOutcome.UpToDate => null,
            _ => result.Message,
        };
        if (line is not null)
            shell.Announce(line);
    }
}
