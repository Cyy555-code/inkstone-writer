using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Inkstone.Mobile.Services;

namespace Inkstone.Mobile.ViewModels;

public partial class AiTaskCenterViewModel : ObservableObject
{
    private readonly WorkspaceViewModel _workspace;
    private readonly ReviewViewModel _review;
    private readonly WorkspaceToolsViewModel _tools;
    private readonly IMobileDialogService _dialogs;

    public AiTaskCenterViewModel(
        WorkspaceViewModel workspace,
        ReviewViewModel review,
        WorkspaceToolsViewModel tools,
        IMobileDialogService dialogs)
    {
        _workspace = workspace;
        _review = review;
        _tools = tools;
        _dialogs = dialogs;
        _workspace.AiTasksChanged += (_, _) => MainThread.BeginInvokeOnMainThread(Refresh);
        _workspace.WorkspaceChanged += (_, _) => MainThread.BeginInvokeOnMainThread(Refresh);
    }

    public ObservableCollection<AiTaskToolItem> Tasks { get; } = [];
    public IReadOnlyList<AiTaskFilterChoice> FilterChoices { get; } =
    [
        new("all", "全部任务"),
        new("running", "进行中"),
        new("retryable", "失败 / 中断"),
        new("completed", "已完成"),
    ];

    [ObservableProperty] private AiTaskFilterChoice? selectedFilter;
    [ObservableProperty] private bool hasTasks;
    [ObservableProperty] private bool hasStatus;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private string taskSummary = "暂无任务";

    partial void OnSelectedFilterChanged(AiTaskFilterChoice? value) => Refresh();

    public async Task InitializeAsync()
    {
        await _workspace.InitializeAsync();
        SelectedFilter ??= FilterChoices[0];
        Refresh();
    }

    public void Refresh()
    {
        var filter = SelectedFilter?.Value ?? "all";
        var source = _workspace.Library.AiTasks
            .Where(task => filter switch
            {
                "running" => task.Status is AiTaskStatus.Running or AiTaskStatus.Queued,
                "retryable" => task.Status is AiTaskStatus.Failed or AiTaskStatus.Interrupted or AiTaskStatus.Cancelled,
                "completed" => task.Status == AiTaskStatus.Completed,
                _ => true,
            })
            .OrderByDescending(task => task.CreatedAt)
            .ToList();

        Tasks.Clear();
        foreach (var task in source) Tasks.Add(new AiTaskToolItem(task, _workspace.Library));
        HasTasks = Tasks.Count > 0;
        var running = _workspace.Library.AiTasks.Count(task =>
            task.Status is AiTaskStatus.Running or AiTaskStatus.Queued);
        TaskSummary = running > 0
            ? $"{running} 项进行中 · 共 {_workspace.Library.AiTasks.Count} 项"
            : $"共 {_workspace.Library.AiTasks.Count} 项历史记录";
    }

    [RelayCommand]
    private async Task OpenTaskAsync(AiTaskToolItem? item)
    {
        if (item is null) return;
        var task = item.Record;
        var project = _workspace.Library.Projects.FirstOrDefault(entry => entry.Id == task.ProjectId);
        if (project is null)
        {
            SetStatus("原作品已不存在，无法打开任务位置。", true);
            return;
        }

        var chapterId = project.Chapters.Any(chapter => chapter.Id == task.ChapterId)
            ? task.ChapterId
            : project.ActiveChapterId;
        await _workspace.ActivateChapterAsync(project.Id, chapterId);
        switch (task.Type)
        {
            case AiTaskType.Review:
                await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/review");
                break;
            case AiTaskType.Outline:
                _tools.ShowOutlineSection();
                await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/tools");
                break;
            case AiTaskType.Consistency:
                _tools.ShowConsistencySection();
                await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/tools");
                break;
            default:
                await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/write");
                break;
        }
    }

    [RelayCommand]
    private void CancelTask(AiTaskToolItem? item)
    {
        if (item is null || !item.CanCancel) return;
        var task = item.Record;
        if (!_review.CancelAiTask(task.Id) && !_tools.CancelAiTask(task.Id))
        {
            AiTaskCenterService.Interrupt(task, "任务进程已不可用，可重新运行");
            _ = _workspace.PersistAiTasksAsync();
        }
        else
        {
            task.Message = "正在取消";
            _workspace.NotifyAiTasksChanged();
        }
        SetStatus($"正在取消“{task.Title}”…", false);
    }

