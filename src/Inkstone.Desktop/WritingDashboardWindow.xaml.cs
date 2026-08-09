using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public enum WritingSprintCommand { None, Start, Stop }

public partial class WritingDashboardWindow : Window
{
    private readonly WritingStatistics _statistics;
    private readonly ProjectDocument _project;
    private readonly DateOnly _today;
    private readonly DateTimeOffset _now;
    private readonly int _currentWords;

    public WritingDashboardWindow(WritingStatistics statistics, ProjectDocument project, DateOnly today, DateTimeOffset now)
    {
        InitializeComponent();
        _statistics = statistics;
        _project = project;
        _today = today;
        _now = now;
        _currentWords = project.Chapters.Sum(chapter => ProofreadingService.CountWords(chapter.Content));
        var summary = WritingStatisticsService.GetSummary(statistics, today);
        DailyGoalBox.Text = summary.DailyGoal.ToString();
        TargetWordCountBox.Text = project.Profile.TargetWordCount > 0 ? project.Profile.TargetWordCount.ToString() : string.Empty;
        DeadlinePicker.SelectedDate = project.Profile.Deadline is { } deadline ? deadline.ToDateTime(TimeOnly.MinValue) : null;
        TodayProgressBar.Maximum = Math.Max(1, summary.DailyGoal);
        TodayProgressBar.Value = Math.Min(summary.TodayWords, summary.DailyGoal);
        TodayProgressText.Text = $"今日新增 {summary.TodayWords:N0} 字 · 连续 {summary.CurrentStreak} 天";
        TodaySummaryText.Text = $"{summary.TodayWords:N0} / {summary.DailyGoal:N0} 字";
        HeaderMetaText.Text = $"《{project.Title}》 · {_currentWords:N0} 字";
        RefreshDeadline();
        RefreshSprint();
        RefreshHeatmap();
        TargetWordCountBox.TextChanged += (_, _) => RefreshDeadline();
        DeadlinePicker.SelectedDateChanged += (_, _) => RefreshDeadline();
    }

    public int ResultDailyGoal { get; private set; }
    public int ResultTargetWordCount { get; private set; }
    public DateOnly? ResultDeadline { get; private set; }
    public WritingSprintCommand SprintCommand { get; private set; }
    public int SprintMinutes { get; private set; }
    public int SprintTargetWords { get; private set; }

    private void RefreshDeadline()
    {
        _ = int.TryParse(TargetWordCountBox.Text.Trim(), out var target);
        var deadline = DeadlinePicker.SelectedDate is { } value ? DateOnly.FromDateTime(value) : (DateOnly?)null;
        var summary = WritingStatisticsService.GetDeadlineSummary(_currentWords, target, deadline, _today);
        if (!summary.IsConfigured)
        {
            DeadlineTitleText.Text = "尚未设置完整目标";
            DeadlineMetaText.Text = "填写目标字数和完成日期后，将显示每天需要完成的字数。";
        }
        else if (summary.RemainingWords == 0)
        {
            DeadlineTitleText.Text = "目标已完成";
            DeadlineMetaText.Text = $"当前字数 {_currentWords:N0}，已达到设定目标。";
        }
        else if (summary.IsOverdue)
        {
            DeadlineTitleText.Text = "截止日期已到";
            DeadlineMetaText.Text = $"还差 {summary.RemainingWords:N0} 字，请调整完成日期。";
        }
        else
        {
            DeadlineTitleText.Text = $"每天 {summary.DailyWordsNeeded:N0} 字";
            DeadlineMetaText.Text = $"剩余 {summary.RemainingWords:N0} 字 · {summary.DaysRemaining} 天";
        }
    }

    private void RefreshSprint()
    {
        var active = WritingStatisticsService.GetActiveSprint(_statistics, _project.Id);
        ActiveSprintPanel.Visibility = active is null ? Visibility.Collapsed : Visibility.Visible;
        StartSprintButton.Visibility = active is null ? Visibility.Visible : Visibility.Collapsed;
        StopSprintButton.Visibility = active is null ? Visibility.Collapsed : Visibility.Visible;
        if (active is not null)
        {
            var summary = WritingStatisticsService.SummarizeSprint(active, _now);
            ActiveSprintTitleText.Text = $"{summary.Remaining:mm\\:ss} · {summary.WordsWritten:N0} 字";
            ActiveSprintMetaText.Text = $"实时速度 {summary.WordsPerHour:N0} 字/小时 · 目标 {summary.TargetWords:N0} 字";
            ActiveSprintProgressBar.Maximum = Math.Max(1, summary.TargetWords);
            ActiveSprintProgressBar.Value = Math.Min(summary.WordsWritten, Math.Max(1, summary.TargetWords));
        }

        SprintHistoryList.ItemsSource = _statistics.Sprints
            .Where(item => item.Status != WritingSprintStatus.Running)
            .OrderByDescending(item => item.StartedAt)
            .Take(8)
            .Select(item =>
            {
                var summary = WritingStatisticsService.SummarizeSprint(item, item.EndedAt ?? _now);
                var state = item.Status switch
                {
                    WritingSprintStatus.Completed => "已完成",
                    WritingSprintStatus.Cancelled => "已结束",
                    _ => "已中断",
                };
                return new SprintHistoryItem(
                    $"{item.StartedAt.ToLocalTime():MM-dd HH:mm} · {state}",
                    $"{summary.WordsWritten:N0} / {summary.TargetWords:N0} 字 · {summary.Elapsed.TotalMinutes:0} 分钟",
                    $"{summary.WordsPerHour:N0} 字/时");
            })
            .ToList();
    }

