using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.Home;
using Lightspeed.Wikipedia;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>
/// The discovery path, driven for real: a layout on disk, the loader,
/// and the shell. Wikipedia is the happy path, copied from this test
/// run's own output into a temp layout. The refusals need assemblies
/// that are wrong in specific ways, which <see cref="Emit"/> produces
/// at test time with <see cref="PersistedAssemblyBuilder"/> rather than
/// as test-only projects.
/// </summary>
public sealed class ProgramLoaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));

    private readonly string _root;
    private readonly FileIndexService _index = new();
    private readonly ProgramServices _services;

    public ProgramLoaderTests()
    {
        _root = Path.Combine(_dir, "programs");
        Directory.CreateDirectory(_root);
        var settings = new SettingsService(new SettingsStore(Path.Combine(_dir, "settings")));
        _services = new ProgramServices
        {
            Index = _index,
            Subscriptions = new IndexSubscriptions(_index, settings),
            IndexLog = new IndexLog(_dir),
            Settings = settings,
            Trust = TestSigning.Trust,
        };
    }

    public void Dispose()
    {
        _index.Dispose();
        // A loaded assembly's file is locked until its context is
        // collected, which nothing here waits for; leave the directory
        // if the OS refuses.
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string WikipediaAssembly => typeof(WikipediaEntry).Assembly.Location;

    /// <summary>Install an assembly into the layout as
    /// <c>key/version</c>, signed with the suite's key, the way a
    /// user's install lands.</summary>
    private string Place(string key, string version, string assemblyPath) =>
        TestSigning.Place(_root, key, version, assemblyPath, key);

    private enum EntryShape
    {
        Empty,
        NoDefaultConstructor,
        Throws,
    }

    /// <summary>An assembly carrying an <see cref="IProgramEntry"/> of
    /// the given shape, stamped (or not) with the given contract
    /// version (null: the attribute's default).</summary>
    private string Emit(string name, bool stamped = true, int? contractVersion = null,
        EntryShape shape = EntryShape.Empty)
    {
        var builder = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
        var module = builder.DefineDynamicModule(name);
        var entry = module.DefineType(
            "Fixture.Entry", TypeAttributes.Public | TypeAttributes.Class,
            typeof(object), new[] { typeof(IProgramEntry) });
        if (shape == EntryShape.NoDefaultConstructor)
        {
            var ctor = entry.DefineConstructor(
                MethodAttributes.Public, CallingConventions.Standard, new[] { typeof(int) });
            var il = ctor.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
            il.Emit(OpCodes.Ret);
        }
        else
        {
            entry.DefineDefaultConstructor(MethodAttributes.Public);
        }
        var programs = entry.DefineMethod(
            nameof(IProgramEntry.Programs),
            MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig
                | MethodAttributes.NewSlot | MethodAttributes.Final,
            typeof(IEnumerable<ProgramDefinition>), new[] { typeof(ProgramServices) });
        var body = programs.GetILGenerator();
        if (shape == EntryShape.Throws)
        {
            body.Emit(OpCodes.Ldstr, "fixture refused");
            body.Emit(OpCodes.Newobj,
                typeof(InvalidOperationException).GetConstructor(new[] { typeof(string) })!);
            body.Emit(OpCodes.Throw);
        }
        else
        {
            body.Emit(OpCodes.Call,
                typeof(Array).GetMethod(nameof(Array.Empty))!.MakeGenericMethod(typeof(ProgramDefinition)));
            body.Emit(OpCodes.Ret);
        }
        entry.DefineMethodOverride(programs, typeof(IProgramEntry).GetMethod(nameof(IProgramEntry.Programs))!);
        var entryType = entry.CreateType();
        if (stamped)
        {
            var attributeCtor = typeof(ProgramAssemblyAttribute).GetConstructor(new[] { typeof(Type) })!;
            var versionProperty = typeof(ProgramAssemblyAttribute)
                .GetProperty(nameof(ProgramAssemblyAttribute.ContractVersion))!;
            builder.SetCustomAttribute(contractVersion is { } version
                ? new CustomAttributeBuilder(
                    attributeCtor, new object[] { entryType },
                    new[] { versionProperty }, new object[] { version })
                : new CustomAttributeBuilder(attributeCtor, new object[] { entryType }));
        }
        var path = Path.Combine(_dir, name + ".dll");
        builder.Save(path);
        return path;
    }

    private string LoadOneAndReadRefusal(string key, string assemblyPath)
    {
        Place(key, "1.0.0", assemblyPath);
        var loaded = new ProgramLoader(_services).LoadAll(new[] { new ProgramRoot(_root, Signed: true) });
        Assert.Empty(loaded);
        var refusal = Assert.Single(_services.Programs.Refused);
        Assert.Equal(key, refusal.Key);
        Assert.Equal("1.0.0", refusal.Version);
        return refusal.Reason;
    }

    [Fact]
    public void WickLoadsFromTheLayout()
    {
        Place("wikipedia", "1.2.3", WikipediaAssembly);
        var loaded = new ProgramLoader(_services).LoadAll(new[] { new ProgramRoot(_root, Signed: true) });

        var program = Assert.Single(loaded);
        var definition = Assert.Single(program.Definitions);
        Assert.Equal(WikipediaProgram.ProgramName, definition.Name);
        Assert.Empty(_services.Programs.Refused);
        var record = Assert.Single(_services.Programs.Programs);
        Assert.Equal(ProgramSource.Installed, record.Source);
        Assert.Equal("wikipedia", record.Key);
        Assert.Equal("1.2.3", record.Version);
        // A separate copy of the assembly, as in production — not the
        // one this test project references.
        Assert.NotSame(typeof(WikipediaEntry).Assembly, definition.Build.Method.Module.Assembly);
    }

    [Fact]
    public void ALoadedProgramRunsUnderTheShell()
    {
        Place("wikipedia", "1.0.0", WikipediaAssembly);
        var loaded = new ProgramLoader(_services).LoadAll(new[] { new ProgramRoot(_root, Signed: true) });
        using var ui = new ShellTestUi(loaded.SelectMany(p => p.Definitions).ToArray());

        Assert.NotNull(ui.Shell.Spawn(WikipediaProgram.ProgramName));
        Assert.Contains(ui.Spoken(), s => s.Contains(WikipediaProgram.ProgramName));
        Assert.Single(ui.Shell.InstancesOf(WikipediaProgram.ProgramName));
    }

    [Fact]
    public void TheHighestVersionWins()
    {
        Place("wikipedia", "1.0.0", Emit("Stale", contractVersion: 0));
        Place("wikipedia", "2.0.0", WikipediaAssembly);
        var loaded = new ProgramLoader(_services).LoadAll(new[] { new ProgramRoot(_root, Signed: true) });

        Assert.Equal(new Version(2, 0, 0), Assert.Single(loaded).Installed.Version);
        Assert.Empty(_services.Programs.Refused);
    }

    [Fact]
    public void ARefusedUpdateFallsBackToTheVersionBelowIt()
    {
        Place("wikipedia", "1.0.0", WikipediaAssembly);
        Place("wikipedia", "2.0.0", Emit("Stale", contractVersion: 0));
        var loaded = new ProgramLoader(_services).LoadAll(new[] { new ProgramRoot(_root, Signed: true) });

        Assert.Equal(new Version(1, 0, 0), Assert.Single(loaded).Installed.Version);
        // The refusal is still heard: the user installed 2.0.0 and
        // should know why they are running 1.0.0.
        var refusal = Assert.Single(_services.Programs.Refused);
        Assert.Equal("2.0.0", refusal.Version);
        Assert.Single(_services.Programs.Programs);
    }

    [Fact]
    public void TheSweepKeepsTheLoadedVersionAndTheOneBelowIt()
    {
        Place("wikipedia", "1.0.0", WikipediaAssembly);
        Place("wikipedia", "1.5.0", WikipediaAssembly);
        Place("wikipedia", "2.0.0", WikipediaAssembly);
        Place("wikipedia", "3.0.0", Emit("Stale", contractVersion: 0));
        Directory.CreateDirectory(Path.Combine(_root, "wikipedia", "not-a-version"));
        var loaded = new ProgramLoader(_services).LoadAll(new[] { new ProgramRoot(_root, Signed: true) });
        Assert.Equal(new Version(2, 0, 0), Assert.Single(loaded).Installed.Version);

        var removed = ProgramPackage.Sweep(_root, new ProgramLoader(_services).VersionsToKeep(_root, loaded));

        var remaining = Directory.GetDirectories(Path.Combine(_root, "wikipedia"))
            .Select(Path.GetFileName).Order().ToArray();
        // 2.0.0 is loaded, 1.5.0 is the rollback, 3.0.0 was refused but
        // is newer — it waits for a shell that can load it — and 1.0.0
        // is stale and goes; what is not a version is not the sweep's
        // to judge.
        Assert.Equal(new[] { "1.5.0", "2.0.0", "3.0.0", "not-a-version" }, remaining);
        Assert.Equal(Path.Combine(_root, "wikipedia", "1.0.0"), Assert.Single(removed));
    }

    [Fact]
    public void TheFirstRootToClaimAKeyWins()
    {
        var second = Path.Combine(_dir, "programs-2");
        Directory.CreateDirectory(second);
        Place("wikipedia", "9.0.0", Emit("Stale", contractVersion: 0));
        Directory.Move(Path.Combine(_root, "wikipedia"), Path.Combine(second, "wikipedia"));
        Place("wikipedia", "1.0.0", WikipediaAssembly);
        var loaded = new ProgramLoader(_services).LoadAll(new[] { new ProgramRoot(_root, Signed: true), new ProgramRoot(second, Signed: true) });

        Assert.Equal(new Version(1, 0, 0), Assert.Single(loaded).Installed.Version);
        Assert.Empty(_services.Programs.Refused);
    }

    [Fact]
    public void AStaleContractStampIsRefused()
    {
        var reason = LoadOneAndReadRefusal("stale", Emit("Stale", contractVersion: 0));
        Assert.Contains("contract version 0", reason);
        Assert.Contains(
            $"version {ProgramAssemblyAttribute.CurrentContractVersion}", reason);
    }

    [Fact]
    public void AnUnstampedAssemblyIsRefused()
    {
        var reason = LoadOneAndReadRefusal("plain", Emit("Plain", stamped: false));
        Assert.Equal("not a Lightspeed program assembly", reason);
    }

    [Fact]
    public void AnEntryWithoutAParameterlessConstructorIsRefused()
    {
        var reason = LoadOneAndReadRefusal(
            "noctor", Emit("NoCtor", shape: EntryShape.NoDefaultConstructor));
        Assert.Contains("no parameterless constructor", reason);
    }

    [Fact]
    public void AThrowingEntryIsRefused()
    {
        var reason = LoadOneAndReadRefusal("throws", Emit("Throws", shape: EntryShape.Throws));
        Assert.Equal("its entry failed: fixture refused", reason);
    }

    [Fact]
    public void AnEmptyEntryIsRefused()
    {
        var reason = LoadOneAndReadRefusal("empty", Emit("Empty"));
        Assert.Equal("contributes no programs", reason);
    }

    [Fact]
    public void SomethingThatIsNotAnAssemblyIsRefused()
    {
        var garbage = Path.Combine(_dir, "Garbage.dll");
        File.WriteAllBytes(garbage, new byte[] { 1, 2, 3, 4 });
        var reason = LoadOneAndReadRefusal("garbage", garbage);
        Assert.NotEmpty(reason);
    }

    [Fact]
    public void ANameABuiltInOwnsIsRefused()
    {
        var loader = new ProgramLoader(_services);
        loader.AddBuiltIn(new[]
        {
            new ProgramDefinition { Name = WikipediaProgram.ProgramName, Build = _ => { } },
        });
        Place("wikipedia", "1.0.0", WikipediaAssembly);

        Assert.Empty(loader.LoadAll(new[] { new ProgramRoot(_root, Signed: true) }));
        var refusal = Assert.Single(_services.Programs.Refused);
        Assert.Contains($"named {WikipediaProgram.ProgramName} already exists", refusal.Reason);
        // The built-in is still listed; the refused program is not.
        Assert.Single(_services.Programs.Programs);
    }

    [Fact]
    public void ADamagedInstallIsReportedNotSkipped()
    {
        Directory.CreateDirectory(ProgramPackage.VersionDirectory(_root, "broken", "1.0.0"));
        Directory.CreateDirectory(Path.Combine(_root, "odd", "latest"));
        var loaded = new ProgramLoader(_services).LoadAll(new[] { new ProgramRoot(_root, Signed: true) });

        Assert.Empty(loaded);
        Assert.Equal(2, _services.Programs.Refused.Count);
        Assert.Contains(_services.Programs.Refused,
            r => r.Key == "broken" && r.Reason.Contains(ProgramPackage.ManifestFileName));
        Assert.Contains(_services.Programs.Refused,
            r => r.Key == "odd" && r.Version == "latest");
    }

    [Fact]
    public void AMissingRootIsEmpty()
    {
        var loaded = new ProgramLoader(_services)
            .LoadAll(new[] { new ProgramRoot(Path.Combine(_dir, "nowhere"), Signed: true) });
        Assert.Empty(loaded);
        Assert.Empty(_services.Programs.Refused);
    }

    // ── Dropping a program ──

    /// <summary>The definition-level counterpart of
    /// <see cref="TeardownTests"/>: once a loaded program is
    /// unregistered and its context unloaded, nothing the shell or
    /// Home holds reaches its definition. Object reachability, not
    /// context collection — the latter is never asserted on.</summary>
    [Fact]
    public void AnUnregisteredProgramsDefinitionIsUnreachable()
    {
        var (ui, home) = OpenWithWick();
        using (ui)
        {
            var probe = SpawnAndDrop(ui, home);
            Assert.True(BecomesUnreachable(probe), "the dropped definition is still reachable");
            Assert.DoesNotContain(ui.Shell.Definitions, d => d.Name == WikipediaProgram.ProgramName);
            Assert.Throws<ArgumentException>(() => ui.Shell.Spawn(WikipediaProgram.ProgramName));
        }
    }

    private LoadedProgram? _loaded;

    /// <summary>Load, build the shell, spawn Home — in a frame of its
    /// own, so the definitions array handed to the shell is not a
    /// temporary a Debug-built test method keeps alive on its
    /// stack.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private (ShellTestUi Ui, HostedApp Home) OpenWithWick()
    {
        Place("wikipedia", "1.0.0", WikipediaAssembly);
        _loaded = Assert.Single(new ProgramLoader(_services).LoadAll(new[] { new ProgramRoot(_root, Signed: true) }));
        var ui = new ShellTestUi(
            new[] { HomeProgram.Create() }.Concat(_loaded.Definitions).ToArray());
        var home = ui.Shell.Spawn("Home")!;
        ui.Drain();
        return (ui, home);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference<ProgramDefinition> SpawnAndDrop(ShellTestUi ui, HostedApp home)
    {
        var definition = ui.Shell.Definitions.Single(d => d.Name == WikipediaProgram.ProgramName);
        var probe = new WeakReference<ProgramDefinition>(definition);
        Assert.NotNull(ui.Shell.Spawn(WikipediaProgram.ProgramName));
        ui.Drain();
        Assert.True(ui.Shell.Unregister(definition));
        ui.Drain();
        // Home's lists catch up on its pulse.
        home.App.SetNow(home.App.Now + 200);
        ui.Drain();
        // What production does once the shell has let go: request the
        // context's collection, and drop the loaded program with it.
        _loaded!.Unload();
        _loaded = null;
        return probe;
    }

    private static bool BecomesUnreachable(WeakReference<ProgramDefinition> probe)
    {
        for (var i = 0; i < 200; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (!probe.TryGetTarget(out _))
                return true;
            Thread.Sleep(10);
        }
        return false;
    }
}
