using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Lightspeed.Core;
using Microsoft.Win32;

namespace Lightspeed.Files;

/// <summary>Lightspeed in Windows' own menus, for the files and
/// folders its programs open: an entry in Open With, and a line per
/// program in the context menu. Written under the user's
/// <c>Software\Classes</c>, so it needs no elevation and touches no
/// other account; nothing here makes Lightspeed the default for
/// anything - that stays the user's choice in Open With.
///
/// Open With lists applications by executable: two registrations that
/// run <c>Lightspeed.exe</c> are one line there, whatever they are
/// called (tried on Windows 11, November 2026). So Open With gets one
/// entry, "Lightspeed", for every extension an installed program
/// claims, and the file goes to the shell's router as it would from
/// inside. The context menu has no such merging: each program gets
/// "Open in Lightspeed Editor" on the types it claims, on every file
/// if it opens any file, and on folders if it opens those, each
/// launching <c>--with</c> that program
/// (<see cref="LaunchArguments"/>).
///
/// Everything written carries <see cref="Mark"/> in its name, and
/// <see cref="Unregister"/> removes whatever carries it, wherever it
/// is - so registering again after programs were installed or removed
/// clears what the old set left, with no record to keep in step. The
/// commands hold this executable's path: a shell that moves registers
/// again.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsRegistration
{
    /// <summary>The Open With entry's ProgID, and the prefix of every
    /// context-menu verb.</summary>
    public const string Mark = "CalmComputers.Lightspeed";

    private const string OpenWithProgids = "OpenWithProgids";
    private const string PerType = "SystemFileAssociations";
    private const string AnyFile = "*";
    private const string Folder = "Directory";

    private readonly RegistryKey _classes;
    private readonly string _executable;
    private readonly bool _notify;

    /// <param name="classes">The classes key to write under: the
    /// user's, or a scratch key in tests.</param>
    /// <param name="executable">The shell's executable, as the
    /// commands will run it.</param>
    /// <param name="notify">Tell Explorer the associations changed.
    /// Off in tests, which change none it reads.</param>
    public WindowsRegistration(RegistryKey classes, string executable, bool notify = true)
    {
        _classes = classes;
        _executable = executable;
        _notify = notify;
    }

    /// <summary>Over the user's own classes and the running
    /// executable. Null when this process is not Lightspeed.exe -
    /// started through <c>dotnet</c> - since the commands would run
    /// the wrong thing.</summary>
    public static WindowsRegistration? ForUser()
    {
        if (Environment.ProcessPath is not { } path
            || !Path.GetFileName(path).Equals("Lightspeed.exe", StringComparison.OrdinalIgnoreCase))
            return null;
        return new WindowsRegistration(
            Registry.CurrentUser.CreateSubKey(@"Software\Classes", writable: true), path);
    }

    /// <summary>Whether anything of ours is registered.</summary>
    public bool IsRegistered
    {
        get
        {
            using var progId = _classes.OpenSubKey(Mark);
            return progId is not null;
        }
    }

    /// <summary>Register these programs, replacing whatever was
    /// registered before. Returns how many programs got a context-menu
    /// line and how many file types got the Open With entry.</summary>
    public (int Programs, int Types) Register(IReadOnlyList<ProgramDefinition> programs)
    {
        Remove();

        using (var progId = _classes.CreateSubKey(Mark))
        {
            progId.SetValue("", "Lightspeed");
            using var application = progId.CreateSubKey("Application");
            application.SetValue("ApplicationName", "Lightspeed");
            using var command = progId.CreateSubKey(@"shell\open\command");
            command.SetValue("", $"\"{_executable}\" \"%1\"");
        }

        var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var registered = 0;
        foreach (var program in programs)
        {
            // The name goes inside a quoted argument.
            if (program.Name.Contains('"') || VerbName(program) is not { } verb)
                continue;
            var label = $"Open in Lightspeed {program.Name}";
            var any = false;
            foreach (var claim in program.Capabilities.OfType<Capability.OpensFiles>())
                foreach (var extension in claim.Extensions)
                {
                    if (!IsExtension(extension))
                        continue;
                    if (types.Add(extension))
                    {
                        using var progIds = _classes.CreateSubKey($@".{extension}\{OpenWithProgids}");
                        progIds.SetValue(Mark, Array.Empty<byte>(), RegistryValueKind.None);
                    }
                    WriteVerb($@"{PerType}\.{extension}", verb, label, program.Name, "%1");
                    any = true;
                }
            if (program.OpensAnyFile)
            {
                WriteVerb(AnyFile, verb, label, program.Name, "%1");
                any = true;
            }
            if (program.OpensFolders)
            {
                WriteVerb(Folder, verb, label, program.Name, "%V");
                any = true;
            }
            if (any)
                registered++;
        }
        Notify();
        return (registered, types.Count);
    }

    /// <summary>Remove everything of ours. False when there was
    /// nothing.</summary>
    public bool Unregister()
    {
        var removed = Remove();
        if (removed)
            Notify();
        return removed;
    }

    // ── The file manager ──

    /// <summary>The verb that makes Lightspeed what opens a folder.
    /// Not under <see cref="Mark"/>'s prefix: the menus' removal must
    /// leave it alone, and it theirs.</summary>
    public const string FileManagerVerb = "CalmComputers.LightspeedFileManager";

    /// <summary>Where the default that was there before is kept, on
    /// our verb's key, to be put back.</summary>
    private const string Previous = "Previous";

    /// <summary>File system folders, and drive roots, which are a
    /// class of their own. Not <c>Folder</c>, which is also Control
    /// Panel, This PC and the rest of the shell's namespace: places
    /// with no path, which Lightspeed could not show.</summary>
    private static readonly string[] FolderClasses = { Folder, "Drive" };

    /// <summary>Whether opening a folder in Windows opens it in
    /// Lightspeed: our verb is the default one, on folders at
    /// least.</summary>
    public bool IsFileManager
    {
        get
        {
            using var shell = _classes.OpenSubKey($@"{Folder}\shell");
            return string.Equals(
                shell?.GetValue("") as string, FileManagerVerb, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Make Lightspeed what opens a folder or a drive, or
    /// stop. Windows runs a class's default verb when something is
    /// opened with no verb named - Enter on a folder on the desktop, a
    /// path typed into the Run dialog, another program asking for a
    /// folder to be shown - and the user's classes may name which verb
    /// that is, so this is one value and one verb per class: the way
    /// Explorer++ does it. The folder arrives as a path on the command
    /// line and goes to the router like any other
    /// (<see cref="Shell.OpenFromOutside"/>). File Explorer's own Open
    /// stays in the context menu, and Windows+E and Explorer's own
    /// navigation never ask. A default someone else set is kept and
    /// put back on the way out.</summary>
    public void SetFileManager(bool on)
    {
        foreach (var name in FolderClasses)
        {
            if (on)
            {
                using var shell = _classes.CreateSubKey($@"{name}\shell");
                using var verb = shell.CreateSubKey(FileManagerVerb);
                var before = shell.GetValue("") as string;
                if (before is { Length: > 0 }
                    && !before.Equals(FileManagerVerb, StringComparison.OrdinalIgnoreCase))
                    verb.SetValue(Previous, before);
                verb.SetValue("", "Open in Lightspeed");
                using var command = verb.CreateSubKey("command");
                command.SetValue("", $"\"{_executable}\" \"%1\"");
                shell.SetValue("", FileManagerVerb);
                continue;
            }
            using (var shell = _classes.OpenSubKey($@"{name}\shell", writable: true))
            {
                if (shell is null)
                    continue;
                string? before;
                using (var verb = shell.OpenSubKey(FileManagerVerb))
                    before = verb?.GetValue(Previous) as string;
                // Only while the default is still ours: one set since
                // is someone else's choice.
                if (string.Equals(
                    shell.GetValue("") as string, FileManagerVerb, StringComparison.OrdinalIgnoreCase))
                {
                    if (before is { Length: > 0 })
                        shell.SetValue("", before);
                    else
                        shell.DeleteValue("", throwOnMissingValue: false);
                }
                shell.DeleteSubKeyTree(FileManagerVerb, throwOnMissingSubKey: false);
            }
            Prune($@"{name}\shell");
            Prune(name);
        }
        Notify();
    }

    private void WriteVerb(string under, string verb, string label, string program, string target)
    {
        using var key = _classes.CreateSubKey($@"{under}\shell\{verb}");
        key.SetValue("", label);
        using var command = key.CreateSubKey("command");
        command.SetValue(
            "", $"\"{_executable}\" {LaunchArguments.With} \"{program}\" \"{target}\"");
    }

    /// <summary>The verb's key name: the mark, then the program's name
    /// reduced to letters and digits. Null for a name with neither.</summary>
    private static string? VerbName(ProgramDefinition program)
    {
        var id = new string(program.Name.Where(char.IsAsciiLetterOrDigit).ToArray());
        return id.Length > 0 ? $"{Mark}.{id}" : null;
    }

    /// <summary>A claim that can be a key name: a program's extension
    /// list is its own, and a separator in one would write somewhere
    /// else.</summary>
    private static bool IsExtension(string extension) =>
        extension.Length is > 0 and <= 64
        && extension.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+' or '.');

    private bool Remove()
    {
        var removed = false;
        if (_classes.OpenSubKey(Mark) is { } progId)
        {
            progId.Dispose();
            _classes.DeleteSubKeyTree(Mark, throwOnMissingSubKey: false);
            removed = true;
        }
        foreach (var name in _classes.GetSubKeyNames())
        {
            if (!name.StartsWith('.'))
                continue;
            using (var progIds = _classes.OpenSubKey($@"{name}\{OpenWithProgids}", writable: true))
            {
                if (progIds?.GetValueNames().Contains(Mark, StringComparer.OrdinalIgnoreCase) != true)
                    continue;
                progIds.DeleteValue(Mark, throwOnMissingValue: false);
                removed = true;
            }
            Prune($@"{name}\{OpenWithProgids}");
            Prune(name);
        }
        using (var perType = _classes.OpenSubKey(PerType))
            foreach (var name in perType?.GetSubKeyNames() ?? Array.Empty<string>())
                removed |= RemoveVerbs($@"{PerType}\{name}");
        Prune(PerType);
        removed |= RemoveVerbs(AnyFile);
        removed |= RemoveVerbs(Folder);
        return removed;
    }

    /// <summary>Delete our verbs under a class's <c>shell</c> key, and
    /// the keys that are empty once they are gone.</summary>
    private bool RemoveVerbs(string under)
    {
        var removed = false;
        using (var shell = _classes.OpenSubKey($@"{under}\shell", writable: true))
        {
            if (shell is null)
                return false;
            foreach (var verb in shell.GetSubKeyNames())
                if (verb.StartsWith(Mark + ".", StringComparison.OrdinalIgnoreCase))
                {
                    shell.DeleteSubKeyTree(verb, throwOnMissingSubKey: false);
                    removed = true;
                }
        }
        if (removed)
        {
            Prune($@"{under}\shell");
            Prune(under);
        }
        return removed;
    }

    /// <summary>Delete a key we may have made, if nothing is left in
    /// it. One with anything in it is someone else's too.</summary>
    private void Prune(string path)
    {
        using (var key = _classes.OpenSubKey(path))
            if (key is null || key.SubKeyCount > 0 || key.ValueCount > 0)
                return;
        _classes.DeleteSubKey(path, throwOnMissingSubKey: false);
    }

    private void Notify()
    {
        if (_notify)
            SHChangeNotify(AssociationsChanged, 0, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>SHCNE_ASSOCCHANGED: Explorer reads the classes again.</summary>
    private const int AssociationsChanged = 0x08000000;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
