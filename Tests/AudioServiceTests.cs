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
        ui.Shell.Spawn("Game");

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
        ui.Shell.Spawn("Media Player");

        var channel = Assert.Single(ui.Audio.Channels);
        Assert.Equal("Media Player", channel.Owner);
        Assert.Same(channel, Assert.Single(opened));
    }

    [Fact]
    public void TheLastInstanceClosingReleasesTheProgramsAudio()
    {
        var opened = new List<IAudioChannel>();
        using var ui = new ShellTestUi(Player("Media Player", opened));
        var first = ui.Shell.Spawn("Media Player")!;
        var second = ui.Shell.Spawn("Media Player")!;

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
        var hosted = ui.Shell.Spawn("Media Player")!;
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
        Assert.Null(ui.Shell.Spawn("Broken"));
        Assert.Equal(new[] { "Broken" }, ui.Audio.Released);
        Assert.True(ui.Audio.Channels.Single().IsDisposed);
    }
}
