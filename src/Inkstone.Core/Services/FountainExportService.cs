using System.Text;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

/// <summary>
/// Exports screenplay projects as Fountain, a portable plain-text screenplay format.
/// </summary>
public static class FountainExportService
{
    public static string Build(ProjectDocument project)
        => Build(project, project?.Chapters ?? [], includeTitle: true, includePremise: true);

    public static string Build(
        ProjectDocument project,
        IReadOnlyList<Chapter> chapters,
        bool includeTitle = true,
        bool includePremise = true)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(chapters);
        if (!WorkTypeCatalog.IsScriptLike(project.WorkType))
            throw new ArgumentException("只有剧本项目可以导出为 Fountain。", nameof(project));

        var builder = new StringBuilder();
        if (includeTitle || includePremise) AppendTitlePage(builder, project, includeTitle, includePremise);

        var selectedIds = chapters.Select(chapter => chapter.Id).ToHashSet(StringComparer.Ordinal);
        var orderedChapters = project.Chapters.Where(chapter => selectedIds.Contains(chapter.Id))
            .OrderBy(chapter => project.Volumes.FindIndex(volume => volume.Id == chapter.VolumeId))
            .ThenBy(chapter => project.Chapters.IndexOf(chapter));

        string? currentContainerId = null;
        foreach (var chapter in orderedChapters)
        {
            var volume = project.Volumes.FirstOrDefault(item => item.Id == chapter.VolumeId);
            if (volume is not null && !string.Equals(currentContainerId, volume.Id, StringComparison.Ordinal))
            {
                if (builder.Length > 0 && builder[^1] != '\n') builder.AppendLine();
                builder.Append("# ").AppendLine(volume.Title);
                builder.AppendLine();
                currentContainerId = volume.Id;
            }

            if (!string.IsNullOrWhiteSpace(chapter.Content))
            {
                builder.AppendLine();
                builder.AppendLine(NormalizeLineEndings(chapter.Content).TrimEnd());
            }
            builder.AppendLine();
        }

        return builder.ToString().ReplaceLineEndings("\r\n");
    }

    private static void AppendTitlePage(StringBuilder builder, ProjectDocument project, bool includeTitle, bool includePremise)
    {
        if (includeTitle)
            builder.Append("Title: ").AppendLine(string.IsNullOrWhiteSpace(project.Title) ? "Untitled" : project.Title.Trim());
        if (!string.IsNullOrWhiteSpace(project.Profile?.Author))
            builder.Append("Author: ").AppendLine(project.Profile.Author.Trim());
        if (includePremise && !string.IsNullOrWhiteSpace(project.Premise))
            builder.Append("Credit: ").AppendLine(project.Premise.Trim());
        builder.AppendLine();
    }

    private static string NormalizeLineEndings(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
