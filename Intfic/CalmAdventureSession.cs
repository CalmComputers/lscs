using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Lightspeed.Intfic;

/// <summary>CalmAdventure at work, in this process: a thread of its own
/// that compiles or plays as the <c>ca</c> program would with the same
/// arguments (<c>src\dll.rs</c> there). Messages to and from a game are
/// RemGlk's JSON, as an interpreter's are. Starting a program took
/// longer than compiling most games does.</summary>
/// <remarks>It never calls us, and is asked for what it has said, so
/// nothing of ours has to outlive a reload of Intfic. All but
/// <see cref="Stop"/> is for one thread at a time.</remarks>
internal sealed unsafe class CalmAdventureSession : IStoryProcess
{
    private readonly Library _library;
    private nint _session;
    private bool _over;

    /// <param name="library">The full path of calmadventure.dll.</param>
    public CalmAdventureSession(string library, IEnumerable<string> arguments)
    {
        _library = Library.At(library);
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            foreach (var argument in arguments) w.WriteStringValue(argument);
            w.WriteEndArray();
        }
        var bytes = buffer.ToArray();
        fixed (byte* from = bytes) _session = _library.Start(from, (nuint)bytes.Length);
        if (_session == 0) throw new IOException("CalmAdventure did not start.");
    }

    /// <summary>A story being played.</summary>
    public static CalmAdventureSession Play(string library, string story) => new(library, ["glk", Path.GetFullPath(story)]);

    /// <summary>Do one thing to its end, such as compile, and give what
    /// was said, with an exit code of 1 if it went wrong.</summary>
    public static (int Exit, string Output) Run(string library, IEnumerable<string> arguments, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var session = new CalmAdventureSession(library, arguments);
        using var stop = cancel.Register(session.Stop);
        while (session.Next(-1) is { } json)
        {
            if (!IsLast(json)) continue;
            cancel.ThrowIfCancellationRequested();
            var (output, error) = Last(json);
            return (error is null ? 0 : 1, $"{output}\n{error}".ReplaceLineEndings("\n"));
        }
        throw new IOException("CalmAdventure stopped without a word.");
    }

    public bool TryRead(out StoryEvent? item)
    {
        item = null;
        if (_over || _session == 0 || Next(0) is not { } json) return false;
        _over = IsLast(json);
        item = _over ? new StoryEvent.Exited(Last(json).Error) : new StoryEvent.Output(json);
        return true;
    }

    public void Send(string json)
    {
        if (_session == 0) return;
        var bytes = Encoding.UTF8.GetBytes(json);
        fixed (byte* from = bytes) _library.Send(_session, from, (nuint)bytes.Length);
        GC.KeepAlive(this);
    }

    /// <summary>Have it end soon, whatever it is in the middle of. It
    /// still has to be disposed.</summary>
    private void Stop() => _library.Stop(_session);

    /// <summary>End it. Its thread may go on for a moment, but has let
    /// go of the story's file already.</summary>
    public void Dispose()
    {
        Close();
        GC.SuppressFinalize(this);
    }

    /// <summary>For one that is kept for as long as Intfic is loaded, whose
    /// thread would otherwise wait for ever after a reload.</summary>
    ~CalmAdventureSession() => Close();

    private void Close()
    {
        if (_session == 0) return;
        _library.Close(_session);
        _session = 0;
    }

    /// <summary>A message that is the last. Any quote in what a game says
    /// is escaped, so nothing it says looks like this.</summary>
    public static bool IsLast(string json) => json.Contains("\"type\":\"ended\"", StringComparison.Ordinal);

    public static (string Output, string? Error) Last(string json)
    {
        using var document = JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("output").GetString() ?? "", document.RootElement.GetProperty("error").GetString());
    }

    /// <summary>What it says next, or null for nothing within so many
    /// milliseconds; less than 0 waits for it.</summary>
    public string? Next(int wait)
    {
        var text = _library.Next(_session, wait);
        if (text == 0) return null;
        nuint length;
        var from = _library.Text(text, &length);
        var json = Encoding.UTF8.GetString(from, (int)length);
        _library.CloseText(text);
        GC.KeepAlive(this);
        return json;
    }

    /// <summary>calmadventure.dll, and what is in it. One that is loaded
    /// stays, since a game may still be on its way out.</summary>
    private sealed class Library
    {
        private static readonly Dictionary<(string Path, DateTime Written), Library> Loaded = new();

        public readonly delegate* unmanaged<byte*, nuint, nint> Start;
        public readonly delegate* unmanaged<nint, byte*, nuint, void> Send;
        public readonly delegate* unmanaged<nint, int, nint> Next;
        public readonly delegate* unmanaged<nint, void> Stop;
        public readonly delegate* unmanaged<nint, void> Close;
        public readonly delegate* unmanaged<nint, nuint*, byte*> Text;
        public readonly delegate* unmanaged<nint, void> CloseText;

        private Library(nint handle)
        {
            Start = (delegate* unmanaged<byte*, nuint, nint>)NativeLibrary.GetExport(handle, "ca_start");
            Send = (delegate* unmanaged<nint, byte*, nuint, void>)NativeLibrary.GetExport(handle, "ca_send");
            Next = (delegate* unmanaged<nint, int, nint>)NativeLibrary.GetExport(handle, "ca_next");
            Stop = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(handle, "ca_stop");
            Close = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(handle, "ca_close");
            Text = (delegate* unmanaged<nint, nuint*, byte*>)NativeLibrary.GetExport(handle, "ca_text");
            CloseText = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(handle, "ca_close_text");
        }

        public static Library At(string path)
        {
            // A library built again at the same path is another one.
            var key = (path.ToUpperInvariant(), File.GetLastWriteTimeUtc(path));
            lock (Loaded)
            {
                if (Loaded.TryGetValue(key, out var known)) return known;
                try
                {
                    return Loaded[key] = new Library(NativeLibrary.Load(IsOurs(path) ? path : Copied(path)));
                }
                catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or UnauthorizedAccessException)
                {
                    throw new IOException($"{path} can't be used as {Interpreters.CalmAdventure}: {e.Message}");
                }
            }
        }

        private static bool IsOurs(string path) => path.StartsWith(Interpreters.Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        /// <summary>A copy to load. Windows won't let a loaded library be
        /// written over, and one the settings name is likely to be where
        /// cargo builds it.</summary>
        private static string Copied(string path)
        {
            var all = Path.Combine(Path.GetTempPath(), "Lightspeed-CalmAdventure");
            Directory.CreateDirectory(all);
            foreach (var old in Directory.GetFiles(all, "*.dll"))
            {
                // One in use stays.
                try { File.Delete(old); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            var copy = Path.Combine(all, $"{Guid.NewGuid():N}.dll");
            File.Copy(path, copy);
            return copy;
        }
    }
}
