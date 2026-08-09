namespace Inkstone.Core.Models;

public sealed class AppUpdateManifest
{
    public string Version { get; set; } = string.Empty;
    public long? VersionCode { get; set; }
    public DateTimeOffset ReleaseDate { get; set; }
    public string ReleaseNotes { get; set; } = string.Empty;
    public string InstallerUrl { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long InstallerSizeBytes { get; set; }
    public string MinimumSupportedVersion { get; set; } = string.Empty;
    public bool IsInstallerSigned { get; set; }
}

public sealed class AppUpdateSettings
{
    public const int CurrentSchemaVersion = 1;
    public const int DefaultCheckIntervalHours = 12;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public bool AutomaticChecksEnabled { get; set; } = true;
    public int CheckIntervalHours { get; set; } = DefaultCheckIntervalHours;
    public string FeedUrl { get; set; } = string.Empty;
    public DateTimeOffset? LastCheckedAtUtc { get; set; }

    public AppUpdateSettings Copy() => new()
    {
        SchemaVersion = SchemaVersion,
        AutomaticChecksEnabled = AutomaticChecksEnabled,
        CheckIntervalHours = CheckIntervalHours,
        FeedUrl = FeedUrl,
        LastCheckedAtUtc = LastCheckedAtUtc,
    };
}

public sealed record AppUpdateCheckResult(
    AppUpdateManifest Manifest,
    bool IsUpdateAvailable,
    bool IsMandatory);

public sealed record UpdateDownloadProgress(long BytesReceived, long? TotalBytes)
{
    public double? Percentage => TotalBytes is > 0
        ? Math.Clamp(BytesReceived * 100d / TotalBytes.Value, 0, 100)
        : null;
}
