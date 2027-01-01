namespace Lightspeed.Core;

/// <summary>
/// Keeps the drives marked <see cref="RemoteDriveSettings.StayConnected"/>
/// connected (docs/architecture.md, section 5.6). rclone closes a
/// connection nobody has used for a minute, and the next listing waits
/// for a whole new login. A stat of the root every
/// <see cref="IntervalMs"/>, the first one at startup, is all it takes:
/// the connection never goes idle, one that dropped is made again before
/// the user needs it, and one that died without a word (the computer
/// slept, the network changed) is noticed here rather than under a
/// listing. Silent throughout: a server that is down is news when the
/// user goes there, and the drive's own calls say so.
/// </summary>
public sealed class DriveConnections
{
    /// <summary>Longest a connected drive may take to answer before
    /// its connection is taken for dead. Making the connection in the
    /// first place gets the drive's own timeout.</summary>
    private const int AnswerMs = 5000;

    private readonly Drives _drives;
    private readonly Action _forget;
    private readonly object _lock = new();
    private readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);

    private sealed class State
    {
        public long DueMs;
        public bool Busy;
        public bool Connected;
    }

    /// <param name="forget">Drops every idle connection the backend
    /// holds, so the next call makes its own.</param>
    internal DriveConnections(Drives drives, Action forget)
    {
        _drives = drives;
        _forget = forget;
    }

    /// <summary>Under the minute after which rclone closes an idle
    /// connection, and under what a home router forgets one in.</summary>
    public int IntervalMs { get; set; } = 25_000;

    /// <summary>Whether the drive answered the last time it was
    /// asked.</summary>
    public bool IsConnected(string name)
    {
        lock (_lock)
            return _states.TryGetValue(name, out var state) && state.Connected;
    }

    /// <summary>Start the checks that are due. The app thread's; cheap
    /// enough for every tick, and never waits.</summary>
    public void Poll()
    {
        var now = Environment.TickCount64;
        foreach (var drive in _drives.StayingConnected())
        {
            State? state;
            lock (_lock)
            {
                if (!_states.TryGetValue(drive.Name, out state))
                    _states[drive.Name] = state = new State { DueMs = now };
                if (state.Busy || now < state.DueMs)
                    continue;
                state.Busy = true;
            }
            Task.Factory.StartNew(() => Check(drive, state), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    private void Check(IDrive drive, State state)
    {
        bool connected;
        lock (_lock)
            connected = state.Connected;
        var answered = false;
        try
        {
            answered = Answers(drive, connected ? Math.Min(AnswerMs, drive.TimeoutMs) : drive.TimeoutMs);
            // It was there and now says nothing: the connection is dead
            // and the far end never said so. Left alone it would hold up
            // the next listing until the system gave up on it.
            if (!answered && connected)
            {
                _forget();
                answered = Answers(drive, drive.TimeoutMs);
            }
        }
        catch (Exception e) when (e is DriveException or IOException or OperationCanceledException)
        {
        }
        finally
        {
            lock (_lock)
            {
                state.Connected = answered;
                state.DueMs = Environment.TickCount64 + IntervalMs;
                state.Busy = false;
            }
        }
    }

    /// <summary>False when time ran out. A refusal throws.</summary>
    private static bool Answers(IDrive drive, int timeoutMs)
    {
        using var cancel = new CancellationTokenSource(timeoutMs);
        try
        {
            drive.Stat(drive.Root, cancel.Token);
            return true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return false;
        }
    }
}
