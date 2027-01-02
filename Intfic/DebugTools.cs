using System.Text.Json;
using Srui;

namespace Lightspeed.Intfic;

/// <summary>A line of one of the debug tools' trees. What is inside is
/// asked for when the cursor gets here; until then there are as many
/// blank nodes in it as the game says there will be, so that the count is
/// heard and Right goes in. A blank one has no key.</summary>
internal sealed class DebugNode() : TreeNode<DebugNode>("")
{
    public string? Key { get; private set; }

    /// <summary>Whether its value can be changed.</summary>
    public bool Edits { get; private set; }

    /// <summary>Whether its children are what is inside it.</summary>
    public bool Opened { get; set; }

    public void Show(JsonElement node)
    {
        Key = node.GetProperty("key").GetString();
        Value = node.GetProperty("text").GetString();
        Edits = node.TryGetProperty("edits", out var edits) && edits.ValueKind == JsonValueKind.True;
        var count = node.TryGetProperty("count", out var c) && c.TryGetInt32(out var n) ? n : 0;
        // Those of an open one are about to be asked for again.
        if (Opened && Children.Count > 0) return;
        Opened = false;
        while (Children.Count > count) Children.RemoveAt(Children.Count - 1);
        while (Children.Count < count) Children.Add(new DebugNode());
    }

    /// <summary>Forget what is inside, to ask again next time.</summary>
    public void Close()
    {
        if (!Opened) return;
        Opened = Expanded = false;
        var count = Children.Count;
        Children.Clear();
        for (var i = 0; i < count; i++) Children.Add(new DebugNode());
    }
}

/// <summary>A tree that the game has the nodes of: ca, or CalmDialog's
/// dgserve. A thing is inside whatever
/// refers to it, so it can go round for ever, and only the way to the
/// cursor is kept.</summary>
internal sealed class DebugTree : TreeView<DebugNode>
{
    /// <summary>As long as SRUI's own.</summary>
    private const ulong TypingTimeoutMs = 400;

    private readonly Func<Action<Utf8JsonWriter>, Action<JsonElement>, bool> _send;
    private List<DebugNode> _nodes = [];
    // What has been typed, when, and where the cursor was before it: the
    // search is always from there, however far each letter has gone.
    private string _typed = "";
    private ulong _typedAt;
    private List<string> _from = [];
    private int _nth, _search;

    /// <param name="send">Ask ca something, and get its answer.</param>
    public DebugTree(IWidgetContainer parent, string name, Func<Action<Utf8JsonWriter>, Action<JsonElement>, bool> send)
        : base(parent, name, [], activateItems: true, showsExpansion: false)
    {
        _send = send;
        BindRoots(() => _nodes);
        // For when ca can't be asked, as in the middle of a turn: only the
        // room the cursor is in is sure to be here.
        TypeaheadScope = cursor => cursor.Parent?.Children ?? _nodes;
        Changed += () => { if (SelectedNode is { Opened: false } node) Open(node); };
    }

    private bool Ask(string what, string about, Action<JsonElement> done) => _send(w => w.WriteString(what, about), done);

    // ── Typing ──

    protected override bool OnInput(in InputEvent input)
    {
        if (input.Kind == InputKind.TypeChar && System.Text.Rune.IsValid((int)input.Ch) && SelectedNode is not null)
        {
            Find(input);
            return true;
        }
        ForgetTyping();
        return base.OnInput(input);
    }

    /// <summary>Start afresh from wherever the cursor is, and go nowhere
    /// for what was typed before.</summary>
    private void ForgetTyping()
    {
        _typed = "";
        _search++;
    }

