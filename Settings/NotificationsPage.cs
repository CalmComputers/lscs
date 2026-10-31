using Lightspeed.Core;
using Srui;

namespace Lightspeed.Settings;

/// <summary>
/// The Notifications page: the general options, then a tab for every
/// program that sends notifications, holding its level, its sound, and
/// its volume. A new sound or volume is played as it is chosen, from
/// the same file at the same volume an alert plays, so what is heard
/// here is what a notification will sound like. One preview plays at a
/// time: holding an arrow on the volume restarts it rather than piling
/// copies up.
/// </summary>
internal static class NotificationsPage
{
    private static readonly string[] Levels = ["Off", "Low priority", "High priority", "Urgent priority"];

    public static void Push(SruiApp app, Shell shell)
    {
        var center = shell.Notifications;
        var settings = center.Settings;
        var dialog = app.OpenDialog();

        var quick = new CheckBox(dialog, "Quick notifications opens the first notification")
        {
            Checked = settings.QuickOpens,
        };
        quick.Changed += () => settings.QuickOpens = quick.Checked;
        var quiet = new CheckBox(dialog, "Do not disturb") { Checked = settings.DoNotDisturb };
        quiet.Changed += () => center.DoNotDisturb = quiet.Checked;
        var snooze = new Slider(dialog, "Snooze for", settings.SnoozeMinutes, 1, 240, unit: " minutes");
        snooze.Changed += () => settings.SnoozeMinutes = (int)snooze.Number;

        IAudioChannel? channel = null;
        void Preview(string program)
        {
            var chosen = center.For(program);
            channel?.Stop();
            if (center.SoundPath(chosen.Sound) is not { } path || chosen.Volume == 0)
                return;
            try
            {
                channel ??= shell.Audio.OpenChannel(NotificationCenter.AudioOwner);
                channel.Load(path, preload: true);
                channel.Volume = chosen.Volume / 100f;
                channel.Play();
            }
            catch (Exception)
            {
                // No device: the choice is kept all the same.
            }
        }
        dialog.Closed += () => channel?.Dispose();

        var programs = new TabControl(dialog, "Programs");
        foreach (var definition in shell.Definitions)
            if (definition.Capabilities.OfType<Capability.SendsNotifications>().Any())
                AddProgram(programs.AddTab(definition.Name).Panel!, center, definition.Name, Preview);

        quick.Focus();
        dialog.AnnounceOpened();
    }

    private static void AddProgram(
        Widget panel, NotificationCenter center, string program, Action<string> preview)
    {
        var chosen = center.For(program);

        var level = new ListBox(panel, "Level", Levels);
        level.SelectedIndex = (int)chosen.Level;
        level.Changed += () => center.SetLevel(program, (NotificationLevel)level.SelectedIndex);

        var sounds = new List<string> { NotificationSounds.None };
        sounds.AddRange(NotificationSounds.Names);
        var sound = new ListBox(panel, "Sound", sounds);
        sound.SelectedIndex = Math.Max(0, sounds.IndexOf(chosen.Sound));
        sound.Changed += () =>
        {
            center.SetSound(program, sounds[sound.SelectedIndex]);
            preview(program);
        };

        var volume = new Slider(panel, "Volume", chosen.Volume, 0, 100, unit: "%");
        volume.Changed += () =>
        {
            center.SetVolume(program, (int)volume.Number);
            preview(program);
        };
    }
}
