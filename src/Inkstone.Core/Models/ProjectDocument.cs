namespace Inkstone.Core.Models;

public static class DocumentSchema
{
    public const int CurrentVersion = 17;
}

public sealed class LibraryDocument
{
    public int SchemaVersion { get; set; } = DocumentSchema.CurrentVersion;
    public string ActiveProjectId { get; set; } = string.Empty;
    public string ActiveSeriesId { get; set; } = string.Empty;
    public List<ProjectDocument> Projects { get; set; } = [];
    public List<SeriesDocument> Series { get; set; } = [];
    public WritingStatistics WritingStatistics { get; set; } = new();
    public AiUsageStatistics AiUsageStatistics { get; set; } = new();
    public List<AiTaskRecord> AiTasks { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    public ProjectDocument ActiveProject =>
        Projects.FirstOrDefault(project => project.Id == ActiveProjectId)
        ?? Projects.First();

    public static LibraryDocument FromProject(ProjectDocument project) => new()
    {
        ActiveProjectId = project.Id,
        Projects = [project],
    };

    public static LibraryDocument CreateSample() => FromProject(ProjectDocument.CreateSample());
}

public sealed class WritingStatistics
{
    public int DailyGoal { get; set; } = 2000;
    public List<WritingDayRecord> Days { get; set; } = [];
    public List<WritingSprintRecord> Sprints { get; set; } = [];
}

public sealed class WritingDayRecord
{
    public DateOnly Date { get; set; }
    public int WordsWritten { get; set; }
    public Dictionary<string, int> PeakWordCounts { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class WritingSprintRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProjectId { get; set; } = string.Empty;
    public string ChapterId { get; set; } = string.Empty;
    public int TargetMinutes { get; set; } = 25;
    public int TargetWords { get; set; } = 500;
    public int WordsWritten { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? EndedAt { get; set; }
    public WritingSprintStatus Status { get; set; } = WritingSprintStatus.Running;
}

public enum WritingSprintStatus
{
    Running,
    Completed,
    Cancelled,
    Interrupted,
}

public sealed class AiUsageStatistics
{
    public List<AiUsageDayRecord> Days { get; set; } = [];
}

public sealed class AiUsageDayRecord
{
    public DateOnly Date { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long TotalTokens { get; set; }
    public long CachedInputTokens { get; set; }
    public long ReasoningTokens { get; set; }
    public int RequestCount { get; set; }
    public int UnreportedRequestCount { get; set; }
    public List<AiUsageBreakdownRecord> Breakdowns { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class AiUsageBreakdownRecord
{
    public string Provider { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public AiUsageFeature Feature { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long TotalTokens { get; set; }
    public long CachedInputTokens { get; set; }
    public long ReasoningTokens { get; set; }
    public int RequestCount { get; set; }
    public int UnreportedRequestCount { get; set; }
    public int PricedRequestCount { get; set; }
    public string BillingCurrency { get; set; } = string.Empty;
    public decimal EstimatedCost { get; set; }
    public DateTimeOffset LastUsedAt { get; set; } = DateTimeOffset.Now;
}

public enum AiUsageFeature
{
    ConnectionTest,
    Review,
    Consistency,
    Outline,
    Inspiration,
}

public sealed record AiTokenUsage(
    bool IsReported,
    long InputTokens,
    long OutputTokens,
    long TotalTokens,
    long CachedInputTokens,
    long ReasoningTokens);

public sealed record AiCostEstimate(decimal Amount, string Currency);

public sealed class AiTokenUsageReportedEventArgs : EventArgs
{
    public required string Provider { get; init; }
    public required string Model { get; init; }
    public required AiUsageFeature Feature { get; init; }
    public required AiTokenUsage Usage { get; init; }
    public AiCostEstimate? EstimatedCost { get; init; }
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.Now;
}

public sealed class ProjectDocument
{
    public int SchemaVersion { get; set; } = DocumentSchema.CurrentVersion;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SeriesId { get; set; } = string.Empty;
    public WorkType WorkType { get; set; } = WorkType.Novel;
    public string Title { get; set; } = "未命名作品";
    public string Premise { get; set; } = string.Empty;
    public NovelProfile Profile { get; set; } = new();
    public string ActiveVolumeId { get; set; } = string.Empty;
    public string ActiveChapterId { get; set; } = string.Empty;
    public List<Volume> Volumes { get; set; } = [];
    public List<Chapter> Chapters { get; set; } = [];
    public List<DeletedChapter> DeletedChapters { get; set; } = [];
    public List<OutlineBeat> Outline { get; set; } = [];
    public Dictionary<string, List<ReviewIssue>> ReviewByChapter { get; set; } = [];
    public List<KnowledgeEntry> KnowledgeEntries { get; set; } = [];
    public List<InspirationItem> Inspirations { get; set; } = [];
    public ProofreadingSettings ProofreadingSettings { get; set; } = new();
    public CreativePlan CreativePlan { get; set; } = new();
    public ConsistencyReport? LastConsistencyReport { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    public Chapter ActiveChapter =>
        Chapters.FirstOrDefault(chapter => chapter.Id == ActiveChapterId)
        ?? Chapters.First();

    public Volume ActiveVolume =>
        Volumes.FirstOrDefault(volume => volume.Id == ActiveVolumeId)
        ?? Volumes.First();

    public static ProjectDocument CreateBlank(string title, string premise = "", WorkType workType = WorkType.Novel)
    {
        var descriptor = WorkTypeCatalog.Get(workType);
        var firstVolume = new Volume { Title = descriptor.DefaultContainerTitle };
        var firstChapter = new Chapter
        {
            Title = descriptor.DefaultUnitTitle,
            VolumeId = firstVolume.Id,
            Content = workType == WorkType.Screenplay ? "INT. 【地点】 - DAY\r\n\r\n" : string.Empty,
        };
        return new ProjectDocument
        {
            WorkType = workType,
            Title = string.IsNullOrWhiteSpace(title) ? "未命名作品" : title.Trim(),
            Premise = premise.Trim(),
            Profile = new NovelProfile(),
            ActiveVolumeId = firstVolume.Id,
            ActiveChapterId = firstChapter.Id,
            Volumes = [firstVolume],
            Chapters = [firstChapter],
        };
    }

    public static ProjectDocument CreateSample()
    {
        var firstVolume = new Volume { Id = "volume-1", Title = "第一卷" };
        var firstChapter = new Chapter
        {
            Id = "chapter-1",
            VolumeId = firstVolume.Id,
            Title = "潮汐留下的信",
            Status = ChapterStatus.Revising,
            Note = "建立雾港的压迫感，让来信自然出现；结尾留下日期疑点。",
            DetailedOutline = new ChapterOutline
            {
                Purpose = "建立雾港氛围，抛出母亲来信与明日邮戳两层悬念。",
                Summary = "林砚在修复铺收到失踪母亲寄来的信，并发现邮戳日期来自明天。",
                PovCharacter = "林砚",
                StoryTime = "第一天凌晨四点",
                Opening = "浓雾吞没灯塔，修复铺门外传来纸张摩擦声。",
                Development = "无人投递的信滑入门缝，字迹与称呼都属于失踪七年的母亲。",
                TurningPoint = "林砚检查纸张与墨迹，确认这不是旧信。",
                EndingHook = "邮戳地点是废弃邮局，日期却是明天。",
                Status = PlanningItemStatus.Completed,
            },
            Content = "凌晨四点，雾从防波堤外漫进来，先吞掉灯塔，再贴上修复铺的玻璃。\r\n\r\n"
                + "林砚听见门缝里有纸张摩擦的声音。他放下镊子，指尖还沾着旧照片上洗不掉的银盐。一只没有邮差的手把信推进来，动作很慢，像是门外的人知道他醒着。\r\n\r\n"
                + "信封已经被潮气浸软，正面只写了两个字：阿砚。\r\n\r\n"
                + "那是母亲对他的称呼。七年前，载着她的渡船在白礁附近失去信号，搜救队只带回一只空救生圈。\r\n\r\n"
                + "林砚没有立刻拆信。他先看邮戳。红色的圆环印得很清楚，地点是早已停用的旧港邮局，日期却是明天。",
        };

        return new ProjectDocument
        {
            Title = "雾港来信",
            Premise = "在常年被浓雾笼罩的海港，修复旧物的年轻人收到一封来自失踪母亲的信，而邮戳日期是明天。",
            Profile = new NovelProfile
            {
                Author = "砚台示例",
                Genre = "悬疑",
                SerializationStatus = "连载中",
                Synopsis = "雾港的每一场大雾都会带来一封写自未来的信。修复师林砚循着母亲留下的字迹重返废弃邮局，却发现每封预言都要求收信人付出同等代价。",
                Tags = ["悬疑", "海港", "时空谜题"],
                TargetWordCount = 120000,
            },
            ActiveVolumeId = firstVolume.Id,
            ActiveChapterId = firstChapter.Id,
            Volumes = [firstVolume],
            Chapters =
            [
                firstChapter,
                new Chapter
                {
                    Id = "chapter-2",
                    VolumeId = firstVolume.Id,
                    Title = "停摆的邮局",
                    Status = ChapterStatus.Draft,
                    Note = "让林砚主动调查，引出守夜人周逊。",
                    DetailedOutline = new ChapterOutline
                    {
                        Purpose = "让主角从被动收信转为主动调查。",
                        Summary = "林砚进入停用的旧港邮局，寻找信中钥匙对应的储物柜。",
                        PovCharacter = "林砚",
                        StoryTime = "第一天清晨",
                        Opening = "邮局所有时钟都停在六点十七分。",
                        Status = PlanningItemStatus.InProgress,
                    },
                    Content = "旧港邮局的钟停在六点十七分。\r\n\r\n林砚推开生锈的铁门时，柜台后的收音机突然响了。",
                },
                new Chapter { Id = "chapter-3", VolumeId = firstVolume.Id, Title = "雾中的守夜人", Status = ChapterStatus.Draft },
            ],
            Outline =
            [
                new OutlineBeat("outline-1", OutlineStage.Setup, "收到明日来信", "林砚收到失踪母亲寄来的信，邮戳日期来自明天。") { ChapterId = firstChapter.Id, Status = OutlineBeatStatus.Done },
                new OutlineBeat("outline-2", OutlineStage.Setup, "重返旧港邮局", "信中藏着旧邮局储物柜的钥匙，他决定追查来源。") { ChapterId = "chapter-2", Status = OutlineBeatStatus.Writing },
                new OutlineBeat("outline-3", OutlineStage.Rising, "潮汐档案", "档案显示每次大雾前，都有人收到来自未来的信。"),
                new OutlineBeat("outline-4", OutlineStage.Rising, "守夜人的交易", "周逊提出带他穿过雾墙，条件是烧掉母亲最后一封信。"),
                new OutlineBeat("outline-5", OutlineStage.Climax, "第七码头", "林砚发现母亲一直被困在雾中的同一天，他只能救一人离开。"),
                new OutlineBeat("outline-6", OutlineStage.Ending, "寄出第一封信", "雾散后，林砚接管邮局，把警告寄给七年前的自己。"),
            ],
            CreativePlan = new CreativePlan
            {
                Foreshadowing =
                [
                    new ForeshadowingItem
                    {
                        Title = "停在六点十七分的钟",
                        Purpose = "把渡船失踪时间藏进重复出现的环境异常。",
                        Setup = "旧港邮局与修复铺的时钟都会短暂停在六点十七分。",
                        ReaderClue = "不同地点的钟同时停摆，但人物最初把它归因于受潮。",
                        Payoff = "六点十七分正是渡船最后一次呼叫时间，也是雾墙开启的时间坐标。",
                        SetupChapterId = "chapter-2",
                        PayoffChapterId = "chapter-3",
                        Status = PlanningItemStatus.InProgress,
                    },
                ],
            },
        };
    }
}

public sealed class NovelProfile
{
    public const int MaxCoverDataLength = 8 * 1024 * 1024;
    public const int MaxTargetWordCount = 20_000_000;

    public string Author { get; set; } = string.Empty;
    public string Genre { get; set; } = string.Empty;
    public string SerializationStatus { get; set; } = "连载中";
    public string Synopsis { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];
    public int TargetWordCount { get; set; }
    public DateOnly? Deadline { get; set; }
    public string CoverImageData { get; set; } = string.Empty;
    public string CoverImageMimeType { get; set; } = string.Empty;

    public NovelProfile Copy() => new()
    {
        Author = Author,
        Genre = Genre,
        SerializationStatus = SerializationStatus,
        Synopsis = Synopsis,
        Tags = Tags.ToList(),
        TargetWordCount = TargetWordCount,
        Deadline = Deadline,
        CoverImageData = CoverImageData,
        CoverImageMimeType = CoverImageMimeType,
    };
}

public sealed class Volume
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "未命名分卷";
}

public sealed class Chapter
{
    public const int MaxTitleImageDataLength = 8 * 1024 * 1024;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string VolumeId { get; set; } = string.Empty;
    public string Title { get; set; } = "未命名章节";
    public string Content { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public ChapterStatus Status { get; set; } = ChapterStatus.Draft;
    public string TitleImageData { get; set; } = string.Empty;
    public string TitleImageMimeType { get; set; } = string.Empty;
    public ChapterOutline DetailedOutline { get; set; } = new();
    public List<Scene> Scenes { get; set; } = [];
    public List<ChapterAnnotation> Annotations { get; set; } = [];
    public List<RevisionTask> RevisionTasks { get; set; } = [];
    public List<ChapterSnapshot> Snapshots { get; set; } = [];
}

public sealed class ChapterOutline
{
    public string Purpose { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string PovCharacter { get; set; } = string.Empty;
    public string StoryTime { get; set; } = string.Empty;
    public string Opening { get; set; } = string.Empty;
    public string Development { get; set; } = string.Empty;
    public string TurningPoint { get; set; } = string.Empty;
    public string EndingHook { get; set; } = string.Empty;
    public PlanningItemStatus Status { get; set; } = PlanningItemStatus.Planned;
}

public sealed class ChapterAnnotation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public int Start { get; set; }
    public int Length { get; set; }
    public string Quote { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string Color { get; set; } = "Teal";
    public AnnotationStatus Status { get; set; } = AnnotationStatus.Open;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public enum AnnotationStatus
{
    Open,
    NeedsReview,
    Resolved,
}

public sealed class RevisionTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string AnnotationId { get; set; } = string.Empty;
    public int Start { get; set; } = -1;
    public int Length { get; set; }
    public RevisionTaskStatus Status { get; set; } = RevisionTaskStatus.Todo;
    public RevisionTaskPriority Priority { get; set; } = RevisionTaskPriority.Normal;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public enum RevisionTaskStatus
{
    Todo,
    InProgress,
    Done,
    Dismissed,
}

public enum RevisionTaskPriority
{
    Low,
    Normal,
    High,
}

public sealed class ChapterSnapshot
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public int WordCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class Scene
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "未命名场景";
    public string PovCharacter { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public string StoryTime { get; set; } = string.Empty;
    public string Goal { get; set; } = string.Empty;
    public string Conflict { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public SceneStatus Status { get; set; } = SceneStatus.Planned;
}

public enum SceneStatus
{
    Planned,
    Draft,
    Revising,
    Done,
}

public sealed class DeletedChapter
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public Chapter Chapter { get; set; } = new();
    public List<ReviewIssue> ReviewIssues { get; set; } = [];
    public int OriginalIndex { get; set; }
    public DateTimeOffset DeletedAt { get; set; } = DateTimeOffset.Now;
}

public enum ChapterStatus
{
    Draft,
    Revising,
    Done,
}

public sealed class OutlineBeat
{
    public OutlineBeat() { }

    public OutlineBeat(string id, OutlineStage stage, string title, string description)
    {
        Id = id;
        Stage = stage;
        Title = title;
        Description = description;
    }

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public OutlineStage Stage { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ChapterId { get; set; } = string.Empty;
    public OutlineBeatStatus Status { get; set; } = OutlineBeatStatus.Planned;
}

public enum OutlineStage
{
    Setup,
    Rising,
    Climax,
    Ending,
}

public enum OutlineBeatStatus
{
    Planned,
    Writing,
    Done,
}

public sealed class KnowledgeEntry
{
    public const int MaxAvatarDataLength = 4_000_000;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public KnowledgeEntryType Type { get; set; } = KnowledgeEntryType.Character;
    public string Name { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public List<string> Aliases { get; set; } = [];
    public List<string> Tags { get; set; } = [];
    public List<KnowledgeCustomField> CustomFields { get; set; } = [];
    public string AvatarImageData { get; set; } = string.Empty;
    public string AvatarImageMimeType { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public List<string> RelatedChapterIds { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public enum KnowledgeEntryType
{
    Character,
    Location,
    Faction,
    WorldRule,
}

public sealed class KnowledgeCustomField
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class SeriesDocument
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "未命名系列";
    public string Description { get; set; } = string.Empty;
    public List<string> ProjectIds { get; set; } = [];
    public List<KnowledgeEntry> KnowledgeEntries { get; set; } = [];
    public List<KnowledgeRelationship> Relationships { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class KnowledgeRelationship
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SourceEntryId { get; set; } = string.Empty;
    public string TargetEntryId { get; set; } = string.Empty;
    public KnowledgeRelationshipType Type { get; set; } = KnowledgeRelationshipType.Other;
    public string Label { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public enum KnowledgeRelationshipType
{
    Parent,
    Spouse,
    Sibling,
    Ally,
    Rival,
    Mentor,
    Member,
    Other,
}

public sealed class InspirationItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GenerationId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public InspirationMode Mode { get; set; }
    public string Prompt { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string Risk { get; set; } = string.Empty;
    public string ChapterId { get; set; } = string.Empty;
    public string OutlineItemId { get; set; } = string.Empty;
    public List<string> KnowledgeEntryIds { get; set; } = [];
    public string Provider { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public bool IsFavorite { get; set; }
    public InspirationStatus Status { get; set; } = InspirationStatus.Draft;
}

public enum InspirationMode
{
    Plot,
    Scene,
    Character,
    Conflict,
    Rescue,
    Custom,
}

public enum InspirationStatus
{
    Draft,
    Saved,
    Applied,
    Archived,
}

public sealed class ConsistencyReport
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SourceFingerprint { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public string Model { get; set; } = string.Empty;
    public List<ConsistencyIssue> Issues { get; set; } = [];
}

public sealed class ConsistencyIssue
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ConsistencyIssueType Type { get; set; }
    public ConsistencySeverity Severity { get; set; } = ConsistencySeverity.Warning;
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string Suggestion { get; set; } = string.Empty;
    public string ChapterId { get; set; } = string.Empty;
    public string RelatedChapterId { get; set; } = string.Empty;
    public string Evidence { get; set; } = string.Empty;
}

public enum ConsistencyIssueType
{
    Character,
    Timeline,
    Location,
    WorldRule,
    Continuity,
}

public enum ConsistencySeverity
{
    Info,
    Warning,
    Critical,
}

public sealed class ReviewIssue
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ReviewIssueType Type { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string Suggestion { get; set; } = string.Empty;
    public string Excerpt { get; set; } = string.Empty;
    public int Index { get; set; } = -1;
    public string Source { get; set; } = "local";
    public ReviewIssueDecision Decision { get; set; } = ReviewIssueDecision.Pending;
    public DateTimeOffset? ResolvedAt { get; set; }
}

public enum ReviewIssueDecision
{
    Pending,
    Accepted,
    Rejected,
}

public enum ReviewIssueType
{
    Typo,
    Punctuation,
    Style,
}

public sealed class ProofreadingSettings
{
    public const int DefaultLongSentenceThreshold = 65;
    public const int MinLongSentenceThreshold = 20;
    public const int MaxLongSentenceThreshold = 300;

    public bool DetectCommonTypos { get; set; } = true;
    public bool DetectPunctuation { get; set; } = true;
    public bool DetectRepeatedWords { get; set; } = true;
    public bool DetectExtraSpaces { get; set; } = true;
    public bool DetectDeDiUsage { get; set; } = true;
    public bool DetectLongSentences { get; set; } = true;
    public int LongSentenceThreshold { get; set; } = DefaultLongSentenceThreshold;
    public List<CustomDictionaryEntry> Dictionary { get; set; } = [];

    public ProofreadingSettings Copy() => new()
    {
        DetectCommonTypos = DetectCommonTypos,
        DetectPunctuation = DetectPunctuation,
        DetectRepeatedWords = DetectRepeatedWords,
        DetectExtraSpaces = DetectExtraSpaces,
        DetectDeDiUsage = DetectDeDiUsage,
        DetectLongSentences = DetectLongSentences,
        LongSentenceThreshold = LongSentenceThreshold,
        Dictionary = Dictionary.Select(entry => entry.Copy()).ToList(),
    };

    public static int NormalizeLongSentenceThreshold(int value) =>
        value is >= MinLongSentenceThreshold and <= MaxLongSentenceThreshold
            ? value
            : DefaultLongSentenceThreshold;
}

public sealed class CustomDictionaryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public CustomDictionaryEntryType Type { get; set; } = CustomDictionaryEntryType.Replacement;
    public string Term { get; set; } = string.Empty;
    public string Replacement { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;

    public CustomDictionaryEntry Copy() => new()
    {
        Id = Id,
        Type = Type,
        Term = Term,
        Replacement = Replacement,
        Note = Note,
    };
}

public enum CustomDictionaryEntryType
{
    Replacement,
    ProtectedTerm,
    IgnoredTerm,
}

public sealed class CreativePlan
{
    public List<TimelineEvent> Timeline { get; set; } = [];
    public List<ForeshadowingItem> Foreshadowing { get; set; } = [];
    public List<CharacterArc> CharacterArcs { get; set; } = [];
}

public sealed class TimelineEvent
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string TimeLabel { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ChapterId { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public PlanningItemStatus Status { get; set; } = PlanningItemStatus.Planned;
}

public sealed class ForeshadowingItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public string Setup { get; set; } = string.Empty;
    public string Payoff { get; set; } = string.Empty;
    public string Purpose { get; set; } = string.Empty;
    public string ReaderClue { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public string SetupChapterId { get; set; } = string.Empty;
    public string PayoffChapterId { get; set; } = string.Empty;
    public PlanningItemStatus Status { get; set; } = PlanningItemStatus.Planned;
}

public sealed class CharacterArc
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string CharacterName { get; set; } = string.Empty;
    public string StartState { get; set; } = string.Empty;
    public string TurningPoint { get; set; } = string.Empty;
    public string EndState { get; set; } = string.Empty;
    public List<string> RelatedChapterIds { get; set; } = [];
    public PlanningItemStatus Status { get; set; } = PlanningItemStatus.Planned;
}

public enum PlanningItemStatus
{
    Planned,
    InProgress,
    Completed,
}

public sealed class AiTaskRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProjectId { get; set; } = string.Empty;
    public string ChapterId { get; set; } = string.Empty;
    public AiTaskType Type { get; set; }
    public AiTaskStatus Status { get; set; } = AiTaskStatus.Queued;
    public string Title { get; set; } = string.Empty;
    public int ProgressCurrent { get; set; }
    public int ProgressTotal { get; set; }
    public string Message { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public Dictionary<string, string> Parameters { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public enum AiTaskType
{
    Review,
    Outline,
    Inspiration,
    Consistency,
}

public enum AiTaskStatus
{
    Queued,
    Running,
    Completed,
    Failed,
    Cancelled,
    Interrupted,
}

public sealed class AiConfig
{
    public const string DefaultDeepSeekModel = "deepseek-v4-flash";
    public const int DefaultAutoReviewIntervalMinutes = 30;
    public const int MinAutoReviewIntervalMinutes = 1;
    public const int MaxAutoReviewIntervalMinutes = 1440;

    public string Provider { get; set; } = "DeepSeek";
    public string BaseUrl { get; set; } = "https://api.deepseek.com/v1";
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = DefaultDeepSeekModel;
    public bool AutoReviewEnabled { get; set; }
    public int AutoReviewIntervalMinutes { get; set; } = DefaultAutoReviewIntervalMinutes;
    public AiPricingConfig Pricing { get; set; } = new();
    public AiTaskProfiles TaskProfiles { get; set; } = new();

    public bool IsComplete =>
        !string.IsNullOrWhiteSpace(BaseUrl)
        && !string.IsNullOrWhiteSpace(ApiKey)
        && !string.IsNullOrWhiteSpace(Model);

    public static int NormalizeAutoReviewInterval(int value) =>
        value is >= MinAutoReviewIntervalMinutes and <= MaxAutoReviewIntervalMinutes
            ? value
            : DefaultAutoReviewIntervalMinutes;

    public AiConfig ForFeature(AiUsageFeature feature)
    {
        var profile = TaskProfiles.For(feature);
        return new AiConfig
        {
            Provider = Provider,
            BaseUrl = BaseUrl,
            ApiKey = ApiKey,
            Model = string.IsNullOrWhiteSpace(profile.Model) ? Model : profile.Model.Trim(),
            AutoReviewEnabled = AutoReviewEnabled,
            AutoReviewIntervalMinutes = AutoReviewIntervalMinutes,
            Pricing = AiPricingConfig.Normalize(Pricing).Copy(),
            TaskProfiles = TaskProfiles.Copy(),
        };
    }

    public string CustomInstructionsFor(AiUsageFeature feature) =>
        TaskProfiles.For(feature).CustomInstructions.Trim();
}

public sealed class AiTaskProfiles
{
    public AiTaskProfile Review { get; set; } = new();
    public AiTaskProfile Consistency { get; set; } = new();
    public AiTaskProfile Outline { get; set; } = new();
    public AiTaskProfile Inspiration { get; set; } = new();

    public AiTaskProfile For(AiUsageFeature feature) => feature switch
    {
        AiUsageFeature.Review => Review,
        AiUsageFeature.Consistency => Consistency,
        AiUsageFeature.Outline => Outline,
        AiUsageFeature.Inspiration => Inspiration,
        _ => new AiTaskProfile(),
    };

    public static AiTaskProfiles Normalize(AiTaskProfiles? value)
    {
        var profiles = value ?? new AiTaskProfiles();
        profiles.Review = AiTaskProfile.Normalize(profiles.Review);
        profiles.Consistency = AiTaskProfile.Normalize(profiles.Consistency);
        profiles.Outline = AiTaskProfile.Normalize(profiles.Outline);
        profiles.Inspiration = AiTaskProfile.Normalize(profiles.Inspiration);
        return profiles;
    }

    public AiTaskProfiles Copy() => new()
    {
        Review = Review.Copy(),
        Consistency = Consistency.Copy(),
        Outline = Outline.Copy(),
        Inspiration = Inspiration.Copy(),
    };
}

public sealed class AiTaskProfile
{
    public const int MaxInstructionsLength = 4000;

    public string Model { get; set; } = string.Empty;
    public string CustomInstructions { get; set; } = string.Empty;

    public static AiTaskProfile Normalize(AiTaskProfile? value)
    {
        var profile = value ?? new AiTaskProfile();
        profile.Model = (profile.Model ?? string.Empty).Trim();
        profile.CustomInstructions = (profile.CustomInstructions ?? string.Empty).Trim();
        if (profile.Model.Length > 160) profile.Model = profile.Model[..160];
        if (profile.CustomInstructions.Length > MaxInstructionsLength)
            profile.CustomInstructions = profile.CustomInstructions[..MaxInstructionsLength];
        return profile;
    }

    public AiTaskProfile Copy() => new()
    {
        Model = Model,
        CustomInstructions = CustomInstructions,
    };
}

public sealed class AiPricingConfig
{
    public const decimal MaxUnitPrice = 1000000m;

    public string Currency { get; set; } = "CNY";
    public decimal? NonCachedInputPricePerMillion { get; set; }
    public decimal? CachedInputPricePerMillion { get; set; }
    public decimal? OutputPricePerMillion { get; set; }
    public string SourceUrl { get; set; } = string.Empty;
    public DateTimeOffset? SourceRetrievedAt { get; set; }

    public bool HasCompleteRates =>
        NonCachedInputPricePerMillion.HasValue
        && CachedInputPricePerMillion.HasValue
        && OutputPricePerMillion.HasValue;

    public static AiPricingConfig Normalize(AiPricingConfig? value)
    {
        var pricing = value ?? new AiPricingConfig();
        pricing.Currency = NormalizeCurrency(pricing.Currency);
        pricing.NonCachedInputPricePerMillion = NormalizePrice(pricing.NonCachedInputPricePerMillion);
        pricing.CachedInputPricePerMillion = NormalizePrice(pricing.CachedInputPricePerMillion);
        pricing.OutputPricePerMillion = NormalizePrice(pricing.OutputPricePerMillion);
        if (!Uri.TryCreate(pricing.SourceUrl, UriKind.Absolute, out var sourceUri)
            || sourceUri.Scheme != Uri.UriSchemeHttps)
        {
            pricing.SourceUrl = string.Empty;
            pricing.SourceRetrievedAt = null;
        }
        return pricing;
    }

    public AiPricingConfig Copy() => new()
    {
        Currency = Currency,
        NonCachedInputPricePerMillion = NonCachedInputPricePerMillion,
        CachedInputPricePerMillion = CachedInputPricePerMillion,
        OutputPricePerMillion = OutputPricePerMillion,
        SourceUrl = SourceUrl,
        SourceRetrievedAt = SourceRetrievedAt,
    };

    public static string NormalizeCurrency(string? value)
    {
        var currency = value?.Trim().ToUpperInvariant();
        return string.IsNullOrWhiteSpace(currency) || currency.Length > 8 ? "CNY" : currency;
    }

    private static decimal? NormalizePrice(decimal? value) =>
        value is >= 0 and <= MaxUnitPrice ? value : null;
}
