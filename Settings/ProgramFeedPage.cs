using Lightspeed.Core;
using Srui;

namespace Lightspeed.Settings;

/// <summary>
/// "Get programs": what the server publishes, one line per program with
/// its state against what is installed, Install as the dialog's
/// primary. Install hands the line to the shell's
/// <see cref="ProgramInstaller"/>, which says the size, not the name -
/// the chosen line already said that - and then the outcome, in the
/// words a package opened from a file gets. The listing is fetched
/// before the dialog opens - "Loading", then the list - so nothing in
/// the dialog ever changes under the user except the line an install
/// just changed. A Lightspeed build, if one is published, is the last
/// line; Install saves it to the Downloads folder, since a running
/// shell cannot replace itself. Closing the page abandons a listing
/// still loading; a download runs on and is announced wherever the
/// user is when it lands.
/// </summary>
internal sealed class ProgramFeedPage
{
    private readonly SruiApp _app;
    private readonly Shell _shell;
    private readonly ProgramInstaller _installer;
    private readonly ProgramReport _programs;

    private sealed record Listing(IReadOnlyList<FeedProgram> Programs, FeedShell? Shell)
    {
        public int Count => Programs.Count + (Shell is null ? 0 : 1);
    }

    private CancellationTokenSource? _cancel;
    private Task<Listing>? _pendingListing;

    public ProgramFeedPage(SruiApp app, Shell shell, ProgramInstaller installer, ProgramReport programs)
    {
        _app = app;
        _shell = shell;
        _installer = installer;
        _programs = programs;
        // The fetch completes on a worker; the ticker moves its
        // outcome onto the app thread. App-owned, so it dies with
        // the instance.
        app.StartTicker(100).Tick += OnTick;
    }

    /// <summary>Start the listing; the dialog opens when it lands.</summary>
    public void Open()
    {
        if (_pendingListing is not null)
        {
            _app.Announce("Loading");
            return;
        }
        _cancel?.Cancel();
        _cancel?.Dispose();
        _cancel = new CancellationTokenSource();
        _pendingListing = ListAsync(_cancel.Token);
        _app.Announce("Loading");
    }

    private async Task<Listing> ListAsync(CancellationToken cancellation)
    {
        var programs = await _installer.Feed.ProgramsAsync(cancellation);
        var shell = await _installer.Feed.ShellAsync(cancellation);
        return new Listing(programs, shell);
    }

    private void OnTick()
    {
        if (_pendingListing is not { IsCompleted: true } listed)
            return;
        _pendingListing = null;
        // Cancellation is silent: the user closed the page.
        if (listed.IsCanceled)
            return;
        if (listed.IsFaulted)
        {
            _app.Announce($"Could not list programs: {listed.Exception?.GetBaseException().Message}");
            return;
        }
        Push(listed.Result);
    }

    private void Push(Listing listing)
    {
        var dialog = _app.OpenDialog();
        // Nameless: the user activated "Get programs" to get here.
        var list = new ListBox(dialog, "", Lines(listing));
        var install = new Button(dialog, "Install");
        var open = true;
        // The outcome is the whole announcement; the refreshed line is
        // not read on top of it. The lines are rewritten in place - the
        // same items, so the cursor's line changing is a delta the
        // suppression keeps out, not a landing that would read in full.
        void Refresh()
        {
            if (!open)
                return;
            var lines = Lines(listing);
            if (lines.Count != list.Items.Count)
            {
                list.SetItems(lines);
                return;
            }
            for (var i = 0; i < lines.Count; i++)
                list.Items[i].Value = lines[i];
            list.Suppress(Fields.Value);
        }
        install.Activated += () =>
        {
            var index = list.SelectedIndex;
            if (index < 0 || index >= listing.Count)
            {
                _app.Announce("Nothing to install");
                return;
            }
            if (index < listing.Programs.Count)
                _installer.Install(_shell, listing.Programs[index], Refresh);
            else
                _installer.SaveShell(_shell, listing.Shell!, Refresh);
        };
        dialog.Closed += () =>
        {
            open = false;
            _cancel?.Cancel();
        };
        _app.SetPrimary(install);
        list.Focus();
        dialog.AnnounceOpened();
    }

    /// <summary>Name and version, then its standing against the
    /// installed one: not installed, installed, an update, or older
    /// than what is running. The shell build, last, is just its
    /// version.</summary>
    private IReadOnlyList<string> Lines(Listing listing)
    {
        if (listing.Count == 0)
            return new[] { "No programs published" };
        var lines = listing.Programs
            .Select(p => $"{p.Name} {p.Version}, {ProgramInstaller.Standing(_programs, p.Key, p.Version)}")
            .ToList();
        if (listing.Shell is { } shell)
            lines.Add($"Lightspeed {shell.Version}");
        return lines;
    }
}
