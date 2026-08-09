using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public enum ManuscriptImportDestination
{
    NewProject,
    CurrentProject,
    CurrentChapter,
}

public enum ManuscriptVolumePlacement
{
    PreserveSourceVolumes,
    SelectedVolume,
}

public enum ManuscriptChapterWriteMode
{
    Append,
    Replace,
}

public sealed class ManuscriptImportPlan
{
    public ManuscriptImportDestination Destination { get; init; } = ManuscriptImportDestination.CurrentProject;
    public ManuscriptVolumePlacement VolumePlacement { get; init; } = ManuscriptVolumePlacement.PreserveSourceVolumes;
    public ManuscriptChapterWriteMode ChapterWriteMode { get; init; } = ManuscriptChapterWriteMode.Append;
    public string ProjectTitle { get; init; } = string.Empty;
    public string TargetVolumeId { get; init; } = string.Empty;
    public string TargetChapterId { get; init; } = string.Empty;
    public List<string> SelectedChapterIds { get; init; } = [];
}

public sealed record ManuscriptImportApplyResult(
    ProjectDocument Project,
    ManuscriptImportDestination Destination,
    int ImportedChapterCount,
    int ImportedWordCount,
    int CreatedVolumeCount,
    bool ReplacedChapterContent);

public static class ManuscriptImportApplicationService
{
    public static ManuscriptImportApplyResult Apply(
        ManuscriptImportResult import,
        ProjectDocument currentProject,
        ManuscriptImportPlan plan)
    {
        ArgumentNullException.ThrowIfNull(import);
        ArgumentNullException.ThrowIfNull(currentProject);
        ArgumentNullException.ThrowIfNull(plan);

        var selectedIds = plan.SelectedChapterIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);
        var selectedChapters = import.Project.Chapters
            .Where(chapter => selectedIds.Contains(chapter.Id))
            .ToList();
        if (selectedChapters.Count == 0)
            throw new InvalidOperationException("请至少选择一个要导入的章节。");

