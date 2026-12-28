using System.Text;
using System.Text.Json;

namespace Lightspeed.Intfic;

/// <summary>A value in a JSON text and where it is there, so that the
/// text can be edited and all we do not know of stays as it was
/// written.</summary>
internal sealed class JsonPlace
{
    public JsonTokenType Kind { get; private init; }

    /// <summary>In characters, quotes and brackets included.</summary>
    public int Start { get; private init; }
    public int End { get; private set; }

    /// <summary>A string's text.</summary>
    public string? Text { get; private init; }
    public List<(string Name, JsonPlace Value)> Members { get; } = [];
    public List<JsonPlace> Items { get; } = [];

    public JsonPlace? this[string name] => Members.Find(m => m.Name == name).Value;

    public IEnumerable<string> Strings => Items.Select(i => i.Text).OfType<string>();

    /// <summary>Read a whole text. Throws JsonException for one that is
    /// not JSON; comments and a comma too many are let by.</summary>
    public static JsonPlace Read(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        reader.Read();
        var root = Value(ref reader, bytes);
        while (reader.Read()) { }
        return root;
    }

    private static JsonPlace Value(ref Utf8JsonReader reader, byte[] bytes)
    {
        int At(long offset) => Encoding.UTF8.GetCharCount(bytes, 0, (int)offset);
        var place = new JsonPlace
        {
            Kind = reader.TokenType, Start = At(reader.TokenStartIndex),
            Text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null,
        };
        if (reader.TokenType == JsonTokenType.StartObject)
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var name = reader.GetString()!;
                reader.Read();
                place.Members.Add((name, Value(ref reader, bytes)));
            }
        else if (reader.TokenType == JsonTokenType.StartArray)
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) place.Items.Add(Value(ref reader, bytes));
        place.End = At(reader.BytesConsumed);
        return place;
    }

    public static string Quoted(string text) => $"\"{JsonEncodedText.Encode(text, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\"";
}
