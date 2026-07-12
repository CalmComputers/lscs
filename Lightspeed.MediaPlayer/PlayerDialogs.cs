using System.Globalization;
using Srui;

namespace Lightspeed.MediaPlayer;

/// <summary>The player's dialogs: settings, playlist/preset naming,
/// and the live-apply effect editor.</summary>
internal static class PlayerDialogs
{
    public static void PushSettings(PlayerInstance player)
    {
        var app = player.AppForDialogs;
        var settings = player.Settings;
        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Media Player Settings");

        var playlists = new CheckBox(dialog, "Remember position in saved playlists",
            settings.SavePositionPlaylists);
        playlists.Toggled += on =>
        {
            settings.SavePositionPlaylists = on;
            player.SaveAll();
        };

        var files = new ListBox(dialog, "Remember position in individual files",
            PlayerInstance.FilePositionOptions);
        files.SelectedIndex = settings.SavePositionFilesIndex;
        files.Changed += () =>
        {
            settings.SavePositionFilesIndex = files.SelectedIndex;
            player.SaveAll();
        };

        var announce = new CheckBox(dialog, "Announce when playing file changes",
            settings.AnnouncePlayback);
        announce.Toggled += on =>
        {
            settings.AnnouncePlayback = on;
            player.SaveAll();
        };

        var clearPlaylists = new Button(dialog, "Clear saved playlist positions");
        clearPlaylists.Activated += () =>
        {
            var count = settings.PlaylistPositions.Count;
            settings.PlaylistPositions.Clear();
            player.SaveAll();
            app.Announce($"Cleared {count} saved playlist positions");
        };

        var clearFiles = new Button(dialog, "Clear saved file positions");
        clearFiles.Activated += () =>
        {
            var count = settings.FilePositions.Count;
            settings.FilePositions.Clear();
            player.SaveAll();
            app.Announce($"Cleared {count} saved file positions");
        };

        dialog.AnnounceOpened();
    }

    public static void PushSavePlaylist(PlayerInstance player) => PushNamePrompt(
        player.AppForDialogs, "Save Playlist", "Playlist name", player.SavePlaylistAs);

    public static void PushSaveFxPreset(PlayerInstance player) => PushNamePrompt(
        player.AppForDialogs, "Save FX Preset", "Preset name", player.SaveFxPreset);