    private void RefreshHeatmap()
    {
        var today = _today;
        var currentWeekSunday = today.AddDays(-(int)today.DayOfWeek);
        var start = currentWeekSunday.AddDays(-15 * 7);
        var end = currentWeekSunday.AddDays(6);
        var byDate = WritingStatisticsService.GetHeatmap(_statistics, end, 112).ToDictionary(item => item.Date);
        var maximum = Math.Max(1, byDate.Values.Max(item => item.WordsWritten));
        var cells = new List<HeatmapCell>();
        for (var weekday = 0; weekday < 7; weekday++)
        for (var week = 0; week < 16; week++)
        {
            var date = start.AddDays(week * 7 + weekday);
            var words = byDate.GetValueOrDefault(date)?.WordsWritten ?? 0;
            cells.Add(new HeatmapCell(HeatmapBrush(words, maximum, date > today), $"{date:yyyy-MM-dd} · {words:N0} 字"));
        }
        HeatmapItems.ItemsSource = cells;
        var activeDays = byDate.Values.Count(item => item.Date <= today && item.WordsWritten > 0);
        var totalWords = byDate.Values.Where(item => item.Date <= today).Sum(item => item.WordsWritten);
        HeatmapSummaryText.Text = $"16 周内写作 {activeDays} 天 · 新增 {totalWords:N0} 字";
    }

    private static Brush HeatmapBrush(int words, int maximum, bool future)
    {
        if (future) return new SolidColorBrush(Color.FromRgb(247, 248, 247));
        if (words <= 0) return new SolidColorBrush(Color.FromRgb(237, 240, 237));
        var ratio = words / (double)maximum;
        return ratio switch
        {
            >= 0.7 => new SolidColorBrush(Color.FromRgb(40, 123, 105)),
            >= 0.4 => new SolidColorBrush(Color.FromRgb(80, 151, 135)),
            >= 0.18 => new SolidColorBrush(Color.FromRgb(117, 179, 164)),
            _ => new SolidColorBrush(Color.FromRgb(205, 228, 222)),
        };
    }

    private void StartSprint_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadSettings(out var minutes, out var targetWords)) return;
        SprintMinutes = minutes;
        SprintTargetWords = targetWords;
        SprintCommand = WritingSprintCommand.Start;
        DialogResult = true;
    }

    private void StopSprint_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadSettings(out _, out _)) return;
        SprintCommand = WritingSprintCommand.Stop;
        DialogResult = true;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadSettings(out _, out _)) return;
        SprintCommand = WritingSprintCommand.None;
        DialogResult = true;
    }

    private bool TryReadSettings(out int sprintMinutes, out int sprintTarget)
    {
        sprintTarget = 0;
        sprintMinutes = int.TryParse((SprintMinutesCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var minutes)
            ? minutes
            : WritingStatisticsService.DefaultSprintMinutes;
        if (!int.TryParse(DailyGoalBox.Text.Trim(), out var dailyGoal)
            || dailyGoal is < WritingStatisticsService.MinimumDailyGoal or > WritingStatisticsService.MaximumDailyGoal)
        {
            StatusText.Text = $"每日目标需要设置为 {WritingStatisticsService.MinimumDailyGoal:N0} 到 {WritingStatisticsService.MaximumDailyGoal:N0} 字。";
            return false;
        }
        if (!int.TryParse(SprintTargetBox.Text.Trim(), out sprintTarget)
            || sprintTarget is < 0 or > WritingStatisticsService.MaximumSprintTargetWords)
        {
            StatusText.Text = $"冲刺目标需要设置为 0 到 {WritingStatisticsService.MaximumSprintTargetWords:N0} 字。";
            return false;
        }
        var targetText = TargetWordCountBox.Text.Trim();
        if (targetText.Length > 0
            && (!int.TryParse(targetText, out var targetWords) || targetWords is < 0 or > NovelProfile.MaxTargetWordCount))
        {
            StatusText.Text = $"全书目标需要设置为 0 到 {NovelProfile.MaxTargetWordCount:N0} 字。";
            return false;
        }
        ResultDailyGoal = dailyGoal;
        ResultTargetWordCount = targetText.Length == 0 ? 0 : int.Parse(targetText);
        ResultDeadline = DeadlinePicker.SelectedDate is { } value ? DateOnly.FromDateTime(value) : null;
        return true;
    }
}

public sealed record HeatmapCell(Brush Brush, string Tooltip);
public sealed record SprintHistoryItem(string Title, string Meta, string Speed);
