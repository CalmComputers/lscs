using System.Reflection;
using System.Runtime.Loader;

namespace Lightspeed.Core;

/// <summary>One program that did not load, and why - in the words the
/// refusal dialog and the Programs page speak.</summary>
public sealed record ProgramRefusal(string Key, string? Version, string Reason)
{
    public override string ToString() =>
        Version is null ? $"{Key}: {Reason}" : $"{Key} {Version}: {Reason}";
}

/// <summary>A directory the loader scans, verified against the shell's
/// trust. There is no unsigned root: a developer's build reaches the
/// shell as a signed package through <see cref="ProgramWatch"/>.</summary>
public sealed record ProgramRoot(string Path);

/// <summary>Where a program came from, for the Programs page.</summary>
public enum ProgramSource
{
    /// <summary>Compiled into the executable: Home, Settings.</summary>
    BuiltIn,

    /// <summary>Loaded from the programs layout.</summary>
    Installed,
}

/// <summary>One program the shell knows, however it arrived.</summary>
public sealed record ProgramRecord(
    string Name, ProgramSource Source, string? Key, string? Version, string? Directory);

/// <summary>
/// What loading produced, filled in as it proceeds: every program the
/// shell runs and every one it refused. The entry point builds it;
/// Settings' Programs page reads it on demand, which is the second
/// place a refusal is heard after the launch dialog (section 4.5).
/// </summary>
public sealed class ProgramReport
{
    private readonly List<ProgramRecord> _programs = new();
    private readonly List<ProgramRefusal> _refused = new();

    public IReadOnlyList<ProgramRecord> Programs => _programs;
    public IReadOnlyList<ProgramRefusal> Refused => _refused;

    public void Add(ProgramRecord record) => _programs.Add(record);

    public void Refuse(ProgramRefusal refusal) => _refused.Add(refusal);

    public void Remove(ProgramRecord record) => _programs.Remove(record);

    /// <summary>Applies a newly installed version at run time; the
    /// entry point sets it to the loader. Null where nothing can
    /// reload (tests), in which case an install takes effect at the
    /// next launch.</summary>
    public IProgramReloader? Reloader { get; set; }
}

public enum ReloadOutcome
{
    /// <summary>The new version is running.</summary>
    Updated,

    /// <summary>The program was not running before; it is now.</summary>
    Started,

    /// <summary>The program has an instance open; the update applies
    /// when its last instance closes.</summary>
    Deferred,

    /// <summary>The installed version is already the running one.</summary>
    UpToDate,

    /// <summary>The new version refused to load; the old one keeps
    /// running. The message says why.</summary>
    Refused,

    /// <summary>Nothing under that key in the programs root.</summary>
    NotInstalled,
}

/// <summary>The outcome, the sentence to speak where the user is
/// elsewhere (a deferred update landing), and for a refusal the bare
/// reason, for a caller that has just named the program itself.</summary>
public sealed record ReloadResult(ReloadOutcome Outcome, string Message, string? Reason = null);

/// <summary>Reload by key. See <see cref="ProgramLoader.Reload"/>.</summary>
public interface IProgramReloader
{
    ReloadResult Reload(string key);
}

/// <summary>
/// A program assembly and the definitions it contributed, with the
/// context that loaded it. Dropping a program means unregistering its
/// definitions from the shell and then <see cref="Unload"/>: the
/// context dies when nothing references it, which teardown arranges
/// and nothing asserts on (section 4.7).
/// </summary>
public sealed class LoadedProgram
{
    private readonly ProgramLoadContext _context;

    internal LoadedProgram(
        ProgramPackage.Installed installed,
        IReadOnlyList<ProgramDefinition> definitions,
        ProgramLoadContext context)
    {
        Installed = installed;
        Definitions = definitions;
        _context = context;
    }

    public ProgramPackage.Installed Installed { get; }
    public IReadOnlyList<ProgramDefinition> Definitions { get; }

    /// <summary>The background pass compiling the program's methods
    /// ahead of their first call; null for a program with no assembly
    /// of its own to prepare.</summary>
    internal ProgramWarmup? Warmup { get; init; }

