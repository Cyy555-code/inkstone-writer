using System.Security.Cryptography;
using System.Text;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class PublishingService
{
    public static PublishingProjectState NormalizeProjectState(PublishingProjectState? value, string projectId)
    {
        var state = value ?? new PublishingProjectState();
        state.ProjectId = string.IsNullOrWhiteSpace(projectId) ? state.ProjectId?.Trim() ?? string.Empty : projectId.Trim();
        state.Targets = (state.Targets ?? [])
            .Where(target => target is not null)
            .ToList();

        var usedTargetIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in state.Targets)
        {
            if (string.IsNullOrWhiteSpace(target.Id) || !usedTargetIds.Add(target.Id))
            {
                target.Id = Guid.NewGuid().ToString("N");
                usedTargetIds.Add(target.Id);
            }
            target.ProviderId = NormalizeProviderId(target.ProviderId);
            if (!Enum.IsDefined(target.ConnectionMode)) target.ConnectionMode = PublishingConnectionMode.Assisted;
            target.AccountLabel = target.AccountLabel?.Trim() ?? string.Empty;
            target.RemoteBookId = target.RemoteBookId?.Trim() ?? string.Empty;
            target.RemoteBookTitle = target.RemoteBookTitle?.Trim() ?? string.Empty;
            target.Chapters = (target.Chapters ?? [])
                .Where(chapter => chapter is not null && !string.IsNullOrWhiteSpace(chapter.LocalChapterId))
                .GroupBy(chapter => chapter.LocalChapterId, StringComparer.Ordinal)
                .Select(group => group.Last())
                .ToList();
            foreach (var chapter in target.Chapters) NormalizeChapterState(chapter);
        }
        return state;
    }

    public static PublishingTarget EnsureTarget(
        PublishingProjectState projectState,
        IPublishingProvider provider)
    {
        ArgumentNullException.ThrowIfNull(projectState);
        ArgumentNullException.ThrowIfNull(provider);
        var target = projectState.Targets.FirstOrDefault(item =>
            string.Equals(item.ProviderId, provider.Descriptor.Id, StringComparison.OrdinalIgnoreCase));
        if (target is not null) return target;

        target = new PublishingTarget
        {
            ProviderId = provider.Descriptor.Id,
            ConnectionMode = provider.Descriptor.ConnectionMode,
        };
        projectState.Targets.Add(target);
        projectState.UpdatedAt = DateTimeOffset.Now;
        return target;
    }

    public static PublishingChapterState? FindChapterState(PublishingTarget target, string chapterId) =>
        target.Chapters.FirstOrDefault(chapter => chapter.LocalChapterId == chapterId);

    public static PublishingChapterDisplayStatus GetDisplayStatus(
        PublishingTarget target,
        Chapter chapter)
    {
        var state = FindChapterState(target, chapter.Id);
        if (state is null) return PublishingChapterDisplayStatus.NotPrepared;
        var fingerprint = ComputeChapterHash(chapter);
        if (state.Status == PublishingChapterStatus.Published
            && !string.Equals(state.PublishedContentHash, fingerprint, StringComparison.OrdinalIgnoreCase))
            return PublishingChapterDisplayStatus.Changed;
        if (state.Status == PublishingChapterStatus.Prepared
            && !string.Equals(state.LastPreparedHash, fingerprint, StringComparison.OrdinalIgnoreCase))
            return PublishingChapterDisplayStatus.Changed;
        return state.Status switch
        {
            PublishingChapterStatus.Prepared => PublishingChapterDisplayStatus.Prepared,
            PublishingChapterStatus.Scheduled => PublishingChapterDisplayStatus.Scheduled,
            PublishingChapterStatus.Reviewing => PublishingChapterDisplayStatus.Reviewing,
            PublishingChapterStatus.Published => PublishingChapterDisplayStatus.Published,
            PublishingChapterStatus.Rejected => PublishingChapterDisplayStatus.Rejected,
            PublishingChapterStatus.Failed => PublishingChapterDisplayStatus.Failed,
            _ => PublishingChapterDisplayStatus.NotPrepared,
        };
    }

    public static PublishingChapterState MarkPrepared(PublishingProjectState projectState, PublishingTarget target, Chapter chapter)
    {
        var state = EnsureChapterState(target, chapter.Id);
        state.Status = PublishingChapterStatus.Prepared;
        state.LastPreparedHash = ComputeChapterHash(chapter);
        state.LastMessage = string.Empty;
        Touch(projectState, target);
        return state;
    }

    public static PublishingChapterState MarkPublished(
        PublishingProjectState projectState,
        PublishingTarget target,
        Chapter chapter,
        string? remoteChapterId = null,
        DateTimeOffset? publishedAt = null)
    {
        var state = EnsureChapterState(target, chapter.Id);
        var fingerprint = ComputeChapterHash(chapter);
        state.Status = PublishingChapterStatus.Published;
        state.LastPreparedHash = fingerprint;
        state.PublishedContentHash = fingerprint;
        state.RemoteChapterId = remoteChapterId?.Trim() ?? state.RemoteChapterId;
        state.PublishedAt = publishedAt ?? DateTimeOffset.Now;
        state.ScheduledAt = null;
        state.LastMessage = string.Empty;
        Touch(projectState, target);
        return state;
    }

    public static void UpdateTargetMapping(
        PublishingProjectState projectState,
        PublishingTarget target,
        string accountLabel,
        string remoteBookId,
        string remoteBookTitle)
    {
        target.AccountLabel = accountLabel?.Trim() ?? string.Empty;
        target.RemoteBookId = remoteBookId?.Trim() ?? string.Empty;
        target.RemoteBookTitle = remoteBookTitle?.Trim() ?? string.Empty;
        Touch(projectState, target);
    }

    public static string ComputeChapterHash(Chapter chapter)
    {
        ArgumentNullException.ThrowIfNull(chapter);
        var normalized = $"{chapter.Title?.Trim()}\n{NormalizeContentForHash(chapter.Content)}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
    }

    private static PublishingChapterState EnsureChapterState(PublishingTarget target, string chapterId)
    {
        var state = FindChapterState(target, chapterId);
        if (state is not null) return state;
        state = new PublishingChapterState { LocalChapterId = chapterId };
        target.Chapters.Add(state);
        return state;
    }

    private static void NormalizeChapterState(PublishingChapterState chapter)
    {
        chapter.LocalChapterId = chapter.LocalChapterId.Trim();
        chapter.RemoteChapterId = chapter.RemoteChapterId?.Trim() ?? string.Empty;
        chapter.LastPreparedHash = NormalizeHash(chapter.LastPreparedHash);
        chapter.PublishedContentHash = NormalizeHash(chapter.PublishedContentHash);
        chapter.LastMessage ??= string.Empty;
        if (!Enum.IsDefined(chapter.Status)) chapter.Status = PublishingChapterStatus.NotPrepared;
    }

    private static void Touch(PublishingProjectState projectState, PublishingTarget target)
    {
        var now = DateTimeOffset.Now;
        target.UpdatedAt = now;
        projectState.UpdatedAt = now;
    }

    private static string NormalizeProviderId(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return normalized.Length is > 0 and <= 64
               && normalized.All(character => char.IsLetterOrDigit(character) || character is '-' or '_')
            ? normalized
            : PublishingPlatformIds.Fanqie;
    }

    private static string NormalizeHash(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return normalized.Length == 64 && normalized.All(Uri.IsHexDigit) ? normalized : string.Empty;
    }

    private static string NormalizeContentForHash(string? content) =>
        (content ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim();
}
