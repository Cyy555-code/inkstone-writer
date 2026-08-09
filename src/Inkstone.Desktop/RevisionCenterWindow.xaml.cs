using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public partial class RevisionCenterWindow : Window
{
    private readonly Chapter _chapter;
    private readonly int _selectionStart;
    private readonly int _selectionLength;
    private bool _refreshing;

    public RevisionCenterWindow(Chapter chapter, int selectionStart = 0, int selectionLength = 0)
    {
        _chapter = chapter ?? throw new ArgumentNullException(nameof(chapter));
        _selectionStart = Math.Clamp(selectionStart, 0, chapter.Content.Length);
        _selectionLength = Math.Clamp(selectionLength, 0, chapter.Content.Length - _selectionStart);
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Opacity = 0;
            BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = (IEasingFunction)FindResource("InterfaceEase"),
            });
        };
        RefreshAll();
    }

    public event EventHandler? Changed;
    public event EventHandler? LocateRequested;

    public int LocateStart { get; private set; }
    public int LocateLength { get; private set; }
    public bool HasLocateRequest { get; private set; }

    private void RefreshAll()
    {
        _refreshing = true;
        try
        {
            ChapterContextText.Text = $"{_chapter.Title} · {ProofreadingService.CountWords(_chapter.Content):N0} 字";
            var selection = _selectionLength > 0 && _selectionStart < _chapter.Content.Length
                ? _chapter.Content.Substring(_selectionStart, Math.Min(_selectionLength, _chapter.Content.Length - _selectionStart))
                : string.Empty;
            SelectionQuoteText.Text = selection.Length > 0 ? $"“{TrimForDisplay(selection, 120)}”" : "请先在正文中选择一段文字，再打开修订中心。";
            SelectionQuoteBorder.Background = selection.Length > 0 ? (Brush)FindResource("TealSoftBrush") : (Brush)FindResource("PaperSoftBrush");
            SelectionQuoteText.Foreground = selection.Length > 0 ? (Brush)FindResource("TealBrush") : (Brush)FindResource("InkFaintBrush");

            RefreshAnnotations();
            RefreshTasks();
            RefreshSnapshots();
            RefreshSummary();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void RefreshAnnotations()
    {
        var filter = (AnnotationFilterCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() ?? "Active";
        var annotations = (_chapter.Annotations ?? [])
            .Where(annotation => filter switch
            {
                "All" => true,
                "Resolved" => annotation.Status == AnnotationStatus.Resolved,
                _ => annotation.Status != AnnotationStatus.Resolved,
            })
            .Select(annotation => new AnnotationListItem(annotation, _chapter.Content))
            .ToList();
        AnnotationList.ItemsSource = annotations;
        AnnotationCountText.Text = $"{(_chapter.Annotations ?? []).Count} 条批注 · {(_chapter.Annotations ?? []).Count(item => item.Status != AnnotationStatus.Resolved)} 条待处理";
        AnnotationEmptyText.Visibility = annotations.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshTasks()
    {
        var filter = (TaskFilterCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() ?? "Active";
        var tasks = (_chapter.RevisionTasks ?? [])
            .Where(task => filter switch
            {
                "All" => true,
                "Done" => task.Status == RevisionTaskStatus.Done,
                _ => task.Status is RevisionTaskStatus.Todo or RevisionTaskStatus.InProgress,
            })
            .Select(task => new RevisionTaskListItem(task))
            .ToList();
        TaskList.ItemsSource = tasks;
        TaskCountText.Text = $"修订任务 · {(_chapter.RevisionTasks ?? []).Count(item => item.Status is RevisionTaskStatus.Todo or RevisionTaskStatus.InProgress)} 条待处理";
        TaskEmptyText.Visibility = tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshSnapshots()
    {
        var selectedId = (SnapshotList.SelectedItem as SnapshotListItem)?.Id;
        var items = (_chapter.Snapshots ?? []).OrderByDescending(snapshot => snapshot.CreatedAt).Select(snapshot => new SnapshotListItem(snapshot)).ToList();
        SnapshotList.ItemsSource = items;
        SnapshotList.SelectedItem = items.FirstOrDefault(item => item.Id == selectedId);
        if (SnapshotList.SelectedItem is SnapshotListItem selected) ShowSnapshotComparison(selected.Snapshot);
        else ClearSnapshotComparison();
        DeleteSnapshotButton.IsEnabled = SnapshotList.SelectedItem is not null;
        RestoreSnapshotButton.IsEnabled = SnapshotList.SelectedItem is not null;
    }

    private void RefreshSummary()
    {
        var openAnnotations = (_chapter.Annotations ?? []).Count(annotation => annotation.Status != AnnotationStatus.Resolved);
        var activeTasks = (_chapter.RevisionTasks ?? []).Count(task => task.Status is RevisionTaskStatus.Todo or RevisionTaskStatus.InProgress);
        RevisionSummaryText.Text = $"{openAnnotations} 条批注 · {activeTasks} 项任务 · {(_chapter.Snapshots ?? []).Count} 个版本";
    }

    private void AddAnnotation_Click(object sender, RoutedEventArgs e)
    {
        var note = AnnotationNoteBox.Text.Trim();
        if (_selectionLength == 0 || _selectionStart >= _chapter.Content.Length)
        {
            AnnotationInputStatusText.Text = "请先从正文选择需要标记的文字。";
            return;
        }
        if (note.Length == 0)
        {
            AnnotationInputStatusText.Text = "请填写批注内容。";
            AnnotationNoteBox.Focus();
            return;
        }

        var color = (AnnotationColorCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() ?? "Teal";
        if (ChapterAnnotationService.Add(_chapter, _selectionStart, _selectionLength, note, color) is null) return;
        AnnotationNoteBox.Clear();
        AnnotationInputStatusText.Text = "批注已添加，正文高亮会立即保留。";
        NotifyChanged();
    }

    private void LocateAnnotation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button) return;
        var annotation = (_chapter.Annotations ?? []).FirstOrDefault(item => item.Id == button.Tag?.ToString());
        if (annotation is null) return;
        LocateStart = Math.Max(0, annotation.Start);
        LocateLength = Math.Max(0, annotation.Length);
        HasLocateRequest = true;
        LocateRequested?.Invoke(this, EventArgs.Empty);
        DialogResult = true;
    }

    private void ToggleAnnotation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button) return;
        var annotation = (_chapter.Annotations ?? []).FirstOrDefault(item => item.Id == button.Tag?.ToString());
        if (annotation is null) return;
        ChapterAnnotationService.SetStatus(_chapter, annotation.Id, annotation.Status == AnnotationStatus.Resolved ? AnnotationStatus.Open : AnnotationStatus.Resolved);
        NotifyChanged();
    }

    private void AnnotationToTask_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button) return;
        var annotation = (_chapter.Annotations ?? []).FirstOrDefault(item => item.Id == button.Tag?.ToString());
        if (annotation is null) return;
        var title = annotation.Note.Length > 0 ? annotation.Note : $"处理：{annotation.Quote}";
        RevisionTaskService.Add(_chapter, title, annotation.Note, annotation.Start, annotation.Length, RevisionTaskPriority.Normal, annotation.Id);
        NotifyChanged();
        WindowStatusText.Text = "已转为修订任务。";
    }

    private void DeleteAnnotation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button) return;
        if (ChapterAnnotationService.Remove(_chapter, button.Tag?.ToString() ?? string.Empty)) NotifyChanged();
    }

    private void AddTask_Click(object sender, RoutedEventArgs e)
    {
        var title = TaskTitleBox.Text.Trim();
        if (title.Length == 0)
        {
            WindowStatusText.Text = "请填写修订任务标题。";
            TaskTitleBox.Focus();
            return;
        }
        var priority = Enum.TryParse<RevisionTaskPriority>((TaskPriorityCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString(), out var parsed)
            ? parsed : RevisionTaskPriority.Normal;
        RevisionTaskService.Add(_chapter, title, TaskNoteBox.Text, priority: priority);
        TaskTitleBox.Clear();
        TaskNoteBox.Clear();
        NotifyChanged();
    }

    private void AdvanceTask_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button) return;
        var task = (_chapter.RevisionTasks ?? []).FirstOrDefault(item => item.Id == button.Tag?.ToString());
        if (task is null) return;
        var next = task.Status switch
        {
            RevisionTaskStatus.Todo => RevisionTaskStatus.InProgress,
            RevisionTaskStatus.InProgress => RevisionTaskStatus.Done,
            _ => RevisionTaskStatus.Todo,
        };
        RevisionTaskService.SetStatus(_chapter, task.Id, next);
        NotifyChanged();
    }

    private void DeleteTask_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button) return;
        if (RevisionTaskService.Remove(_chapter, button.Tag?.ToString() ?? string.Empty)) NotifyChanged();
    }

    private void CreateSnapshot_Click(object sender, RoutedEventArgs e)
    {
        ChapterSnapshotService.CreateAndAdd(_chapter, SnapshotNameBox.Text);
        SnapshotNameBox.Clear();
        NotifyChanged();
        WindowStatusText.Text = "当前正文已保存为快照。";
    }

    private void SnapshotList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        if (SnapshotList.SelectedItem is SnapshotListItem selected) ShowSnapshotComparison(selected.Snapshot);
        else ClearSnapshotComparison();
        DeleteSnapshotButton.IsEnabled = SnapshotList.SelectedItem is not null;
        RestoreSnapshotButton.IsEnabled = SnapshotList.SelectedItem is not null;
    }

    private void ShowSnapshotComparison(ChapterSnapshot snapshot)
    {
        var comparison = ChapterSnapshotService.Compare(snapshot, _chapter);
        SnapshotSummaryText.Text = comparison.IsIdentical
            ? $"{snapshot.Name} · 当前正文与快照一致"
            : $"{snapshot.Name} · 删除 {comparison.RemovedLength} 字 · 新增 {comparison.AddedLength} 字";
        SnapshotRemovedText.Text = string.IsNullOrEmpty(comparison.RemovedText) ? "没有删除或替换内容" : comparison.RemovedText;
        SnapshotAddedText.Text = string.IsNullOrEmpty(comparison.AddedText) ? "没有新增或替换内容" : comparison.AddedText;
    }

    private void ClearSnapshotComparison()
    {
        SnapshotSummaryText.Text = "选择一个快照查看与当前正文的差异。";
        SnapshotRemovedText.Text = "";
        SnapshotAddedText.Text = "";
    }

    private void DeleteSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (SnapshotList.SelectedItem is not SnapshotListItem selected) return;
        _chapter.Snapshots.RemoveAll(snapshot => snapshot.Id == selected.Id);
        NotifyChanged();
    }

    private void RestoreSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (SnapshotList.SelectedItem is not SnapshotListItem selected) return;
        var current = ChapterSnapshotService.CreateAndAdd(_chapter, $"恢复前 · {DateTime.Now:MM-dd HH:mm}");
        var previousContent = _chapter.Content;
        _chapter.Title = selected.Snapshot.Title;
        _chapter.Content = selected.Snapshot.Content;
        ChapterAnnotationService.RebaseAfterEdit(_chapter, previousContent, _chapter.Content);
        NotifyChanged();
        WindowStatusText.Text = $"已恢复“{selected.Name}”，恢复前版本已自动保存。";
    }

    private void AnnotationFilter_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (IsInitialized && !_refreshing) RefreshAnnotations();
    }

    private void TaskFilter_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (IsInitialized && !_refreshing) RefreshTasks();
    }

    private void RevisionTabs_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (IsInitialized && !_refreshing) RefreshAll();
    }

    private void NotifyChanged()
    {
        RefreshAll();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string TrimForDisplay(string value, int maxLength) => value.Length <= maxLength ? value : value[..maxLength] + "…";
}

