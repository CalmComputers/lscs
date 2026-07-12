using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Lightspeed.Core;

namespace Lightspeed.Files;

/// <summary>
/// The Windows shell implementation of <see cref="IFileOpener"/>:
/// launching files with a chosen program or the system default,
/// showing the real Open With dialog, and enumerating recommended
/// handlers. All interop is source-generated (LibraryImport /
/// GeneratedComInterface), so Native AOT needs no runtime marshalling.
/// </summary>
public sealed partial class WindowsFileOpener : IFileOpener
{
    public void OpenWithExe(string path, string exe)
    {
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(path) ?? "",
            UseShellExecute = false,
        };
        info.ArgumentList.Add(path);
        Process.Start(info)?.Dispose();
    }

    public void OpenWithSystemDefault(string path)
    {
        // ShellExecute semantics: documents open in their default
        // handler, executables run — from their own directory, so
        // relative resource loading works.
        var info = new ProcessStartInfo(path)
        {
            WorkingDirectory = Path.GetDirectoryName(path) ?? "",
            UseShellExecute = true,
        };
        Process.Start(info)?.Dispose();
    }

    public unsafe void OpenWithSystemDialog(string path)
    {
        EnsureCom();
        fixed (char* file = path)
        {
            var info = new OPENASINFO
            {
                pcszFile = file,
                pcszClass = null,
                oaifInFlags = OAIF_ALLOW_REGISTRATION | OAIF_EXEC,
            };
            _ = SHOpenWithDialog(0, &info);
        }
    }

    public IReadOnlyList<ShellHandler> EnumerateHandlers(string extension)
    {
        EnsureCom();
        var handlers = new List<ShellHandler>();
        // The router stores extensions dotless; the shell wants the dot.
        if (SHAssocEnumHandlers("." + extension.TrimStart('.'),
                ASSOC_FILTER_RECOMMENDED, out var enumerator) != 0 || enumerator is null)
            return handlers;
        while (enumerator.Next(1, out var handler, out var fetched) == 0
            && fetched == 1 && handler is not null)
        {
            if (handler.GetName(out var exe) == 0 && exe.Length > 0)
            {
                var name = handler.GetUIName(out var uiName) == 0 && uiName.Length > 0
                    ? uiName
                    : Path.GetFileNameWithoutExtension(exe);
                handlers.Add(new ShellHandler(name, exe));
            }
        }
        return handlers;
    }

    /// <summary>Shell APIs want COM initialized on the calling thread;
    /// initialize once and leave it for the thread's lifetime
    /// (S_FALSE / RPC_E_CHANGED_MODE mean someone else already did).</summary>
    private static void EnsureCom() => _ = CoInitializeEx(0, COINIT_APARTMENTTHREADED);

    // Constants from shlobj_core.h / objbase.h.
    private const uint OAIF_ALLOW_REGISTRATION = 0x1;
    private const uint OAIF_EXEC = 0x4;
    private const int ASSOC_FILTER_RECOMMENDED = 0x1;
    private const uint COINIT_APARTMENTTHREADED = 0x2;

    private unsafe struct OPENASINFO
    {
        public char* pcszFile;
        public char* pcszClass;
        public uint oaifInFlags;
    }

    [LibraryImport("shell32.dll")]
    private static unsafe partial int SHOpenWithDialog(nint hwnd, OPENASINFO* info);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHAssocEnumHandlers(
        string extra, int filter,
        [MarshalAs(UnmanagedType.Interface)] out IEnumAssocHandlers? enumerator);

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint apartment);

    [GeneratedComInterface]
    [Guid("973810ae-9599-4b88-9e4d-6ee98c9552da")]
    internal partial interface IEnumAssocHandlers
    {
        [PreserveSig]
        int Next(uint count,
            [MarshalAs(UnmanagedType.Interface)] out IAssocHandler? handler,
            out uint fetched);
    }

    /// <summary>Only the first two vtable slots are declared-and-used;
    /// the trailing methods are transcribed from shobjidl_core.h to
    /// keep the vtable honest if a later slot is ever called.</summary>
    [GeneratedComInterface]
    [Guid("F04061AC-1659-4a3f-A954-775AA57FC083")]
    internal partial interface IAssocHandler
    {
        [PreserveSig]
        int GetName([MarshalAs(UnmanagedType.LPWStr)] out string name);

        [PreserveSig]
        int GetUIName([MarshalAs(UnmanagedType.LPWStr)] out string uiName);

        [PreserveSig]
        int GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] out string path, out int index);

        [PreserveSig]
        int IsRecommended();

        [PreserveSig]
        int MakeDefault([MarshalAs(UnmanagedType.LPWStr)] string description);

        [PreserveSig]
        int Invoke(nint dataObject);

        [PreserveSig]
        int CreateInvoker(nint dataObject, out nint invoker);
    }
}

/// <summary>Deletion through the shell: to the recycle bin by default.
/// SHFileOperationW rather than IFileOperation — a flat import, no COM
/// object model, same bin.</summary>
public static partial class ShellFileOps
{
    /// <summary>Moves the paths to the recycle bin. False when the
    /// shell refused or the user's policy blocked it — callers fall
    /// back to asking about permanent deletion, never silently doing
    /// it.</summary>
    public static unsafe bool MoveToRecycleBin(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return true;
        // pFrom is a double-null-terminated list.
        var joined = string.Join('\0', paths) + "\0\0";
        fixed (char* from = joined)
        {
            var op = new SHFILEOPSTRUCTW
            {
                wFunc = FO_DELETE,
                pFrom = from,
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
            };
            return SHFileOperationW(&op) == 0 && op.fAnyOperationsAborted == 0;
        }
    }

    // Constants from shellapi.h.
    private const uint FO_DELETE = 3;
    private const ushort FOF_ALLOWUNDO = 0x40;
    private const ushort FOF_NOCONFIRMATION = 0x10;
    private const ushort FOF_SILENT = 0x4;
    private const ushort FOF_NOERRORUI = 0x400;

    private unsafe struct SHFILEOPSTRUCTW
    {
        public nint hwnd;
        public uint wFunc;
        public char* pFrom;
        public char* pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public nint hNameMappings;
        public char* lpszProgressTitle;
    }

    [LibraryImport("shell32.dll")]
    private static unsafe partial int SHFileOperationW(SHFILEOPSTRUCTW* op);
}
