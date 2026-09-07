using System.Net.Sockets;
using System.Threading.Channels;

namespace Lightspeed.Mud;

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
    private readonly TcpClient _client = new() { NoDelay = true };
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<SessionEvent> _incoming = Channel.CreateBounded<SessionEvent>(128);
    private readonly Channel<byte[]> _outgoing = Channel.CreateBounded<byte[]>(128);
    private int _disposed;
    internal Task Completion { get; }
    internal bool NoDelay => _client.NoDelay;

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
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try { await _client.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { throw new IOException("Connection timed out."); }
            await _incoming.Writer.WriteAsync(new SessionEvent.Connected(), token).ConfigureAwait(false);
            var stream = _client.GetStream();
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
            _client.Dispose();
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
            _client.Dispose(); // Wake a blocked read so the failure reaches the UI.
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        _outgoing.Writer.TryComplete();
        _client.Dispose();
        _ = Completion.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
    }
}
