using System.Text;
using System.Text.Json;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class BackupSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public BackupSettingsStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        FilePath = Path.Combine(dataDirectory, "backup-settings.json");
    }

    public string FilePath { get; }

    public async Task<BackupSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(FilePath)) return new BackupSettings();
        await using var stream = File.OpenRead(FilePath);
        var settings = await JsonSerializer.DeserializeAsync<BackupSettings>(stream, JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        return BackupSettings.Normalize(settings);
    }

    public async Task SaveAsync(BackupSettings settings, CancellationToken cancellationToken = default)
    {
        settings = BackupSettings.Normalize(settings).Copy();
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temporaryPath = FilePath + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            await File.WriteAllTextAsync(temporaryPath, json, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, FilePath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    public static string ResolveDirectory(ProjectStorage storage, BackupSettings settings) =>
        string.IsNullOrWhiteSpace(settings.DirectoryPath)
            ? Path.Combine(storage.DataDirectory, "Backups")
            : Path.GetFullPath(settings.DirectoryPath);

    public static void ValidateDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var fullPath = Path.GetFullPath(directory);
        Directory.CreateDirectory(fullPath);
        var probePath = Path.Combine(fullPath, $".inkstone-write-test-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(probePath, "inkstone", new UTF8Encoding(false));
        }
        finally
        {
            if (File.Exists(probePath)) File.Delete(probePath);
        }
    }
}
