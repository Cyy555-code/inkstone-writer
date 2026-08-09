using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public interface ICloudBackupProvider : IDisposable
{
    CloudBackupProviderDescriptor Descriptor { get; }
    CloudBackupConnectionInfo? CurrentConnection { get; }
    CloudBackupCredential? CurrentCredential { get; }
    bool IsConnected { get; }

    Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> ConnectAsync(
        CloudBackupConnectionOptions options,
        CloudBackupCredential? credential = null,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<CloudBackupOperationResult<CloudBackupConnectionInfo>> TestConnectionAsync(
        CancellationToken cancellationToken = default);

    Task<CloudBackupOperationResult> EnsureDirectoryAsync(
        string remotePath,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<CloudBackupOperationResult<IReadOnlyList<CloudBackupItem>>> ListAsync(
        string remoteDirectory = "",
        CancellationToken cancellationToken = default);

    Task<CloudBackupOperationResult<CloudBackupItem>> UploadAsync(
        string remotePath,
        Stream content,
        string contentType = "application/json",
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<CloudBackupOperationResult> DownloadAsync(
        string remotePath,
        Stream destination,
        IProgress<CloudBackupProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<CloudBackupOperationResult> DeleteAsync(
        string remotePath,
        CancellationToken cancellationToken = default);

    void Disconnect();
}

public interface ICloudBackupCredentialStore
{
    Task<CloudBackupCredential?> ReadAsync(
        string providerId,
        CancellationToken cancellationToken = default);

    Task WriteAsync(
        string providerId,
        CloudBackupCredential credential,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        string providerId,
        CancellationToken cancellationToken = default);
}

internal static class CloudBackupPath
{
    public static string Normalize(string? value, bool allowEmpty = true)
    {
        var segments = (value ?? string.Empty)
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (segments.Any(segment => segment is "." or ".."
                                    || segment.Any(char.IsControl)))
            throw new ArgumentException("远端路径包含不允许的片段。", nameof(value));
        if (!allowEmpty && segments.Length == 0)
            throw new ArgumentException("远端路径不能为空。", nameof(value));
        return string.Join('/', segments);
    }

    public static string Encode(string remotePath) => string.Join(
        '/',
        Normalize(remotePath).Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString));

    public static string Parent(string remotePath)
    {
        var normalized = Normalize(remotePath, allowEmpty: false);
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? string.Empty : normalized[..separator];
    }
}

internal sealed class ProgressReadStream : Stream
{
    private readonly Stream _inner;
    private readonly IProgress<CloudBackupProgress>? _progress;
    private readonly CloudBackupProgressStage _stage;
    private readonly string _message;
    private readonly long? _total;
    private long _transferred;

    public ProgressReadStream(
        Stream inner,
        IProgress<CloudBackupProgress>? progress,
        CloudBackupProgressStage stage,
        string message,
        long? total)
    {
        _inner = inner;
        _progress = progress;
        _stage = stage;
        _message = message;
        _total = total;
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    public override void Flush() => _inner.Flush();
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = _inner.Read(buffer, offset, count);
        Report(read);
        return read;
    }

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Report(read);
        return read;
    }

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken) =>
        ReadArrayAsync(buffer, offset, count, cancellationToken);

    private async Task<int> ReadArrayAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken)
    {
        var read = await _inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
        Report(read);
        return read;
    }

    private void Report(int count)
    {
        if (count <= 0) return;
        _transferred += count;
        _progress?.Report(new CloudBackupProgress(_stage, _message, _transferred, _total));
    }

    protected override void Dispose(bool disposing)
    {
        // The provider never owns streams supplied by its caller.
        base.Dispose(disposing);
    }
}

internal static class CloudBackupHttpResult
{
    public static CloudBackupOperationResult Failure(
        System.Net.HttpStatusCode statusCode,
        string serviceMessage,
        string action,
        TimeSpan? retryAfter = null)
    {
        var code = statusCode switch
        {
            System.Net.HttpStatusCode.Unauthorized => CloudBackupErrorCode.AuthenticationFailed,
            System.Net.HttpStatusCode.Forbidden => CloudBackupErrorCode.Forbidden,
            System.Net.HttpStatusCode.NotFound => CloudBackupErrorCode.NotFound,
            System.Net.HttpStatusCode.Conflict => CloudBackupErrorCode.Conflict,
            System.Net.HttpStatusCode.RequestEntityTooLarge => CloudBackupErrorCode.FileTooLarge,
            (System.Net.HttpStatusCode)429 => CloudBackupErrorCode.RateLimited,
            System.Net.HttpStatusCode.BadGateway or
                System.Net.HttpStatusCode.ServiceUnavailable or
                System.Net.HttpStatusCode.GatewayTimeout => CloudBackupErrorCode.ServiceUnavailable,
            _ => CloudBackupErrorCode.Unknown,
        };
        var details = string.IsNullOrWhiteSpace(serviceMessage)
            ? $"HTTP {(int)statusCode} {statusCode}"
            : serviceMessage.Trim();
        return CloudBackupOperationResult.Failure(code, $"{action}失败：{details}", retryAfter);
    }

    public static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var retry = response.Headers.RetryAfter;
        if (retry?.Delta is { } delta) return delta;
        if (retry?.Date is { } date)
        {
            var value = date - DateTimeOffset.UtcNow;
            return value > TimeSpan.Zero ? value : TimeSpan.Zero;
        }
        return null;
    }
}
