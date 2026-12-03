namespace Inkstone.Core.Models;

/// <summary>
/// The kind of text work stored in a project. The project container stays shared
/// so each type can reuse saving, search, revisions and backups while exposing
/// its own vocabulary and writing aids.
/// </summary>
public enum WorkType
{
    Novel,
    Screenplay,
    StagePlay,
    ShortStory,
    Essay,
}

public sealed record WorkTypeDescriptor(
    WorkType Type,
    string Label,
    string Description,
    string UnitLabel,
    string UnitLabelPlural,
    string ContainerLabel,
    string DefaultContainerTitle,
    string DefaultUnitTitle,
    string HomeDescriptionLabel,
    string HomeRecentLabel,
    string PremiseLabel);

public static class WorkTypeCatalog
{
    public static IReadOnlyList<WorkTypeDescriptor> All { get; } =
    [
        Get(WorkType.Novel),
        Get(WorkType.Screenplay),
        Get(WorkType.StagePlay),
        Get(WorkType.ShortStory),
        Get(WorkType.Essay),
    ];

    public static WorkTypeDescriptor Get(WorkType type) => type switch
    {
        WorkType.Screenplay => new(
            WorkType.Screenplay,
            "影视 / 短剧剧本",
            "按场次组织的影视、短剧和分集文本。",
            "场",
            "场次",
            "幕",
            "第一幕",
            "场 1",
            "作品简介",
            "最近场次",
            "故事梗概 / Logline"),
        WorkType.StagePlay => new(
            WorkType.StagePlay,
            "舞台剧 / 广播剧",
            "按幕和场组织的舞台、广播及有声文本。",
            "场",
            "场次",
            "幕",
            "第一幕",
            "场 1",
            "作品简介",
            "最近场次",
            "戏剧梗概"),
        WorkType.ShortStory => new(
            WorkType.ShortStory,
            "短篇小说",
            "适合短篇、微型小说和单篇叙事作品。",
            "篇章",
            "篇章",
            "部分",
            "正文",
            "第一篇",
            "作品简介",
            "最近篇章",
            "故事核心"),
        WorkType.Essay => new(
            WorkType.Essay,
            "非虚构 / 文章",
            "适合随笔、评论、研究和其他非虚构文本。",
            "文章",
            "文章",
            "文集",
            "正文",
            "第一篇文章",
            "作品简介",
            "最近文章",
            "主题 / 核心观点"),
        _ => new(
            WorkType.Novel,
            "小说",
            "按分卷和章节组织的长篇或连载小说。",
            "章",
            "章节",
            "卷",
            "第一卷",
            "第一章",
            "小说简介",
            "最近章节",
            "故事核心"),
    };

    public static bool IsScriptLike(WorkType type) => type is WorkType.Screenplay or WorkType.StagePlay;

    public static string UnitCountLabel(WorkType type) => type switch
    {
        WorkType.Screenplay or WorkType.StagePlay => "场",
        WorkType.ShortStory or WorkType.Essay => "篇",
        _ => "章",
    };

    public static string FormatUnitHeading(WorkType type, int number, string? title)
    {
        var cleanTitle = string.IsNullOrWhiteSpace(title) ? string.Empty : title.Trim();
        return type switch
        {
            WorkType.Screenplay or WorkType.StagePlay =>
                cleanTitle.StartsWith("场 ", StringComparison.Ordinal)
                    ? cleanTitle
                    : string.IsNullOrWhiteSpace(cleanTitle) ? $"场 {number}" : $"场 {number} · {cleanTitle}",
            WorkType.ShortStory => string.IsNullOrWhiteSpace(cleanTitle) || cleanTitle.EndsWith("篇", StringComparison.Ordinal) && cleanTitle.StartsWith("第", StringComparison.Ordinal)
                ? string.IsNullOrWhiteSpace(cleanTitle) ? $"第{number}篇" : cleanTitle
                : $"篇 {number} · {cleanTitle}",
            WorkType.Essay => string.IsNullOrWhiteSpace(cleanTitle)
                || cleanTitle.StartsWith("文章 ", StringComparison.Ordinal)
                || cleanTitle.StartsWith("第", StringComparison.Ordinal) && cleanTitle.EndsWith("文章", StringComparison.Ordinal)
                ? string.IsNullOrWhiteSpace(cleanTitle) ? $"文章 {number}" : cleanTitle
                : $"文章 {number} · {cleanTitle}",
            _ => string.IsNullOrWhiteSpace(cleanTitle) || cleanTitle.StartsWith("第", StringComparison.Ordinal) && cleanTitle.Contains("章", StringComparison.Ordinal)
                ? string.IsNullOrWhiteSpace(cleanTitle) ? $"第{number}章" : cleanTitle
                : $"第{number}章 {cleanTitle}",
        };
    }

    public static string NewUnitTitle(WorkType type, int number) => type switch
    {
        WorkType.Screenplay or WorkType.StagePlay => $"场 {number}",
        WorkType.ShortStory => $"第{number}篇",
        WorkType.Essay => $"文章 {number}",
        _ => $"第{number}章",
    };

    public static string WholeWorkLabel(WorkType type) => type switch
    {
        WorkType.Screenplay => "整部剧本",
        WorkType.StagePlay => "整部戏剧",
        WorkType.ShortStory => "整篇作品",
        WorkType.Essay => "整篇文章",
        _ => "整本小说",
    };

    public static string ContainerSelectionLabel(WorkType type) => type switch
    {
        WorkType.Screenplay or WorkType.StagePlay => "选择幕",
        WorkType.ShortStory => "选择部分",
        WorkType.Essay => "选择文集",
        _ => "选择分卷",
    };

    public static string UnitSelectionLabel(WorkType type) => type switch
    {
        WorkType.Screenplay or WorkType.StagePlay => "选择场次",
        WorkType.ShortStory => "选择篇章",
        WorkType.Essay => "选择文章",
        _ => "选择章节",
    };

    public static string UnitOutlineLabel(WorkType type) => IsScriptLike(type) ? "场次细纲" : "章节细纲";

    public static string UnitIntentLabel(WorkType type) => IsScriptLike(type) ? "场次意图" : "章节意图";
}
