using System.Text;
using System.Text.Json;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class LocalAuthService : IAuthService
{
    public const string DefaultDisplayName = "本地作者";
    public const int MaxDisplayNameLength = 32;

    private readonly SemaphoreSlim _gate = new(1, 1);

    public LocalAuthService(string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
            throw new ArgumentException("Data directory is required.", nameof(dataDirectory));

        DataDirectory = Path.GetFullPath(dataDirectory);
        ProfileFilePath = Path.Combine(DataDirectory, "profile.json");
    }

    public string DataDirectory { get; }
    public string ProfileFilePath { get; }

    public async Task<UserSession?> GetCurrentSessionAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(ProfileFilePath)) return null;

            await using var stream = File.OpenRead(ProfileFilePath);
            var session = await JsonSerializer.DeserializeAsync<UserSession>(
                stream, ProjectStorage.JsonOptions, cancellationToken).ConfigureAwait(false);
            return Normalize(session);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("本地身份文件格式无效。", error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UserSession> StartLocalSessionAsync(
        string displayName,
        CancellationToken cancellationToken = default)
    {
        displayName = NormalizeDisplayName(displayName);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            UserSession? existing = null;
            if (File.Exists(ProfileFilePath))
            {
                try
                {
                    await using var stream = File.OpenRead(ProfileFilePath);
                    existing = Normalize(await JsonSerializer.DeserializeAsync<UserSession>(
                        stream, ProjectStorage.JsonOptions, cancellationToken).ConfigureAwait(false));
                }
                catch (JsonException error)
                {
                    throw new InvalidDataException("本地身份文件格式无效。", error);
                }
            }

            var now = DateTimeOffset.UtcNow;
            var session = existing ?? new UserSession
            {
                UserId = $"local:{Guid.NewGuid():N}",
                CreatedAt = now,
            };
            session.SchemaVersion = UserSession.CurrentSchemaVersion;
            session.DisplayName = displayName;
            session.Mode = AccountMode.Local;
            session.UpdatedAt = now;

            Directory.CreateDirectory(DataDirectory);
            await WriteAtomicallyAsync(
                ProfileFilePath,
                JsonSerializer.Serialize(session, ProjectStorage.JsonOptions),
                cancellationToken).ConfigureAwait(false);
            return session;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(ProfileFilePath)) File.Delete(ProfileFilePath);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static UserSession? Normalize(UserSession? session)
    {
        if (session is null) return null;
        if (session.SchemaVersion > UserSession.CurrentSchemaVersion)
            throw new InvalidDataException($"本地身份版本 {session.SchemaVersion} 高于当前支持版本。");
        if (!session.UserId.StartsWith("local:", StringComparison.Ordinal)
            || !Guid.TryParseExact(session.UserId["local:".Length..], "N", out _))
            throw new InvalidDataException("本地身份标识无效。");

        session.SchemaVersion = UserSession.CurrentSchemaVersion;
        session.DisplayName = NormalizeDisplayName(session.DisplayName);
        session.Mode = AccountMode.Local;
        if (session.CreatedAt == default) session.CreatedAt = DateTimeOffset.UtcNow;
        if (session.UpdatedAt == default) session.UpdatedAt = session.CreatedAt;
        return session;
    }

    private static string NormalizeDisplayName(string displayName)
    {
        displayName = (displayName ?? string.Empty).Trim();
        if (displayName.Length == 0) throw new ArgumentException("请输入本地称呼。", nameof(displayName));
        if (displayName.Length > MaxDisplayNameLength)
            throw new ArgumentException($"本地称呼不能超过 {MaxDisplayNameLength} 个字符。", nameof(displayName));
        return displayName;
    }

    private static async Task WriteAtomicallyAsync(string path, string content, CancellationToken cancellationToken)
    {
        var temporaryPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temporaryPath, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
}
