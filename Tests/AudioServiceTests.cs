using Lightspeed.Core;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The shell-owned audio service: who owns the device period,
/// and who reclaims a program's sound. The channel implementation over
/// a real device is not exercised here - a headless suite has no device
/// - so these pin the ownership rules, which are the point.</summary>
public sealed class AudioServiceTests : IDisposable
{
    private readonly string _settingsDir = Path.Combine(
        Path.GetTempPath(), "lightspeed-audio-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_settingsDir))
            Directory.Delete(_settingsDir, recursive: true);
    }

    private SettingsService Settings() => new(new SettingsStore(_settingsDir));

    /// <summary>A program that opens a channel and hands it back, so a
    /// test can watch what the shell does with it.</summary>
    private static ProgramDefinition Player(string name, List<IAudioChannel> opened) => new()
    {
        Name = name,
        Build = context =>
        {
            opened.Add(context.OpenAudioChannel());
            _ = new ListBox(context.App, name, Array.Empty<string>());
        },
    };

    [Fact]
    public void ThePeriodIsReadAndWrittenThroughTheShellsAudioDocument()
    {
        using var host = MultiAppHost.Headless();
        var settings = Settings();
        var service = new AudioService(host, settings);
        Assert.Equal(AudioSettings.DefaultPeriodFrames, service.PeriodFrames);

        service.PeriodFrames = 256;
        settings.Flush();

        // A fresh service over the same store - what the next launch
        // sees - comes up at the saved size.
        using var next = MultiAppHost.Headless();
        Assert.Equal(256u, new AudioService(next, Settings()).PeriodFrames);
    }

    [Fact]
    public void AOneShotFiresUnderItsOwnProgramsName()
    {
        var definition = new ProgramDefinition
        {
            Name = "Game",
            Build = context =>
            {
                context.PlayOneShot("chips1.ogg", pitch: 1.2f, volume: 0.5f);
                _ = new ListBox(context.App, "Game", Array.Empty<string>());
            },
        };
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Game");

        var shot = Assert.Single(ui.Audio.OneShots);
        Assert.Equal(new FakeOneShot("Game", "chips1.ogg", 1.2f, 0.5f), shot);
        // Nothing to hold: a one-shot opens no channel.
        Assert.Empty(ui.Audio.Channels);
    }

    [Fact]
    public void AChannelIsOpenedUnderItsOwnProgramsName()
    {
        var opened = new List<IAudioChannel>();
        using var ui = new ShellTestUi(Player("Media Player", opened));
        ui.Spawn("Media Player");

        var channel = Assert.Single(ui.Audio.Channels);
        Assert.Equal("Media Player", channel.Owner);
        Assert.Same(channel, Assert.Single(opened));
    }

    [Fact]
    public void TheLastInstanceClosingReleasesTheProgramsAudio()
    {
        var opened = new List<IAudioChannel>();
        using var ui = new ShellTestUi(Player("Media Player", opened));
        var first = ui.Spawn("Media Player")!;
        var second = ui.Spawn("Media Player")!;

        // One instance left: the bus is still in use, so nothing is
        // reclaimed.
        first.Close();
        Assert.Empty(ui.Audio.Released);

        second.Close();
        Assert.Equal(new[] { "Media Player" }, ui.Audio.Released);
    }

    [Fact]
    public void AChannelAnInstanceForgotIsStillReclaimed()
    {
        var opened = new List<IAudioChannel>();
        using var ui = new ShellTestUi(Player("Media Player", opened));
        var hosted = ui.Spawn("Media Player")!;
        var channel = ui.Audio.Channels.Single();

        // The program never disposed it; the shell owns it either way.
        hosted.Close();
        Assert.True(channel.IsDisposed);
    }

    [Fact]
    public void AProgramThatThrowsWhileBuildingLeavesNoAudioBehind()
    {
        var definition = new ProgramDefinition
        {
            Name = "Broken",
            Build = context =>
            {
                context.OpenAudioChannel();
                throw new InvalidOperationException("no");
            },
        };
        using var ui = new ShellTestUi(definition);
        Assert.Null(ui.Spawn("Broken"));
        Assert.Equal(new[] { "Broken" }, ui.Audio.Released);
        Assert.True(ui.Audio.Channels.Single().IsDisposed);
    }

    [Fact]
    public void ASceneAnInstanceForgotIsReclaimedWithItsSources()
    {
        var definition = new ProgramDefinition
        {
            Name = "Game",
            Build = context =>
            {
                var scene = context.OpenAudioScene();
                scene.SetListener(3, 0, 4, 90);
                scene.OpenSource().SetPosition(5, 1.5f, 4);
                _ = new ListBox(context.App, "Game", Array.Empty<string>());
            },
        };
        using var ui = new ShellTestUi(definition);
        var hosted = ui.Spawn("Game")!;

        var scene = Assert.Single(ui.Audio.Scenes);
        Assert.Equal("Game", scene.Owner);
        Assert.Equal((3f, 0f, 4f, 90f), scene.Listener);
        var source = Assert.Single(scene.Sources);
        Assert.Equal((5f, 1.5f, 4f), source.Position);

        hosted.Close();
        Assert.True(scene.IsDisposed);
        Assert.True(source.IsDisposed);
    }

    /// <summary>The device's one listener stays at the origin facing
    /// +Y, and each scene's sources are placed relative to the scene's
    /// own: the same place in the listener's terms, whichever way the
    /// scene's listener faces.</summary>
    [Theory]
    // Facing +Y, as the device does: only the offset.
    [InlineData(12f, 7f, 3f, 10f, 5f, 1f, 90f, 2f, 2f, 2f)]
    // Facing +X: what is ahead (+X) is ahead (+Y), what was to the
    // left (+Y) is to the left (-X).
    [InlineData(4f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 4f, 0f)]
    [InlineData(0f, 4f, 0f, 0f, 0f, 0f, 0f, -4f, 0f, 0f)]
    // Facing -Y: ahead and right both turn about.
    [InlineData(1f, -2f, 0f, 0f, 0f, 0f, 270f, -1f, 2f, 0f)]
    public void ASourceIsPlacedRelativeToItsOwnScenesListener(
        float x, float y, float z, float lx, float ly, float lz, float angle, float ex, float ey, float ez)
    {
        var (rx, ry, rz) = AudioService.ListenerRelative(x, y, z, lx, ly, lz, angle);
        Assert.Equal(ex, rx, 4);
        Assert.Equal(ey, ry, 4);
        Assert.Equal(ez, rz, 4);
    }
}
