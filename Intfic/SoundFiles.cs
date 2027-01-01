using System.Buffers.Binary;
using System.Text;

namespace Lightspeed.Intfic;

/// <summary>The sounds inside a story, or in the files that go with it,
/// each written out to a folder of our own the first time it is wanted,
/// since what plays them opens files. Dispose once nothing is playing.</summary>
internal sealed class SoundFiles(string story, string? folder) : IDisposable
{
    /// <summary>Where some bytes are, and the extension for them.</summary>
    internal sealed record Place(string File, long At, long Length, string Extension);

    private const long MostBytes = 256 << 20;

    private Dictionary<long, Place>? _numbered;
    private Dictionary<string, Place>? _named;
    private readonly Dictionary<Place, string?> _written = new();
    private DirectoryInfo? _temp;

    /// <summary>A blorb's sound by its number: the story's own, or, for a
    /// story that is not one, the blorb of its name beside it, which is
    /// where Bocfel looks.</summary>
    /// <param name="sampled">Whether it is an AIFF, which is only ever an
    /// effect: Blorb has other kinds for music.</param>
    public string? Numbered(long number, out bool sampled)
    {
        _numbered ??= new[] { story, Path.ChangeExtension(story, "blb"), Path.ChangeExtension(story, "blorb") }
            .Select(Blorb).FirstOrDefault(found => found is not null) ?? new();
        sampled = false;
        if (!_numbered.TryGetValue(number, out var place)) return null;
        sampled = place.Extension == ".aiff";
        return Write(place);
    }

    /// <summary>A sound by its name: a TADS story's resource, or a file in
    /// the story's folder.</summary>
    public string? Named(string name)
    {
        _named ??= Tads(story);
        if (_named.TryGetValue(name.Replace('\\', '/'), out var place)) return Write(place);
        return folder is null ? null : ClientMessage.Resolve(folder, name);
    }

