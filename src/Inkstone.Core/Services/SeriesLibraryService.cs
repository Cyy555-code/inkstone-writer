using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class SeriesLibraryService
{
    public static SeriesDocument CreateSeries(LibraryDocument library, string name, string description = "")
    {
        ArgumentNullException.ThrowIfNull(library);
        var series = new SeriesDocument
        {
            Name = RequireName(name),
            Description = description?.Trim() ?? string.Empty,
        };
        library.Series.Add(series);
        library.ActiveSeriesId = series.Id;
        Touch(library, series);
        return series;
    }

    public static bool RenameSeries(LibraryDocument library, string seriesId, string name, string description)
    {
        ArgumentNullException.ThrowIfNull(library);
        var series = FindSeries(library, seriesId);
        if (series is null) return false;
        series.Name = RequireName(name);
        series.Description = description?.Trim() ?? string.Empty;
        Touch(library, series);
        return true;
    }

    public static bool DeleteSeries(LibraryDocument library, string seriesId)
    {
        ArgumentNullException.ThrowIfNull(library);
        var series = FindSeries(library, seriesId);
        if (series is null) return false;
        foreach (var project in library.Projects.Where(project => project.SeriesId == series.Id))
            project.SeriesId = string.Empty;
        library.Series.Remove(series);
        library.ActiveSeriesId = library.Series.FirstOrDefault()?.Id ?? string.Empty;
        library.UpdatedAt = DateTimeOffset.Now;
        return true;
    }

    public static bool AddProject(LibraryDocument library, string seriesId, string projectId)
    {
        ArgumentNullException.ThrowIfNull(library);
        var series = FindSeries(library, seriesId);
        var project = library.Projects.FirstOrDefault(item => item.Id == projectId);
        if (series is null || project is null) return false;

        foreach (var item in library.Series) item.ProjectIds.RemoveAll(id => id == project.Id);
        project.SeriesId = series.Id;
        if (!series.ProjectIds.Contains(project.Id, StringComparer.Ordinal)) series.ProjectIds.Add(project.Id);
        Touch(library, series, project);
        return true;
    }

    public static bool RemoveProject(LibraryDocument library, string seriesId, string projectId)
    {
        ArgumentNullException.ThrowIfNull(library);
        var series = FindSeries(library, seriesId);
        var project = library.Projects.FirstOrDefault(item => item.Id == projectId);
        if (series is null || project is null || project.SeriesId != series.Id) return false;
        project.SeriesId = string.Empty;
        series.ProjectIds.RemoveAll(id => id == project.Id);
        Touch(library, series, project);
        return true;
    }

    public static KnowledgeEntry? PromoteProjectEntry(
        LibraryDocument library,
        string projectId,
        string entryId)
    {
        ArgumentNullException.ThrowIfNull(library);
        var project = library.Projects.FirstOrDefault(item => item.Id == projectId);
        var series = project is null ? null : FindSeries(library, project.SeriesId);
        var entry = project?.KnowledgeEntries.FirstOrDefault(item => item.Id == entryId);
        if (project is null || series is null || entry is null) return null;

        if (series.KnowledgeEntries.Any(item => item.Id == entry.Id))
        {
            var previousId = entry.Id;
            entry.Id = Guid.NewGuid().ToString("N");
            foreach (var inspiration in project.Inspirations)
            {
                for (var index = 0; index < inspiration.KnowledgeEntryIds.Count; index++)
                    if (inspiration.KnowledgeEntryIds[index] == previousId)
                        inspiration.KnowledgeEntryIds[index] = entry.Id;
            }
        }

        project.KnowledgeEntries.Remove(entry);
        series.KnowledgeEntries.Add(entry);
        Touch(library, series, project);
        return entry;
    }

    public static IReadOnlyList<KnowledgeEntry> Search(
        SeriesDocument series,
        string? query = null,
        KnowledgeEntryType? type = null,
        string? tag = null)
    {
        ArgumentNullException.ThrowIfNull(series);
        var normalizedQuery = query?.Trim() ?? string.Empty;
        var normalizedTag = tag?.Trim() ?? string.Empty;
        return series.KnowledgeEntries
            .Where(entry => type is null || entry.Type == type)
            .Where(entry => normalizedTag.Length == 0
                || entry.Tags.Contains(normalizedTag, StringComparer.OrdinalIgnoreCase))
            .Where(entry => normalizedQuery.Length == 0
                || Contains(entry.Name, normalizedQuery)
                || Contains(entry.Summary, normalizedQuery)
                || entry.Aliases.Any(alias => Contains(alias, normalizedQuery))
                || entry.Tags.Any(item => Contains(item, normalizedQuery))
                || entry.CustomFields.Any(field => Contains(field.Name, normalizedQuery)
                    || Contains(field.Value, normalizedQuery)))
            .OrderBy(entry => entry.Type)
            .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<KnowledgeEntry> GetCombinedKnowledge(
        LibraryDocument library,
        ProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(project);
        var shared = FindSeries(library, project.SeriesId)?.KnowledgeEntries ?? [];
        return shared.Concat(project.KnowledgeEntries)
            .DistinctBy(entry => entry.Id, StringComparer.Ordinal)
            .ToList();
    }

    public static bool DeleteEntry(LibraryDocument library, string seriesId, string entryId)
    {
        ArgumentNullException.ThrowIfNull(library);
        var series = FindSeries(library, seriesId);
        var entry = series?.KnowledgeEntries.FirstOrDefault(item => item.Id == entryId);
        if (series is null || entry is null) return false;
        series.KnowledgeEntries.Remove(entry);
        series.Relationships.RemoveAll(relationship =>
            relationship.SourceEntryId == entryId || relationship.TargetEntryId == entryId);
        Touch(library, series);
        return true;
    }

    public static KnowledgeRelationship AddRelationship(
        LibraryDocument library,
        string seriesId,
        string sourceEntryId,
        string targetEntryId,
        KnowledgeRelationshipType type,
        string label = "",
        string notes = "")
    {
        ArgumentNullException.ThrowIfNull(library);
        var series = FindSeries(library, seriesId)
            ?? throw new ArgumentException("系列不存在。", nameof(seriesId));
        if (sourceEntryId == targetEntryId)
            throw new InvalidOperationException("资料不能与自身建立关系。");

        var source = series.KnowledgeEntries.FirstOrDefault(entry => entry.Id == sourceEntryId);
        var target = series.KnowledgeEntries.FirstOrDefault(entry => entry.Id == targetEntryId);
        if (source is null || target is null)
            throw new ArgumentException("关系两端必须是系列资料库中的条目。");
        if (IsFamilyType(type)
            && (source.Type != KnowledgeEntryType.Character || target.Type != KnowledgeEntryType.Character))
            throw new InvalidOperationException("家谱关系只能连接人物资料。");
        if (type == KnowledgeRelationshipType.Parent && WouldCreateParentCycle(series, sourceEntryId, targetEntryId))
            throw new InvalidOperationException("父母关系会形成家谱循环，无法保存。");
        if (series.Relationships.Any(item => IsSameRelationship(item, sourceEntryId, targetEntryId, type)))
            throw new InvalidOperationException("这条关系已经存在。");

        var relationship = new KnowledgeRelationship
        {
            SourceEntryId = sourceEntryId,
            TargetEntryId = targetEntryId,
            Type = type,
            Label = label?.Trim() ?? string.Empty,
            Notes = notes?.Trim() ?? string.Empty,
        };
        series.Relationships.Add(relationship);
        Touch(library, series);
        return relationship;
    }

    public static bool RemoveRelationship(LibraryDocument library, string seriesId, string relationshipId)
    {
        ArgumentNullException.ThrowIfNull(library);
        var series = FindSeries(library, seriesId);
        var relationship = series?.Relationships.FirstOrDefault(item => item.Id == relationshipId);
        if (series is null || relationship is null) return false;
        series.Relationships.Remove(relationship);
        Touch(library, series);
        return true;
    }

    public static bool WouldCreateParentCycle(
        SeriesDocument series,
        string parentEntryId,
        string childEntryId)
    {
        ArgumentNullException.ThrowIfNull(series);
        if (parentEntryId == childEntryId) return true;
        var childrenByParent = series.Relationships
            .Where(item => item.Type == KnowledgeRelationshipType.Parent)
            .GroupBy(item => item.SourceEntryId)
            .ToDictionary(group => group.Key, group => group.Select(item => item.TargetEntryId).ToList(), StringComparer.Ordinal);
        var pending = new Stack<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        pending.Push(childEntryId);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!visited.Add(current)) continue;
            if (current == parentEntryId) return true;
            if (childrenByParent.TryGetValue(current, out var children))
                foreach (var child in children) pending.Push(child);
        }
        return false;
    }

    private static SeriesDocument? FindSeries(LibraryDocument library, string? seriesId) =>
        string.IsNullOrWhiteSpace(seriesId)
            ? null
            : library.Series.FirstOrDefault(series => series.Id == seriesId);

    private static bool IsFamilyType(KnowledgeRelationshipType type) =>
        type is KnowledgeRelationshipType.Parent
            or KnowledgeRelationshipType.Spouse
            or KnowledgeRelationshipType.Sibling;

    private static bool IsSameRelationship(
        KnowledgeRelationship relationship,
        string sourceEntryId,
        string targetEntryId,
        KnowledgeRelationshipType type)
    {
        if (relationship.Type != type) return false;
        if (type is KnowledgeRelationshipType.Spouse or KnowledgeRelationshipType.Sibling)
        {
            return relationship.SourceEntryId == sourceEntryId && relationship.TargetEntryId == targetEntryId
                || relationship.SourceEntryId == targetEntryId && relationship.TargetEntryId == sourceEntryId;
        }
        return relationship.SourceEntryId == sourceEntryId && relationship.TargetEntryId == targetEntryId;
    }

    private static string RequireName(string value)
    {
        var result = value?.Trim() ?? string.Empty;
        return result.Length == 0
            ? throw new ArgumentException("系列名称不能为空。", nameof(value))
            : result;
    }

    private static bool Contains(string? value, string query) =>
        value?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;

    private static void Touch(
        LibraryDocument library,
        SeriesDocument series,
        ProjectDocument? project = null)
    {
        var now = DateTimeOffset.Now;
        library.UpdatedAt = now;
        series.UpdatedAt = now;
        if (project is not null) project.UpdatedAt = now;
    }
}
