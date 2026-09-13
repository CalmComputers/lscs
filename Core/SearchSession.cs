using System.Threading.Channels;

namespace Lightspeed.Core;

/// <summary>A synchronous result source: runs on the app thread per
/// query, so it must be cheap. Providers pre-score their results
/// (<see cref="SearchScoring"/>); the session only merges and sorts.
/// The query is never blank: a blank box searches nothing (see
/// <see cref="SearchSession.SetQuery"/>).</summary>
public interface ISearchProvider
{
    IEnumerable<SearchResult> Search(string query);
}

/// <summary>An asynchronous result source (the filesystem). Called on
/// a worker thread; yields batches, checks the token between them, and
/// caps its own output.</summary>
public interface IStreamingSearchProvider
{
    IEnumerable<IReadOnlyList<SearchResult>> Search(string query, CancellationToken cancellation);
}

/// <summary>
/// One live search: a query, an ordered provider list, and the merged
/// result pool. Sync providers fill the pool inside
/// <see cref="SetQuery"/>; streaming providers run on worker threads
/// and their batches arrive through <see cref="Poll"/>. Results are
/// deduplicated by key - the first provider to claim a key wins, so
/// provider order is precedence - and sorted by score. Stale batches
/// from a superseded query are dropped by generation stamp. Everything
/// public here runs on the app thread.
/// </summary>
public sealed class SearchSession : IDisposable
{
    private readonly IReadOnlyList<ISearchProvider> _providers;
    private readonly IReadOnlyList<IStreamingSearchProvider> _streaming;

    private readonly List<SearchResult> _results = new();
    private readonly HashSet<string> _keys = new(SearchKeys.Comparer);
    private readonly Channel<Message> _incoming = Channel.CreateUnbounded<Message>();
    private long _generation;
    private int _pendingStreams;
    private CancellationTokenSource? _cancellation;

    /// <summary>Cancelled sources whose streams are still winding
    /// down, by generation, with the count of finish messages still
    /// owed. See <see cref="RetireCancellation"/>.</summary>
    private readonly Dictionary<long, (CancellationTokenSource Source, int Remaining)> _retired =
        new();

    private readonly record struct Message(
        long Generation, IReadOnlyList<SearchResult>? Batch, string? Error);

    /// <summary>A streaming provider failed; the message says how. The
    /// search itself carries on with whatever else arrives.</summary>
    public event Action<string>? Warning;

    public SearchSession(
        IReadOnlyList<ISearchProvider> providers,
        IReadOnlyList<IStreamingSearchProvider>? streaming = null)
    {
        _providers = providers;
        _streaming = streaming ?? Array.Empty<IStreamingSearchProvider>();
    }

    public string Query { get; private set; } = "";

    /// <summary>Best first; stable across polls for unchanged scores.</summary>
    public IReadOnlyList<SearchResult> Results => _results;

    /// <summary>Whether streaming providers are still working on the
    /// current query.</summary>
    public bool Searching => _pendingStreams > 0;

    /// <summary>Starts a new search: cancels in-flight streams, gathers
    /// every sync provider, and kicks off the streaming ones. A blank
    /// query (nothing, or only whitespace) asks nobody: the pool is
    /// empty, nothing streams, and there is nothing to arrow through
    /// until something is typed.</summary>
    public void SetQuery(string query)
    {
        Query = query;
        RetireCancellation();
        ++_generation;
        _results.Clear();
        _keys.Clear();
        _pendingStreams = 0;
        if (string.IsNullOrWhiteSpace(query))
            return;

        _cancellation = new CancellationTokenSource();
        foreach (var provider in _providers)
            Add(provider.Search(query));
        Sort();

        _pendingStreams = _streaming.Count;
        foreach (var provider in _streaming)
            StartStream(provider, query, _generation, _cancellation.Token);
    }

    /// <summary>Cancel the current streams' source and park it for
    /// disposal: the workers still hold its token, and disposing under
    /// them turns clean cancellation into ObjectDisposedException.
    /// Each superseded generation's source is disposed once its last
    /// stream posts its finish message.</summary>
    private void RetireCancellation()
    {
        if (_cancellation is not { } retiring)
            return;
        retiring.Cancel();
        // _pendingStreams is exactly the finish messages still owed to
        // this generation; a fully finished one can be disposed now.
        if (_pendingStreams > 0)
            _retired[_generation] = (retiring, _pendingStreams);
        else
            retiring.Dispose();
        _cancellation = null;
    }

    private void OnStreamFinished(long generation)
    {
        if (!_retired.TryGetValue(generation, out var entry))
            return;
        if (entry.Remaining > 1)
        {
            _retired[generation] = (entry.Source, entry.Remaining - 1);
            return;
        }
        _retired.Remove(generation);
        entry.Source.Dispose();
    }

    /// <summary>Drains arrived batches into the pool. True when the
    /// results (or <see cref="Searching"/>) changed - the caller's
    /// signal to refresh what the user sees. Call it from a ticker
    /// while <see cref="Searching"/>.</summary>
    public bool Poll()
    {
        var changed = false;
        while (_incoming.Reader.TryRead(out var message))
        {
            if (message.Generation != _generation)
            {
                // A superseded stream ended (with or without an
                // error): release its generation's cancellation source.
                if (message.Batch is null)
                    OnStreamFinished(message.Generation);
                continue;
            }
            if (message.Error is { } error)
                Warning?.Invoke(error);
            if (message.Batch is { } batch)
            {
                if (Add(batch))
                {
                    Sort();
                    changed = true;
                }
            }
            else
            {
                _pendingStreams--;
                changed = true;
            }
        }
        return changed;
    }

    public void Dispose()
    {
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = null;
        foreach (var entry in _retired.Values)
            entry.Source.Dispose();
        _retired.Clear();
    }

    private void StartStream(
        IStreamingSearchProvider provider, string query, long generation, CancellationToken token)
    {
        // The worker holds the writer, not the session: a session
        // reaches its owner's app through Warning, and a pool thread
        // can keep its last work item referenced until it runs the
        // next one - so a worker that captured `this` would keep a
        // closed instance alive for an unbounded while.
        var writer = _incoming.Writer;
        Task.Run(() =>
        {
            string? error = null;
            try
            {
                foreach (var batch in provider.Search(query, token))
                {
                    if (token.IsCancellationRequested)
                        break;
                    if (batch.Count > 0)
                        writer.TryWrite(new Message(generation, batch, null));
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                error = $"Search source failed: {e.Message}";
            }
            writer.TryWrite(new Message(generation, null, error));
        }, CancellationToken.None);
    }

    private bool Add(IEnumerable<SearchResult> results)
    {
        var added = false;
        foreach (var result in results)
            if (_keys.Add(result.Key))
            {
                _results.Add(result);
                added = true;
            }
        return added;
    }

    /// <summary>Best score first; ties by title, case-insensitively
    /// (a capital is not a rank), then by key, so the order is total
    /// and the list that shows it never has to re-sort.</summary>
    private void Sort() => _results.Sort(static (a, b) =>
    {
        var byScore = b.Score.CompareTo(a.Score);
        if (byScore != 0)
            return byScore;
        var byTitle = string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
        return byTitle != 0 ? byTitle : string.CompareOrdinal(a.Key, b.Key);
    });
}
