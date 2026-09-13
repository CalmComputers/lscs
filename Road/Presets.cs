using Srui;

namespace Lightspeed.Road;

/// <summary>The preset shelf: machines by name. The built-in half is
/// compiled once, from scripts run against a scratch world - so its
/// counts are always the optimizer's truth - and the saved half is a
/// folder of .rm files, one per preset, written by keep and deleted
/// from the shelf. What the user sees is the union, a saved name
/// shadowing a built-in one.</summary>
internal static class Presets
{
    private static IReadOnlyList<(string Name, MachineDoc Doc)>? _builtIn;

    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Lightspeed", "road", "presets");

    private static readonly (string Name, string[] Script)[] BuiltInScripts =
    {
        ("adder", new[] { "collapse + as adder" }),
        ("subtractor", new[] { "collapse - as subtractor" }),
        ("multiplier", new[] { "collapse * as multiplier" }),
        ("divider", new[] { "collapse / as divider" }),
        ("comparator", new[] { "collapse > as comparator" }),
        ("inverter", new[] { "collapse not as inverter" }),
        ("latch", new[]
        {
            "sx = -1",
            "rx = -1",
            "make nand p",
            "make nand q",
            "link sx to p.ia",
            "link rx to q.ia",
            "link p to q.ib",
            "link q to p.ib",
            "z",
            "z",
            "fuse p with q as latch",
        }),
    };

    public static IReadOnlyList<(string Name, MachineDoc Doc)> BuiltIn()
    {
        if (_builtIn is not null)
            return _builtIn;
        var list = new List<(string, MachineDoc)>();
        foreach (var (name, script) in BuiltInScripts)
        {
            var world = new World();
            foreach (var line in script)
                world.Run(line);
            var (doc, _) = world.ExportMachine(name, "Export");
            if (doc is not null)
                list.Add((name, doc));
        }
        return _builtIn = list;
    }

    /// <summary>The shelf: built-ins, then the folder's .rm files by
    /// name. A file that does not read as a machine is left off.</summary>
    public static List<PresetItem> Shelf(string root)
    {
        var byKey = new Dictionary<string, PresetItem>();
        var order = new List<string>();
        foreach (var (name, doc) in BuiltIn())
        {
            var key = name.ToLowerInvariant();
            byKey[key] = new PresetItem(name, doc, null);
            order.Add(key);
        }
        if (Directory.Exists(root))
            foreach (var path in Directory.GetFiles(root, "*.rm")
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var (doc, _) = MachineStore.Open(path);
                if (doc is null)
                    continue;
                var name = Path.GetFileNameWithoutExtension(path);
                var key = name.ToLowerInvariant();
                if (!byKey.ContainsKey(key))
                    order.Add(key);
                byKey[key] = new PresetItem(name, doc, path);
            }
        return order.Select(key => byKey[key]).ToList();
    }
}

/// <summary>A shelf line: "adder, 571 nands", the saved ones saying
/// so.</summary>
internal sealed partial class PresetItem : Element
{
    public PresetItem(string name, MachineDoc doc, string? path)
    {
        Name = name;
        Doc = doc;
        Path = path;
    }

    public string Name { get; }

    public MachineDoc Doc { get; }

    /// <summary>The file behind a saved preset; null for a
    /// built-in.</summary>
    public string? Path { get; }

    [Field]
    public string Value
    {
        get
        {
            var nands = MachineStore.GateCount(Doc.Circuit);
            return $"{Name}, {nands} {(nands == 1 ? "nand" : "nands")}"
                + (Path is null ? "" : ", saved");
        }
    }
}
