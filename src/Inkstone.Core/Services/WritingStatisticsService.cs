using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class WritingStatisticsService
{
    public const int DefaultDailyGoal = 2000;
    public const int MinimumDailyGoal = 100;
    public const int MaximumDailyGoal = 100000;
    public const int DefaultSprintMinutes = 25;
    public const int MinimumSprintMinutes = 5;
    public const int MaximumSprintMinutes = 180;
    public const int DefaultSprintTargetWords = 500;
    public const int MaximumSprintTargetWords = 20000;

    public static int NormalizeDailyGoal(int goal) =>
        goal is >= MinimumDailyGoal and <= MaximumDailyGoal ? goal : DefaultDailyGoal;

    public static void Normalize(WritingStatistics statistics)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        statistics.DailyGoal = NormalizeDailyGoal(statistics.DailyGoal);
        statistics.Days ??= [];
        statistics.Days = statistics.Days
            .Where(day => day is not null && day.Date != default)
            .GroupBy(day => day.Date)
            .Select(group =>
            {
                var latest = group.OrderByDescending(day => day.UpdatedAt).First();
                latest.WordsWritten = Math.Max(0, group.Max(day => day.WordsWritten));
                latest.PeakWordCounts ??= [];
                latest.PeakWordCounts = group
                    .SelectMany(day => day.PeakWordCounts ?? [])
                    .GroupBy(pair => pair.Key, StringComparer.Ordinal)
                    .ToDictionary(
                        pairs => pairs.Key,
                        pairs => Math.Max(0, pairs.Max(pair => pair.Value)),
                        StringComparer.Ordinal);
                return latest;
            })
            .OrderByDescending(day => day.Date)
            .ToList();
        statistics.Sprints ??= [];
        statistics.Sprints = statistics.Sprints
            .Where(sprint => sprint is not null && sprint.StartedAt != default)
            .GroupBy(sprint => string.IsNullOrWhiteSpace(sprint.Id) ? Guid.NewGuid().ToString("N") : sprint.Id)
            .Select(group => group.OrderByDescending(sprint => sprint.EndedAt ?? sprint.StartedAt).First())
            .OrderByDescending(sprint => sprint.StartedAt)
            .Take(500)
            .ToList();
        foreach (var sprint in statistics.Sprints)
        {
            if (string.IsNullOrWhiteSpace(sprint.Id)) sprint.Id = Guid.NewGuid().ToString("N");
            sprint.ProjectId ??= string.Empty;
            sprint.ChapterId ??= string.Empty;
            sprint.TargetMinutes = NormalizeSprintMinutes(sprint.TargetMinutes);
            sprint.TargetWords = NormalizeSprintTargetWords(sprint.TargetWords);
            sprint.WordsWritten = Math.Max(0, sprint.WordsWritten);
            if (!Enum.IsDefined(sprint.Status)) sprint.Status = WritingSprintStatus.Interrupted;
            if (sprint.Status != WritingSprintStatus.Running && sprint.EndedAt is null)
                sprint.EndedAt = sprint.StartedAt;
        }
    }

    public static int RecordEdit(
        WritingStatistics statistics,
        string projectId,
        string chapterId,
        string previousContent,
        string currentContent,
        DateOnly localDate,
        DateTimeOffset updatedAt)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        statistics.DailyGoal = NormalizeDailyGoal(statistics.DailyGoal);
        statistics.Days ??= [];
        var record = statistics.Days.FirstOrDefault(day => day.Date == localDate);
        if (record is null)
        {
            record = new WritingDayRecord { Date = localDate, UpdatedAt = updatedAt };
            statistics.Days.Insert(0, record);
        }

        var key = $"{projectId}:{chapterId}";
        var previousWords = ProofreadingService.CountWords(previousContent ?? string.Empty);
        var currentWords = ProofreadingService.CountWords(currentContent ?? string.Empty);
        if (!record.PeakWordCounts.TryGetValue(key, out var previousPeak))
            previousPeak = previousWords;

        var wordsAdded = Math.Max(0, currentWords - previousPeak);
        record.PeakWordCounts[key] = Math.Max(previousPeak, currentWords);
        if (wordsAdded > 0) record.WordsWritten += wordsAdded;
        record.UpdatedAt = updatedAt;
        return wordsAdded;
    }

    public static WritingSummary GetSummary(WritingStatistics statistics, DateOnly localDate)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        statistics.DailyGoal = NormalizeDailyGoal(statistics.DailyGoal);
        statistics.Days ??= [];
        var todayWords = statistics.Days.FirstOrDefault(day => day.Date == localDate)?.WordsWritten ?? 0;
        var activeDates = statistics.Days
            .Where(day => day.WordsWritten > 0)
            .Select(day => day.Date)
            .ToHashSet();

        var streak = 0;
        var cursor = activeDates.Contains(localDate) ? localDate : localDate.AddDays(-1);
        while (activeDates.Contains(cursor))
        {
            streak++;
            cursor = cursor.AddDays(-1);
        }

        var goal = NormalizeDailyGoal(statistics.DailyGoal);
        return new WritingSummary(todayWords, goal, streak);
    }

    public static int NormalizeSprintMinutes(int value) =>
        value is >= MinimumSprintMinutes and <= MaximumSprintMinutes ? value : DefaultSprintMinutes;

    public static int NormalizeSprintTargetWords(int value) =>
        value is >= 0 and <= MaximumSprintTargetWords ? value : DefaultSprintTargetWords;

    public static WritingSprintRecord StartSprint(
        WritingStatistics statistics,
        string projectId,
        string chapterId,
        int targetMinutes,
        int targetWords,
        DateTimeOffset startedAt)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        statistics.Sprints ??= [];
        foreach (var running in statistics.Sprints.Where(item => item.Status == WritingSprintStatus.Running))
        {
            running.Status = WritingSprintStatus.Interrupted;
            running.EndedAt = startedAt;
        }

        var sprint = new WritingSprintRecord
        {
            ProjectId = projectId ?? string.Empty,
            ChapterId = chapterId ?? string.Empty,
            TargetMinutes = NormalizeSprintMinutes(targetMinutes),
            TargetWords = NormalizeSprintTargetWords(targetWords),
            StartedAt = startedAt,
        };
        statistics.Sprints.Insert(0, sprint);
        return sprint;
    }

    public static WritingSprintRecord? GetActiveSprint(WritingStatistics statistics, string? projectId = null)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        statistics.Sprints ??= [];
        return statistics.Sprints
            .Where(item => item.Status == WritingSprintStatus.Running
                && (string.IsNullOrWhiteSpace(projectId) || item.ProjectId == projectId))
            .OrderByDescending(item => item.StartedAt)
            .FirstOrDefault();
    }

    public static void RecordSprintWords(WritingStatistics statistics, string projectId, int wordsAdded)
    {
        if (wordsAdded <= 0) return;
        var sprint = GetActiveSprint(statistics, projectId);
        if (sprint is not null) sprint.WordsWritten += wordsAdded;
    }

    public static bool CompleteExpiredSprint(WritingStatistics statistics, DateTimeOffset now)
    {
        var sprint = GetActiveSprint(statistics);
        if (sprint is null || now < sprint.StartedAt.AddMinutes(sprint.TargetMinutes)) return false;
        FinishSprint(sprint, WritingSprintStatus.Completed, now);
        return true;
    }

    public static void FinishSprint(WritingSprintRecord sprint, WritingSprintStatus status, DateTimeOffset endedAt)
    {
        ArgumentNullException.ThrowIfNull(sprint);
        sprint.Status = status == WritingSprintStatus.Running ? WritingSprintStatus.Completed : status;
        sprint.EndedAt = endedAt < sprint.StartedAt ? sprint.StartedAt : endedAt;
    }

    public static WritingSprintSummary SummarizeSprint(WritingSprintRecord sprint, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sprint);
        var effectiveEnd = sprint.EndedAt ?? now;
        var elapsed = effectiveEnd - sprint.StartedAt;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        var duration = TimeSpan.FromMinutes(NormalizeSprintMinutes(sprint.TargetMinutes));
        var remaining = duration - elapsed;
        if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
        var speed = elapsed.TotalSeconds < 5
            ? 0
            : (int)Math.Round(sprint.WordsWritten * 3600d / elapsed.TotalSeconds);
        return new WritingSprintSummary(
            sprint.WordsWritten,
            sprint.TargetWords,
            elapsed,
            remaining,
            speed,
            sprint.Status);
    }

    public static IReadOnlyList<WritingHeatmapDay> GetHeatmap(
        WritingStatistics statistics,
        DateOnly endDate,
        int dayCount = 112)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        dayCount = Math.Clamp(dayCount, 7, 371);
        var wordsByDate = (statistics.Days ?? [])
            .GroupBy(day => day.Date)
            .ToDictionary(group => group.Key, group => Math.Max(0, group.Max(day => day.WordsWritten)));
        var startDate = endDate.AddDays(-(dayCount - 1));
        return Enumerable.Range(0, dayCount)
            .Select(offset =>
            {
                var date = startDate.AddDays(offset);
                return new WritingHeatmapDay(date, wordsByDate.GetValueOrDefault(date));
            })
            .ToList();
    }

    public static WritingDeadlineSummary GetDeadlineSummary(
        int currentWords,
        int targetWords,
        DateOnly? deadline,
        DateOnly today)
    {
        currentWords = Math.Max(0, currentWords);
        targetWords = Math.Max(0, targetWords);
        var remainingWords = Math.Max(0, targetWords - currentWords);
        if (deadline is null || targetWords <= 0)
            return new WritingDeadlineSummary(remainingWords, 0, 0, false, false);
        var daysRemaining = deadline.Value.DayNumber - today.DayNumber + 1;
        var overdue = daysRemaining <= 0 && remainingWords > 0;
        var dailyNeeded = remainingWords == 0
            ? 0
            : (int)Math.Ceiling(remainingWords / (double)Math.Max(1, daysRemaining));
        return new WritingDeadlineSummary(
            remainingWords,
            Math.Max(0, daysRemaining),
            dailyNeeded,
            true,
            overdue);
    }
}

public sealed record WritingSummary(int TodayWords, int DailyGoal, int CurrentStreak)
{
    public bool GoalCompleted => TodayWords >= DailyGoal;
    public double Progress => DailyGoal <= 0 ? 0 : Math.Min(1, TodayWords / (double)DailyGoal);
}

public sealed record WritingSprintSummary(
    int WordsWritten,
    int TargetWords,
    TimeSpan Elapsed,
    TimeSpan Remaining,
    int WordsPerHour,
    WritingSprintStatus Status)
{
    public double Progress => TargetWords <= 0 ? 0 : Math.Min(1, WordsWritten / (double)TargetWords);
}

public sealed record WritingHeatmapDay(DateOnly Date, int WordsWritten);

public sealed record WritingDeadlineSummary(
    int RemainingWords,
    int DaysRemaining,
    int DailyWordsNeeded,
    bool IsConfigured,
    bool IsOverdue);
