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
///
/// A package that is intact but not CalmComputers' - unsigned, or
/// signed by a key not trusted for it - gets the dialog with a warning
/// in front: the first line says what is wrong, the second what the
/// program could do, and the publisher is quoted as a claim. Enter is
/// Cancel there, and installing is a button the user has to reach,
/// "Install anyway", which records their word (see
/// <see cref="PackageTrust.Approve"/>).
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
        PackageOrigin origin;
        try
        {
            (manifest, origin) = ProgramPackage.Inspect(packagePath, trust);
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
        var details = new ListBox(dialog, "", Describe(manifest, origin, trust, programs));
        var install = new Button(dialog, origin.NeedsApproval ? "Install anyway" : "Install");
        var cancel = new Button(dialog, "Cancel");
        install.Activated += () =>
        {
            app.Announce(Install(
                packagePath, manifest, programsRoot, trust, programs, approved: origin.NeedsApproval));
            dialog.Close();
        };
        cancel.Activated += dialog.Close;
        // Enter from the list must never install what nobody vouches for.
        app.SetPrimary(origin.NeedsApproval ? cancel : install);
        details.Focus();
        dialog.AnnounceOpened();
        return dialog;
    }

    /// <summary>The lines: name and version first, then what it is,
    /// who built it, its key, how many files and how big, and whether
    /// it is an update - the facts a user weighs before saying yes.
    /// One that needs the user's word opens on the warning instead,
    /// and names the key that signed it.</summary>
    private static IReadOnlyList<string> Describe(
        ProgramManifest manifest, PackageOrigin origin, PackageTrust trust, ProgramReport programs)
    {
        var lines = new List<string>();
        if (origin.NeedsApproval)
        {
            lines.Add(Warning(manifest, origin, trust));
            lines.Add("It would run inside Lightspeed and could do anything your account can. "
                + "Install it only if you trust whoever gave it to you");
        }
        lines.Add($"{manifest.Name} {manifest.Version}");
        if (manifest.Description.Length > 0)
            lines.Add(manifest.Description);
        if (manifest.Publisher.Length > 0)
            lines.Add(origin.NeedsApproval
                ? $"Says it is by {manifest.Publisher}"
                : $"By {manifest.Publisher}");
        if (origin.Kind == OriginKind.TrustedByUser)
            lines.Add("Signed by a key you trusted");
        if (origin.Kind == OriginKind.UnknownKey)
            lines.Add($"Signing key {origin.KeyId}");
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

    /// <summary>The first line of an unvouched package, worst case
    /// first: a key change on a program the user already trusted
    /// someone for is what a hijacked update looks like.</summary>
    private static string Warning(ProgramManifest manifest, PackageOrigin origin, PackageTrust trust)
    {
        if (origin.Kind == OriginKind.Unsigned)
            return "Warning: unsigned. Nothing shows who made this";
        if (trust.ApprovedFor(manifest.Key) is { } before)
            return $"Warning: signed by a different key from the one you trusted for {manifest.Name} ({before.KeyId})";
        return "Warning: not from CalmComputers, and signed by a key you have not trusted";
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
        ProgramReport programs, bool approved = false)
    {
        try
        {
            ProgramPackage.Install(packagePath, programsRoot, trust, approved);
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
