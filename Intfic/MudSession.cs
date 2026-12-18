using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace Lightspeed.Intfic;

internal abstract record SessionEvent
{
    public sealed record Connected : SessionEvent;
    public sealed record Data(byte[] Bytes) : SessionEvent;
    public sealed record Ended(string? Error) : SessionEvent;
}

internal interface IMudSession : IDisposable
{
    bool TryRead(out SessionEvent? item);
    bool Send(byte[] bytes);
}

/// <summary>The worker owns only transport state, never an app or widget.
/// Bounded channels limit queued output and keep writes ordered. Disposal
/// interrupts DNS/connect/read/write without blocking the UI thread.</summary>
internal sealed class MudSession : IMudSession
{
    /// <summary>How long each address gets a head start over the next (RFC
    /// 8305, Happy Eyeballs). A sequential loop stalls on a dead address: on
    /// Windows a refused loopback connect takes two seconds to report, so a
    /// host resolving to ::1 and 127.0.0.1 with an IPv4-only server waited
    /// that long on every connect.</summary>
    internal static readonly TimeSpan AttemptStagger = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<SessionEvent> _incoming = Channel.CreateBounded<SessionEvent>(128);
    private readonly Channel<byte[]> _outgoing = Channel.CreateBounded<byte[]>(128);
    private volatile Socket? _socket;
    private int _disposed;
    internal Task Completion { get; }
    internal bool NoDelay => _socket?.NoDelay ?? false;

    public MudSession(string host, int port) => Completion = Run(host, port);
    public bool TryRead(out SessionEvent? item) => _incoming.Reader.TryRead(out item);
    public bool Send(byte[] bytes) => _outgoing.Writer.TryWrite(bytes);

    private async Task Run(string host, int port)
    {
        string? error = null;
        Task? writer = null;
        var token = _stop.Token;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(ConnectTimeout);
            try { _socket = await ConnectAsync(host, port, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { throw new IOException("Connection timed out."); }
            if (token.IsCancellationRequested) throw new OperationCanceledException(token);
            await _incoming.Writer.WriteAsync(new SessionEvent.Connected(), token).ConfigureAwait(false);
            var stream = new NetworkStream(_socket, ownsSocket: false);
            writer = Write(stream, token);
            var buffer = new byte[8192];
            while (true)
            {
                var count = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (count == 0) break;
                await _incoming.Writer.WriteAsync(new SessionEvent.Data(buffer[..count]), token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        { if (!token.IsCancellationRequested) error = e.Message; }
        finally
        {
            _outgoing.Writer.TryComplete();
            _socket?.Dispose();
            if (writer is not null)
            {
                try { await writer.ConfigureAwait(false); }
                catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                { if (!token.IsCancellationRequested) error ??= e.Message; }
            }
            if (!token.IsCancellationRequested)
            {
                try { await _incoming.Writer.WriteAsync(new SessionEvent.Ended(error), token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
            _incoming.Writer.TryComplete();
        }
    }

    private async Task Write(NetworkStream stream, CancellationToken token)
    {
        try
        {
            await foreach (var bytes in _outgoing.Reader.ReadAllAsync(token).ConfigureAwait(false))
                await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        }
        catch
        {
            _socket?.Dispose(); // Wake a blocked read so the failure reaches the UI.
            throw;
        }
    }

    /// <summary>Resolves the host and tries every address, each started one
    /// stagger after the last unless an earlier attempt has already failed.
    /// The first to connect wins and the rest are abandoned; if all fail,
    /// the first failure is the error.</summary>
    internal static async Task<Socket> ConnectAsync(string host, int port, CancellationToken token)
    {
        var addresses = IPAddress.TryParse(host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false);
        if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
        return await Race(addresses, (address, t) => Attempt(address, port, t), token).ConfigureAwait(false);
    }

    /// <summary>The race itself, with how an address is attempted passed
    /// in, so a test can hold one attempt open for ever.</summary>
    internal static async Task<Socket> Race(IReadOnlyList<IPAddress> addresses,
        Func<IPAddress, CancellationToken, Task<Socket>> attempt, CancellationToken token)
    {
        using var losers = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pending = new List<Task<Socket>>();
        Exception? firstFailure = null;
        for (var i = 0; i < addresses.Count; i++)
        {
            pending.Add(attempt(addresses[i], losers.Token));
            if (i == addresses.Count - 1) break;
            // A failure ends the stagger early, so a quick refusal moves straight on.
            var stagger = Task.Delay(AttemptStagger, losers.Token);
            var first = await Task.WhenAny(pending.Append(stagger)).ConfigureAwait(false);
            if (first == stagger) continue;
            var finished = (Task<Socket>)first;
            if (finished.IsCompletedSuccessfully) break;
            pending.Remove(finished);
            firstFailure ??= finished.Exception?.InnerException ?? finished.Exception;
        }
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(done);
            try
            {
                var socket = await done.ConfigureAwait(false);
                losers.Cancel();
                foreach (var other in pending)
                    _ = other.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; });
                return socket;
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                firstFailure ??= e;
            }
        }
        token.ThrowIfCancellationRequested();
        throw firstFailure!;
    }

    private static async Task<Socket> Attempt(IPAddress address, int port, CancellationToken token)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), token).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        _outgoing.Writer.TryComplete();
        _socket?.Dispose();
        _ = Completion.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
    }
}
