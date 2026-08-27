namespace Lightspeed.Terminal;

/// <summary>A running shell, read on the app thread. Output arrives as
/// chunks in whatever pieces the transport delivered; the program feeds
/// them to a screen buffer. The one interface the program has with a
/// process, so a test fakes it with plain VT strings and the transport
/// can be swapped - a pseudo-console today (<see cref="PtySession"/>).</summary>
public interface IProcessSession : IDisposable
{
    /// <summary>Send text to the process's input, as typed - a line with
    /// a carriage return to run it, a raw byte such as 0x03 for Ctrl+C.</summary>
    void Write(string text);

    /// <summary>Take the next chunk of output, if any.</summary>
    bool TryRead(out string chunk);

    bool HasExited { get; }

    /// <summary>The exit code once <see cref="HasExited"/>.</summary>
    int ExitCode { get; }

    /// <summary>End the process and everything it started.</summary>
    void Kill();
}

/// <summary>Starts sessions. The program asks for one per shell it runs;
/// tests hand in a fake. <paramref name="cols"/> and <paramref name="rows"/>
/// are the pseudo-console's size, which the screen buffer must match.</summary>
public interface IProcessLauncher
{
    IProcessSession Start(string shell, string workingDirectory, int cols, int rows);
}

public sealed class PtyLauncher : IProcessLauncher
{
    public IProcessSession Start(string shell, string workingDirectory, int cols, int rows) =>
        new PtySession(shell, workingDirectory, cols, rows);
}
