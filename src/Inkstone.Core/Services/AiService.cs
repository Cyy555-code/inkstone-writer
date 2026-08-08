using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed class AiService
{
    private const int DefaultSemanticSegmentLength = 5000;
    private const int TypoReviewSegmentLength = 800;
    private static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };

    public event EventHandler<AiTokenUsageReportedEventArgs>? TokenUsageReported;

    public static Uri NormalizeChatEndpoint(string baseUrl)
    {
        var builder = CreateEndpointBuilder(baseUrl);
        var path = builder.Path.TrimEnd('/');
        if (!path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            path += "/chat/completions";
        builder.Path = path;
        return builder.Uri;
    }

    public static Uri NormalizeModelsEndpoint(string baseUrl)
    {
        var builder = CreateEndpointBuilder(baseUrl);
        var path = builder.Path.TrimEnd('/');
        const string chatSuffix = "/chat/completions";
        if (path.EndsWith(chatSuffix, StringComparison.OrdinalIgnoreCase))
            path = path[..^chatSuffix.Length];
        if (!path.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            path += "/models";
        builder.Path = path;
        return builder.Uri;
    }

    public async Task<IReadOnlyList<string>> GetAvailableModelsAsync(
        AiConfig config,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(config.BaseUrl) || string.IsNullOrWhiteSpace(config.ApiKey))
            throw new InvalidOperationException("请先填写 API 地址和密钥。");

        using var request = new HttpRequestMessage(HttpMethod.Get, NormalizeModelsEndpoint(config.BaseUrl));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
        using var response = await Client.SendAsync(request, cancellationToken);
        var raw = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorMessage = TryReadError(raw) ?? $"读取模型列表失败（{(int)response.StatusCode}）。";
            throw new HttpRequestException(errorMessage, null, response.StatusCode);
        }

        using var json = JsonDocument.Parse(raw);
        if (!json.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("AI 服务返回的模型列表格式不受支持。");

        var models = data.EnumerateArray()
            .Select(model => GetString(model, "id"))
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return models.Length > 0
            ? models
            : throw new InvalidDataException("AI 服务没有返回可用模型。");
    }

    public async Task TestConnectionAsync(AiConfig config, CancellationToken cancellationToken = default) =>
        _ = await SendAsync(
            config,
            [new ChatMessage("user", "仅回复“连接成功”四个字。")],
            0,
            AiUsageFeature.ConnectionTest,
            cancellationToken);

    public Task<IReadOnlyList<ReviewIssue>> ReviewAsync(
        AiConfig config,
        Chapter chapter,
        IProgress<AiReviewProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ReviewAsync(config, chapter, progress, null, cancellationToken);

    public async Task<IReadOnlyList<ReviewIssue>> ReviewAsync(
        AiConfig config,
        Chapter chapter,
        IProgress<AiReviewProgress>? progress,
        Func<AiReviewSegmentResult, Task>? onSegmentCompleted,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(chapter.Content)) return [];
        var customInstructions = config.CustomInstructionsFor(AiUsageFeature.Review);
        config = config.ForFeature(AiUsageFeature.Review);

        var typoSegments = CreateTypoReviewSegments(chapter.Content, TypoReviewSegmentLength);
        var totalSteps = typoSegments.Count + 1;
        var issues = new List<ReviewIssue>();
        for (var index = 0; index < typoSegments.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var segment = typoSegments[index];
            progress?.Report(new AiReviewProgress(
                index + 1,
                totalSteps,
                "错别字检查",
                index + 1,
                typoSegments.Count));
            var content = await SendAsync(
                config,
                [
                    new ChatMessage("system", WithCustomInstructions("你是严谨的中文小说文字校对员。只返回 JSON 数组，不要 Markdown。只检查确定的错别字、同音误用、漏字或多字，不检查标点、语病、措辞和文学风格。每项必须含 type、title、message、suggestion、excerpt，type 必须为 typo；excerpt 必须是原文中最短且精确的 1-4 个字符，suggestion 只能填写一处可直接替换的文字，不得解释或给多个方案。没有确定错字时返回空数组，每批最多 12 项。", customInstructions)),
                    new ChatMessage("user", $"请逐句检查小说章节《{chapter.Title}》的错别字，这是第 {index + 1}/{typoSegments.Count} 批。只检查下面原文：\n\n{segment.Text}"),
                ],
                0.05,
                AiUsageFeature.Review,
                cancellationToken);
            var segmentIssues = ParseReviewIssues(content, chapter.Content, segment, 12)
                .Where(issue => issue.Type == ReviewIssueType.Typo)
                .GroupBy(issue => (issue.Type, issue.Title, issue.Index, issue.Excerpt, issue.Suggestion))
                .Select(group => group.First())
                .ToList();
            issues.AddRange(segmentIssues);
            if (onSegmentCompleted is not null)
            {
                await onSegmentCompleted(new AiReviewSegmentResult(
                    index + 1,
                    totalSteps,
                    segment,
                    segmentIssues,
                    "错别字检查",
                    index + 1,
                    typoSegments.Count));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var fullChapter = new ReviewTextSegment(0, chapter.Content);
        progress?.Report(new AiReviewProgress(totalSteps, totalSteps, "全文审校", 1, 1));
        var fullReviewContent = await SendAsync(
            config,
            [
                new ChatMessage("system", WithCustomInstructions("你是严谨的中文小说编辑。只返回 JSON 数组，不要 Markdown。审校整章的标点、语句和表达，不检查错别字、漏字或多字。每项必须含 type、title、message、suggestion、excerpt，type 只能是 punctuation 或 style。punctuation 的 excerpt 只返回需要修改的标点；style 的 excerpt 返回原文中能精确定位问题的最短片段，改写建议放入 suggestion，解释放入 message。只报告明确或高价值的问题，不要把文学风格统一改成公文；最多 30 项。", customInstructions)),
                new ChatMessage("user", $"请对小说章节《{chapter.Title}》进行一次完整审校。下面是本章全文：\n\n{chapter.Content}"),
            ],
            0.25,
            AiUsageFeature.Review,
            cancellationToken);
        var fullReviewIssues = ParseReviewIssues(fullReviewContent, chapter.Content, fullChapter, 30)
            .Where(issue => issue.Type != ReviewIssueType.Typo)
            .GroupBy(issue => (issue.Type, issue.Title, issue.Index, issue.Excerpt, issue.Suggestion))
            .Select(group => group.First())
            .ToList();
        issues.AddRange(fullReviewIssues);
        if (onSegmentCompleted is not null)
        {
            await onSegmentCompleted(new AiReviewSegmentResult(
                totalSteps,
                totalSteps,
                fullChapter,
                fullReviewIssues,
                "全文审校",
                1,
                1));
        }

        return issues
            .GroupBy(issue => (issue.Type, issue.Title, issue.Index, issue.Excerpt))
            .Select(group => group.First())
            .ToList();
    }

    public static int GetReviewStepCount(string content) =>
        string.IsNullOrWhiteSpace(content) ? 0 : CreateTypoReviewSegments(content).Count + 1;

    public static IReadOnlyList<ReviewTextSegment> CreateTypoReviewSegments(
        string content,
        int maximumLength = TypoReviewSegmentLength)
    {
        if (maximumLength < 256) throw new ArgumentOutOfRangeException(nameof(maximumLength));
        if (string.IsNullOrEmpty(content)) return [];

        var segments = new List<ReviewTextSegment>();
        var offset = 0;
        while (offset < content.Length)
        {
            var end = Math.Min(content.Length, offset + maximumLength);
            if (end < content.Length)
            {
                var minimumBreak = offset + Math.Max(128, maximumLength / 3);
                end = FindSentenceFirstBreak(content, minimumBreak, end);
                if (end < content.Length && end > offset && content[end - 1] == '\r' && content[end] == '\n')
                    end--;
            }

            segments.Add(new ReviewTextSegment(offset, content[offset..end]));
            offset = end;
        }
        return segments;
    }

    public static IReadOnlyList<ReviewTextSegment> CreateReviewSegments(
        string content,
        int maximumLength = DefaultSemanticSegmentLength)
    {
        if (maximumLength < 256) throw new ArgumentOutOfRangeException(nameof(maximumLength));
        if (string.IsNullOrEmpty(content)) return [];

        var segments = new List<ReviewTextSegment>();
        var offset = 0;
        while (offset < content.Length)
        {
            var end = Math.Min(content.Length, offset + maximumLength);
            if (end < content.Length)
            {
                var minimumBreak = offset + maximumLength / 2;
                end = FindSemanticBreak(content, minimumBreak, end);
                if (end < content.Length && end > offset && content[end - 1] == '\r' && content[end] == '\n')
                    end--;
            }

            var text = content[offset..end];
            segments.Add(new ReviewTextSegment(offset, text));
            offset = end;
        }
        return segments;
    }

    private static int FindSentenceFirstBreak(string content, int minimumBreak, int maximumBreak)
    {
        var sentenceBreak = -1;
        var paragraphBreak = -1;
        var clauseBreak = -1;
        for (var boundary = minimumBreak; boundary <= maximumBreak; boundary++)
        {
            var character = content[boundary - 1];
            if (character is '。' or '！' or '？' or '!' or '?')
            {
                sentenceBreak = IncludeClosingQuotes(content, boundary, maximumBreak);
            }
            else if (character == '\n')
            {
                paragraphBreak = boundary;
            }
            else if (character is '；' or ';' or '，' or ',')
            {
                clauseBreak = boundary;
            }
        }

        if (sentenceBreak >= minimumBreak) return sentenceBreak;
        if (paragraphBreak >= minimumBreak) return paragraphBreak;
        if (clauseBreak >= minimumBreak) return clauseBreak;
        return maximumBreak;
    }

    private static int FindSemanticBreak(string content, int minimumBreak, int maximumBreak)
    {
        var sceneOrBlankLineBreak = -1;
        var paragraphBreak = -1;
        var sentenceBreak = -1;
        var clauseBreak = -1;

        for (var boundary = minimumBreak; boundary <= maximumBreak; boundary++)
        {
            var character = content[boundary - 1];
            if (character == '\n')
            {
                paragraphBreak = boundary;
                var lineEnd = boundary - 1;
                if (lineEnd > 0 && content[lineEnd - 1] == '\r') lineEnd--;
                var previousNewLine = lineEnd > 0
                    ? content.LastIndexOf('\n', lineEnd - 1)
                    : -1;
                var lineStart = previousNewLine + 1;
                var line = content.AsSpan(lineStart, lineEnd - lineStart).Trim();
                if (line.IsEmpty || IsSceneSeparator(line)) sceneOrBlankLineBreak = boundary;
                continue;
            }

            if (character is '。' or '！' or '？' or '!' or '?')
            {
                sentenceBreak = IncludeClosingQuotes(content, boundary, maximumBreak);
            }
            else if (character is '；' or ';' or '，' or ',')
            {
                clauseBreak = boundary;
            }
        }

        if (sceneOrBlankLineBreak >= minimumBreak) return sceneOrBlankLineBreak;
        if (paragraphBreak >= minimumBreak) return paragraphBreak;
        if (sentenceBreak >= minimumBreak) return sentenceBreak;
        if (clauseBreak >= minimumBreak) return clauseBreak;
        return maximumBreak;
    }

    private static int IncludeClosingQuotes(string content, int boundary, int maximumBreak)
    {
        while (boundary < maximumBreak
               && content[boundary] is '”' or '’' or '"' or '\'' or '》' or '）' or ')' or '】' or ']')
            boundary++;
        return boundary;
    }

    private static bool IsSceneSeparator(ReadOnlySpan<char> line)
    {
        var markerCount = 0;
        foreach (var character in line)
        {
            if (char.IsWhiteSpace(character)) continue;
            if (character is not ('*' or '＊' or '-' or '—' or '_' or '=' or '~' or '#'
                or '＃' or '·' or '•' or '…'))
                return false;
            markerCount++;
        }
        return markerCount >= 2;
    }

    public async Task<ConsistencyReport> AnalyzeConsistencyAsync(
        AiConfig config,
        ProjectDocument project,
        IProgress<AiConsistencyProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return await AnalyzeConsistencyAsync(
            config, project, project.KnowledgeEntries, progress, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ConsistencyReport> AnalyzeConsistencyAsync(
        AiConfig config,
        ProjectDocument project,
        IReadOnlyList<KnowledgeEntry> knowledgeEntries,
        IProgress<AiConsistencyProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var customInstructions = config.CustomInstructionsFor(AiUsageFeature.Consistency);
        config = config.ForFeature(AiUsageFeature.Consistency);
        var segments = CreateConsistencySegments(project);
        var report = new ConsistencyReport
        {
            SourceFingerprint = ProjectConsistencyService.ComputeFingerprint(project, knowledgeEntries),
            Model = config.Model,
        };
        if (segments.Count == 0) return report;

        var knowledge = BuildKnowledgeContext(knowledgeEntries);
        var digests = new List<string>();
        var issues = new List<ConsistencyIssue>();
        for (var index = 0; index < segments.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new AiConsistencyProgress("提取章节事实", index + 1, segments.Count));
            var segment = segments[index];
            var response = await SendAsync(
                config,
                [
                    new ChatMessage("system", WithCustomInstructions("你是中文长篇小说的连续性编辑。只返回 JSON 对象，不要 Markdown。对象必须包含 digest 和 issues。digest 用不超过 1400 个汉字记录本段中人物身份、关系、外貌、持有物、伤病、位置、日期时间、事件先后、世界规则和状态变化，保留提供的 chapterId。issues 是本段内部或与资料库冲突的问题数组，每项含 type（character、timeline、location、world、continuity）、severity（info、warning、critical）、title、message、suggestion、chapterId、relatedChapterId、evidence。没有问题时返回空数组，不得把刻意悬念当成错误。", customInstructions)),
                    new ChatMessage("user", $"作品：{project.Title}\n故事资料库：\n{knowledge}\n\n待分析正文：\n{segment.Text}"),
                ],
                0.15,
                AiUsageFeature.Consistency,
                cancellationToken);
            var extraction = ParseConsistencyExtraction(response, project);
            if (!string.IsNullOrWhiteSpace(extraction.Digest)) digests.Add(extraction.Digest);
            issues.AddRange(extraction.Issues);
        }

        var evidence = new List<string>();
        if (!string.IsNullOrWhiteSpace(knowledge)) evidence.Add("[故事资料库]\n" + knowledge);
        evidence.AddRange(digests);
        var pass = 0;
        while (evidence.Sum(item => item.Length) > 36000 && evidence.Count > 1 && pass < 5)
        {
            pass++;
            var groups = PackText(evidence, 24000);
            var compressed = new List<string>();
            for (var index = 0; index < groups.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new AiConsistencyProgress($"压缩全书事实 {pass}", index + 1, groups.Count));
                var summary = await SendAsync(
                    config,
                    [
                        new ChatMessage("system", WithCustomInstructions("你是长篇小说事实档案员。将输入压缩为不超过 5500 个汉字的纯文本事实摘要。必须保留 chapterId、人物状态变化、明确时间、地点移动、物品归属、关系变化和世界规则；删除修辞与重复，不要分析问题，不要返回 Markdown。", customInstructions)),
                        new ChatMessage("user", groups[index]),
                    ],
                    0.05,
                    AiUsageFeature.Consistency,
                    cancellationToken);
                compressed.Add(Truncate(summary.Trim(), 6000));
            }
            if (compressed.Sum(item => item.Length) >= evidence.Sum(item => item.Length))
                compressed = compressed.Select(item => Truncate(item, 5000)).ToList();
            evidence = compressed;
        }

        progress?.Report(new AiConsistencyProgress("交叉核对全书", 1, 1));
        var finalResponse = await SendAsync(
            config,
            [
                new ChatMessage("system", WithCustomInstructions("你是严谨的中文长篇小说连续性总编。只返回 JSON 数组，不要 Markdown。找出跨章节或与资料库冲突的明确问题。每项含 type（character、timeline、location、world、continuity）、severity（info、warning、critical）、title、message、suggestion、chapterId、relatedChapterId、evidence。chapterId 必须使用输入中的原始 id。重点检查人物身份和状态、时间线、空间移动、物品归属、称谓关系、伤病生死和世界规则。排除合理成长、视角差异、未揭晓悬念和纯风格偏好；最多 80 项。", customInstructions)),
                new ChatMessage("user", $"作品：{project.Title}\n故事核心：{project.Premise}\n\n全书事实档案：\n{string.Join("\n\n", evidence)}"),
            ],
            0.1,
            AiUsageFeature.Consistency,
            cancellationToken);
        issues.AddRange(ParseConsistencyIssues(finalResponse, project));
        report.Issues = issues
            .Where(issue => !string.IsNullOrWhiteSpace(issue.Title) || !string.IsNullOrWhiteSpace(issue.Message))
            .GroupBy(issue => (issue.Type, issue.Title, issue.ChapterId, issue.RelatedChapterId, issue.Evidence))
            .Select(group => group.OrderByDescending(issue => issue.Severity).First())
            .OrderByDescending(issue => issue.Severity)
            .ThenBy(issue => issue.Type)
            .Take(100)
            .ToList();
        return report;
    }

    public static IReadOnlyList<ConsistencyTextSegment> CreateConsistencySegments(
        ProjectDocument project,
        int maximumLength = 18000)
    {
        if (maximumLength < 1000) throw new ArgumentOutOfRangeException(nameof(maximumLength));
        var orderedChapters = new List<Chapter>();
        foreach (var volume in project.Volumes)
            orderedChapters.AddRange(project.Chapters.Where(chapter => chapter.VolumeId == volume.Id));
        var included = orderedChapters.Select(chapter => chapter.Id).ToHashSet(StringComparer.Ordinal);
        orderedChapters.AddRange(project.Chapters.Where(chapter => !included.Contains(chapter.Id)));

        var results = new List<ConsistencyTextSegment>();
        var builder = new StringBuilder();
        var chapterIds = new List<string>();
        foreach (var chapter in orderedChapters)
        {
            if (string.IsNullOrWhiteSpace(chapter.Content)) continue;
            var header = $"[chapterId={chapter.Id}; title={chapter.Title}]\n";
            var block = header + chapter.Content.Trim() + "\n";
            if (block.Length <= maximumLength)
            {
                if (builder.Length > 0 && builder.Length + block.Length > maximumLength)
                    FlushConsistencySegment(results, builder, chapterIds);
                builder.Append(block);
                chapterIds.Add(chapter.Id);
                continue;
            }

            FlushConsistencySegment(results, builder, chapterIds);
            var chunkLength = Math.Max(256, maximumLength - header.Length - 36);
            var chunks = CreateReviewSegments(chapter.Content, chunkLength);
            for (var index = 0; index < chunks.Count; index++)
            {
                var text = $"{header}[part={index + 1}/{chunks.Count}]\n{chunks[index].Text}";
                results.Add(new ConsistencyTextSegment(text, [chapter.Id]));
            }
        }
        FlushConsistencySegment(results, builder, chapterIds);
        return results;
    }

    public async Task<IReadOnlyList<OutlineBeat>> GenerateOutlineAsync(
        AiConfig config,
        string premise,
        string genre,
        string constraints,
        CancellationToken cancellationToken = default)
    {
        var customInstructions = config.CustomInstructionsFor(AiUsageFeature.Outline);
        config = config.ForFeature(AiUsageFeature.Outline);
        var content = await SendAsync(
            config,
            [
                new ChatMessage("system", WithCustomInstructions("你是擅长长篇类型小说的故事策划。只返回 JSON 数组，不要 Markdown。生成 8 到 12 个情节点，每项包含 stage（setup、rising、climax、ending 四选一）、title、description。情节点必须有因果推进、人物选择和代价，避免空泛套话。", customInstructions)),
                new ChatMessage("user", $"故事核心：{premise}\n类型与气质：{genre}\n必须保留：{constraints}\n请生成四幕大纲。"),
            ],
            0.7,
            AiUsageFeature.Outline,
            cancellationToken);

        using var json = ParseJson(content);
        var root = json.RootElement.ValueKind == JsonValueKind.Array
            ? json.RootElement
            : json.RootElement.GetProperty("outline");
        var outline = new List<OutlineBeat>();
        foreach (var element in root.EnumerateArray().Take(16))
        {
            var stage = GetString(element, "stage") switch
            {
                "setup" => OutlineStage.Setup,
                "rising" => OutlineStage.Rising,
                "climax" => OutlineStage.Climax,
                "ending" => OutlineStage.Ending,
                _ => (OutlineStage?)null,
            };
            if (stage is null) continue;
            outline.Add(new OutlineBeat(
                Guid.NewGuid().ToString("N"),
                stage.Value,
                Truncate(GetString(element, "title", "未命名情节点"), 50),
                Truncate(GetString(element, "description"), 240)));
        }
        return outline;
    }

    public async Task<IReadOnlyList<InspirationItem>> GenerateInspirationAsync(
        AiConfig config,
        ProjectDocument project,
        Chapter chapter,
        InspirationGenerationRequest request,
        CancellationToken cancellationToken = default)
    {
        return await GenerateInspirationAsync(
            config, project, chapter, request, project.KnowledgeEntries, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<InspirationItem>> GenerateInspirationAsync(
        AiConfig config,
        ProjectDocument project,
        Chapter chapter,
        InspirationGenerationRequest request,
        IReadOnlyList<KnowledgeEntry> knowledgeEntries,
        CancellationToken cancellationToken = default)
    {
        var customInstructions = config.CustomInstructionsFor(AiUsageFeature.Inspiration);
        config = config.ForFeature(AiUsageFeature.Inspiration);
        var context = InspirationContextBuilder.Build(project, chapter, request, knowledgeEntries);
        var prompt = string.IsNullOrWhiteSpace(request.Prompt)
            ? InspirationContextBuilder.DefaultPrompt(request.Mode)
            : request.Prompt.Trim();
        var response = await SendAsync(
            config,
            [
                new ChatMessage("system", WithCustomInstructions("你是中文类型小说的创意策划。只返回 JSON 数组，不要 Markdown，必须正好提供 3 个差异明显的方案。每项包含 title、content、reason、risk。content 用 120 到 320 个汉字说明具体推进步骤、人物选择、冲突和结果；reason 说明为何适合当前作品；risk 指出可能落入的套路或连续性风险。提供创意方向而不是模仿具体作者，不要直接续写大段正文，不要覆盖用户已有设定。", customInstructions)),
                new ChatMessage("user", $"灵感模式：{InspirationContextBuilder.ModeLabel(request.Mode)}\n我的问题：{prompt}\n\n可用作品上下文：\n{context.Text}"),
            ],
            0.9,
            AiUsageFeature.Inspiration,
            cancellationToken);

        return ParseInspirationResponse(response, config, chapter, request, context.KnowledgeEntryIds);
    }

    public static IReadOnlyList<InspirationItem> ParseInspirationResponse(
        string content,
        AiConfig config,
        Chapter chapter,
        InspirationGenerationRequest request,
        IReadOnlyList<string>? knowledgeEntryIds = null)
    {
        using var json = ParseJson(content);
        var root = json.RootElement.ValueKind == JsonValueKind.Array
            ? json.RootElement
            : json.RootElement.TryGetProperty("ideas", out var ideas) ? ideas : default;
        if (root.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("AI 返回的灵感结果缺少方案数组。");

        var generationId = Guid.NewGuid().ToString("N");
        var prompt = string.IsNullOrWhiteSpace(request.Prompt)
            ? InspirationContextBuilder.DefaultPrompt(request.Mode)
            : request.Prompt.Trim();
        var results = new List<InspirationItem>();
        foreach (var element in root.EnumerateArray().Take(3))
        {
            if (element.ValueKind != JsonValueKind.Object) continue;
            var ideaContent = Truncate(GetString(element, "content", GetString(element, "description")), 1200).Trim();
            if (string.IsNullOrWhiteSpace(ideaContent)) continue;
            results.Add(new InspirationItem
            {
                GenerationId = generationId,
                Mode = request.Mode,
                Prompt = Truncate(prompt, 600),
                Title = Truncate(GetString(element, "title", "未命名灵感"), 80).Trim(),
                Content = ideaContent,
                Reason = Truncate(GetString(element, "reason"), 420).Trim(),
                Risk = Truncate(GetString(element, "risk"), 320).Trim(),
                ChapterId = chapter.Id,
                KnowledgeEntryIds = knowledgeEntryIds?.Distinct(StringComparer.Ordinal).ToList() ?? [],
                Provider = config.Provider,
                Model = config.Model,
            });
        }
        return results;
    }

    private async Task<string> SendAsync(
        AiConfig config,
        IReadOnlyList<ChatMessage> messages,
        double temperature,
        AiUsageFeature feature,
        CancellationToken cancellationToken)
    {
        if (!config.IsComplete) throw new InvalidOperationException("请先完整填写 API 地址、密钥和模型名称。");

        using var request = new HttpRequestMessage(HttpMethod.Post, NormalizeChatEndpoint(config.BaseUrl));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
        request.Content = new StringContent(
            JsonSerializer.Serialize(new { model = config.Model, messages, temperature }),
            Encoding.UTF8,
            "application/json");

        using var response = await Client.SendAsync(request, cancellationToken);
        var raw = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorMessage = TryReadError(raw) ?? $"AI 服务请求失败（{(int)response.StatusCode}）。";
            throw new HttpRequestException(errorMessage, null, response.StatusCode);
        }

        using var json = JsonDocument.Parse(raw);
        ReportTokenUsage(config, feature, ParseTokenUsage(json.RootElement));
        if (!json.RootElement.TryGetProperty("choices", out var choices)
            || choices.GetArrayLength() == 0
            || !choices[0].TryGetProperty("message", out var message)
            || !message.TryGetProperty("content", out var contentElement))
            throw new InvalidDataException("AI 服务响应中没有可用内容。");
        return contentElement.GetString() ?? throw new InvalidDataException("AI 服务返回了空内容。");
    }

    private static string WithCustomInstructions(string systemPrompt, string customInstructions) =>
        string.IsNullOrWhiteSpace(customInstructions)
            ? systemPrompt
            : $"{systemPrompt}\n\n用户为本任务设置的附加要求：\n{customInstructions.Trim()}";

    public static AiTokenUsage ParseTokenUsage(string responseJson)
    {
        using var json = JsonDocument.Parse(responseJson);
        return ParseTokenUsage(json.RootElement);
    }

    private static AiTokenUsage ParseTokenUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
            return new AiTokenUsage(false, 0, 0, 0, 0, 0);

        var input = ReadTokenCount(usage, "prompt_tokens");
        if (input == 0) input = ReadTokenCount(usage, "input_tokens");
        var output = ReadTokenCount(usage, "completion_tokens");
        if (output == 0) output = ReadTokenCount(usage, "output_tokens");
        var total = ReadTokenCount(usage, "total_tokens");
        if (total == 0) total = input + output;

        var cached = ReadTokenCount(usage, "prompt_cache_hit_tokens");
        if (cached == 0) cached = ReadNestedTokenCount(usage, "prompt_tokens_details", "cached_tokens");
        if (cached == 0) cached = ReadNestedTokenCount(usage, "input_tokens_details", "cached_tokens");
        var reasoning = ReadNestedTokenCount(usage, "completion_tokens_details", "reasoning_tokens");
        if (reasoning == 0) reasoning = ReadNestedTokenCount(usage, "output_tokens_details", "reasoning_tokens");

        return new AiTokenUsage(true, input, output, total, cached, reasoning);
    }

    private void ReportTokenUsage(AiConfig config, AiUsageFeature feature, AiTokenUsage usage)
    {
        var handlers = TokenUsageReported;
        if (handlers is null) return;
        var args = new AiTokenUsageReportedEventArgs
        {
            Provider = config.Provider,
            Model = config.Model,
            Feature = feature,
            Usage = usage,
            EstimatedCost = AiUsageStatisticsService.EstimateCost(config.Pricing, usage),
        };
        foreach (EventHandler<AiTokenUsageReportedEventArgs> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, args);
            }
            catch
            {
                // Usage bookkeeping must never invalidate a successful AI response.
            }
        }
    }

    private static long ReadNestedTokenCount(JsonElement parent, string objectName, string propertyName) =>
        parent.TryGetProperty(objectName, out var nested) && nested.ValueKind == JsonValueKind.Object
            ? ReadTokenCount(nested, propertyName)
            : 0;

    private static long ReadTokenCount(JsonElement parent, string propertyName) =>
        parent.TryGetProperty(propertyName, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var count)
            ? Math.Max(0, count)
            : 0;

    private static IReadOnlyList<ReviewIssue> ParseReviewIssues(
        string content,
        string fullChapter,
        ReviewTextSegment segment,
        int maximumIssues = 12)
    {
        using var json = ParseJson(content);
        var root = json.RootElement.ValueKind == JsonValueKind.Array
            ? json.RootElement
            : json.RootElement.GetProperty("issues");
        var issues = new List<ReviewIssue>();
        foreach (var element in root.EnumerateArray().Take(maximumIssues))
        {
            var typeText = GetString(element, "type");
            var excerpt = Truncate(GetString(element, "excerpt"), 80);
            var localIndex = string.IsNullOrEmpty(excerpt)
                ? -1
                : segment.Text.IndexOf(excerpt, StringComparison.Ordinal);
            var issue = new ReviewIssue
            {
                Type = typeText switch
                {
                    "typo" => ReviewIssueType.Typo,
                    "punctuation" => ReviewIssueType.Punctuation,
                    _ => ReviewIssueType.Style,
                },
                Title = Truncate(GetString(element, "title", "AI 编辑建议"), 60),
                Message = Truncate(GetString(element, "message"), 260),
                Suggestion = Truncate(GetString(element, "suggestion"), 180),
                Excerpt = excerpt,
                Index = localIndex >= 0
                    ? segment.Offset + localIndex
                    : string.IsNullOrEmpty(excerpt)
                        ? -1
                        : fullChapter.IndexOf(excerpt, segment.Offset, StringComparison.Ordinal),
                Source = "ai",
            };
            ReviewIssuePrecision.Normalize(issue);
            issues.Add(issue);
        }
        return issues;
    }

    private static ConsistencyExtraction ParseConsistencyExtraction(string content, ProjectDocument project)
    {
        using var json = ParseJson(content);
        if (json.RootElement.ValueKind == JsonValueKind.Array)
            return new ConsistencyExtraction(string.Empty, ParseConsistencyIssueArray(json.RootElement, project));
        var digest = Truncate(GetString(json.RootElement, "digest"), 1800);
        var issues = json.RootElement.TryGetProperty("issues", out var issueArray)
            && issueArray.ValueKind == JsonValueKind.Array
                ? ParseConsistencyIssueArray(issueArray, project)
                : [];
        return new ConsistencyExtraction(digest, issues);
    }

    private static IReadOnlyList<ConsistencyIssue> ParseConsistencyIssues(string content, ProjectDocument project)
    {
        using var json = ParseJson(content);
        var root = json.RootElement.ValueKind == JsonValueKind.Array
            ? json.RootElement
            : json.RootElement.TryGetProperty("issues", out var issues) ? issues : default;
        return root.ValueKind == JsonValueKind.Array ? ParseConsistencyIssueArray(root, project) : [];
    }

    private static IReadOnlyList<ConsistencyIssue> ParseConsistencyIssueArray(JsonElement root, ProjectDocument project)
    {
        var chapterIds = project.Chapters.Select(chapter => chapter.Id).ToHashSet(StringComparer.Ordinal);
        var issues = new List<ConsistencyIssue>();
        foreach (var element in root.EnumerateArray().Take(100))
        {
            var chapterId = GetString(element, "chapterId");
            var relatedChapterId = GetString(element, "relatedChapterId");
            issues.Add(new ConsistencyIssue
            {
                Type = GetString(element, "type") switch
                {
                    "character" => ConsistencyIssueType.Character,
                    "timeline" => ConsistencyIssueType.Timeline,
                    "location" => ConsistencyIssueType.Location,
                    "world" => ConsistencyIssueType.WorldRule,
                    _ => ConsistencyIssueType.Continuity,
                },
                Severity = GetString(element, "severity") switch
                {
                    "critical" => ConsistencySeverity.Critical,
                    "info" => ConsistencySeverity.Info,
                    _ => ConsistencySeverity.Warning,
                },
                Title = Truncate(GetString(element, "title", "连续性提示"), 80),
                Message = Truncate(GetString(element, "message", GetString(element, "description")), 420),
                Suggestion = Truncate(GetString(element, "suggestion"), 280),
                ChapterId = chapterIds.Contains(chapterId) ? chapterId : string.Empty,
                RelatedChapterId = chapterIds.Contains(relatedChapterId) ? relatedChapterId : string.Empty,
                Evidence = Truncate(GetString(element, "evidence"), 180),
            });
        }
        return issues;
    }

    private static string BuildKnowledgeContext(IReadOnlyList<KnowledgeEntry> knowledgeEntries)
    {
        if (knowledgeEntries.Count == 0) return "（尚未建立结构化资料，请仅依据正文判断。）";
        var builder = new StringBuilder();
        foreach (var entry in knowledgeEntries)
        {
            builder.Append('[').Append(entry.Type).Append("] ").Append(entry.Name);
            if (entry.Aliases.Count > 0) builder.Append("；别名：").Append(string.Join('、', entry.Aliases));
            if (entry.Tags.Count > 0) builder.Append("；标签：").Append(string.Join('、', entry.Tags));
            if (!string.IsNullOrWhiteSpace(entry.Summary)) builder.Append("；").Append(entry.Summary);
            foreach (var field in entry.CustomFields.Take(8))
                builder.Append("；").Append(field.Name).Append('：').Append(field.Value);
            if (!string.IsNullOrWhiteSpace(entry.Notes)) builder.Append("；").Append(Truncate(entry.Notes, 480));
            builder.AppendLine();
            if (builder.Length >= 12000) break;
        }
        return Truncate(builder.ToString(), 12000);
    }

    private static List<string> PackText(IReadOnlyList<string> values, int maximumLength)
    {
        var groups = new List<string>();
        var builder = new StringBuilder();
        foreach (var value in values)
        {
            if (builder.Length > 0 && builder.Length + value.Length + 2 > maximumLength)
            {
                groups.Add(builder.ToString());
                builder.Clear();
            }
            if (value.Length > maximumLength)
            {
                for (var offset = 0; offset < value.Length; offset += maximumLength)
                    groups.Add(value.Substring(offset, Math.Min(maximumLength, value.Length - offset)));
            }
            else
            {
                builder.AppendLine(value).AppendLine();
            }
        }
        if (builder.Length > 0) groups.Add(builder.ToString());
        return groups;
    }

    private static void FlushConsistencySegment(
        ICollection<ConsistencyTextSegment> results,
        StringBuilder builder,
        List<string> chapterIds)
    {
        if (builder.Length == 0) return;
        results.Add(new ConsistencyTextSegment(builder.ToString(), chapterIds.Distinct(StringComparer.Ordinal).ToList()));
        builder.Clear();
        chapterIds.Clear();
    }

    private static UriBuilder CreateEndpointBuilder(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new ArgumentException("API 地址仅支持 HTTP 或 HTTPS。", nameof(baseUrl));
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new ArgumentException("API 地址不能包含用户名或密码。", nameof(baseUrl));
        return new UriBuilder(uri);
    }

    private static JsonDocument ParseJson(string content)
    {
        var normalized = content.Trim();
        if (normalized.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewLine = normalized.IndexOf('\n');
            normalized = firstNewLine >= 0 ? normalized[(firstNewLine + 1)..] : normalized[3..];
            if (normalized.EndsWith("```", StringComparison.Ordinal)) normalized = normalized[..^3];
        }

        try
        {
            return JsonDocument.Parse(normalized.Trim());
        }
        catch (JsonException)
        {
            var arrayStart = normalized.IndexOf('[');
            var arrayEnd = normalized.LastIndexOf(']');
            if (arrayStart >= 0 && arrayEnd > arrayStart)
                return JsonDocument.Parse(normalized[arrayStart..(arrayEnd + 1)]);
            var objectStart = normalized.IndexOf('{');
            var objectEnd = normalized.LastIndexOf('}');
            if (objectStart >= 0 && objectEnd > objectStart)
                return JsonDocument.Parse(normalized[objectStart..(objectEnd + 1)]);
            throw new InvalidDataException("AI 返回的内容不是有效 JSON。");
        }
    }

    private static string? TryReadError(string raw)
    {
        try
        {
            using var json = JsonDocument.Parse(raw);
            return json.RootElement.GetProperty("error").GetProperty("message").GetString();
        }
        catch
        {
            return null;
        }
    }

    private static string GetString(JsonElement element, string propertyName, string fallback = "") =>
        element.TryGetProperty(propertyName, out var property) ? property.GetString() ?? fallback : fallback;

    private static string Truncate(string value, int length) => value[..Math.Min(value.Length, length)];

    private sealed record ChatMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);

    private sealed record ConsistencyExtraction(
        string Digest,
        IReadOnlyList<ConsistencyIssue> Issues);
}

public sealed record AiReviewProgress(
    int CurrentSegment,
    int TotalSegments,
    string Stage = "AI 审校",
    int StageCurrent = 0,
    int StageTotal = 0);

public sealed record ReviewTextSegment(int Offset, string Text);

public sealed record AiReviewSegmentResult(
    int CompletedSegments,
    int TotalSegments,
    ReviewTextSegment Segment,
    IReadOnlyList<ReviewIssue> Issues,
    string Stage = "AI 审校",
    int StageCompleted = 0,
    int StageTotal = 0);

public sealed record AiConsistencyProgress(string Stage, int Current, int Total);

public sealed record ConsistencyTextSegment(string Text, IReadOnlyList<string> ChapterIds);
