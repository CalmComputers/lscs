using System.Diagnostics;
using System.Text;
using System.Threading.Channels;

namespace Lightspeed.Intfic;

/// <summary>What a story's interpreter process said: one JSON object
/// of RemGlk's protocol, or that it ended.</summary>
internal abstract record StoryEvent
{
    public sealed record Output(string Json) : StoryEvent;
    public sealed record Exited(string? Error) : StoryEvent;
}

/// <summary>A story's interpreter as its world sees it: JSON in,
/// JSON out. Tests fake it; <see cref="StoryProcess"/> is a real one,
/// and <see cref="CalmAdventureSession"/> is the one that has no process.</summary>
internal interface IStoryProcess : IDisposable
{
    bool TryRead(out StoryEvent? item);
    void Send(string json);
}

/// <summary>Which interpreter plays a story file, by what the file
/// is: Bocfel for Z-code, Git for Glulx, tadsr for TADS 2 and 3, aavm
/// for the Å-machine, which is Dialog's, and CalmAdventure's own library. A blorb says which in its executable chunk, so its
/// extension does not have to.</summary>
internal static class Interpreters
{
    /// <summary>The extensions Intfic opens as stories.</summary>
    public static readonly string[] StoryExtensions =
        ["z1", "z2", "z3", "z4", "z5", "z6", "z7", "z8", "zblorb", "zlb", "ulx", "gblorb", "glb", "blorb", "blb", "gam", "t3", "aastory", "cax"];

    /// <summary>The interpreters' folder: beside the assembly, as the
    /// build and the package lay it out.</summary>
    public static string Folder => Path.Combine(Path.GetDirectoryName(typeof(Interpreters).Assembly.Location)!, "interpreters");

    /// <summary>Git, the Glulx interpreter: not called git.exe, which is
    /// something else.</summary>
    public const string Git = "glulx-git.exe";

    /// <summary>CalmAdventure, which compiles as well, and is a library
    /// and not a program (<see cref="CalmAdventureSession"/>).</summary>
    public const string CalmAdventure = "calmadventure.dll";

    /// <summary>CalmDialog's evaluator, which plays a game from its source.
    /// What it is given is a list of that (<see cref="DialogCompiler"/>),
    /// which only the game creator makes.</summary>
    public const string CalmDialog = "dgserve.exe";

    /// <summary>The extension of such a list.</summary>
    public const string CalmDialogRun = ".cdrun";

    /// <summary>Bocfel, which plays Z-code.</summary>
    public const string Bocfel = "bocfel.exe";

    /// <summary>Whether the debug tools can ask about a story. Of Bocfel and
    /// Git, that is once it has said so (<see cref="StoryWorld.CanDebug"/>), since
    /// the settings can name one that isn't ours.</summary>
    public static bool CanDebug(string story) => For(story) is CalmAdventure or CalmDialog or Bocfel or Git;

    /// <summary>Whether all there is to ask about is what the Information
    /// Changer shows: objects, variables, arrays, and memory.</summary>
    public static bool ChangerOnly(string story) => For(story) is Bocfel or Git;

    /// <summary>The full path of an interpreter, by its file name: where
    /// the settings say, else ours. One that is not where they say is an
    /// error, since playing on ours instead would hide it.</summary>
    public static string Locate(string name, IntficSettings settings)
    {
        if (name == CalmDialog) return Path.Combine(DialogProject.Calm.Tools, name);
        var custom = name switch
        {
            "bocfel.exe" => settings.Bocfel,
            Git => settings.Git,
            "tadsr.exe" => settings.Tadsr,
            "aavm.exe" => settings.Aavm,
            CalmAdventure => settings.CalmAdventure,
            _ => "",
        };
        if (string.IsNullOrWhiteSpace(custom)) return Path.Combine(Folder, name);
        return Find(name, custom) ?? throw new FileNotFoundException($"{name} is not at {custom}. Its path is in Settings.");
    }

    /// <summary>An interpreter at a path that is its folder or the
    /// program itself, whatever that is called; null when it is not
    /// there.</summary>
    public static string? Find(string name, string path)
    {
        if (!Path.IsPathFullyQualified(path)) return null;
        var program = Directory.Exists(path) ? Path.Combine(path, name) : path;
        return File.Exists(program) ? program : null;
    }

    /// <summary>Start a story's interpreter, from where the settings say
    /// it is.</summary>
    public static IStoryProcess Start(string story, IntficSettings settings)
    {
        var name = For(story)!;
        var path = Locate(name, settings);
        return name == CalmAdventure ? CalmAdventureSession.Play(path, story) : new StoryProcess(path, story);
    }

