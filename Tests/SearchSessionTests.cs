using Lightspeed.Core;
using Xunit;

namespace Lightspeed.Tests;

public sealed class SearchSessionTests
{
    private sealed class ListProvider : ISearchProvider
    {
        private readonly Func<string, IEnumerable<SearchResult>> _search;

        public ListProvider(Func<string, IEnumerable<SearchResult>> search) => _search = search;

        public IEnumerable<SearchResult> Search(string query) => _search(query);
    }

    /// <summary>A streaming provider the test controls: each call waits
    /// for a release, then yields its batch.</summary>
    private sealed class GatedStreamer : IStreamingSearchProvider
    {
        private readonly SemaphoreSlim _gate = new(0);
        public Func<string, IReadOnlyList<SearchResult>> Batch { get; set; } =
            _ => Array.Empty<SearchResult>();

        public void Release() => _gate.Release();

        public IEnumerable<IReadOnlyList<SearchResult>> Search(
            string query, CancellationToken cancellation)
        {
            _gate.Wait(TimeSpan.FromSeconds(10));
            yield return Batch(query);
        }
    }

    private static SearchResult Result(string key, int score = 1) =>
        new(key, key, "test", score, null);

    private static bool PollUntil(SearchSession session, Func<bool> done)
    {
        for (var i = 0; i < 500; i++)
        {
            session.Poll();
            if (done())
                return true;
            Thread.Sleep(5);
        }
        return false;
    }

    [Fact]
    public void EarlierProvidersWinTheDedupe()
    {
        using var session = new SearchSession(new ISearchProvider[]
        {
            new ListProvider(_ => new[] { Result("k") with { Title = "first", Score = 1 } }),
            new ListProvider(_ => new[] { Result("k") with { Title = "second", Score = 999 } }),
        });
        session.SetQuery("q");

        Assert.Equal("first", Assert.Single(session.Results).Title);
    }

    [Fact]
    public void KeysDedupeCaseInsensitively()
    {
        using var session = new SearchSession(new ISearchProvider[]
        {
            new ListProvider(_ => new[] { Result(SearchKeys.ForPath(@"C:\Notes.txt")) with { Title = "first" } }),
            new ListProvider(_ => new[] { Result(SearchKeys.ForPath(@"c:\notes.txt")) with { Title = "second" } }),
        });
        session.SetQuery("q");

        Assert.Equal("first", Assert.Single(session.Results).Title);
    }

    [Fact]
    public void ResultsSortByScoreThenTitle()
    {
        using var session = new SearchSession(new ISearchProvider[]
        {
            new ListProvider(_ => new[]
            {
                Result("a", 10),
                Result("c", 30),
                Result("b", 30),
            }),
        });
        session.SetQuery("q");

        Assert.Equal(new[] { "b", "c", "a" }, session.Results.Select(r => r.Key));
    }

    [Fact]
    public void StreamedBatchesArriveThroughPoll()
    {
        var streamer = new GatedStreamer { Batch = _ => new[] { Result("late") } };
        using var session = new SearchSession(
            new ISearchProvider[] { new ListProvider(_ => new[] { Result("sync") }) },
            new IStreamingSearchProvider[] { streamer });

        session.SetQuery("q");
        Assert.True(session.Searching);
        Assert.Single(session.Results);

        streamer.Release();
        Assert.True(PollUntil(session, () => !session.Searching));
        Assert.Equal(2, session.Results.Count);
        Assert.Contains(session.Results, r => r.Key == "late");
    }

    /// <summary>Blocks on the token itself, so it wakes exactly when
    /// cancellation is signaled - and records whether the token was
    /// still safely usable at that moment.</summary>
    private sealed class TokenWatchingStreamer : IStreamingSearchProvider
    {
        public ManualResetEventSlim Started { get; } = new();
        public ManualResetEventSlim Cancelled { get; } = new();
        public Exception? TokenFault { get; private set; }

        public IEnumerable<IReadOnlyList<SearchResult>> Search(
            string query, CancellationToken cancellation)
        {
            Started.Set();
            try
            {
                if (cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(10)))
                    Cancelled.Set();
            }
            catch (Exception e)
            {
                TokenFault = e;
            }
            yield break;
        }
    }

    [Fact]
    public void ChangingTheQueryCancelsInFlightStreamsInstantly()
    {
        var streamer = new TokenWatchingStreamer();
        using var session = new SearchSession(
            Array.Empty<ISearchProvider>(),
            new IStreamingSearchProvider[] { streamer });

        session.SetQuery("aaa");
        Assert.True(streamer.Started.Wait(TimeSpan.FromSeconds(5)),
            "the stream never started");

        var clock = System.Diagnostics.Stopwatch.StartNew();
        session.SetQuery("aab");
        Assert.True(streamer.Cancelled.Wait(TimeSpan.FromSeconds(5)),
            "the superseded stream never observed the cancellation");
        // "Instantly": the worker woke on the signal, not on a timeout.
        Assert.True(clock.ElapsedMilliseconds < 2_000,
            $"cancellation took {clock.ElapsedMilliseconds} ms");
        Assert.Null(streamer.TokenFault);
    }

    [Fact]
    public void StaleGenerationsAreDropped()
    {
        var streamer = new GatedStreamer { Batch = query => new[] { Result("for " + query) } };
        using var session = new SearchSession(
            Array.Empty<ISearchProvider>(),
            new IStreamingSearchProvider[] { streamer });

        session.SetQuery("old");
        session.SetQuery("new");
        streamer.Release();
        streamer.Release();
        Assert.True(PollUntil(session, () => !session.Searching));

        Assert.Equal("for new", Assert.Single(session.Results).Key);
    }

    [Fact]
    public void StreamedDuplicatesOfSyncResultsAreDropped()
    {
        var streamer = new GatedStreamer
        {
            Batch = _ => new[] { Result("dup"), Result("fresh") },
        };
        using var session = new SearchSession(
            new ISearchProvider[] { new ListProvider(_ => new[] { Result("dup", 500) }) },
            new IStreamingSearchProvider[] { streamer });

        session.SetQuery("q");
        streamer.Release();
        Assert.True(PollUntil(session, () => !session.Searching));

        Assert.Equal(2, session.Results.Count);
        Assert.Equal(500, session.Results.First(r => r.Key == "dup").Score);
    }

    [Fact]
    public void AFailedStreamWarnsAndFinishes()
    {
        var warnings = new List<string>();
        using var session = new SearchSession(
            Array.Empty<ISearchProvider>(),
            new IStreamingSearchProvider[] { new ThrowingStreamer() });
        session.Warning += warnings.Add;

        session.SetQuery("q");
        Assert.True(PollUntil(session, () => !session.Searching));

        Assert.Contains(warnings, w => w.Contains("boom"));
        Assert.Empty(session.Results);
    }

    private sealed class ThrowingStreamer : IStreamingSearchProvider
    {
        public IEnumerable<IReadOnlyList<SearchResult>> Search(
            string query, CancellationToken cancellation) =>
            throw new InvalidOperationException("boom");
    }
}
