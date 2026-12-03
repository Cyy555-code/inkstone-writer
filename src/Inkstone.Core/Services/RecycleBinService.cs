using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class RecycleBinService
{
    public static DeletedChapter MoveChapter(ProjectDocument project, string chapterId)
    {
        if (project.Chapters.Count <= 1) throw new InvalidOperationException("作品至少需要保留一个章节。");
        var index = project.Chapters.FindIndex(chapter => chapter.Id == chapterId);
        if (index < 0) throw new InvalidOperationException("没有找到要删除的章节。");

        var chapter = project.Chapters[index];
        project.ReviewByChapter.Remove(chapter.Id, out var reviewIssues);
        var entry = new DeletedChapter
        {
            Chapter = chapter,
            ReviewIssues = reviewIssues ?? [],
            OriginalIndex = index,
            DeletedAt = DateTimeOffset.Now,
        };
        project.Chapters.RemoveAt(index);
        project.DeletedChapters.Insert(0, entry);

        var nextIndex = Math.Clamp(index, 0, project.Chapters.Count - 1);
        project.ActiveChapterId = project.Chapters[nextIndex].Id;
        project.ActiveVolumeId = project.Chapters[nextIndex].VolumeId;
        return entry;
    }

    public static Chapter RestoreChapter(ProjectDocument project, string entryId)
    {
        var entry = project.DeletedChapters.FirstOrDefault(item => item.Id == entryId)
            ?? throw new InvalidOperationException("回收站中没有找到该章节。");
        var chapter = entry.Chapter;
        if (project.Chapters.Any(item => item.Id == chapter.Id))
            chapter.Id = Guid.NewGuid().ToString("N");

        var volumeIds = project.Volumes.Select(volume => volume.Id).ToHashSet(StringComparer.Ordinal);
        if (!volumeIds.Contains(chapter.VolumeId))
            chapter.VolumeId = project.ActiveVolumeId is { Length: > 0 } activeVolumeId && volumeIds.Contains(activeVolumeId)
                ? activeVolumeId
                : project.Volumes[0].Id;

        var index = Math.Clamp(entry.OriginalIndex, 0, project.Chapters.Count);
        project.Chapters.Insert(index, chapter);
        if (entry.ReviewIssues is { Count: > 0 })
            project.ReviewByChapter[chapter.Id] = entry.ReviewIssues;
        project.DeletedChapters.Remove(entry);
        project.ActiveChapterId = chapter.Id;
        project.ActiveVolumeId = chapter.VolumeId;
        return chapter;
    }

    public static bool DeletePermanently(ProjectDocument project, string entryId)
    {
        var entry = project.DeletedChapters.FirstOrDefault(item => item.Id == entryId);
        return entry is not null && project.DeletedChapters.Remove(entry);
    }

    public static int Empty(ProjectDocument project)
    {
        var count = project.DeletedChapters.Count;
        project.DeletedChapters.Clear();
        return count;
    }
}