public sealed class AnnotationListItem
{
    public AnnotationListItem(ChapterAnnotation annotation, string content)
    {
        Annotation = annotation;
        Id = annotation.Id;
        Quote = string.IsNullOrWhiteSpace(annotation.Quote) ? "正文已修改，待重新定位" : annotation.Quote;
        Note = string.IsNullOrWhiteSpace(annotation.Note) ? "未填写批注内容" : annotation.Note;
        StatusLabel = annotation.Status switch
        {
            AnnotationStatus.Resolved => "已解决",
            AnnotationStatus.NeedsReview => "需要复核",
            _ => "待处理",
        };
        AccentBrush = annotation.Color switch
        {
            "Amber" => new SolidColorBrush(Color.FromRgb(155, 104, 28)),
            "Accent" => new SolidColorBrush(Color.FromRgb(201, 79, 66)),
            _ => new SolidColorBrush(Color.FromRgb(32, 117, 107)),
        };
        Meta = annotation.Length == 0
            ? "正文已覆盖批注范围 · 请重新选择文字"
            : $"第 {annotation.Start + 1} 字起 · {annotation.Length} 字 · {annotation.UpdatedAt:MM-dd HH:mm}";
    }

    public ChapterAnnotation Annotation { get; }
    public string Id { get; }
    public string Quote { get; }
    public string Note { get; }
    public string StatusLabel { get; }
    public string Meta { get; }
    public Brush AccentBrush { get; }
}