    [RelayCommand]
    private async Task RetryTaskAsync(AiTaskToolItem? item)
    {
        if (item is null || !item.CanRetry) return;
        var task = item.Record;
        var project = _workspace.Library.Projects.FirstOrDefault(entry => entry.Id == task.ProjectId);
        if (project is null)
        {
            SetStatus("原作品已不存在，无法重试这项任务。", true);
            return;
        }

        var chapterId = project.Chapters.Any(chapter => chapter.Id == task.ChapterId)
            ? task.ChapterId
            : project.ActiveChapterId;
        await _workspace.ActivateChapterAsync(project.Id, chapterId);
        SetStatus($"已开始重试“{task.Title}”。", false);
        switch (task.Type)
        {
            case AiTaskType.Review:
                await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/review");
                await _review.RetryAiTaskAsync(task);
                break;
            case AiTaskType.Outline:
                _tools.ShowOutlineSection();
                await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/tools");
                await _tools.RetryAiTaskAsync(task);
                break;
            case AiTaskType.Consistency:
                _tools.ShowConsistencySection();
                await Inkstone.Mobile.Controls.UiAnimations.NavigateAsync("//main/tools");
                await _tools.RetryAiTaskAsync(task);
                break;
            default:
                SetStatus("当前手机端尚未提供这类任务的重试入口。", true);
                break;
        }
    }

    [RelayCommand]
    private async Task ClearCompletedAsync()
    {
        var count = _workspace.Library.AiTasks.Count(task =>
            task.Status is AiTaskStatus.Completed or AiTaskStatus.Cancelled);
        if (count == 0)
        {
            SetStatus("当前没有可清理的任务记录。", false);
            return;
        }
        if (!await _dialogs.ConfirmAsync(
                "清理任务记录",
                $"删除 {count} 条已完成或已取消的任务记录吗？",
                "清理")) return;

        _workspace.Library.AiTasks.RemoveAll(task =>
            task.Status is AiTaskStatus.Completed or AiTaskStatus.Cancelled);
        await _workspace.PersistAiTasksAsync();
        Refresh();
        SetStatus($"已清理 {count} 条任务记录。", false);
    }

    private void SetStatus(string message, bool error)
    {
        StatusMessage = message;
        HasError = error;
        HasStatus = true;
    }
}

public sealed class AiTaskToolItem
{
    public AiTaskToolItem(AiTaskRecord record, LibraryDocument library)
    {
        Record = record;
        var project = library.Projects.FirstOrDefault(item => item.Id == record.ProjectId);
        var chapter = project?.Chapters.FirstOrDefault(item => item.Id == record.ChapterId);
        ProjectTitle = project?.Title ?? "原作品已删除";
        Location = chapter is null ? ProjectTitle : $"{ProjectTitle} · {chapter.Title}";
        TypeLabel = record.Type switch
        {
            AiTaskType.Review => "章节审校",
            AiTaskType.Outline => "AI 大纲",
            AiTaskType.Consistency => "全书一致性",
            _ => "AI 灵感",
        };
        StatusLabel = record.Status switch
        {
            AiTaskStatus.Running => "进行中",
            AiTaskStatus.Queued => "等待中",
            AiTaskStatus.Completed => "已完成",
            AiTaskStatus.Failed => "失败",
            AiTaskStatus.Cancelled => "已取消",
            _ => "已中断",
        };
        Message = string.IsNullOrWhiteSpace(record.Message) ? "等待状态更新" : record.Message;
        Error = record.Error;
        HasError = !string.IsNullOrWhiteSpace(Error);
        HasProgress = record.Status == AiTaskStatus.Running && record.ProgressTotal > 0;
        Progress = record.ProgressTotal <= 0
            ? 0
            : Math.Clamp(record.ProgressCurrent / (double)record.ProgressTotal, 0, 1);
        ProgressText = record.ProgressTotal <= 0
            ? string.Empty
            : $"{record.ProgressCurrent} / {record.ProgressTotal}";
        CreatedText = record.CreatedAt.ToString("MM月dd日 HH:mm");
        CanCancel = record.Status is AiTaskStatus.Running or AiTaskStatus.Queued;
        CanRetry = record.Status is AiTaskStatus.Failed or AiTaskStatus.Interrupted or AiTaskStatus.Cancelled;
    }

    public AiTaskRecord Record { get; }
    public string Id => Record.Id;
    public string Title => Record.Title;
    public string ProjectTitle { get; }
    public string Location { get; }
    public string TypeLabel { get; }
    public string StatusLabel { get; }
    public string StatusKey => Record.Status.ToString();
    public string Message { get; }
    public string Error { get; }
    public bool HasError { get; }
    public bool HasProgress { get; }
    public double Progress { get; }
    public string ProgressText { get; }
    public string CreatedText { get; }
    public bool CanCancel { get; }
    public bool CanRetry { get; }
}

public sealed record AiTaskFilterChoice(string Value, string Label);
