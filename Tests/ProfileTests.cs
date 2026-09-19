using Lightspeed.Core;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The one-folder profile and the move into it from the two
/// application-data folders it replaced.</summary>
public sealed class ProfileTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "lightspeed-profile-" + Guid.NewGuid().ToString("N"));
    private readonly string _roaming;
    private readonly string _local;
    private readonly Profile _profile;

    public ProfileTests()
    {
        _roaming = Path.Combine(_dir, "Roaming", "Lightspeed");
        _local = Path.Combine(_dir, "Local", "Lightspeed");
        _profile = new Profile(Path.Combine(_dir, "home", ".lightspeed"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private static void Put(string path, string text = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void OldLayout()
    {
        Put(Path.Combine(_roaming, "bindings.json"), "bindings");
        Put(Path.Combine(_roaming, "media-player.json.corrupt"), "sidecar");
        Put(Path.Combine(_roaming, "index.log"), "log");
        Put(Path.Combine(_roaming, "rclone.conf"), "conf");
        Put(Path.Combine(_roaming, "rclone.pass"), "pass");
        Put(Path.Combine(_roaming, "rclone", "rclone.exe"), "exe");
        Put(Path.Combine(_roaming, "drive-cache", "abc.ogg"), "audio");
        Put(Path.Combine(_roaming, "blindatro", "saves", "run.json"), "save");
        Put(Path.Combine(_local, "programs", "wikipedia", "1.0.0", "manifest.json"), "manifest");
        Put(Path.Combine(_local, "downloads", "wick.lsi"), "package");
        Put(Path.Combine(_local, "road", "presets", "adder.rm"), "preset");
        Put(Path.Combine(_local, "crash.txt"), "crash");
    }

    [Fact]
    public void EverythingTheOldFoldersHeldLandsInItsNewPlace()
    {
        OldLayout();

        Assert.Empty(_profile.MigrateFrom(_roaming, _local));

        string Read(params string[] parts) => File.ReadAllText(Path.Combine(parts));
        Assert.Equal("bindings", Read(_profile.Settings, "bindings.json"));
        Assert.Equal("sidecar", Read(_profile.Settings, "media-player.json.corrupt"));
        Assert.Equal("log", Read(_profile.Logs, "index.log"));
        Assert.Equal("crash", Read(_profile.Logs, "crash.txt"));
        Assert.Equal("conf", Read(_profile.Rclone, "rclone.conf"));
        Assert.Equal("pass", Read(_profile.Rclone, "rclone.pass"));
        Assert.Equal("exe", Read(_profile.Rclone, "rclone.exe"));
        Assert.Equal("audio", Read(_profile.DriveCache, "abc.ogg"));
        // A program's folder keeps its key and its shape.
        Assert.Equal("save", Read(_profile.Data, "blindatro", "saves", "run.json"));
        Assert.Equal("preset", Read(_profile.Data, "road", "presets", "adder.rm"));
        Assert.Equal("manifest", Read(_profile.Programs, "wikipedia", "1.0.0", "manifest.json"));
        Assert.Equal("package", Read(_profile.Downloads, "wick.lsi"));
        // Emptied, the old folders go.
        Assert.False(Directory.Exists(_roaming));
        Assert.False(Directory.Exists(_local));
    }

    [Fact]
    public void WhatIsAlreadyInTheProfileIsNeverOverwritten()
    {
        OldLayout();
        Put(Path.Combine(_profile.Settings, "bindings.json"), "newer");

        _profile.MigrateFrom(_roaming, _local);

        Assert.Equal("newer", File.ReadAllText(Path.Combine(_profile.Settings, "bindings.json")));
        // The loser stays where it was rather than being lost, and so
        // does the folder that still holds it.
        Assert.Equal("bindings", File.ReadAllText(Path.Combine(_roaming, "bindings.json")));
    }

    [Fact]
    public void ASecondRunAndAMachineWithNothingToMoveAreBothQuiet()
    {
        Assert.Empty(_profile.MigrateFrom(_roaming, _local));
        Assert.False(Directory.Exists(_profile.Root));

        OldLayout();
        _profile.MigrateFrom(_roaming, _local);
        Assert.Empty(_profile.MigrateFrom(_roaming, _local));
    }

    [Fact]
    public void AnUnknownFileInTheOldFolderIsLeftWhereItIs()
    {
        Put(Path.Combine(_roaming, "notes.txt"), "mine");

        _profile.MigrateFrom(_roaming, _local);

        Assert.Equal("mine", File.ReadAllText(Path.Combine(_roaming, "notes.txt")));
    }

    [Fact]
    public void AProgramsDataFolderIsBesideTheSettingsNotAmongThem()
    {
        var store = new SettingsStore(_profile.Settings, _profile.Data);
        Assert.Equal(_profile.Data, new SettingsService(store).DataPath);
        // One temp directory is still the whole store for a test.
        Assert.Equal(_dir, new SettingsStore(_dir).DataPath);
    }
}
