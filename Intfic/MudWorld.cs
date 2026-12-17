namespace Lightspeed.Intfic;

/// <summary>A MUD over Telnet: the connection, its login commands,
/// remote echo as a password field, and reconnection when it drops.
/// <see cref="File"/> is read at each connect, so an edit applies from
/// the next one.</summary>
internal sealed class MudWorld(IWorldHost host, WorldFile file, Func<string, int, IMudSession> connect) : IWorld
{
    private IMudSession? _session;
    private Telnet? _telnet;
    private bool _connected;
    private ulong _lastData;
    // Automatic reconnection: when the next attempt is due, how long
    // the wait before it was, and whether the session in hand is such
    // an attempt, which says nothing until it lands.
    private ulong? _retryAt;
    private ulong _retryDelay;
    private bool _retrying;
    internal const ulong FirstRetryMs = 3000, LongestRetryMs = 60000;

    public WorldFile File { get; set; } = file;

    public bool Connected => _connected;

    /// <summary>A connection in hand or a reconnection waiting: what
    /// Disconnect has to end.</summary>
    public bool Active => _session is not null || _retryAt is not null;

    public bool EchoesInput => false;
    public bool Accepting => _connected;

    /// <summary>Connect, dropping any connection in hand. A retry is
    /// an automatic reconnection's attempt: it keeps the wait it has
    /// reached and is not announced.</summary>
    public void Connect(bool retry = false)
    {
        Disconnect(false);
        _retrying = retry;
        if (!retry) _retryDelay = 0;
        // The server taking echo means a password prompt: the input
        // becomes a password field for the duration.
        _telnet = new Telnet(Send, host.Line, remoteEcho => host.Input(remoteEcho ? InputMode.Password : InputMode.Line));
        _session = connect(File.Host, File.Port);
        if (!retry) host.Notice("Connecting...");
    }

    public void Disconnect(bool announce)
    {
        _session?.Dispose();
        _session = null;
        _telnet?.Finish();
        _telnet = null;
        _connected = false;
        _retryAt = null;
        _retrying = false;
        host.Input(InputMode.Line);
        if (announce) host.Notice("Disconnected.");
    }

    /// <summary>Turning reconnection off calls off one that is waiting.</summary>
    public void CancelRetry()
    {
        _retryAt = null;
        _retrying = false;
    }

    private void Send(byte[] bytes)
    {
        if (_session is null || !_session.Send(bytes))
            throw new IOException("Couldn't send: connection closed or send queue full.");
    }

    public void Submit(string text)
    {
        try { Send(Telnet.EncodeLine(text)); }
        catch (IOException e) { Disconnect(false); host.Notice(e.Message); }
    }

    /// <summary>A MUD reads lines; a key alone has nowhere to go.</summary>
    public void Key(string key) { }

    public void Tick()
    {
        try
        {
            // A busy world must still yield to input and the other apps.
            for (var n = 0; n < 32 && _session is not null && _session.TryRead(out var item); n++)
            {
                switch (item)
                {
                    case SessionEvent.Connected:
                        _connected = true;
                        _retrying = false;
                        _retryDelay = 0;
                        host.Notice("Connected.");
                        // Never echoed or kept: a login line holds a password.
                        foreach (var command in (File.Login ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                            Send(Telnet.EncodeLine(command));
                        break;
                    case SessionEvent.Data data:
                        _lastData = host.Now;
                        _telnet!.Feed(data.Bytes);
                        break;
                    case SessionEvent.Ended end:
                        // A connection that was up, or an attempt to get it
                        // back, is tried again. A first connect that fails
                        // is not: a wrong address would be retried for ever.
                        var (lost, retrying) = (_connected, _retrying);
                        Disconnect(false);
                        if (File.Reconnect && (lost || retrying))
                        {
                            // Said once, when it drops; the attempts are
                            // silent until one lands with "Connected."
                            if (lost) host.Notice(end.Error is null ? "Disconnected. Reconnecting." : $"Connection lost: {end.Error}. Reconnecting.");
                            _retryDelay = _retryDelay == 0 ? FirstRetryMs : Math.Min(_retryDelay * 2, LongestRetryMs);
                            _retryAt = host.Now + _retryDelay;
                            _retrying = true;
                        }
                        else host.Notice(end.Error is null ? "Disconnected." : $"Connection failed: {end.Error}");
                        break;
                }
            }
            if (host.Now - _lastData >= 60) _telnet?.Flush();
            if (_retryAt is { } due && host.Now >= due) Connect(retry: true);
        }
        catch (IOException e) { Disconnect(false); host.Notice(e.Message); }
    }

    public void Dispose() => _session?.Dispose();
}