    /// <summary>Go to the closest line that begins with what has been
    /// typed. ca looks, since most of the tree isn't here: beside where the
    /// cursor was, then inside, then further and further out. The same
    /// letter again goes on to the next.</summary>
    private void Find(InputEvent input)
    {
        var letter = char.ConvertFromUtf32((int)input.Ch).ToLowerInvariant();
        var cycling = _typed == letter;
        if (cycling) _nth++;
        else
        {
            if (_typed == "" || NowMs - Math.Min(NowMs, _typedAt) > TypingTimeoutMs)
            {
                _typed = "";
                _from = [.. Way().Select(node => node.Key ?? "")];
            }
            _typed += letter;
            _nth = 0;
        }
        _typedAt = NowMs;
        var search = ++_search;
        var text = _typed;
        if (text != letter && Fits(text)) { RereadItem(); return; }
        var asked = _send(w =>
        {
            w.WriteString("find", text);
            w.WriteNumber("nth", _nth);
            Keys(w, "among", _nodes.Select(node => node.Key ?? ""));
            Keys(w, "way", _from);
        }, reply =>
        {
            if (search != _search) return;
            if (reply.TryGetProperty("way", out var way)) Land([.. way.EnumerateArray().Select(key => key.GetString()!)], reply.GetProperty("levels"), text);
            else base.OnInput(input);
        });
        if (!asked) base.OnInput(input);
    }

    private static void Keys(Utf8JsonWriter w, string name, IEnumerable<string> keys)
    {
        w.WriteStartArray(name);
        foreach (var key in keys) w.WriteStringValue(key);
        w.WriteEndArray();
    }

    private bool Fits(string text) => SelectedNode?.Value is { } value
        && (value.StartsWith(text, StringComparison.OrdinalIgnoreCase) || value.TrimStart('(', '*', '~', '#', '@').StartsWith(text, StringComparison.OrdinalIgnoreCase));

    /// <summary>Make the way to what was found, and go there.</summary>
    private void Land(List<string> way, JsonElement levels, string text)
    {
        DebugNode? node = null;
        for (var i = 0; i < way.Count; i++)
        {
            node = (node?.Children ?? _nodes).Find(n => n.Key == way[i]);
            if (node is null) return;
            if (i < way.Count - 1) Fill(node, levels[i]);
        }
        // Found nowhere else: said again, so that the key isn't dead.
        if (node is null || node == SelectedNode)
        {
            if (Fits(text)) RereadItem();
            return;
        }
        SelectNode(node);
        // Forget what the search has left behind.
        var kept = Way();
        foreach (var level in kept.Select(n => n.Parent?.Children ?? _nodes).ToList())
            foreach (var other in level) if (!kept.Contains(other)) other.Close();
        Refresh();
        if (!node.Opened) Open(node);
    }

    /// <summary>Put these at the root, in place of all there was.</summary>
    public void Start(JsonElement nodes)
    {
        ForgetTyping();
        _nodes = [];
        Fill(null, nodes);
        if (SelectedNode is { } node) Open(node);
    }

    /// <summary>Ask again for the root, and for everything on the way to
    /// the cursor, which stays on its node if there still is one.</summary>
    public void Renew(string root, Action<JsonElement>? got = null) => Ask("open",root, reply =>
    {
        if (!reply.TryGetProperty("nodes", out var nodes)) return;
        got?.Invoke(reply);
        ForgetTyping();
        Fill(null, nodes);
        Follow(_nodes);
    });

    private void Open(DebugNode node)
    {
        if (node.Key is not { } key || node.Children.Count == 0) return;
        Ask("open",key, reply =>
        {
            // The cursor may have left, and the node with it, or the
            // node may be another one's now.
            if (node.Key != key || !Holds(node)) return;
            if (reply.TryGetProperty("nodes", out var nodes))
            {
                Fill(node, nodes);
                Follow(node.Children);
                return;
            }
            if (Way().Contains(node) && SelectedNode != node) SelectNode(node);
            node.Children.Clear();
            Refresh();
            if (IsFocused && DebugTools.Error(reply) is { } error) App.Announce(error);
        });
    }

    /// <summary>Go on down the way to the cursor, from the nodes just
    /// filled in.</summary>
    private void Follow(List<DebugNode> nodes)
    {
        if (Way().FirstOrDefault(nodes.Contains) is { } next) Open(next);
    }

    private bool Holds(DebugNode node)
    {
        for (; node.Parent is { } parent; node = parent) if (!parent.Children.Contains(node)) return false;
        return _nodes.Contains(node);
    }

    /// <summary>The cursor's node and each one it is inside, from the
    /// root down.</summary>
    private List<DebugNode> Way()
    {
        var way = new List<DebugNode>();
        for (var node = SelectedNode; node is not null; node = node.Parent) way.Insert(0, node);
        return way;
    }

