using System.Text.Json.Serialization;
using Srui;

namespace Lightspeed.Core;

/// <summary>The shared speech reader's verbosity, as a settings
/// document. Shell state rather than a program's: there is one speech
/// stream for the whole window, so the switches that trim it - widget
/// roles ("button", "list"), shortcut suffixes ("alt h"), the extras
/// (descriptions, "with help"), what typing echoes, and whether
/// indentation is reported - are the shell's, applied to the host's reader at startup and edited from
/// Settings. A program that wants quieter widgets asks the user to
/// turn these down, not its own copy of them.</summary>
public sealed class SpeechSettings
{
    /// <summary>Its name in the settings store. Reserved by the shell,
    /// so no program may declare it.</summary>
    public const string Key = "speech";

    public bool Roles { get; set; } = true;
    public bool Shortcuts { get; set; } = true;
    public bool Extras { get; set; } = true;

    /// <summary>Say "Sent to" and the taker's name when a running
    /// instance takes an opened file (<see cref="ProgramContext.OpenClaim"/>)
    /// instead of a new one opening. Off for a user who knows which
    /// player is receiving and wants nothing said.</summary>
    public bool AnnounceSentTo { get; set; } = true;

    /// <summary>Read a program's description after its name in Home's
    /// programs list. Off for a user who knows the programs: the list
    /// reads names alone, and Alt+Space there still says the
    /// description of the one under the cursor. Search matches
    /// descriptions either way.</summary>
    public bool ProgramDescriptions { get; set; } = true;

    /// <summary>What typing speaks as it lands: characters, completed
    /// words, both, or nothing. Deletions always speak.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<TypingEcho>))]
    public TypingEcho Echo { get; set; } = TypingEcho.Both;

    /// <summary>What the widget under a closed dialog announces when
    /// focus returns to it: its full announcement, only what changed,
    /// or nothing.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<RestoreAnnouncement>))]
    public RestoreAnnouncement Restore { get; set; } = RestoreAnnouncement.Full;

    /// <summary>How a line's indentation is reported in every multiline
    /// box when it changes: not at all, in words, as a tone, or
    /// both.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<IndentReading>))]
    public IndentReading Indent { get; set; } = IndentReading.Off;

    /// <summary>Push the document onto a live verbosity. Null is
    /// tolerated for callers that may not have one.</summary>
    public void Apply(SpeechVerbosity? verbosity)
    {
        if (verbosity is null)
            return;
        verbosity.Roles = Roles;
        verbosity.Shortcuts = Shortcuts;
        verbosity.Extras = Extras;
        verbosity.Echo = Echo;
        verbosity.Restore = Restore;
        verbosity.Indent = Indent;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SpeechSettings))]
public sealed partial class SpeechJsonContext : JsonSerializerContext
{
}