public sealed class RevisionTaskListItem
{
    public RevisionTaskListItem(RevisionTask task)
    {
        Task = task;
        Id = task.Id;
        Title = task.Title;
        Note = task.Note;
        StatusLabel = task.Status switch
        {
            RevisionTaskStatus.InProgress => "进行中",
            RevisionTaskStatus.Done => "已完成",
            RevisionTaskStatus.Dismissed => "已忽略",
            _ => "待处理",
        };
        NextActionLabel = task.Status switch
        {
            RevisionTaskStatus.Todo => "开始",
            RevisionTaskStatus.InProgress => "完成",
            _ => "重新打开",
        };
        (AccentBrush, SoftBrush) = task.Priority switch
        {
            RevisionTaskPriority.High => (new SolidColorBrush(Color.FromRgb(201, 79, 66)), new SolidColorBrush(Color.FromRgb(255, 241, 239))),
            RevisionTaskPriority.Low => (new SolidColorBrush(Color.FromRgb(135, 144, 138)), new SolidColorBrush(Color.FromRgb(244, 245, 243))),
            _ => (new SolidColorBrush(Color.FromRgb(155, 104, 28)), new SolidColorBrush(Color.FromRgb(255, 246, 228))),
        };
        Meta = task.Start >= 0 ? $"正文第 {task.Start + 1} 字起 · {PriorityLabel(task.Priority)}" : PriorityLabel(task.Priority);
    }

    public RevisionTask Task { get; }
    public string Id { get; }
    public string Title { get; }
    public string Note { get; }
    public string StatusLabel { get; }
    public string NextActionLabel { get; }
    public string Meta { get; }
    public Brush AccentBrush { get; }
    public Brush SoftBrush { get; }

    private static string PriorityLabel(RevisionTaskPriority priority) => priority switch
    {
        RevisionTaskPriority.High => "高优先级",
        RevisionTaskPriority.Low => "低优先级",
        _ => "普通优先级",
    };
}

public sealed class SnapshotListItem
{
    public SnapshotListItem(ChapterSnapshot snapshot)
    {
        Snapshot = snapshot;
        Id = snapshot.Id;
        Name = snapshot.Name;
        Meta = $"{snapshot.CreatedAt:MM月dd日 HH:mm} · {snapshot.WordCount:N0} 字";
    }

    public ChapterSnapshot Snapshot { get; }
    public string Id { get; }
    public string Name { get; }
    public string Meta { get; }
}
