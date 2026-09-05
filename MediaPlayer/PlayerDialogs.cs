using System.Globalization;
using Srui;

namespace Lightspeed.MediaPlayer;

/// <summary>The player's dialogs: settings, playlist/preset naming,
/// and the live-apply effect editor. A partial of
/// <see cref="PlayerInstance"/> so each dialog reaches the player's
/// state directly.</summary>
internal sealed partial class PlayerInstance
{
    public void PushSettings()
    {
        var app = App;
        var dialog = app.OpenDialog();

        var playlists = new CheckBox(dialog, "Remember position in saved playlists",
            _settings.SavePositionPlaylists);
        playlists.Toggled += on =>
        {
            _settings.SavePositionPlaylists = on;
            SyncSettings();
        };

        var files = new ListBox(dialog, "Remember position in individual files",
            FilePositionOptions);
        files.SelectedIndex = _settings.SavePositionFilesIndex;
        files.Changed += () =>
        {
            _settings.SavePositionFilesIndex = files.SelectedIndex;
            SyncSettings();
        };

        var announce = new CheckBox(dialog, "Announce when playing file changes",
            _settings.AnnouncePlayback);
        announce.Toggled += on =>
        {
            _settings.AnnouncePlayback = on;
            SyncSettings();
        };

        var opening = new ListBox(dialog, "Opened files, for new players",
            OpeningModeNames.Select(m => m.Name).ToArray());
        opening.SelectedIndex = Array.FindIndex(
            OpeningModeNames, m => m.Mode == _settings.DefaultOpeningMode);
        opening.Changed += () =>
        {
            _settings.DefaultOpeningMode = OpeningModeNames[opening.SelectedIndex].Mode;
            SyncSettings();
        };

        var clearPlaylists = new Button(dialog, "Clear saved playlist positions");
        clearPlaylists.Activated += () =>
        {
            var count = _settings.PlaylistPositions.Count;
            _settings.PlaylistPositions.Clear();
            SyncSettings();
            app.Announce($"Cleared {count} saved playlist positions");
        };

        var clearFiles = new Button(dialog, "Clear saved file positions");
        clearFiles.Activated += () =>
        {
            var count = _settings.FilePositions.Count;
            _settings.FilePositions.Clear();
            SyncSettings();
            app.Announce($"Cleared {count} saved file positions");
        };

        dialog.AnnounceOpened();
    }

    public void PushSavePlaylist() => PushNamePrompt(SavePlaylistAs);

    public void PushSaveFxPreset() => PushNamePrompt(SaveFxPreset);

    private void PushNamePrompt(Action<string> onName)
    {
        var app = App;
        var dialog = app.OpenDialog();
        var name = new EditBox(dialog, "");
        var save = new Button(dialog, "Save");
        save.Activated += () =>
        {
            var trimmed = name.Text.Trim();
            if (trimmed.Length == 0)
            {
                app.Announce("No name entered");
                return;
            }
            onName(trimmed);
            dialog.Close();
        };
        app.SetPrimary(save);
        name.Focus();
        dialog.AnnounceOpened();
    }

    // -- The effect editor --

    private static readonly string[] TypeNames =
    {
        "Band", "Lowpass", "Highpass", "Bandpass", "Low Shelf", "High Shelf",
        "Binauralizer", "Positional", "Disperser",
        "Reverb", "Delay", "Distortion", "3-Band EQ",
    };

    private static readonly FxKind[] TypeKinds =
    {
        FxKind.Band, FxKind.Lowpass, FxKind.Highpass, FxKind.Bandpass,
        FxKind.LowShelf, FxKind.HighShelf, FxKind.Binauralizer,
        FxKind.Positional, FxKind.Disperser,
        FxKind.Reverb, FxKind.Delay, FxKind.Distortion, FxKind.Eq,
    };

