using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class CloudBackupService : IDisposable
{
    private readonly ICloudBackupCredentialStore _credentialStore;
    private readonly Func<string, ICloudBackupProvider> _providerFactory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ICloudBackupProvider? _provider;
    private bool _disposed;

    public CloudBackupService(
        ICloudBackupCredentialStore credentialStore,
        Func<string, ICloudBackupProvider>? providerFactory = null)
    {
        _credentialStore = credentialStore ?? throw new ArgumentNullException(nameof(credentialStore));
        _providerFactory = providerFactory ?? CreateProvider;
    }

    public CloudBackupConnectionInfo? CurrentConnection => _provider?.CurrentConnection;
    public bool IsConnected => _provider?.IsConnected == true;

    public Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> ConnectInteractiveAsync(
        CloudBackupSettings settings,
        CloudBackupCredential? suppliedCredential = null,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ConnectCoreAsync(settings, suppliedCredential, true, progress, cancellationToken);

    public Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> RestoreConnectionAsync(
        CloudBackupSettings settings,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ConnectCoreAsync(settings, null, false, progress, cancellationToken);

    public async Task<CloudBackupOperationResult<CloudBackupItem>> UploadFileAsync(
        CloudBackupSettings settings,
        string localPath,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectedCoreAsync(settings, progress, cancellationToken).ConfigureAwait(false);
            if (!connection.IsSuccess)
                return CopyFailure<CloudBackupItem>(connection);
            if (!File.Exists(localPath))
                return CloudBackupOperationResult<CloudBackupItem>.Failure(
                    CloudBackupErrorCode.NotFound, "待上传的本机备份不存在。");

            await using var stream = new FileStream(
                localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            var result = await _provider!.UploadAsync(
                Path.GetFileName(localPath), stream, "application/json", progress, cancellationToken)
                .ConfigureAwait(false);
            await PersistCredentialAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CloudBackupOperationResult<IReadOnlyList<CloudBackupItem>>> ListAsync(
        CloudBackupSettings settings,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectedCoreAsync(settings, null, cancellationToken).ConfigureAwait(false);
            if (!connection.IsSuccess)
                return CopyFailure<IReadOnlyList<CloudBackupItem>>(connection);
            var result = await _provider!.ListAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            await PersistCredentialAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CloudBackupOperationResult<string>> DownloadToDirectoryAsync(
        CloudBackupSettings settings,
        CloudBackupItem item,
        string targetDirectory,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);
        if (item.IsDirectory)
            return CloudBackupOperationResult<string>.Failure(
                CloudBackupErrorCode.InvalidConfiguration, "不能把远端目录作为备份下载。");

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectedCoreAsync(settings, progress, cancellationToken).ConfigureAwait(false);
            if (!connection.IsSuccess) return CopyFailure<string>(connection);

            Directory.CreateDirectory(targetDirectory);
            var safeName = Path.GetFileName(item.Name);
            if (safeName.Length == 0 || !safeName.StartsWith("library-", StringComparison.OrdinalIgnoreCase)
                                     || !safeName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return CloudBackupOperationResult<string>.Failure(
                    CloudBackupErrorCode.InvalidConfiguration, "远端项目不是砚台书库备份。");
            var targetPath = Path.Combine(targetDirectory, safeName);
            if (File.Exists(targetPath))
                return CloudBackupOperationResult<string>.Success(targetPath, "该云端版本已存在于本机。");

            var temporaryPath = targetPath + $".{Guid.NewGuid():N}.download";
            try
            {
                await using (var stream = new FileStream(
                                 temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                 81920, useAsync: true))
                {
                    var result = await _provider!.DownloadAsync(
                        item.RemotePath, stream, progress, cancellationToken).ConfigureAwait(false);
                    if (!result.IsSuccess)
                        return CloudBackupOperationResult<string>.Failure(
                            result.ErrorCode, result.Message, result.RetryAfter);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                File.Move(temporaryPath, targetPath);
                await PersistCredentialAsync(cancellationToken).ConfigureAwait(false);
                return CloudBackupOperationResult<string>.Success(targetPath, "云端版本已下载到本机。");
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

    public async Task DisconnectAsync(
        string providerId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _provider?.Disconnect();
            _provider?.Dispose();
            _provider = null;
            await _credentialStore.DeleteAsync(providerId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ResetConnectionAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _provider?.Disconnect();
            _provider?.Dispose();
            _provider = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> ConnectCoreAsync(
        CloudBackupSettings settings,
        CloudBackupCredential? suppliedCredential,
        bool allowInteractive,
        IProgress<CloudBackupProgress>? progress,
        CancellationToken cancellationToken)
    {
        settings = CloudBackupSettings.Normalize(settings.Copy());
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureProvider(settings.ProviderId);
            var credential = suppliedCredential
                             ?? await _credentialStore.ReadAsync(settings.ProviderId, cancellationToken)
                                 .ConfigureAwait(false);
            var result = await _provider!.ConnectAsync(
                BuildOptions(settings, allowInteractive), credential, progress, cancellationToken)
                .ConfigureAwait(false);
            if (result.IsSuccess)
                await PersistCredentialAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> EnsureConnectedCoreAsync(
        CloudBackupSettings settings,
        IProgress<CloudBackupProgress>? progress,
        CancellationToken cancellationToken)
    {
        settings = CloudBackupSettings.Normalize(settings.Copy());
        if (!settings.Enabled)
            return CloudBackupOperationResult<CloudBackupConnectionInfo>.Failure(
                CloudBackupErrorCode.InvalidConfiguration, "云端直连尚未启用。");
        if (_provider?.IsConnected == true
            && string.Equals(_provider.Descriptor.Id, settings.ProviderId, StringComparison.OrdinalIgnoreCase))
            return CloudBackupOperationResult<CloudBackupConnectionInfo>.Success(
                _provider.CurrentConnection!, "云端连接已恢复。");

        EnsureProvider(settings.ProviderId);
        var credential = await _credentialStore.ReadAsync(settings.ProviderId, cancellationToken)
            .ConfigureAwait(false);
        var result = await _provider!.ConnectAsync(
            BuildOptions(settings, false), credential, progress, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
            await PersistCredentialAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    private void EnsureProvider(string providerId)
    {
        if (_provider is not null
            && string.Equals(_provider.Descriptor.Id, providerId, StringComparison.OrdinalIgnoreCase)) return;
        _provider?.Dispose();
        _provider = _providerFactory(providerId);
    }

    private async Task PersistCredentialAsync(CancellationToken cancellationToken)
    {
        if (_provider?.CurrentCredential is not { } credential) return;
        await _credentialStore.WriteAsync(
            _provider.Descriptor.Id, credential, cancellationToken).ConfigureAwait(false);
    }

    private static CloudBackupConnectionOptions BuildOptions(
        CloudBackupSettings settings,
        bool allowInteractive) => new()
    {
        ProviderId = settings.ProviderId,
        ClientId = settings.OneDriveClientId,
        Endpoint = Uri.TryCreate(settings.WebDavEndpoint, UriKind.Absolute, out var endpoint) ? endpoint : null,
        RemoteFolder = settings.RemoteFolder,
        AllowInsecureHttp = settings.WebDavAllowInsecureHttp,
        AllowInteractiveAuthentication = allowInteractive,
    };

    private static ICloudBackupProvider CreateProvider(string providerId) => providerId switch
    {
        CloudBackupProviderIds.OneDrive => new OneDriveCloudBackupProvider(),
        CloudBackupProviderIds.WebDav => new WebDavCloudBackupProvider(),
        _ => throw new InvalidOperationException($"不支持的云备份服务：{providerId}"),
    };

    private static CloudBackupOperationResult<T> CopyFailure<T>(CloudBackupOperationResult result) =>
        CloudBackupOperationResult<T>.Failure(result.ErrorCode, result.Message, result.RetryAfter);

    public void Dispose()
    {
        if (_disposed) return;
        _provider?.Dispose();
        _gate.Dispose();
        _disposed = true;
    }
}