    /// <summary>Request collection of the assembly. Best-effort by
    /// nature; a leaked generation is metadata nobody notices. The
    /// warm-up is ended first: its thread holds the assembly.</summary>
    public void Unload()
    {
        Warmup?.Stop();
        _context.Unload();
    }
}

/// <summary>
/// The collectible context one program assembly loads into. Resolution
/// has one rule: anything the shell shares - <c>Lightspeed.Core</c>,
/// <c>Lightspeed.Files</c>, <c>Srui</c>, <c>Srui.Audio</c>, and every
/// framework assembly - resolves in the default context, whatever the
/// program's folder holds, because a second copy of Core would mean a
/// second <c>ProgramDefinition</c> type the shell does not accept.
/// Everything else resolves from the program's own folder through its
/// <c>.deps.json</c>, so a program may carry private dependencies.
/// </summary>
internal sealed class ProgramLoadContext : AssemblyLoadContext
{
    /// <summary>The shared set, by simple name. Guarded here as well as
    /// by <c>Private=false</c> on the programs' references, because the
    /// failure mode is confusing rather than loud.</summary>
    public static readonly string[] SharedAssemblies =
        { "Lightspeed.Core", "Lightspeed.Files", "Srui", "Srui.Audio" };

    private readonly AssemblyDependencyResolver _resolver;

    /// <summary>The program's own assembly, once loaded - as against
    /// the private dependencies that load beside it.</summary>
    public Assembly? Program { get; set; }

    public ProgramLoadContext(string key, string assemblyPath)
        : base(name: key, isCollectible: true)
    {
        _resolver = new AssemblyDependencyResolver(assemblyPath);
    }

    protected override Assembly? Load(AssemblyName name)
    {
        if (name.Name is { } simple && (IsShared(simple) || InDefault(simple)))
            return null;
        var path = _resolver.ResolveAssemblyToPath(name);
        return path is null ? null : LoadFromAssemblyPath(path);
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
    }

    private static bool IsShared(string simple) =>
        SharedAssemblies.Contains(simple, StringComparer.OrdinalIgnoreCase);

