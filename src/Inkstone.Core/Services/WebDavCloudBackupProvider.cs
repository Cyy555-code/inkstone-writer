using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class WebDavCloudBackupProvider : ICloudBackupProvider
{
    public const string ProviderId = "webdav";
    private static readonly HttpMethod PropFindMethod = new("PROPFIND");
    private static readonly HttpMethod MakeCollectionMethod = new("MKCOL");
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private Uri? _baseUri;
    private string _rootPath = string.Empty;
    private string _userName = string.Empty;
    private string _password = string.Empty;
    private bool _disposed;

    public WebDavCloudBackupProvider(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient(
            new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _ownsHttpClient = httpClient is null;
    }

    public CloudBackupProviderDescriptor Descriptor { get; } = new(
        ProviderId,
        "WebDAV",
        CloudBackupProviderCapabilities.BasicAuthentication
        | CloudBackupProviderCapabilities.List
        | CloudBackupProviderCapabilities.Upload
        | CloudBackupProviderCapabilities.Download
        | CloudBackupProviderCapabilities.Delete
        | CloudBackupProviderCapabilities.CreateDirectory);

    public CloudBackupConnectionInfo? CurrentConnection { get; private set; }
    public CloudBackupCredential? CurrentCredential => !IsConnected
        ? null
        : new CloudBackupCredential
        {
            UserName = _userName,
            Password = _password,
            AccountLabel = CurrentConnection?.AccountDisplayName ?? _userName,
        };
    public bool IsConnected => CurrentConnection is not null
                               && _baseUri is not null
                               && !string.IsNullOrWhiteSpace(_userName);

    public async Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> ConnectAsync(
        CloudBackupConnectionOptions options,
        CloudBackupCredential? credential = null,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(options);
        if (!string.Equals(options.ProviderId, ProviderId, StringComparison.OrdinalIgnoreCase))
            return InvalidConnection("连接参数不是 WebDAV 配置。");
        if (options.Endpoint is not { IsAbsoluteUri: true } endpoint)
            return InvalidConnection("请填写完整的 WebDAV 服务地址。");
        if (endpoint.Scheme != Uri.UriSchemeHttps
            && !(options.AllowInsecureHttp && endpoint.Scheme == Uri.UriSchemeHttp))
            return InvalidConnection("WebDAV 默认只允许 HTTPS；如为可信局域网服务，请明确允许 HTTP。");
        if (!string.IsNullOrWhiteSpace(endpoint.UserInfo)
            || !string.IsNullOrWhiteSpace(endpoint.Query)
            || !string.IsNullOrWhiteSpace(endpoint.Fragment))
            return InvalidConnection("WebDAV 地址不能包含账号、查询参数或片段。");
        if (string.IsNullOrWhiteSpace(credential?.UserName)
            || string.IsNullOrWhiteSpace(credential.Password))
            return InvalidConnection("请填写 WebDAV 用户名和应用密码。");

        string rootPath;
        try { rootPath = CloudBackupPath.Normalize(options.RemoteFolder); }
        catch (ArgumentException error) { return InvalidConnection(error.Message); }

        Disconnect();
        _baseUri = EnsureTrailingSlash(endpoint);
        _rootPath = rootPath;
        _userName = credential.UserName;
        _password = credential.Password;
        progress?.Report(new CloudBackupProgress(
            CloudBackupProgressStage.Connecting,
            "正在验证 WebDAV 账号..."));

        var serverTest = await PropFindAsync(
            fullPath: string.Empty,
            depth: 0,
            cancellationToken).ConfigureAwait(false);
        if (!serverTest.IsSuccess)
        {
            Disconnect();
            return CopyFailure<CloudBackupConnectionInfo>(serverTest);
        }

        var ensureRoot = await EnsureFullDirectoryAsync(
            _rootPath, progress, cancellationToken).ConfigureAwait(false);
        if (!ensureRoot.IsSuccess)
        {
            Disconnect();
            return CopyFailure<CloudBackupConnectionInfo>(ensureRoot);
        }

        var connection = new CloudBackupConnectionInfo(
            ProviderId,
            Descriptor.DisplayName,
            string.IsNullOrWhiteSpace(credential.AccountLabel)
                ? credential.UserName
                : credential.AccountLabel,
            new Uri(_baseUri, CloudBackupPath.Encode(_rootPath)).AbsoluteUri,
            DateTimeOffset.Now);
        CurrentConnection = connection;
        progress?.Report(new CloudBackupProgress(
            CloudBackupProgressStage.Completed,
            $"已连接 WebDAV：{connection.AccountDisplayName}"));
        return CloudBackupOperationResult<CloudBackupConnectionInfo>.Success(
            connection,
            "WebDAV 连接成功。");
    }

    public async Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> TestConnectionAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!IsConnected || CurrentConnection is null)
            return NotConnected<CloudBackupConnectionInfo>();
        var test = await PropFindAsync(_rootPath, 0, cancellationToken).ConfigureAwait(false);
        return test.IsSuccess
            ? CloudBackupOperationResult<CloudBackupConnectionInfo>.Success(
                CurrentConnection, "WebDAV 连接可用。")
            : CopyFailure<CloudBackupConnectionInfo>(test);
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
        return await EnsureFullDirectoryAsync(
            Combine(_rootPath, normalized), progress, cancellationToken).ConfigureAwait(false);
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

        var fullPath = Combine(_rootPath, normalized);
        var call = await SendAsync(CreatePropFindRequest(fullPath, 1), cancellationToken).ConfigureAwait(false);
        if (call.Failure is not null)
            return CopyFailure<IReadOnlyList<CloudBackupItem>>(call.Failure);
        using var response = call.Response!;
        if (!response.IsSuccessStatusCode)
            return await WebDavFailureAsync<IReadOnlyList<CloudBackupItem>>(
                response, "列举 WebDAV 文件", cancellationToken).ConfigureAwait(false);
        try
        {
            var xml = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var document = XDocument.Parse(xml, LoadOptions.None);
            var items = new List<CloudBackupItem>();
            foreach (var responseElement in document.Descendants().Where(
                         element => element.Name.LocalName.Equals("response", StringComparison.OrdinalIgnoreCase)))
            {
                var href = ChildValue(responseElement, "href");
                var itemPath = RelativeToConfiguredRoot(href);
                if (itemPath is null
                    || string.Equals(itemPath.TrimEnd('/'), normalized.TrimEnd('/'), StringComparison.Ordinal))
                    continue;
                var property = responseElement.Descendants()
                    .Where(element => element.Name.LocalName.Equals("propstat", StringComparison.OrdinalIgnoreCase))
                    .Where(element => ChildValue(element, "status").Contains(" 200 ", StringComparison.Ordinal))
                    .SelectMany(element => element.Elements())
                    .FirstOrDefault(element => element.Name.LocalName.Equals("prop", StringComparison.OrdinalIgnoreCase));
                if (property is null) continue;
                var isDirectory = property.Descendants().Any(
                    element => element.Name.LocalName.Equals("collection", StringComparison.OrdinalIgnoreCase));
                var displayName = ChildValue(property, "displayname");
                var name = string.IsNullOrWhiteSpace(displayName)
                    ? itemPath.TrimEnd('/').Split('/').LastOrDefault() ?? string.Empty
                    : displayName;
                if (string.IsNullOrWhiteSpace(name)) continue;
                long? size = long.TryParse(
                    ChildValue(property, "getcontentlength"),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var parsedSize)
                    ? parsedSize
                    : null;
                DateTimeOffset? modified = DateTimeOffset.TryParse(
                    ChildValue(property, "getlastmodified"),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces,
                    out var parsedModified)
                    ? parsedModified
                    : null;
                items.Add(new CloudBackupItem(
                    name,
                    itemPath.TrimEnd('/'),
                    isDirectory,
                    size,
                    modified,
                    ChildValue(property, "getetag")));
            }
            return CloudBackupOperationResult<IReadOnlyList<CloudBackupItem>>.Success(
                items,
                $"已读取 {items.Count} 个远端项目。");
        }
        catch (Exception error) when (error is System.Xml.XmlException or UriFormatException
                                      or ArgumentException)
        {
            return CloudBackupOperationResult<IReadOnlyList<CloudBackupItem>>.Failure(
                CloudBackupErrorCode.InvalidResponse,
                $"WebDAV 文件列表格式无效：{error.Message}");
        }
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

        var ensure = await EnsureDirectoryAsync(
            CloudBackupPath.Parent(normalized), progress, cancellationToken).ConfigureAwait(false);
        if (!ensure.IsSuccess) return CopyFailure<CloudBackupItem>(ensure);
        long? total = content.CanSeek ? content.Length - content.Position : null;
        using var request = CreateRequest(HttpMethod.Put, Combine(_rootPath, normalized));
        var progressStream = new ProgressReadStream(
            content, progress, CloudBackupProgressStage.Uploading, $"正在上传 {normalized}", total);
        request.Content = new StreamContent(progressStream);
        request.Content.Headers.ContentType = MediaTypeHeaderValue.TryParse(contentType, out var mediaType)
            ? mediaType
            : new MediaTypeHeaderValue("application/octet-stream");
        if (total.HasValue) request.Content.Headers.ContentLength = total.Value;
        var call = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (call.Failure is not null) return CopyFailure<CloudBackupItem>(call.Failure);
        using var response = call.Response!;
        if (!response.IsSuccessStatusCode)
            return await WebDavFailureAsync<CloudBackupItem>(
                response, "上传 WebDAV 文件", cancellationToken).ConfigureAwait(false);
        var item = new CloudBackupItem(
            normalized.Split('/').Last(),
            normalized,
            false,
            total,
            DateTimeOffset.Now,
            response.Headers.ETag?.Tag ?? string.Empty);
        progress?.Report(new CloudBackupProgress(
            CloudBackupProgressStage.Completed,
            $"已上传 {normalized}",
            total ?? 0,
            total));
        return CloudBackupOperationResult<CloudBackupItem>.Success(item, "文件上传成功。");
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

        using var request = CreateRequest(HttpMethod.Get, Combine(_rootPath, normalized));
        var call = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (call.Failure is not null) return call.Failure;
        using var response = call.Response!;
        if (!response.IsSuccessStatusCode)
            return await WebDavFailureAsync(
                response, "下载 WebDAV 文件", cancellationToken).ConfigureAwait(false);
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
        using var request = CreateRequest(HttpMethod.Delete, Combine(_rootPath, normalized));
        var call = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (call.Failure is not null) return call.Failure;
        using var response = call.Response!;
        if (!response.IsSuccessStatusCode)
            return await WebDavFailureAsync(
                response, "删除 WebDAV 文件", cancellationToken).ConfigureAwait(false);
        return CloudBackupOperationResult.Success("远端文件已删除。");
    }

    public void Disconnect()
    {
        CurrentConnection = null;
        _baseUri = null;
        _rootPath = string.Empty;
        _userName = string.Empty;
        _password = string.Empty;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Disconnect();
        if (_ownsHttpClient) _httpClient.Dispose();
        _disposed = true;
    }

    private async Task<CloudBackupOperationResult> EnsureFullDirectoryAsync(
        string fullPath,
        IProgress<CloudBackupProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return CloudBackupOperationResult.Success("WebDAV 根目录已就绪。");
        var current = string.Empty;
        foreach (var segment in fullPath.Split('/'))
        {
            current = current.Length == 0 ? segment : $"{current}/{segment}";
            progress?.Report(new CloudBackupProgress(
                CloudBackupProgressStage.CreatingDirectory,
                $"正在检查远端目录：{current}"));
            using var request = CreateRequest(MakeCollectionMethod, current);
            var call = await SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (call.Failure is not null) return call.Failure;
            using var response = call.Response!;
            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.MethodNotAllowed)
                continue;
            return await WebDavFailureAsync(
                response, "创建 WebDAV 目录", cancellationToken).ConfigureAwait(false);
        }
        return CloudBackupOperationResult.Success("WebDAV 目录已就绪。");
    }

    private async Task<CloudBackupOperationResult> PropFindAsync(
        string fullPath,
        int depth,
        CancellationToken cancellationToken)
    {
        using var request = CreatePropFindRequest(fullPath, depth);
        var call = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (call.Failure is not null) return call.Failure;
        using var response = call.Response!;
        return response.IsSuccessStatusCode
            ? CloudBackupOperationResult.Success()
            : await WebDavFailureAsync(
                response, "访问 WebDAV 目录", cancellationToken).ConfigureAwait(false);
    }

    private HttpRequestMessage CreatePropFindRequest(string fullPath, int depth)
    {
        var request = CreateRequest(PropFindMethod, fullPath);
        request.Headers.TryAddWithoutValidation("Depth", depth.ToString(CultureInfo.InvariantCulture));
        request.Content = new StringContent(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>"
            + "<d:propfind xmlns:d=\"DAV:\"><d:prop>"
            + "<d:displayname/><d:resourcetype/><d:getcontentlength/>"
            + "<d:getlastmodified/><d:getetag/>"
            + "</d:prop></d:propfind>",
            Encoding.UTF8,
            "application/xml");
        return request;
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string fullPath)
    {
        if (_baseUri is null) throw new InvalidOperationException("WebDAV 尚未配置。");
        var uri = string.IsNullOrWhiteSpace(fullPath)
            ? _baseUri
            : new Uri(_baseUri, CloudBackupPath.Encode(fullPath));
        var request = new HttpRequestMessage(method, uri);
        var bytes = Encoding.UTF8.GetBytes($"{_userName}:{_password}");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(bytes));
        return request;
    }

    private async Task<(HttpResponseMessage? Response, CloudBackupOperationResult? Failure)> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await _httpClient.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            return (response, null);
        }
        catch (HttpRequestException error)
        {
            return (null, CloudBackupOperationResult.Failure(
                CloudBackupErrorCode.NetworkError,
                $"连接 WebDAV 失败：{error.Message}"));
        }
    }

    private string? RelativeToConfiguredRoot(string href)
    {
        if (_baseUri is null || string.IsNullOrWhiteSpace(href)) return null;
        Uri hrefUri;
        if (!Uri.TryCreate(href, UriKind.Absolute, out hrefUri!))
            hrefUri = new Uri(_baseUri, href);
        if (!string.Equals(hrefUri.Scheme, _baseUri.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(hrefUri.Host, _baseUri.Host, StringComparison.OrdinalIgnoreCase)
            || hrefUri.Port != _baseUri.Port)
            return null;
        var decodedHrefPath = Uri.UnescapeDataString(hrefUri.AbsolutePath).TrimEnd('/');
        var decodedBasePath = Uri.UnescapeDataString(_baseUri.AbsolutePath).TrimEnd('/');
        if (!string.Equals(decodedHrefPath, decodedBasePath, StringComparison.Ordinal)
            && !decodedHrefPath.StartsWith(decodedBasePath + "/", StringComparison.Ordinal)) return null;
        var fullRelativePath = decodedHrefPath[decodedBasePath.Length..].Trim('/');
        if (_rootPath.Length == 0) return CloudBackupPath.Normalize(fullRelativePath);
        if (string.Equals(fullRelativePath, _rootPath, StringComparison.Ordinal)) return string.Empty;
        if (!fullRelativePath.StartsWith(_rootPath + "/", StringComparison.Ordinal)) return null;
        return CloudBackupPath.Normalize(fullRelativePath[(_rootPath.Length + 1)..]);
    }

    private static async Task<CloudBackupOperationResult<T>> WebDavFailureAsync<T>(
        HttpResponseMessage response,
        string action,
        CancellationToken cancellationToken)
    {
        var failure = await WebDavFailureAsync(response, action, cancellationToken).ConfigureAwait(false);
        return CopyFailure<T>(failure);
    }

    private static async Task<CloudBackupOperationResult> WebDavFailureAsync(
        HttpResponseMessage response,
        string action,
        CancellationToken cancellationToken)
    {
        var message = string.Empty;
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    var document = XDocument.Parse(body, LoadOptions.None);
                    message = document.Descendants().FirstOrDefault(
                        element => element.Name.LocalName.Equals(
                            "responsedescription", StringComparison.OrdinalIgnoreCase))?.Value ?? string.Empty;
                }
                catch (System.Xml.XmlException)
                {
                    message = body.Length <= 500 ? body : body[..500];
                }
            }
        }
        catch (HttpRequestException)
        {
            // The HTTP status still provides a stable error when the optional body cannot be read.
        }
        return CloudBackupHttpResult.Failure(
            response.StatusCode,
            message,
            action,
            CloudBackupHttpResult.RetryAfter(response));
    }

    private static Uri EnsureTrailingSlash(Uri value)
    {
        var text = value.AbsoluteUri;
        return text.EndsWith("/", StringComparison.Ordinal) ? value : new Uri(text + "/");
    }

    private static string Combine(string left, string right) =>
        string.IsNullOrWhiteSpace(left)
            ? right
            : string.IsNullOrWhiteSpace(right)
                ? left
                : $"{left}/{right}";

    private static string ChildValue(XElement element, string localName) =>
        element.Descendants().FirstOrDefault(child => child.Name.LocalName.Equals(
            localName, StringComparison.OrdinalIgnoreCase))?.Value?.Trim() ?? string.Empty;

    private static CloudBackupOperationResult<T> CopyFailure<T>(CloudBackupOperationResult result) =>
        CloudBackupOperationResult<T>.Failure(result.ErrorCode, result.Message, result.RetryAfter);

    private static CloudBackupOperationResult<CloudBackupConnectionInfo> InvalidConnection(string message) =>
        CloudBackupOperationResult<CloudBackupConnectionInfo>.Failure(
            CloudBackupErrorCode.InvalidConfiguration, message);

    private static CloudBackupOperationResult NotConnected() =>
        CloudBackupOperationResult.Failure(
            CloudBackupErrorCode.AuthenticationRequired,
            "WebDAV 尚未连接，请先连接账号。");

    private static CloudBackupOperationResult<T> NotConnected<T>() =>
        CloudBackupOperationResult<T>.Failure(
            CloudBackupErrorCode.AuthenticationRequired,
            "WebDAV 尚未连接，请先连接账号。");

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
