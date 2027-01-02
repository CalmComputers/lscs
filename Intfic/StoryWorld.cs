using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>A story file played by an interpreter over RemGlk's JSON
/// protocol (its docs.html, vendored in native\remglk). RemGlk reports
/// windows: a buffer window is the story's text, read as lines into
/// the transcript; a grid window is the status line, or a menu, kept
/// whole and read on demand - and spoken as it changes only while a
/// key is wanted, which is when a grid is a menu rather than a status.
/// A buffer window beside the main one is a pane: TADS 3 draws its
/// menus and their pages in them, whole again at every key.
/// Every update ends by saying what input is wanted, and every input
/// sent back carries that update's generation.</summary>
internal sealed partial class StoryWorld(IWorldHost host, string story, Func<string, IStoryProcess> launch) : IWorld
{
    private IStoryProcess? _process;
    private long _gen;
    private readonly Dictionary<long, Window> _windows = new();
    // The buffer window that holds the story; any other is a pane.
    private long? _main;
    private readonly Dictionary<long, List<StringBuilder>> _panes = new();
    // What was last heard from each pane in view. TADS closes a pane
    // and opens it again to redraw it, so it is known by its rock,
    // which stays the same, rather than its ID.
    private readonly Dictionary<long, List<string>> _heard = new();
    private readonly Dictionary<long, string[]> _grids = new();
    private long? _lineWindow, _keyWindow;
    private ulong? _timerAt;
    private long _timerMs;
    private bool _asking;
    // Something was sent and its update has not come back. RemGlk moves
    // to the next generation as it answers, so anything sent meanwhile
    // carries a stale one and is a fatal error: a timer that comes due
    // waits, and the reader's key or line is held and sent when the
    // update lands - a story with a timer running (a key prompt that
    // times out) has one in flight a tenth of a second at a time.
    private bool _awaiting;
    private string? _heldLine, _heldKey;
    // The buffer's last line, still open: a paragraph that follows may
    // append to it. It is usually the prompt.
    private OpenLine? _open;
    private StorySounds? _sounds;

    /// <summary>A window as RemGlk describes it. One with no height is
    /// hidden behind another.</summary>
    private sealed record Window(string Type, long Rock, bool Visible);

    private sealed class OpenLine
    {
        public readonly StringBuilder Game = new(), Input = new();
        public int Said;
    }

    public string Story => story;

    /// <summary>Whether the interpreter is running.</summary>
    public bool Running => _process is not null;

    public bool EchoesInput => true;
    public bool Accepting => _lineWindow is not null && !_asking;

    /// <summary>Whether the story is waiting for one key.</summary>
    public bool WantsKey => _keyWindow is not null && !_asking;

    /// <summary>Start the interpreter, ending one already running.</summary>
    public void Start()
    {
        Stop();
        _gen = 0;
        _answers = false;
        _windows.Clear();
        _grids.Clear();
        _main = null;
        _panes.Clear();
        _heard.Clear();
        _open = null;
        _sounds?.Dispose();
        _sounds = new StorySounds(host.Sounds, new SoundFiles(story, host.StoryFolder), () => host.Now);
        try { _process = launch(story); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            host.Notice($"Couldn't start the story: {e.Message}");
            return;
        }
        Send(w =>
        {
            w.WriteString("type", "init");
            w.WriteNumber("gen", 0);
            w.WriteStartObject("metrics");
            w.WriteNumber("width", 80);
            w.WriteNumber("height", 25);
            w.WriteEndObject();
            w.WriteStartArray("support");
            w.WriteStringValue("timer");
            w.WriteStringValue("sound");
            w.WriteEndArray();
        });
    }

    public void Stop()
    {
        _process?.Dispose();
        _process = null;
        _lineWindow = _keyWindow = null;
        _timerAt = null;
        _asking = _awaiting = false;
        _heldLine = _heldKey = null;
        _asked.Clear();
        host.Input(InputMode.None);
    }

    public void Submit(string text)
    {
        if (_lineWindow is not { } window || _asking) return;
        _lineWindow = null;
        if (_awaiting) { _heldLine = text; return; }
        Send(w =>
        {
            w.WriteString("type", "line");
            w.WriteNumber("gen", _gen);
            w.WriteNumber("window", window);
            w.WriteString("value", text.ReplaceLineEndings(" "));
        });
    }

