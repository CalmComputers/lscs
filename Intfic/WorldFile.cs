using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lightspeed.Intfic;

internal sealed record WorldFile
{
    public int Version { get; init; } = 1;
    public string Host { get; init; } = "";
    public int Port { get; init; } = 4000;
    public string Name { get; init; } = "";

    /// <summary>The folder the world's sounds are played from, blank
    /// for none. Absent from a file saved before there was one.</summary>
    public string Sounds { get; init; } = "";

    /// <summary>How loud the world's music plays, 0 to 100, as a share
    /// of full volume. F9 and F10 turn it down and up.</summary>
    public int MusicVolume { get; init; } = 50;

    /// <summary>The same for every other sound. Shift+F9 and Shift+F10
    /// turn it down and up.</summary>
    public int EffectsVolume { get; init; } = 100;

    /// <summary>Lines sent as soon as the world connects, one command
    /// a line, blank for none. Kept as typed, so a password in them is
    /// in the file as plain text.</summary>
    public string Login { get; init; } = "";

    /// <summary>Whether a connection that drops is made again.</summary>
    public bool Reconnect { get; init; }

    /// <summary>The world's own aliases and triggers.</summary>
    public RuleSet Rules { get; init; } = new();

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
        // Room for a world's triggers, and still not a file to read whole by mistake.
        if (new FileInfo(path).Length > 1 << 20) throw new InvalidDataException("World file is too large.");
        var world = JsonSerializer.Deserialize(File.ReadAllText(path), IntficJson.Default.WorldFile)
            ?? throw new InvalidDataException("Empty world file.");
        world.Validate();
        return world with { Rules = RuleSet.Normal(world.Rules) };
    }

    public void Save(string path)
    {
        Validate();
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, IntficJson.Default.WorldFile));
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

internal sealed class IntficSettings
{
    public string LastFolder { get; set; } = "";

    /// <summary>Where a game was last exported to.</summary>
    public string ExportFolder { get; set; } = "";

    /// <summary>Whether a world's lines are spoken while another task
    /// is in front.</summary>
    public bool SpeakInBackground { get; set; } = true;

    /// <summary>Whether Enter in the game creator indents the line it
    /// makes; off, it is a line break and nothing else.</summary>
    public bool AutoIndent { get; set; } = true;

    /// <summary>Whether Enter makes a line below and Shift+Enter breaks
    /// the line, and not the other way around.</summary>
    public bool AlternateNewline { get; set; }

    /// <summary>Whether names are offered as they are typed, while the
    /// keys are locked.</summary>
    public bool Autocomplete { get; set; }

    /// <summary>Whether running a game that compiles without a warning
    /// says nothing before the game does.</summary>
    public bool QuietRun { get; set; }

    /// <summary>Whether Enter on an empty console input sends the last
    /// command again, and the Executor keeps its line once it has run.</summary>
    public bool AutoRetype { get; set; }

    /// <summary>Whether a new instance locks the keys as they were last
    /// left.</summary>
    public bool RememberLocks { get; set; }

    /// <summary>What Lock Keys last did to the console's input and to a
    /// game's sources, kept with the setting off too, so that turning it
    /// on remembers what is locked already.</summary>
    public bool ConsoleLocked { get; set; }
    public bool SourceLocked { get; set; }

    /// <summary>How loud everything plays, 0 to 100, over the volumes
    /// below and over a MUD's own, which are in its file.</summary>
    public int MasterVolume { get; set; } = 100;

    /// <summary>How loud the music of stories plays, and their other
    /// sounds.</summary>
    public int MusicVolume { get; set; } = 50;
    public int EffectsVolume { get; set; } = 100;

    // Where to find each interpreter in place of ours: its folder, or
    // the program itself. Blank is ours. Interpreters.Locate reads them.
    public string Bocfel { get; set; } = "";
    public string Git { get; set; } = "";
    public string Tadsr { get; set; } = "";
    public string Aavm { get; set; } = "";
    public string CalmAdventure { get; set; } = "";

    /// <summary>More folders for Inform 7 to look for extensions in, each
    /// with an Extensions folder in it. The list is replaced and never
    /// changed, since a build may be reading it.</summary>
    public IReadOnlyList<string> ExtensionFolders { get; set; } = [];

    /// <summary>The aliases and triggers for every world, under each
    /// world's own.</summary>
    public RuleSet Everywhere { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(WorldFile))]
[JsonSerializable(typeof(IntficSettings))]
[JsonSerializable(typeof(RuleSet))]
internal partial class IntficJson : JsonSerializerContext;
