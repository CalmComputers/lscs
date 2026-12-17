using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

[assembly: ProgramAssembly(typeof(Lightspeed.PuzzleSet.PuzzleSetEntry))]

namespace Lightspeed.PuzzleSet;

/// <summary>
/// Puzzle Set - a calm place to play small logic games, and a
/// low-stakes one in which to get used to Lightspeed. A menu of
/// puzzles, each with its instructions and its settings in tab order;
/// a game is what the puzzle plays with - a box to type a move into,
/// unless it builds a board - and an output list. Saves are files the user
/// names (.puzzle), findable and openable like any other.
/// </summary>
public sealed class PuzzleSetEntry : IProgramEntry
{
    /// <inheritdoc/>
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[] { PuzzleSetProgram.Create(services.Index) };
}

public static class PuzzleSetProgram
{
    public const string ProgramName = "Puzzle Set";

    /// <summary>What a launch argument that names a puzzle starts with;
    /// anything else is the path of a saved game.</summary>
    public const string PuzzleArgument = "puzzle:";

    /// <summary>Every puzzle, in menu order. A factory each, because a
    /// game is played on a fresh object and a load replays into one.</summary>
    internal static readonly IReadOnlyList<Func<Puzzle>> Catalogue = new Func<Puzzle>[]
    {
        () => new KellysCoin(),
        () => new FindTheRules(),
        () => new SlidingPuzzle(),
        () => new TwentyFortyEight(),
        () => new PatternTennis(),
        () => new CardChances(),
    };

    public static ProgramDefinition Create(FileIndexService index) => new()
    {
        Name = ProgramName,
        Tagline = "logic games",
        SettingsKey = "puzzleset",
        Capabilities = new Capability[]
        {
            // Remote stays refused: a save is read and written with
            // System.IO (the repository CLAUDE.md, section 5.2).
            new Capability.OpensFiles(SaveFile.Extension),
            new Capability.ContributesSearch(_ => new PuzzleSearchProvider()),
        },
        Build = context => _ = new Instance(context, index),
    };

    private sealed class Instance
    {
        private readonly ProgramContext _context;
        private readonly FileIndexService _index;
        private readonly FileDialogs _dialogs;
        private readonly PuzzleSetSettings _settings;

        // The menu. Each puzzle here is the object its settings widgets
        // write to; a game copies them into a fresh one.
        private readonly List<Puzzle> _puzzles = Catalogue.Select(make => make()).ToList();
        private readonly Group _menu;
        private readonly ListBox _list;
        private readonly EditBox _instructions;
        private readonly Group _settingsGroup;
        private readonly List<Widget> _settingWidgets = new();

        // The game, when there is one: whatever the puzzle plays with,
        // then the output list, straight on the app.
        private readonly List<Widget> _gameWidgets = new();
        private ListBox? _output;
        private Puzzle? _game;
        private string _seed = "";
        private bool _seedDrawn;
        private readonly List<string> _moves = new();
        private int _savedMoves;
        private string? _path;
        private long _elapsedBefore;
        private ulong _resumedAt;

        private Shell Shell => _context.Shell;
        private SruiApp App => _context.App;

        public Instance(ProgramContext context, FileIndexService index)
        {
            _context = context;
            _index = index;
            _dialogs = new FileDialogs(App, index, context.Shell.Bindings);
            _settings = context.Settings(PuzzleSetJsonContext.Default.PuzzleSetSettings);
            foreach (var puzzle in _puzzles)
                if (_settings.LastPlayed.TryGetValue(puzzle.Key, out var last))
                    Apply(last, puzzle);

            _menu = new Group(App, null);
            _list = new ListBox(
                _menu, "Puzzles", _puzzles.Select(p => p.Name).ToArray(), activateItems: true);
            _instructions = new EditBox(_menu, "Instructions", multiline: true) { ReadOnly = true };
            _settingsGroup = new Group(_menu, null);
            var play = new Button(_menu, "Play");
            var open = new Button(_menu, "Open Saved Game");

            _list.Changed += () =>
            {
                Play(PuzzleSound.Move);
                ShowSelectedPuzzle();
            };
            _list.Activated += StartSelectedPuzzle;
            play.Activated += StartSelectedPuzzle;
            open.Activated += Open;

            BuildCommands();
            context.CloseGuard = OnCloseRequested;

            var argument = context.Argument;
            if (argument is not null && argument.StartsWith(PuzzleArgument, StringComparison.Ordinal))
            {
                var key = argument[PuzzleArgument.Length..];
                var at = _puzzles.FindIndex(p => p.Key == key);
                if (at >= 0)
                    _list.SelectedIndex = at;
            }
            ShowSelectedPuzzle();
            UpdateTaskName();
            if (argument is { Length: > 0 } path
                && !argument.StartsWith(PuzzleArgument, StringComparison.Ordinal))
                Load(path);
            // Whatever opening a file had to say follows the program's
            // name rather than coming before it.
            context.Hosted.Activated += () =>
            {
                _arrived = true;
                foreach (var line in _heldForArrival)
                    App.Announce(line);
                _heldForArrival.Clear();
            };
        }

