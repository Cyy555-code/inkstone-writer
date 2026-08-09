using System.Text;
using System.Text.Json;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class CloudBackupSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CloudBackupSettingsStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        FilePath = Path.Combine(dataDirectory, "cloud-backup-settings.json");
    }

    public string FilePath { get; }

    public async Task<CloudBackupSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath)) return new CloudBackupSettings();
            await using var stream = File.OpenRead(FilePath);
            var settings = await JsonSerializer.DeserializeAsync<CloudBackupSettings>(
                stream, JsonOptions, cancellationToken).ConfigureAwait(false);
            return CloudBackupSettings.Normalize(settings);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(CloudBackupSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var normalized = CloudBackupSettings.Normalize(settings.Copy());
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            var temporaryPath = FilePath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                var json = JsonSerializer.Serialize(normalized, JsonOptions);
                await File.WriteAllTextAsync(
                    temporaryPath, json, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
                File.Move(temporaryPath, FilePath, true);
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
