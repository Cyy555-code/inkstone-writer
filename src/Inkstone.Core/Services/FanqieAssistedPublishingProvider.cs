using System.Text.RegularExpressions;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed partial class FanqieAssistedPublishingProvider : IPublishingProvider
{
    public const int MinimumChapterCharacters = 1_000;
    public const int MaximumChapterCharacters = 50_000;
    public const string AuthorPortalUrl = "https://fanqienovel.com/writer/zone/";
    public const string PublishingHelpUrl = "https://fanqienovel.com/writer/zone/help/search?key=%E5%AE%9A%E6%97%B6%E5%8F%91%E5%B8%83";

    public PublishingProviderDescriptor Descriptor { get; } = new(
        PublishingPlatformIds.Fanqie,
        "番茄小说",
        PublishingConnectionMode.Assisted,
        PublishingProviderCapabilities.AssistedPreparation,
        AuthorPortalUrl,
        PublishingHelpUrl,
        PublishingCountUnit.Characters,
        "中国",
        false,
        10);

    public PublishingValidationResult ValidateProject(ProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var issues = new List<PublishingValidationIssue>();
        if (string.IsNullOrWhiteSpace(project.Title))
            issues.Add(Error("fanqie.book.title", "作品名称不能为空。"));
        if (string.IsNullOrWhiteSpace(project.Profile?.Synopsis))
            issues.Add(Warning("fanqie.book.synopsis", "作品简介尚未填写，创建平台作品前需要补充。"));
        if (string.IsNullOrWhiteSpace(project.Profile?.CoverImageData))
            issues.Add(Warning("fanqie.book.cover", "作品尚未设置封面，平台建书时需要准备封面。"));
        return new PublishingValidationResult { Issues = issues };
    }

    public PublishingValidationResult ValidateChapter(ProjectDocument project, Chapter chapter)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(chapter);
        var issues = new List<PublishingValidationIssue>();
        if (string.IsNullOrWhiteSpace(chapter.Title))
            issues.Add(Error("fanqie.chapter.title", "章节标题不能为空。"));

        var characterCount = ProofreadingService.CountWords(chapter.Content);
        if (characterCount < MinimumChapterCharacters)
            issues.Add(Error("fanqie.chapter.too-short", $"章节当前 {characterCount:N0} 字，番茄公开规则要求至少 {MinimumChapterCharacters:N0} 字。"));
        if (characterCount > MaximumChapterCharacters)
            issues.Add(Error("fanqie.chapter.too-long", $"章节当前 {characterCount:N0} 字，超过番茄公开规则的 {MaximumChapterCharacters:N0} 字上限。"));

        var paragraphs = ParagraphSplitRegex().Split(chapter.Content ?? string.Empty)
            .Count(paragraph => !string.IsNullOrWhiteSpace(paragraph));
        if (characterCount >= 1_500 && paragraphs <= 1)
            issues.Add(Warning("fanqie.chapter.paragraphs", "正文只有一个长段落，建议合理分段后再提交审核。"));
        return new PublishingValidationResult { Issues = issues };
    }

    public PublishingPreparedChapter PrepareChapter(
        ProjectDocument project,
        Chapter chapter,
        PublishingTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var normalized = NormalizeParagraphs(chapter.Content);
        return new PublishingPreparedChapter(
            chapter.Title.Trim(),
            normalized,
            ProofreadingService.CountWords(normalized),
            ValidateChapter(project, chapter),
            Descriptor.AuthorPortalUrl);
    }

    public Task<PublishingOperationResult> ConnectAsync(
        PublishingTarget target,
        CancellationToken cancellationToken = default) =>
        ExternalAction("请在番茄作者后台完成登录。", cancellationToken);

    public Task<PublishingOperationResult> EnsureBookAsync(
        ProjectDocument project,
        PublishingTarget target,
        CancellationToken cancellationToken = default) =>
        ExternalAction("请在番茄作者后台创建或选择作品，并把作品 ID 记录回发布中心。", cancellationToken);

    public Task<PublishingOperationResult> PublishChapterAsync(
        ProjectDocument project,
        Chapter chapter,
        PublishingTarget target,
        DateTimeOffset? scheduledAt = null,
        CancellationToken cancellationToken = default) =>
        ExternalAction("稿件已准备好，请在番茄作者后台检查并确认发布。", cancellationToken);

    public Task<PublishingOperationResult> GetChapterStatusAsync(
        PublishingTarget target,
        PublishingChapterState chapter,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new PublishingOperationResult(
            PublishingOperationDisposition.NotSupported,
            "番茄尚未提供公开状态查询 API，发布状态需要在本机确认。",
            Descriptor.AuthorPortalUrl));
    }

    public static string NormalizeParagraphs(string? content)
    {
        var normalized = (content ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var paragraphs = normalized.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0);
        return string.Join(Environment.NewLine + Environment.NewLine, paragraphs);
    }

    private Task<PublishingOperationResult> ExternalAction(
        string message,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new PublishingOperationResult(
            PublishingOperationDisposition.ExternalActionRequired,
            message,
            Descriptor.AuthorPortalUrl));
    }

    private static PublishingValidationIssue Error(string code, string message) =>
        new(code, PublishingValidationSeverity.Error, message);

    private static PublishingValidationIssue Warning(string code, string message) =>
        new(code, PublishingValidationSeverity.Warning, message);

    [GeneratedRegex(@"(?:\r?\n){2,}", RegexOptions.CultureInvariant)]
    private static partial Regex ParagraphSplitRegex();
}