    private static bool InDefault(string simple) => Default.Assemblies.Any(assembly =>
        string.Equals(assembly.GetName().Name, simple, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Loads installed programs: one collectible context per assembly, the
/// contract stamp checked before anything of the program's runs, its
/// entry built and asked for definitions, and every way that can go
/// wrong turned into a <see cref="ProgramRefusal"/> for that one
/// program while the shell carries on. Definitions are also checked
/// against each other here - a settings key or a name a built-in or an
/// earlier program already owns refuses the later one - so the
/// <see cref="Shell"/> constructor's throw stays a backstop for
/// programmer error rather than something a stale install can reach.
/// </summary>
public sealed class ProgramLoader : IProgramReloader
{
    private readonly ProgramServices _services;
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly HashSet<string> _settingsKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<LoadedProgram> _loaded = new();
    private readonly Dictionary<LoadedProgram, List<ProgramRecord>> _records = new();

    /// <summary>Keys whose installed version is waiting for the
    /// running one's last instance to close.</summary>
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);

    private Shell? _shell;

    public ProgramLoader(ProgramServices services) => _services = services;

    /// <summary>Everything currently loaded.</summary>
    public IReadOnlyList<LoadedProgram> Loaded => _loaded;

    /// <summary>Connect to the shell once it exists: reloads go
    /// through it, and it says when a program's last instance closes,
    /// which is when a deferred update applies.</summary>
    public void Attach(Shell shell)
    {
        _shell = shell;
        shell.LastInstanceClosed = OnLastInstanceClosed;
        _services.Programs.Reloader = this;
    }

    /// <summary>Register what the executable carries, so loaded
    /// programs are checked against it. Built-ins come first and win
    /// collisions.</summary>
    public void AddBuiltIn(IEnumerable<ProgramDefinition> definitions)
    {
        foreach (var definition in definitions)
        {
            _names.Add(definition.Name);
            if (definition.SettingsKey is { } key)
                _settingsKeys.Add(key);
            _services.Programs.Add(new ProgramRecord(
                definition.Name, ProgramSource.BuiltIn, Key: null, Version: null, Directory: null));
        }
    }

    /// <summary>Scan every root and load what each holds: per key, the
    /// highest version that loads - a refused update falls back to the
    /// version below it, with the refusal still reported - and the
    /// first root to claim a key wins. Every root is verified
    /// against the services' trust. What
    /// loaded is returned and its definitions are in
    /// <see cref="ProgramReport.Programs"/>.</summary>
    public IReadOnlyList<LoadedProgram> LoadAll(IEnumerable<ProgramRoot> roots) =>
        LoadAll(roots, check: null);

    /// <summary>The same, as part of a launch: what the launch has
    /// already verified is not read again.</summary>
    public IReadOnlyList<LoadedProgram> LoadAll(IEnumerable<ProgramRoot> roots, StartupCheck? check)
    {
        var loaded = new List<LoadedProgram>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            var (installed, refused) = ProgramPackage.Scan(
                root.Path, _services.Trust, onlyKey: null, check);
            foreach (var refusal in refused)
                _services.Programs.Refuse(refusal);
            foreach (var versions in installed.GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (!seenKeys.Add(versions.Key))
                    continue;
                foreach (var program in versions)
                    if (Load(program) is { } result)
                    {
                        loaded.Add(result);
                        break;
                    }
            }
        }
        return loaded;
    }

    /// <summary>What a sweep of a root must leave standing: for each
    /// loaded program, the install it runs from, the one below it (the
    /// rollback: an older version, or an older generation of the same
    /// one), and anything above it - a newer version that refused to
    /// load is not stale, it is waiting for the shell that can load it,
    /// and deleting it would make the user install it again.</summary>
    public IEnumerable<string> DirectoriesToKeep(string root, IEnumerable<LoadedProgram> loaded) =>
        DirectoriesToKeep(root, loaded, check: null);

    /// <summary>The same, as part of a launch.</summary>
    public IEnumerable<string> DirectoriesToKeep(
        string root, IEnumerable<LoadedProgram> loaded, StartupCheck? check)
    {
        var (installed, _) = ProgramPackage.Scan(root, _services.Trust, onlyKey: null, check);
        foreach (var program in loaded)
        {
            var key = program.Installed.Key;
            // Highest first, as the scan orders them.
            var installs = installed
                .Where(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var running = installs.FindIndex(p => string.Equals(
                p.Directory, program.Installed.Directory, StringComparison.OrdinalIgnoreCase));
            // Loaded from elsewhere (another root): nothing here is its
            // rollback, so nothing here is stale either.
            var last = running < 0 ? installs.Count - 1 : running + 1;
            for (var i = 0; i <= last && i < installs.Count; i++)
                yield return installs[i].Directory;
        }
    }

    /// <summary>Load one installed program, or refuse it into the
    /// report and return null. Nothing here throws for a bad program;
    /// the rule of section 4.5.</summary>
    public LoadedProgram? Load(ProgramPackage.Installed program)
    {
        var context = new ProgramLoadContext(program.Key, program.AssemblyPath);
        try
        {
            var definitions = LoadDefinitions(context, program);
            // Only once the program has been accepted: a refusal runs
            // nothing of the program's and leaves nothing behind.
            var result = new LoadedProgram(program, definitions, context)
            {
                Warmup = context.Program is { } assembly
                    ? ProgramWarmup.Start(assembly, program.Key)
                    : null,
            };
            var records = new List<ProgramRecord>();
            foreach (var definition in definitions)
            {
                _names.Add(definition.Name);
                if (definition.SettingsKey is { } key)
                    _settingsKeys.Add(key);
                var record = new ProgramRecord(
                    definition.Name, ProgramSource.Installed,
                    program.Key, program.Version.ToString(), program.Directory);
                records.Add(record);
                _services.Programs.Add(record);
            }
            _loaded.Add(result);
            _records[result] = records;
            return result;
        }
        catch (Exception e)
        {
            _services.Programs.Refuse(
                new ProgramRefusal(program.Key, program.Version.ToString(), e.Message));
            context.Unload();
            return null;
        }
    }

    /// <summary>The load proper, as a sequence of refusals in the
    /// order they can be detected. Each throws a
    /// <see cref="ProgramLoadException"/> whose message is the
    /// refusal's reason; anything else that escapes is wrapped by the
    /// caller with its own message, which is usually right
    /// (<c>BadImageFormatException</c> says what it means).</summary>
    private List<ProgramDefinition> LoadDefinitions(
        ProgramLoadContext context, ProgramPackage.Installed program)
    {
        var assembly = context.LoadFromAssemblyPath(program.AssemblyPath);
        context.Program = assembly;
        ProgramAssemblyAttribute? attribute;
        try
        {
            attribute = assembly.GetCustomAttribute<ProgramAssemblyAttribute>();
        }
        catch (Exception e) when (e is TypeLoadException or FileLoadException
            or FileNotFoundException or MissingMethodException)
        {
            throw new ProgramLoadException(
                $"built against a different Lightspeed ({e.GetType().Name})");
        }
        if (attribute is null)
            throw new ProgramLoadException("not a Lightspeed program assembly");
        if (attribute.ContractVersion != ProgramAssemblyAttribute.CurrentContractVersion)
            throw new ProgramLoadException(
                $"built for contract version {attribute.ContractVersion}; this Lightspeed is version {ProgramAssemblyAttribute.CurrentContractVersion}");
        if (!typeof(IProgramEntry).IsAssignableFrom(attribute.Entry))
            throw new ProgramLoadException(
                $"{attribute.Entry.Name} is not an {nameof(IProgramEntry)}");
        IProgramEntry entry;
        try
        {
            entry = (IProgramEntry)Activator.CreateInstance(attribute.Entry)!;
        }
        catch (MissingMethodException)
        {
            throw new ProgramLoadException(
                $"{attribute.Entry.Name} has no parameterless constructor");
        }
        catch (TargetInvocationException e) when (e.InnerException is { } inner)
        {
            throw new ProgramLoadException($"its entry failed: {inner.Message}");
        }
        List<ProgramDefinition> definitions;
        try
        {
            definitions = entry.Programs(_services).ToList();
        }
        catch (Exception e)
        {
            throw new ProgramLoadException($"its entry failed: {e.Message}");
        }
        if (definitions.Count == 0)
            throw new ProgramLoadException("contributes no programs");
        // Checked as a set before any is accepted, so a package is all
        // in or all out.
        var names = new HashSet<string>(StringComparer.Ordinal);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in definitions)
        {
            if (_names.Contains(definition.Name) || !names.Add(definition.Name))
                throw new ProgramLoadException($"a program named {definition.Name} already exists");
            if (definition.SettingsKey is { } key)
            {
                if (Shell.SettingsKeyConflict(definition, _settingsKeys) is { } reason)
                    throw new ProgramLoadException(reason);
                if (!keys.Add(key))
                    throw new ProgramLoadException($"declares settings key \"{key}\" twice");
            }
        }
        return definitions;
    }

    // -- Reload --

    /// <summary>Apply the newest installed version of a program at run
    /// time. A program with an instance open is not touched: the
    /// update is deferred until its last instance closes, which is
    /// what the user expects of an updater and costs no program any
    /// serialisation of its state. Otherwise the new version is loaded
    /// first, so a refusal changes nothing; only then is the old
    /// generation unregistered and unloaded and the new one
    /// registered. Program state crosses as data - settings documents
    /// are flushed and evicted on the way out and reloaded by the new
    /// generation - which is why a different assembly can pick it
    /// up.</summary>
    public ReloadResult Reload(string key)
    {
        if (_shell is not { } shell)
            throw new InvalidOperationException("the loader is not attached to a shell");
        var root = _services.ProgramsRoot;
        // This runs on the app thread, so only this program's
        // directory is read: another's sounds are not hashed to
        // update this one.
        var candidates = ProgramPackage.Scan(root, _services.Trust, key).Installed
            .Where(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (candidates.Count == 0)
            return new ReloadResult(ReloadOutcome.NotInstalled, $"Nothing is installed as {key}.");
        var old = _loaded.FirstOrDefault(p =>
            string.Equals(p.Installed.Key, key, StringComparison.OrdinalIgnoreCase));
        var newest = candidates[0];
        var name = newest.Manifest.Name;
        // Anything ranked above the loaded install is an update - a
        // newer version, or a later generation of the same one, which
        // is what a dev build reinstalled without a bump lands as; the
        // same bits again landed nothing, so the newest is the loaded
        // one. "Installed", not "running": every program is loaded
        // whether or not an instance is open.
        if (old is not null && newest.CompareTo(old.Installed) <= 0)
            return new ReloadResult(
                ReloadOutcome.UpToDate, $"{name} {old.Installed.Version} is already installed.");

        if (old is not null)
        {
            if (old.Definitions.Any(d => shell.InstancesOf(d.Name).Any()))
            {
                _pending.Add(key);
                return new ReloadResult(
                    ReloadOutcome.Deferred, $"{name} will update when it is closed.");
            }
            // The new generation's names collide with the old one's
            // until it is gone; check the new against everything else.
            Forget(old);
        }
        LoadedProgram? fresh = null;
        foreach (var candidate in candidates)
        {
            // Nothing at or below the loaded install is an update.
            if (old is not null && candidate.CompareTo(old.Installed) <= 0)
                break;
            if (Load(candidate) is { } result)
            {
                fresh = result;
                break;
            }
        }
        if (fresh is null)
        {
            if (old is not null)
                Remember(old);
            var reason = _services.Programs.Refused.LastOrDefault()?.Reason ?? "it did not load";
            return new ReloadResult(
                ReloadOutcome.Refused, $"{name} {newest.Version} did not load: {reason}", reason);
        }
        _pending.Remove(key);
        // The new generation takes the old one's place in the
        // registry: order is the router's tie-break, and a program
        // must not lose folders to another just for having updated.
        int? at = null;
        if (old is not null)
        {
            var places = old.Definitions
                .Select(definition => IndexOf(shell.Definitions, definition))
                .Where(index => index >= 0)
                .ToList();
            if (places.Count > 0)
                at = places.Min();
            foreach (var definition in old.Definitions)
                shell.Unregister(definition);
            foreach (var record in _records[old])
                _services.Programs.Remove(record);
            _records.Remove(old);
            _loaded.Remove(old);
            old.Unload();
        }
        foreach (var definition in fresh.Definitions)
        {
            shell.Register(definition, at);
            if (at is { } index)
                at = index + 1;
        }
        return old is null
            ? new ReloadResult(ReloadOutcome.Started, $"Installed {name} {fresh.Installed.Version}.")
            : new ReloadResult(ReloadOutcome.Updated, $"Updated {name} to {fresh.Installed.Version}.");
    }

    private static int IndexOf(IReadOnlyList<ProgramDefinition> definitions, ProgramDefinition definition)
    {
        for (var i = 0; i < definitions.Count; i++)
            if (ReferenceEquals(definitions[i], definition))
                return i;
        return -1;
    }

    /// <summary>A deferred update applies the moment the program has no
    /// instance left; the result is announced, since the user is
    /// elsewhere by then.</summary>
    private void OnLastInstanceClosed(ProgramDefinition definition)
    {
        var program = _loaded.FirstOrDefault(p => p.Definitions.Contains(definition));
        if (program is null || !_pending.Contains(program.Installed.Key) || _shell is not { } shell)
            return;
        if (program.Definitions.Any(d => shell.InstancesOf(d.Name).Any()))
            return;
        var result = Reload(program.Installed.Key);
        if (result.Outcome != ReloadOutcome.Deferred)
            shell.Announce(result.Message);
    }

    private void Forget(LoadedProgram program)
    {
        foreach (var definition in program.Definitions)
        {
            _names.Remove(definition.Name);
            if (definition.SettingsKey is { } key)
                _settingsKeys.Remove(key);
        }
    }

    private void Remember(LoadedProgram program)
    {
        foreach (var definition in program.Definitions)
        {
            _names.Add(definition.Name);
            if (definition.SettingsKey is { } key)
                _settingsKeys.Add(key);
        }
    }

    private sealed class ProgramLoadException : Exception
    {
        public ProgramLoadException(string message) : base(message)
        {
        }
    }
}
