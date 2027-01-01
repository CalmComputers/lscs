using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Lightspeed.Files;

/// <summary>What is being asked for: FORMATETC, from objidl.h.</summary>
internal struct FormatEtc
{
    public ushort Format;
    public nint Device;
    public uint Aspect;
    public int Index;
    public uint Medium;
}

/// <summary>What is handed over: STGMEDIUM, from objidl.h.</summary>
internal struct StorageMedium
{
    public uint Medium;
    public nint Handle;
    public nint Release;
}

[GeneratedComInterface]
[Guid("0000010e-0000-0000-c000-000000000046")]
internal partial interface IDataObject
{
    [PreserveSig]
    int GetData(in FormatEtc format, out StorageMedium medium);

    [PreserveSig]
    int GetDataHere(nint format, nint medium);

    [PreserveSig]
    int QueryGetData(in FormatEtc format);

    [PreserveSig]
    int GetCanonicalFormatEtc(nint format, nint result);

    [PreserveSig]
    int SetData(nint format, nint medium, int release);

    [PreserveSig]
    int EnumFormatEtc(uint direction, out nint enumerator);

    [PreserveSig]
    int DAdvise(nint format, uint flags, nint sink, out uint connection);

    [PreserveSig]
    int DUnadvise(uint connection);

    [PreserveSig]
    int EnumDAdvise(out nint enumerator);
}

/// <summary>Files as a data object: the list of paths every program
/// takes (CF_HDROP), and whether they were copied or cut. With a fetch,
/// the list is not known until it is asked for, and asking is what
/// fetches - once, however many times it is pasted.</summary>
[GeneratedComClass]
internal sealed partial class FileDataObject : IDataObject
{
    internal const uint EffectCopy = 1;
    internal const uint EffectMove = 2;
    internal const uint EffectLink = 4;
    internal static readonly uint PreferredDropEffect = RegisterClipboardFormatW("Preferred DropEffect");

    private const int S_OK = 0;
    private const int E_NOTIMPL = unchecked((int)0x80004001);
    private const int E_FAIL = unchecked((int)0x80004005);
    private const int E_OUTOFMEMORY = unchecked((int)0x8007000E);
    private const int DV_E_FORMATETC = unchecked((int)0x80040064);
    private const int OLE_E_ADVISENOTSUPPORTED = unchecked((int)0x80040003);
    private const uint TYMED_HGLOBAL = 1;
    private const uint DVASPECT_CONTENT = 1;
    private const uint DATADIR_GET = 1;
    private const uint GMEM_MOVEABLE = 2;

    private static readonly StrategyBasedComWrappers Wrappers = new();

    private readonly Func<Task<IReadOnlyList<string>>>? _fetch;
    private readonly Action<Task>? _wait;
    private readonly uint _effect;
    private IReadOnlyList<string>? _paths;
    private Task<IReadOnlyList<string>>? _fetching;
    private long _failedMs = long.MinValue / 2;

    /// <summary>A program that is refused asks again at once, some
    /// three times over. This long, the refusal stands: one wait, and one
    /// line said about it.</summary>
    internal int RetryAfterMs { get; set; } = 3000;

    /// <param name="fetch">Starts the fetch, or null for paths that
    /// are good as they are.</param>
    /// <param name="wait">Waits for it, and may take further calls
    /// while it does.</param>
    public FileDataObject(IReadOnlyList<string> paths, bool cut,
        Func<Task<IReadOnlyList<string>>>? fetch = null, Action<Task>? wait = null)
    {
        _fetch = fetch;
        _wait = wait;
        _paths = fetch is null ? paths : null;
        // No link to a fetched file: it is a copy that gets swept.
        _effect = cut ? EffectMove : fetch is null ? EffectCopy | EffectLink : EffectCopy;
    }