    private void Fill(DebugNode? parent, JsonElement given)
    {
        var way = Way();
        var nodes = parent?.Children ?? _nodes;
        var at = nodes.FindIndex(way.Contains);
        var old = new Dictionary<string, DebugNode>();
        foreach (var node in nodes) if (node.Key is { } key) old.TryAdd(key, node);
        var next = new List<DebugNode>();
        foreach (var each in given.EnumerateArray())
        {
            if (!old.Remove(each.GetProperty("key").GetString()!, out var node))
                node = next.Count < nodes.Count && nodes[next.Count].Key is null ? nodes[next.Count] : new DebugNode();
            if (!way.Contains(node)) node.Close();
            node.Show(each);
            next.Add(node);
        }
        // What the cursor was on or inside has gone: the next one along.
        var lost = at >= 0 && !next.Contains(nodes[at]);
        nodes.Clear();
        nodes.AddRange(next);
        if (parent is not null) parent.Opened = true;
        Refresh();
        if (!lost) return;
        if (next.Count > 0) SelectNode(next[Math.Min(at, next.Count - 1)]);
        else if (parent is not null) SelectNode(parent);
    }
}

/// <summary>The debug tools of CalmAdventure and CalmDialog, after the console, popped
/// up and packed away with Ctrl+D: the Information Changer, a tree of
/// everything in the game and every pattern, whose values can be changed;
/// the Opcode Log, a tree of what the last turn did; the Mock Command
/// Parser, which says how a line would be read; and the Executor, which runs one in any group. ca has all of the answers
/// (its src/debug.rs), and is asked between turns. For a CalmDialog game they
/// are dgserve's (src/inspect.c), which has no groups, and whose log is of
/// queries. A Z-machine or Glulx game has the Information Changer alone, and its
/// answers are our Bocfel's or Git's (native\inspect\inspect.hpp).</summary>
internal sealed class DebugTools
{
    private readonly SruiApp _app;
    private readonly Func<StoryWorld?> _story;
    private readonly Func<bool> _busy, _retype;
    private readonly Group _group;
    private readonly DebugTree _changer, _log, _readings;
    private readonly TryBox _parser, _code;
    private readonly ListBox _groups;
    private readonly EditBox _returned, _returnedLines;
    private bool _editing;

    /// <summary>The languages they work with, to say.</summary>
    public static string Games => CalmDialogLanguage.IsHere ? "CalmAdventure or CalmDialog" : "CalmAdventure";

    /// <summary>The same, of the Information Changer.</summary>
    public static string ChangerGames => CalmDialogLanguage.IsHere ? "CalmAdventure, CalmDialog, Z-machine, or Glulx" : "CalmAdventure, Z-machine, or Glulx";

    /// <summary>Whether the game is a CalmDialog one.</summary>
    public Func<bool> IsDialog { get; init; } = () => false;

    /// <summary>Whether the game is a Z-machine or Glulx one, which has only the
    /// Information Changer.</summary>
    public Func<bool> ChangerOnly { get; init; } = () => false;

    /// <summary>All that source can have in it. It isn't a group, and is
    /// always first in the list, whatever groups a game has.</summary>
    private const string Source = "phrase + declaration";
    // The groups in the list, and the one last chosen, which another game
    // or build may not have. Until one is, it is the first.
    private List<string> _names = [Source];
    private string _wanted = "";

    /// <param name="busy">Whether a dialog of someone else's is open.</param>
    /// <param name="retype">Whether auto retype is on, and so whether the
    /// Executor keeps a line that has run.</param>
    public DebugTools(SruiApp app, Func<StoryWorld?> story, Func<bool> busy, Func<bool> retype)
    {
        (_app, _story, _busy, _retype) = (app, story, busy, retype);
        _group = new Group(app, null) { Hidden = true };
        _changer = new DebugTree(_group, "Information Changer", Send);
        _changer.Activated += Edit;
        _log = new DebugTree(_group, "Opcode Log", Send);
        _parser = new TryBox(_group, "Mock Command Parser")
        { Description = "Find out how the game would read a command, without playing it" };
        _readings = new DebugTree(_group, "Readings", Send) { Hidden = true };
        _parser.Activated += () => Try(_parser.Text);
        _code = new TryBox(_group, "Executor");
        _groups = new ListBox(_group, "Group", _names);
        _groups.Changed += () => _wanted = _names.ElementAtOrDefault(_groups.SelectedIndex) ?? "";
        _returned = new EditBox(_group, "Returned") { ReadOnly = true, Hidden = true };
        _returnedLines = new EditBox(_group, "Returned", multiline: true) { ReadOnly = true, Hidden = true };
        _code.Activated += () => Execute(_code.Text);
    }

