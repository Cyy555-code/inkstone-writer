using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Inkstone.Mobile.Services;

namespace Inkstone.Mobile.ViewModels;

public partial class ReviewViewModel(
    WorkspaceViewModel workspace,
    IAiConfigStore configStore,
    AiService aiService,
    ProofreadingService proofreader,
    WorkspaceOperationGate operationGate) : ObservableObject
{
    private CancellationTokenSource? _reviewCancellation;
    private string? _reviewTaskId;
    private AiConfig _config = new();
    private readonly HashSet<string> _selectedIssueIds = new(StringComparer.Ordinal);

    public ObservableCollection<ReviewIssueItem> Issues { get; } = [];
    public IReadOnlyList<ReviewFilterChoice> FilterChoices { get; } =
    [
        new("All", "全部"),
        new("Typo", "错字"),
        new("Punctuation", "标点"),
        new("Style", "表达"),
        new("AI", "AI"),
    ];

    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool canRun = true;
    [ObservableProperty] private bool canCancel;
    [ObservableProperty] private bool hasStatus;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private bool isNotConfigured = true;
    [ObservableProperty] private bool hasIssues;
    [ObservableProperty] private bool hasApplicableIssues;
    [ObservableProperty] private bool canApplySelected;
    [ObservableProperty] private bool canUndo;
    [ObservableProperty] private string activeChapterTitle = "当前章节";
    [ObservableProperty] private string chapterMeta = "0 字";
    [ObservableProperty] private string issueCountText = "暂无建议";
    [ObservableProperty] private string selectedIssueCountText = "未选择错字";
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private ReviewFilterChoice? selectedFilter;

    public async Task RefreshAsync()
    {
        if (IsBusy) return;
        await workspace.InitializeAsync();
        SelectedFilter ??= FilterChoices[0];
        try
        {
            _config = await configStore.LoadAsync();
            IsNotConfigured = !_config.IsComplete;
        }
        catch (Exception error)
        {
            _config = new AiConfig();
            IsNotConfigured = true;
            SetStatus($"读取 AI 设置失败：{error.Message}", true);
        }
        RefreshIssues();
    }

    partial void OnIsBusyChanged(bool value) => CanRun = !value;
    partial void OnSelectedFilterChanged(ReviewFilterChoice? value) => RefreshIssues();

    [RelayCommand]
    private async Task RunLocalReviewAsync()
    {
        if (IsBusy) return;
        var context = workspace.GetActiveChapterReviewContext();
        if (!ValidateContent(context)) return;

        IsBusy = true;
        try
        {
            var issues = proofreader.Review(context!.Content, workspace.ActiveProject?.ProofreadingSettings);
            if (!workspace.TryReplaceReviewIssues(context, issues))
            {
                SetStatus("正文已经变化，本次检查结果未保存。", true);
                return;
            }
            await workspace.SaveNowAsync();
            RefreshIssues();
            SetStatus(issues.Count == 0
                ? "本地检查完成，未发现明显问题。"
                : $"本地检查完成，共发现 {issues.Count} 项建议。", false);
        }
        catch (Exception error)
        {
            SetStatus($"本地检查失败：{error.Message}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task RunAiReviewAsync() => RunAiReviewCoreAsync(automatic: false);

    public Task RunAutomaticAiReviewAsync() => RunAiReviewCoreAsync(automatic: true);

    private async Task RunAiReviewCoreAsync(bool automatic)
    {
        if (IsBusy) return;
        try
        {
            _config = await configStore.LoadAsync();
            IsNotConfigured = !_config.IsComplete;
        }
        catch (Exception error)
        {
            SetStatus($"读取 AI 设置失败：{error.Message}", true);
            return;
        }
        if (IsNotConfigured)
        {
            if (!automatic) SetStatus("请先在设置页完整配置 AI 服务。", true);
            return;
        }

        var context = workspace.GetActiveChapterReviewContext();
        if (automatic)
        {
            if (context is null || string.IsNullOrWhiteSpace(context.Content)) return;
        }
        else if (!ValidateContent(context)) return;

        using var operation = operationGate.TryBeginAiOperation();
        if (operation is null)
        {
            if (!automatic)
                SetStatus("设备同步正在进行，请等待同步完成后再运行 AI 审校。", true);
            return;
        }

        var chapter = new Chapter
        {
            Id = context!.ChapterId,
            Title = context.ChapterTitle,
            Content = context.Content,
        };
        var cancellation = new CancellationTokenSource();
        _reviewCancellation = cancellation;
        var sourceProject = workspace.ActiveProject!;
        var task = AiTaskCenterService.Start(
            workspace.Library.AiTasks,
            AiTaskType.Review,
            $"{(automatic ? "自动审校" : "AI 审校")} · {context.ChapterTitle}",
            sourceProject.Id,
            context.ChapterId,
            _config,
            new Dictionary<string, string> { ["automatic"] = automatic.ToString() });
        _reviewTaskId = task.Id;
        await workspace.PersistAiTasksAsync();
        IsBusy = true;
        CanCancel = true;
        var reviewName = automatic ? "自动 AI 审校" : "AI 审校";
        var completedSegments = 0;
        var totalSegments = AiService.GetReviewStepCount(context.Content);
        var visibleIssueCount = 0;
        var reviewInvalidated = false;
        SetStatus($"{reviewName}正在准备章节…");
        var progress = new Progress<AiReviewProgress>(state =>
        {
            totalSegments = state.TotalSegments;
            var stageProgress = state.StageTotal > 1
                ? $"{state.Stage} {state.StageCurrent}/{state.StageTotal} 批"
                : state.Stage;
            var message = $"{stageProgress}（总进度 {state.CurrentSegment}/{state.TotalSegments}）";
            AiTaskCenterService.ReportProgress(task, state.CurrentSegment, state.TotalSegments, message);
            workspace.NotifyAiTasksChanged();
            SetStatus($"{reviewName}{message}…");
        });

        try
        {
            var settings = sourceProject.ProofreadingSettings;
            var localIssues = proofreader.Review(context.Content, settings);
            var streamedAiIssues = new List<ReviewIssue>();
            List<ReviewIssue> BuildVisibleIssues() => proofreader.FilterIssues(
                    context.Content,
                    localIssues.Concat(streamedAiIssues),
                    settings)
                .GroupBy(issue => (issue.Title, issue.Index, issue.Source))
                .Select(group => group.First())
                .ToList();

            bool PublishVisibleIssues()
            {
                var combined = BuildVisibleIssues();
                visibleIssueCount = combined.Count;
                if (!workspace.TryReplaceReviewIssues(context, combined)) return false;
                RefreshIssues();
                return true;
            }

            if (!PublishVisibleIssues())
            {
                AiTaskCenterService.Interrupt(task, "审校开始前正文发生修改");
                await workspace.PersistAiTasksAsync();
                SetStatus("正文已经变化，请重新运行 AI 审校。", true);
                return;
            }
            SetStatus($"本地检查已完成 · {visibleIssueCount} 项建议，AI 错别字检查正在逐句分析…");

            Task OnSegmentCompleted(AiReviewSegmentResult result)
            {
                completedSegments = result.CompletedSegments;
                totalSegments = result.TotalSegments;
                streamedAiIssues.AddRange(result.Issues);
                if (!PublishVisibleIssues())
                {
                    reviewInvalidated = true;
                    cancellation.Cancel();
                    return Task.CompletedTask;
                }

                var stageProgress = result.StageTotal > 1
                    ? $"{result.Stage} {result.StageCompleted}/{result.StageTotal} 批完成"
                    : $"{result.Stage}完成";
                var message = $"{stageProgress} · 总进度 {completedSegments}/{totalSegments} · 当前 {visibleIssueCount} 项建议";
                AiTaskCenterService.ReportProgress(task, completedSegments, totalSegments, message);
                workspace.NotifyAiTasksChanged();
                SetStatus($"{reviewName}{message}");
                return Task.CompletedTask;
            }

            _ = await aiService.ReviewAsync(
                _config,
                chapter,
                progress,
                OnSegmentCompleted,
                cancellation.Token);
            if (reviewInvalidated)
            {
                AiTaskCenterService.Interrupt(task, "正文发生修改，已停止后续审校并保留已完成结果");
                await workspace.PersistAiTasksAsync();
                SetStatus(
                    $"正文已修改，AI 审校已停止；已保留 {completedSegments}/{totalSegments} 步的 {visibleIssueCount} 项建议。",
                    true);
                return;
            }

            AiTaskCenterService.Complete(task, $"审校完成 · {visibleIssueCount} 项建议");
            await workspace.SaveNowAsync();
            workspace.NotifyAiTasksChanged();
            RefreshIssues();
            SetStatus(visibleIssueCount == 0
                ? $"{reviewName}完成，未发现明显问题。"
                : $"{reviewName}完成，共发现 {visibleIssueCount} 项建议。", false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (reviewInvalidated)
                AiTaskCenterService.Interrupt(task, "正文发生修改，已停止后续审校并保留已完成结果");
            else
                AiTaskCenterService.Cancel(task);
            await workspace.PersistAiTasksAsync();
            SetStatus(reviewInvalidated
                ? $"正文已修改，AI 审校已停止；已保留 {completedSegments}/{totalSegments} 步的 {visibleIssueCount} 项建议。"
                : $"{reviewName}已取消，已保留 {completedSegments}/{totalSegments} 步的 {visibleIssueCount} 项建议。",
                reviewInvalidated);
        }
        catch (Exception error)
        {
            AiTaskCenterService.Fail(task, error);
            await workspace.PersistAiTasksAsync();
            SetStatus(
                $"{reviewName}失败：{FriendlyError(error)}；已保留 {completedSegments}/{totalSegments} 步的 {visibleIssueCount} 项建议。",
                true);
        }
        finally
        {
            if (ReferenceEquals(_reviewCancellation, cancellation)) _reviewCancellation = null;
            if (_reviewTaskId == task.Id) _reviewTaskId = null;
            cancellation.Dispose();
            CanCancel = false;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CancelReview()
    {
        if (_reviewCancellation is null) return;
        SetStatus("正在取消审校…");
        var task = workspace.Library.AiTasks.FirstOrDefault(item => item.Id == _reviewTaskId);
        if (task is not null)
        {
            task.Message = "正在取消";
            workspace.NotifyAiTasksChanged();
        }
        _reviewCancellation.Cancel();
    }

    public bool CancelAiTask(string taskId)
    {
        if (_reviewCancellation is null || _reviewTaskId != taskId) return false;
        CancelReview();
        return true;
    }

    public async Task RetryAiTaskAsync(AiTaskRecord task)
    {
        await workspace.ActivateChapterAsync(task.ProjectId, task.ChapterId);
        await RefreshAsync();
        await RunAiReviewCoreAsync(automatic: false);
    }

    [RelayCommand]
    private async Task OpenSettingsAsync() =>
        await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/settings");

    [RelayCommand]
    private async Task OpenIssueAsync(ReviewIssueItem? item)
    {
        if (item is null) return;
        await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/write");
        if (item.Index >= 0) workspace.FocusEditorAt(item.Index);
    }

    [RelayCommand]
    private async Task ApplyIssueAsync(ReviewIssueItem? item)
    {
        if (item is null || !item.CanApply || IsBusy) return;
        var result = workspace.ApplyReviewReplacements([item.Id]);
        if (result.Success) await workspace.SaveNowAsync();
        _selectedIssueIds.Remove(item.Id);
        RefreshIssues();
        SetStatus(result.Message, !result.Success);
    }

    [RelayCommand]
    private async Task ApplySelectedAsync()
    {
        if (IsBusy || _selectedIssueIds.Count == 0) return;
        var result = workspace.ApplyReviewReplacements(_selectedIssueIds);
        if (result.Success) await workspace.SaveNowAsync();
        _selectedIssueIds.Clear();
        RefreshIssues();
        SetStatus(result.Message, !result.Success);
    }

    [RelayCommand]
    private async Task DismissIssueAsync(ReviewIssueItem? item)
    {
        if (item is null || IsBusy) return;
        if (!workspace.DismissReviewIssue(item.Id))
        {
            SetStatus("这条建议已经失效。", true);
            return;
        }
        _selectedIssueIds.Remove(item.Id);
        await workspace.SaveNowAsync();
        RefreshIssues();
        SetStatus("已忽略这条建议，重新审校后仍可能再次出现。", false);
    }

    [RelayCommand]
    private void ToggleSelectAll()
    {
        var applicable = Issues.Where(item => item.CanApply).ToArray();
        var shouldSelect = applicable.Any(item => !item.IsSelected);
        foreach (var item in applicable) item.IsSelected = shouldSelect;
    }

    [RelayCommand]
    private async Task UndoReviewEditAsync()
    {
        if (IsBusy) return;
        var result = workspace.UndoReviewReplacement();
        if (result.Success) await workspace.SaveNowAsync();
        _selectedIssueIds.Clear();
        RefreshIssues();
        SetStatus(result.Message, !result.Success);
    }

    private bool ValidateContent(ActiveChapterReviewContext? context)
    {
        if (context is not null && !string.IsNullOrWhiteSpace(context.Content)) return true;
        SetStatus("当前章节还没有正文，写入内容后再运行审校。", true);
        return false;
    }

    private void RefreshIssues()
    {
        var context = workspace.GetActiveChapterReviewContext();
        Issues.Clear();
        HasApplicableIssues = false;
        if (context is null)
        {
            ActiveChapterTitle = "当前章节";
            ChapterMeta = "0 字";
        }
        else
        {
            ActiveChapterTitle = context.ChapterTitle;
            ChapterMeta = $"{ProofreadingService.CountWords(context.Content):N0} 字";
            var pendingIssues = context.ExistingIssues
                .Where(issue => issue.Decision == ReviewIssueDecision.Pending)
                .ToList();
            var applicableIds = pendingIssues
                .Where(issue => ReviewBatchReplacementService.CanReplaceTypo(context.Content, issue))
                .Select(issue => issue.Id)
                .ToHashSet(StringComparer.Ordinal);
            _selectedIssueIds.IntersectWith(applicableIds);

            var filter = SelectedFilter?.Value ?? "All";
            foreach (var issue in pendingIssues.Where(issue => filter switch
            {
                "Typo" => issue.Type == ReviewIssueType.Typo,
                "Punctuation" => issue.Type == ReviewIssueType.Punctuation,
                "Style" => issue.Type == ReviewIssueType.Style,
                "AI" => issue.Source == "ai",
                _ => true,
            }))
            {
                Issues.Add(new ReviewIssueItem(
                    issue,
                    applicableIds.Contains(issue.Id),
                    _selectedIssueIds.Contains(issue.Id),
                    OnIssueSelectionChanged));
            }

            HasApplicableIssues = applicableIds.Count > 0;
        }

        var totalCount = context?.ExistingIssues.Count(issue => issue.Decision == ReviewIssueDecision.Pending) ?? 0;
        HasIssues = totalCount > 0;
        IssueCountText = HasIssues ? $"{totalCount} 项建议" : "暂无建议";
        CanUndo = workspace.CanUndoReviewReplacement();
        UpdateSelectionState();
    }

    private void OnIssueSelectionChanged(ReviewIssueItem item)
    {
        if (item.IsSelected)
            _selectedIssueIds.Add(item.Id);
        else
            _selectedIssueIds.Remove(item.Id);
        UpdateSelectionState();
    }

    private void UpdateSelectionState()
    {
        CanApplySelected = _selectedIssueIds.Count > 0;
        SelectedIssueCountText = CanApplySelected
            ? $"已选择 {_selectedIssueIds.Count} 处"
            : "未选择错字";
    }

    private void SetStatus(string message, bool isError = false)
    {
        StatusMessage = message;
        HasError = isError;
        HasStatus = true;
    }

    private static string FriendlyError(Exception error) => error is TaskCanceledException
        ? "请求已取消。"
        : error.Message;
}

public partial class ReviewIssueItem : ObservableObject
{
    private readonly Action<ReviewIssueItem> _selectionChanged;

    public ReviewIssueItem(
        ReviewIssue issue,
        bool canApply,
        bool isSelected,
        Action<ReviewIssueItem> selectionChanged)
    {
        Issue = issue;
        CanApply = canApply;
        _selectionChanged = selectionChanged;
        this.isSelected = isSelected;
    }

    internal ReviewIssue Issue { get; }
    public string Id => Issue.Id;
    public bool CanApply { get; }
    [ObservableProperty] private bool isSelected;

    partial void OnIsSelectedChanged(bool value) => _selectionChanged(this);

    public string Title => Issue.Title;
    public string Message => Issue.Message;
    public string TypeKey => Issue.Type.ToString();
    public string TypeLabel => Issue.Type switch
    {
        ReviewIssueType.Typo => "疑似错字",
        ReviewIssueType.Punctuation => "标点问题",
        _ => "表达建议",
    };
    public string SourceLabel => Issue.Source == "ai" ? "AI" : "本地";
    public string SuggestionText => $"建议：{Issue.Suggestion}";
    public string ExcerptText => $"原文：{Issue.Excerpt}";
    public bool HasSuggestion => !string.IsNullOrWhiteSpace(Issue.Suggestion);
    public bool HasExcerpt => !string.IsNullOrWhiteSpace(Issue.Excerpt);
    public int Index => Issue.Index;
}

public sealed record ReviewFilterChoice(string Value, string Label);