    private static void PushNamePrompt(
        SruiApp app, string title, string field, Action<string> onName)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, title);
        var name = new EditBox(dialog, field);
        var save = new Button(dialog, "Save");
        save.Activated += () =>
        {
            var trimmed = name.Text.Trim();
            if (trimmed.Length == 0)
            {
                app.Announce("No name entered");
                return;
            }
            dialog.Close();
            onName(trimmed);
        };
        app.SetPrimary(save);
        name.Focus();
        dialog.AnnounceOpened();
    }

    // ── The effect editor ──

    private static readonly string[] TypeNames =
    {
        "Band", "Lowpass", "Highpass", "Bandpass", "Low Shelf", "High Shelf",
        "Binauralizer", "Positional", "Disperser",
    };

    private static readonly FxKind[] TypeKinds =
    {
        FxKind.Band, FxKind.Lowpass, FxKind.Highpass, FxKind.Bandpass,
        FxKind.LowShelf, FxKind.HighShelf, FxKind.Binauralizer,
        FxKind.Positional, FxKind.Disperser,
    };

    private static readonly int[] SlopeOrders = { 2, 4, 6, 8 };

    private static readonly string[] SlopeLabels =
    {
        "12 dB/oct", "24 dB/oct", "36 dB/oct", "48 dB/oct",
    };

    /// <summary>Every parameter any kind can carry gets a field,
    /// seeded once; type swaps hide and show fields but keep their
    /// values (Lowpass→LowShelf→Lowpass restores the user's slope) —
    /// except swapping into Disperser, whose ranges are so unlike the
    /// filters that its sweet-spot defaults reseed. Every change
    /// applies to the live chain and persists.</summary>
    public static void PushFxEdit(PlayerInstance player, int index)
    {
        if (index >= player.FxChain.Count)
            return;
        var app = player.AppForDialogs;
        var def = player.FxChain[index];
        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Edit Effect");

        var type = new ListBox(dialog, "Type", TypeNames);
        type.SelectedIndex = Array.IndexOf(TypeKinds, def.Kind);

        var frequency = new EditBox(dialog, "Frequency (Hz)") { Text = N(def.Frequency) };
        var gain = new EditBox(dialog, "Gain (dB)") { Text = N(def.GainDb) };
        var q = new EditBox(dialog, "Q") { Text = N(def.Q) };
        var slope = new ListBox(dialog, "Slope", SlopeLabels);
        slope.SelectedIndex = Math.Max(0, Array.IndexOf(SlopeOrders, def.Order));
        var shelfSlope = new EditBox(dialog, "Slope") { Text = N(def.Slope) };
        var stages = new EditBox(dialog, "Stages") { Text = def.Count.ToString() };
        var width = new EditBox(dialog, "Width (degrees)") { Text = N(def.WidthDeg) };
        var azimuth = new EditBox(dialog, "Azimuth (degrees)") { Text = N(def.AzimuthDeg) };
        var elevation = new EditBox(dialog, "Elevation (degrees)") { Text = N(def.ElevationDeg) };
        var distance = new EditBox(dialog, "Distance (meters)") { Text = N(def.DistanceM) };

        var applying = false;

        void UpdateVisibility()
        {
            var kind = TypeKinds[type.SelectedIndex];
            frequency.Hidden = kind is FxKind.Binauralizer or FxKind.Positional;
            gain.Hidden = kind is not (FxKind.Band or FxKind.LowShelf or FxKind.HighShelf);
            q.Hidden = kind is not (FxKind.Band or FxKind.Disperser);
            slope.Hidden = kind is not (FxKind.Lowpass or FxKind.Highpass);
            shelfSlope.Hidden = kind is not (FxKind.LowShelf or FxKind.HighShelf);
            stages.Hidden = kind is not FxKind.Disperser;
            width.Hidden = kind is not FxKind.Binauralizer;
            azimuth.Hidden = kind is not FxKind.Positional;
            elevation.Hidden = kind is not FxKind.Positional;
            distance.Hidden = kind is not FxKind.Positional;
        }

        FxDef BuildDef()
        {
            var kind = TypeKinds[type.SelectedIndex];
            return new FxDef
            {
                Kind = kind,
                Frequency = Math.Clamp(Parse(frequency.Text, kind == FxKind.Disperser ? 300 : 1000), 20, 20000),
                GainDb = Math.Clamp(Parse(gain.Text, 0), -12, 12),
                Q = Math.Clamp(Parse(q.Text, kind == FxKind.Disperser ? 0.5 : 1), 0.1, 30),
                Slope = Math.Clamp(Parse(shelfSlope.Text, 0.707), 0.1, 10),
                Order = kind == FxKind.Bandpass ? 2 : SlopeOrders[Math.Clamp(slope.SelectedIndex, 0, 3)],
                WidthDeg = Math.Clamp(Parse(width.Text, 90), 0, 90),
                AzimuthDeg = Math.Clamp(Parse(azimuth.Text, 0), -180, 180),
                ElevationDeg = Math.Clamp(Parse(elevation.Text, 0), -90, 90),
                DistanceM = Math.Clamp(Parse(distance.Text, 2), 0.1, 100),
                Count = Math.Clamp((int)Parse(stages.Text, 8), 1, 128),
            };
        }

        void Apply()
        {
            if (applying)
                return;
            player.SetFxAt(index, BuildDef());
        }

        type.Changed += () =>
        {
            applying = true;
            if (TypeKinds[type.SelectedIndex] == FxKind.Disperser)
            {
                // The disperser lives in a different range from every
                // filter; inherited values sound wrong.
                frequency.Text = "300";
                q.Text = "0.5";
                stages.Text = "8";
            }
            UpdateVisibility();
            applying = false;
            Apply();
        };
        foreach (var box in new[]
            { frequency, gain, q, shelfSlope, stages, width, azimuth, elevation, distance })
            box.Changed += Apply;
        slope.Changed += Apply;

        UpdateVisibility();
        dialog.AnnounceOpened();
    }

    private static double Parse(string text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;

    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