        private bool _arrived;
        private readonly List<string> _heldForArrival = new();

        /// <summary>An announcement of the program's own. One made while
        /// the instance is still being built waits for the spawn to have
        /// said the program's name.</summary>
        private void Say(string line)
        {
            if (_arrived)
                App.Announce(line);
            else
                _heldForArrival.Add(line);
        }

        // -- The menu --

        private Puzzle SelectedPuzzle => _puzzles[Math.Max(_list.SelectedIndex, 0)];

        /// <summary>Put the selected puzzle's instructions and settings
        /// after the list. The settings live in a group of their own so
        /// that rebuilding them keeps their place in the tab order,
        /// before the buttons.</summary>
        private void ShowSelectedPuzzle()
        {
            var puzzle = SelectedPuzzle;
            _instructions.Text = puzzle.Instructions;
            _instructions.CursorPosition = 0;
            foreach (var widget in _settingWidgets)
                widget.Remove();
            _settingWidgets.Clear();
            foreach (var setting in puzzle.Settings())
                _settingWidgets.Add(setting.Build(_settingsGroup));
        }

        private void StartSelectedPuzzle()
        {
            var chosen = SelectedPuzzle;
            var values = chosen.Settings()
                .Where(s => s != chosen.Seed)
                .ToDictionary(s => s.Key, s => s.Text);
            _settings.LastPlayed[chosen.Key] = values;

            var game = Catalogue[_puzzles.IndexOf(chosen)]();
            Apply(values, game);
            var typed = chosen.Seed.Text.Trim();
            _seedDrawn = typed.Length == 0;
            Begin(game, _seedDrawn ? Streams.DrawSeedText() : typed, Array.Empty<string>(), path: null, elapsedMs: 0);
        }

        private static void Apply(IReadOnlyDictionary<string, string> values, Puzzle puzzle)
        {
            foreach (var setting in puzzle.Settings())
                if (setting != puzzle.Seed && values.TryGetValue(setting.Key, out var text))
                    setting.Text = text;
        }

        // -- A game --

        private bool InGame => _game is not null;

        private bool Dirty => InGame && _moves.Count != _savedMoves;

        /// <summary>Start <paramref name="game"/> and replay
        /// <paramref name="moves"/> into it. A new game says its
        /// opening; a loaded one puts everything in the transcript
        /// unspoken and says only where things stand. False, with the
        /// reason said and nothing changed, when the moves do not
        /// replay.</summary>
        private bool Begin(
            Puzzle game, string seed, IReadOnlyList<string> moves, string? path, long elapsedMs)
        {
            var transcript = new List<string>(game.Start(new Streams(seed)));
            foreach (var move in moves)
            {
                var result = game.Apply(move);
                if (!result.Accepted)
                {
                    Say("This saved game could not be replayed.");
                    return false;
                }
                if (game.TranscribesMoves)
                    transcript.Add("> " + move);
                transcript.AddRange(result.Lines);
            }

            RemoveGameWidgets();
            _game = game;
            _seed = seed;
            _moves.Clear();
            _moves.AddRange(moves);
            _savedMoves = moves.Count;
            _path = path;
            _elapsedBefore = elapsedMs;
            _resumedAt = App.Now;

            // Nameless: the task's name carries the puzzle's, and the
            // user has just chosen it or opened its file.
            _gameWidgets.AddRange(game.BuildInput(App, OnSubmitted, Play));
            var input = _gameWidgets[0];
            _output = new ListBox(App, "Output", Array.Empty<string>());
            _gameWidgets.Add(_output);
            var loaded = path is not null;
            foreach (var line in transcript)
                Append(line, speak: !loaded);
            if (!game.Finished)
            {
                Append(game.Status, speak: false);
                Say(game.Status);
            }
            else if (loaded)
                Say("This game is finished.");
            _menu.Hidden = true;
            input.Focus();
            UpdateTaskName();
            return true;
        }

