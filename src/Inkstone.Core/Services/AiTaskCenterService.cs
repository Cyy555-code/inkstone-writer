using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class AiTaskCenterService
{
    public const int MaxHistoryCount = 200;

    public static AiTaskRecord Start(
        List<AiTaskRecord> tasks,
        AiTaskType type,
        string title,
        string projectId,
        string chapterId,
        AiConfig config,
        Dictionary<string, string>? parameters = null,
        DateTimeOffset? now = null)
    {
        var startedAt = now ?? DateTimeOffset.Now;
        var effectiveConfig = config.ForFeature(type switch
        {
            AiTaskType.Review => AiUsageFeature.Review,
            AiTaskType.Outline => AiUsageFeature.Outline,
            AiTaskType.Inspiration => AiUsageFeature.Inspiration,
            AiTaskType.Consistency => AiUsageFeature.Consistency,
            _ => AiUsageFeature.ConnectionTest,
        });
        var task = new AiTaskRecord
        {
            Type = type,
            Status = AiTaskStatus.Running,
            Title = title.Trim(),
            ProjectId = projectId,
            ChapterId = chapterId,
            Provider = effectiveConfig.Provider,
            Model = effectiveConfig.Model,
            Parameters = parameters ?? [],
            CreatedAt = startedAt,
            StartedAt = startedAt,
            Message = "正在准备",
        };
        tasks.Insert(0, task);
        Trim(tasks);
        return task;
    }

    public static void ReportProgress(AiTaskRecord task, int current, int total, string message)
    {
        if (task.Status != AiTaskStatus.Running) return;
        task.ProgressCurrent = Math.Max(0, current);
        task.ProgressTotal = Math.Max(0, total);
        task.Message = message?.Trim() ?? string.Empty;
    }

    public static void Complete(AiTaskRecord task, string message, DateTimeOffset? now = null) =>
        Finish(task, AiTaskStatus.Completed, message, string.Empty, now);

    public static void Fail(AiTaskRecord task, Exception error, DateTimeOffset? now = null) =>
        Finish(task, AiTaskStatus.Failed, "任务失败，可重试", error.Message, now);

    public static void Cancel(AiTaskRecord task, DateTimeOffset? now = null) =>
        Finish(task, AiTaskStatus.Cancelled, "任务已取消", string.Empty, now);

    public static void Interrupt(AiTaskRecord task, string message, DateTimeOffset? now = null) =>
        Finish(task, AiTaskStatus.Interrupted, message, string.Empty, now);

    public static int RecoverInterruptedTasks(List<AiTaskRecord> tasks, DateTimeOffset? now = null)
    {
        var interrupted = 0;
        foreach (var task in tasks.Where(task => task.Status is AiTaskStatus.Running or AiTaskStatus.Queued))
        {
            Finish(task, AiTaskStatus.Interrupted, "上次退出时任务尚未完成，可重试", string.Empty, now);
            interrupted++;
        }
        return interrupted;
    }

    public static void Normalize(List<AiTaskRecord> tasks)
    {
        tasks.RemoveAll(task => task is null);
        foreach (var task in tasks)
        {
            if (string.IsNullOrWhiteSpace(task.Id)) task.Id = Guid.NewGuid().ToString("N");
            task.Parameters ??= [];
        }
        tasks.Sort((left, right) => right.CreatedAt.CompareTo(left.CreatedAt));
        Trim(tasks);
    }

    private static void Finish(
        AiTaskRecord task,
        AiTaskStatus status,
        string message,
        string error,
        DateTimeOffset? now)
    {
        task.Status = status;
        task.Message = message;
        task.Error = error;
        task.CompletedAt = now ?? DateTimeOffset.Now;
        if (task.ProgressTotal > 0 && status == AiTaskStatus.Completed)
            task.ProgressCurrent = task.ProgressTotal;
    }

    private static void Trim(List<AiTaskRecord> tasks)
    {
        if (tasks.Count > MaxHistoryCount)
            tasks.RemoveRange(MaxHistoryCount, tasks.Count - MaxHistoryCount);
    }
}
