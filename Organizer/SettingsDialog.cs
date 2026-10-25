using System.Globalization;
using Lightspeed.Core;
using Srui;

namespace Lightspeed.Organizer;

/// <summary>
/// A system's own settings (Ctrl+Comma): how many items the list shows
/// at most, how fast a concept fades, and which model it embeds with.
/// They live in the system's file and travel with it. OK applies; a
/// value that does not read as a number is refused with the dialog
/// left open.
/// </summary>
internal static class SettingsDialog
{
    public static void Push(SruiApp app, IEmbeddingService embeddings, Session session, Action applied)
    {
        var settings = session.Store.Settings;
        var dialog = app.OpenDialog();
        var cap = new EditBox(dialog, "Most items shown", settings.MaxResults.ToString(CultureInfo.InvariantCulture));
        var halfLife = new EditBox(dialog, "Seconds for a concept to fade by half",
            settings.HalfLifeSeconds.ToString("0.#", CultureInfo.InvariantCulture));

        var defaultName = embeddings.Models.FirstOrDefault(m => m.Id == embeddings.DefaultModel)?.Name;
        var choices = new List<(string? Id, string Label)>
        {
            (null, defaultName is null ? "The default model" : $"The default model, {defaultName}"),
        };
        choices.AddRange(embeddings.Models.Select(m => ((string?)m.Id, m.Name)));
        var model = new ListBox(dialog, "Model", choices.Select(c => c.Label).ToList());
        model.SelectedIndex = Math.Max(0, choices.FindIndex(c => c.Id == settings.Model));

        var ok = new Button(dialog, "OK");
        var cancel = new Button(dialog, "Cancel");
        cancel.Activated += dialog.Close;
        app.SetPrimary(ok);
        app.SetCancel(cancel);

        ok.Activated += () =>
        {
            if (!int.TryParse(cap.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var most) || most < 1)
            {
                app.Announce("Most items shown must be a whole number above 0");
                cap.Focus();
                return;
            }
            if (!double.TryParse(halfLife.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                || seconds < 1)
            {
                app.Announce("The fading time must be a number of seconds, 1 or more");
                halfLife.Focus();
                return;
            }
            settings.MaxResults = most;
            settings.HalfLifeSeconds = seconds;
            settings.Model = choices[Math.Max(0, model.SelectedIndex)].Id;
            session.Store.SaveSettings();
            applied();
            dialog.Close();
        };

        cap.Focus();
        dialog.AnnounceOpened();
    }
}
