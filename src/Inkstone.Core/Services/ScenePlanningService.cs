using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public readonly record struct ScenePosition(Chapter Chapter, Scene Scene, int Index);

public static class ScenePlanningService
{
    public static ScenePosition? Find(ProjectDocument project, string? sceneId)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (string.IsNullOrWhiteSpace(sceneId)) return null;
        foreach (var chapter in project.Chapters)
        {
            var index = chapter.Scenes.FindIndex(scene => scene.Id == sceneId);
            if (index >= 0) return new ScenePosition(chapter, chapter.Scenes[index], index);
        }
        return null;
    }

    public static bool Add(ProjectDocument project, string chapterId, Scene scene)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(scene);
        var chapter = FindChapter(project, chapterId);
        if (chapter is null || string.IsNullOrWhiteSpace(scene.Id) || Find(project, scene.Id) is not null) return false;
        chapter.Scenes.Add(scene);
        return true;
    }

    public static bool Replace(ProjectDocument project, string sceneId, string targetChapterId, Scene replacement)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(replacement);
        var source = Find(project, sceneId);
        var targetChapter = FindChapter(project, targetChapterId);
        if (source is null || targetChapter is null) return false;

        replacement.Id = source.Value.Scene.Id;
        source.Value.Chapter.Scenes.RemoveAt(source.Value.Index);
        if (source.Value.Chapter == targetChapter)
            targetChapter.Scenes.Insert(Math.Min(source.Value.Index, targetChapter.Scenes.Count), replacement);
        else
            targetChapter.Scenes.Add(replacement);
        return true;
    }

    public static Scene? Duplicate(ProjectDocument project, string sceneId)
    {
        ArgumentNullException.ThrowIfNull(project);
        var source = Find(project, sceneId);
        if (source is null) return null;
        var duplicate = new Scene
        {
            Title = source.Value.Scene.Title + "（副本）",
            PovCharacter = source.Value.Scene.PovCharacter,
            Location = source.Value.Scene.Location,
            StoryTime = source.Value.Scene.StoryTime,
            Goal = source.Value.Scene.Goal,
            Conflict = source.Value.Scene.Conflict,
            Outcome = source.Value.Scene.Outcome,
            Notes = source.Value.Scene.Notes,
            Status = source.Value.Scene.Status,
        };
        source.Value.Chapter.Scenes.Insert(source.Value.Index + 1, duplicate);
        return duplicate;
    }

    public static bool Split(ProjectDocument project, string sceneId, string targetChapterId, Scene continuation)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(continuation);
        var source = Find(project, sceneId);
        var targetChapter = FindChapter(project, targetChapterId);
        if (source is null
            || targetChapter is null
            || string.IsNullOrWhiteSpace(continuation.Id)
            || Find(project, continuation.Id) is not null)
            return false;

        if (source.Value.Chapter == targetChapter)
            targetChapter.Scenes.Insert(source.Value.Index + 1, continuation);
        else
            targetChapter.Scenes.Add(continuation);
        return true;
    }

    public static Scene? MergeWithNext(ProjectDocument project, string sceneId)
    {
        ArgumentNullException.ThrowIfNull(project);
        var source = Find(project, sceneId);
        if (source is null || source.Value.Index >= source.Value.Chapter.Scenes.Count - 1) return null;

        var first = source.Value.Scene;
        var second = source.Value.Chapter.Scenes[source.Value.Index + 1];
        first.PovCharacter = CombineDistinct(first.PovCharacter, second.PovCharacter, " / ");
        first.Location = CombineDistinct(first.Location, second.Location, " → ");
        first.StoryTime = CombineDistinct(first.StoryTime, second.StoryTime, " → ");
        first.Goal = CombineDistinct(first.Goal, second.Goal, Environment.NewLine);
        first.Conflict = CombineDistinct(first.Conflict, second.Conflict, Environment.NewLine);
        first.Outcome = string.IsNullOrWhiteSpace(second.Outcome) ? first.Outcome : second.Outcome;
        var mergedNote = string.IsNullOrWhiteSpace(second.Notes)
            ? $"合并自“{second.Title}”"
            : $"合并自“{second.Title}”{Environment.NewLine}{second.Notes}";
        first.Notes = CombineDistinct(first.Notes, mergedNote, Environment.NewLine);
        first.Status = MergeStatus(first.Status, second.Status);
        source.Value.Chapter.Scenes.RemoveAt(source.Value.Index + 1);
        return first;
    }

    public static bool MoveBy(ProjectDocument project, string sceneId, int offset)
    {
        ArgumentNullException.ThrowIfNull(project);
        var source = Find(project, sceneId);
        if (source is null || offset == 0) return false;
        var targetIndex = source.Value.Index + offset;
        if (targetIndex < 0 || targetIndex >= source.Value.Chapter.Scenes.Count) return false;
        var scenes = source.Value.Chapter.Scenes;
        (scenes[source.Value.Index], scenes[targetIndex]) = (scenes[targetIndex], scenes[source.Value.Index]);
        return true;
    }

    public static bool MoveBefore(ProjectDocument project, string sceneId, string targetSceneId)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (sceneId == targetSceneId) return false;
        var source = Find(project, sceneId);
        var target = Find(project, targetSceneId);
        if (source is null || target is null) return false;

        source.Value.Chapter.Scenes.RemoveAt(source.Value.Index);
        var targetIndex = target.Value.Chapter.Scenes.IndexOf(target.Value.Scene);
        target.Value.Chapter.Scenes.Insert(Math.Max(0, targetIndex), source.Value.Scene);
        return true;
    }

    public static bool MoveToEnd(ProjectDocument project, string sceneId, string targetChapterId)
    {
        ArgumentNullException.ThrowIfNull(project);
        var source = Find(project, sceneId);
        var targetChapter = FindChapter(project, targetChapterId);
        if (source is null || targetChapter is null) return false;
        source.Value.Chapter.Scenes.RemoveAt(source.Value.Index);
        targetChapter.Scenes.Add(source.Value.Scene);
        return true;
    }

    public static bool Delete(ProjectDocument project, string sceneId)
    {
        ArgumentNullException.ThrowIfNull(project);
        var source = Find(project, sceneId);
        if (source is null) return false;
        source.Value.Chapter.Scenes.RemoveAt(source.Value.Index);
        return true;
    }

    private static Chapter? FindChapter(ProjectDocument project, string? chapterId) =>
        string.IsNullOrWhiteSpace(chapterId)
            ? null
            : project.Chapters.FirstOrDefault(chapter => chapter.Id == chapterId);

    private static string CombineDistinct(string first, string second, string separator)
    {
        first = first?.Trim() ?? string.Empty;
        second = second?.Trim() ?? string.Empty;
        if (first.Length == 0) return second;
        if (second.Length == 0 || string.Equals(first, second, StringComparison.Ordinal)) return first;
        return first + separator + second;
    }

    private static SceneStatus MergeStatus(SceneStatus first, SceneStatus second)
    {
        if (first == SceneStatus.Done && second == SceneStatus.Done) return SceneStatus.Done;
        if (first == SceneStatus.Revising || second == SceneStatus.Revising) return SceneStatus.Revising;
        if (first == SceneStatus.Draft || second == SceneStatus.Draft) return SceneStatus.Draft;
        return SceneStatus.Planned;
    }
}
