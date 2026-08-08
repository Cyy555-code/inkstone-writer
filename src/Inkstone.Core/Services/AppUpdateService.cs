using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed partial class AppUpdateService : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;

    public AppUpdateService(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _ownsClient = httpClient is null;
        _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Inkstone", "1.0"));
    }

    public async Task<AppUpdateCheckResult> CheckAsync(
        string feedUrl,
        string currentVersion,
        CancellationToken cancellationToken = default)
    {
        var feedUri = ValidateHttpsUri(feedUrl, "更新清单地址");
        using var response = await _httpClient.GetAsync(feedUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var manifest = await JsonSerializer.DeserializeAsync<AppUpdateManifest>(
            stream, SettingsJson.Options, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("更新清单为空。");
        ValidateManifest(manifest);
        return CreateCheckResult(manifest, currentVersion);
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
        CancellationToken cancellationToken = default)
    {
        ValidateManifest(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(updateDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageFileName);
        if (!string.Equals(Path.GetFileName(packageFileName), packageFileName, StringComparison.Ordinal)
            || packageFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("更新包文件名无效。", nameof(packageFileName));
        var installerUri = ValidateHttpsUri(manifest.InstallerUrl, "安装包地址");
        Directory.CreateDirectory(updateDirectory);
        var finalPath = Path.Combine(updateDirectory, packageFileName);
        var temporaryPath = finalPath + ".download";

        try
        {
            using var response = await _httpClient.GetAsync(installerUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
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
                    var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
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

    public static AppUpdateCheckResult CreateCheckResult(AppUpdateManifest manifest, string currentVersion)
    {
        ValidateManifest(manifest);
        var current = ParseVersion(currentVersion, "当前版本");
        var available = ParseVersion(manifest.Version, "更新版本");
        var minimum = string.IsNullOrWhiteSpace(manifest.MinimumSupportedVersion)
            ? null
            : ParseVersion(manifest.MinimumSupportedVersion, "最低支持版本");
        return new AppUpdateCheckResult(manifest, available > current, minimum is not null && current < minimum);
    }

    public static void ValidateManifest(AppUpdateManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        _ = ParseVersion(manifest.Version, "更新版本");
        _ = ValidateHttpsUri(manifest.InstallerUrl, "安装包地址");
        manifest.Sha256 = NormalizeSha256(manifest.Sha256);
        manifest.ReleaseNotes = manifest.ReleaseNotes?.Trim() ?? string.Empty;
        manifest.MinimumSupportedVersion = manifest.MinimumSupportedVersion?.Trim() ?? string.Empty;
        if (manifest.MinimumSupportedVersion.Length > 0) _ = ParseVersion(manifest.MinimumSupportedVersion, "最低支持版本");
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

    public static Uri ValidateHttpsUri(string value, string label)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException($"{label}必须是有效的 HTTPS 地址。");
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
