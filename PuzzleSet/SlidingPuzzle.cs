using Srui;

namespace Lightspeed.PuzzleSet;

/// <summary>
/// The sliding puzzle: numbered tiles in a square frame with one hole,
/// to be put back in reading order by sliding tiles into the hole.
/// Half of all arrangements cannot be solved, so the board is drawn
/// as a uniform random permutation and fixed by parity (<see cref="IsSolvable"/>),
/// which leaves it uniform over the solvable half. The result says how
/// far from home the tiles were, a lower bound on the shortest
/// solution that costs nothing at any size, and on a 3 by 3 the exact
/// shortest, which is a search over every board there is.
/// </summary>
public sealed class SlidingPuzzle : Puzzle
{
    /// <summary>The move budget as a multiple of the lower bound, when
    /// moves are limited. A player solving by the usual method takes
    /// two to four times the shortest solution; to be tuned by play.</summary>
    internal const int BudgetPerBound = 3;

    public override string Key => "sliding-puzzle";

    public override string Name => "Sliding Puzzle";

    public override string Instructions =>
        "Numbered tiles sit in a square frame with one hole. Slide tiles into the hole until "
        + "they read 1 upward, row by row, with the hole at the bottom right. Arrows move around "
        + "the board, Space slides the tile you are on, Shift with an arrow pushes it that way, "
        + "Enter says where things stand, and F1 lists the other keys. Fewer moves is better.";

    public WholeNumberSetting Size { get; } = new("size", "Size", 4, 3, 8);

    public ToggleSetting LimitedMoves { get; } = new("limited", "Limited moves")
    {
        Description = "A number of moves to solve it in, from how far the tiles are from home.",
    };

    public override IEnumerable<PuzzleSetting> Settings() =>
        new PuzzleSetting[] { Size, LimitedMoves }.Concat(base.Settings());

    private int _size;
    private int[] _tiles = Array.Empty<int>();
    private int[] _start = Array.Empty<int>();
    private int _hole;
    private int _moves;
    private int _budget;
    private int _bound;

    /// <summary>The board's side.</summary>
    public int Side => _size;

    /// <summary>The tile at a cell, 0 for the hole.</summary>
    public int TileAt(int row, int column) => _tiles[row * _size + column];

    /// <summary>Where the hole is, as a cell index in reading order.</summary>
    public int Hole => _hole;

    public override IReadOnlyList<string> Start(Streams streams)
    {
        _size = Size.Value;
        var rng = streams.Get("board");
        do
            _tiles = Draw(rng, _size);
        while (IsSolved(_tiles));
        _start = (int[])_tiles.Clone();
        _hole = Array.IndexOf(_tiles, 0);
        _moves = 0;
        _bound = Bound(_tiles, _size);
        // Rounded up to a ten, so the number is one to hold in mind.
        _budget = LimitedMoves.Value ? (BudgetPerBound * _bound + 9) / 10 * 10 : 0;
        return Array.Empty<string>();
    }

    /// <summary>A uniform random solvable board: a uniform random
    /// permutation, and when its parity is wrong, two tiles swapped.
    /// The swap is a bijection from the unsolvable half onto the
    /// solvable half, so the result is uniform over solvable boards.</summary>
    internal static int[] Draw(Rng rng, int size)
    {
        var cells = size * size;
        var tiles = new int[cells];
        for (var i = 0; i < cells; i++)
            tiles[i] = (i + 1) % cells;
        for (var i = cells - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (tiles[i], tiles[j]) = (tiles[j], tiles[i]);
        }
        if (!IsSolvable(tiles, size))
        {
            var a = tiles[0] == 0 ? 1 : 0;
            var b = tiles[a + 1] == 0 ? a + 2 : a + 1;
            (tiles[a], tiles[b]) = (tiles[b], tiles[a]);
        }
        return tiles;
    }

