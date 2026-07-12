using Lightspeed.Core;

namespace Lightspeed.Files;

/// <summary>The index-backed streaming search source: scan the name
/// index on the worker, rank the raw hits (match quality plus a
/// shallow-path preference), and hand the session one trimmed batch.
/// Queries under two characters return nothing — one letter matches
/// half the disk.</summary>
public sealed class FilesystemSearchProvider : IStreamingSearchProvider
{
    public const int MinQueryLength = 2;
    public const int ScanCap = 5_000;
    public const int ResultCap = 200;

    private readonly FileIndexService _index;
    private readonly string? _underDirectory;

    /// <summary>Unscoped, the whole index; with
    /// <paramref name="underDirectory"/>, only that folder's subtree —
    /// the in-folder search overlay's form.</summary>
    public FilesystemSearchProvider(FileIndexService index, string? underDirectory = null)
    {
        _index = index;
        _underDirectory = underDirectory;
    }

    public IEnumerable<IReadOnlyList<SearchResult>> Search(
        string query, CancellationToken cancellation)
    {
        if (query.Length < MinQueryLength || !_index.IsReady)
            yield break;

        var hits = _index.Search(query, ScanCap, cancellation, _underDirectory);
        var results = new List<SearchResult>(hits.Count);
        foreach (var hit in hits)
        {
            if (SearchScoring.MatchScore(query, hit.Name) is not { } match)
                continue;
            results.Add(new SearchResult(
                SearchKeys.ForPath(hit.Path), hit.Name,
                hit.IsDirectory ? "folder" : "file",
                match + DepthBonus(hit.Path),
                new SearchAction.OpenPath(hit.Path)));
        }
        results.Sort(static (a, b) => b.Score.CompareTo(a.Score));
        if (results.Count > ResultCap)
            results.RemoveRange(ResultCap, results.Count - ResultCap);
        if (results.Count > 0)
            yield return results;
    }

    /// <summary>Shallower paths read as more intentional; the bonus is
    /// small enough to only reorder equals.</summary>
    private static int DepthBonus(string path)
    {
        var depth = path.Count(c => c is '\\' or '/');
        return Math.Max(0, 60 - 6 * depth);
    }
}
