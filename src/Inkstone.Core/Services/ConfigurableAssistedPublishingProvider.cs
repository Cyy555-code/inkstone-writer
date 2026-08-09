using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class ConfigurableAssistedPublishingProvider : IPublishingProvider
{
    private readonly PublishingPlatformDefinition _definition;

    public ConfigurableAssistedPublishingProvider(PublishingPlatformDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(definition.Id))
            throw new ArgumentException("发布平台缺少 ID。", nameof(definition));
        if (string.IsNullOrWhiteSpace(definition.DisplayName))
            throw new ArgumentException("发布平台缺少名称。", nameof(definition));
        if (!PublishingPlatformSettingsStore.TryNormalizeWebUrl(definition.AuthorPortalUrl, out var portalUrl))
            throw new ArgumentException("发布平台缺少有效的作者后台地址。", nameof(definition));

        _definition = definition.Copy();
        _definition.AuthorPortalUrl = portalUrl;
        if (!PublishingPlatformSettingsStore.TryNormalizeWebUrl(_definition.HelpUrl, out var helpUrl))
            helpUrl = string.Empty;
        _definition.HelpUrl = helpUrl;

        Descriptor = new PublishingProviderDescriptor(
            _definition.Id,
            _definition.DisplayName,
            PublishingConnectionMode.Assisted,
            PublishingProviderCapabilities.AssistedPreparation,
            _definition.AuthorPortalUrl,
            _definition.HelpUrl,
            _definition.CountUnit,
            _definition.Region,
            !_definition.IsBuiltIn,
            _definition.SortOrder);
    }

    public PublishingProviderDescriptor Descriptor { get; }

    public PublishingValidationResult ValidateProject(ProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var issues = new List<PublishingValidationIssue>();
        if (string.IsNullOrWhiteSpace(project.Title))
            issues.Add(Error($"{Descriptor.Id}.book.title", "作品名称不能为空。"));
        if (_definition.RemindAboutSynopsis && string.IsNullOrWhiteSpace(project.Profile?.Synopsis))
            issues.Add(Warning($"{Descriptor.Id}.book.synopsis", "作品简介尚未填写，创建平台作品前建议先补充。"));
        if (_definition.RemindAboutCover && string.IsNullOrWhiteSpace(project.Profile?.CoverImageData))
            issues.Add(Warning($"{Descriptor.Id}.book.cover", "作品尚未设置封面，创建平台作品前建议先准备。"));
        if (_definition.MinimumContentUnits <= 0 && _definition.MaximumContentUnits <= 0)
            issues.Add(Information(
                $"{Descriptor.Id}.rules.current",
                "该平台未配置固定正文长度限制，提交前请以作者后台的最新规则为准。"));
        return new PublishingValidationResult { Issues = issues };
    }

    public PublishingValidationResult ValidateChapter(ProjectDocument project, Chapter chapter)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(chapter);
        var issues = new List<PublishingValidationIssue>();
        if (string.IsNullOrWhiteSpace(chapter.Title))
            issues.Add(Error($"{Descriptor.Id}.chapter.title", "章节标题不能为空。"));

        var titleUnits = CountUnits(chapter.Title);
        var contentUnits = CountUnits(chapter.Content);
        var unit = UnitText;
        if (_definition.MaximumTitleUnits > 0 && titleUnits > _definition.MaximumTitleUnits)
            issues.Add(Error(
                $"{Descriptor.Id}.chapter.title-too-long",
                $"章节标题当前 {titleUnits:N0} {unit}，超过已配置的 {_definition.MaximumTitleUnits:N0} {unit}上限。"));
        if (_definition.MinimumContentUnits > 0 && contentUnits < _definition.MinimumContentUnits)
            issues.Add(Error(
                $"{Descriptor.Id}.chapter.too-short",
                $"正文当前 {contentUnits:N0} {unit}，少于已配置的 {_definition.MinimumContentUnits:N0} {unit}。"));
        if (_definition.MaximumContentUnits > 0 && contentUnits > _definition.MaximumContentUnits)
            issues.Add(Error(
                $"{Descriptor.Id}.chapter.too-long",
                $"正文当前 {contentUnits:N0} {unit}，超过已配置的 {_definition.MaximumContentUnits:N0} {unit}上限。"));

        var paragraphCount = (chapter.Content ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n')
            .Count(paragraph => !string.IsNullOrWhiteSpace(paragraph));
        var longParagraphThreshold = _definition.CountUnit == PublishingCountUnit.Words ? 300 : 1_500;
        if (contentUnits >= longParagraphThreshold && paragraphCount <= 1)
            issues.Add(Warning(
                $"{Descriptor.Id}.chapter.paragraphs",
                "正文只有一个长段落，建议合理分段后再提交。"));
        return new PublishingValidationResult { Issues = issues };
    }

    public PublishingPreparedChapter PrepareChapter(
        ProjectDocument project,
        Chapter chapter,
        PublishingTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var normalized = FanqieAssistedPublishingProvider.NormalizeParagraphs(chapter.Content);
        return new PublishingPreparedChapter(
            chapter.Title.Trim(),
            normalized,
            CountUnits(normalized),
            ValidateChapter(project, chapter),
            Descriptor.AuthorPortalUrl);
    }

    public Task<PublishingOperationResult> ConnectAsync(
        PublishingTarget target,
        CancellationToken cancellationToken = default) =>
        ExternalAction($"请在{Descriptor.DisplayName}作者后台完成登录。", cancellationToken);

    public Task<PublishingOperationResult> EnsureBookAsync(
        ProjectDocument project,
        PublishingTarget target,
        CancellationToken cancellationToken = default) =>
        ExternalAction($"请在{Descriptor.DisplayName}作者后台创建或选择作品，并把作品 ID 记录回发布中心。", cancellationToken);

    public Task<PublishingOperationResult> PublishChapterAsync(
        ProjectDocument project,
        Chapter chapter,
        PublishingTarget target,
        DateTimeOffset? scheduledAt = null,
        CancellationToken cancellationToken = default) =>
        ExternalAction($"稿件已准备好，请在{Descriptor.DisplayName}作者后台完成最终检查和发布。", cancellationToken);

    public Task<PublishingOperationResult> GetChapterStatusAsync(
        PublishingTarget target,
        PublishingChapterState chapter,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new PublishingOperationResult(
            PublishingOperationDisposition.NotSupported,
            $"{Descriptor.DisplayName}未连接公开状态查询 API，发布状态需要在本机确认。",
            Descriptor.AuthorPortalUrl));
    }

    private int CountUnits(string? value) => ProofreadingService.CountWords(value);

    private string UnitText => _definition.CountUnit == PublishingCountUnit.Words ? "词" : "字";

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

    private static PublishingValidationIssue Information(string code, string message) =>
        new(code, PublishingValidationSeverity.Information, message);

    private static PublishingValidationIssue Warning(string code, string message) =>
        new(code, PublishingValidationSeverity.Warning, message);

    private static PublishingValidationIssue Error(string code, string message) =>
        new(code, PublishingValidationSeverity.Error, message);
}
