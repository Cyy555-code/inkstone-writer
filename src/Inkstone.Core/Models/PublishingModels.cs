namespace Inkstone.Core.Models;

public static class PublishingPlatformIds
{
    public const string Fanqie = "fanqie";
    public const string Qidian = "qidian";
    public const string Jinjiang = "jinjiang";
    public const string Zongheng = "zongheng";
    public const string SeventeenK = "17k";
    public const string RoyalRoad = "royal-road";
    public const string Wattpad = "wattpad";
    public const string ScribbleHub = "scribble-hub";
    public const string Tapas = "tapas";
    public const string Webnovel = "webnovel";
}

public enum PublishingCountUnit
{
    Characters,
    Words,
}

public sealed class PublishingPlatformSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<PublishingPlatformDefinition> CustomPlatforms { get; set; } = [];
}

public sealed class PublishingPlatformDefinition
{
    public string Id { get; set; } = $"custom-{Guid.NewGuid():N}";
    public string DisplayName { get; set; } = "自定义平台";
    public string Region { get; set; } = "自定义";
    public string AuthorPortalUrl { get; set; } = string.Empty;
    public string HelpUrl { get; set; } = string.Empty;
    public PublishingCountUnit CountUnit { get; set; } = PublishingCountUnit.Characters;
    public int MaximumTitleUnits { get; set; }
    public int MinimumContentUnits { get; set; }
    public int MaximumContentUnits { get; set; }
    public bool RemindAboutSynopsis { get; set; } = true;
    public bool RemindAboutCover { get; set; } = true;
    public bool IsBuiltIn { get; set; }
    public int SortOrder { get; set; } = 1_000;

    public PublishingPlatformDefinition Copy() => new()
    {
        Id = Id,
        DisplayName = DisplayName,
        Region = Region,
        AuthorPortalUrl = AuthorPortalUrl,
        HelpUrl = HelpUrl,
        CountUnit = CountUnit,
        MaximumTitleUnits = MaximumTitleUnits,
        MinimumContentUnits = MinimumContentUnits,
        MaximumContentUnits = MaximumContentUnits,
        RemindAboutSynopsis = RemindAboutSynopsis,
        RemindAboutCover = RemindAboutCover,
        IsBuiltIn = IsBuiltIn,
        SortOrder = SortOrder,
    };
}

public enum PublishingConnectionMode
{
    Assisted,
    OfficialApi,
}

public enum PublishingChapterStatus
{
    NotPrepared,
    Prepared,
    Scheduled,
    Reviewing,
    Published,
    Rejected,
    Failed,
}

public enum PublishingChapterDisplayStatus
{
    NotPrepared,
    Prepared,
    Scheduled,
    Reviewing,
    Published,
    Changed,
    Rejected,
    Failed,
}

public sealed class PublishingLibraryState
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<PublishingProjectState> Projects { get; set; } = [];
}

public sealed class PublishingProjectState
{
    public string ProjectId { get; set; } = string.Empty;
    public List<PublishingTarget> Targets { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    public PublishingProjectState Copy() => new()
    {
        ProjectId = ProjectId,
        Targets = Targets.Select(target => target.Copy()).ToList(),
        UpdatedAt = UpdatedAt,
    };
}

public sealed class PublishingTarget
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProviderId { get; set; } = PublishingPlatformIds.Fanqie;
    public PublishingConnectionMode ConnectionMode { get; set; } = PublishingConnectionMode.Assisted;
    public string AccountLabel { get; set; } = string.Empty;
    public string RemoteBookId { get; set; } = string.Empty;
    public string RemoteBookTitle { get; set; } = string.Empty;
    public List<PublishingChapterState> Chapters { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    public PublishingTarget Copy() => new()
    {
        Id = Id,
        ProviderId = ProviderId,
        ConnectionMode = ConnectionMode,
        AccountLabel = AccountLabel,
        RemoteBookId = RemoteBookId,
        RemoteBookTitle = RemoteBookTitle,
        Chapters = Chapters.Select(chapter => chapter.Copy()).ToList(),
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
    };
}

public sealed class PublishingChapterState
{
    public string LocalChapterId { get; set; } = string.Empty;
    public string RemoteChapterId { get; set; } = string.Empty;
    public PublishingChapterStatus Status { get; set; } = PublishingChapterStatus.NotPrepared;
    public string LastPreparedHash { get; set; } = string.Empty;
    public string PublishedContentHash { get; set; } = string.Empty;
    public DateTimeOffset? ScheduledAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? LastCheckedAt { get; set; }
    public string LastMessage { get; set; } = string.Empty;

    public PublishingChapterState Copy() => new()
    {
        LocalChapterId = LocalChapterId,
        RemoteChapterId = RemoteChapterId,
        Status = Status,
        LastPreparedHash = LastPreparedHash,
        PublishedContentHash = PublishedContentHash,
        ScheduledAt = ScheduledAt,
        PublishedAt = PublishedAt,
        LastCheckedAt = LastCheckedAt,
        LastMessage = LastMessage,
    };
}
