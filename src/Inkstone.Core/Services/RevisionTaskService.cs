using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class RevisionTaskService
{
    public static RevisionTask? Add(
        Chapter chapter,
        string title,
        string note = "",
        int start = -1,
        int length = 0,
        RevisionTaskPriority priority = RevisionTaskPriority.Normal,
        string annotationId = "")
    {
        ArgumentNullException.ThrowIfNull(chapter);
        title = title?.Trim() ?? string.Empty;
        if (title.Length == 0) return null;
        chapter.RevisionTasks ??= [];
        var task = new RevisionTask
        {
            Title = title,
            Note = note?.Trim() ?? string.Empty,
            Start = start < 0 ? -1 : Math.Clamp(start, 0, chapter.Content.Length),
            Length = start < 0 ? 0 : Math.Clamp(length, 0, chapter.Content.Length - Math.Clamp(start, 0, chapter.Content.Length)),
            Priority = priority,
            AnnotationId = annotationId ?? string.Empty,
        };
        chapter.RevisionTasks.Insert(0, task);
        return task;
    }

    public static bool SetStatus(Chapter chapter, string taskId, RevisionTaskStatus status)
    {
        ArgumentNullException.ThrowIfNull(chapter);
        var task = chapter.RevisionTasks.FirstOrDefault(item => item.Id == taskId);
        if (task is null) return false;
        task.Status = status;
        task.UpdatedAt = DateTimeOffset.Now;
        return true;
    }

    public static bool SetPriority(Chapter chapter, string taskId, RevisionTaskPriority priority)
    {
        ArgumentNullException.ThrowIfNull(chapter);
        var task = chapter.RevisionTasks.FirstOrDefault(item => item.Id == taskId);
        if (task is null) return false;
        task.Priority = priority;
        task.UpdatedAt = DateTimeOffset.Now;
        return true;
    }

    public static bool Remove(Chapter chapter, string taskId)
    {
        ArgumentNullException.ThrowIfNull(chapter);
        return chapter.RevisionTasks.RemoveAll(item => item.Id == taskId) > 0;
    }
}