    public static bool IsStory(string path) =>
        StoryExtensions.Contains(Path.GetExtension(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase);

    /// <summary>The interpreter's file name for a story, or null when
    /// the story is none we play.</summary>
    public static string? For(string path)
    {
        var extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (extension is ['z', >= '1' and <= '8'] or "zblorb" or "zlb") return "bocfel.exe";
        if (extension is "ulx" or "gblorb" or "glb") return Git;
        if (extension is "gam" or "t3") return "tadsr.exe";
        if (extension is "aastory") return "aavm.exe";
        if (extension is "cax") return CalmAdventure;
        if ("." + extension == CalmDialogRun) return CalmDialog;
        if (extension is "blorb" or "blb")
        {
            return BlorbExecutable(path) switch
            {
                "ZCOD" => "bocfel.exe",
                "GLUL" => Git,
                _ => null,
            };
        }
        return null;
    }

    /// <summary>The type of a blorb's executable chunk, read from its
    /// resource index: the first entry under the "Exec" usage.</summary>
    internal static string? BlorbExecutable(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            Span<byte> header = stackalloc byte[24];
            if (file.Read(header) < 24 || Encoding.ASCII.GetString(header[..4]) != "FORM"
                || Encoding.ASCII.GetString(header[8..12]) != "IFRS" || Encoding.ASCII.GetString(header[12..16]) != "RIdx")
                return null;
            var count = BigEndian(header[20..24]);
            Span<byte> entry = stackalloc byte[12];
            for (var i = 0; i < count && i < 4096; i++)
            {
                if (file.Read(entry) < 12) return null;
                if (Encoding.ASCII.GetString(entry[..4]) != "Exec") continue;
                file.Position = BigEndian(entry[8..12]);
                Span<byte> type = stackalloc byte[4];
                return file.Read(type) == 4 ? Encoding.ASCII.GetString(type) : null;
            }
            return null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static uint BigEndian(ReadOnlySpan<byte> b) => (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
}

/// <summary>An interpreter linked against RemGlk, run as a child
/// process with no window. A thread reads its stdout and cuts it into
/// whole JSON objects, which RemGlk writes one after another; the
/// world reads them from a channel on the app thread. Writes go
/// straight to stdin: each is one small line.</summary>
internal sealed class StoryProcess : IStoryProcess
{
    private readonly Process _process;
    private readonly Channel<StoryEvent> _incoming = Channel.CreateUnbounded<StoryEvent>();
    private readonly StringBuilder _errors = new();
    private int _disposed;

    public StoryProcess(string interpreter, string story)
    {
        var start = new ProcessStartInfo(interpreter)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = Path.GetDirectoryName(story) ?? "",
        };
        start.ArgumentList.Add(story);
        _process = Process.Start(start) ?? throw new IOException("The interpreter did not start.");
        _process.ErrorDataReceived += (_, e) =>
        {
            lock (_errors)
                if (e.Data is { Length: > 0 } line && _errors.Length < 4096) _errors.AppendLine(line);
        };
        _process.BeginErrorReadLine();
        new Thread(Read) { IsBackground = true, Name = "Intfic interpreter" }.Start();
    }

    public bool TryRead(out StoryEvent? item) => _incoming.Reader.TryRead(out item);

    public void Send(string json)
    {
        try
        {
            _process.StandardInput.Write(json);
            _process.StandardInput.Write('\n');
            _process.StandardInput.Flush();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>The reader thread: the output cut into objects until
    /// the process ends, then how it ended. It owns the process's
    /// disposal, since it is the last to touch it, and it must never
    /// throw: an exception on this thread would end the shell.</summary>
    private void Read()
    {
        try
        {
            var splitter = new JsonSplitter();
            var stream = _process.StandardOutput.BaseStream;
            var buffer = new byte[16384];
            try
            {
                int count;
                while ((count = stream.Read(buffer)) > 0)
                    foreach (var json in splitter.Feed(buffer.AsSpan(0, count)))
                        _incoming.Writer.TryWrite(new StoryEvent.Output(json));
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            string? error = null;
            if (_process.WaitForExit(2000) && _process.ExitCode != 0)
            {
                lock (_errors)
                    error = _errors.Length > 0 ? _errors.ToString().Trim() : $"exit code {_process.ExitCode}";
            }
            if (Volatile.Read(ref _disposed) == 0)
                _incoming.Writer.TryWrite(new StoryEvent.Exited(error));
        }
        catch (Exception) { /* Whatever it was, the story has ended. */ }
        finally
        {
            _incoming.Writer.TryComplete();
            _process.Dispose();
        }
    }

    /// <summary>End the interpreter, and wait briefly for it to go:
    /// until it has, it holds the story file open, and the reader may
    /// be closing the story to move it. The reader thread disposes the
    /// process once its output has closed.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            _process.Kill();
            _process.WaitForExit(1000);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
    }
}

/// <summary>Cuts a byte stream of JSON objects written back to back
/// into one string per object, by counting braces outside strings.
/// State spans feeds, so an object may arrive in pieces.</summary>
internal sealed class JsonSplitter
{
    private readonly List<byte> _current = new();
    private int _depth;
    private bool _inString, _escaped;

    public List<string> Feed(ReadOnlySpan<byte> bytes)
    {
        var done = new List<string>();
        foreach (var b in bytes)
        {
            if (_depth == 0 && b != (byte)'{') continue;
            _current.Add(b);
            if (_inString)
            {
                if (_escaped) _escaped = false;
                else if (b == '\\') _escaped = true;
                else if (b == '"') _inString = false;
                continue;
            }
            if (b == '"') _inString = true;
            else if (b == '{') _depth++;
            else if (b == '}' && --_depth == 0)
            {
                done.Add(Encoding.UTF8.GetString(_current.ToArray()));
                _current.Clear();
            }
        }
        return done;
    }
}
