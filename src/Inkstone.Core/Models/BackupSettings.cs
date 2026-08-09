namespace Inkstone.Core.Models;

public sealed class BackupSettings
{
    public const int CurrentSchemaVersion = 2;
    public const int DefaultRetentionCount = 30;
    public const int MinimumRetentionCount = 3;
    public const int MaximumRetentionCount = 500;
    public const string LocalProviderId = "local";
    public const string CustomSyncProviderId = "custom-sync";

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string DirectoryPath { get; set; } = string.Empty;
    public int RetentionCount { get; set; } = DefaultRetentionCount;
    public BackupConnectionMode ConnectionMode { get; set; } = BackupConnectionMode.LocalFolder;
    public string ProviderId { get; set; } = LocalProviderId;

    public static BackupSettings Normalize(BackupSettings? value)
    {
        var settings = value ?? new BackupSettings();
        if (settings.SchemaVersion > CurrentSchemaVersion)
            throw new InvalidDataException($"备份设置版本 {settings.SchemaVersion} 高于当前支持版本。");
        settings.SchemaVersion = CurrentSchemaVersion;
        settings.DirectoryPath = (settings.DirectoryPath ?? string.Empty).Trim();
        settings.RetentionCount = settings.RetentionCount is >= MinimumRetentionCount and <= MaximumRetentionCount
            ? settings.RetentionCount
            : DefaultRetentionCount;
        settings.ConnectionMode = Enum.IsDefined(settings.ConnectionMode)
            ? settings.ConnectionMode
            : BackupConnectionMode.LocalFolder;
        settings.ProviderId = NormalizeProviderId(settings.ProviderId);
        if (settings.ConnectionMode == BackupConnectionMode.LocalFolder)
            settings.ProviderId = LocalProviderId;
        else if (settings.ProviderId == LocalProviderId)
            settings.ProviderId = CustomSyncProviderId;
        return settings;
    }

    public BackupSettings Copy() => new()
    {
        SchemaVersion = SchemaVersion,
        DirectoryPath = DirectoryPath,
        RetentionCount = RetentionCount,
        ConnectionMode = ConnectionMode,
        ProviderId = ProviderId,
    };

    private static string NormalizeProviderId(string? value)
    {
        var providerId = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return providerId.Length is > 0 and <= 64
               && providerId.All(character => char.IsLetterOrDigit(character) || character is '-' or '_')
            ? providerId
            : LocalProviderId;
    }
}

public enum BackupConnectionMode
{
    LocalFolder,
    SyncedFolder,
}
