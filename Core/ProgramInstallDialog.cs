using Srui;

namespace Lightspeed.Core;

/// <summary>
/// The install flow, as a dialog on whatever app the user is in: what
/// the package is, one fact per line, then Install or Cancel. Reached
/// from a package activated anywhere (the shell routes <c>.lsi</c>
/// here, not to a program) and from Settings' "Install a program".
/// The outcome is spoken: installed and running, updated, deferred
/// until the program is closed, or why it did not load. A package
/// that fails verification never gets a dialog - the refusal is
/// announced with its reason, and nothing is extracted.
/// </summary>
public static class ProgramInstallDialog
{
    /// <summary>Open the dialog, or announce why the package cannot be
    /// read and return null.</summary>
    public static Dialog? Push(
        SruiApp app, string packagePath, string programsRoot, PackageTrust trust,
        ProgramReport programs)
    {
        ProgramManifest manifest;
        try
        {
            manifest = ProgramPackage.ReadManifest(packagePath, trust);
        }
        catch (Exception e) when (e is InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            app.Announce($"Could not read {Path.GetFileName(packagePath)}: {e.Message}");
            return null;
        }

        var dialog = app.OpenDialog();
        // Nameless: the first line - the program and its version - is
        // the prompt, not a label.
        var details = new ListBox(dialog, "", Describe(manifest, programs));
        var install = new Button(dialog, "Install");
        var cancel = new Button(dialog, "Cancel");
        install.Activated += () =>
        {
            dialog.Close();
            app.Announce(Install(packagePath, manifest, programsRoot, trust, programs));
        };
        cancel.Activated += dialog.Close;
        app.SetPrimary(install);
        details.Focus();
        dialog.AnnounceOpened();
        return dialog;
    }

    /// <summary>The lines: name and version first, then what it is,
    /// who built it, its key, how many files and how big, and whether
    /// it is an update - the facts a user weighs before saying yes.</summary>
    private static IReadOnlyList<string> Describe(ProgramManifest manifest, ProgramReport programs)
    {
        var lines = new List<string> { $"{manifest.Name} {manifest.Version}" };
        if (manifest.Description.Length > 0)
            lines.Add(manifest.Description);
        if (manifest.Publisher.Length > 0)
            lines.Add($"By {manifest.Publisher}");
        lines.Add($"Key {manifest.Key}");
        var count = manifest.Files.Count;
        lines.Add($"{count} {(count == 1 ? "file" : "files")}, {Size(manifest.Files.Sum(f => f.Size))}");
        var running = programs.Programs.FirstOrDefault(r =>
            string.Equals(r.Key, manifest.Key, StringComparison.OrdinalIgnoreCase));
        lines.Add(running is null
            ? "Not installed yet"
            : $"Replaces {running.Name} {running.Version}");
        return lines;
    }

    /// <summary>A size, spoken at the precision a person wants: bytes,
    /// whole kilobytes, or megabytes to one place.</summary>
    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{Math.Round(bytes / 1024.0)} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.#} MB",
    };

    /// <summary>Install a verified package and apply it through the
    /// reloader, returning the outcome to speak. The half of the flow
    /// after the user has said yes - the dialog's Install, and what a
    /// download from the server runs once the file is down. The user
    /// has just read the program's name and version, so the outcome
    /// does not say them again.</summary>
    public static string Install(
        string packagePath, ProgramManifest manifest, string programsRoot, PackageTrust trust,
        ProgramReport programs)
    {
        try
        {
            ProgramPackage.Install(packagePath, programsRoot, trust);
        }
        catch (Exception e) when (e is InvalidDataException or IOException
            or UnauthorizedAccessException)
        {
            return $"Could not install: {e.Message}";
        }
        if (programs.Reloader is not { } reloader)
            return "Installed. Restart Lightspeed to use it.";
        var result = reloader.Reload(manifest.Key);
        return result.Outcome switch
        {
            ReloadOutcome.Started => "Installed.",
            ReloadOutcome.Updated => "Updated.",
            ReloadOutcome.Deferred => "Installed; will update when it is closed.",
            ReloadOutcome.UpToDate => "Already installed.",
            ReloadOutcome.Refused => $"Installed, but did not load: {result.Reason}",
            _ => result.Message,
        };
    }
}