    public void Key(string key)
    {
        if (_keyWindow is not { } window || _asking) return;
        _keyWindow = null;
        if (_awaiting) { _heldKey = key; return; }
        Send(w =>
        {
            w.WriteString("type", "char");
            w.WriteNumber("gen", _gen);
            w.WriteNumber("window", window);
            w.WriteString("value", key);
        });
    }

    // What ca has been asked for the debug tools, by the number each
    // answer will carry. An interpreter that stops first never answers.
    private readonly Dictionary<long, Action<JsonElement>> _asked = new();
    private long _asks;

    /// <summary>The story has said something, or been changed.</summary>
    public event Action? Updated;

    // Whether the interpreter has said that it can be asked. To RemGlk a
    // message it doesn't know is a mistake that ends the game.
    private bool _answers;

    /// <summary>Whether the debug tools can ask about this game.</summary>
    public bool CanDebug => Interpreters.CanDebug(story) && (_answers || !Interpreters.ChangerOnly(story));

    /// <summary>Ask the interpreter something about the game it is playing, or to
    /// change it, which is not an input and so waits for no update. False
    /// when nothing is running.</summary>
    public bool Debug(Action<Utf8JsonWriter> body, Action<JsonElement> answer)
    {
        if (_process is null || !CanDebug) return false;
        var id = ++_asks;
        _asked[id] = answer;
        Write(w =>
        {
            w.WriteString("type", "debug");
            w.WriteNumber("id", id);
            body(w);
        });
        return true;
    }

    private void Send(Action<Utf8JsonWriter> body)
    {
        Write(body);
        _awaiting = _process is not null;
    }

