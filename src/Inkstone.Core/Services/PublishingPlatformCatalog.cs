using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class PublishingPlatformCatalog
{
    private static readonly IReadOnlyList<PublishingPlatformDefinition> Definitions =
    [
        BuiltIn(
            PublishingPlatformIds.Fanqie,
            "番茄小说",
            "中国",
            FanqieAssistedPublishingProvider.AuthorPortalUrl,
            FanqieAssistedPublishingProvider.PublishingHelpUrl,
            PublishingCountUnit.Characters,
            10,
            minimumContentUnits: FanqieAssistedPublishingProvider.MinimumChapterCharacters,
            maximumContentUnits: FanqieAssistedPublishingProvider.MaximumChapterCharacters),
        BuiltIn(
            PublishingPlatformIds.Qidian,
            "起点中文网",
            "中国",
            "https://writer.qidian.com/",
            "https://helpcenter.qidian.com/",
            PublishingCountUnit.Characters,
            20),
        BuiltIn(
            PublishingPlatformIds.Jinjiang,
            "晋江文学城",
            "中国",
            "https://my.jjwxc.net/",
            "https://www.jjwxc.net/help/",
            PublishingCountUnit.Characters,
            30),
        BuiltIn(
            PublishingPlatformIds.Zongheng,
            "纵横中文网",
            "中国",
            "https://author.zongheng.com/",
            "https://author.zongheng.com/",
            PublishingCountUnit.Characters,
            40),
        BuiltIn(
            PublishingPlatformIds.SeventeenK,
            "17K 小说网",
            "中国",
            "https://author.17k.com/",
            "https://author.17k.com/",
            PublishingCountUnit.Characters,
            50),
        BuiltIn(
            PublishingPlatformIds.RoyalRoad,
            "Royal Road",
            "国际",
            "https://www.royalroad.com/author-dashboard",
            "https://www.royalroad.com/support/knowledgebase",
            PublishingCountUnit.Words,
            110),
        BuiltIn(
            PublishingPlatformIds.Wattpad,
            "Wattpad",
            "国际",
            "https://www.wattpad.com/myworks",
            "https://support.wattpad.com/",
            PublishingCountUnit.Words,
            120),
        BuiltIn(
            PublishingPlatformIds.ScribbleHub,
            "Scribble Hub",
            "国际",
            "https://www.scribblehub.com/create-series/",
            "https://www.scribblehub.com/faq/",
            PublishingCountUnit.Words,
            130),
        BuiltIn(
            PublishingPlatformIds.Tapas,
            "Tapas",
            "国际",
            "https://tapas.io/dashboard",
            "https://help.tapas.io/",
            PublishingCountUnit.Words,
            140),
        BuiltIn(
            PublishingPlatformIds.Webnovel,
            "Webnovel",
            "国际",
            "https://inkstone.webnovel.com/",
            "https://www.webnovel.com/help",
            PublishingCountUnit.Words,
            150),
    ];

    public static IReadOnlyList<PublishingPlatformDefinition> BuiltInPlatforms =>
        Definitions.Select(definition => definition.Copy()).ToList();

    public static PublishingPlatformDefinition? FindBuiltIn(string? id) =>
        Definitions.FirstOrDefault(definition =>
            string.Equals(definition.Id, id, StringComparison.OrdinalIgnoreCase))?.Copy();

    private static PublishingPlatformDefinition BuiltIn(
        string id,
        string displayName,
        string region,
        string authorPortalUrl,
        string helpUrl,
        PublishingCountUnit countUnit,
        int sortOrder,
        int maximumTitleUnits = 0,
        int minimumContentUnits = 0,
        int maximumContentUnits = 0) => new()
    {
        Id = id,
        DisplayName = displayName,
        Region = region,
        AuthorPortalUrl = authorPortalUrl,
        HelpUrl = helpUrl,
        CountUnit = countUnit,
        MaximumTitleUnits = maximumTitleUnits,
        MinimumContentUnits = minimumContentUnits,
        MaximumContentUnits = maximumContentUnits,
        RemindAboutSynopsis = true,
        RemindAboutCover = true,
        IsBuiltIn = true,
        SortOrder = sortOrder,
    };
}
