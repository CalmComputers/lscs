using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Lightspeed.Intfic;

/// <summary>What the things in a game are called in its source, for the
/// Information Changer. Inform 6 tells all it knows of a game in a debug file, of
/// many megabytes. What is needed of that is kept beside the story, a line for
/// each thing, for the interpreter to read (native\inspect\inspect.hpp).</summary>
internal static partial class GameNames
{
    /// <summary>Where a story's names are.</summary>
    public static string Beside(string story) => story + ".names";

    /// <summary>The path of the debug file, which Inform would otherwise put in
    /// the folder it runs in, which is the author's.</summary>
    public static string[] Switches(string story) => ["-k", "+debugging_name=" + DebugFile(story)];

    private static string DebugFile(string story) => story + ".dbg";

    /// <summary>Forget those of the build before.</summary>
    public static void Clear(string story)
    {
        File.Delete(Beside(story));
        File.Delete(DebugFile(story));
    }

    /// <summary>Make a story's names from its debug file, which goes. A game
    /// plays as well without them, so nothing that goes wrong is a failure.</summary>
    /// <param name="inform7">For an Inform 7 game, what Inform 7 made of it.</param>
    public static void Write(string story, string? inform7 = null)
    {
        try
        {
            if (!File.Exists(DebugFile(story))) return;
            File.WriteAllText(Beside(story), string.Join('\n', Lines(DebugFile(story), inform7)) + '\n', new UTF8Encoding(false));
            File.Delete(DebugFile(story));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException or FormatException or OverflowException)
        {
            try { Clear(story); } catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
        }
    }

    private static List<string> Lines(string path, string? inform7)
    {
        List<string> lines = [""];
        var arrays = new Dictionary<string, uint>();
        var glulx = false;
        using var reader = XmlReader.Create(path, new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Prohibit });
        reader.MoveToContent();
        reader.Read();
        while (reader.NodeType == XmlNodeType.Element)
        {
            switch (reader.Name)
            {
                case "story-file-prefix":
                    var start = Convert.FromBase64String(reader.ReadElementContentAsString());
                    glulx = start.AsSpan().StartsWith("Glul"u8);
                    // The Z-machine's interpreter writes over the rest of its header.
                    lines[0] = Convert.ToHexString(glulx ? start : start.AsSpan(0, Math.Min(start.Length, 0x1e)));
                    break;
                case "global-variable": Add('g', "address"); break;
                case "property": Add('p', "value"); break;
                case "attribute": Add('a', "value"); break;
                case "object" or "class": Add('o', "value"); break;
                case "routine": Add('r', "value"); break;
                case "constant": Add('c', "value"); break;
                case "array": Add('y', "value"); break;
                case "story-file-section": Add('s', "address"); break;
                default: reader.Skip(); break;
            }
        }
        if (inform7 is not null && arrays.TryGetValue("Global_Vars", out var at)) Variables(lines, inform7, at, glulx ? 4u : 2u);
        return lines;

        // One element, of which a few of those inside are wanted.
        void Add(char kind, string number)
        {
            string? name = null, value = null, end = null, size = null, each = null;
            var depth = reader.Depth;
            reader.Read();
            while (reader.Depth > depth)
            {
                if (reader.Name is "identifier" or "type") name = reader.ReadElementContentAsString();
                else if (reader.Name == number) value = reader.ReadElementContentAsString().Trim();
                else if (reader.Name == "end-address") end = reader.ReadElementContentAsString().Trim();
                else if (reader.Name == "byte-count") size = reader.ReadElementContentAsString().Trim();
                else if (reader.Name == "bytes-per-element") each = reader.ReadElementContentAsString().Trim();
                else reader.Skip();
            }
            reader.ReadEndElement();
            if (name is null || !uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return;
            if (kind == 'c' && !name.EndsWith("PACKED_TEXT_STORAGE", StringComparison.Ordinal)) return;
            if (kind == 'o' && n == 0) return;
            if (kind == 'y') { arrays[name] = n; lines.Add($"y\t{n}\t{size}\t{each}\t{name}\t{(inform7 is not null && Unnamed().IsMatch(name) ? "-" : name)}"); }
            else if (kind == 's') lines.Add($"s\t{n}\t{end}\t{name}");
            else lines.Add($"{kind}\t{n}\t{name}\t{(inform7 is null ? name : Shown(name, kind))}");
        }
    }

    /// <summary>An Inform 7 game's variables are in one array, and only what
    /// Inform 7 wrote beside each says which it is.</summary>
    private static void Variables(List<string> lines, string inform7, uint at, uint each)
    {
        var inside = false;
        foreach (var line in File.ReadLines(inform7))
        {
            if (!inside) { inside = line.StartsWith("Array Global_Vars", StringComparison.Ordinal); continue; }
            if (line.StartsWith(';')) break;
            if (Variable().Match(line) is { Success: true } match)
                lines.Add($"g\t{at + uint.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture) * each}\t{match.Groups[2].Value}\t{Shown(match.Groups[2].Value, 'g')}");
        }
    }

    /// <summary>An Inform 7 name as it was written, near enough: V95_motto,
    /// P19_oil_level, I_brass_lantern_U1. One of Inform 6's, from a kit, is left
    /// alone.</summary>
    internal static string Shown(string name, char kind)
    {
        if (Written().Match(name) is not { Success: true } match) return name;
        var text = match.Groups["name"].Value.Replace('_', ' ');
        return kind == 'o' && match.Groups["letter"].Value == "K" ? text + " (kind)" : text;
    }

    [GeneratedRegex(@"^(?:(?<letter>[IKPV])\d+|(?<letter>[IK]))_(?<name>\w+?)(?:_U\d+)?$")]
    private static partial Regex Written();

    /// <summary>What Inform 7 only numbers, of which there are a thousand or
    /// more. They have "-" for a name, and aren't listed.</summary>
    [GeneratedRegex(@"_U\d+$")]
    private static partial Regex Unnamed();

    [GeneratedRegex(@"! -->(\d+) = (\w+)")]
    private static partial Regex Variable();
}