    /// <summary>Whether a board can be solved. Count the hole as a tile
    /// too, so the board is a permutation of every cell: a slide is one
    /// transposition, which flips the permutation's parity, and moves
    /// the hole one step, which flips the parity of its distance from
    /// home; so their parities agree on every board reachable from the
    /// solved one, where both are even, and Johnson and Story (1879)
    /// showed that every board on which they agree is reachable. One
    /// rule for every width, odd or even.</summary>
    internal static bool IsSolvable(int[] tiles, int size)
    {
        var cells = tiles.Length;
        // Inversions of the permutation, with the hole as the last tile.
        var inversions = 0;
        for (var i = 0; i < cells; i++)
            for (var j = i + 1; j < cells; j++)
                if (Rank(tiles[i]) > Rank(tiles[j]))
                    inversions++;
        var hole = Array.IndexOf(tiles, 0);
        var distance = (size - 1 - hole / size) + (size - 1 - hole % size);
        return inversions % 2 == distance % 2;

        int Rank(int tile) => tile == 0 ? cells : tile;
    }

    private static bool IsSolved(int[] tiles)
    {
        for (var i = 0; i < tiles.Length; i++)
            if (tiles[i] != (i + 1) % tiles.Length)
                return false;
        return true;
    }

    private int InPlace()
    {
        var count = 0;
        for (var i = 0; i < _tiles.Length - 1; i++)
            if (_tiles[i] == i + 1)
                count++;
        return count;
    }

    private string HoleName => CoordinateScheme.Alphanumeric.Name(_hole / _size, _hole % _size);

    public override string Status
    {
        get
        {
            var tiles = _tiles.Length - 1;
            var moves = _budget > 0
                ? $"{_budget - _moves} of {_budget} moves left"
                : $"{_moves} {(_moves == 1 ? "move" : "moves")}";
            return $"{moves}, {InPlace()} of {tiles} tiles in place, hole at {HoleName}.";
        }
    }

    public override MoveResult Apply(string move)
    {
        if (Finished)
            return MoveResult.Refused("This game is over.");
        if (!int.TryParse(move.Trim(), out var tile) || tile < 0 || tile >= _tiles.Length)
            return MoveResult.Refused($"Tiles go from 1 to {_tiles.Length - 1}.");
        if (tile == 0)
            return MoveResult.Refused("That is the hole.");
        var from = Array.IndexOf(_tiles, tile);
        var (row, column) = (from / _size, from % _size);
        var (holeRow, holeColumn) = (_hole / _size, _hole % _size);
        if (Math.Abs(row - holeRow) + Math.Abs(column - holeColumn) != 1)
            return MoveResult.Refused($"{tile} is not next to the hole.");

        (_tiles[from], _tiles[_hole]) = (0, tile);
        _hole = from;
        _moves++;
        // The click, pitched by the way the tile went: up is higher,
        // down lower, sideways a touch either way.
        var semitones = holeRow < row ? 5 : holeRow > row ? -5 : holeColumn < column ? -2 : 2;

        if (IsSolved(_tiles))
        {
            Finished = true;
            return MoveResult.Played(PuzzleSound.Success, 12, $"Solved in {_moves} moves.", ShortestLine());
        }
        if (_budget > 0 && _moves == _budget)
        {
            Finished = true;
            var outOfPlace = _tiles.Length - 1 - InPlace();
            return MoveResult.Played(PuzzleSound.Fail, -12,
                $"Out of moves. {outOfPlace} {(outOfPlace == 1 ? "tile was" : "tiles were")} still out of place.",
                ShortestLine());
        }
        return MoveResult.Played(PuzzleSound.Move, semitones);
    }

    /// <summary>What the shortest solution was: exact on a 3 by 3, a
    /// lower bound above that. The bound is of the board as drawn,
    /// which is what the player was up against.</summary>
    private string ShortestLine()
    {
        if (_size == 3)
        {
            var shortest = EightPuzzle.Distance(_start);
            return _moves == shortest
                ? "That is the shortest there was."
                : $"The shortest solution was {shortest} moves.";
        }
        return $"The tiles were at least {_bound} moves from home.";
    }

