using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public partial class WritingGoalWindow : Window
{
    private bool _isLoading = true;

    public WritingGoalWindow(WritingSummary summary, DateOnly localDate)
    {
        InitializeComponent();
        TodayWordsText.Text = summary.TodayWords.ToString("N0");
        CurrentGoalText.Text = summary.DailyGoal.ToString("N0");
        StreakText.Text = summary.CurrentStreak.ToString(CultureInfo.InvariantCulture);
        DateText.Text = localDate.ToString("yyyy年M月d日 dddd", CultureInfo.GetCultureInfo("zh-CN"));
        GoalProgressBar.Maximum = Math.Max(1, summary.DailyGoal);
        GoalProgressBar.Value = Math.Min(summary.TodayWords, summary.DailyGoal);
        ProgressText.Text = $"{summary.Progress:P0}";
        DailyGoalBox.Text = summary.DailyGoal.ToString(CultureInfo.InvariantCulture);
        SelectMatchingPreset(summary.DailyGoal);
        _isLoading = false;
        ValidateGoal();
    }

    public int ResultDailyGoal { get; private set; }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = (IEasingFunction)FindResource("InterfaceEase"),
        });
        DailyGoalBox.Focus();
        DailyGoalBox.SelectAll();
    }

    private void DailyGoalBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        ValidateGoal();
        if (int.TryParse(DailyGoalBox.Text, out var goal)) SelectMatchingPreset(goal);
    }

    private void GoalPreset_Checked(object sender, RoutedEventArgs e)
    {
        if (_isLoading || sender is not RadioButton { Tag: string value }) return;
        DailyGoalBox.Text = value;
        DailyGoalBox.CaretIndex = DailyGoalBox.Text.Length;
    }

    private void DecreaseGoal_Click(object sender, RoutedEventArgs e) => AdjustGoal(-100);

    private void IncreaseGoal_Click(object sender, RoutedEventArgs e) => AdjustGoal(100);

    private void AdjustGoal(int delta)
    {
        var current = int.TryParse(DailyGoalBox.Text, out var parsed)
            ? parsed
            : WritingStatisticsService.DefaultDailyGoal;
        DailyGoalBox.Text = Math.Clamp(
            current + delta,
            WritingStatisticsService.MinimumDailyGoal,
            WritingStatisticsService.MaximumDailyGoal).ToString(CultureInfo.InvariantCulture);
        DailyGoalBox.CaretIndex = DailyGoalBox.Text.Length;
    }

    private bool ValidateGoal()
    {
        var valid = int.TryParse(DailyGoalBox.Text.Trim(), out var goal)
            && goal is >= WritingStatisticsService.MinimumDailyGoal and <= WritingStatisticsService.MaximumDailyGoal;
        ValidationText.Text = valid
            ? string.Empty
            : $"目标需要设置为 {WritingStatisticsService.MinimumDailyGoal:N0}–{WritingStatisticsService.MaximumDailyGoal:N0} 字。";
        SaveButton.IsEnabled = valid;
        return valid;
    }

    private void SelectMatchingPreset(int goal)
    {
        _isLoading = true;
        foreach (var preset in new[] { Goal1000Preset, Goal2000Preset, Goal3000Preset, Goal5000Preset })
            preset.IsChecked = int.TryParse(preset.Tag?.ToString(), out var value) && value == goal;
        _isLoading = false;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateGoal()) return;
        ResultDailyGoal = int.Parse(DailyGoalBox.Text.Trim(), CultureInfo.InvariantCulture);
        DialogResult = true;
    }
}
