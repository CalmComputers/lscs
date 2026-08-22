using Srui;

namespace Lightspeed.Core;

/// <summary>
/// The install flow, as a dialog on whatever app the user is in: what
/// the package is, one fact per line, then Install or Cancel. Reached
/// from a package activated anywhere (the shell routes <c>.lsi</c>
/// here, not to a program) and from Settings' "Install a program".
/// The outcome is spoken: installed and running, updated, deferred
/// until the program is closed, or why it did not load. A package
/// that fails verification never gets a dialog — the refusal is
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
        _ = new Label(dialog, "Install a program");
        var details = new ListBox(dialog, "Details", Describe(manifest, programs));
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
    /// its key, who signed it, how many files, and whether it is an
    /// update — the facts a user weighs before saying yes.</summary>
    private static IReadOnlyList<string> Describe(ProgramManifest manifest, ProgramReport programs)
    {
        var lines = new List<string> { $"{manifest.Name} {manifest.Version}" };
        if (manifest.Description.Length > 0)
            lines.Add(manifest.Description);
        lines.Add($"Key {manifest.Key}");
        lines.Add($"{manifest.Files.Count} {(manifest.Files.Count == 1 ? "file" : "files")}");
        var running = programs.Programs.FirstOrDefault(r =>
            string.Equals(r.Key, manifest.Key, StringComparison.OrdinalIgnoreCase));
        lines.Add(running is null
            ? "Not installed yet"
            : $"Replaces {running.Name} {running.Version}");
        return lines;
    }

    private static string Install(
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
            return $"Could not install {manifest.Name}: {e.Message}";
        }
        if (programs.Reloader is not { } reloader)
            return $"Installed {manifest.Name} {manifest.Version}. Restart Lightspeed to use it.";
        var result = reloader.Reload(manifest.Key);
        return result.Outcome switch
        {
            ReloadOutcome.Deferred => $"Installed {manifest.Name} {manifest.Version}; {result.Message}",
            ReloadOutcome.Refused => $"Installed {manifest.Name} {manifest.Version}, but {result.Message}",
            _ => result.Message,
        };
    }
}
