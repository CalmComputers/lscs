using System.Numerics;
using Srui;

namespace Lightspeed.PuzzleSet;

/// <summary>
/// 2048: numbered tiles on a square board, all slid at once in one
/// direction; two equal tiles that meet become one of their sum, and
/// after every move a new tile lands in an empty cell, a 2 nine times
/// in ten and a 4 otherwise. The goal is a tile of the target's value;
/// the game goes on past it, and ends when no move changes the board.
/// A move is its direction ("up"), so a save reads as the game was
/// played, and the new tiles come from one stream in order, so the
/// same seed and the same moves are the same game.
/// </summary>
public sealed class TwentyFortyEight : Puzzle
{
    public override string Key => "2048";

    public override string Name => "2048";

    public override string Instructions =>
        "Numbered tiles sit on a square board. Shift with an arrow slides every tile that way as far "
        + "as it goes; two equal tiles that meet become one tile of their sum, and a new 2 or 4 lands "
        + "in an empty cell. Make a tile of the target's value; you can play on past it, until no move "
        + "is left. Arrows move around the board, Control with an arrow reads a row or column, Enter "
        + "says where things stand, and F1 lists the other keys.";

    public WholeNumberSetting Size { get; } = new("size", "Size", 4, 3, 6);

    public ChoiceSetting Target { get; } = Targets();

    private static ChoiceSetting Targets()
    {
        var setting = new ChoiceSetting("target", "Target",
            ("256", "256"), ("512", "512"), ("1024", "1024"), ("2048", "2048"),
            ("4096", "4096"), ("8192", "8192"));
        setting.Text = "2048";
        return setting;
    }

    public override IEnumerable<PuzzleSetting> Settings() =>
        new PuzzleSetting[] { Size, Target }.Concat(base.Settings());

    private int _size;
    private int _target;
    private int[] _cells = Array.Empty<int>();
    private Rng _tiles = null!;
    private int _score;
    private int _moves;
    private bool _reached;

    public int Side => _size;

    /// <summary>The tile at a cell, 0 for an empty one.</summary>
    public int TileAt(int row, int column) => _cells[row * _size + column];

    public override IReadOnlyList<string> Start(Streams streams)
    {
        _size = Size.Value;
        _target = int.Parse(Target.Value, System.Globalization.CultureInfo.InvariantCulture);
        _cells = new int[_size * _size];
        _tiles = streams.Get("tiles");
        _score = 0;
        _moves = 0;
        _reached = false;
        Spawn();
        Spawn();
        return Array.Empty<string>();
    }

    /// <summary>A new tile in a uniformly chosen empty cell: a 4 one
    /// time in ten, a 2 otherwise. Returns the cell.</summary>
    private int Spawn()
    {
        var empty = new List<int>();
        for (var i = 0; i < _cells.Length; i++)
            if (_cells[i] == 0)
                empty.Add(i);
        var cell = empty[_tiles.Next(empty.Count)];
        _cells[cell] = _tiles.Next(10) == 0 ? 4 : 2;
        return cell;
    }

    private int Highest => _cells.Max();

    private int Empty => _cells.Count(c => c == 0);

    private string CellName(int cell) => CoordinateScheme.Alphanumeric.Name(cell / _size, cell % _size);

    public override string Status
    {
        get
        {
            var empty = Empty;
            return $"Score {_score}, highest tile {Highest}, {empty} {(empty == 1 ? "cell" : "cells")} empty"
                + (_reached ? $", {_target} made." : ".");
        }
    }

    public override MoveResult Apply(string move)
    {
        if (Finished)
            return MoveResult.Refused("This game is over.");
        if (Direction(move) is not { } direction)
            return MoveResult.Refused("Moves are up, down, left, and right.");
        var (dr, dc, semitones) = direction;

        var merged = new List<int>();
        var moved = false;
        for (var line = 0; line < _size; line++)
        {
            // The line's cells from the edge the tiles go to.
            var indices = new int[_size];
            for (var k = 0; k < _size; k++)
            {
                var step = _size - 1 - k;
                var (row, column) = dr != 0
                    ? (dr > 0 ? step : k, line)
                    : (line, dc > 0 ? step : k);
                indices[k] = row * _size + column;
            }
            var before = indices.Select(i => _cells[i]).ToArray();
            var after = Slide(before, merged);
            for (var k = 0; k < _size; k++)
                _cells[indices[k]] = after[k];
            moved |= !before.SequenceEqual(after);
        }
        if (!moved)
            return MoveResult.Refused("Nothing moves that way.");

        _moves++;
        _score += merged.Sum();
        var lines = new List<string>();
        if (merged.Count > 0)
            lines.Add($"Merged {string.Join(", ", merged)}.");
        var landed = Spawn();
        lines.Add($"New {_cells[landed]} at {CellName(landed)}.");

        var sound = PuzzleSound.Move;
        // A merge clicks higher the bigger the tile it made: a step per
        // doubling. A move that only slid is pitched by its direction,
        // as the sliding puzzle's are.
        var pitch = merged.Count > 0 ? BitOperations.Log2((uint)merged.Max()) - 1.0 : semitones;
        if (!_reached && merged.Any(m => m >= _target))
        {
            _reached = true;
            lines.Add($"You made {_target}. Play on for a higher tile, if you like.");
            (sound, pitch) = (PuzzleSound.Success, 12);
        }
        if (!CanMove())
        {
            Finished = true;
            lines.Add($"No moves left. Score {_score} in {_moves} moves, highest tile {Highest}.");
            (sound, pitch) = _reached ? (PuzzleSound.Success, 0) : (PuzzleSound.Fail, -12);
        }
        return new MoveResult(true, lines, sound, pitch);
    }

