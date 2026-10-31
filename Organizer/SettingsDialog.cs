using System.Globalization;
using Lightspeed.Core;
using Srui;

namespace Lightspeed.Organizer;

/// <summary>
/// A system's own settings (Ctrl+Comma): how many items the list shows
/// at most, how fast a concept fades, which model it embeds with, the
/// reminders a new item gets when it says none, and the daily summary.
/// They live in the system's file and travel with it. OK applies; a
/// value that does not read is refused with the dialog left open. The
/// reminders and the summary's time are typed in the Add box's words:
/// "30 minutes before", "overdue every day", "9 am", blank for none.
/// </summary>
internal static class SettingsDialog
{
    public static void Push(SruiApp app, IEmbeddingService embeddings, Session session, Action applied)
    {
        var settings = session.Store.Settings;
        string Words(Reminder? reminder) => reminder is null ? "" : session.ReminderWords(reminder);
        var dialog = app.OpenDialog();
        var cap = new EditBox(dialog, "Most items shown", settings.MaxResults.ToString(CultureInfo.InvariantCulture));
        var halfLife = new EditBox(dialog, "Seconds for a concept to fade by half",
            settings.HalfLifeSeconds.ToString("0.#", CultureInfo.InvariantCulture));

        var defaultName = embeddings.Models.FirstOrDefault(m => m.Id == embeddings.DefaultModel)?.Name;
        var choices = new List<(string? Id, string Label)>
        {
            (null, defaultName is null ? "The default model" : $"The default model, {defaultName}"),
        };
        choices.AddRange(embeddings.Models.Select(m => ((string?)m.Id, m.Name + Standing(embeddings, m.Id))));
        var model = new ListBox(dialog, "Model", choices.Select(c => c.Label).ToList());
        model.SelectedIndex = Math.Max(0, choices.FindIndex(c => c.Id == settings.Model));
        var before = new EditBox(dialog, "Default reminder", Words(settings.DefaultReminder));
        var overdue = new EditBox(dialog, "Default overdue reminder", Words(settings.DefaultOverdue));
        var summary = new EditBox(dialog, "Daily summary at", settings.Summary ? Reading.Time(settings.SummaryTime) : "");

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
            if (!ReadReminder(before.Text, "remind me ", session.Now, overdue: false, out var defaultBefore))
            {
                app.Announce("The default reminder must be a reminder before, such as 30 minutes before");
                before.Focus();
                return;
            }
            if (!ReadReminder(overdue.Text, "overdue ", session.Now, overdue: true, out var defaultOverdue))
            {
                app.Announce("The default overdue reminder must be one such as every day, or 2 hours");
                overdue.Focus();
                return;
            }
            TimeOnly? summaryAt = null;
            if (summary.Text.Trim().Length > 0)
            {
                if (Parser.Parse(summary.Text, session.Now, ParseMode.Add) is not { Time: { } time, Date: null })
                {
                    app.Announce("The daily summary must be a time, such as 9 am, or blank for none");
                    summary.Focus();
                    return;
                }
                summaryAt = time;
            }
            settings.MaxResults = most;
            settings.DefaultReminder = defaultBefore;
            settings.DefaultOverdue = defaultOverdue;
            settings.Summary = summaryAt is not null;
            settings.SummaryTime = summaryAt ?? settings.SummaryTime;
            if (settings.Summary)
                Briefing.Start(session.Store, session.Now);
            settings.HalfLifeSeconds = seconds;
            settings.Model = choices[Math.Max(0, model.SelectedIndex)].Id;
            session.Store.SaveSettings();
            applied();
            dialog.Close();
        };

        cap.Focus();
        dialog.AnnounceOpened();
    }

    /// <summary>One reminder of the kind asked for, typed with or
    /// without its leading words ("30 minutes before" or "remind me 30
    /// minutes before"); blank is none.</summary>
    private static bool ReadReminder(string text, string lead, DateTime now, bool overdue, out Reminder? reminder)
    {
        reminder = null;
        text = text.Trim();
        if (text.Length == 0)
            return true;
        // "every day" alone is a recurrence, so the leading words are
        // tried too, and whichever reading is one reminder of the kind
        // wins.
        foreach (var words in new[] { text, lead + text })
        {
            if (Parser.Parse(words, now, ParseMode.Add) is { Reminders: [var only] } meta
                && only.Overdue == overdue && only.Relative
                && meta.Date is null && meta.Time is null && meta.Recurrence is null)
            {
                reminder = only;
                return true;
            }
        }
        return false;
    }

    /// <summary>A model's state when it is not simply there: the words
    /// after its name.</summary>
    private static string Standing(IEmbeddingService embeddings, string model) => embeddings.State(model) switch
    {
        EmbeddingState.Downloading => ", downloading",
        EmbeddingState.Loading => ", loading",
        EmbeddingState.Missing => ", not downloaded yet",
        EmbeddingState.Failed => $", {embeddings.Problem(model)}",
        _ => "",
    };
}