    private void Write(Action<Utf8JsonWriter> body)
    {
        if (_process is null) return;
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            body(w);
            w.WriteEndObject();
        }
        _process.Send(Encoding.UTF8.GetString(buffer.ToArray()));
    }

    public void Tick()
    {
        for (var n = 0; n < 32 && _process is not null && _process.TryRead(out var item); n++)
        {
            switch (item)
            {
                case StoryEvent.Output output:
                    try
                    {
                        using var document = JsonDocument.Parse(output.Json);
                        Receive(document.RootElement);
                    }
                    catch (JsonException) { /* Not RemGlk's; nothing to act on. */ }
                    break;
                case StoryEvent.Exited exited:
                    FinishOpen();
                    Stop();
                    _sounds?.End();
                    host.Notice(exited.Error is null ? "The story has ended." : $"The interpreter stopped: {exited.Error}");
                    return;
            }
        }
        if (_timerAt is { } due && host.Now >= due && _process is not null && !_asking && !_awaiting)
        {
            _timerAt = host.Now + (ulong)_timerMs;
            Send(w =>
            {
                w.WriteString("type", "timer");
                w.WriteNumber("gen", _gen);
            });
        }
        _sounds?.Tick();
        // One at a time, as each is an input and has an update of its own.
        if (_process is not null && !_asking && !_awaiting && _sounds?.Next() is { } notice)
        {
            Send(w =>
            {
                w.WriteString("type", notice.Type);
                w.WriteNumber("gen", _gen);
                if (notice.Type == "sound") w.WriteNumber("snd", notice.Sound);
                w.WriteNumber("notify", notice.Number);
            });
        }
    }

    private void Receive(JsonElement root)
    {
        var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (type == "error")
        {
            host.Notice($"Interpreter error: {(root.TryGetProperty("message", out var m) ? m.GetString() : "unknown")}");
            return;
        }
        if (type == "debug")
        {
            if (root.TryGetProperty("id", out var about) && about.TryGetInt64(out var number) && _asked.Remove(number, out var answer))
            {
                // The settings can name any calmadventure.dll, whose answers may not
                // be laid out as ours are.
                try { answer(root); }
                catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException)
                {
                    host.Notice($"The debug tools can't read what the game answered: {e.Message}");
                }
            }
            return;
        }
        if (type != "update") return;
        _awaiting = false;
        if (!_answers && root.TryGetProperty("debug", out var debug) && debug.ValueKind == JsonValueKind.True)
        {
            _answers = true;
            // Before anything else is asked, so that what is heard has its name.
            if (File.Exists(GameNames.Beside(story))) Debug(w => w.WriteString("names", GameNames.Beside(story)), _ => { });
        }
        if (root.TryGetProperty("gen", out var gen) && gen.TryGetInt64(out var g)) _gen = g;
        if (root.TryGetProperty("windows", out var windows) && windows.ValueKind == JsonValueKind.Array)
            Windows(windows);
        _sounds?.Receive(root);
        Main(root);
        var grids = false;
        var drawn = new List<long>();
        if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var window in content.EnumerateArray())
            {
                if (!window.TryGetProperty("id", out var id) || !id.TryGetInt64(out var key)) continue;
                if (window.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.Array)
                {
                    if (key == _main || !_windows.ContainsKey(key)) Buffer(text);
                    else
                    {
                        Pane(key, text, window.TryGetProperty("clear", out var wiped) && wiped.ValueKind == JsonValueKind.True);
                        drawn.Add(key);
                    }
                }
                if (window.TryGetProperty("lines", out var lines) && lines.ValueKind == JsonValueKind.Array)
                    grids |= Grid(key, lines, window.TryGetProperty("clear", out var c) && c.ValueKind == JsonValueKind.True);
            }
        }
        // The last line stays open, since the next update may append
        // to it - the reader's echoed command follows a prompt - but
        // is said now unless it is a bare prompt.
        if (_open is { } open && open.Input.Length == 0)
        {
            var rest = open.Game.ToString(open.Said, open.Game.Length - open.Said);
            if (!IsBarePrompt(rest)) host.Line(rest.TrimEnd());
            open.Said = open.Game.Length;
        }
        Inputs(root);
        if (grids) Status(speak: _keyWindow is not null);
        Panes(drawn);
        if (root.TryGetProperty("timer", out var timer))
        {
            if (timer.ValueKind == JsonValueKind.Number && timer.TryGetInt64(out var ms) && ms > 0)
            {
                _timerMs = ms;
                _timerAt = host.Now + (ulong)ms;
            }
            else _timerAt = null;
        }
        if (root.TryGetProperty("specialinput", out var special) && special.ValueKind == JsonValueKind.Object)
            Special(special);
        // What the reader sent while this update was on its way goes
        // now, if the story still wants that kind of input.
        var (heldLine, heldKey) = (_heldLine, _heldKey);
        _heldLine = _heldKey = null;
        if (heldLine is not null) Submit(heldLine);
        else if (heldKey is not null) Key(heldKey);
        Updated?.Invoke();
    }

    private void Windows(JsonElement windows)
    {
        _windows.Clear();
        foreach (var window in windows.EnumerateArray())
        {
            if (!window.TryGetProperty("id", out var id) || !id.TryGetInt64(out var key)) continue;
            var type = window.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            var rock = window.TryGetProperty("rock", out var r) && r.TryGetInt64(out var named) ? named : 0;
            var hidden = window.TryGetProperty("height", out var tall) && tall.TryGetDouble(out var size) && size <= 0;
            _windows[key] = new Window(type, rock, !hidden);
            if (type != "grid") continue;
            var height = window.TryGetProperty("gridheight", out var h) && h.TryGetInt32(out var rows) ? Math.Clamp(rows, 0, 200) : 1;
            var old = _grids.GetValueOrDefault(key, []);
            var lines = new string[height];
            for (var i = 0; i < height; i++) lines[i] = i < old.Length ? old[i] : "";
            _grids[key] = lines;
        }
        foreach (var gone in _grids.Keys.Where(k => !_windows.ContainsKey(k)).ToList()) _grids.Remove(gone);
        foreach (var gone in _panes.Keys.Where(k => !_windows.ContainsKey(k)).ToList()) _panes.Remove(gone);
    }

    /// <summary>Settle which buffer window holds the story: the one a
    /// command is typed in, and until there is one, the one a key is
    /// asked for in, or the first. It stays so until it closes or a
    /// command is asked for in another.</summary>
    private void Main(JsonElement root)
    {
        long? line = null, key = null;
        if (root.TryGetProperty("input", out var inputs) && inputs.ValueKind == JsonValueKind.Array)
        {
            foreach (var input in inputs.EnumerateArray())
            {
                if (!input.TryGetProperty("id", out var id) || !id.TryGetInt64(out var window)
                    || _windows.GetValueOrDefault(window)?.Type != "buffer") continue;
                if (input.TryGetProperty("type", out var t) && t.GetString() == "line") line ??= window;
                else key ??= window;
            }
        }
        var main = line ?? (_main is { } now && _windows.ContainsKey(now) ? now
            : key ?? _windows.Where(w => w.Value.Type == "buffer").Select(w => (long?)w.Key).FirstOrDefault());
        if (main == _main) return;
        FinishOpen();
        _main = main;
        if (main is { } taken) _panes.Remove(taken);
    }

    private void Pane(long window, JsonElement paragraphs, bool clear)
    {
        if (!_panes.TryGetValue(window, out var lines)) _panes[window] = lines = [];
        if (clear) lines.Clear();
        foreach (var paragraph in paragraphs.EnumerateArray())
        {
            var append = paragraph.ValueKind == JsonValueKind.Object
                && paragraph.TryGetProperty("append", out var a) && a.ValueKind == JsonValueKind.True;
            if (!append || lines.Count == 0) lines.Add(new StringBuilder());
            if (paragraph.ValueKind != JsonValueKind.Object || !paragraph.TryGetProperty("content", out var content)) continue;
            foreach (var (_, text) in Spans(content)) lines[^1].Append(text);
        }
    }

    /// <summary>Say what is new in the panes just drawn: in a menu the
    /// choice the cursor is on, and in anything else the lines after
    /// those already heard, so a page of hints says each one as it is
    /// uncovered.</summary>
    private void Panes(List<long> drawn)
    {
        static long Name(long id, Window window) => window.Rock != 0 ? window.Rock : -id;
        foreach (var id in drawn)
        {
            if (!_windows.TryGetValue(id, out var window) || !window.Visible || !_panes.TryGetValue(id, out var pane)) continue;
            var lines = pane.Select(l => l.ToString().TrimEnd()).Where(l => l.Length > 0).ToList();
            var old = _heard.GetValueOrDefault(Name(id, window), []);
            _heard[Name(id, window)] = lines;
            if (lines.SequenceEqual(old)) continue;
            if (_keyWindow is not null && Choice(lines) is { } choice) { host.Line(choice); continue; }
            var heard = 0;
            while (heard < old.Count && heard < lines.Count && old[heard] == lines[heard]) heard++;
            foreach (var line in lines.Skip(heard)) host.Line(line);
        }
        // Out of view is forgotten, so coming back to it says it again.
        var visible = _windows.Where(w => w.Value.Visible).Select(w => Name(w.Key, w.Value)).ToHashSet();
        foreach (var gone in _heard.Keys.Where(k => !visible.Contains(k)).ToList()) _heard.Remove(gone);
    }

    /// <summary>The choice a menu's cursor is on, or null when the lines
    /// are no menu: one is marked with ">" and the rest are indented to
    /// match.</summary>
    private static string? Choice(List<string> lines) =>
        lines.Count(l => l[0] == '>') == 1 && lines.All(l => l[0] is '>' or ' ') ? lines.Single(l => l[0] == '>')[1..].Trim() : null;

    /// <summary>A buffer window's new paragraphs: each starts a line
    /// unless it appends to the open one. The reader's own input
    /// arrives in the "input" style and is told apart from the
    /// story's.</summary>
    private void Buffer(JsonElement paragraphs)
    {
        foreach (var paragraph in paragraphs.EnumerateArray())
        {
            var append = paragraph.ValueKind == JsonValueKind.Object
                && paragraph.TryGetProperty("append", out var a) && a.ValueKind == JsonValueKind.True;
            if (!append || _open is null)
            {
                FinishOpen();
                _open = new OpenLine();
            }
            if (paragraph.ValueKind != JsonValueKind.Object || !paragraph.TryGetProperty("content", out var content)) continue;
            foreach (var (style, text) in Spans(content))
                (style == "input" ? _open.Input : _open.Game).Append(text);
        }
    }

    /// <summary>The open line is complete: whatever of the story's
    /// text has not been said is a line, and an echoed command is the
    /// transcript's "> look".</summary>
    private void FinishOpen()
    {
        if (_open is not { } open) return;
        _open = null;
        var rest = open.Game.ToString(open.Said, open.Game.Length - open.Said);
        if (!IsBarePrompt(rest)) host.Line(rest.TrimEnd());
        if (open.Input.Length > 0) host.Echo("> " + open.Input);
    }

    private static bool IsBarePrompt(string text) => text.Trim() is "" or ">";

    /// <summary>A grid window's changed lines. True when any changed.</summary>
    private bool Grid(long window, JsonElement lines, bool clear)
    {
        if (!_grids.TryGetValue(window, out var grid)) return false;
        if (clear) Array.Fill(grid, "");
        foreach (var line in lines.EnumerateArray())
        {
            if (!line.TryGetProperty("line", out var n) || !n.TryGetInt32(out var row) || row < 0 || row >= grid.Length) continue;
            grid[row] = line.TryGetProperty("content", out var content)
                ? string.Concat(Spans(content).Select(s => s.Text))
                : "";
        }
        return true;
    }

    private string[] _said = [];

    /// <summary>Tell the host the status lines; while a key is wanted,
    /// say what changed, which in a menu is its cursor moving. The
    /// Inform 6 library marks the choice with a ">" in front of it, so a
    /// move rewrites two lines - the marker off one and onto the next -
    /// and only the choice it landed on is said, without the marker.</summary>
    private void Status(bool speak)
    {
        var lines = _grids.Values.SelectMany(g => g).Select(Readable).Where(l => l.Length > 0).ToList();
        host.Status(lines);
        if (speak)
        {
            var heard = _said.Select(Unmarked).ToHashSet();
            foreach (var line in lines.Where(l => !heard.Contains(Unmarked(l))))
                host.Line(Unmarked(line));
            if (Marked(lines) is { } choice && choice != Marked(_said) && heard.Contains(Unmarked(choice)))
                host.Line(Unmarked(choice));
        }
        _said = [.. lines];
    }

    /// <summary>The one line a menu's cursor marks, or null when there
    /// is not exactly one.</summary>
    private static string? Marked(IReadOnlyList<string> lines) =>
        lines.Count(l => l.StartsWith('>')) == 1 ? lines.Single(l => l.StartsWith('>')) : null;

    private static string Unmarked(string line) => line.StartsWith('>') ? line[1..].TrimStart() : line;

    /// <summary>A grid line as it reads: a run of spaces lays out
    /// columns on screen, and is a pause when read.</summary>
    internal static string Readable(string line) => Columns().Replace(line.Trim(), ", ");

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Columns();

    private static IEnumerable<(string Style, string Text)> Spans(JsonElement content)
    {
        if (content.ValueKind != JsonValueKind.Array) yield break;
        string? pendingStyle = null;
        foreach (var span in content.EnumerateArray())
        {
            if (span.ValueKind == JsonValueKind.Object)
            {
                var style = span.TryGetProperty("style", out var s) ? s.GetString() ?? "" : "";
                if (span.TryGetProperty("text", out var t) && t.GetString() is { } text) yield return (style, text);
            }
            // The older form alternates a style and its text.
            else if (span.ValueKind == JsonValueKind.String)
            {
                if (pendingStyle is null) pendingStyle = span.GetString() ?? "";
                else { yield return (pendingStyle, span.GetString() ?? ""); pendingStyle = null; }
            }
        }
    }

    private void Inputs(JsonElement root)
    {
        _lineWindow = _keyWindow = null;
        if (root.TryGetProperty("input", out var inputs) && inputs.ValueKind == JsonValueKind.Array)
        {
            foreach (var input in inputs.EnumerateArray())
            {
                if (!input.TryGetProperty("id", out var id) || !id.TryGetInt64(out var window)) continue;
                var type = input.TryGetProperty("type", out var t) ? t.GetString() : null;
                if (type == "line") _lineWindow ??= window;
                else if (type == "char") _keyWindow ??= window;
            }
        }
        host.Input(_lineWindow is not null ? InputMode.Line : _keyWindow is not null ? InputMode.Key : InputMode.None);
    }

    /// <summary>The interpreter wants a file named - a save, a
    /// restore, a transcript - and waits for nothing else until it has
    /// the answer, a path or null for a cancel.</summary>
    private void Special(JsonElement special)
    {
        if (special.TryGetProperty("type", out var type) && type.GetString() != "fileref_prompt") return;
        var mode = special.TryGetProperty("filemode", out var m) ? m.GetString() : "read";
        var kind = special.TryGetProperty("filetype", out var k) ? k.GetString() ?? "data" : "data";
        _asking = true;
        var process = _process;
        host.AskForFile(new FileAsk(mode != "read", kind), path =>
        {
            // An answer for an interpreter since stopped goes nowhere.
            if (!_asking || _process != process) return;
            _asking = false;
            Send(w =>
            {
                w.WriteString("type", "specialresponse");
                w.WriteNumber("gen", _gen);
                w.WriteString("response", "fileref_prompt");
                if (path is null) w.WriteNull("value");
                else w.WriteString("value", path);
            });
        });
    }

    public void Dispose()
    {
        _process?.Dispose();
        _sounds?.Dispose();
        _sounds = null;
    }
}
