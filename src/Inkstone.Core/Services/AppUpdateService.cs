using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed partial class AppUpdateService : IDisposable
{
    public static readonly TimeSpan DefaultDownloadInactivityTimeout = TimeSpan.FromSeconds(60);

    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;

    public AppUpdateService(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _ownsClient = httpClient is null;
        _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Inkstone", "1.0"));
    }

    public Task<AppUpdateCheckResult> CheckAsync(
        string feedUrl,
        string currentVersion,
        CancellationToken cancellationToken = default) =>
        CheckAsyncCore(feedUrl, currentVersion, null, cancellationToken);

    public Task<AppUpdateCheckResult> CheckAsync(
        string feedUrl,
        string currentVersion,
        long currentVersionCode,
        CancellationToken cancellationToken = default)
    {
        if (currentVersionCode <= 0)
            throw new ArgumentOutOfRangeException(nameof(currentVersionCode), "当前 versionCode 必须是正整数。");
        return CheckAsyncCore(feedUrl, currentVersion, currentVersionCode, cancellationToken);
    }

    private async Task<AppUpdateCheckResult> CheckAsyncCore(
        string feedUrl,
        string currentVersion,
        long? currentVersionCode,
        CancellationToken cancellationToken)
    {
        var feedUri = ValidateUpdateUri(feedUrl, "更新清单地址");
        using var response = await _httpClient.GetAsync(feedUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        ValidateResponseUri(feedUri, response, "更新清单地址");
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var manifest = await JsonSerializer.DeserializeAsync<AppUpdateManifest>(
            stream, SettingsJson.Options, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("更新清单为空。");
        ValidateManifest(manifest);
        return currentVersionCode is { } code
            ? CreateCheckResult(manifest, currentVersion, code)
            : CreateCheckResult(manifest, currentVersion);
    }

    public async Task<string> DownloadInstallerAsync(
        AppUpdateManifest manifest,
        string updateDirectory,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        await DownloadPackageAsync(
            manifest,
            updateDirectory,
            $"Inkstone-Setup-{SanitizeVersion(manifest.Version)}-win-x64.exe",
            progress,
            cancellationToken).ConfigureAwait(false);

    public async Task<string> DownloadPackageAsync(
        AppUpdateManifest manifest,
        string updateDirectory,
        string packageFileName,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default,
        TimeSpan? inactivityTimeout = null)
    {
        ValidateManifest(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(updateDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageFileName);
        if (!string.Equals(Path.GetFileName(packageFileName), packageFileName, StringComparison.Ordinal)
            || packageFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("更新包文件名无效。", nameof(packageFileName));
        var installerUri = ValidateUpdateUri(manifest.InstallerUrl, "安装包地址");
        var effectiveInactivityTimeout = NormalizeInactivityTimeout(inactivityTimeout);
        Directory.CreateDirectory(updateDirectory);
        var finalPath = Path.Combine(updateDirectory, packageFileName);
        var temporaryPath = finalPath + ".download";

        try
        {
            using var response = await SendWithTimeoutAsync(
                installerUri, effectiveInactivityTimeout, cancellationToken).ConfigureAwait(false);
            ValidateResponseUri(installerUri, response, "安装包地址");
            response.EnsureSuccessStatusCode();
            var responseLength = response.Content.Headers.ContentLength;
            var expectedLength = manifest.InstallerSizeBytes > 0 ? manifest.InstallerSizeBytes : responseLength;
            if (manifest.InstallerSizeBytes > 0 && responseLength is > 0 && responseLength != manifest.InstallerSizeBytes)
                throw new InvalidDataException("安装包大小与更新清单不一致。");

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var destination = new FileStream(
                temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                long total = 0;
                while (true)
                {
                    var read = await ReadWithTimeoutAsync(
                        source, buffer, effectiveInactivityTimeout, cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    total += read;
                    progress?.Report(new UpdateDownloadProgress(total, expectedLength));
                }
            }

            if (manifest.InstallerSizeBytes > 0 && new FileInfo(temporaryPath).Length != manifest.InstallerSizeBytes)
                throw new InvalidDataException("安装包下载不完整，文件大小与更新清单不一致。");
            if (!await VerifySha256Async(temporaryPath, manifest.Sha256, cancellationToken).ConfigureAwait(false))
                throw new InvalidDataException("安装包 SHA-256 校验失败，已阻止运行该文件。");

            File.Move(temporaryPath, finalPath, true);
            return finalPath;
        }
        catch
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            throw;
        }
    }

    public static AppUpdateCheckResult CreateCheckResult(AppUpdateManifest manifest, string currentVersion) =>
        CreateCheckResultCore(manifest, currentVersion, null);

    public static AppUpdateCheckResult CreateCheckResult(
        AppUpdateManifest manifest,
        string currentVersion,
        long currentVersionCode)
    {
        if (currentVersionCode <= 0)
            throw new ArgumentOutOfRangeException(nameof(currentVersionCode), "当前 versionCode 必须是正整数。");
        return CreateCheckResultCore(manifest, currentVersion, currentVersionCode);
    }

    private static AppUpdateCheckResult CreateCheckResultCore(
        AppUpdateManifest manifest,
        string currentVersion,
        long? currentVersionCode)
    {
        ValidateManifest(manifest);
        var current = ParseVersion(currentVersion, "当前版本");
        var available = ParseVersion(manifest.Version, "更新版本");
        var versionComparison = available.CompareTo(current);
        if (currentVersionCode is { } currentCode)
        {
            if (manifest.VersionCode is not { } availableCode)
                throw new InvalidDataException("Android 更新清单缺少 versionCode。");

            var versionCodeComparison = availableCode.CompareTo(currentCode);
            if (Math.Sign(versionComparison) != Math.Sign(versionCodeComparison))
                throw new InvalidDataException(
                    $"更新清单版本不一致：versionName {manifest.Version}、versionCode {availableCode} 未同步递增或回退。");
        }
        var minimum = string.IsNullOrWhiteSpace(manifest.MinimumSupportedVersion)
            ? null
            : ParseVersion(manifest.MinimumSupportedVersion, "最低支持版本");
        return new AppUpdateCheckResult(manifest, versionComparison > 0, minimum is not null && current < minimum);
    }

    public static void ValidateManifest(AppUpdateManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        _ = ParseVersion(manifest.Version, "更新版本");
        _ = ValidateUpdateUri(manifest.InstallerUrl, "安装包地址");
        manifest.Sha256 = NormalizeSha256(manifest.Sha256);
        manifest.ReleaseNotes = manifest.ReleaseNotes?.Trim() ?? string.Empty;
        manifest.MinimumSupportedVersion = manifest.MinimumSupportedVersion?.Trim() ?? string.Empty;
        if (manifest.MinimumSupportedVersion.Length > 0) _ = ParseVersion(manifest.MinimumSupportedVersion, "最低支持版本");
        if (manifest.VersionCode is <= 0) throw new InvalidDataException("更新清单中的 versionCode 必须是正整数。");
        if (manifest.InstallerSizeBytes < 0) throw new InvalidDataException("安装包大小不能为负数。");
    }

    public static async Task<bool> VerifySha256Async(
        string filePath,
        string expectedSha256,
        CancellationToken cancellationToken = default)
    {
        var expected = NormalizeSha256(expectedSha256);
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(actual), Convert.FromHexString(expected));
    }

    public static async Task<bool> VerifyDownloadedPackageAsync(
        AppUpdateManifest manifest,
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ValidateManifest(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var package = new FileInfo(filePath);
        if (!package.Exists) return false;
        if (manifest.InstallerSizeBytes > 0 && package.Length != manifest.InstallerSizeBytes) return false;

        try
        {
            return await VerifySha256Async(filePath, manifest.Sha256, cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    public static Uri ValidateHttpsUri(string value, string label)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException($"{label}必须是有效的 HTTPS 地址。");
        return uri;
    }

    public static Uri ValidateUpdateUri(string value, string label)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || (uri.Scheme != Uri.UriSchemeHttps && !IsLoopbackHttpUri(uri)))
            throw new InvalidDataException($"{label}必须是有效的 HTTPS 地址；本机验收仅允许 HTTP 127.0.0.1 或 localhost。");
        return uri;
    }

    public static string GetFriendlyErrorMessage(Exception error) => error switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } =>
            "更新文件尚未发布或已被移除（HTTP 404）。",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } =>
            "更新服务器拒绝访问（HTTP 403），请稍后重试或检查更新源权限。",
        HttpRequestException { StatusCode: { } statusCode } =>
            $"更新服务器返回 HTTP {(int)statusCode}，请稍后重试。",
        TimeoutException => "连接更新服务器超时，请检查网络后重试。",
        OperationCanceledException => "请求已取消或连接超时。",
        HttpRequestException => "当前网络不可用，或无法连接更新服务器。",
        _ => error.Message,
    };

    public void Dispose()
    {
        if (_ownsClient) _httpClient.Dispose();
    }

    private async Task<HttpResponseMessage> SendWithTimeoutAsync(
        Uri installerUri,
        TimeSpan inactivityTimeout,
        CancellationToken cancellationToken)
    {
        using var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCancellation.CancelAfter(inactivityTimeout);
        try
        {
            return await _httpClient.GetAsync(
                installerUri,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (
            !cancellationToken.IsCancellationRequested && timeoutCancellation.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"连接更新服务器超过 {FormatTimeout(inactivityTimeout)} 没有响应。", error);
        }
    }

    private static void ValidateResponseUri(
        Uri requestedUri,
        HttpResponseMessage response,
        string label)
    {
        var responseUri = response.RequestMessage?.RequestUri ?? requestedUri;
        _ = ValidateUpdateUri(responseUri.AbsoluteUri, label);
        if (requestedUri.Scheme == Uri.UriSchemeHttps && responseUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException($"{label}从 HTTPS 重定向到了不安全的 HTTP 地址，已停止更新。");
        if (IsLoopbackHttpUri(requestedUri) && !IsLoopbackHttpUri(responseUri))
            throw new InvalidDataException($"{label}离开了本机回环验收通道，已停止更新。");
    }

    private static bool IsLoopbackHttpUri(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp
        && (string.Equals(uri.DnsSafeHost, "127.0.0.1", StringComparison.Ordinal)
            || string.Equals(uri.DnsSafeHost, "localhost", StringComparison.OrdinalIgnoreCase));

    private static async ValueTask<int> ReadWithTimeoutAsync(
        Stream source,
        Memory<byte> buffer,
        TimeSpan inactivityTimeout,
        CancellationToken cancellationToken)
    {
        using var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCancellation.CancelAfter(inactivityTimeout);
        try
        {
            return await source.ReadAsync(buffer, timeoutCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (
            !cancellationToken.IsCancellationRequested && timeoutCancellation.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"下载连续 {FormatTimeout(inactivityTimeout)} 没有收到数据。", error);
        }
    }

    private static TimeSpan NormalizeInactivityTimeout(TimeSpan? inactivityTimeout)
    {
        var value = inactivityTimeout ?? DefaultDownloadInactivityTimeout;
        if (value <= TimeSpan.Zero || value > TimeSpan.FromMinutes(10))
            throw new ArgumentOutOfRangeException(
                nameof(inactivityTimeout), "无进度超时必须大于 0 且不超过 10 分钟。");
        return value;
    }

    private static string FormatTimeout(TimeSpan value) => value.TotalSeconds >= 1
        ? $"{value.TotalSeconds:0.#} 秒"
        : $"{value.TotalMilliseconds:0} 毫秒";

    private static Version ParseVersion(string value, string label)
    {
        var normalized = (value ?? string.Empty).Trim().TrimStart('v', 'V');
        var prereleaseIndex = normalized.IndexOfAny(['-', '+']);
        if (prereleaseIndex >= 0) normalized = normalized[..prereleaseIndex];
        var parts = normalized.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 2 or > 4 || parts.Any(part => !int.TryParse(part, out _)))
            throw new InvalidDataException($"{label}“{value}”格式无效。");
        var numbers = parts.Select(int.Parse).Concat(Enumerable.Repeat(0, 4)).Take(4).ToArray();
        return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
    }

    private static string NormalizeSha256(string value)
    {
        var normalized = (value ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        if (!Sha256Pattern().IsMatch(normalized)) throw new InvalidDataException("更新清单中的 SHA-256 校验值无效。");
        return normalized;
    }

    private static string SanitizeVersion(string value) =>
        string.Concat(value.Where(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_'));

    [GeneratedRegex("^[0-9A-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Pattern();
}
