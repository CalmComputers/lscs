using System.Text.Json;

namespace Lightspeed.Wikipedia;

/// <summary>Which wiki a title lives on.</summary>
public enum WikiSite
{
    Wikipedia,
    Wiktionary,
}

public static class WikiSites
{
    public static string Host(this WikiSite site) => site switch
    {
        WikiSite.Wiktionary => "en.wiktionary.org",
        _ => "en.wikipedia.org",
    };

    /// <summary>The spoken search-result category.</summary>
    public static string Category(this WikiSite site) => site switch
    {
        WikiSite.Wiktionary => "Wiktionary entry",
        _ => "Wikipedia article",
    };

    public static string DisplayName(this WikiSite site) => site switch
    {
        WikiSite.Wiktionary => "Wiktionary",
        _ => "Wikipedia",
    };
}

/// <summary>One title-search hit.</summary>
public sealed record WikiHit(string Title, string Description);

/// <summary>The wiki boundary: title search and plain-text page
/// fetches. The HTTP implementation is below; tests substitute their
/// own.</summary>
public interface IWikiApi
{
    Task<IReadOnlyList<WikiHit>> SearchAsync(
        WikiSite site, string query, CancellationToken cancellation);

    /// <summary>The page's plain-text extract, or null when no page by
    /// that title exists.</summary>
    Task<string?> FetchExtractAsync(
        WikiSite site, string title, CancellationToken cancellation);
}

/// <summary>The MediaWiki API over HTTPS: opensearch for titles,
/// prop=extracts for plain-text pages. Parsed with JsonDocument - no
/// reflection, AOT-clean.
///
/// The Wikimedia APIs rate-limit aggressively, so this boundary owns
/// the etiquette: all requests serialize through one gate with a
/// minimum spacing between them, and a 429 opens a cooldown during
/// which title searches return empty instead of hammering on (a page
/// fetch - a deliberate user action - still surfaces the error).</summary>
public sealed class WikiHttpApi : IWikiApi
{
    private const int MinRequestSpacingMs = 1_000;
    private const int CooldownMs = 60_000;

    private static readonly HttpClient Client = CreateClient();
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static long _nextRequestAtMs;
    private static long _cooldownUntilMs;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        // Wikimedia asks API consumers to identify themselves.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Lightspeed/1.0 (screen-reader shell)");
        return client;
    }

    private static bool InCooldown =>
        Environment.TickCount64 < Interlocked.Read(ref _cooldownUntilMs);

    /// <summary>One paced request: waits its turn behind the gate and
    /// the spacing clock. A 429 starts the cooldown and rethrows.</summary>
    private static async Task<HttpResponseMessage> GetPacedAsync(
        string url, CancellationToken cancellation)
    {
        await Gate.WaitAsync(cancellation);
        try
        {
            var wait = Interlocked.Read(ref _nextRequestAtMs) - Environment.TickCount64;
            if (wait > 0)
                await Task.Delay((int)Math.Min(wait, MinRequestSpacingMs), cancellation);
            Interlocked.Exchange(
                ref _nextRequestAtMs, Environment.TickCount64 + MinRequestSpacingMs);
            var response = await Client.GetAsync(url, cancellation);
            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                Interlocked.Exchange(
                    ref _cooldownUntilMs, Environment.TickCount64 + CooldownMs);
            response.EnsureSuccessStatusCode();
            return response;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Answered title searches, so retyping or backspacing
    /// through a query never re-asks. Flushed wholesale at the cap -
    /// a session's worth of queries fits comfortably.</summary>
    private static readonly Dictionary<string, IReadOnlyList<WikiHit>> SearchCache =
        new(StringComparer.Ordinal);

    private const int SearchCacheCap = 500;

    public async Task<IReadOnlyList<WikiHit>> SearchAsync(
        WikiSite site, string query, CancellationToken cancellation)
    {
        var cacheKey = $"{site.Host()}:{query.ToLowerInvariant()}";
        lock (SearchCache)
        {
            if (SearchCache.TryGetValue(cacheKey, out var cached))
                return cached;
        }
        if (InCooldown)
            return Array.Empty<WikiHit>();
        var url = $"https://{site.Host()}/w/api.php?action=opensearch&format=json"
            + $"&limit=5&search={Uri.EscapeDataString(query)}";
        using var response = await GetPacedAsync(url, cancellation);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellation);

        // Opensearch: [query, [titles], [descriptions], [urls]].
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 2)
            return Array.Empty<WikiHit>();
        var titles = root[1];
        var descriptions = root.GetArrayLength() > 2 ? root[2] : default;
        var hits = new List<WikiHit>();
        for (var i = 0; i < titles.GetArrayLength(); i++)
        {
            var title = titles[i].GetString();
            if (string.IsNullOrEmpty(title))
                continue;
            var description = descriptions.ValueKind == JsonValueKind.Array
                && i < descriptions.GetArrayLength()
                    ? descriptions[i].GetString() ?? ""
                    : "";
            hits.Add(new WikiHit(title, description));
        }
        lock (SearchCache)
        {
            if (SearchCache.Count >= SearchCacheCap)
                SearchCache.Clear();
            SearchCache[cacheKey] = hits;
        }
        return hits;
    }

    public async Task<string?> FetchExtractAsync(
        WikiSite site, string title, CancellationToken cancellation)
    {
        var url = $"https://{site.Host()}/w/api.php?action=query&prop=extracts"
            + "&explaintext=1&redirects=1&format=json&formatversion=2"
            + $"&titles={Uri.EscapeDataString(title)}";
        using var response = await GetPacedAsync(url, cancellation);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellation);

        if (!doc.RootElement.TryGetProperty("query", out var query)
            || !query.TryGetProperty("pages", out var pages)
            || pages.ValueKind != JsonValueKind.Array
            || pages.GetArrayLength() == 0)
            return null;
        var page = pages[0];
        if (page.TryGetProperty("missing", out var missing)
            && missing.ValueKind is JsonValueKind.True)
            return null;
        return page.TryGetProperty("extract", out var extract)
            ? extract.GetString()
            : null;
    }
}
