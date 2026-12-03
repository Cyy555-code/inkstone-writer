using System.Text;
using System.Text.Json;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

/// <summary>
/// Persists only account labels and the user's explicit local binding acknowledgement.
/// Browser credentials and cookies are managed separately by WebView2.
/// </summary>
public sealed class PublishingBrowserAccountStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PublishingBrowserAccountStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        FilePath = Path.Combine(dataDirectory, "publishing-browser-accounts.json");
    }

    public string FilePath { get; }

    public async Task<PublishingBrowserAccount> LoadAsync(
        string providerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var library = await LoadLibraryCoreAsync(cancellationToken).ConfigureAwait(false);
            return library.Accounts.FirstOrDefault(account =>
                       string.Equals(account.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))?.Copy()
                   ?? new PublishingBrowserAccount { ProviderId = providerId.Trim() };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(
        PublishingBrowserAccount account,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (string.IsNullOrWhiteSpace(account.ProviderId))
            throw new InvalidDataException("浏览器账号缺少平台 ID。");

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var library = await LoadLibraryCoreAsync(cancellationToken).ConfigureAwait(false);
            var normalized = account.Copy();
            normalized.ProviderId = normalized.ProviderId.Trim().ToLowerInvariant();
            normalized.AccountLabel = normalized.AccountLabel?.Trim() ?? string.Empty;
            if (!normalized.IsBound) normalized.BoundAt = null;
            else normalized.BoundAt ??= DateTimeOffset.Now;

            var index = library.Accounts.FindIndex(item =>
                string.Equals(item.ProviderId, normalized.ProviderId, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) library.Accounts[index] = normalized;
            else library.Accounts.Add(normalized);
            await SaveLibraryCoreAsync(library, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<PublishingBrowserAccountLibrary> LoadLibraryCoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(FilePath)) return new PublishingBrowserAccountLibrary();
        await using var stream = File.OpenRead(FilePath);
        var library = await JsonSerializer.DeserializeAsync<PublishingBrowserAccountLibrary>(
                          stream, JsonOptions, cancellationToken).ConfigureAwait(false)
                      ?? new PublishingBrowserAccountLibrary();
        if (library.SchemaVersion > PublishingBrowserAccountLibrary.CurrentSchemaVersion)
            throw new InvalidDataException($"浏览器账号数据版本 {library.SchemaVersion} 高于当前支持版本。");
        library.SchemaVersion = PublishingBrowserAccountLibrary.CurrentSchemaVersion;
        library.Accounts = (library.Accounts ?? [])
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.ProviderId))
            .GroupBy(item => item.ProviderId.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last())
            .ToList();
        foreach (var item in library.Accounts)
        {
            item.ProviderId = item.ProviderId.Trim().ToLowerInvariant();
            item.AccountLabel = item.AccountLabel?.Trim() ?? string.Empty;
            if (!item.IsBound) item.BoundAt = null;
        }
        return library;
    }

    private async Task SaveLibraryCoreAsync(
        PublishingBrowserAccountLibrary library,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var temporaryPath = FilePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            var json = JsonSerializer.Serialize(library, JsonOptions);
            await File.WriteAllTextAsync(temporaryPath, json, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, FilePath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
}
