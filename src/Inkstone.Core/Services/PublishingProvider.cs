using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

[Flags]
public enum PublishingProviderCapabilities
{
    None = 0,
    AssistedPreparation = 1,
    DirectConnection = 2,
    CreateBook = 4,
    PublishChapter = 8,
    ScheduleChapter = 16,
    QueryStatus = 32,
}

public enum PublishingValidationSeverity
{
    Information,
    Warning,
    Error,
}

public enum PublishingOperationDisposition
{
    Completed,
    ExternalActionRequired,
    NotSupported,
    Failed,
}

public sealed record PublishingProviderDescriptor(
    string Id,
    string DisplayName,
    PublishingConnectionMode ConnectionMode,
    PublishingProviderCapabilities Capabilities,
    string AuthorPortalUrl,
    string HelpUrl,
    PublishingCountUnit CountUnit = PublishingCountUnit.Characters,
    string Region = "中国",
    bool IsCustom = false,
    int SortOrder = 1_000);

public sealed record PublishingValidationIssue(
    string Code,
    PublishingValidationSeverity Severity,
    string Message);

public sealed class PublishingValidationResult
{
    public List<PublishingValidationIssue> Issues { get; init; } = [];
    public bool CanContinue => Issues.All(issue => issue.Severity != PublishingValidationSeverity.Error);
    public int ErrorCount => Issues.Count(issue => issue.Severity == PublishingValidationSeverity.Error);
    public int WarningCount => Issues.Count(issue => issue.Severity == PublishingValidationSeverity.Warning);
}

public sealed record PublishingPreparedChapter(
    string Title,
    string Content,
    int CharacterCount,
    PublishingValidationResult Validation,
    string AuthorPortalUrl);

public sealed record PublishingOperationResult(
    PublishingOperationDisposition Disposition,
    string Message,
    string ActionUrl = "",
    string RemoteId = "",
    PublishingChapterStatus? ChapterStatus = null);

public interface IPublishingProvider
{
    PublishingProviderDescriptor Descriptor { get; }

    PublishingValidationResult ValidateProject(ProjectDocument project);
    PublishingValidationResult ValidateChapter(ProjectDocument project, Chapter chapter);
    PublishingPreparedChapter PrepareChapter(ProjectDocument project, Chapter chapter, PublishingTarget target);

    Task<PublishingOperationResult> ConnectAsync(
        PublishingTarget target,
        CancellationToken cancellationToken = default);

    Task<PublishingOperationResult> EnsureBookAsync(
        ProjectDocument project,
        PublishingTarget target,
        CancellationToken cancellationToken = default);

    Task<PublishingOperationResult> PublishChapterAsync(
        ProjectDocument project,
        Chapter chapter,
        PublishingTarget target,
        DateTimeOffset? scheduledAt = null,
        CancellationToken cancellationToken = default);

    Task<PublishingOperationResult> GetChapterStatusAsync(
        PublishingTarget target,
        PublishingChapterState chapter,
        CancellationToken cancellationToken = default);
}

public sealed class PublishingProviderRegistry
{
    private readonly Dictionary<string, IPublishingProvider> _providers;

    public PublishingProviderRegistry(IEnumerable<IPublishingProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.ToDictionary(
            provider => provider.Descriptor.Id,
            StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<IPublishingProvider> Providers => _providers.Values
        .OrderBy(provider => provider.Descriptor.SortOrder)
        .ThenBy(provider => provider.Descriptor.DisplayName, StringComparer.CurrentCulture)
        .ToList();

    public IPublishingProvider GetRequired(string providerId) =>
        _providers.TryGetValue(providerId ?? string.Empty, out var provider)
            ? provider
            : throw new KeyNotFoundException($"未安装发布平台适配器：{providerId}");

    public static PublishingProviderRegistry CreateDefault(
        IEnumerable<PublishingPlatformDefinition>? customPlatforms = null)
    {
        var providers = PublishingPlatformCatalog.BuiltInPlatforms
            .Select<PublishingPlatformDefinition, IPublishingProvider>(definition =>
                definition.Id == PublishingPlatformIds.Fanqie
                    ? new FanqieAssistedPublishingProvider()
                    : new ConfigurableAssistedPublishingProvider(definition))
            .ToList();
        providers.AddRange((customPlatforms ?? [])
            .Where(definition => definition is not null)
            .Select(definition => new ConfigurableAssistedPublishingProvider(definition)));
        return new PublishingProviderRegistry(providers);
    }
}
