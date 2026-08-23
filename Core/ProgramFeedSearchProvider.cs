using Srui.Core;

namespace Lightspeed.Core;

/// <summary>
/// Streams what the server publishes and the user does not have into
/// the launcher's search: "Wick 1.2.3, not installed", "Wick 1.2.3,
/// update from 1.0.0". Activating one installs it where the user
/// stands. A program that is installed and current is already a
/// launchable result, so it is not listed twice, and a version older
/// than the installed one is not offered. Nothing leaves the machine
/// without an API key. The listing is fetched once and kept for
/// <see cref="ListingLifetime"/>; each query filters it, so typing
/// costs no requests. A listing that could not be fetched is said
/// once - the session speaks the reason - then retried after
/// <see cref="RetryDelay"/> without a word, so an unreachable server
/// does not speak on every keystroke. No rank bonus: a download sits
/// below local things of equal match quality.
/// </summary>
public sealed class ProgramFeedSearchProvider : IStreamingSearchProvider
{
    public static readonly TimeSpan ListingLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    private readonly IProgramFeed _feed;
    private readonly ProgramReport _programs;
    private readonly Func<bool> _enabled;
    private readonly Func<long> _clock;
    private readonly object _lock = new();
    private IReadOnlyList<FeedProgram>? _listing;
    private long _fetchedAt;
    private long? _failedAt;

    /// <param name="enabled">Whether an API key is set; asked per query,
    /// so a key pasted in Settings takes effect on the next
    /// keystroke.</param>
    /// <param name="clock">Milliseconds, for the lifetimes; tests
    /// supply one they can move.</param>
    public ProgramFeedSearchProvider(
        IProgramFeed feed, ProgramReport programs, Func<bool> enabled, Func<long>? clock = null)
    {
        _feed = feed;
        _programs = programs;
        _enabled = enabled;
        _clock = clock ?? (() => Environment.TickCount64);
    }

    public IEnumerable<IReadOnlyList<SearchResult>> Search(
        string query, CancellationToken cancellation)
    {
        var trimmed = query.Trim();
        if (trimmed.Length == 0 || !_enabled())
            yield break;
        if (Listing(cancellation) is not { } listing)
            yield break;
        yield return listing
            .Select(program => Result(trimmed, program))
            .OfType<SearchResult>()
            .ToList();
    }

    /// <summary>The cached listing, fetched when stale. Throws the
    /// feed's reason the first time a fetch fails; null, silently,
    /// until the retry delay has passed.</summary>
    private IReadOnlyList<FeedProgram>? Listing(CancellationToken cancellation)
    {
        lock (_lock)
        {
            var now = _clock();
            if (_listing is not null && now - _fetchedAt < ListingLifetime.TotalMilliseconds)
                return _listing;
            if (_failedAt is { } failed && now - failed < RetryDelay.TotalMilliseconds)
                return _listing;
            try
            {
                _listing = _feed.ProgramsAsync(cancellation).GetAwaiter().GetResult();
                _fetchedAt = now;
                _failedAt = null;
                return _listing;
            }
            catch (ProgramFeedException)
            {
                _failedAt = now;
                throw;
            }
        }
    }

    private SearchResult? Result(string query, FeedProgram program)
    {
        var have = ProgramInstaller.InstalledVersion(_programs, program.Key);
        if (have is not null && ProgramInstaller.CompareVersions(program.Version, have) <= 0)
            return null;
        var score = Fuzzy.FuzzyScore(query, program.Name)
            ?? Fuzzy.FuzzyScore(query, program.Key);
        if (score is null)
            return null;
        return new SearchResult(
            "feed:" + program.Key,
            $"{program.Name} {program.Version}",
            ProgramInstaller.Standing(_programs, program.Key, program.Version),
            score.Value,
            new SearchAction.Install(program));
    }
}
