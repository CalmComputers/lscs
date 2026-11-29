using System.Text.Json.Serialization;

namespace Lightspeed.Core;

/// <summary>What the window does, as a settings document. Shell state:
/// there is one window. Today that is what closing it means.</summary>
public sealed class WindowSettings
{
    /// <summary>Its name in the settings store. Reserved by the shell,
    /// so no program may declare it.</summary>
    public const string Key = "window";

    /// <summary>Closing the window - Alt+F4, the close button, the
    /// taskbar - hides it in the system tray and leaves Lightspeed
    /// running, instead of quitting. Off by default: a program that
    /// stays behind when it was closed is something a user turns on.
    /// The Quit Lightspeed command quits either way.</summary>
    public bool CloseHides { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(WindowSettings))]
public sealed partial class WindowJsonContext : JsonSerializerContext
{
}