    /// <summary>An IDataObject pointer the caller releases.</summary>
    internal static nint PointerTo(FileDataObject data)
    {
        var unknown = Wrappers.GetOrCreateComInterfaceForObject(data, CreateComInterfaceFlags.None);
        var iid = typeof(IDataObject).GUID;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in iid, out var pointer));
        Marshal.Release(unknown);
        return pointer;
    }

    public int GetData(in FormatEtc format, out StorageMedium medium)
    {
        medium = default;
        var known = QueryGetData(in format);
        if (known != S_OK)
            return known;
        byte[] bytes;
        if (format.Format == (ushort)PreferredDropEffect)
        {
            bytes = BitConverter.GetBytes(_effect);
        }
        else
        {
            if (_paths is null && !Fetched())
                return E_FAIL;
            bytes = DropFiles(_paths!);
        }
        var handle = GlobalAlloc(GMEM_MOVEABLE, (nuint)bytes.Length);
        if (handle == 0)
            return E_OUTOFMEMORY;
        Marshal.Copy(bytes, 0, GlobalLock(handle), bytes.Length);
        GlobalUnlock(handle);
        medium.Medium = TYMED_HGLOBAL;
        medium.Handle = handle;
        return S_OK;
    }

    /// <summary>Two programs may ask at once, the second while the
    /// first one's fetch is being waited for: they share it.</summary>
    private bool Fetched()
    {
        if (_fetching is null && Environment.TickCount64 - _failedMs < RetryAfterMs)
            return false;
        var task = _fetching ??= _fetch!();
        _wait!(task);
        if (task.IsCompletedSuccessfully)
        {
            _paths = task.Result;
            return true;
        }
        _failedMs = Environment.TickCount64;
        _fetching = null;
        return false;
    }

    public int QueryGetData(in FormatEtc format) =>
        (format.Format == WindowsFileClipboard.CF_HDROP || format.Format == (ushort)PreferredDropEffect)
        && (format.Medium & TYMED_HGLOBAL) != 0 && format.Aspect == DVASPECT_CONTENT
            ? S_OK
            : DV_E_FORMATETC;

    public unsafe int EnumFormatEtc(uint direction, out nint enumerator)
    {
        enumerator = 0;
        if (direction != DATADIR_GET)
            return E_NOTIMPL;
        var formats = stackalloc FormatEtc[2];
        formats[0] = Offered(WindowsFileClipboard.CF_HDROP);
        formats[1] = Offered(PreferredDropEffect);
        return SHCreateStdEnumFmtEtc(2, formats, out enumerator);
    }

    private static FormatEtc Offered(uint format) => new()
    {
        Format = (ushort)format,
        Aspect = DVASPECT_CONTENT,
        Index = -1,
        Medium = TYMED_HGLOBAL,
    };

    /// <summary>The DROPFILES layout (shlobj_core.h): a header of
    /// twenty bytes, then the paths in UTF-16, each ended by a null and
    /// the list by another.</summary>
    internal static byte[] DropFiles(IReadOnlyList<string> paths)
    {
        const int header = 20;
        var text = System.Text.Encoding.Unicode.GetBytes(string.Concat(paths.Select(p => p + "\0")) + "\0");
        var bytes = new byte[header + text.Length];
        BitConverter.GetBytes(header).CopyTo(bytes, 0);
        BitConverter.GetBytes(1).CopyTo(bytes, 16);
        text.CopyTo(bytes, header);
        return bytes;
    }

    public int GetDataHere(nint format, nint medium) => E_NOTIMPL;
    public int GetCanonicalFormatEtc(nint format, nint result) => E_NOTIMPL;
    public int SetData(nint format, nint medium, int release) => E_NOTIMPL;

    public int DAdvise(nint format, uint flags, nint sink, out uint connection)
    {
        connection = 0;
        return OLE_E_ADVISENOTSUPPORTED;
    }

    public int DUnadvise(uint connection) => OLE_E_ADVISENOTSUPPORTED;

    public int EnumDAdvise(out nint enumerator)
    {
        enumerator = 0;
        return OLE_E_ADVISENOTSUPPORTED;
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormatW(string name);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalAlloc(uint flags, nuint bytes);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalLock(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial int GlobalUnlock(nint handle);

    [LibraryImport("shell32.dll")]
    private static unsafe partial int SHCreateStdEnumFmtEtc(uint count, FormatEtc* formats, out nint enumerator);
}
