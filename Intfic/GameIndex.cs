using System.Text.Json;
using Srui;

namespace Lightspeed.Intfic;

/// <summary>A line of a source file, counted from 1.</summary>
internal readonly record struct Place(string File, int Line);

/// <summary>A line of the index, and where in the source it comes from.</summary>
internal sealed class IndexNode(string text, Place? at = null) : TreeNode<IndexNode>(text)
{
    public Place? At => at;
}

/// <summary>What Inform knows about a game that it has compiled: its
/// world, actions, rules, kinds and scenes. Inform writes it as JSON
/// (-index-data, which is our fork's; the format is described in its
/// inter\index-module\Chapter 3\Index Data.w), and this makes a tree of
/// it. Whatever the game has nothing of is left out.</summary>
internal sealed partial class GameIndex
{
    private readonly JsonElement _data;
    private readonly string[] _files;

    /// <summary>The tree, a root for each part.</summary>
    public IReadOnlyList<IndexNode> Roots { get; }

    /// <summary>Every file that something in the game comes from.</summary>
    public IReadOnlyList<string> Files => _files;

    private GameIndex(JsonElement data)
    {
        _data = data;
        _files = [.. All(data, "files").Select(f => Path.GetFullPath(f.GetString()!))];
        Roots = [.. new[] { World(), Actions(), Rules(), Kinds(), Scenes() }.Where(root => root.IsBranch)];
    }

    /// <summary>The index in a file, or null when there is none that can
    /// be read.</summary>
    public static GameIndex? Load(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            return new GameIndex(document.RootElement.Clone());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    // ── The data ──

    private static IEnumerable<JsonElement> All(JsonElement of, string name) =>
        of.TryGetProperty(name, out var all) && all.ValueKind == JsonValueKind.Array ? all.EnumerateArray() : [];

    private static string? Text(JsonElement of, string name) => of.TryGetProperty(name, out var text) ? text.GetString() : null;
    private static int? Number(JsonElement of, string name) => of.TryGetProperty(name, out var number) ? number.GetInt32() : null;
    private static bool Is(JsonElement of, string name) => of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private Place? At(JsonElement of, string name = "at") =>
        of.TryGetProperty(name, out var at) && at[0].GetInt32() is var file && file < _files.Length ? new Place(_files[file], at[1].GetInt32()) : null;

    private static IndexNode Branch(string text, IEnumerable<IndexNode> children, Place? at = null)
    {
        var node = new IndexNode(text, at);
        node.Children.AddRange(children);
        return node;
    }

    private static string Join(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrEmpty(p)));

    /// <summary>A branch of properties, a line to each, or nothing where
    /// there are none.</summary>
    private static IEnumerable<IndexNode> Properties(string? text, Func<string, bool>? wanted = null, Place? at = null)
    {
        var lines = (text ?? "").Split('\n').Select(l => l.Replace(" ;", ";", StringComparison.Ordinal).TrimEnd('.'))
            .Where(l => l.Length > 0 && wanted?.Invoke(l) != false).ToList();
        return lines.Count == 0 ? [] : [Branch("Properties", lines.Select(l => new IndexNode(l, at)))];
    }

