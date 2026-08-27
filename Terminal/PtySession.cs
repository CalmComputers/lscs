using System.Collections.Concurrent;
using System.Text;

namespace Lightspeed.Terminal;

/// <summary>A shell behind a Windows pseudo-console. The
/// child sees a real console, so anything that checks for a TTY behaves
/// - Python prompts, git and ssh ask for passwords, Ctrl+C interrupts
/// the running command rather than killing the shell. What comes back is
/// a VT stream, which the program feeds to an XTerm.NET screen buffer.
/// The pseudo-console dies with our process (the OS closes its handle),
/// so a crash leaves no orphan and no job object is needed.</summary>
public sealed class PtySession : IProcessSession
{
    private readonly PseudoConsole _pty;
    private readonly ConcurrentQueue<string> _chunks = new();
    private volatile bool _disposed;

    public PtySession(string shell, string workingDirectory, int cols, int rows)
    {
        var cwd = Directory.Exists(workingDirectory)
            ? workingDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _pty = new PseudoConsole($"\"{shell}\"", cwd, cols, rows);
        new Thread(Pump) { IsBackground = true, Name = "Terminal pty reader" }.Start();
    }

    private void Pump()
    {
        // A decoder, not a StreamReader, so a UTF-8 sequence split across
        // reads survives; the console emits UTF-8.
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[4096];
        var chars = new char[8192];
        try
        {
            while (true)
            {
                var read = _pty.Output.Read(bytes, 0, bytes.Length);
                if (read <= 0)
                    return;
                var count = decoder.GetChars(bytes, 0, read, chars, 0);
                if (count > 0)
                    _chunks.Enqueue(new string(chars, 0, count));
            }
        }
        catch (Exception)
        {
            // The stream closed under the reader; exit is reported
            // through HasExited.
        }
    }

    public void Write(string text)
    {
        if (_disposed)
            return;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            _pty.Input.Write(bytes, 0, bytes.Length);
            _pty.Input.Flush();
        }
        catch (Exception)
        {
        }
    }

    public bool TryRead(out string chunk) => _chunks.TryDequeue(out chunk!);

    public bool HasExited => _pty.HasExited;

    public int ExitCode => _pty.ExitCode;

    public void Kill()
    {
        try
        {
            _pty.Kill();
        }
        catch (Exception)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _pty.Dispose();
        }
        catch (Exception)
        {
        }
    }
}
