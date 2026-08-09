using System.Text;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class InspirationContextBuilder
{
    private const int CurrentChapterLimit = 7000;
    private const int PreviousChapterLimit = 3200;
    private const int OutlineLimit = 4200;
    private const int KnowledgeLimit = 6000;

    public static InspirationContext Build(
        ProjectDocument project,
        Chapter chapter,
        InspirationGenerationRequest request,
        IReadOnlyList<KnowledgeEntry>? knowledgeEntries = null)
    {
        var builder = new StringBuilder();
        AppendSection(builder, "作品核心", ClipStart(project.Premise, 1600));
        AppendSection(builder, "当前章节", chapter.Title);
        AppendSection(builder, "章节意图", ClipStart(chapter.Note, 1400));
        var detailedOutline = string.Join('\n', new[]
        {
            ("章节作用", chapter.DetailedOutline.Purpose),
            ("本章概述", chapter.DetailedOutline.Summary),
            ("视角人物", chapter.DetailedOutline.PovCharacter),
            ("故事时间", chapter.DetailedOutline.StoryTime),
            ("开场与切入", chapter.DetailedOutline.Opening),
            ("冲突推进", chapter.DetailedOutline.Development),
            ("关键转折", chapter.DetailedOutline.TurningPoint),
            ("章末结果与钩子", chapter.DetailedOutline.EndingHook),
        }.Where(entry => !string.IsNullOrWhiteSpace(entry.Item2)).Select(entry => $"{entry.Item1}：{entry.Item2}"));
        AppendSection(builder, "当前章节细纲", ClipStart(detailedOutline, 2400));
        AppendSection(builder, "当前章节末尾", ClipEnd(chapter.Content, CurrentChapterLimit));

        if (request.IncludePreviousChapter)
        {
            var orderedChapters = project.Volumes
                .SelectMany(volume => project.Chapters.Where(item => item.VolumeId == volume.Id))
                .Concat(project.Chapters.Where(item => project.Volumes.All(volume => volume.Id != item.VolumeId)))
                .DistinctBy(item => item.Id)
                .ToList();
            var chapterIndex = orderedChapters.FindIndex(item => item.Id == chapter.Id);
            if (chapterIndex > 0)
            {
                var previous = orderedChapters[chapterIndex - 1];
                AppendSection(builder, $"前一章《{previous.Title}》末尾", ClipEnd(previous.Content, PreviousChapterLimit));
            }
        }

        if (request.IncludeOutline)
        {
            if (project.Outline.Count > 0)
            {
                var outline = string.Join('\n', project.Outline.Select(item =>
                    $"[{item.Stage}] {item.Title}：{item.Description}"));
                AppendSection(builder, "总大纲", ClipStart(outline, OutlineLimit));
            }

            var foreshadowing = project.CreativePlan.Foreshadowing
                .Where(item => item.SetupChapterId == chapter.Id || item.PayoffChapterId == chapter.Id)
                .Select(item => string.Join("；", new[]
                {
                    item.Title,
                    string.IsNullOrWhiteSpace(item.Purpose) ? null : $"目的 {item.Purpose}",
                    string.IsNullOrWhiteSpace(item.Setup) ? null : $"埋设 {item.Setup}",
                    string.IsNullOrWhiteSpace(item.ReaderClue) ? null : $"读者线索 {item.ReaderClue}",
                    string.IsNullOrWhiteSpace(item.Payoff) ? null : $"回收 {item.Payoff}",
                    string.IsNullOrWhiteSpace(item.Notes) ? null : $"备注 {item.Notes}",
                }.Where(value => value is not null)))
                .ToList();
            if (foreshadowing.Count > 0)
                AppendSection(builder, "本章相关伏笔", ClipStart(string.Join('\n', foreshadowing), 1800));
        }

        var knowledgeIds = new List<string>();
        var availableKnowledge = knowledgeEntries ?? project.KnowledgeEntries;
        if (request.IncludeKnowledge && availableKnowledge.Count > 0)
        {
            var knowledge = new StringBuilder();
            foreach (var entry in availableKnowledge)
            {
                var line = $"[{entry.Type}] {entry.Name}：{entry.Summary} {entry.Notes}".Trim();
                if (knowledge.Length + line.Length + 1 > KnowledgeLimit) break;
                knowledge.AppendLine(line);
                knowledgeIds.Add(entry.Id);
            }
            AppendSection(builder, "人物与世界资料", knowledge.ToString().Trim());
        }

        return new InspirationContext(builder.ToString().Trim(), knowledgeIds);
    }

    public static string DefaultPrompt(InspirationMode mode) => mode switch
    {
        InspirationMode.Scene => "细化当前场景，让动作、感官和潜台词更有层次。",
        InspirationMode.Character => "推演人物此刻最符合动机的反应与选择。",
        InspirationMode.Conflict => "设计能够逐级升级、并产生后续代价的冲突。",
        InspirationMode.Rescue => "结合当前章节意图，给出摆脱卡文并继续推进的方案。",
        InspirationMode.Custom => "根据我的问题提供三个不同方向。",
        _ => "为当前章节设计三个有因果关系的后续情节方向。",
    };

    public static string ModeLabel(InspirationMode mode) => mode switch
    {
        InspirationMode.Scene => "场景细化",
        InspirationMode.Character => "人物反应",
        InspirationMode.Conflict => "冲突升级",
        InspirationMode.Rescue => "卡文急救",
        InspirationMode.Custom => "自定义提问",
        _ => "情节推进",
    };

    private static void AppendSection(StringBuilder builder, string title, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        if (builder.Length > 0) builder.AppendLine().AppendLine();
        builder.Append('【').Append(title).AppendLine("】").Append(value.Trim());
    }

    private static string ClipStart(string value, int maximumLength) =>
        string.IsNullOrEmpty(value) ? string.Empty : value[..Math.Min(value.Length, maximumLength)];

    private static string ClipEnd(string value, int maximumLength) =>
        string.IsNullOrEmpty(value) ? string.Empty : value[^Math.Min(value.Length, maximumLength)..];
}

public sealed record InspirationGenerationRequest(
    InspirationMode Mode,
    string Prompt,
    bool IncludePreviousChapter,
    bool IncludeOutline,
    bool IncludeKnowledge);

public sealed record InspirationContext(string Text, IReadOnlyList<string> KnowledgeEntryIds);
