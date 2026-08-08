using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public sealed record OutlineStageSummary(OutlineStage Stage, int Total, int Done);

public sealed record OutlineSummary(
    int Total,
    int Planned,
    int Writing,
    int Done,
    int CompletionPercent,
    IReadOnlyList<OutlineStageSummary> Stages);

public sealed record ChapterOutlineSummary(int FilledFields, int TotalFields, int CompletionPercent, bool HasContent);

public static class OutlinePlanningService
{
    public static OutlineBeat? Find(ProjectDocument project, string? beatId)
    {
        ArgumentNullException.ThrowIfNull(project);
        return string.IsNullOrWhiteSpace(beatId)
            ? null
            : project.Outline.FirstOrDefault(item => item.Id == beatId);
    }

    public static bool Add(ProjectDocument project, OutlineBeat beat)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(beat);
        if (string.IsNullOrWhiteSpace(beat.Id) || Find(project, beat.Id) is not null) return false;

        project.Outline.Insert(FindStageInsertionIndex(project.Outline, beat.Stage), beat);
        return true;
    }

    public static bool Replace(ProjectDocument project, string beatId, OutlineBeat replacement)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(replacement);
        var current = Find(project, beatId);
        if (current is null) return false;

        current.Title = replacement.Title;
        current.Description = replacement.Description;
        current.ChapterId = replacement.ChapterId;
        current.Status = replacement.Status;
        if (current.Stage != replacement.Stage)
            return MoveToStage(project, beatId, replacement.Stage);
        return true;
    }

    public static bool MoveBy(ProjectDocument project, string beatId, int offset)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (offset == 0) return false;
        var current = Find(project, beatId);
        if (current is null) return false;

        var stageItems = project.Outline.Where(item => item.Stage == current.Stage).ToList();
        var stageIndex = stageItems.IndexOf(current);
        var targetStageIndex = stageIndex + offset;
        if (stageIndex < 0 || targetStageIndex < 0 || targetStageIndex >= stageItems.Count) return false;

        var currentIndex = project.Outline.IndexOf(current);
        var targetIndex = project.Outline.IndexOf(stageItems[targetStageIndex]);
        (project.Outline[currentIndex], project.Outline[targetIndex]) =
            (project.Outline[targetIndex], project.Outline[currentIndex]);
        return true;
    }

    public static bool MoveToStage(ProjectDocument project, string beatId, OutlineStage targetStage)
    {
        ArgumentNullException.ThrowIfNull(project);
        var current = Find(project, beatId);
        if (current is null || current.Stage == targetStage) return false;

        project.Outline.Remove(current);
        current.Stage = targetStage;
        project.Outline.Insert(FindStageInsertionIndex(project.Outline, targetStage), current);
        return true;
    }

    public static bool MoveToAdjacentStage(ProjectDocument project, string beatId, int offset)
    {
        ArgumentNullException.ThrowIfNull(project);
        var current = Find(project, beatId);
        if (current is null || offset == 0) return false;
        var stageValue = Math.Clamp((int)current.Stage + offset, (int)OutlineStage.Setup, (int)OutlineStage.Ending);
        return MoveToStage(project, beatId, (OutlineStage)stageValue);
    }

    public static bool Delete(ProjectDocument project, string beatId)
    {
        ArgumentNullException.ThrowIfNull(project);
        var current = Find(project, beatId);
        return current is not null && project.Outline.Remove(current);
    }

    public static OutlineSummary Summarize(ProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var total = project.Outline.Count;
        var done = project.Outline.Count(item => item.Status == OutlineBeatStatus.Done);
        var stages = Enum.GetValues<OutlineStage>()
            .Select(stage => new OutlineStageSummary(
                stage,
                project.Outline.Count(item => item.Stage == stage),
                project.Outline.Count(item => item.Stage == stage && item.Status == OutlineBeatStatus.Done)))
            .ToList();
        return new OutlineSummary(
            total,
            project.Outline.Count(item => item.Status == OutlineBeatStatus.Planned),
            project.Outline.Count(item => item.Status == OutlineBeatStatus.Writing),
            done,
            total == 0 ? 0 : (int)Math.Round(done * 100d / total),
            stages);
    }

    public static ChapterOutlineSummary SummarizeChapter(ChapterOutline outline)
    {
        ArgumentNullException.ThrowIfNull(outline);
        var values = new[]
        {
            outline.Purpose,
            outline.Summary,
            outline.PovCharacter,
            outline.StoryTime,
            outline.Opening,
            outline.Development,
            outline.TurningPoint,
            outline.EndingHook,
        };
        var filled = values.Count(value => !string.IsNullOrWhiteSpace(value));
        return new ChapterOutlineSummary(filled, values.Length, filled * 100 / values.Length, filled > 0);
    }

    private static int FindStageInsertionIndex(List<OutlineBeat> outline, OutlineStage stage)
    {
        var lastInStage = outline.FindLastIndex(item => item.Stage == stage);
        if (lastInStage >= 0) return lastInStage + 1;
        var firstLaterStage = outline.FindIndex(item => item.Stage > stage);
        return firstLaterStage >= 0 ? firstLaterStage : outline.Count;
    }
}
