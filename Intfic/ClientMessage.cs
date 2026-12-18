namespace Lightspeed.Intfic;

/// <summary>WolfMOO2's messages to a client with a soundpack: a line
/// the client acts on and does not show. <c>&lt;&lt;play&lt;&lt;name&lt;&lt;pan&lt;&lt;volume</c>
/// plays a sound from the pack, pan -100 for hard left to 100 for hard
/// right, volume 0 to 100; <c>&lt;&lt;buffer&lt;&lt;name&lt;&lt;text</c> files a line
/// under a named buffer for reading back later; <c>&lt;&lt;music&lt;&lt;name</c>
/// loops a track from the pack as the world's music, in place of the
/// one before, and an empty name is silence. A line that opens as
/// one of these and does not parse is still not shown: it was never
/// meant for the reader.</summary>
internal abstract record ClientMessage
{
    public sealed record Play(string Name, int Pan, int Volume) : ClientMessage;
    public sealed record Buffer(string Name, string Text) : ClientMessage;
    public sealed record Music(string Name) : ClientMessage;
    public sealed record Malformed : ClientMessage;

    private const string Separator = "<<", PlayPrefix = "<<play<<", BufferPrefix = "<<buffer<<",
        MusicPrefix = "<<music<<";

    /// <summary>The message a line is, or null for a line of the game's.</summary>
    public static ClientMessage? Parse(string line)
    {
        if (line.StartsWith(PlayPrefix, StringComparison.Ordinal))
        {
            // The numbers are the last two fields, so a name may hold
            // the separator.
            var parts = line[PlayPrefix.Length..].Split(Separator);
            if (parts.Length < 3 || !int.TryParse(parts[^2], out var pan) || !int.TryParse(parts[^1], out var volume))
                return new Malformed();
            var name = string.Join(Separator, parts[..^2]);
            return name.Length == 0 ? new Malformed()
                : new Play(name, Math.Clamp(pan, -100, 100), Math.Clamp(volume, 0, 100));
        }
        if (line.StartsWith(MusicPrefix, StringComparison.Ordinal))
            return new Music(line[MusicPrefix.Length..]);
        if (line.StartsWith(BufferPrefix, StringComparison.Ordinal))
        {
            var rest = line[BufferPrefix.Length..];
            var at = rest.IndexOf(Separator, StringComparison.Ordinal);
            return at <= 0 ? new Malformed() : new Buffer(rest[..at], rest[(at + Separator.Length)..]);
        }
        return null;
    }

    /// <summary>The file a sound's name means under the sound folder,
    /// or null when there is none. The name is the server's, so it is
    /// held inside the folder: either slash separates, and a rooted
    /// name, a drive, or a step upward names nothing.</summary>
    public static string? Resolve(string folder, string name)
    {
        var path = folder;
        foreach (var part in name.Split('/', '\\'))
        {
            if (part.Length == 0 || part.Trim('.').Length == 0
                || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return null;
            path = Path.Combine(path, part);
        }
        return File.Exists(path) ? path : null;
    }
}
