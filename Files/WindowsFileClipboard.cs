using System.Runtime.InteropServices;
using Lightspeed.Core;

namespace Lightspeed.Files;

/// <summary>
/// Files on the Windows clipboard, both ways (docs/architecture.md,
/// section 5.10). Local files go on as plain paths and outlive
/// Lightspeed. Remote ones go on as a promise: Windows calls
/// <see cref="FileDataObject"/> back when a program pastes, and the
/// download happens then. Those calls arrive on the thread that made
/// the promise, so that is a thread of this class's own, which does
/// nothing but pump messages; neither a paste elsewhere nor the download
/// under it touches the app thread.
/// </summary>
public sealed partial class WindowsFileClipboard : ISystemFileClipboard, IDisposable
{
    private const int TryTimes = 20;
    private const int TryEveryMs = 25;

    /// <summary>How long a copy made during a download goes on waiting
    /// after it. The program that is pasting asks for the list again
    /// before it copies, and must not find the newer files: it would
    /// paste those instead, or move them.</summary>
    private const int SettleMs = 2000;

    private readonly Drives _drives;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private uint _threadId;
    private volatile bool _stopping;
    private volatile int _foreignCopies;

    /// <summary>What the app thread last asked for and is not done:
    /// true when it is. Only the last one matters.</summary>
    private Func<bool>? _pending;

    // The clipboard thread's alone.
    private uint _lastSequence;
    private nint _offered;
    private long _settledMs;

    public WindowsFileClipboard(Drives drives)
    {
        _drives = drives;
        _thread = new Thread(Run) { IsBackground = true, Name = "File clipboard" };
        if (OperatingSystem.IsWindows())
            _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait();
    }

    public int ForeignCopies => _foreignCopies;
    public bool HasFiles => IsClipboardFormatAvailable(CF_HDROP);
    public bool IsEmpty => CountClipboardFormats() == 0;

    public void Write(IReadOnlyList<string> paths, bool cut) => Ask(() => Offer(paths, cut));

    public void Clear() => Ask(() =>
    {
        if (!HasFiles)
            return true;
        if (!OpenClipboard(0))
            return false;
        EmptyClipboard();
        CloseClipboard();
        _lastSequence = GetClipboardSequenceNumber();
        Release();
        return true;
    });

    /// <summary>Hand the clipboard thread something to do, without
    /// waiting for it: a program that is pasting a remote file has the
    /// clipboard to itself until the file is down.</summary>
    private void Ask(Func<bool> work)
    {
        Volatile.Write(ref _pending, work);
        PostThreadMessageW(_threadId, WM_NULL, 0, 0);
    }

    public unsafe (IReadOnlyList<string> Paths, bool Cut)? Read()
    {
        if (!Open())
            return null;
        try
        {
            var drop = GetClipboardData(CF_HDROP);
            if (drop == 0)
                return null;
            var paths = new List<string>();
            var count = DragQueryFileW(drop, uint.MaxValue, null, 0);
            for (uint i = 0; i < count; i++)
            {
                var buffer = new char[DragQueryFileW(drop, i, null, 0) + 1];
                fixed (char* text = buffer)
                    paths.Add(new string(text, 0, (int)DragQueryFileW(drop, i, text, (uint)buffer.Length)));
            }
            var cut = false;
            var effect = GetClipboardData(FileDataObject.PreferredDropEffect);
            if (effect != 0 && GlobalSize(effect) >= sizeof(uint))
            {
                var value = *(uint*)GlobalLock(effect);
                GlobalUnlock(effect);
                // Explorer's copy is copy or link; its cut is move alone.
                cut = (value & FileDataObject.EffectMove) != 0 && (value & FileDataObject.EffectCopy) == 0;
            }
            return (paths, cut);
        }
        finally
        {
            CloseClipboard();
        }
    }

    public void Dispose()
    {
        _stopping = true;
        PostThreadMessageW(_threadId, WM_NULL, 0, 0);
        // A download someone is waiting on does not hold up the exit.
        _thread.Join(500);
    }

    // -- The clipboard thread --

