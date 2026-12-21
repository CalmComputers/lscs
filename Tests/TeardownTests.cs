using System.Runtime.CompilerServices;
using Lightspeed.Core;
using Lightspeed.Editor;
using Lightspeed.Explorer;
using Lightspeed.Home;
using Lightspeed.MediaPlayer;
using Lightspeed.Settings;
using Lightspeed.Wikipedia;
using Lightspeed.Intfic;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>
/// The teardown rule of docs/architecture.md, section 4.7, as a test: a
/// closed instance is unreachable from anything that outlives it. The
/// shell, the host, and the services hold nothing of an instance once
/// it has closed - no delegate in a host event, no entry in a shell
/// table, no channel in the audio service. Asserted as object
/// reachability under a full collection, which is deterministic; it
/// is <c>AssemblyLoadContext</c> unload that must never be asserted
/// on, and this is not that. The instance's <see cref="SruiApp"/> is
/// the probe: every widget, ticker, and handler hangs off it, so any
/// leaked reference into the instance keeps it alive too.
/// </summary>
public sealed class TeardownTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));

    private readonly FileIndexService _index = new();

    public TeardownTests() => _index.Start();

    public void Dispose()
    {
        _index.Dispose();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Every shipped program, built as the entry point builds
    /// it, so the probe runs against the real factories.</summary>
    private ProgramDefinition[] AllPrograms()
    {
        var settings = new SettingsService(new SettingsStore(_dir));
        var services = new ProgramServices
        {
            Index = _index,
            Subscriptions = new IndexSubscriptions(_index, settings),
            IndexLog = new IndexLog(_dir),
            Settings = settings,
        };
        IProgramEntry[] entries =
        {
            new HomeEntry(),
            new ExplorerEntry(),
            new EditorEntry(),
            new MediaPlayerEntry(),
            new SettingsEntry(),
            new WikipediaEntry(),
            new IntficEntry(),
        };
        return entries.SelectMany(entry => entry.Programs(services)).ToArray();
    }

    public static TheoryData<string> ProgramNames() => new()
    {
        "Home", "Explorer", "Editor", MediaPlayerProgram.ProgramName, "Settings", "Wick", "Intfic",
    };

    [Theory]
    [MemberData(nameof(ProgramNames))]
    public void AClosedInstanceIsUnreachable(string name)
    {
        using var ui = new ShellTestUi(AllPrograms());
        var probe = SpawnAndClose(ui, name);
        Assert.True(BecomesUnreachable(probe), $"{name}'s closed instance is still reachable");
    }

    /// <summary>Collects until the probe is dead, or gives up. A
    /// worker an instance started (a search the test typed runs on the
    /// pool) may hold what it captured
    /// until it finishes - a transient, which the wait absorbs; a
    /// reference the shell or host kept never clears, so a real leak
    /// still fails, only later. Workers are written to capture as
    /// little as they can (see SearchSession.StartStream), so in
    /// practice the first collection is the one that clears.</summary>
    private static bool BecomesUnreachable(WeakReference<SruiApp> probe)
    {
        for (var i = 0; i < 200; i++)
        {
            Collect();
            if (!probe.TryGetTarget(out _))
                return true;
            Thread.Sleep(10);
        }
        return false;
    }

    /// <summary>The probe's sensitivity: a program that leaves a
    /// handler in the host is caught. Without this, a green suite
    /// could mean the probe sees nothing rather than that nothing
    /// leaks.</summary>
    [Fact]
    public void ALeakedHostSubscriptionIsDetected()
    {
        var leaky = new ProgramDefinition
        {
            Name = "Leaky",
            Build = context =>
            {
                var list = new ListBox(context.App, "Leaky list", Array.Empty<string>());
                context.Shell.Host.AppsChanged += () => list.SetItems(Array.Empty<string>());
            },
        };
        using var ui = new ShellTestUi(leaky);
        var probe = SpawnAndClose(ui, "Leaky");
        Collect();
        Assert.True(probe.TryGetTarget(out _));
    }

    /// <summary>Spawn, close, and hand back only a weak reference. Not
    /// inlined, so no JIT-extended local in the caller's frame keeps
    /// the app alive through the collection.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<SruiApp> SpawnAndClose(ShellTestUi ui, string name)
    {
        var hosted = ui.Spawn(name);
        Assert.NotNull(hosted);
        var probe = new WeakReference<SruiApp>(hosted.App);
        hosted.Close();
        ui.Drain();
        return probe;
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
