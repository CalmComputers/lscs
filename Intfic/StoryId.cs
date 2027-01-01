using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Lightspeed.Intfic;

/// <summary>What a story is, whichever file it came in: the key its
/// aliases and triggers are kept under. The IFID when the story
/// carries one - a blorb's metadata says it, and Inform writes
/// "UUID://...//" into the story itself, as Dialog does - and otherwise the release,
/// serial number, and checksum from the story's header, in the shape
/// the Treaty of Babel gives them; for TADS, the IFID in its game
/// information, or the treaty's checksum of the file; for CalmAdventure,
/// a checksum of the file. A .z5 and the .zblorb wrapping it are the same
/// story.</summary>
internal static partial class StoryId
{
    /// <summary>The key, or null when the file is not a story we can
    /// read one from.</summary>
    public static string? Of(string path)
    {
        try
        {
            if (Path.GetExtension(path) == Interpreters.CalmDialogRun)
                return File.ReadLines(path).FirstOrDefault() is { } first && first.StartsWith(DialogCompiler.StoryLine)
                    ? Safe(first[DialogCompiler.StoryLine.Length..]) : null;
            using var file = File.OpenRead(path);
            var story = Executable(file, out var ifid);
            if (ifid is not null) return Safe(ifid);
            if (story is null || story.Length < 64) return null;
            if (Tads(story) is { } tads) return tads;
            if (story.AsSpan().StartsWith("CalmAdventure "u8)) return $"CALM-{Convert.ToHexString(MD5.HashData(story))}";
            var zcode = story[0] is >= 1 and <= 8;
            // The treaty does not look for a UUID in vintage Z-code.
            if (!(zcode && Vintage(story.AsSpan(0x12, 6)))
                && Uuid().Match(Encoding.ASCII.GetString(story)) is { Success: true } uuid) return uuid.Groups[1].Value;
            if (Encoding.ASCII.GetString(story, 0, 4) == "Glul")
            {
                var checksum = Be32(story, 32);
                // An Inform story has an "Info" block after the header,
                // with its release number and serial date. Any other is
                // told apart by the memory size field and the checksum.
                return Encoding.ASCII.GetString(story, 36, 4) == "Info"
                    ? $"GLULX-{Be16(story, 52)}-{Serial(story, 54)}-{checksum:X4}"
                    : $"GLULX-{Be32(story, 12):X8}-{checksum:X8}";
            }
            // The Å-machine's header is the file's first chunk.
            if (story.AsSpan().StartsWith("FORM"u8) && story.AsSpan(8).StartsWith("AAVMHEAD"u8))
                return Safe($"AAVM-{Be16(story, 24)}-{Encoding.ASCII.GetString(story, 26, 6)}-{Be32(story, 32):X8}");
            if (!zcode) return null;
            var serial = Serial(story, 0x12);
            var id = $"ZCODE-{Be16(story, 2)}-{serial}";
            // Infocom's serials from the 1980s, and unset or non-numeric
            // ones, go without the checksum.
            return char.IsAsciiDigit(serial[0]) && serial[0] != '8' && serial != "000000"
                ? $"{id}-{Be16(story, 0x1C):X4}"
                : id;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>The story itself: the whole file, or a blorb's
    /// executable chunk, with the IFID from its metadata when it has
    /// one.</summary>
    private static byte[]? Executable(FileStream file, out string? ifid)
    {
        ifid = null;
        var header = new byte[12];
        if (file.Read(header) < 12) return null;
        if (Encoding.ASCII.GetString(header, 0, 4) != "FORM" || Encoding.ASCII.GetString(header, 8, 4) != "IFRS")
        {
            // A bare story: small enough to read whole.
            if (file.Length > 64 << 20) return null;
            file.Position = 0;
            var all = new byte[file.Length];
            file.ReadExactly(all);
            return all;
        }
        byte[]? story = null;
        var chunk = new byte[8];
        while (file.Read(chunk) == 8)
        {
            var type = Encoding.ASCII.GetString(chunk, 0, 4);
            var length = (long)Be32(chunk, 4);
            var next = file.Position + length + (length & 1);
            if (type == "IFmd" && length < 1 << 20)
            {
                var metadata = new byte[length];
                file.ReadExactly(metadata);
                if (Ifid().Match(Encoding.UTF8.GetString(metadata)) is { Success: true } m) ifid = m.Groups[1].Value.Trim();
            }
            else if (type is "ZCOD" or "GLUL" && story is null && length < 64 << 20)
            {
                story = new byte[length];
                file.ReadExactly(story);
            }
            file.Position = next;
        }
        return story;
    }

    /// <summary>A TADS story's key, or null when it is not one. The
    /// game information is kept as plain text in either version.</summary>
    private static string? Tads(byte[] story)
    {
        var version = story.AsSpan().StartsWith("TADS2 bin"u8) ? "TADS2" : story.AsSpan().StartsWith("T3-image"u8) ? "TADS3" : null;
        if (version is null) return null;
        return GameInfo().Match(Encoding.Latin1.GetString(story)) is { Success: true } info
            ? Safe(info.Groups[1].Value)
            : $"{version}-{Convert.ToHexString(MD5.HashData(story))}";
    }

    private static string Safe(string id) => NotSafe().Replace(id, "_");

    /// <summary>A header's six-character serial, with a hyphen for
    /// anything that is not a letter or digit, as the treaty has it.</summary>
    private static string Serial(byte[] story, int at) =>
        string.Create(6, (story, at), static (chars, s) =>
        {
            for (var i = 0; i < chars.Length; i++)
            {
                var c = (char)s.story[s.at + i];
                chars[i] = char.IsAsciiLetterOrDigit(c) ? c : '-';
            }
        });

    private static bool Vintage(ReadOnlySpan<byte> serial) =>
        serial[0] is (byte)'8' or (byte)'9' || (serial[0] == '0' && serial[1] is >= (byte)'0' and <= (byte)'5');

    private static int Be16(byte[] b, int at) => b[at] << 8 | b[at + 1];
    private static uint Be32(byte[] b, int at) => (uint)(b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]);

    [GeneratedRegex(@"UUID://([0-9A-Za-z-]{8,63})//")]
    private static partial Regex Uuid();

    [GeneratedRegex(@"<ifid>([^<]+)</ifid>")]
    private static partial Regex Ifid();

    [GeneratedRegex(@"IFID:[ \t]*((?:TADS[23]?-)?[0-9A-F-]{32,36})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GameInfo();

    [GeneratedRegex(@"[^A-Za-z0-9-]")]
    private static partial Regex NotSafe();
}
