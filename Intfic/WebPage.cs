using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Lightspeed.Intfic;

/// <summary>A game as a web page: Parchment, a player that runs in a
/// browser, with the game inside it, all in one file that needs nothing
/// from anywhere else. native\get-parchment.ps1 makes the page that this
/// fills in.</summary>
internal static class WebPage
{
    // The game's name in the page. Parchment knows a blorb for Glulx by
    // its extension.
    private const string Story = "story.gblorb";

    private static string Template => Path.Combine(GameCompiler.Beside, "parchment", "parchment.html");

    /// <param name="blorb">The game, for Glulx, in a blorb.</param>
    /// <param name="id">The game's own, which its saved games are kept under
    /// in the browser: a site may have many games.</param>
    /// <param name="sounds">Whether it has any. A browser plays nothing
    /// until something on the page has been pressed, so then it has a Play
    /// button first.</param>
    public static string Make(byte[] blorb, string title, string author, string id, bool sounds)
    {
        var name = title.Length == 0 ? "Untitled" : author.Length == 0 ? title : $"{title} by {author}";
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.SmallestSize, leaveOpen: true)) gzip.Write(blorb);
        // The writer escapes <, so a title can't end the script.
        using var options = new MemoryStream();
        using (var json = new Utf8JsonWriter(options))
        {
            json.WriteStartObject();
            json.WriteNumber("single_file", 1);
            if (sounds) json.WriteNumber("autoplay", 0);
            json.WriteString("dialog_localStorage_id", id.ToLowerInvariant());
            json.WriteStartObject("story");
            json.WriteString("title", name);
            json.WriteString("url", "embedded:" + Story);
            json.WriteString("format", "glulx");
            json.WriteEndObject();
            json.WriteEndObject();
        }
        var game = $"""
            <meta prefix="ifiction: http://babel.ifarchive.org/protocol/iFiction/" property="ifiction:ifid" content="{WebUtility.HtmlEncode(id)}">
            <script>parchment_options = {Encoding.UTF8.GetString(options.ToArray())}</script>
            <script type="text/plain;gzip" id="{Story}">{Convert.ToBase64String(packed.GetBuffer(), 0, (int)packed.Length)}</script>
            """;
        // The title last, as it may say anything.
        return Put(Put(File.ReadAllText(Template), "[GAME]", game), "[TITLE]", WebUtility.HtmlEncode(name));
    }

    private static string Put(string page, string mark, string text)
    {
        var at = page.IndexOf(mark, StringComparison.Ordinal);
        if (at < 0) throw new InvalidDataException($"The web player has no {mark}.");
        return string.Concat(page.AsSpan(0, at), text, page.AsSpan(at + mark.Length));
    }
}
