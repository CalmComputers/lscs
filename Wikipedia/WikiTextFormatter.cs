using System.Text;
using System.Text.RegularExpressions;

namespace Lightspeed.Wikipedia;

/// <summary>Reshapes a plain-text extract for line-by-line reading:
/// blank lines go away, and MediaWiki's "== Heading ==" markers become
/// hierarchical numbers ("2 History", "2.1 Antiquity") - searchable
/// and speakable, where a run of equals signs is neither.</summary>
internal static partial class WikiTextFormatter
{
    [GeneratedRegex(@"^(={2,6})\s*(.+?)\s*\1$")]
    private static partial Regex HeadingLine();

    public static string Format(string extract)
    {
        var result = new StringBuilder();
        // Section counters by depth: index 0 is "==", 1 is "===", …
        var counters = new int[5];
        foreach (var raw in extract.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0)
                continue;
            if (HeadingLine().Match(line) is { Success: true } heading)
            {
                var depth = heading.Groups[1].Length - 2;
                counters[depth]++;
                for (var deeper = depth + 1; deeper < counters.Length; deeper++)
                    counters[deeper] = 0;
                var number = string.Join(
                    ".", counters.Take(depth + 1).Select(c => Math.Max(c, 1)));
                line = $"{number} {heading.Groups[2].Value}";
            }
            if (result.Length > 0)
                result.Append('\n');
            result.Append(line);
        }
        return result.ToString();
    }
}
