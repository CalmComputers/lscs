using Srui.Core;
using Lightspeed.Core;

namespace Lightspeed.Wikipedia;

/// <summary>Streams Wikipedia and Wiktionary title matches into the
/// launcher's search. Short queries are ignored, and a debounce pause
/// runs first so a query superseded mid-word cancels before any
/// request leaves the machine. Results carry no rank bonus: web
/// matches sit below local files and programs of equal match
/// quality.</summary>
public sealed class WikiSearchProvider : IStreamingSearchProvider
{
    private const int MinQueryLength = 3;

    private readonly IWikiApi _api;
    private readonly int _debounceMs;

    public WikiSearchProvider(IWikiApi api, int debounceMs = 600)
    {
        _api = api;
        _debounceMs = debounceMs;
    }

    public IEnumerable<IReadOnlyList<SearchResult>> Search(
        string query, CancellationToken cancellation)
    {
        var trimmed = query.Trim();
        if (trimmed.Length < MinQueryLength)
            yield break;
        // WaitOne returns true when the token fires: superseded.
        if (_debounceMs > 0 && cancellation.WaitHandle.WaitOne(_debounceMs))
            yield break;

        foreach (var site in new[] { WikiSite.Wikipedia, WikiSite.Wiktionary })
        {
            var hits = _api.SearchAsync(site, trimmed, cancellation)
                .GetAwaiter().GetResult();
            yield return hits
                .Select(hit => new SearchResult(
                    Key(site, hit.Title), hit.Title, site.Category(),
                    Fuzzy.FuzzyScore(trimmed, hit.Title) ?? 0,
                    new SearchAction.Spawn(
                        WikipediaProgram.ProgramName, new WikiPageRef(site, hit.Title).Format())))
                .ToList();
        }
    }

    private static string Key(WikiSite site, string title) =>
        $"wiki:{site.Host()}:{title.ToLowerInvariant()}";
}
