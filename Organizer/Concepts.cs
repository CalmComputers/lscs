using System.Text;

namespace Lightspeed.Organizer;

/// <summary>One concept as typed: its text, and whether any of it was
/// inside double quotes, which makes it content whatever it says.</summary>
public readonly record struct Concept(string Text, bool Raw);

/// <summary>
/// Splitting typed text into concepts. A comma separates them, and the
/// comma and the spaces beside it are not part of either. A double
/// quote toggles raw mode: inside it a comma is text and the parser does
/// not apply, so "Smith, John" in quotes is one concept and "friday" in
/// quotes is the word. The quotes themselves are never kept. A single
/// quote is an apostrophe.
/// </summary>
public static class Concepts
{
    public static List<Concept> Split(string text)
    {
        var concepts = new List<Concept>();
        var current = new StringBuilder();
        var raw = false;
        var wasRaw = false;
        foreach (var c in text)
        {
            if (c == '"')
            {
                raw = !raw;
                wasRaw = true;
            }
            else if (c == ',' && !raw)
            {
                Add(concepts, current, wasRaw);
                wasRaw = false;
            }
            else
                current.Append(c);
        }
        Add(concepts, current, wasRaw);
        return concepts;
    }

    private static void Add(List<Concept> concepts, StringBuilder current, bool raw)
    {
        var text = Collapse(current.ToString());
        current.Clear();
        if (text.Length > 0)
            concepts.Add(new Concept(text, raw));
    }

    /// <summary>Trimmed, with runs of whitespace made one space.</summary>
    public static string Collapse(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Whether the text ends inside quotes.</summary>
    public static bool EndsRaw(string text) => text.Count(c => c == '"') % 2 == 1;
}