        return plan.Destination switch
        {
            ManuscriptImportDestination.NewProject => CreateProject(import.Project, selectedChapters, plan),
            ManuscriptImportDestination.CurrentProject => AddChapters(import.Project, currentProject, selectedChapters, plan),
            ManuscriptImportDestination.CurrentChapter => WriteCurrentChapter(currentProject, selectedChapters, plan),
            _ => throw new InvalidOperationException("不支持该导入目标。"),
        };
    }

    private static ManuscriptImportApplyResult CreateProject(
        ProjectDocument source,
        IReadOnlyList<Chapter> selectedChapters,
        ManuscriptImportPlan plan)
    {
        var title = plan.ProjectTitle.Trim();
        if (title.Length == 0) throw new InvalidOperationException("请填写作品名称。");

        var project = new ProjectDocument
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = title,
            Premise = source.Premise,
            Profile = source.Profile.Copy(),
        };
        var volumeMap = CreateSourceVolumeMap(source, selectedChapters, project.Volumes);
        foreach (var sourceChapter in selectedChapters)
        {
            var volumeId = ResolveSourceVolume(sourceChapter, volumeMap, project.Volumes);
            project.Chapters.Add(CloneImportedChapter(sourceChapter, volumeId));
        }

        project.ActiveChapterId = project.Chapters[0].Id;
        project.ActiveVolumeId = project.Chapters[0].VolumeId;
        project.UpdatedAt = DateTimeOffset.Now;
        return new ManuscriptImportApplyResult(
            project,
            plan.Destination,
            project.Chapters.Count,
            CountWords(project.Chapters),
            project.Volumes.Count,
            false);
    }

    private static ManuscriptImportApplyResult AddChapters(
        ProjectDocument source,
        ProjectDocument target,
        IReadOnlyList<Chapter> selectedChapters,
        ManuscriptImportPlan plan)
    {
        EnsureTargetVolume(target);
        var createdVolumeCount = 0;
        Dictionary<string, string> volumeMap;
        if (plan.VolumePlacement == ManuscriptVolumePlacement.SelectedVolume)
        {
            var targetVolume = target.Volumes.FirstOrDefault(volume => volume.Id == plan.TargetVolumeId)
                ?? throw new InvalidOperationException("选择的目标分卷已不存在，请重新选择。");
            volumeMap = selectedChapters
                .Select(chapter => chapter.VolumeId)
                .Distinct(StringComparer.Ordinal)
                .ToDictionary(id => id, _ => targetVolume.Id, StringComparer.Ordinal);
        }
        else
        {
            volumeMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var selectedVolumeIds = selectedChapters
                .Select(chapter => chapter.VolumeId)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var sourceVolume in source.Volumes.Where(volume => selectedVolumeIds.Contains(volume.Id)))
            {
                var matchingVolume = target.Volumes.FirstOrDefault(volume =>
                    string.Equals(volume.Title.Trim(), sourceVolume.Title.Trim(), StringComparison.OrdinalIgnoreCase));
                if (matchingVolume is null)
                {
                    matchingVolume = new Volume { Title = NormalizeVolumeTitle(sourceVolume.Title) };
                    target.Volumes.Add(matchingVolume);
                    createdVolumeCount++;
                }
                volumeMap[sourceVolume.Id] = matchingVolume.Id;
            }
        }

        var imported = new List<Chapter>(selectedChapters.Count);
        foreach (var sourceChapter in selectedChapters)
        {
            var volumeId = volumeMap.GetValueOrDefault(sourceChapter.VolumeId, target.ActiveVolumeId);
            var chapter = CloneImportedChapter(sourceChapter, volumeId);
            target.Chapters.Add(chapter);
            imported.Add(chapter);
        }

        target.ActiveChapterId = imported[0].Id;
        target.ActiveVolumeId = imported[0].VolumeId;
        target.UpdatedAt = DateTimeOffset.Now;
        return new ManuscriptImportApplyResult(
            target,
            plan.Destination,
            imported.Count,
            CountWords(imported),
            createdVolumeCount,
            false);
    }

    private static ManuscriptImportApplyResult WriteCurrentChapter(
        ProjectDocument target,
        IReadOnlyList<Chapter> selectedChapters,
        ManuscriptImportPlan plan)
    {
        var targetChapter = target.Chapters.FirstOrDefault(chapter => chapter.Id == plan.TargetChapterId)
            ?? throw new InvalidOperationException("目标章节已不存在，请重新选择。");
        var importedContent = string.Join(
            Environment.NewLine + Environment.NewLine,
            selectedChapters
                .Select(chapter => (chapter.Content ?? string.Empty).Trim('\r', '\n'))
                .Where(content => content.Length > 0));
        if (importedContent.Length == 0)
            throw new InvalidOperationException("所选章节没有可写入的正文。");

        var previousContent = targetChapter.Content ?? string.Empty;
        targetChapter.Content = plan.ChapterWriteMode == ManuscriptChapterWriteMode.Replace
            ? importedContent
            : AppendWithParagraphBreak(previousContent, importedContent);
        ChapterAnnotationService.RebaseAfterEdit(targetChapter, previousContent, targetChapter.Content);
        if (target.ReviewByChapter.TryGetValue(targetChapter.Id, out var issues))
            ReviewIssueTracker.RebaseAfterEdit(issues, previousContent, targetChapter.Content);

        target.ActiveChapterId = targetChapter.Id;
        target.ActiveVolumeId = targetChapter.VolumeId;
        target.UpdatedAt = DateTimeOffset.Now;
        return new ManuscriptImportApplyResult(
            target,
            plan.Destination,
            selectedChapters.Count,
            ProofreadingService.CountWords(importedContent),
            0,
            plan.ChapterWriteMode == ManuscriptChapterWriteMode.Replace);
    }

    private static Dictionary<string, string> CreateSourceVolumeMap(
        ProjectDocument source,
        IReadOnlyCollection<Chapter> selectedChapters,
        ICollection<Volume> targetVolumes)
    {
        var selectedVolumeIds = selectedChapters
            .Select(chapter => chapter.VolumeId)
            .ToHashSet(StringComparer.Ordinal);
        var volumeMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var sourceVolume in source.Volumes.Where(volume => selectedVolumeIds.Contains(volume.Id)))
        {
            var volume = new Volume { Title = NormalizeVolumeTitle(sourceVolume.Title) };
            targetVolumes.Add(volume);
            volumeMap[sourceVolume.Id] = volume.Id;
        }
        if (targetVolumes.Count == 0) targetVolumes.Add(new Volume { Title = "第一卷" });
        return volumeMap;
    }

    private static string ResolveSourceVolume(
        Chapter sourceChapter,
        IReadOnlyDictionary<string, string> volumeMap,
        IReadOnlyCollection<Volume> targetVolumes) =>
        volumeMap.GetValueOrDefault(sourceChapter.VolumeId, targetVolumes.First().Id);

    private static void EnsureTargetVolume(ProjectDocument target)
    {
        if (target.Volumes.Count == 0)
        {
            var volume = new Volume { Title = "第一卷" };
            target.Volumes.Add(volume);
            target.ActiveVolumeId = volume.Id;
        }
        else if (target.Volumes.All(volume => volume.Id != target.ActiveVolumeId))
        {
            target.ActiveVolumeId = target.Volumes[0].Id;
        }
    }

    private static Chapter CloneImportedChapter(Chapter source, string volumeId) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        VolumeId = volumeId,
        Title = string.IsNullOrWhiteSpace(source.Title) ? "未命名章节" : source.Title.Trim(),
        Content = source.Content ?? string.Empty,
        Note = source.Note ?? string.Empty,
        Status = source.Status,
    };

    private static string AppendWithParagraphBreak(string current, string imported)
    {
        current = current.TrimEnd('\r', '\n');
        imported = imported.TrimStart('\r', '\n');
        if (current.Length == 0) return imported;
        return current + Environment.NewLine + Environment.NewLine + imported;
    }

    private static string NormalizeVolumeTitle(string title) =>
        string.IsNullOrWhiteSpace(title) ? "未命名分卷" : title.Trim();

    private static int CountWords(IEnumerable<Chapter> chapters) =>
        chapters.Sum(chapter => ProofreadingService.CountWords(chapter.Content));
}