    /// <summary>Manhattan distance with linear conflicts: each tile's
    /// distance to its home, plus 2 for every tile that must leave a
    /// row or column it is already in to let the others past. A lower
    /// bound on the shortest solution, about 70% of it on a 4 by 4.</summary>
    internal static int Bound(int[] tiles, int size)
    {
        var total = 0;
        for (var i = 0; i < tiles.Length; i++)
        {
            if (tiles[i] == 0)
                continue;
            var home = tiles[i] - 1;
            total += Math.Abs(i / size - home / size) + Math.Abs(i % size - home % size);
        }
        // A line's conflicts: among the tiles in their home line, the
        // fewest that must step out for the rest to be in order, which
        // is the count less the longest rising run of home places.
        for (var line = 0; line < size; line++)
        {
            total += 2 * Conflicts(Line(tiles, size, line, row: true));
            total += 2 * Conflicts(Line(tiles, size, line, row: false));
        }
        return total;
    }

    /// <summary>The home places along a line of the tiles whose home is
    /// that line, in the order they sit.</summary>
    private static List<int> Line(int[] tiles, int size, int line, bool row)
    {
        var places = new List<int>();
        for (var k = 0; k < size; k++)
        {
            var tile = tiles[row ? line * size + k : k * size + line];
            if (tile == 0)
                continue;
            var home = tile - 1;
            var (homeLine, homePlace) = row ? (home / size, home % size) : (home % size, home / size);
            if (homeLine == line)
                places.Add(homePlace);
        }
        return places;
    }

    private static int Conflicts(List<int> places)
    {
        if (places.Count < 2)
            return 0;
        // Longest strictly rising subsequence, quadratic; a line is
        // at most eight long.
        var best = new int[places.Count];
        var longest = 0;
        for (var i = 0; i < places.Count; i++)
        {
            best[i] = 1;
            for (var j = 0; j < i; j++)
                if (places[j] < places[i])
                    best[i] = Math.Max(best[i], best[j] + 1);
            longest = Math.Max(longest, best[i]);
        }
        return places.Count - longest;
    }

    protected internal override bool TranscribesMoves => false;

    public override IReadOnlyList<Widget> BuildInput(
        IWidgetContainer parent, Action<string> submit, Action<PuzzleSound, double> play) =>
        new Widget[] { new SlidingBoard(parent, this, submit, play) };
}

/// <summary>The board: a grid whose cells are the puzzle's tiles, one
/// item per tile so the cursor reads the tile that arrives under it,
/// and a "hole" item. Space slides the tile under the cursor, Shift
/// with an arrow pushes it, or the hole, that way and takes the cursor
/// along, Enter is
/// the status, and Control with an arrow reads the row or column.</summary>
internal sealed class SlidingBoard : Grid<ListItem>
{
    private readonly SlidingPuzzle _puzzle;
    private readonly Action<string> _submit;
    private readonly ListItem[] _items;

    public SlidingBoard(
        IWidgetContainer parent, SlidingPuzzle puzzle, Action<string> submit,
        Action<PuzzleSound, double> play)
        : base(parent, null, puzzle.Side, puzzle.Side, activateItems: true)
    {
        _puzzle = puzzle;
        _submit = submit;
        _items = new ListItem[puzzle.Side * puzzle.Side];
        _items[0] = new ListItem("hole");
        for (var tile = 1; tile < _items.Length; tile++)
            _items[tile] = new ListItem(tile.ToString());
        BindCells((row, column) => _items[puzzle.TileAt(row, column)]);
        KeyHelp = "Space slides the tile under the cursor into the hole. Shift with an arrow pushes what "
            + "is under the cursor one step that way, a tile if the hole is on that side or the hole "
            + "itself, and the cursor goes with it. Enter says "
            + "where things stand. Control with Left or Right reads the row, Control with Up or Down "
            + "reads the column. Typing a tile's number goes to it.";
        Changed += () => play(PuzzleSound.Move, 0);
        Activated += () => submit("");
    }

    public override bool ReservesKey(KeyCombo combo) =>
        combo == KeyCombo.Plain(Key.Space)
        || ((combo.Ctrl ^ combo.Shift) && !combo.Alt
            && (combo.Key == Key.Up || combo.Key == Key.Down
                || combo.Key == Key.Left || combo.Key == Key.Right))
        || base.ReservesKey(combo);

