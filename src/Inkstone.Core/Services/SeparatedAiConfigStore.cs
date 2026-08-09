using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public interface IAiConfigStore
{
    Task<AiConfig> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AiConfig config, CancellationToken cancellationToken = default);
}

public interface IAiSecretStore
{
    Task<string?> ReadAsync(CancellationToken cancellationToken = default);
    Task WriteAsync(string secret, CancellationToken cancellationToken = default);
    Task DeleteAsync(CancellationToken cancellationToken = default);
}

public sealed class SeparatedAiConfigStore(IProjectStorage metadataStorage, IAiSecretStore secretStore) : IAiConfigStore
{
    public async Task<AiConfig> LoadAsync(CancellationToken cancellationToken = default)
    {
        var config = await metadataStorage.LoadAiConfigAsync(cancellationToken);
        var secureKey = await secretStore.ReadAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(secureKey) && !string.IsNullOrWhiteSpace(config.ApiKey))
        {
            secureKey = config.ApiKey;
            await secretStore.WriteAsync(secureKey, cancellationToken);
            await metadataStorage.SaveAiConfigAsync(CreateMetadata(config), cancellationToken);
        }

        config.ApiKey = secureKey ?? string.Empty;
        return config;
    }

    public async Task SaveAsync(AiConfig config, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(config.ApiKey))
            await secretStore.DeleteAsync(cancellationToken);
        else
            await secretStore.WriteAsync(config.ApiKey, cancellationToken);

        await metadataStorage.SaveAiConfigAsync(CreateMetadata(config), cancellationToken);
    }

    private static AiConfig CreateMetadata(AiConfig config) => new()
    {
        Provider = config.Provider,
        BaseUrl = config.BaseUrl,
        Model = config.Model,
        ApiKey = string.Empty,
        AutoReviewEnabled = config.AutoReviewEnabled,
        AutoReviewIntervalMinutes = config.AutoReviewIntervalMinutes,
        Pricing = AiPricingConfig.Normalize(config.Pricing).Copy(),
        TaskProfiles = AiTaskProfiles.Normalize(config.TaskProfiles).Copy(),
    };
}