        /// <summary>Add a line to the output list, spoken unless the
        /// caller says otherwise. The list's cursor follows the newest
        /// line, so that tabbing in lands on it - unless the user is in
        /// the list, reading, where their place is kept.</summary>
        private void Append(string line, bool speak = true)
        {
            if (_output is not { } output)
                return;
            output.Add(line);
            if (!output.IsFocused)
                output.SelectedIndex = output.Items.Count - 1;
            if (speak)
                App.Announce(line);
        }

        private void OnSubmitted(string line)
        {
            if (_game is not { } game)
                return;
            if (line.Trim().Length == 0)
            {
                // An empty entry asks where things stand; once the game
                // is over, it is the way back to the puzzles.
                if (game.Finished)
                    ReturnToMenu();
                else
                    Append(game.Status);
                return;
            }
            if (game.Finished)
            {
                Append("This game is over. Enter returns to the puzzles.");
                return;
            }
            var result = game.Apply(line);
            if (result.Accepted)
            {
                _moves.Add(line.Trim());
                if (game.TranscribesMoves)
                    Append("> " + line.Trim(), speak: false);
                UpdateTaskName();
            }
            foreach (var said in result.Lines)
                Append(said);
            // A drawn seed is said once the game is over, so a good game
            // can be played again or handed on; a typed one is known.
            if (game.Finished && _seedDrawn)
                Append($"Seed {_seed}.");
            Play(result.Sound, result.Semitones);
        }

        private void RemoveGameWidgets()
        {
            foreach (var widget in _gameWidgets)
                widget.Remove();
            _gameWidgets.Clear();
            _output = null;
        }

        private void ReturnToMenu()
        {
            RemoveGameWidgets();
            _game = null;
            _moves.Clear();
            _savedMoves = 0;
            _path = null;
            _menu.Hidden = false;
            _list.Focus();
            UpdateTaskName();
        }

        private string GameName => _path is { } path
            ? Path.GetFileNameWithoutExtension(path)
            : _game?.Name ?? "";

        private void UpdateTaskName() => _context.Hosted.Name = InGame
            ? $"{(Dirty ? "*" : "")}{GameName}, {ProgramName}"
            : ProgramName;

        // -- Sound --

        private static readonly string SoundFolder = Path.Combine(
            Path.GetDirectoryName(typeof(Instance).Assembly.Location) ?? "", "sounds");

        private void Play(PuzzleSound sound, double semitones = 0)
        {
            if (sound == PuzzleSound.None)
                return;
            var path = Path.Combine(SoundFolder, sound.ToString().ToLowerInvariant() + ".wav");
            // Pitch is a ratio; a semitone is the twelfth root of two.
            if (File.Exists(path))
                _context.PlayOneShot(path, pitch: (float)Math.Pow(2, semitones / 12));
        }

        // -- Saving and opening --

        private string StartFolder()
        {
            Directory.CreateDirectory(_context.DataDirectory);
            return FileDialogs.StartFolder(
                _path is null ? null : Path.GetDirectoryName(_path),
                _settings.LastFolder, _context.DataDirectory);
        }

        private void Save(Action? afterSave = null)
        {
            if (_path is { } path)
                SaveTo(path, afterSave);
            else
                SaveAs(afterSave);
        }

        private void SaveAs(Action? afterSave = null)
        {
            if (_game is not { } game)
                return;
            // The name arrives filled in: the puzzle and the day.
            var suggested = _path is { } path
                ? Path.GetFileName(path)
                : $"{game.Name} {DateTime.Now:d MMM}.{SaveFile.Extension}";
            _dialogs.PushSaveFile(StartFolder(), suggested, picked =>
            {
                if (picked is not null)
                    SaveTo(Path.ChangeExtension(picked, SaveFile.Extension), afterSave);
            });
        }