    private string? Write(Place place)
    {
        if (_written.TryGetValue(place, out var path)) return path;
        try
        {
            using var file = Open(place.File);
            if (place.Length is < 0 or > MostBytes || place.At + place.Length > file.Length) throw new InvalidDataException();
            var bytes = new byte[place.Length];
            file.Position = place.At;
            file.ReadExactly(bytes);
            var extension = place.Extension;
            if (extension is ".aiff" or ".aif") (bytes, extension) = (Wave(bytes) ?? bytes, ".wav");
            _temp ??= Directory.CreateTempSubdirectory("intfic-");
            path = Path.Combine(_temp.FullName, _written.Count + extension);
            File.WriteAllBytes(path, bytes);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { path = null; }
        return _written[place] = path;
    }

    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public void Dispose()
    {
        try { _temp?.Delete(recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Windows clears it in time. */ }
    }

    // ── Blorb ──

    private static string Ascii(ReadOnlySpan<byte> bytes) => Encoding.ASCII.GetString(bytes);

    /// <summary>The sounds of a blorb by number, or null when the file
    /// isn't one.</summary>
    internal static Dictionary<long, Place>? Blorb(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var file = Open(path);
            var header = new byte[24];
            if (file.Read(header) < 24 || Ascii(header.AsSpan(0, 4)) != "FORM" || Ascii(header.AsSpan(8, 8)) != "IFRSRIdx") return null;
            var count = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(20)), 65536);
            var index = new byte[count * 12];
            file.ReadExactly(index);
            var found = new Dictionary<long, Place>();
            var chunk = new byte[8];
            for (var i = 0; i < index.Length; i += 12)
            {
                if (Ascii(index.AsSpan(i, 4)) != "Snd ") continue;
                var at = BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(i + 8));
                file.Position = at;
                if (file.Read(chunk) < 8) continue;
                var length = BinaryPrimitives.ReadUInt32BigEndian(chunk.AsSpan(4));
                var number = BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(i + 4));
                // An AIFF is a chunk itself; any other is in one.
                if (Ascii(chunk.AsSpan(0, 4)) == "FORM") found[number] = new Place(path, at, length + 8L, ".aiff");
                else if (Ascii(chunk.AsSpan(0, 4)) switch { "OGGV" => ".ogg", "MP3 " => ".mp3", "WAV " => ".wav", _ => null } is { } extension)
                    found[number] = new Place(path, at + 8L, length, extension);
            }
            return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A story with sounds as a blorb, for playing a build that is
    /// not a release. One of a kind a blorb can't hold is left out.</summary>
    internal static byte[] MakeBlorb(byte[] game, bool glulx, IEnumerable<(uint Number, string Path)> sounds)
    {
        List<(string Usage, uint Number, byte[] Chunk)> parts = [("Exec", 0, Chunk(glulx ? "GLUL" : "ZCOD", game))];
        foreach (var (number, path) in sounds)
        {
            var type = Path.GetExtension(path).ToLowerInvariant() switch { ".ogg" => "OGGV", ".mp3" => "MP3 ", ".wav" => "WAV ", ".aiff" or ".aif" => "FORM", _ => null };
            if (type is null || !File.Exists(path)) continue;
            var bytes = File.ReadAllBytes(path);
            parts.Add(("Snd ", number, type != "FORM" ? Chunk(type, bytes) : (bytes.Length & 1) == 0 ? bytes : [.. bytes, 0]));
        }
        var index = new byte[4 + parts.Count * 12];
        BinaryPrimitives.WriteInt32BigEndian(index, parts.Count);
        var at = 12 + 8 + index.Length;
        for (var i = 0; i < parts.Count; i++)
        {
            var entry = index.AsSpan(4 + i * 12);
            Encoding.ASCII.GetBytes(parts[i].Usage, entry);
            BinaryPrimitives.WriteUInt32BigEndian(entry[4..], parts[i].Number);
            BinaryPrimitives.WriteInt32BigEndian(entry[8..], at);
            at += parts[i].Chunk.Length;
        }
        return Chunk("FORM", [.. "IFRS"u8, .. Chunk("RIdx", index), .. parts.SelectMany(p => p.Chunk)]);
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        var chunk = new byte[8 + data.Length + (data.Length & 1)];
        Encoding.ASCII.GetBytes(type, chunk);
        BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(4), data.Length);
        data.CopyTo(chunk, 8);
        return chunk;
    }

    /// <summary>An AIFF as a WAV, which is what can be played: the same
    /// samples the other way round. Null for one that is compressed.</summary>
    internal static byte[]? Wave(byte[] aiff)
    {
        if (aiff.Length < 12 || Ascii(aiff.AsSpan(0, 4)) != "FORM" || Ascii(aiff.AsSpan(8, 4)) is not ("AIFF" or "AIFC")) return null;
        int channels = 0, bits = 0, rate = 0;
        byte[]? samples = null;
        var little = false;
        for (long at = 12; at + 8 <= aiff.Length;)
        {
            var type = Ascii(aiff.AsSpan((int)at, 4));
            long length = BinaryPrimitives.ReadUInt32BigEndian(aiff.AsSpan((int)at + 4));
            var data = aiff.AsSpan((int)at + 8, (int)Math.Min(length, aiff.Length - at - 8));
            if (type == "COMM" && data.Length >= 18)
            {
                channels = BinaryPrimitives.ReadInt16BigEndian(data);
                bits = BinaryPrimitives.ReadInt16BigEndian(data[6..]);
                // An 80-bit float: an exponent, and a fraction whose top
                // bit is the one before the point.
                var exponent = (BinaryPrimitives.ReadUInt16BigEndian(data[8..]) & 0x7FFF) - 16383 - 63;
                rate = (int)Math.Clamp(Math.Round(BinaryPrimitives.ReadUInt64BigEndian(data[10..]) * Math.Pow(2, exponent)), 0, 768_000);
                if (data.Length >= 22 && Ascii(data.Slice(18, 4)) is var kind)
                {
                    little = kind == "sowt";
                    if (kind is not ("NONE" or "sowt" or "twos")) return null;
                }
            }
            else if (type == "SSND" && data.Length >= 8)
                samples = data[(int)Math.Min(data.Length, 8L + BinaryPrimitives.ReadUInt32BigEndian(data))..].ToArray();
            at += 8 + length + (length & 1);
        }
        if (samples is null || channels < 1 || rate == 0 || bits is < 1 or > 32) return null;
        var size = (bits + 7) / 8;
        samples = samples[..(samples.Length - samples.Length % (size * channels))];
        // Eight bits have no sign in a WAV, and do in an AIFF.
        if (size == 1) for (var i = 0; i < samples.Length; i++) samples[i] ^= 0x80;
        else if (!little) for (var i = 0; i < samples.Length; i += size) Array.Reverse(samples, i, size);
        var wave = new MemoryStream();
        var w = new BinaryWriter(wave);
        w.Write("RIFF"u8); w.Write(36 + samples.Length); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)channels);
        w.Write(rate); w.Write(rate * channels * size); w.Write((short)(channels * size)); w.Write((short)(size * 8));
        w.Write("data"u8); w.Write(samples.Length); w.Write(samples);
        return wave.ToArray();
    }

    /// <summary>A WAV as an AIFF, for a blorb: interpreters have no chunk
    /// for a WAV that they agree on, and leave out one they don't know
    /// without saying so. Null for one that is compressed.</summary>
    internal static byte[]? Aiff(byte[] wave)
    {
        if (wave.Length < 12 || Ascii(wave.AsSpan(0, 4)) != "RIFF" || Ascii(wave.AsSpan(8, 4)) != "WAVE") return null;
        int kind = 0, channels = 0, rate = 0, size = 0;
        byte[]? samples = null;
        for (long at = 12; at + 8 <= wave.Length;)
        {
            var type = Ascii(wave.AsSpan((int)at, 4));
            long length = BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan((int)at + 4));
            var data = wave.AsSpan((int)at + 8, (int)Math.Min(length, wave.Length - at - 8));
            if (type == "fmt " && data.Length >= 16)
            {
                kind = BinaryPrimitives.ReadUInt16LittleEndian(data);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
                size = (BinaryPrimitives.ReadUInt16LittleEndian(data[14..]) + 7) / 8;
                // The extensible kind says which it is further on.
                if (kind == 0xFFFE && data.Length >= 26) kind = BinaryPrimitives.ReadUInt16LittleEndian(data[24..]);
            }
            else if (type == "data") samples = data.ToArray();
            at += 8 + length + (length & 1);
        }
        if (samples is null || channels < 1 || rate < 1) return null;
        if (kind == 3 && size is 4 or 8)
        {
            // Floating point, which a plain AIFF can't hold: as 24 bits.
            var whole = new byte[samples.Length / size * 3];
            for (var i = 0; i < whole.Length / 3; i++)
            {
                var value = size == 4 ? BinaryPrimitives.ReadSingleLittleEndian(samples.AsSpan(i * 4)) : BinaryPrimitives.ReadDoubleLittleEndian(samples.AsSpan(i * 8));
                var level = double.IsNaN(value) ? 0 : (int)Math.Round(Math.Clamp(value, -1, 1) * 0x7FFFFF);
                (whole[i * 3], whole[i * 3 + 1], whole[i * 3 + 2]) = ((byte)level, (byte)(level >> 8), (byte)(level >> 16));
            }
            (samples, size) = (whole, 3);
        }
        else if (kind != 1 || size is < 1 or > 4) return null;
        samples = samples[..(samples.Length - samples.Length % (size * channels))];
        if (size == 1) for (var i = 0; i < samples.Length; i++) samples[i] ^= 0x80;
        else for (var i = 0; i < samples.Length; i += size) Array.Reverse(samples, i, size);

        var common = new byte[18];
        BinaryPrimitives.WriteInt16BigEndian(common, (short)channels);
        BinaryPrimitives.WriteInt32BigEndian(common.AsSpan(2), samples.Length / (size * channels));
        BinaryPrimitives.WriteInt16BigEndian(common.AsSpan(6), (short)(size * 8));
        // The rate as an 80-bit float, as in Wave above.
        var zeros = System.Numerics.BitOperations.LeadingZeroCount((ulong)rate);
        BinaryPrimitives.WriteInt16BigEndian(common.AsSpan(8), (short)(16383 + 63 - zeros));
        BinaryPrimitives.WriteUInt64BigEndian(common.AsSpan(10), (ulong)rate << zeros);
        return Chunk("FORM", [.. "AIFF"u8, .. Chunk("COMM", common), .. Chunk("SSND", [.. new byte[8], .. samples])]);
    }

    // ── TADS ──

    /// <summary>The resources of a TADS story by name, with those of the
    /// files that go with it: .3r0 to .3r9 for TADS 3, .rs0 to .rs9 for
    /// TADS 2. A later file's hides an earlier one's.</summary>
    internal static Dictionary<string, Place> Tads(string story)
    {
        var found = new Dictionary<string, Place>(StringComparer.OrdinalIgnoreCase);
        var three = Path.GetExtension(story).Equals(".t3", StringComparison.OrdinalIgnoreCase);
        if (!three && !Path.GetExtension(story).Equals(".gam", StringComparison.OrdinalIgnoreCase)) return found;
        foreach (var path in Enumerable.Range(0, 10).Select(n => Path.ChangeExtension(story, (three ? "3r" : "rs") + n)).Prepend(story))
        {
            if (!File.Exists(path)) continue;
            try
            {
                using var file = new BinaryReader(Open(path), Encoding.Latin1);
                if (three) Tads3(path, file, found); else Tads2(path, file, found);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { /* As far as it could be read. */ }
        }
        return found;
    }

    /// <summary>An image file: a header, then blocks, of which each MRES
    /// has an index and what it lists, by how far that is from the start
    /// of the block's data. The names are hidden from a casual look.</summary>
    private static void Tads3(string path, BinaryReader file, Dictionary<string, Place> found)
    {
        if (Encoding.Latin1.GetString(file.ReadBytes(8)) != "T3-image") return;
        file.BaseStream.Position = 11 + 2 + 32 + 24;
        while (file.BaseStream.Position + 10 <= file.BaseStream.Length)
        {
            var type = Encoding.Latin1.GetString(file.ReadBytes(4));
            var length = file.ReadUInt32();
            file.ReadUInt16();
            var start = file.BaseStream.Position;
            if (type == "EOF ") return;
            if (type == "MRES")
            {
                for (var count = file.ReadUInt16(); count > 0; count--)
                {
                    var (at, size) = (file.ReadUInt32(), file.ReadUInt32());
                    var name = file.ReadBytes(file.ReadByte());
                    for (var i = 0; i < name.Length; i++) name[i] ^= 0xFF;
                    Add(found, Encoding.UTF8.GetString(name), path, start + at, size);
                }
            }
            file.BaseStream.Position = start + length;
        }
    }

    /// <summary>A game or resource file: a header, then sections, each with
    /// its name and where the next begins. HTMLRES has an index and then
    /// what it lists.</summary>
    private static void Tads2(string path, BinaryReader file, Dictionary<string, Place> found)
    {
        if (Encoding.Latin1.GetString(file.ReadBytes(6)) != "TADS2 ") return;
        file.BaseStream.Position = 13 + 7 + 2 + 26;
        while (file.BaseStream.Position + 5 <= file.BaseStream.Length)
        {
            var type = Encoding.Latin1.GetString(file.ReadBytes(file.ReadByte()));
            var next = file.ReadUInt32();
            if (type == "$EOF") return;
            if (type == "HTMLRES")
            {
                List<(string Name, uint At, uint Size)> listed = [];
                var count = file.ReadUInt32();
                file.ReadUInt32();
                for (; count > 0; count--)
                {
                    var (at, size) = (file.ReadUInt32(), file.ReadUInt32());
                    listed.Add((Encoding.Latin1.GetString(file.ReadBytes(file.ReadUInt16())), at, size));
                }
                var start = file.BaseStream.Position;
                foreach (var (name, at, size) in listed) Add(found, name, path, start + at, size);
            }
            // Always onward, whatever a damaged file says.
            if (next <= file.BaseStream.Position && type != "HTMLRES") return;
            file.BaseStream.Position = next;
        }
    }

    private static void Add(Dictionary<string, Place> found, string name, string path, long at, long length) =>
        found[name.Replace('\\', '/')] = new Place(path, at, length, Path.GetExtension(name).ToLowerInvariant());
}