    /// <summary>Whether something is from the game, or an extension the
    /// author found for it, and not from what every game has.</summary>
    private static bool Mine(Place? at) => at is { } place && !place.File.Contains(@"\Internal\Extensions\", StringComparison.OrdinalIgnoreCase);

    private static bool Mine(IndexNode node) => Mine(node.At) || node.Children.Exists(Mine);

    private readonly Dictionary<string, string[]> _texts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where a named constant is from. Inform often has that
    /// wrong, so it has to be named there.</summary>
    private Place? Checked(JsonElement of)
    {
        if (At(of) is not { } at || Text(of, "name") is not { } name) return null;
        if (!_texts.TryGetValue(at.File, out var lines))
        {
            try { lines = File.ReadAllLines(at.File); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { lines = []; }
            _texts[at.File] = lines;
        }
        return lines.Skip(at.Line - 1).Take(3).Any(l => l.Contains(name, StringComparison.OrdinalIgnoreCase)) ? at : null;
    }

    /// <summary>The first letter as a capital, as the start of a line.</summary>
    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    // ── The world ──

    /// <summary>Regions with their rooms in them, rooms with what is in
    /// them, and so on in, as the game starts.</summary>
    private IndexNode World()
    {
        var objects = All(_data, "objects").ToDictionary(o => o.GetProperty("id").GetInt32());
        string NameOf(int id) => objects.TryGetValue(id, out var o) ? Text(o, "name") ?? "" : "";
        var start = objects.Values.Where(o => Is(o, "start")).Select(o => Number(o, "id")).FirstOrDefault();
        var inside = objects.Values.ToLookup(o => Number(o, "in") ?? (Is(o, "player") ? start : null));

        IndexNode Show(JsonElement o)
        {
            var id = Number(o, "id");
            // The plain kinds go without saying: a room is in the world or
            // a region, and what is in it is a thing.
            var kind = Text(o, "kind");
            if (kind is "room" or "thing" || kind == "yourself") kind = null;
            var how = Text(o, "how") switch { "part of" => "part", "worn by" => "worn", _ => null };
            var node = new IndexNode(Join(Text(o, "name"), kind, how, Is(o, "start") ? "start" : null), At(o));
            if (Is(o, "region"))
                node.Children.AddRange(objects.Values.Where(r => (Is(r, "room") || Is(r, "region")) && Number(r, "within") == id).Select(Show));
            foreach (var exit in All(o, "exits"))
            {
                var to = Number(exit, "to") ?? -1;
                var through = "";
                if (objects.TryGetValue(to, out var door) && Is(door, "door"))
                {
                    through = $", through {NameOf(to)}";
                    to = All(door, "sides").Select(s => s.GetInt32()).FirstOrDefault(s => s != id, to);
                }
                node.Children.Add(new IndexNode($"{NameOf(Number(exit, "direction") ?? -1)} to {NameOf(to)}{through}", At(exit)));
            }
            if (Is(o, "room"))
                node.Children.AddRange(objects.Values.Where(d => Is(d, "door") && All(d, "sides").Any(s => s.GetInt32() == id)).Select(Show));
            node.Children.AddRange(inside[id].Select(Show));
            node.Children.AddRange(All(o, "backdrops").Select(b => b.GetInt32()).Where(objects.ContainsKey).Select(b => Show(objects[b])));
            // What the tree says already goes without saying again.
            var name = $"printed name: \"{Text(o, "name")}\"";
            node.Children.AddRange(Properties(Text(o, "properties"), p => p != name && !p.StartsWith("map region: ", StringComparison.Ordinal)));
            return node;
        }

        var world = new IndexNode("World");
        world.Children.AddRange(objects.Values.Where(o => (Is(o, "room") || Is(o, "region")) && Number(o, "within") is null).Select(Show));
        void Loose(string name, Func<JsonElement, bool> which)
        {
            if (objects.Values.Where(which).Select(Show).ToList() is { Count: > 0 } nodes) world.Children.Add(Branch(name, nodes));
        }
        Loose("Everywhere", o => Is(o, "everywhere"));
        var present = objects.Values.SelectMany(o => All(o, "backdrops")).Select(b => b.GetInt32()).ToHashSet();
        Loose("Nowhere", o => Is(o, "thing") && !Is(o, "everywhere") && Number(o, "in") is null && !(Is(o, "player") && start is not null)
            && !All(o, "sides").Any() && !present.Contains(Number(o, "id") ?? -1));
        return world;
    }

    // ── Rules ──

    /// <summary>A rule: by its name, or by when it applies and what it
    /// starts with. In it are what else has to be so, and what it can
    /// say.</summary>
    private IndexNode Rule(JsonElement rule)
    {
        var during = Text(rule, "during") is { } scene ? $"during {scene}" : null;
        var when = string.Join(' ', new[] { Text(rule, "name") ?? Text(rule, "for"), during }.OfType<string>());
        var node = new IndexNode(string.Join(": ", new[] { when, Text(rule, "name") is null ? Text(rule, "first") : null }.Where(s => !string.IsNullOrEmpty(s))), At(rule));
        node.Children.AddRange(All(rule, "conditions").Select(c => new IndexNode(Text(c, "text") ?? "", At(c))));
        node.Children.AddRange(All(rule, "responses").Select(r => new IndexNode($"{Text(r, "letter")}: {Text(r, "text")}", At(rule))));
        return node;
    }

    private IEnumerable<IndexNode> RulesIn(JsonElement of, string name) => All(of, name).Select(Rule);

    /// <summary>Every rulebook with something in it, and every activity.
    /// The ones the author has added to are first.</summary>
    private IndexNode Rules()
    {
        var rules = new IndexNode("Rules");
        const string rulebook = " rulebook";
        foreach (var book in All(_data, "rulebooks"))
        {
            var children = RulesIn(book, "rules").ToList();
            var name = Text(book, "name") ?? "";
            if (name.EndsWith(rulebook, StringComparison.Ordinal)) name = name[..^rulebook.Length];
            if (children.Count > 0) rules.Children.Add(Branch(Capital(name), children, At(book)));
        }
        MineFirst(rules);
        var activities = new IndexNode("Activities");
        foreach (var activity in All(_data, "activities"))
        {
            var stages = new[] { "before", "for", "after" }.Select(stage => Branch(Capital(stage), RulesIn(activity, stage))).Where(s => s.IsBranch).ToList();
            if (stages.Count > 0) activities.Children.Add(Branch(Capital(Text(activity, "name") ?? ""), stages, At(activity)));
        }
        MineFirst(activities);
        if (activities.IsBranch) rules.Children.Add(activities);
        var events = All(_data, "events").Select(e => new IndexNode(Text(e, "name") ?? "", At(e))).ToList();
        if (events.Count > 0) rules.Children.Add(Branch("Timed events", events));
        return rules;
    }

    private static void MineFirst(IndexNode node)
    {
        List<IndexNode> ordered = [.. node.Children.OrderBy(n => !Mine(n))];
        node.Children.Clear();
        node.Children.AddRange(ordered);
    }

    // ── Actions ──

    /// <summary>The game's own actions, then those of each extension, in
    /// its groups. In an action are the commands for it, and its rules, in
    /// the order they are followed.</summary>
    private IndexNode Actions()
    {
        const string from = "From the extension ";
        var actions = new IndexNode("Actions");
        foreach (var area in All(_data, "actions").GroupBy(a => Text(a, "area") ?? "").OrderBy(a => a.Key.StartsWith(from, StringComparison.Ordinal)))
        {
            if (!area.Key.StartsWith(from, StringComparison.Ordinal)) { actions.Children.AddRange(area.Select(Action)); continue; }
            var node = new IndexNode(area.Key[from.Length..]);
            foreach (var group in area.GroupBy(a => Text(a, "group") ?? ""))
            {
                if (group.Key.Length == 0) node.Children.AddRange(group.Select(Action));
                else node.Children.Add(Branch(group.Key, group.Select(Action)));
            }
            actions.Children.Add(node);
        }
        return actions;
    }

    private IndexNode Action(JsonElement action)
    {
        var node = new IndexNode(Join(Text(action, "name"), Is(action, "outOfWorld") ? "out of world" : null), At(action));
        node.Children.AddRange(All(action, "commands").Select(c => new IndexNode(Text(c, "text") + (Is(c, "reversed") ? ", reversed" : ""), At(c))));
        node.Children.AddRange(All(action, "stages").Select(s => Branch(Text(s, "name") ?? "", RulesIn(s, "rules"))));
        if (All(action, "variables").Select(v => new IndexNode(Join(Text(v, "name"), Text(v, "kind")), At(v))).ToList() is { Count: > 0 } variables)
            node.Children.Add(Branch("Variables", variables));
        if (Text(action, "about") is { } about) node.Children.Add(new IndexNode(about, At(action)));
        return node;
    }

    // ── Kinds ──

    /// <summary>The kinds of object, each inside the one it is a kind of,
    /// with what there is of it, and then the kinds of value.</summary>
    private IndexNode Kinds()
    {
        var kinds = All(_data, "kinds").ToList();
        var ofKind = All(_data, "objects").Select(o => (Of: o, At: At(o))).Concat(All(_data, "values").Select(v => (Of: v, At: Checked(v))))
            .ToLookup(o => Text(o.Of, "kind"), o => new IndexNode(Text(o.Of, "name") ?? "", o.At));
        IndexNode Show(int index)
        {
            var kind = kinds[index];
            var name = Text(kind, "name") ?? "";
            var node = new IndexNode(name, At(kind));
            node.Children.AddRange(Under(index));
            node.Children.AddRange(ofKind[name]);
            node.Children.AddRange(Properties(Text(kind, "brief"), at: At(kind)));
            return node;
        }
        IEnumerable<IndexNode> Under(int super) => Enumerable.Range(0, kinds.Count).Where(i => Number(kinds[i], "super") == super).Select(Show);

        // Object itself is what all of the first ones are kinds of. The
        // abstract ones are Inform's own business, mostly.
        var top = Enumerable.Range(0, kinds.Count).Where(i => Is(kinds[i], "object") && !(Number(kinds[i], "super") is { } super && Is(kinds[super], "object")))
            .OrderBy(i => Text(kinds[i], "name") switch { "room" => 0, "thing" => 1, "abstract object" => 3, _ => 2 });
        var root = new IndexNode("Kinds");
        root.Children.AddRange(top.Select(Show));
        // One with a K in its name, as in "list of K", is for making others.
        root.Children.AddRange(Enumerable.Range(0, kinds.Count).Where(i => !Is(kinds[i], "object") && !Is(kinds[i], "hidden")
            && Text(kinds[i], "name") is { Length: > 0 } name && name != "object" && !name.Split(' ').Contains("K"))
            .OrderBy(i => !Mine(At(kinds[i]))).Select(Show));
        return root;
    }

    // ── Scenes ──

    /// <summary>When each scene begins and ends, and the rules for when it
    /// does.</summary>
    private IndexNode Scenes()
    {
        var scenes = new IndexNode("Scenes");
        foreach (var scene in All(_data, "scenes").Where(s => !Is(s, "entireGame")))
        {
            var node = new IndexNode(Join(Text(scene, "name"), Is(scene, "recurs") ? "recurring" : null), At(scene));
            var first = true;
            foreach (var end in All(scene, "ends"))
            {
                var name = Capital(Text(end, "name") ?? "");
                var rules = RulesIn(end, "rules").ToList();
                var before = node.Children.Count;
                if (first && Is(scene, "starts")) node.Children.Add(new IndexNode($"{name} when play begins", At(scene)));
                if (Text(end, "when") is { } when) node.Children.Add(new IndexNode($"{name} when {when}", At(end)));
                foreach (var link in All(end, "links"))
                    node.Children.Add(new IndexNode($"{name} when {Text(link, "scene")} {Text(link, "endName")}", At(link)));
                if (node.Children.Count == before) node.Children.Add(new IndexNode($"Never {name.ToLowerInvariant()}"));
                // The rules are for this end, however it comes about.
                if (rules.Count > 0) node.Children.Add(Branch($"When it {name.ToLowerInvariant()}", rules));
                first = false;
            }
            scenes.Children.Add(node);
        }
        return scenes;
    }
}

/// <summary>The index of the Inform 7 game being written, after the
/// console, popped up and packed away with Ctrl+D. It is of the last
/// build that worked, and is made again after each.</summary>
internal sealed class IndexTree : TreeView<IndexNode>
{
    /// <param name="go">Go to where a line comes from.</param>
    public IndexTree(IWidgetContainer parent, Action<Place> go) : base(parent, "Index", [], activateItems: true, showsExpansion: false)
    {
        Hidden = true;
        KeyHelp = "This is everything in your game, as of the last time it compiled: its rooms and what is in them, its actions, rules, and kinds, and its scenes.\n"
            + "Right Arrow goes into something, and Left Arrow comes back out. In an action are the commands for it, and then every rule for it, in the order that Inform follows them.\n"
            + "Enter goes to the line of the source that something comes from. If that is in an extension that isn't one of your files, such as the Standard Rules, it opens to read, and Escape comes back here.\n"
            + "Type the start of a name to go to the closest one, wherever it is. The same letter again goes on to the next.";
        Activated += () =>
        {
            if (SelectedNode is not { } node) return;
            if (node.At is { } at) go(at);
            else App.Announce("This isn't from one line of the source.");
        };
    }

    /// <summary>Show another build's index, with the cursor on what it was
    /// on, or on the closest thing around that which is still there.</summary>
    public void Show(GameIndex index)
    {
        var way = new List<string>();
        for (var node = SelectedNode; node is not null; node = node.Parent) way.Insert(0, node.Value ?? "");
        SetRoots(index.Roots);
        IndexNode? found = null;
        foreach (var text in way)
        {
            var among = found?.Children ?? index.Roots;
            // It may be another kind of thing now, but have the same name.
            if ((among.FirstOrDefault(n => n.Value == text) ?? among.FirstOrDefault(n => NameIn(n.Value) == NameIn(text))) is not { } next) break;
            found = next;
        }
        if (found is not null) SelectNode(found);
    }

    private static string? NameIn(string? text) => text?.Split(',')[0];
}
