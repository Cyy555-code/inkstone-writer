namespace Inkstone.Core.Models;

public static class CloudBackupProviderIds
{
    public const string OneDrive = "onedrive";
    public const string WebDav = "webdav";
}

public sealed class CloudBackupSettings
{
    public const int CurrentSchemaVersion = 1;
    public const string DefaultRemoteFolder = "Inkstone Backups";

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public bool Enabled { get; set; }
    public bool AutoUploadEnabled { get; set; } = true;
    public string ProviderId { get; set; } = string.Empty;
    public string OneDriveClientId { get; set; } = string.Empty;
    public string WebDavEndpoint { get; set; } = string.Empty;
    public bool WebDavAllowInsecureHttp { get; set; }
    public string RemoteFolder { get; set; } = DefaultRemoteFolder;
    public string AccountLabel { get; set; } = string.Empty;
    public DateTimeOffset? LastSuccessfulSyncAt { get; set; }

    public CloudBackupSettings Copy() => new()
    {
        SchemaVersion = SchemaVersion,
        Enabled = Enabled,
        AutoUploadEnabled = AutoUploadEnabled,
        ProviderId = ProviderId,
        OneDriveClientId = OneDriveClientId,
        WebDavEndpoint = WebDavEndpoint,
        WebDavAllowInsecureHttp = WebDavAllowInsecureHttp,
        RemoteFolder = RemoteFolder,
        AccountLabel = AccountLabel,
        LastSuccessfulSyncAt = LastSuccessfulSyncAt,
    };

    public static CloudBackupSettings Normalize(CloudBackupSettings? value)
    {
        var settings = value ?? new CloudBackupSettings();
        if (settings.SchemaVersion > CurrentSchemaVersion)
            throw new InvalidDataException($"云备份设置版本 {settings.SchemaVersion} 高于当前支持版本。");

        settings.SchemaVersion = CurrentSchemaVersion;
        settings.ProviderId = NormalizeProviderId(settings.ProviderId);
        settings.OneDriveClientId = Limit(settings.OneDriveClientId, 128);
        settings.WebDavEndpoint = Limit(settings.WebDavEndpoint, 2048);
        settings.RemoteFolder = NormalizeRemoteFolder(settings.RemoteFolder);
        settings.AccountLabel = Limit(settings.AccountLabel, 160);
        if (settings.Enabled && settings.ProviderId.Length == 0) settings.Enabled = false;
        return settings;
    }

    private static string NormalizeProviderId(string? value)
    {
        var providerId = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return providerId is CloudBackupProviderIds.OneDrive or CloudBackupProviderIds.WebDav
            ? providerId
            : string.Empty;
    }

    private static string NormalizeRemoteFolder(string? value)
    {
        var segments = (value ?? string.Empty)
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(segment => segment is not "." and not "..")
            .Select(segment => Limit(segment, 80))
            .Where(segment => segment.Length > 0)
            .Take(6);
        var normalized = string.Join('/', segments);
        return normalized.Length == 0 ? DefaultRemoteFolder : normalized;
    }

    private static string Limit(string? value, int maximumLength)
    {
        var normalized = value?.Trim() ?? string.Empty;
        return normalized.Length <= maximumLength ? normalized : normalized[..maximumLength];
    }
}