    /// <summary>A CalmDialog game started without the tools is a Glulx one,
    /// which can't be asked anything.</summary>
    private string NoGame => IsDialog() ? "Press F5 to start your game with the debug tools." : "No game is running.";

    private const string Typing = "Type the start of a name to go to the closest one, wherever it is. The same letter again goes on to the next.\n"
        + "Enter changes a value. A change counts as a turn, so you can type undo to take it back.";
    private const string Running = "Enter runs this line in the game that is being played. If it changes anything, that counts as a turn, so you can type undo to take it back.\n"
        + "The box is cleared once the line has run, unless auto retype is on. Control+Enter turns that on and off.\n";

    /// <summary>Call everything what the game's language does.</summary>
    private void Name()
    {
        var dialog = IsDialog();
        var only = ChangerOnly();
        _log.Name = dialog ? "Query Log" : "Opcode Log";
        _log.Hidden = _parser.Hidden = _code.Hidden = only;
        _groups.Hidden = dialog || only;
        if (only)
        {
            _readings.Hidden = _returned.Hidden = _returnedLines.Hidden = true;
            _changer.KeyHelp = "This is the memory of your game, its variables, its objects, each inside whatever it is in, and its arrays. A game that you didn't compile here can't say what its variables and arrays are called, so some of them might be missing or only have numbers.\n"
                + "Right Arrow goes into something, and Left Arrow comes back out. In an object are what it holds, then its properties, its attributes, and its size. Each percentage is of whatever the line is inside, or of the limit, if the line says one. Those of variables, objects, and sizes are of the whole game.\n"
                + "Type the start of a name to go to the closest one, wherever it is. The same letter again goes on to the next.\n"
                + "Enter changes a variable, a property, an attribute, or part of an array, or moves an object. A value can be a number, a word in quotes that the game knows, or the name that your source has for an object, a routine, or an array. The change goes straight into memory, so none of the game's own rules run, and undo won't take back the change alone.";
            return;
        }
        _changer.KeyHelp = (dialog
            ? "This is everything in your game: its global variables and flags, and then its objects, each inside whatever it is in.\n"
                + "Right Arrow goes into something, and Left Arrow comes back out. In an object are its variables, the flags that are true, and what is in it. Then its traits, which can't change, and what it could have but hasn't. An object is also inside whatever has it as a value, so you can keep going for as long as you like.\n"
            : "This is everything in your game: the Variable Pile, which is every variable, all of them global; its objects, each inside the class it belongs to; and the Pattern Pile, which is every pattern that a def has made.\n"
                + "Right Arrow goes into something, and Left Arrow comes back out. An object or a pattern is also inside whatever refers to it, so you can keep going for as long as you like.\n")
            + Typing;
        _log.KeyHelp = dialog
            ? "This is what your last turn did. Each line is a query, as it was when it succeeded, or as it was asked if it didn't, with the line of the rule that answered it. One that was stopped was ended by a stop, and one that is waiting hasn't finished, because the game wants input.\n"
                + "Right Arrow goes into one, to what its rule did. If more than one rule was tried, they are each there. Left Arrow comes back out."
            : "This is what your last turn did. Each line is a pattern that was deployed, and what it returned.\n"
                + "Right Arrow goes into one. Holes is what its holes were filled with, and deployed is the patterns it deployed itself. Opcodes is every step it took, for when you need to know exactly what the machine did. Left Arrow comes back out.";
        _code.KeyHelp = Running + (dialog
            ? "It can be a query, and you get back what it was when it succeeded, so (current room $X) says which room that is. Put a star before it for every answer. Or it can be anything else you could write in a rule, such as (now) ~(#door is locked), or (try [look])."
            : "The line is read with the patterns of the group that you choose in the list after this. Phrase + declaration is anything you could write in your source, so you can add an object or a def as well as run ordinary code. Phrase is ordinary code alone, and command is what a player could type.");
    }

