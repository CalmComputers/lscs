using Lightspeed.Core;
using Srui.Core;

namespace Lightspeed.PuzzleSet;

/// <summary>The puzzles in the launcher's search: a result spawns
/// Puzzle Set on its menu with that puzzle selected, where its
/// instructions are one Tab away.</summary>
public sealed class PuzzleSearchProvider : ISearchProvider
{
    /// <summary>Between programs and recents in ranking weight.</summary>
    private const int PuzzleBonus = 1_200;

    private readonly IReadOnlyList<Puzzle> _puzzles =
        PuzzleSetProgram.Catalogue.Select(make => make()).ToList();

    public IEnumerable<SearchResult> Search(string query)
    {
        if (query.Length == 0)
            yield break;
        foreach (var puzzle in _puzzles)
        {
            if (Fuzzy.FuzzyScore(query, puzzle.Name) is not { } match)
                continue;
            yield return new SearchResult(
                "puzzle:" + puzzle.Key,
                puzzle.Name, "puzzle",
                match + PuzzleBonus,
                new SearchAction.Spawn(
                    PuzzleSetProgram.ProgramName, PuzzleSetProgram.PuzzleArgument + puzzle.Key));
        }
    }
}
