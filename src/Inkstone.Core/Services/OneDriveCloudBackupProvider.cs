using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class OneDriveCloudBackupProvider : ICloudBackupProvider
{
    public const string ProviderId = "onedrive";
    public const long MaximumSimpleUploadSize = 250L * 1024 * 1024;
    public const string DefaultScopes = "offline_access Files.ReadWrite.AppFolder User.Read";

    private const string GraphBaseUrl = "https://graph.microsoft.com/v1.0";
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly Func<DateTimeOffset> _utcNow;
    private string _clientId = string.Empty;
    private string _tenant = "common";
    private string _accessToken = string.Empty;
    private string _refreshToken = string.Empty;
    private DateTimeOffset _accessExpiresAt = DateTimeOffset.MinValue;
    private bool _disposed;

    public OneDriveCloudBackupProvider(
        HttpClient? httpClient = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _ownsHttpClient = httpClient is null;
        _delayAsync = delayAsync ?? ((delay, cancellationToken) => Task.Delay(delay, cancellationToken));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public CloudBackupProviderDescriptor Descriptor { get; } = new(
        ProviderId,
        "OneDrive",
        CloudBackupProviderCapabilities.DeviceCodeAuthentication
        | CloudBackupProviderCapabilities.List
        | CloudBackupProviderCapabilities.Upload
        | CloudBackupProviderCapabilities.Download
        | CloudBackupProviderCapabilities.Delete
        | CloudBackupProviderCapabilities.CreateDirectory);

    public CloudBackupConnectionInfo? CurrentConnection { get; private set; }
    public CloudBackupCredential? CurrentCredential => string.IsNullOrWhiteSpace(_refreshToken)
        ? null
        : new CloudBackupCredential
        {
            AccessToken = _accessToken,
            RefreshToken = _refreshToken,
            ExpiresAt = _accessExpiresAt,
            AccountLabel = CurrentConnection?.AccountDisplayName ?? string.Empty,
        };
    public bool IsConnected => CurrentConnection is not null && !string.IsNullOrWhiteSpace(_refreshToken);

    public async Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> ConnectAsync(
        CloudBackupConnectionOptions options,
        CloudBackupCredential? credential = null,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(options);
        if (!string.Equals(options.ProviderId, ProviderId, StringComparison.OrdinalIgnoreCase))
            return InvalidConnection("连接参数不是 OneDrive 配置。");
        var clientId = options.ClientId?.Trim() ?? string.Empty;
        var tenant = options.Tenant?.Trim() ?? string.Empty;
        if (clientId.Length is 0 or > 256)
            return InvalidConnection("请填写 Microsoft 应用的 Client ID。");
        if (tenant.Length is 0 or > 128
            || tenant.Any(character => !char.IsLetterOrDigit(character)
                                       && character is not '-' and not '_' and not '.'))
            return InvalidConnection("Microsoft 租户值无效。");

        Disconnect();
        _clientId = clientId;
        _tenant = tenant;
        if (!string.IsNullOrWhiteSpace(credential?.RefreshToken))
        {
            _refreshToken = credential.RefreshToken;
            _accessToken = credential.AccessToken;
            _accessExpiresAt = credential.ExpiresAt ?? DateTimeOffset.MinValue;
            progress?.Report(new CloudBackupProgress(
                CloudBackupProgressStage.Connecting,
                "正在恢复 OneDrive 登录..."));
            var restored = await EnsureAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            if (restored.IsSuccess)
            {
                var restoredIdentity = await LoadIdentityAndRootAsync(cancellationToken).ConfigureAwait(false);
                if (restoredIdentity.IsSuccess && restoredIdentity.Value is not null)
                {
                    CurrentConnection = restoredIdentity.Value;
                    return restoredIdentity;
                }
            }
            _accessToken = string.Empty;
            _refreshToken = string.Empty;
            _accessExpiresAt = DateTimeOffset.MinValue;
        }
        if (!options.AllowInteractiveAuthentication)
            return CloudBackupOperationResult<CloudBackupConnectionInfo>.Failure(
                CloudBackupErrorCode.AuthenticationRequired,
                "OneDrive 登录已失效，请重新连接。");
        progress?.Report(new CloudBackupProgress(
            CloudBackupProgressStage.Connecting,
            "正在向 Microsoft 请求设备登录代码..."));

        var deviceCodeResult = await RequestDeviceCodeAsync(cancellationToken).ConfigureAwait(false);
        if (!deviceCodeResult.IsSuccess || deviceCodeResult.Value is null)
            return CopyFailure<CloudBackupConnectionInfo>(deviceCodeResult);

        var pending = deviceCodeResult.Value;
        progress?.Report(new CloudBackupProgress(
            CloudBackupProgressStage.WaitingForAuthorization,
            pending.PublicAuthorization.Message,
            DeviceAuthorization: pending.PublicAuthorization));

        var tokenResult = await PollForTokenAsync(pending, cancellationToken).ConfigureAwait(false);
        if (!tokenResult.IsSuccess)
        {
            Disconnect();
            return CopyFailure<CloudBackupConnectionInfo>(tokenResult);
        }

        progress?.Report(new CloudBackupProgress(
            CloudBackupProgressStage.TestingConnection,
            "登录成功，正在检查 OneDrive 应用目录..."));
        var identityResult = await LoadIdentityAndRootAsync(cancellationToken).ConfigureAwait(false);
        if (!identityResult.IsSuccess || identityResult.Value is null)
        {
            Disconnect();
            return identityResult;
        }

        CurrentConnection = identityResult.Value;
        progress?.Report(new CloudBackupProgress(
            CloudBackupProgressStage.Completed,
            $"已连接 OneDrive：{CurrentConnection.AccountDisplayName}"));
        return CloudBackupOperationResult<CloudBackupConnectionInfo>.Success(
            CurrentConnection,
            "OneDrive 连接成功。");
    }

    public async Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> TestConnectionAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!IsConnected || CurrentConnection is null)
            return NotConnected<CloudBackupConnectionInfo>();

        var call = await SendGraphAsync(
            () => new HttpRequestMessage(HttpMethod.Get, $"{GraphBaseUrl}/me/drive/special/approot"),
            cancellationToken).ConfigureAwait(false);
        if (call.Failure is not null)
            return CopyFailure<CloudBackupConnectionInfo>(call.Failure);
        using var response = call.Response!;
        if (!response.IsSuccessStatusCode)
            return await GraphFailureAsync<CloudBackupConnectionInfo>(
                response, "测试 OneDrive 连接", cancellationToken).ConfigureAwait(false);
        return CloudBackupOperationResult<CloudBackupConnectionInfo>.Success(
            CurrentConnection,
            "OneDrive 连接可用。");
    }

    public async Task<CloudBackupOperationResult> EnsureDirectoryAsync(
        string remotePath,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!IsConnected) return NotConnected();
        string normalized;
        try { normalized = CloudBackupPath.Normalize(remotePath); }
        catch (ArgumentException error)
        {
            return CloudBackupOperationResult.Failure(
                CloudBackupErrorCode.InvalidConfiguration, error.Message);
        }
        if (normalized.Length == 0) return CloudBackupOperationResult.Success("应用目录已就绪。");

        var current = string.Empty;
        foreach (var segment in normalized.Split('/'))
        {
            cancellationToken.ThrowIfCancellationRequested();
            current = current.Length == 0 ? segment : $"{current}/{segment}";
            progress?.Report(new CloudBackupProgress(
                CloudBackupProgressStage.CreatingDirectory,
                $"正在检查远端目录：{current}"));

            var encodedCurrent = CloudBackupPath.Encode(current);
            var lookup = await SendGraphAsync(
                () => new HttpRequestMessage(
                    HttpMethod.Get,
                    $"{GraphBaseUrl}/me/drive/special/approot:/{encodedCurrent}"),
                cancellationToken).ConfigureAwait(false);
            if (lookup.Failure is not null) return lookup.Failure;
            using (var lookupResponse = lookup.Response!)
            {
                if (lookupResponse.IsSuccessStatusCode)
                {
                    try
                    {
                        using var document = JsonDocument.Parse(
                            await lookupResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
                        if (!document.RootElement.TryGetProperty("folder", out _))
                            return CloudBackupOperationResult.Failure(
                                CloudBackupErrorCode.Conflict,
                                $"远端已有同名文件，无法创建目录：{current}");
                        continue;
                    }
                    catch (JsonException)
                    {
                        return CloudBackupOperationResult.Failure(
                            CloudBackupErrorCode.InvalidResponse,
                            "OneDrive 返回了无法识别的目录信息。");
                    }
                }
                if (lookupResponse.StatusCode != HttpStatusCode.NotFound)
                    return await GraphFailureAsync(
                        lookupResponse, "检查 OneDrive 目录", cancellationToken).ConfigureAwait(false);
            }

            var parent = CloudBackupPath.Parent(current);
            var childrenUrl = parent.Length == 0
                ? $"{GraphBaseUrl}/me/drive/special/approot/children"
                : $"{GraphBaseUrl}/me/drive/special/approot:/{CloudBackupPath.Encode(parent)}:/children";
            var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["name"] = segment,
                ["folder"] = new Dictionary<string, object?>(),
                ["@microsoft.graph.conflictBehavior"] = "fail",
            });
            var create = await SendGraphAsync(
                () => new HttpRequestMessage(HttpMethod.Post, childrenUrl)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                },
                cancellationToken).ConfigureAwait(false);
            if (create.Failure is not null) return create.Failure;
            using var createResponse = create.Response!;
            if (!createResponse.IsSuccessStatusCode)
                return await GraphFailureAsync(
                    createResponse, "创建 OneDrive 目录", cancellationToken).ConfigureAwait(false);
        }

        return CloudBackupOperationResult.Success("OneDrive 目录已就绪。");
    }

    public async Task<CloudBackupOperationResult<IReadOnlyList<CloudBackupItem>>> ListAsync(
        string remoteDirectory = "",
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!IsConnected) return NotConnected<IReadOnlyList<CloudBackupItem>>();
        string normalized;
        try { normalized = CloudBackupPath.Normalize(remoteDirectory); }
        catch (ArgumentException error)
        {
            return CloudBackupOperationResult<IReadOnlyList<CloudBackupItem>>.Failure(
                CloudBackupErrorCode.InvalidConfiguration, error.Message);
        }

        var url = normalized.Length == 0
            ? $"{GraphBaseUrl}/me/drive/special/approot/children"
            : $"{GraphBaseUrl}/me/drive/special/approot:/{CloudBackupPath.Encode(normalized)}:/children";
        var items = new List<CloudBackupItem>();
        while (!string.IsNullOrWhiteSpace(url))
        {
            var currentUrl = url;
            if (!currentUrl.StartsWith(GraphBaseUrl + "/", StringComparison.OrdinalIgnoreCase))
                return CloudBackupOperationResult<IReadOnlyList<CloudBackupItem>>.Failure(
                    CloudBackupErrorCode.InvalidResponse,
                    "OneDrive 返回了不受信任的分页地址。");
            var call = await SendGraphAsync(
                () => new HttpRequestMessage(HttpMethod.Get, currentUrl),
                cancellationToken).ConfigureAwait(false);
            if (call.Failure is not null)
                return CopyFailure<IReadOnlyList<CloudBackupItem>>(call.Failure);
            using var response = call.Response!;
            if (!response.IsSuccessStatusCode)
                return await GraphFailureAsync<IReadOnlyList<CloudBackupItem>>(
                    response, "列举 OneDrive 文件", cancellationToken).ConfigureAwait(false);
            try
            {
                using var document = JsonDocument.Parse(
                    await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
                if (!document.RootElement.TryGetProperty("value", out var values)
                    || values.ValueKind != JsonValueKind.Array)
                    return CloudBackupOperationResult<IReadOnlyList<CloudBackupItem>>.Failure(
                        CloudBackupErrorCode.InvalidResponse,
                        "OneDrive 文件列表格式无效。");
                foreach (var value in values.EnumerateArray())
                    items.Add(ParseDriveItem(value, normalized));
                url = document.RootElement.TryGetProperty("@odata.nextLink", out var nextLink)
                    ? nextLink.GetString() ?? string.Empty
                    : string.Empty;
            }
            catch (Exception error) when (error is JsonException or FormatException)
            {
                return CloudBackupOperationResult<IReadOnlyList<CloudBackupItem>>.Failure(
                    CloudBackupErrorCode.InvalidResponse,
                    $"无法读取 OneDrive 文件列表：{error.Message}");
            }
        }

        return CloudBackupOperationResult<IReadOnlyList<CloudBackupItem>>.Success(
            items,
            $"已读取 {items.Count} 个远端项目。");
    }

    public async Task<CloudBackupOperationResult<CloudBackupItem>> UploadAsync(
        string remotePath,
        Stream content,
        string contentType = "application/json",
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(content);
        if (!content.CanRead)
            return CloudBackupOperationResult<CloudBackupItem>.Failure(
                CloudBackupErrorCode.InvalidConfiguration, "上传流不可读。");
        if (!IsConnected) return NotConnected<CloudBackupItem>();
        string normalized;
        try { normalized = CloudBackupPath.Normalize(remotePath, allowEmpty: false); }
        catch (ArgumentException error)
        {
            return CloudBackupOperationResult<CloudBackupItem>.Failure(
                CloudBackupErrorCode.InvalidConfiguration, error.Message);
        }

        long? total = content.CanSeek ? content.Length - content.Position : null;
        if (total is > MaximumSimpleUploadSize)
            return CloudBackupOperationResult<CloudBackupItem>.Failure(
                CloudBackupErrorCode.FileTooLarge,
                "OneDrive 第一版单文件上传上限为 250 MB。");
        var ensure = await EnsureDirectoryAsync(
            CloudBackupPath.Parent(normalized), progress, cancellationToken).ConfigureAwait(false);
        if (!ensure.IsSuccess) return CopyFailure<CloudBackupItem>(ensure);

        var token = await EnsureAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (!token.IsSuccess) return CopyFailure<CloudBackupItem>(token);
        var startPosition = content.CanSeek ? content.Position : 0;
        var attempts = content.CanSeek ? 2 : 1;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (content.CanSeek) content.Position = startPosition;
            using var request = new HttpRequestMessage(
                HttpMethod.Put,
                $"{GraphBaseUrl}/me/drive/special/approot:/{CloudBackupPath.Encode(normalized)}:/content");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
            var progressStream = new ProgressReadStream(
                content, progress, CloudBackupProgressStage.Uploading, $"正在上传 {normalized}", total);
            request.Content = new StreamContent(progressStream);
            request.Content.Headers.ContentType = MediaTypeHeaderValue.TryParse(contentType, out var mediaType)
                ? mediaType
                : new MediaTypeHeaderValue("application/octet-stream");
            if (total.HasValue) request.Content.Headers.ContentLength = total.Value;

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException error)
            {
                return CloudBackupOperationResult<CloudBackupItem>.Failure(
                    CloudBackupErrorCode.NetworkError,
                    $"上传 OneDrive 文件失败：{error.Message}");
            }
            using (response)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt + 1 < attempts)
                {
                    _accessToken = string.Empty;
                    var refresh = await EnsureAccessTokenAsync(cancellationToken).ConfigureAwait(false);
                    if (!refresh.IsSuccess) return CopyFailure<CloudBackupItem>(refresh);
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    return await GraphFailureAsync<CloudBackupItem>(
                        response, "上传 OneDrive 文件", cancellationToken).ConfigureAwait(false);
                try
                {
                    using var document = JsonDocument.Parse(
                        await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
                    var item = ParseDriveItem(document.RootElement, CloudBackupPath.Parent(normalized));
                    progress?.Report(new CloudBackupProgress(
                        CloudBackupProgressStage.Completed,
                        $"已上传 {normalized}",
                        total ?? 0,
                        total));
                    return CloudBackupOperationResult<CloudBackupItem>.Success(item, "文件上传成功。");
                }
                catch (Exception error) when (error is JsonException or FormatException)
                {
                    return CloudBackupOperationResult<CloudBackupItem>.Failure(
                        CloudBackupErrorCode.InvalidResponse,
                        $"OneDrive 已接收文件，但返回信息无法解析：{error.Message}");
                }
            }
        }

        return CloudBackupOperationResult<CloudBackupItem>.Failure(
            CloudBackupErrorCode.AuthenticationFailed,
            "OneDrive 登录已失效，请重新连接。");
    }

    public async Task<CloudBackupOperationResult> DownloadAsync(
        string remotePath,
        Stream destination,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite)
            return CloudBackupOperationResult.Failure(
                CloudBackupErrorCode.InvalidConfiguration, "下载目标流不可写。");
        if (!IsConnected) return NotConnected();
        string normalized;
        try { normalized = CloudBackupPath.Normalize(remotePath, allowEmpty: false); }
        catch (ArgumentException error)
        {
            return CloudBackupOperationResult.Failure(
                CloudBackupErrorCode.InvalidConfiguration, error.Message);
        }

        var call = await SendGraphAsync(
            () => new HttpRequestMessage(
                HttpMethod.Get,
                $"{GraphBaseUrl}/me/drive/special/approot:/{CloudBackupPath.Encode(normalized)}:/content"),
            cancellationToken).ConfigureAwait(false);
        if (call.Failure is not null) return call.Failure;
        using var response = call.Response!;
        if (!response.IsSuccessStatusCode)
            return await GraphFailureAsync(
                response, "下载 OneDrive 文件", cancellationToken).ConfigureAwait(false);
        var total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[81920];
        long transferred = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            transferred += read;
            progress?.Report(new CloudBackupProgress(
                CloudBackupProgressStage.Downloading,
                $"正在下载 {normalized}",
                transferred,
                total));
        }
        progress?.Report(new CloudBackupProgress(
            CloudBackupProgressStage.Completed,
            $"已下载 {normalized}",
            transferred,
            total));
        return CloudBackupOperationResult.Success("文件下载成功。");
    }

    public async Task<CloudBackupOperationResult> DeleteAsync(
        string remotePath,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!IsConnected) return NotConnected();
        string normalized;
        try { normalized = CloudBackupPath.Normalize(remotePath, allowEmpty: false); }
        catch (ArgumentException error)
        {
            return CloudBackupOperationResult.Failure(
                CloudBackupErrorCode.InvalidConfiguration, error.Message);
        }
        var call = await SendGraphAsync(
            () => new HttpRequestMessage(
                HttpMethod.Delete,
                $"{GraphBaseUrl}/me/drive/special/approot:/{CloudBackupPath.Encode(normalized)}"),
            cancellationToken).ConfigureAwait(false);
        if (call.Failure is not null) return call.Failure;
        using var response = call.Response!;
        if (!response.IsSuccessStatusCode)
            return await GraphFailureAsync(
                response, "删除 OneDrive 文件", cancellationToken).ConfigureAwait(false);
        return CloudBackupOperationResult.Success("远端文件已删除。");
    }

    public void Disconnect()
    {
        CurrentConnection = null;
        _accessToken = string.Empty;
        _refreshToken = string.Empty;
        _accessExpiresAt = DateTimeOffset.MinValue;
        _clientId = string.Empty;
        _tenant = "common";
    }

    public void Dispose()
    {
        if (_disposed) return;
        Disconnect();
        _tokenGate.Dispose();
        if (_ownsHttpClient) _httpClient.Dispose();
        _disposed = true;
    }

    private async Task<CloudBackupOperationResult<DeviceCodeResponse>> RequestDeviceCodeAsync(
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"https://login.microsoftonline.com/{Uri.EscapeDataString(_tenant)}/oauth2/v2.0/devicecode")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = _clientId,
                ["scope"] = DefaultScopes,
            }),
        };
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException error)
        {
            return CloudBackupOperationResult<DeviceCodeResponse>.Failure(
                CloudBackupErrorCode.NetworkError,
                $"无法连接 Microsoft 登录服务：{error.Message}");
        }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
                return await OAuthFailureAsync<DeviceCodeResponse>(
                    response, "请求设备登录代码", cancellationToken).ConfigureAwait(false);
            try
            {
                using var document = JsonDocument.Parse(
                    await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
                var root = document.RootElement;
                var deviceCode = RequiredString(root, "device_code");
                var userCode = RequiredString(root, "user_code");
                var verificationUri = RequiredString(root, "verification_uri");
                var expiresIn = root.GetProperty("expires_in").GetInt32();
                var interval = root.TryGetProperty("interval", out var intervalValue)
                    ? Math.Max(1, intervalValue.GetInt32())
                    : 5;
                var message = root.TryGetProperty("message", out var messageValue)
                    ? messageValue.GetString() ?? string.Empty
                    : $"请打开 {verificationUri} 并输入代码 {userCode}。";
                var authorization = new CloudDeviceAuthorization(
                    userCode,
                    verificationUri,
                    message,
                    _utcNow().AddSeconds(expiresIn),
                    TimeSpan.FromSeconds(interval));
                return CloudBackupOperationResult<DeviceCodeResponse>.Success(
                    new DeviceCodeResponse(deviceCode, authorization));
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException
                                          or KeyNotFoundException or FormatException)
            {
                return CloudBackupOperationResult<DeviceCodeResponse>.Failure(
                    CloudBackupErrorCode.InvalidResponse,
                    $"Microsoft 设备登录响应无效：{error.Message}");
            }
        }
    }

    private async Task<CloudBackupOperationResult> PollForTokenAsync(
        DeviceCodeResponse deviceCode,
        CancellationToken cancellationToken)
    {
        var interval = deviceCode.PublicAuthorization.PollingInterval;
        while (_utcNow() < deviceCode.PublicAuthorization.ExpiresAt)
        {
            await _delayAsync(interval, cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"https://login.microsoftonline.com/{Uri.EscapeDataString(_tenant)}/oauth2/v2.0/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                    ["client_id"] = _clientId,
                    ["device_code"] = deviceCode.DeviceCode,
                }),
            };
            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException error)
            {
                return CloudBackupOperationResult.Failure(
                    CloudBackupErrorCode.NetworkError,
                    $"等待 Microsoft 授权时网络连接失败：{error.Message}");
            }
            using (response)
            {
                if (response.IsSuccessStatusCode)
                    return await ApplyTokenResponseAsync(response, cancellationToken).ConfigureAwait(false);
                var errorCode = await ReadOAuthErrorCodeAsync(response, cancellationToken).ConfigureAwait(false);
                if (string.Equals(errorCode, "authorization_pending", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(errorCode, "slow_down", StringComparison.OrdinalIgnoreCase))
                {
                    interval += TimeSpan.FromSeconds(5);
                    continue;
                }
                if (string.Equals(errorCode, "authorization_declined", StringComparison.OrdinalIgnoreCase))
                    return CloudBackupOperationResult.Failure(
                        CloudBackupErrorCode.AuthorizationDeclined,
                        "用户取消了 OneDrive 授权。");
                if (string.Equals(errorCode, "expired_token", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(errorCode, "bad_verification_code", StringComparison.OrdinalIgnoreCase))
                    return CloudBackupOperationResult.Failure(
                        CloudBackupErrorCode.AuthorizationExpired,
                        "OneDrive 登录代码已过期，请重新连接。");
                return await OAuthFailureAsync(
                    response, "完成设备登录", cancellationToken).ConfigureAwait(false);
            }
        }
        return CloudBackupOperationResult.Failure(
            CloudBackupErrorCode.AuthorizationExpired,
            "OneDrive 登录代码已过期，请重新连接。");
    }

    private async Task<CloudBackupOperationResult> EnsureAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_accessToken)
            && _accessExpiresAt > _utcNow().AddMinutes(2))
            return CloudBackupOperationResult.Success();
        if (string.IsNullOrWhiteSpace(_refreshToken)
            || string.IsNullOrWhiteSpace(_clientId))
            return CloudBackupOperationResult.Failure(
                CloudBackupErrorCode.AuthenticationRequired,
                "OneDrive 尚未连接，请先登录。");

        await _tokenGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrWhiteSpace(_accessToken)
                && _accessExpiresAt > _utcNow().AddMinutes(2))
                return CloudBackupOperationResult.Success();
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"https://login.microsoftonline.com/{Uri.EscapeDataString(_tenant)}/oauth2/v2.0/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["client_id"] = _clientId,
                    ["refresh_token"] = _refreshToken,
                    ["scope"] = DefaultScopes,
                }),
            };
            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException error)
            {
                return CloudBackupOperationResult.Failure(
                    CloudBackupErrorCode.NetworkError,
                    $"刷新 OneDrive 登录失败：{error.Message}");
            }
            using (response)
            {
                if (!response.IsSuccessStatusCode)
                    return await OAuthFailureAsync(
                        response, "刷新 OneDrive 登录", cancellationToken).ConfigureAwait(false);
                return await ApplyTokenResponseAsync(response, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    private async Task<CloudBackupOperationResult> ApplyTokenResponseAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
            var root = document.RootElement;
            var accessToken = RequiredString(root, "access_token");
            var refreshToken = root.TryGetProperty("refresh_token", out var refresh)
                ? refresh.GetString()
                : null;
            var expiresIn = root.TryGetProperty("expires_in", out var expiry)
                ? Math.Max(60, expiry.GetInt32())
                : 3600;
            _accessToken = accessToken;
            if (!string.IsNullOrWhiteSpace(refreshToken)) _refreshToken = refreshToken;
            _accessExpiresAt = _utcNow().AddSeconds(expiresIn);
            return CloudBackupOperationResult.Success("Microsoft 登录令牌已更新。");
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException
                                      or KeyNotFoundException or FormatException)
        {
            return CloudBackupOperationResult.Failure(
                CloudBackupErrorCode.InvalidResponse,
                $"Microsoft 登录响应无效：{error.Message}");
        }
    }

    private async Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> LoadIdentityAndRootAsync(
        CancellationToken cancellationToken)
    {
        var userCall = await SendGraphAsync(
            () => new HttpRequestMessage(
                HttpMethod.Get,
                $"{GraphBaseUrl}/me?$select=displayName,userPrincipalName"),
            cancellationToken).ConfigureAwait(false);
        if (userCall.Failure is not null)
            return CopyFailure<CloudBackupConnectionInfo>(userCall.Failure);
        string accountName;
        using (var userResponse = userCall.Response!)
        {
            if (!userResponse.IsSuccessStatusCode)
                return await GraphFailureAsync<CloudBackupConnectionInfo>(
                    userResponse, "读取 Microsoft 账号", cancellationToken).ConfigureAwait(false);
            try
            {
                using var userDocument = JsonDocument.Parse(
                    await userResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
                accountName = OptionalString(userDocument.RootElement, "displayName");
                if (string.IsNullOrWhiteSpace(accountName))
                    accountName = OptionalString(userDocument.RootElement, "userPrincipalName");
                if (string.IsNullOrWhiteSpace(accountName)) accountName = "Microsoft 账号";
            }
            catch (JsonException error)
            {
                return CloudBackupOperationResult<CloudBackupConnectionInfo>.Failure(
                    CloudBackupErrorCode.InvalidResponse,
                    $"Microsoft 账号响应无效：{error.Message}");
            }
        }

        var rootCall = await SendGraphAsync(
            () => new HttpRequestMessage(HttpMethod.Get, $"{GraphBaseUrl}/me/drive/special/approot"),
            cancellationToken).ConfigureAwait(false);
        if (rootCall.Failure is not null)
            return CopyFailure<CloudBackupConnectionInfo>(rootCall.Failure);
        using var rootResponse = rootCall.Response!;
        if (!rootResponse.IsSuccessStatusCode)
            return await GraphFailureAsync<CloudBackupConnectionInfo>(
                rootResponse, "打开 OneDrive 应用目录", cancellationToken).ConfigureAwait(false);
        try
        {
            using var rootDocument = JsonDocument.Parse(
                await rootResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
            var rootName = OptionalString(rootDocument.RootElement, "name");
            if (string.IsNullOrWhiteSpace(rootName)) rootName = "应用专属目录";
            return CloudBackupOperationResult<CloudBackupConnectionInfo>.Success(
                new CloudBackupConnectionInfo(
                    ProviderId,
                    Descriptor.DisplayName,
                    accountName,
                    rootName,
                    DateTimeOffset.Now,
                    _accessExpiresAt));
        }
        catch (JsonException error)
        {
            return CloudBackupOperationResult<CloudBackupConnectionInfo>.Failure(
                CloudBackupErrorCode.InvalidResponse,
                $"OneDrive 应用目录响应无效：{error.Message}");
        }
    }

    private async Task<(HttpResponseMessage? Response, CloudBackupOperationResult? Failure)> SendGraphAsync(
        Func<HttpRequestMessage> requestFactory,
        CancellationToken cancellationToken)
    {
        var token = await EnsureAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (!token.IsSuccess) return (null, token);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var request = requestFactory();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException error)
            {
                return (null, CloudBackupOperationResult.Failure(
                    CloudBackupErrorCode.NetworkError,
                    $"连接 OneDrive 失败：{error.Message}"));
            }
            if (response.StatusCode != HttpStatusCode.Unauthorized || attempt > 0)
                return (response, null);
            response.Dispose();
            _accessToken = string.Empty;
            var refresh = await EnsureAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            if (!refresh.IsSuccess) return (null, refresh);
        }
        return (null, CloudBackupOperationResult.Failure(
            CloudBackupErrorCode.AuthenticationFailed,
            "OneDrive 登录已失效，请重新连接。"));
    }

    private static CloudBackupItem ParseDriveItem(JsonElement value, string parentPath)
    {
        var name = RequiredString(value, "name");
        var remotePath = string.IsNullOrWhiteSpace(parentPath) ? name : $"{parentPath}/{name}";
        var isDirectory = value.TryGetProperty("folder", out _);
        long? size = value.TryGetProperty("size", out var sizeValue) && sizeValue.TryGetInt64(out var parsedSize)
            ? parsedSize
            : null;
        DateTimeOffset? modified = value.TryGetProperty("lastModifiedDateTime", out var modifiedValue)
                                   && DateTimeOffset.TryParse(modifiedValue.GetString(), out var parsedModified)
            ? parsedModified
            : null;
        return new CloudBackupItem(
            name,
            remotePath,
            isDirectory,
            size,
            modified,
            OptionalString(value, "eTag"));
    }

    private static async Task<CloudBackupOperationResult<T>> GraphFailureAsync<T>(
        HttpResponseMessage response,
        string action,
        CancellationToken cancellationToken)
    {
        var message = await ReadGraphErrorAsync(response, cancellationToken).ConfigureAwait(false);
        var failure = CloudBackupHttpResult.Failure(
            response.StatusCode,
            message,
            action,
            CloudBackupHttpResult.RetryAfter(response));
        return CopyFailure<T>(failure);
    }

    private static async Task<CloudBackupOperationResult> GraphFailureAsync(
        HttpResponseMessage response,
        string action,
        CancellationToken cancellationToken)
    {
        var message = await ReadGraphErrorAsync(response, cancellationToken).ConfigureAwait(false);
        return CloudBackupHttpResult.Failure(
            response.StatusCode,
            message,
            action,
            CloudBackupHttpResult.RetryAfter(response));
    }

    private static async Task<string> ReadGraphErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
            if (document.RootElement.TryGetProperty("error", out var error))
            {
                var code = OptionalString(error, "code");
                var message = OptionalString(error, "message");
                return string.IsNullOrWhiteSpace(code) ? message : $"{code}：{message}";
            }
        }
        catch (JsonException)
        {
            // Fall back to the HTTP status below.
        }
        return string.Empty;
    }

    private static async Task<CloudBackupOperationResult<T>> OAuthFailureAsync<T>(
        HttpResponseMessage response,
        string action,
        CancellationToken cancellationToken)
    {
        var message = await ReadOAuthErrorDescriptionAsync(response, cancellationToken).ConfigureAwait(false);
        var code = response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.BadRequest
            ? CloudBackupErrorCode.AuthenticationFailed
            : CloudBackupErrorCode.ServiceUnavailable;
        return CloudBackupOperationResult<T>.Failure(
            code,
            $"{action}失败：{(string.IsNullOrWhiteSpace(message) ? response.ReasonPhrase : message)}",
            CloudBackupHttpResult.RetryAfter(response));
    }

    private static async Task<CloudBackupOperationResult> OAuthFailureAsync(
        HttpResponseMessage response,
        string action,
        CancellationToken cancellationToken)
    {
        var typed = await OAuthFailureAsync<object>(response, action, cancellationToken).ConfigureAwait(false);
        return CloudBackupOperationResult.Failure(
            typed.ErrorCode, typed.Message, typed.RetryAfter);
    }

    private static async Task<string> ReadOAuthErrorDescriptionAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
            var description = OptionalString(document.RootElement, "error_description");
            return string.IsNullOrWhiteSpace(description)
                ? OptionalString(document.RootElement, "error")
                : description;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static async Task<string> ReadOAuthErrorCodeAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(payload);
            return OptionalString(document.RootElement, "error");
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static string RequiredString(JsonElement value, string propertyName)
    {
        var result = OptionalString(value, propertyName);
        return string.IsNullOrWhiteSpace(result)
            ? throw new JsonException($"缺少字段 {propertyName}。")
            : result;
    }

    private static string OptionalString(JsonElement value, string propertyName) =>
        value.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;

    private static CloudBackupOperationResult<T> CopyFailure<T>(CloudBackupOperationResult result) =>
        CloudBackupOperationResult<T>.Failure(result.ErrorCode, result.Message, result.RetryAfter);

    private static CloudBackupOperationResult<T> CopyFailure<TSource, T>(
        CloudBackupOperationResult<TSource> result) =>
        CloudBackupOperationResult<T>.Failure(result.ErrorCode, result.Message, result.RetryAfter);

    private static CloudBackupOperationResult<T> CopyFailure<T>(CloudBackupOperationResult<object> result) =>
        CloudBackupOperationResult<T>.Failure(result.ErrorCode, result.Message, result.RetryAfter);

    private static CloudBackupOperationResult<CloudBackupConnectionInfo> InvalidConnection(string message) =>
        CloudBackupOperationResult<CloudBackupConnectionInfo>.Failure(
            CloudBackupErrorCode.InvalidConfiguration, message);

    private static CloudBackupOperationResult NotConnected() =>
        CloudBackupOperationResult.Failure(
            CloudBackupErrorCode.AuthenticationRequired,
            "OneDrive 尚未连接，请先登录。");

    private static CloudBackupOperationResult<T> NotConnected<T>() =>
        CloudBackupOperationResult<T>.Failure(
            CloudBackupErrorCode.AuthenticationRequired,
            "OneDrive 尚未连接，请先登录。");

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private sealed class DeviceCodeResponse
    {
        public DeviceCodeResponse(string deviceCode, CloudDeviceAuthorization publicAuthorization)
        {
            DeviceCode = deviceCode;
            PublicAuthorization = publicAuthorization;
        }

        public string DeviceCode { get; }
        public CloudDeviceAuthorization PublicAuthorization { get; }
    }
}