        private void SaveTo(string path, Action? afterSave)
        {
            if (_game is not { } game)
                return;
            var save = new SaveFile
            {
                Puzzle = game.Key,
                Version = game.Version,
                Settings = game.Settings()
                    .Where(s => s != game.Seed)
                    .ToDictionary(s => s.Key, s => s.Text),
                Seed = _seed,
                Moves = _moves.ToList(),
                ElapsedMs = _elapsedBefore + (long)(App.Now - _resumedAt),
            };
            try
            {
                File.WriteAllText(path, JsonSerializer.Serialize(save, PuzzleSetJsonContext.Default.SaveFile));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                App.Announce($"Couldn't save: {e.Message}");
                return;
            }
            var isNew = !string.Equals(_path, path, StringComparison.OrdinalIgnoreCase);
            _path = path;
            _savedMoves = _moves.Count;
            _settings.LastFolder = Path.GetDirectoryName(path) ?? "";
            if (isNew)
                _index.ApplyCreate(path, isDirectory: false);
            Shell.Recency.Touch(path, isDirectory: false);
            UpdateTaskName();
            App.Announce("Saved.");
            afterSave?.Invoke();
        }

        private void Open()
        {
            void PushDialog() => _dialogs.PushOpenFile(StartFolder(), picked =>
            {
                if (picked is null)
                    return;
                if (Load(picked))
                    Shell.Recency.Touch(picked, isDirectory: false);
            });
            if (Dirty && _game is { Finished: false })
                App.Confirm("Leave this game without saving?", PushDialog);
            else
                PushDialog();
        }

        /// <summary>Open a saved game over whatever is showing. Every
        /// refusal is said, and leaves things as they were.</summary>
        private bool Load(string path)
        {
            SaveFile? save;
            try
            {
                save = JsonSerializer.Deserialize(File.ReadAllText(path), PuzzleSetJsonContext.Default.SaveFile);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                save = null;
            }
            if (save is null || save.Seed.Length == 0)
            {
                Say($"{Path.GetFileName(path)} is not a saved game.");
                return false;
            }
            var at = _puzzles.FindIndex(p => p.Key == save.Puzzle);
            if (at < 0)
            {
                Say("This saved game is for a puzzle this version of Puzzle Set does not have.");
                return false;
            }
            var game = Catalogue[at]();
            if (save.Version != game.Version)
            {
                Say($"This saved game is from another version of {game.Name}.");
                return false;
            }
            Apply(save.Settings, game);
            _seedDrawn = false;
            if (!Begin(game, save.Seed, save.Moves, path, save.ElapsedMs))
                return false;
            _list.SelectedIndex = at;
            _settings.LastFolder = Path.GetDirectoryName(path) ?? "";
            return true;
        }

        // -- Commands --

        private void BuildCommands()
        {
            var commands = _context.AppCommands;
            commands.Add(new Command
            {
                Name = "Save Game",
                Category = "File",
                Binding = KeyCombo.WithCtrl(Key.Char('s')),
                Execute = () => Save(),
                Enabled = () => InGame && (Dirty || _path is null),
            });
            commands.Add(new Command
            {
                Name = "Save Game As",
                Category = "File",
                Binding = KeyCombo.CtrlShift(Key.Char('s')),
                Execute = () => SaveAs(),
                Enabled = () => InGame,
            });
            commands.Add(new Command
            {
                Name = "Open Saved Game",
                Category = "File",
                Binding = KeyCombo.WithCtrl(Key.Char('o')),
                Execute = Open,
            });
            commands.Add(new Command
            {
                Name = "Back To Puzzles",
                Category = "Game",
                Binding = KeyCombo.WithCtrl(Key.Char('n')),
                Execute = () =>
                {
                    if (Dirty && _game is { Finished: false })
                        App.Confirm("Leave this game without saving?", ReturnToMenu);
                    else
                        ReturnToMenu();
                },
                Enabled = () => InGame,
            });
        }

        // -- Closing --

        /// <summary>A game with moves that are in no file asks before it
        /// goes, as the editor does. A finished game does not: there is
        /// nothing left in it to lose.</summary>
        private bool OnCloseRequested()
        {
            if (!Dirty || _game is not { Finished: false })
                return true;
            var dialog = App.OpenDialog();
            _ = new Label(dialog, $"{GameName} has unsaved moves.");
            var save = new Button(dialog, "Save");
            var discard = new Button(dialog, "Don't Save");
            var cancel = new Button(dialog, "Cancel");
            save.Activated += () =>
            {
                Save(afterSave: () => _context.Hosted.Close());
                dialog.Close();
            };
            discard.Activated += () =>
            {
                _context.Hosted.Close();
                dialog.Close();
            };
            cancel.Activated += dialog.Close;
            App.SetPrimary(save);
            App.SetCancel(cancel);
            dialog.AnnounceOpened();
            return false;
        }
    }
}