    protected override bool OnInput(in InputEvent input)
    {
        if (input.IsChar(' '))
        {
            var tile = _puzzle.TileAt(SelectedCell.Row, SelectedCell.Column).ToString();
            ResetTypeahead();
            Post(() => _submit(tile));
            return true;
        }
        // Shift with an arrow arrives as a selection move.
        switch (input.Kind)
        {
            case InputKind.SelectLineUp: return Push(-1, 0, Boundary.Top);
            case InputKind.SelectLineDown: return Push(1, 0, Boundary.Bottom);
            case InputKind.SelectLeft: return Push(0, -1, Boundary.Left);
            case InputKind.SelectRight: return Push(0, 1, Boundary.Right);
        }
        if (input.Is(KeyCombo.WithCtrl(Key.Left)) || input.Is(KeyCombo.WithCtrl(Key.Right)))
        {
            Announce(ReadLine(SelectedCell.Row, row: true));
            return true;
        }
        if (input.Is(KeyCombo.WithCtrl(Key.Up)) || input.Is(KeyCombo.WithCtrl(Key.Down)))
        {
            Announce(ReadLine(SelectedCell.Column, row: false));
            return true;
        }
        return base.OnInput(input);
    }

    /// <summary>Push what is under the cursor one step that way, and go
    /// with it: a tile slides if the hole is on that side; the hole
    /// moves, the tile on that side sliding into its place. At the
    /// frame's edge, the edge; with no hole that way, a word.</summary>
    private bool Push(int dr, int dc, Boundary edge)
    {
        var (row, column) = (SelectedCell.Row + dr, SelectedCell.Column + dc);
        if (row < 0 || row >= Rows || column < 0 || column >= Columns)
        {
            AnnounceBoundary(edge);
            return true;
        }
        var here = _puzzle.TileAt(SelectedCell.Row, SelectedCell.Column);
        var there = _puzzle.TileAt(row, column);
        if (here != 0 && there != 0)
        {
            Announce("The hole is not that way.");
            return true;
        }
        var tile = Math.Max(here, there).ToString();
        ResetTypeahead();
        Select(row, column);
        Post(() => _submit(tile));
        return true;
    }

    private string ReadLine(int line, bool row)
    {
        var tiles = new List<string>();
        for (var k = 0; k < Rows; k++)
            tiles.Add(_items[row ? _puzzle.TileAt(line, k) : _puzzle.TileAt(k, line)].Value!);
        var name = row ? $"Row {line + 1}" : $"Column {CoordinateScheme.Alphanumeric.Name(0, line)[..^1]}";
        return $"{name}: {string.Join(", ", tiles)}.";
    }
}

/// <summary>The 3 by 3 board solved exactly: a breadth-first search
/// from the solved board over every reachable one, 181,440 of them,
/// done once and kept.</summary>
internal static class EightPuzzle
{
    private static Dictionary<ulong, int>? _distances;
    private static readonly object Lock = new();

    /// <summary>The fewest moves that solve <paramref name="tiles"/>.</summary>
    internal static int Distance(int[] tiles)
    {
        if (tiles.Length != 9)
            throw new ArgumentException("a 3 by 3 board", nameof(tiles));
        lock (Lock)
        {
            _distances ??= Search();
            return _distances[Pack(tiles)];
        }
    }

    private static ulong Pack(int[] tiles)
    {
        ulong packed = 0;
        foreach (var tile in tiles)
            packed = (packed << 4) | (uint)tile;
        return packed;
    }

    private static Dictionary<ulong, int> Search()
    {
        var solved = new[] { 1, 2, 3, 4, 5, 6, 7, 8, 0 };
        var distances = new Dictionary<ulong, int>(181_440) { [Pack(solved)] = 0 };
        var queue = new Queue<int[]>();
        queue.Enqueue(solved);
        while (queue.TryDequeue(out var board))
        {
            var distance = distances[Pack(board)];
            var hole = Array.IndexOf(board, 0);
            var (row, column) = (hole / 3, hole % 3);
            foreach (var (dr, dc) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
            {
                var (r, c) = (row + dr, column + dc);
                if (r < 0 || r > 2 || c < 0 || c > 2)
                    continue;
                var next = (int[])board.Clone();
                (next[hole], next[r * 3 + c]) = (next[r * 3 + c], 0);
                if (distances.TryAdd(Pack(next), distance + 1))
                    queue.Enqueue(next);
            }
        }
        return distances;
    }
}
