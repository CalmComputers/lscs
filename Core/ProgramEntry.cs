namespace Lightspeed.Core;

/// <summary>
/// The shell services every program may ask for, handed to a program
/// assembly's entry point. What belongs here is what the shell owns and
/// keeps for the process: the index, the user's subscription to it, its
/// log, and the settings layer. A dependency one program owns - the
/// Wikipedia reader's API client, and whatever the next program invents
/// - stays in that program's own factory; a shell-wide type with a slot
/// per program is the shape to avoid.
/// </summary>
public sealed class ProgramServices
{
    public required FileIndexService Index { get; init; }
    public required IndexSubscriptions Subscriptions { get; init; }
    public required IndexLog IndexLog { get; init; }
    public required SettingsService Settings { get; init; }

    /// <summary>What loaded and what was refused, filled in as the
    /// entry point proceeds. Read by Settings' Programs page, which is
    /// why it is a service rather than a return value.</summary>
    public ProgramReport Programs { get; init; } = new();

    /// <summary>Where a package installs to: the user's programs
    /// layout. Tests point it at a temp directory.</summary>
    public string ProgramsRoot { get; init; } = ProgramPackage.DefaultRoot;

    /// <summary>Whose packages are accepted: CalmComputers' keys, and
    /// the keys and unsigned packages the user approved (the entry
    /// point binds the <c>trust</c> document). Tests trust an
    /// ephemeral key of their own.</summary>
    public PackageTrust Trust { get; init; } = PackageTrust.Default;

    /// <summary>The folders programs install from by themselves.
    /// Null where nothing watches (tests, unless one is given).</summary>
    public ProgramWatch? Watch { get; init; }

    private ProgramInstaller? _installer;

    /// <summary>Installing what is published on GitHub: one feed client,
    /// one download at a time, shared by Settings' page and Home's
    /// search. Shell-owned because installing is the shell's contract
    /// with the user, not a program's. Tests put a fake feed behind
    /// it.</summary>
    public ProgramInstaller Installer
    {
        get => _installer ??= new ProgramInstaller(
            new ProgramFeedClient(), Programs, ProgramsRoot, Trust,
            ProgramInstaller.DefaultDownloads(ProgramsRoot));
        init => _installer = value;
    }
}

/// <summary>
/// What a program assembly exposes: one type with a parameterless
/// constructor, named by <see cref="ProgramAssemblyAttribute"/>, whose
/// <see cref="Programs"/> returns the definitions it contributes.
///
/// Programs compiled into the executable implement this too. One path,
/// or the path only loaded programs take will rot.
///
/// Tests do not come through here - they build a
/// <see cref="ProgramDefinition"/> from a program's own factory and hand
/// it to the harness, which keeps a program's tests independent of
/// whether that program is currently internal or loaded. The discovery
/// path gets a test of its own.
/// </summary>
public interface IProgramEntry
{
    /// <summary>The definitions this assembly contributes. Called once
    /// at startup. Throwing refuses this assembly and no other.</summary>
    IEnumerable<ProgramDefinition> Programs(ProgramServices services);
}

/// <summary>
/// Marks an assembly as carrying Lightspeed programs and names the
/// <see cref="IProgramEntry"/> to build. Applied once per assembly, so
/// the loader reads one attribute rather than scanning every type.
///
/// <see cref="ContractVersion"/> is the shape of
/// <see cref="ProgramDefinition"/>, <see cref="Capability"/>, and
/// <see cref="Shell"/> that the assembly was compiled against. Programs
/// are first-party and rebuilt together, so this is not a compatibility
/// scheme; it exists because the feature's whole point is that a user
/// can end up holding one stale assembly beside five current ones, and
/// a mismatch should be a refusal naming the program rather than a
/// TypeLoadException at first use.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class ProgramAssemblyAttribute : Attribute
{
    /// <summary>The current contract shape. Bump it when a change to
    /// the program-facing surface would break an assembly compiled
    /// against the previous one. 2: <c>Shell.OpenPath</c> returns
    /// bool. 3: <c>ProgramContext.Resume</c> removed with the resume
    /// path; scoring moved from <c>SearchScoring.MatchScore</c> to
    /// SRUI's <c>Fuzzy</c>. 4: <c>IAudioService.ProbeDurationMs</c>
    /// added. 6: <c>DirectoryPane.EnterOnFolder</c> added, defaulting
    /// to Deliver; a pane that means Enter to descend must say so.
    /// 8: frecency scores are decayed reals, not whole counts
    /// (<c>RecencyService.FrecencyScore</c>, <c>FrequentPath.Score</c>),
    /// and the search providers' constructors take more. 9:
    /// <c>DriveEntry</c> carries <c>Created</c> and <c>IndexHit</c>
    /// carries <c>Created</c> and <c>Id</c>, so their constructors took
    /// parameters, and <c>FileEntry</c>'s takes the id; a drive built
    /// against the four-argument <c>DriveEntry</c> fails to load.
    /// 12: SRUI's <c>TabControl</c> is a <c>ListBox&lt;Tab&gt;</c>, its
    /// <c>ActiveTab</c> a <c>Tab</c> and <c>Tabs</c> a list of them.
    /// 13: programs come from GitHub, so <c>ServerSettings</c> lost its
    /// address and key, and the feed's constructors take less.</summary>
    public const int CurrentContractVersion = 13;

    public ProgramAssemblyAttribute(Type entry) => Entry = entry;

    /// <summary>The <see cref="IProgramEntry"/> implementation, which
    /// must have a parameterless constructor.</summary>
    public Type Entry { get; }

    /// <summary>Defaults to the version the assembly compiled against,
    /// which is the answer that stays correct without being
    /// maintained.</summary>
    public int ContractVersion { get; init; } = CurrentContractVersion;
}