    /// <summary>A button whose label follows state (the IR picker
    /// shows the chosen file), renamed silently - the pick's own
    /// announcement does the speaking.</summary>
    private sealed class RelabelButton : Button
    {
        public RelabelButton(IWidgetContainer parent, string name) : base(parent, name)
        {
        }

        public void SetLabel(string label) => SetNameSilently(label);
    }

    private static readonly int[] SlopeOrders = { 2, 4, 6, 8 };

    private static readonly string[] SlopeLabels =
    {
        "12 dB/oct", "24 dB/oct", "36 dB/oct", "48 dB/oct",
    };

    /// <summary>Every parameter any kind can carry gets a field,
    /// seeded once; type swaps hide and show fields but keep their
    /// values (Lowpass→LowShelf→Lowpass restores the user's slope) -
    /// except swapping into Disperser, whose ranges are so unlike the
    /// filters that its sweet-spot defaults reseed. Every change
    /// applies to the live chain and persists.</summary>
    public void PushFxEdit(int fxIndex)
    {
        if (fxIndex >= _fxChain.Count)
            return;
        var def = _fxChain[fxIndex];
        var dialog = App.OpenDialog();
        var type = new ListBox(dialog, "Type", TypeNames);
        type.SelectedIndex = Array.IndexOf(TypeKinds, def.Kind);

        // Every numeric field selects all on entry: tabbing to a "0"
        // gain and typing "6" must give 6, not 60.
        EditBox Seeded(string label, string text) =>
            new(dialog, label) { Text = text, SelectAllOnFocus = true };
        var frequency = Seeded("Frequency (Hz)", N(def.Frequency));
        var gain = Seeded("Gain (dB)", N(def.GainDb));
        var q = Seeded("Q", N(def.Q));
        var slope = new ListBox(dialog, "Slope", SlopeLabels);
        slope.SelectedIndex = Math.Max(0, Array.IndexOf(SlopeOrders, def.Order));
        var shelfSlope = Seeded("Slope", N(def.Slope));
        var stages = Seeded("Stages", def.Count.ToString());
        var width = Seeded("Width (degrees)", N(def.WidthDeg));
        var azimuth = Seeded("Azimuth (degrees)", N(def.AzimuthDeg));
        var elevation = Seeded("Elevation (degrees)", N(def.ElevationDeg));
        var distance = Seeded("Distance (meters)", N(def.DistanceM));

        var wet = Seeded("Wet (0 to 1)", N(def.Wet));
        var dry = Seeded("Dry (0 to 1)", N(def.Dry));
        var irPath = def.IrPath;
        var chooseIr = new RelabelButton(dialog, $"Impulse response: {def.IrName}");
        var clearIr = new Button(dialog, "Use built-in IR");
        var predelay = Seeded("Predelay (ms)", N(def.PredelayMs));
        var irGain = Seeded("IR gain", N(def.IrGain));
        var stereoWidth = Seeded("Stereo width", N(def.StereoWidth));
        var decay = Seeded("Decay", N(def.Decay));
        var lowcut = Seeded("Lowcut (Hz)", N(def.LowcutHz));
        var highcut = Seeded("Highcut (Hz)", N(def.HighcutHz));
        var diffuse = Seeded("Diffuse (0 to 1)", N(def.Diffuse));
        var delayMs = Seeded("Delay (ms)", N(def.DelayMs));
        var feedback = Seeded("Feedback (0 to 0.95)", N(def.Feedback));
        var drive = Seeded("Drive", N(def.Drive));
        var tone = Seeded("Tone (Hz)", N(def.ToneHz));
        var lowGain = Seeded("Low gain (dB)", N(def.LowGainDb));
        var midGain = Seeded("Mid gain (dB)", N(def.MidGainDb));
        var highGain = Seeded("High gain (dB)", N(def.HighGainDb));
        var lowFreq = Seeded("Low frequency (Hz)", N(def.LowFreq));
        var midFreq = Seeded("Mid frequency (Hz)", N(def.MidFreq));
        var highFreq = Seeded("High frequency (Hz)", N(def.HighFreq));
        var midQ = Seeded("Mid Q", N(def.MidQ));

        // Alt+letter jumps straight to a parameter. Letters recur
        // across kinds that never show their fields together - a
        // hidden widget's shortcuts are inert, so only the visible
        // claimant fires.
        void Jump(Widget widget, char letter) =>
            widget.AddShortcut(KeyCombo.WithAlt(Key.Char(letter)));
        Jump(type, 't');
        Jump(frequency, 'f');
        Jump(gain, 'g');
        Jump(q, 'q');
        Jump(slope, 's');
        Jump(shelfSlope, 's');
        Jump(stages, 's');
        Jump(width, 'w');
        Jump(azimuth, 'a');
        Jump(elevation, 'e');
        Jump(distance, 'd');
        Jump(wet, 'w');
        Jump(dry, 'd');
        Jump(chooseIr, 'i');
        Jump(clearIr, 'u');
        Jump(predelay, 'p');
        Jump(irGain, 'g');
        Jump(stereoWidth, 's');
        Jump(decay, 'c');
        Jump(lowcut, 'l');
        Jump(highcut, 'h');
        Jump(diffuse, 'f');
        Jump(delayMs, 'm');
        Jump(feedback, 'f');
        Jump(drive, 'r');
        Jump(tone, 'o');
        Jump(lowGain, 'l');
        Jump(midGain, 'm');
        Jump(highGain, 'h');
        Jump(lowFreq, '1');
        Jump(midFreq, '2');
        Jump(highFreq, '3');
        Jump(midQ, 'q');

        var applying = false;

        void UpdateVisibility()
        {
            var kind = TypeKinds[type.SelectedIndex];
            frequency.Hidden = kind is FxKind.Binauralizer or FxKind.Positional
                or FxKind.Reverb or FxKind.Delay or FxKind.Distortion or FxKind.Eq;
            gain.Hidden = kind is not (FxKind.Band or FxKind.LowShelf or FxKind.HighShelf);
            q.Hidden = kind is not (FxKind.Band or FxKind.Disperser);
            slope.Hidden = kind is not (FxKind.Lowpass or FxKind.Highpass);
            shelfSlope.Hidden = kind is not (FxKind.LowShelf or FxKind.HighShelf);
            stages.Hidden = kind is not FxKind.Disperser;
            width.Hidden = kind is not FxKind.Binauralizer;
            azimuth.Hidden = kind is not FxKind.Positional;
            elevation.Hidden = kind is not FxKind.Positional;
            distance.Hidden = kind is not FxKind.Positional;

            var wetDry = kind is FxKind.Reverb or FxKind.Delay or FxKind.Distortion;
            wet.Hidden = !wetDry;
            dry.Hidden = !wetDry;
            chooseIr.Hidden = kind is not FxKind.Reverb;
            clearIr.Hidden = kind is not FxKind.Reverb || irPath is null;
            predelay.Hidden = kind is not FxKind.Reverb;
            irGain.Hidden = kind is not FxKind.Reverb;
            stereoWidth.Hidden = kind is not FxKind.Reverb;
            decay.Hidden = kind is not FxKind.Reverb;
            lowcut.Hidden = kind is not FxKind.Reverb;
            highcut.Hidden = kind is not FxKind.Reverb;
            diffuse.Hidden = kind is not FxKind.Reverb;
            delayMs.Hidden = kind is not FxKind.Delay;
            feedback.Hidden = kind is not FxKind.Delay;
            drive.Hidden = kind is not FxKind.Distortion;
            tone.Hidden = kind is not FxKind.Distortion;
            lowGain.Hidden = kind is not FxKind.Eq;
            midGain.Hidden = kind is not FxKind.Eq;
            highGain.Hidden = kind is not FxKind.Eq;
            lowFreq.Hidden = kind is not FxKind.Eq;
            midFreq.Hidden = kind is not FxKind.Eq;
            highFreq.Hidden = kind is not FxKind.Eq;
            midQ.Hidden = kind is not FxKind.Eq;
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
                Wet = Math.Clamp(Parse(wet.Text, 0.3), 0, 1),
                Dry = Math.Clamp(Parse(dry.Text, 0.7), 0, 1),
                IrPath = irPath,
                PredelayMs = Math.Clamp(Parse(predelay.Text, 0), 0, 1000),
                IrGain = Math.Clamp(Parse(irGain.Text, 1), 0, 4),
                StereoWidth = Math.Clamp(Parse(stereoWidth.Text, 1), 0, 2),
                Decay = Math.Clamp(Parse(decay.Text, 1), 0, 10),
                LowcutHz = Math.Clamp(Parse(lowcut.Text, 20), 20, 2000),
                HighcutHz = Math.Clamp(Parse(highcut.Text, 20000), 200, 20000),
                Diffuse = Math.Clamp(Parse(diffuse.Text, 0), 0, 1),
                DelayMs = Math.Clamp(Parse(delayMs.Text, 300), 1, 5000),
                Feedback = Math.Clamp(Parse(feedback.Text, 0.35), 0, 0.95),
                Drive = Math.Clamp(Parse(drive.Text, 0.5), 0, 10),
                ToneHz = Math.Clamp(Parse(tone.Text, 4000), 100, 20000),
                LowGainDb = Math.Clamp(Parse(lowGain.Text, 0), -24, 24),
                MidGainDb = Math.Clamp(Parse(midGain.Text, 0), -24, 24),
                HighGainDb = Math.Clamp(Parse(highGain.Text, 0), -24, 24),
                LowFreq = Math.Clamp(Parse(lowFreq.Text, 200), 20, 2000),
                MidFreq = Math.Clamp(Parse(midFreq.Text, 1000), 100, 10000),
                HighFreq = Math.Clamp(Parse(highFreq.Text, 5000), 1000, 20000),
                MidQ = Math.Clamp(Parse(midQ.Text, 0.7), 0.1, 10),
            };
        }