    /// <summary>A direction as typed: the word, or its first letter.</summary>
    private static (int Dr, int Dc, double Semitones)? Direction(string move) =>
        move.Trim().ToLowerInvariant() switch
        {
            "up" or "u" => (-1, 0, 5),
            "down" or "d" => (1, 0, -5),
            "left" or "l" => (0, -1, -2),
            "right" or "r" => (0, 1, 2),
            _ => null,
        };

    /// <summary>One line slid toward its first cell: tiles close up,
    /// and two equal neighbours become one of their sum, each tile
    /// merging at most once, nearest the edge first - so 2 2 2 2 is
    /// 4 4, and 4 4 8 is 8 8, not 16. What was made goes into
    /// <paramref name="merged"/>.</summary>
    internal static int[] Slide(int[] line, List<int> merged)
    {
        var result = new int[line.Length];
        var at = 0;
        var pending = 0;
        foreach (var tile in line)
        {
            if (tile == 0)
                continue;
            if (pending == tile)
            {
                result[at++] = tile * 2;
                merged.Add(tile * 2);
                pending = 0;
            }
            else
            {
                if (pending != 0)
                    result[at++] = pending;
                pending = tile;
            }
        }
        if (pending != 0)
            result[at] = pending;
        return result;
    }

    /// <summary>Whether any move would change the board: an empty cell,
    /// or two equal tiles side by side.</summary>
    private bool CanMove()
    {
        for (var row = 0; row < _size; row++)
            for (var column = 0; column < _size; column++)
            {
                var tile = TileAt(row, column);
                if (tile == 0
                    || (column + 1 < _size && TileAt(row, column + 1) == tile)
                    || (row + 1 < _size && TileAt(row + 1, column) == tile))
                    return true;
            }
        return false;
    }

    protected internal override bool TranscribesMoves => false;

    public override IReadOnlyList<Widget> BuildInput(
        IWidgetContainer parent, Action<string> submit, Action<PuzzleSound, double> play) =>
        new Widget[] { new TwentyFortyEightBoard(parent, this, submit, play) };
}

/// <summary>The board: a grid over the puzzle's cells, an empty cell
/// reading its coordinate alone. Shift with an arrow is the move,
/// Enter the status, Control with an arrow reads the row or column,
/// and typing a number goes to the next tile of it.</summary>
internal sealed class TwentyFortyEightBoard : Grid<ListItem>
{
    private readonly TwentyFortyEight _puzzle;
    private readonly Action<string> _submit;
    private readonly Dictionary<(int Cell, int Tile), ListItem> _items = new();

    public TwentyFortyEightBoard(
        IWidgetContainer parent, TwentyFortyEight puzzle, Action<string> submit,
        Action<PuzzleSound, double> play)
        : base(parent, null, puzzle.Side, puzzle.Side, activateItems: true)
    {
        _puzzle = puzzle;
        _submit = submit;
        BindCells((row, column) => Item(row * puzzle.Side + column, puzzle.TileAt(row, column)));
        KeyHelp = "Shift with an arrow slides every tile that way. Enter says where things stand. "
            + "Control with Left or Right reads the row, Control with Up or Down reads the column. "
            + "Typing a number goes to the next tile of it.";
        Changed += () => play(PuzzleSound.Move, 0);
        Activated += () => submit("");
    }

    /// <summary>One item per cell and value. Per cell, because two
    /// cells holding the same item read as one: arrowing from a 2 to
    /// the 2 beside it would say the coordinate alone. Per value, so a
    /// tile that arrives under the cursor is a new item, and read.</summary>
    private ListItem? Item(int cell, int tile)
    {
        if (tile == 0)
            return null;
        if (!_items.TryGetValue((cell, tile), out var item))
            _items[(cell, tile)] = item = new ListItem(tile.ToString());
        return item;
    }

    public override bool ReservesKey(KeyCombo combo) =>
        ((combo.Ctrl ^ combo.Shift) && !combo.Alt
            && (combo.Key == Key.Up || combo.Key == Key.Down
                || combo.Key == Key.Left || combo.Key == Key.Right))
        || base.ReservesKey(combo);

    protected override bool OnInput(in InputEvent input)
    {
        // Shift with an arrow arrives as a selection move.
        switch (input.Kind)
        {
            case InputKind.SelectLineUp: return Move("up");
            case InputKind.SelectLineDown: return Move("down");
            case InputKind.SelectLeft: return Move("left");
            case InputKind.SelectRight: return Move("right");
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

    private bool Move(string direction)
    {
        ResetTypeahead();
        Post(() => _submit(direction));
        return true;
    }

    private string ReadLine(int line, bool row)
    {
        var tiles = new List<string>();
        for (var k = 0; k < Rows; k++)
        {
            var tile = row ? _puzzle.TileAt(line, k) : _puzzle.TileAt(k, line);
            tiles.Add(tile == 0 ? "empty" : tile.ToString());
        }
        var name = row ? $"Row {line + 1}" : $"Column {CoordinateScheme.Alphanumeric.Name(0, line)[..^1]}";
        return $"{name}: {string.Join(", ", tiles)}.";
    }
}
