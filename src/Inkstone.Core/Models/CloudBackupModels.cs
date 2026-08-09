using System.Text.Json.Serialization;

namespace Inkstone.Core.Models;

[Flags]
public enum CloudBackupProviderCapabilities
{
    None = 0,
    DeviceCodeAuthentication = 1,
    BasicAuthentication = 2,
    List = 4,
    Upload = 8,
    Download = 16,
    Delete = 32,
    CreateDirectory = 64,
}

public enum CloudBackupErrorCode
{
    None,
    InvalidConfiguration,
    AuthenticationRequired,
    AuthenticationFailed,
    AuthorizationPending,
    AuthorizationDeclined,
    AuthorizationExpired,
    Forbidden,
    NotFound,
    Conflict,
    FileTooLarge,
    RateLimited,
    NetworkError,
    ServiceUnavailable,
    InvalidResponse,
    NotSupported,
    Unknown,
}

public enum CloudBackupProgressStage
{
    Connecting,
    WaitingForAuthorization,
    TestingConnection,
    CreatingDirectory,
    Listing,
    Uploading,
    Downloading,
    Deleting,
    Completed,
}

public sealed record CloudBackupProviderDescriptor(
    string Id,
    string DisplayName,
    CloudBackupProviderCapabilities Capabilities);

public sealed class CloudBackupConnectionOptions
{
    public required string ProviderId { get; init; }
    public string ClientId { get; init; } = string.Empty;
    public string Tenant { get; init; } = "common";
    public Uri? Endpoint { get; init; }
    public string RemoteFolder { get; init; } = "Inkstone Backups";
    public bool AllowInsecureHttp { get; init; }
    public bool AllowInteractiveAuthentication { get; init; } = true;
}

public sealed class CloudBackupCredential
{
    [JsonIgnore]
    public string AccessToken { get; init; } = string.Empty;

    [JsonIgnore]
    public string RefreshToken { get; init; } = string.Empty;

    [JsonIgnore]
    public DateTimeOffset? ExpiresAt { get; init; }

    [JsonIgnore]
    public string UserName { get; init; } = string.Empty;

    [JsonIgnore]
    public string Password { get; init; } = string.Empty;

    [JsonIgnore]
    public string AccountLabel { get; init; } = string.Empty;

    public override string ToString() => "CloudBackupCredential { Redacted }";
}

public sealed record CloudDeviceAuthorization(
    string UserCode,
    string VerificationUri,
    string Message,
    DateTimeOffset ExpiresAt,
    TimeSpan PollingInterval);

public sealed record CloudBackupProgress(
    CloudBackupProgressStage Stage,
    string Message,
    long BytesTransferred = 0,
    long? TotalBytes = null,
    CloudDeviceAuthorization? DeviceAuthorization = null)
{
    public double? Fraction => TotalBytes is > 0
        ? Math.Clamp((double)BytesTransferred / TotalBytes.Value, 0, 1)
        : null;
}

public sealed record CloudBackupConnectionInfo(
    string ProviderId,
    string ProviderDisplayName,
    string AccountDisplayName,
    string RemoteRoot,
    DateTimeOffset ConnectedAt,
    DateTimeOffset? AccessExpiresAt = null);

public sealed record CloudBackupItem(
    string Name,
    string RemotePath,
    bool IsDirectory,
    long? Size,
    DateTimeOffset? LastModifiedAt,
    string ETag = "");

public class CloudBackupOperationResult
{
    protected CloudBackupOperationResult(
        bool isSuccess,
        CloudBackupErrorCode errorCode,
        string message,
        TimeSpan? retryAfter)
    {
        IsSuccess = isSuccess;
        ErrorCode = errorCode;
        Message = message;
        RetryAfter = retryAfter;
    }

    public bool IsSuccess { get; }
    public CloudBackupErrorCode ErrorCode { get; }
    public string Message { get; }
    public TimeSpan? RetryAfter { get; }

    public static CloudBackupOperationResult Success(string message = "操作成功。") =>
        new(true, CloudBackupErrorCode.None, message, null);

    public static CloudBackupOperationResult Failure(
        CloudBackupErrorCode errorCode,
        string message,
        TimeSpan? retryAfter = null) =>
        new(false, errorCode, message, retryAfter);
}

public sealed class CloudBackupOperationResult<T> : CloudBackupOperationResult
{
    private CloudBackupOperationResult(
        bool isSuccess,
        T? value,
        CloudBackupErrorCode errorCode,
        string message,
        TimeSpan? retryAfter)
        : base(isSuccess, errorCode, message, retryAfter)
    {
        Value = value;
    }

    public T? Value { get; }

    public static CloudBackupOperationResult<T> Success(T value, string message = "操作成功。") =>
        new(true, value, CloudBackupErrorCode.None, message, null);

    public new static CloudBackupOperationResult<T> Failure(
        CloudBackupErrorCode errorCode,
        string message,
        TimeSpan? retryAfter = null) =>
        new(false, default, errorCode, message, retryAfter);
}