        void Apply()
        {
            if (applying)
                return;
            SetFxAt(fxIndex, BuildDef());
        }

        // The IR picker rides the shared open-file dialog, layered
        // over the editor; Escape keeps the current response.
        chooseIr.Activated += () =>
        {
            var start = Path.GetDirectoryName(irPath) is { Length: > 0 } here
                && Directory.Exists(here)
                    ? here
                    : DefaultIrFolder();
            _dialogs.PushOpenFile(start, picked =>
            {
                if (picked is null)
                    return;
                irPath = picked;
                chooseIr.SetLabel(
                    $"Impulse response: {Path.GetFileNameWithoutExtension(picked)}");
                clearIr.Hidden = false;
                Apply();
            });
        };
        clearIr.Activated += () =>
        {
            irPath = null;
            chooseIr.SetLabel("Impulse response: built-in IR");
            clearIr.Hidden = true;
            App.Announce("Using the built-in impulse response");
            Apply();
        };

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
        {
            frequency, gain, q, shelfSlope, stages, width, azimuth, elevation, distance,
            wet, dry, predelay, irGain, stereoWidth, decay, lowcut, highcut, diffuse,
            delayMs, feedback, drive, tone,
            lowGain, midGain, highGain, lowFreq, midFreq, highFreq, midQ,
        })
            box.Changed += Apply;
        slope.Changed += Apply;

        UpdateVisibility();
        dialog.AnnounceOpened();
    }

    /// <summary>Where IR browsing starts: beside the loaded audio,
    /// else the music folder.</summary>
    private string DefaultIrFolder()
    {
        if (_loadedPath is not null
            && Path.GetDirectoryName(_loadedPath) is { Length: > 0 } here
            && Directory.Exists(here))
            return here;
        var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (music.Length > 0 && Directory.Exists(music))
            return music;
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return documents.Length > 0 && Directory.Exists(documents) ? documents : @"C:\";
    }

    private static double Parse(string text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;

    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
