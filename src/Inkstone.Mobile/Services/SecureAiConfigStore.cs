using Inkstone.Core.Services;

namespace Inkstone.Mobile.Services;

public sealed class MauiAiSecretStore : IAiSecretStore
{
    private const string ApiKeyName = "inkstone.ai.api-key";

    public async Task<string?> ReadAsync(CancellationToken cancellationToken = default) =>
        await SecureStorage.Default.GetAsync(ApiKeyName);

    public async Task WriteAsync(string secret, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await SecureStorage.Default.SetAsync(ApiKeyName, secret);
    }

    public Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SecureStorage.Default.Remove(ApiKeyName);
        return Task.CompletedTask;
    }
}
