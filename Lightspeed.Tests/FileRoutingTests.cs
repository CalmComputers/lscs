using Lightspeed.Core;
using Xunit;

namespace Lightspeed.Tests;

public sealed class FileRoutingTests
{
    private static readonly ProgramDefinition Editor = new()
    {
        Name = "Editor",
        Capabilities = new Capability[] { new Capability.OpensFiles("txt", "md") },
        Build = _ => { },
    };

    private static readonly ProgramDefinition Explorer = new()
    {
        Name = "Explorer",
        Capabilities = new Capability[] { new Capability.OpensFolders() },
        Build = _ => { },
    };

    private static FileRouter NewRouter() => new(new[] { Editor, Explorer });

    [Fact]
    public void FoldersGoToTheFolderOpeningProgram()
    {
        Assert.Equal(new OpenRoute.Internal("Explorer"),
            NewRouter().Resolve(@"C:\Users", isDirectory: true));
    }

    [Fact]
    public void FoldersAreUnresolvedWithoutAFolderProgram()
    {
        var router = new FileRouter(new[] { Editor });
        Assert.Null(router.Resolve(@"C:\Users", isDirectory: true));
    }

    [Fact]
    public void RegistryMatchesByExtensionCaseInsensitively()
    {
        Assert.Equal(new OpenRoute.Internal("Editor"),
            NewRouter().Resolve(@"C:\NOTES.TXT", isDirectory: false));
    }

    [Fact]
    public void ExecutablesRunWhenNothingClaimsThem()
    {
        Assert.Equal(new OpenRoute.RunExecutable(),
            NewRouter().Resolve(@"C:\tools\thing.exe", isDirectory: false));
    }

    [Fact]
    public void UnknownExtensionsAreUnresolved()
    {
        Assert.Null(NewRouter().Resolve(@"C:\data.xyz", isDirectory: false));
        Assert.Null(NewRouter().Resolve(@"C:\no-extension", isDirectory: false));
    }

    [Fact]
    public void OverrideBeatsTheRegistry()
    {
        var router = NewRouter();
        router.SetOverride(".TXT", new SavedOpener { Kind = OpenerKind.External, Exe = @"C:\np.exe" });

        Assert.Equal(new OpenRoute.External(@"C:\np.exe"),
            router.Resolve(@"C:\notes.txt", isDirectory: false));
    }

    [Fact]
    public void OverrideNamingAMissingProgramFallsThrough()
    {
        var router = NewRouter();
        router.SetOverride("txt", new SavedOpener { Kind = OpenerKind.Internal, Program = "Gone" });

        Assert.Equal(new OpenRoute.Internal("Editor"),
            router.Resolve(@"C:\notes.txt", isDirectory: false));
    }

    [Fact]
    public void ClearedOverrideRestoresTheLadder()
    {
        var router = NewRouter();
        router.SetOverride("txt", new SavedOpener { Kind = OpenerKind.Executable });
        router.ClearOverride("txt");

        Assert.Equal(new OpenRoute.Internal("Editor"),
            router.Resolve(@"C:\notes.txt", isDirectory: false));
    }

    [Fact]
    public void SettingsRoundTripPreservesOverrides()
    {
        var router = NewRouter();
        router.SetOverride("txt", new SavedOpener { Kind = OpenerKind.External, Exe = @"C:\np.exe" });
        router.SetOverride("ogg", new SavedOpener { Kind = OpenerKind.Internal, Program = "Editor" });

        var restored = NewRouter();
        restored.LoadSettings(router.ToSettings());

        Assert.Equal(new OpenRoute.External(@"C:\np.exe"),
            restored.Resolve(@"C:\a.txt", isDirectory: false));
        Assert.Equal(new OpenRoute.Internal("Editor"),
            restored.Resolve(@"C:\a.ogg", isDirectory: false));
    }

    [Fact]
    public void ExecutableClassifierIsCaseInsensitiveAndDotless()
    {
        Assert.True(Executables.IsExecutablePath(@"C:\SETUP.MSI"));
        Assert.True(Executables.IsExecutableExtension("bat"));
        Assert.False(Executables.IsExecutableExtension("ps1"));
        Assert.False(Executables.IsExecutablePath(@"C:\readme"));
        Assert.Equal("txt", Executables.ExtensionOf(@"C:\A.TXT"));
        Assert.Equal("", Executables.ExtensionOf(@"C:\readme"));
    }
}
