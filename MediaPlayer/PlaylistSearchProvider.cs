using Srui.Core;
using Lightspeed.Core;

namespace Lightspeed.MediaPlayer;

/// <summary>Saved playlists in the launcher's search: results that
/// spawn the player with the playlist name. The shared settings
/// document is live, so a playlist saved a moment ago is findable at
/// once.</summary>
public sealed class PlaylistSearchProvider : ISearchProvider
{
    /// <summary>Between programs and recents in ranking weight.</summary>
    private const int PlaylistBonus = 1_200;

    private readonly SettingsService _settings;

    public PlaylistSearchProvider(SettingsService settings) => _settings = settings;

    public IEnumerable<SearchResult> Search(string query)
    {
        if (query.Length == 0)
            yield break;
        var settings = _settings.Get(
            MediaPlayerProgram.SettingsDocument,
            MediaPlayerJsonContext.Default.MediaPlayerSettings);
        foreach (var name in settings.SavedPlaylists.Keys)
        {
            if (Fuzzy.FuzzyScore(query, name) is not { } match)
                continue;
            yield return new SearchResult(
                "playlist:" + name.ToLowerInvariant(),
                name, "playlist",
                match + PlaylistBonus,
                new SearchAction.Spawn(MediaPlayerProgram.ProgramName, name));
        }
    }
}