    private void Run()
    {
        _ = OleInitialize(0);
        _threadId = GetCurrentThreadId();
        // Makes the message queue, which has to be there before
        // anything is posted to it.
        PeekMessageW(out _, 0, 0, 0, 0);
        // Files copied before Lightspeed started count as well.
        if (HasFiles)
            _foreignCopies = 1;
        _lastSequence = GetClipboardSequenceNumber();
        _ready.Set();
        try
        {
            _drives.Exports.Sweep();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        while (!_stopping)
            Pump();
        // A promise nobody will be here to keep.
        if (_offered != 0 && OleIsCurrentClipboard(_offered) == 0)
            _ = OleSetClipboard(0);
        Release();
        OleUninitialize();
    }

    /// <summary>Wait a moment for messages and handle what came: calls
    /// from other programs, work from the app thread, and a look at
    /// whether the clipboard has changed. Also what a download waits in,
    /// so that the next copy does not wait for it.</summary>
    private void Pump()
    {
        _ = MsgWaitForMultipleObjectsEx(0, 0, PollMs, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
        while (PeekMessageW(out var message, 0, 0, 0, PM_REMOVE))
        {
            TranslateMessage(in message);
            DispatchMessageW(in message);
        }
        Look();
        // Tried again next time round when the clipboard is taken.
        if (Environment.TickCount64 >= _settledMs && Volatile.Read(ref _pending) is { } work && work())
            Interlocked.CompareExchange(ref _pending, null, work);
    }

    private void Look()
    {
        var sequence = GetClipboardSequenceNumber();
        if (sequence == _lastSequence)
            return;
        _lastSequence = sequence;
        // The number also moves when a promise of ours is kept.
        if (_offered != 0 && OleIsCurrentClipboard(_offered) == 0)
            return;
        Release();
        if (!HasFiles)
            return;
        _foreignCopies++;
        // Newer than anything still waiting for its turn.
        Volatile.Write(ref _pending, null);
    }

    private bool Offer(IReadOnlyList<string> paths, bool cut)
    {
        var remote = paths.Any(p => !Drives.IsLocal(p));
        var pointer = FileDataObject.PointerTo(
            new FileDataObject(paths, cut && !remote, remote ? () => Fetch(paths) : null, Await));
        if (OleSetClipboard(pointer) != 0)
        {
            Marshal.Release(pointer);
            return false;
        }
        Release();
        if (remote)
        {
            _offered = pointer;
        }
        else
        {
            // Plain data from here on, which needs no one to answer
            // for it.
            _ = OleFlushClipboard();
            Marshal.Release(pointer);
        }
        _lastSequence = GetClipboardSequenceNumber();
        return true;
    }

    private Task<IReadOnlyList<string>> Fetch(IReadOnlyList<string> paths) =>
        Task.Factory.StartNew(() => _drives.Exports.Fetch(paths), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private void Await(Task task)
    {
        while (!task.IsCompleted && !_stopping)
            Pump();
        if (Volatile.Read(ref _pending) is not null)
            _settledMs = Environment.TickCount64 + SettleMs;
    }

    private void Release()
    {
        if (_offered != 0)
            Marshal.Release(_offered);
        _offered = 0;
    }

    /// <summary>One program at a time has the clipboard open, usually
    /// for a moment.</summary>
    private static bool Open()
    {
        for (var i = 0; i < TryTimes; i++)
        {
            if (OpenClipboard(0))
                return true;
            Thread.Sleep(TryEveryMs);
        }
        return false;
    }

    internal const uint CF_HDROP = 15;
    private const uint WM_NULL = 0;
    private const uint PM_REMOVE = 1;
    private const uint PollMs = 50;
    private const uint QS_ALLINPUT = 0x04FF;
    private const uint MWMO_INPUTAVAILABLE = 4;

    private struct MSG
    {
        public nint Window;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsClipboardFormatAvailable(uint format);

    [LibraryImport("user32.dll")]
    private static partial int CountClipboardFormats();

    [LibraryImport("user32.dll")]
    private static partial uint GetClipboardSequenceNumber();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint owner);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [LibraryImport("user32.dll")]
    private static partial nint GetClipboardData(uint format);

    [LibraryImport("user32.dll")]
    private static partial uint MsgWaitForMultipleObjectsEx(
        uint count, nint handles, uint milliseconds, uint wake, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessageW(out MSG message, nint window, uint first, uint last, uint remove);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TranslateMessage(in MSG message);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(in MSG message);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessageW(uint thread, uint message, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalLock(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial int GlobalUnlock(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial nuint GlobalSize(nint handle);

    [LibraryImport("shell32.dll")]
    private static unsafe partial uint DragQueryFileW(nint drop, uint index, char* buffer, uint size);

    [LibraryImport("ole32.dll")]
    private static partial int OleInitialize(nint reserved);

    [LibraryImport("ole32.dll")]
    private static partial void OleUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int OleSetClipboard(nint dataObject);

    [LibraryImport("ole32.dll")]
    private static partial int OleFlushClipboard();

    [LibraryImport("ole32.dll")]
    private static partial int OleIsCurrentClipboard(nint dataObject);
}
