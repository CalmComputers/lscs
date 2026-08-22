using System.Text.Json.Serialization;
using Srui;

namespace Lightspeed.Core;

/// <summary>The shared speech reader's verbosity, as a settings
/// document. Shell state rather than a program's: there is one speech
/// stream for the whole window, so the switches that trim it - widget
/// roles ("button", "list"), shortcut suffixes ("alt h"), and the
/// extras (descriptions, "with help") - are the shell's, applied to the
/// host's reader at startup and edited from Settings. A program that
/// wants quieter widgets asks the user to turn these down, not its own
/// copy of them.</summary>
public sealed class SpeechSettings
{
    /// <summary>Its name in the settings store. Reserved by the shell,
    /// so no program may declare it.</summary>
    public const string Key = "speech";

    public bool Roles { get; set; } = true;
    public bool Shortcuts { get; set; } = true;
    public bool Extras { get; set; } = true;

    /// <summary>Push the document onto a live verbosity. Null is a
    /// headless host, which has no reader to trim.</summary>
    public void Apply(SpeechVerbosity? verbosity)
    {
        if (verbosity is null)
            return;
        verbosity.Roles = Roles;
        verbosity.Shortcuts = Shortcuts;
        verbosity.Extras = Extras;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SpeechSettings))]
public sealed partial class SpeechJsonContext : JsonSerializerContext
{
}
