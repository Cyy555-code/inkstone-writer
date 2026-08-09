using System.Collections.Concurrent;
using System.IO;
using System.Threading.Channels;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public sealed record CloudBackupStatus(
    string Message,
    bool IsError = false,
    string FileName = "");

public sealed class CloudBackupCoordinator : IDisposable
{
    private readonly CloudBackupSettingsStore _settingsStore;
    private readonly CloudBackupService _service;
    private readonly Channel<string> _uploadQueue = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false,
    });
    private readonly ConcurrentDictionary<string, byte> _queuedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _settingsGate = new(1, 1);
    private readonly object _settingsLock = new();
    private readonly Task _worker;
    private Task _restoreTask = Task.CompletedTask;
    private CloudBackupSettings _settings = new();
    private string _localBackupDirectory = string.Empty;
    private bool _disposed;

    public CloudBackupCoordinator(string dataDirectory)
    {
        _settingsStore = new CloudBackupSettingsStore(dataDirectory);
        _service = new CloudBackupService(new WindowsCloudBackupCredentialStore());
        _worker = Task.Run(ProcessUploadsAsync);
    }

    public event EventHandler<CloudBackupStatus>? StatusChanged;

    public CloudBackupSettings Settings
    {
        get
        {
            lock (_settingsLock) return _settings.Copy();
        }
    }

    public CloudBackupConnectionInfo? CurrentConnection => _service.CurrentConnection;

    public async Task InitializeAsync(
        string localBackupDirectory,
        CancellationToken cancellationToken = default)
    {
        _localBackupDirectory = Path.GetFullPath(localBackupDirectory);
        CloudBackupSettings loaded;
        try { loaded = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false); }
        catch { loaded = new CloudBackupSettings(); }
        SetSettings(loaded);
        if (!loaded.Enabled || string.IsNullOrWhiteSpace(loaded.ProviderId)) return;
        _restoreTask = RestoreAndReconcileAsync(loaded);
    }

    public void SetLocalBackupDirectory(string directory) =>
        _localBackupDirectory = Path.GetFullPath(directory);

    public async Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> ConnectAsync(
        CloudBackupSettings settings,
        CloudBackupCredential? credential,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = CloudBackupSettings.Normalize(settings.Copy());
        var previous = Settings;
        if (!string.IsNullOrWhiteSpace(previous.ProviderId)
            && !string.Equals(previous.ProviderId, normalized.ProviderId, StringComparison.OrdinalIgnoreCase))
            await _service.ResetConnectionAsync(cancellationToken).ConfigureAwait(false);

        var result = await _service.ConnectInteractiveAsync(
            normalized, credential, progress, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess || result.Value is null)
        {
            RaiseStatus(result.Message, isError: true);
            return result;
        }

        normalized.Enabled = true;
        normalized.AccountLabel = result.Value.AccountDisplayName;
        await SaveSettingsAsync(
            normalized, cancellationToken, preserveCurrentConnection: true).ConfigureAwait(false);
        RaiseStatus(result.Message);
        await QueueMissingLocalBackupsAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task SaveSettingsAsync(
        CloudBackupSettings settings,
        CancellationToken cancellationToken = default,
        bool preserveCurrentConnection = false)
    {
        var normalized = CloudBackupSettings.Normalize(settings.Copy());
        await _settingsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previous = Settings;
            if (!preserveCurrentConnection && ConnectionConfigurationChanged(previous, normalized))
                await _service.ResetConnectionAsync(cancellationToken).ConfigureAwait(false);
            await _settingsStore.SaveAsync(normalized, cancellationToken).ConfigureAwait(false);
            SetSettings(normalized);
        }
        finally
        {
            _settingsGate.Release();
        }
    }

    public async Task DisconnectAsync(
        string providerId,
        CancellationToken cancellationToken = default)
    {
        await _service.DisconnectAsync(providerId, cancellationToken).ConfigureAwait(false);
        var settings = Settings;
        if (string.Equals(settings.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
        {
            settings.Enabled = false;
            settings.AccountLabel = string.Empty;
            await SaveSettingsAsync(settings, cancellationToken).ConfigureAwait(false);
        }
        RaiseStatus("云备份已断开");
    }

    public Task<CloudBackupOperationResult<IReadOnlyList<CloudBackupItem>>> ListAsync(
        CancellationToken cancellationToken = default) =>
        _service.ListAsync(Settings, cancellationToken);

    public Task<CloudBackupOperationResult<string>> DownloadAsync(
        CloudBackupItem item,
        string targetDirectory,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        _service.DownloadToDirectoryAsync(
            Settings, item, targetDirectory, progress, cancellationToken);

    public void QueueUpload(LibraryBackupInfo? backup)
    {
        if (backup is null) return;
        QueueUpload(backup.Path);
    }

    public void QueueUpload(string localPath)
    {
        var settings = Settings;
        if (!settings.Enabled || !settings.AutoUploadEnabled || !File.Exists(localPath)) return;
        var fullPath = Path.GetFullPath(localPath);
        if (!_queuedPaths.TryAdd(fullPath, 0)) return;
        if (!_uploadQueue.Writer.TryWrite(fullPath)) _queuedPaths.TryRemove(fullPath, out _);
    }

    private async Task QueueMissingLocalBackupsAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_localBackupDirectory)) return;
        var remote = await _service.ListAsync(Settings, cancellationToken).ConfigureAwait(false);
        if (!remote.IsSuccess || remote.Value is null)
        {
            RaiseStatus(remote.Message, isError: true);
            return;
        }
        var names = remote.Value
            .Where(item => !item.IsDirectory)
            .Select(item => item.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(
                     _localBackupDirectory, "library-*.json", SearchOption.TopDirectoryOnly))
        {
            if (!names.Contains(Path.GetFileName(path))) QueueUpload(path);
        }
    }

    private async Task RestoreAndReconcileAsync(CloudBackupSettings settings)
    {
        try
        {
            var restored = await _service.RestoreConnectionAsync(
                settings, cancellationToken: _shutdown.Token).ConfigureAwait(false);
            if (!restored.IsSuccess)
            {
                RaiseStatus(restored.Message, isError: true);
                return;
            }
            RaiseStatus($"已恢复 {restored.Value?.ProviderDisplayName} 云备份连接");
            await QueueMissingLocalBackupsAsync(_shutdown.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            RaiseStatus($"云备份暂不可用：{error.Message}", isError: true);
        }
    }

    private async Task ProcessUploadsAsync()
    {
        try
        {
            await foreach (var path in _uploadQueue.Reader.ReadAllAsync(_shutdown.Token))
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    RaiseStatus("正在上传云端版本...", fileName: Path.GetFileName(path));
                    var result = await _service.UploadFileAsync(
                        Settings, path, cancellationToken: _shutdown.Token).ConfigureAwait(false);
                    if (!result.IsSuccess)
                    {
                        RaiseStatus(result.Message, isError: true, fileName: Path.GetFileName(path));
                        continue;
                    }
                    await RecordSuccessfulSyncAsync(_shutdown.Token).ConfigureAwait(false);
                    RaiseStatus("云端版本已同步", fileName: Path.GetFileName(path));
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception error)
                {
                    RaiseStatus($"云备份暂不可用：{error.Message}", isError: true, fileName: Path.GetFileName(path));
                }
                finally
                {
                    _queuedPaths.TryRemove(path, out _);
                }
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
    }

    private async Task RecordSuccessfulSyncAsync(CancellationToken cancellationToken)
    {
        await _settingsGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var settings = Settings;
            settings.LastSuccessfulSyncAt = DateTimeOffset.Now;
            await _settingsStore.SaveAsync(settings, cancellationToken).ConfigureAwait(false);
            SetSettings(settings);
        }
        finally
        {
            _settingsGate.Release();
        }
    }

    private void SetSettings(CloudBackupSettings settings)
    {
        lock (_settingsLock) _settings = CloudBackupSettings.Normalize(settings.Copy());
    }

    private static bool ConnectionConfigurationChanged(
        CloudBackupSettings previous,
        CloudBackupSettings next) =>
        !string.Equals(previous.ProviderId, next.ProviderId, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(previous.OneDriveClientId, next.OneDriveClientId, StringComparison.Ordinal)
        || !string.Equals(previous.WebDavEndpoint, next.WebDavEndpoint, StringComparison.OrdinalIgnoreCase)
        || previous.WebDavAllowInsecureHttp != next.WebDavAllowInsecureHttp
        || !string.Equals(previous.RemoteFolder, next.RemoteFolder, StringComparison.Ordinal);

    private void RaiseStatus(string message, bool isError = false, string fileName = "") =>
        StatusChanged?.Invoke(this, new CloudBackupStatus(message, isError, fileName));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _uploadQueue.Writer.TryComplete();
        _shutdown.Cancel();
        _ = Task.WhenAll(_worker, _restoreTask).ContinueWith(_ =>
        {
            _service.Dispose();
            _settingsGate.Dispose();
            _shutdown.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