    public bool Shown => !_group.Hidden;

    public Widget Changer => _changer;
    public Widget Parser => _parser;
    public Widget Executor => _code;

    /// <summary>Whether the dialog that changes a value is open.</summary>
    public bool InDialog => _editing;

    public void PopUp()
    {
        _group.Hidden = false;
        Name();
        Renew();
    }

    public void PackAway() => _group.Hidden = true;

    /// <summary>The story has moved on, or been changed.</summary>
    public void Renew()
    {
        if (!Shown) return;
        Name();
        var only = ChangerOnly();
        _changer.Renew("root", reply => _changer.Description = only || Is(reply, "whole") ? ""
            : "The Pattern Pile might be incomplete, because this game wasn't compiled with the debug tools open");
        if (only) return;
        Ask("open", "turn", reply =>
        {
            if (!reply.TryGetProperty("nodes", out var nodes)) return;
            _log.Description = Is(reply, "full") ? "The turn was too long to log all of it" : "";
            _log.Start(nodes);
        });
        Send(w => w.WriteBoolean("groups", true), reply =>
        {
            if (!reply.TryGetProperty("groups", out var groups)) return;
            _code.Description = Is(reply, "whole") ? "" : "This can't run ordinary code, because this game wasn't compiled with the debug tools open";
            List<string> names = [Source, .. groups.EnumerateArray().Select(name => name.GetString()!).Where(name => name != Source)];
            if (names.SequenceEqual(_names)) return;
            _names = names;
            _groups.SetItems(names);
            _groups.SelectedIndex = Math.Max(0, names.IndexOf(_wanted));
        });
    }

    internal static string? Error(JsonElement reply) => reply.TryGetProperty("error", out var error) ? error.GetString() : null;

    private static bool Is(JsonElement reply, string name) => reply.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private bool Send(Action<Utf8JsonWriter> body, Action<JsonElement> done) => _story()?.Debug(body, done) == true;

    private bool Ask(string what, string about, Action<JsonElement> done) => Send(w => w.WriteString(what, about), done);

    private void Try(string line)
    {
        if (line.Trim().Length == 0) return;
        var asked = Ask("read", line, reply =>
        {
            if (Error(reply) is { } error) { _app.Announce(error); return; }
            var nodes = reply.GetProperty("nodes");
            _readings.Hidden = nodes.GetArrayLength() == 0;
            _readings.Start(nodes);
            foreach (var node in nodes.EnumerateArray()) _app.Announce(node.GetProperty("text").GetString()!);
        });
        if (!asked) _app.Announce(NoGame);
    }

    /// <summary>Run a line in the chosen group. What it prints goes to
    /// the console, which says it, so what it returned is only said when
    /// it printed nothing.</summary>
    private void Execute(string line)
    {
        if (line.Trim().Length == 0) return;
        var asked = Send(w =>
        {
            w.WriteString("execute", line);
            w.WriteString("group", _names.ElementAtOrDefault(_groups.SelectedIndex) ?? Source);
        }, reply =>
        {
            if (Error(reply) is { } error) { _app.Announce(error); return; }
            var returned = reply.GetProperty("text").GetString() ?? "";
            var several = returned.Contains('\n');
            (several ? _returnedLines : _returned).Text = returned;
            _returned.Hidden = several || returned.Length == 0;
            _returnedLines.Hidden = !several;
            // One that went wrong is kept, to be put right, and so is
            // anything typed since.
            if (!_retype() && _code.Text == line)
            {
                _code.Text = "";
                _code.Suppress(Fields.Value, Fields.SelectedText);
            }
            if (!Is(reply, "said")) _app.Announce(returned.Length == 0 ? "Done." : returned);
        });
        if (!asked) _app.Announce(NoGame);
    }

    // ── Changing a value ──

    private void Edit()
    {
        if (_changer.SelectedNode is not { Key: { } key } node) return;
        if (!node.Edits) { _app.Announce("This can't be changed."); return; }
        var asked = Ask("edit", key, reply =>
        {
            if (_editing || _busy()) return;
            if (Error(reply) is { } error) _app.Announce(error);
            else EditDialog(node, key, reply);
        });
        if (!asked) _app.Announce(NoGame);
    }

