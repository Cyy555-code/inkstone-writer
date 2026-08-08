namespace Inkstone.Core.Models;

public sealed class BackupSettings
{
    public const int CurrentSchemaVersion = 1;
    public const int DefaultRetentionCount = 30;
    public const int MinimumRetentionCount = 3;
    public const int MaximumRetentionCount = 500;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string DirectoryPath { get; set; } = string.Empty;
    public int RetentionCount { get; set; } = DefaultRetentionCount;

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
        return settings;
    }

    public BackupSettings Copy() => new()
    {
        SchemaVersion = SchemaVersion,
        DirectoryPath = DirectoryPath,
        RetentionCount = RetentionCount,
    };
}
