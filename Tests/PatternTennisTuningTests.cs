using Lightspeed.PuzzleSet;
using Xunit;
using Xunit.Abstractions;

namespace Lightspeed.Tests;

/// <summary>
/// The tuning table: games against the real library by a player who
/// plays what the simplest pattern has next, takes a loose ball's
/// newcomers when there are some, and pivots (a jump if there is one,
/// else a swerve) after four shots of one pattern alone. It prints how
/// crowded play is and how often rallies change hands, and asserts only
/// that they do: a court a holder cannot be moved off is the failure
/// this was built against.
/// </summary>
public sealed class PatternTennisTuningTests
{
    private readonly ITestOutputHelper _output;

    public PatternTennisTuningTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData("steady")]
    [InlineData("tricky")]
    public void RalliesChangeHands(string computer)
    {
        var inPlay = new SortedDictionary<int, int>();
        int shots = 0, alone = 0, pivots = 0, jumps = 0, forgotten = 0, lives = 0;
        for (var seed = 0; seed < 30; seed++)
        {
            var game = new PatternTennis();
            game.Difficulty.Text = "3";
            game.Computer.Text = computer;
            game.Start(new Streams("tuning " + seed));
            var choose = new Streams("player " + seed).Get("player");
            var lone = 0;
            for (var turn = 0; turn < 60 && !game.Finished; turn++)
            {
                var court = game.CourtForTests;
                var live = court.InPlay();
                var next = court.Predictions(live);
                if (next.Count == 0)
                    break;
                shots++;
                inPlay[Math.Min(live.Count, 10)] = inPlay.GetValueOrDefault(Math.Min(live.Count, 10)) + 1;
                lone = live.Count == 1 ? lone + 1 : 0;
                if (live.Count == 1)
                    alone++;
                int move;
                if (lone >= 4 && Pivot(court, next, choose) is { } pivot)
                {
                    (move, lone) = (pivot.Number, 0);
                    pivots++;
                    if (pivot.Jump)
                        jumps++;
                }
                else
                {
                    var newcomers = next.Where(n => n.Value.All(l => l.Joined)).Select(n => n.Key).ToList();
                    move = newcomers.Count > 0
                        ? newcomers[choose.Next(newcomers.Count)]
                        : next.OrderBy(n => n.Value.Min(l => l.Pattern.Cost)).First().Key;
                }
                var said = game.Apply(move.ToString()).Lines;
                forgotten += said.Count(l => l.StartsWith("Forgotten", StringComparison.Ordinal));
                lives += said.Count(l => l.Contains("New rally") || l.StartsWith("Game over", StringComparison.Ordinal));
            }
        }
        _output.WriteLine($"{computer}: {shots} shots, {alone} with one pattern in play, {pivots} pivots "
            + $"({jumps} jumps), {forgotten} forgettings, {lives} lives lost or rallies served");
        _output.WriteLine("Patterns in play (10 is 10 or more): "
            + string.Join(", ", inPlay.Select(n => $"{n.Key} on {n.Value} shots")));
        Assert.True(forgotten > shots / 20, "rallies should change hands");
    }

    private static (int Number, bool Jump)? Pivot(Court court, SortedDictionary<int, List<Court.Live>> next, Rng choose)
    {
        // A jump is a number of a pattern in play, so only those are asked.
        var jumps = court.InPlay().SelectMany(l => l.Pattern.Terms).Distinct().Order()
            .Where(n => !next.ContainsKey(n) && court.IsJump(n)).ToList();
        if (jumps.Count > 0)
            return (jumps[choose.Next(jumps.Count)], true);
        var swerves = court.Swerves().Keys.Where(n => !next.ContainsKey(n)).ToList();
        return swerves.Count > 0 ? (swerves[choose.Next(swerves.Count)], false) : null;
    }
}
