using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lightspeed.Mud;

internal sealed record WorldFile
{
    public int Version { get; init; } = 1;
    public string Host { get; init; } = "";
    public int Port { get; init; } = 4000;
    public string Name { get; init; } = "";

    public void Validate()
    {
        if (Version != 1) throw new InvalidDataException("Unsupported world file version.");
        if (string.IsNullOrWhiteSpace(Host) || Host.Any(char.IsWhiteSpace))
            throw new InvalidDataException("Enter a host name or IP address.");
        if (Port is < 1 or > 65535) throw new InvalidDataException("Port must be between 1 and 65535.");
        if (string.IsNullOrWhiteSpace(Name)) throw new InvalidDataException("Enter a MUD name.");
    }

    public static WorldFile Open(string path)
    {
        if (new FileInfo(path).Length > 65536) throw new InvalidDataException("World file is too large.");
        var world = JsonSerializer.Deserialize(File.ReadAllText(path), MudJson.Default.WorldFile)
            ?? throw new InvalidDataException("Empty world file.");
        world.Validate();
        return world;
    }

    public void Save(string path)
    {
        Validate();
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, MudJson.Default.WorldFile));
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

internal sealed class MudSettings { public string LastFolder { get; set; } = ""; }

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(WorldFile))]
[JsonSerializable(typeof(MudSettings))]
internal partial class MudJson : JsonSerializerContext;
