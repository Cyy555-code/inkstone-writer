using System.Text;
using System.Text.Json;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class AppUpdateSettingsStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AppUpdateSettingsStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        FilePath = Path.Combine(Path.GetFullPath(dataDirectory), "update-config.json");
    }

    public string FilePath { get; }

    public async Task<AppUpdateSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath)) return new AppUpdateSettings();
            await using var stream = File.OpenRead(FilePath);
            var settings = await JsonSerializer.DeserializeAsync<AppUpdateSettings>(
                stream, SettingsJson.Options, cancellationToken).ConfigureAwait(false);
            return Normalize(settings);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("更新设置文件格式无效。", error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(AppUpdateSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SettingsJson.WriteAtomicallyAsync(FilePath, Normalize(settings), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static AppUpdateSettings Normalize(AppUpdateSettings? settings)
    {
        settings ??= new AppUpdateSettings();
        if (settings.SchemaVersion > AppUpdateSettings.CurrentSchemaVersion)
            throw new InvalidDataException($"更新设置版本 {settings.SchemaVersion} 高于当前支持版本。");
        settings.SchemaVersion = AppUpdateSettings.CurrentSchemaVersion;
        settings.CheckIntervalHours = Math.Clamp(settings.CheckIntervalHours, 1, 168);
        settings.FeedUrl = settings.FeedUrl?.Trim() ?? string.Empty;
        return settings;
    }
}

public sealed class EditorPreferencesStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public EditorPreferencesStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        FilePath = Path.Combine(Path.GetFullPath(dataDirectory), "editor-preferences.json");
    }

    public string FilePath { get; }

    public async Task<EditorPreferences> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath)) return new EditorPreferences();
            await using var stream = File.OpenRead(FilePath);
            var preferences = await JsonSerializer.DeserializeAsync<EditorPreferences>(
                stream, SettingsJson.Options, cancellationToken).ConfigureAwait(false);
            if (preferences?.SchemaVersion > EditorPreferences.CurrentSchemaVersion)
                throw new InvalidDataException($"编辑偏好版本 {preferences.SchemaVersion} 高于当前支持版本。");
            return EditorPreferences.Normalize(preferences);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("编辑偏好文件格式无效。", error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(EditorPreferences preferences, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SettingsJson.WriteAtomicallyAsync(
                FilePath, EditorPreferences.Normalize(preferences.Copy()), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}

internal static class SettingsJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static async Task WriteAtomicallyAsync<T>(string path, T value, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("设置文件路径无效。");
        Directory.CreateDirectory(directory);
        var temporaryPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            var content = JsonSerializer.Serialize(value, Options);
            await File.WriteAllTextAsync(temporaryPath, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
}
