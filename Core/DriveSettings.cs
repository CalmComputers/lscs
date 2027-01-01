using System.Text.Json.Serialization;

namespace Lightspeed.Core;

/// <summary>The drive layer's settings document: the cache limit and
/// the Lightspeed side of every remote drive (docs/architecture.md,
/// section 5.6). Shell state, reserved like the speech
/// document.</summary>
public sealed class DriveSettings
{
    public const string Key = "drives";

    /// <summary>Largest the materialize cache may grow, in
    /// megabytes.</summary>
    public int CacheMb { get; set; } = 1024;

    public List<RemoteDriveSettings> Remotes { get; set; } = new();
}

/// <summary>One remote drive as Lightspeed knows it. The backend's own
/// configuration lives in the backend's file.</summary>
public sealed class RemoteDriveSettings
{
    public string Name { get; set; } = "";

    /// <summary>The backend: "rclone".</summary>
    public string Type { get; set; } = "";

    /// <summary>The backend's own kind, for the spoken label: an
    /// rclone provider name such as "sftp".</summary>
    public string Provider { get; set; } = "";

    /// <summary>How long a transfer runs before its progress dialog
    /// appears.</summary>
    public int DialogAfterMs { get; set; } = 750;

    /// <summary>How long a blocking metadata call may take before it
    /// fails.</summary>
    public int TimeoutMs { get; set; } = 10000;

    /// <summary>Whether the connection is made at startup and held
    /// open (<see cref="DriveConnections"/>). Offered where there is a
    /// connection to hold: <see cref="RcloneHost.HoldsConnection"/>.</summary>
    public bool StayConnected { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(DriveSettings))]
public sealed partial class DriveJsonContext : JsonSerializerContext
{
}