    private void EditDialog(DebugNode node, string key, JsonElement value)
    {
        var text = value.GetProperty("text").GetString() ?? "";
        var type = value.GetProperty("is").GetString();
        List<string> types = [.. value.GetProperty("types").EnumerateArray().Select(t => t.GetString()!)];
        List<(long Id, string Name)> objects = [.. value.GetProperty("objects").EnumerateArray()
            .Select(t => (t.GetProperty("id").GetInt64(), t.GetProperty("name").GetString()!))];
        long? held = value.TryGetProperty("object", out var now) && now.ValueKind == JsonValueKind.Number && now.TryGetInt64(out var id) ? id : null;
        // One that can only be an object, or nothing, is chosen and never typed.
        var chosen = type == "object" || !types.Contains("text") && !types.Contains("list");

        _editing = true;
        var dialog = _app.OpenDialog();
        dialog.Closed += () => _editing = false;
        var line = new EditBox(dialog, "Value", text.Contains('\n') ? "" : text) { SelectAllOnFocus = true };
        var lines = new EditBox(dialog, "Value", text, multiline: true);
        var list = new ListBox(dialog, value.TryGetProperty("label", out var label) ? label.GetString() ?? "Value" : "Value", [.. objects.Select(o => o.Name)]);
        list.SelectedIndex = objects.FindIndex(o => o.Id == held) is >= 0 and var at ? at : objects.Count > 0 ? 0 : -1;
        var kinds = new ListBox(dialog, "Type", [.. types.Select(t => string.Concat(t[..1].ToUpperInvariant(), t.AsSpan(1)))])
        { Description = "Automatic works out the type from the value", Hidden = types.Count == 1 };
        var save = new Button(dialog, "Save");
        var cancel = new Button(dialog, "Cancel");

        // Which of the three the value is in, as the type is changed.
        var several = text.Contains('\n') || type == "list";
        string Kind() => types[Math.Clamp(kinds.SelectedIndex, 0, types.Count - 1)];
        void Arrange()
        {
            var kind = Kind();
            var picks = kind == "object" || kind == "automatic" && chosen;
            var wide = !picks && (several || kind == "list");
            if (wide && lines.Hidden && !line.Hidden) lines.Text = line.Text;
            list.Hidden = !picks || kind == "nothing";
            lines.Hidden = !wide || kind == "nothing";
            line.Hidden = picks || wide || kind == "nothing";
        }
        lines.Hidden = !several;
        Arrange();
        kinds.Changed += Arrange;

        save.Activated += () =>
        {
            var kind = Kind();
            var picked = !list.Hidden && list.SelectedIndex >= 0 && list.SelectedIndex < objects.Count ? objects[list.SelectedIndex] : default((long Id, string Name)?);
            var typed = (lines.Hidden ? line.Text : lines.Text).ReplaceLineEndings("\n");
            var sent = _story()?.Debug(w =>
            {
                w.WriteString("set", key);
                w.WriteString("as", picked is null ? kind : "object");
                if (picked is { } to) w.WriteNumber("object", to.Id);
                else w.WriteString("value", typed);
            }, reply =>
            {
                if (Error(reply) is { } error) { _app.Announce(error); return; }
                // Read as the dialog closes, before the tree is asked for.
                if (node.Key == key) node.Value = reply.GetProperty("text").GetString();
                dialog.Close();
                // The others say so with an update.
                if (Is(reply, "changed")) Renew();
            });
            if (sent != true) _app.Announce(NoGame);
        };
        cancel.Activated += dialog.Close;
        _app.SetPrimary(save);
        _app.SetCancel(cancel);
        (!list.Hidden ? list : !lines.Hidden ? lines : (Widget)line).Focus();
        dialog.AnnounceOpened();
    }

    /// <summary>A box whose Enter is what it is for.</summary>
    private sealed class TryBox(IWidgetContainer parent, string name) : EditBox(parent, name)
    {
        public override bool ReservesKey(KeyCombo combo) => combo == KeyCombo.Plain(Key.Enter) || base.ReservesKey(combo);

        protected override bool OnInput(in InputEvent input)
        {
            if (input.Kind != InputKind.Activate) return base.OnInput(input);
            PostActivated();
            return true;
        }
    }
}
