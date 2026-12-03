using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Inkstone.Mobile.Services;

namespace Inkstone.Mobile.ViewModels;

public partial class DeviceSyncViewModel(
    WorkspaceViewModel workspace,
    WorkspaceSyncService syncService,
    IMobileDialogService dialogs,
    WorkspaceOperationGate operationGate) : ObservableObject
{
    private WorkspaceSyncInspection? _inspection;
    private bool _isInitialized;

    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool canRun = true;
    [ObservableProperty] private bool hasStatus;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private bool hasSelectedPackage;
    [ObservableProperty] private bool canApplyPackage;
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private string localLibrarySummary = "正在读取本机书库";
    [ObservableProperty] private string localWorkspaceSummary = "工作区尚未就绪";
    [ObservableProperty] private string packageSource = string.Empty;
    [ObservableProperty] private string packageCreatedAt = string.Empty;
    [ObservableProperty] private string packageContentSummary = string.Empty;
    [ObservableProperty] private string packagePrediction = string.Empty;
    [ObservableProperty] private string packageActionText = "应用同步包";

    partial void OnIsBusyChanged(bool value) => CanRun = !value;

    public async Task InitializeAsync()
    {
        if (IsBusy) return;
        if (_isInitialized)
        {
            await RefreshLocalSummaryAsync();
            return;
        }

        using var operation = TryBeginSynchronization();
        if (operation is null) return;

        IsBusy = true;
        try
        {
            await workspace.InitializeAsync();
            await RefreshLocalSummaryCoreAsync();
            _isInitialized = true;
        }
        catch (Exception error)
        {
            SetStatus(FriendlyError(error), true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ExportPackageAsync()
    {
        if (IsBusy) return;
        using var operation = TryBeginSynchronization();
        if (operation is null) return;

        IsBusy = true;
        try
        {
            await workspace.FlushForSynchronizationAsync();
            var path = MobileCache.GetPath(
                MobileCache.Transfers,
                $"砚台-设备同步-{DateTime.Now:yyyyMMdd-HHmmss}.inksync.json");
            await syncService.ExportSnapshotAsync(path);
            await Share.Default.RequestAsync(new ShareFileRequest(
                "导出砚台设备同步包",
                new ShareFile(path, "application/json")));
            await RefreshLocalSummaryCoreAsync(flushWorkspace: false);
            SetStatus("同步包已生成，请在系统面板中选择保存位置或发送到另一台设备。", false);
        }
        catch (Exception error)
        {
            SetStatus($"生成同步包失败：{FriendlyError(error)}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SelectPackageAsync()
    {
        if (IsBusy) return;
        using var operation = TryBeginSynchronization();
        if (operation is null) return;

        IsBusy = true;
        try
        {
            var picked = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "选择砚台设备同步包",
            });
            if (picked is null) return;

            var temporaryPath = MobileCache.GetPath(
                MobileCache.Transfers,
                $"sync-import-{Guid.NewGuid():N}.json");
            await using (var source = await picked.OpenReadAsync())
            await using (var target = File.Create(temporaryPath))
                await source.CopyToAsync(target);

            await workspace.FlushForSynchronizationAsync();
            _inspection = await syncService.InspectSnapshotAsync(temporaryPath);
            ShowInspection(_inspection);
            SetStatus("同步包校验通过，请核对来源和预判结果。", false);
        }
        catch (Exception error)
        {
            _inspection = null;
            HasSelectedPackage = false;
            CanApplyPackage = false;
            SetStatus($"无法读取同步包：{FriendlyError(error)}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ApplyPackageAsync()
    {
        if (IsBusy || _inspection is null || !CanApplyPackage) return;
        var snapshot = _inspection.Snapshot;
        var adopting = _inspection.RequiresExplicitAdoption;
        var message = adopting
            ? $"此同步包属于另一书库，将把本机连接到该书库。\n\n本机现有内容会先保存为完整安全版本，再以同步包中的 {snapshot.Library.Projects.Count} 部作品作为当前书库。"
            : $"来源设备：{ShortDeviceId(snapshot.SourceDeviceId)}\n生成时间：{snapshot.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm}\n\n继续后将按修订历史同步，并为分叉修改保留冲突副本。";
        if (!await dialogs.ConfirmAsync(
                adopting ? "连接此书库" : "应用设备同步包",
                message,
                adopting ? "连接并同步" : "开始同步"))
            return;

        using var operation = TryBeginSynchronization();
        if (operation is null) return;

        IsBusy = true;
        try
        {
            var result = await workspace.ApplySynchronizationAsync(
                syncService,
                snapshot,
                adopting);
            CanApplyPackage = false;
            PackagePrediction = ResultSummary(result);
            await RefreshLocalSummaryCoreAsync(flushWorkspace: false);
            SetStatus(ResultSummary(result), false);
        }
        catch (Exception error)
        {
            SetStatus($"同步失败：{FriendlyError(error)}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshLocalSummaryAsync()
    {
        if (IsBusy) return;
        using var operation = TryBeginSynchronization();
        if (operation is null) return;

        IsBusy = true;
        try
        {
            await RefreshLocalSummaryCoreAsync();
        }
        catch (Exception error)
        {
            SetStatus($"读取本机同步状态失败：{FriendlyError(error)}", true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshLocalSummaryCoreAsync(bool flushWorkspace = true)
    {
        if (flushWorkspace) await workspace.FlushForSynchronizationAsync();
        var snapshot = await syncService.CreateSnapshotAsync();
        var chapterCount = snapshot.Library.Projects.Sum(project => project.Chapters.Count);
        LocalLibrarySummary = $"{snapshot.Library.Projects.Count} 部作品 · {chapterCount} 章";
        LocalWorkspaceSummary = $"工作区 {ShortId(snapshot.WorkspaceId)} · 本机 {ShortDeviceId(snapshot.SourceDeviceId)}";
    }

    private IDisposable? TryBeginSynchronization()
    {
        var operation = operationGate.TryBeginSynchronization();
        if (operation is null)
        {
            var activeCount = Math.Max(
                operationGate.ActiveAiOperationCount,
                workspace.Library.AiTasks.Count(task =>
                    task.Status is AiTaskStatus.Running or AiTaskStatus.Queued));
            SetStatus(activeCount > 0
                ? $"当前有 {activeCount} 个 AI 任务正在运行或排队。请先等待任务完成，或在 AI 任务中心取消后再同步。"
                : "另一项设备同步操作正在进行，请稍后重试。", true);
            return null;
        }

        var recordedActiveCount = workspace.Library.AiTasks.Count(task =>
            task.Status is AiTaskStatus.Running or AiTaskStatus.Queued);
        if (recordedActiveCount == 0) return operation;

        operation.Dispose();
        SetStatus(
            $"当前有 {recordedActiveCount} 个 AI 任务正在运行或排队。请先等待任务完成，或在 AI 任务中心取消后再同步。",
            true);
        return null;
    }

    private void ShowInspection(WorkspaceSyncInspection inspection)
    {
        var snapshot = inspection.Snapshot;
        var chapterCount = snapshot.Library.Projects.Sum(project => project.Chapters.Count);
        PackageSource = $"来源设备 {ShortDeviceId(snapshot.SourceDeviceId)}";
        PackageCreatedAt = snapshot.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        PackageContentSummary = $"{snapshot.Library.Projects.Count} 部作品 · {chapterCount} 章 · {snapshot.Library.Series.Count} 个系列";
        PackagePrediction = PredictionSummary(inspection.Prediction);
        PackageActionText = inspection.Prediction switch
        {
            WorkspaceSyncPrediction.DifferentWorkspace => "连接并同步",
            WorkspaceSyncPrediction.FastForward => "同步到本机",
            WorkspaceSyncPrediction.Diverged => "合并并保留冲突",
            _ => "无需应用",
        };
        HasSelectedPackage = true;
        CanApplyPackage = inspection.Prediction is
            WorkspaceSyncPrediction.DifferentWorkspace or
            WorkspaceSyncPrediction.FastForward or
            WorkspaceSyncPrediction.Diverged;
    }

    private static string PredictionSummary(WorkspaceSyncPrediction prediction) => prediction switch
    {
        WorkspaceSyncPrediction.DifferentWorkspace => "新书库，需要明确连接后才能同步",
        WorkspaceSyncPrediction.NoChange => "内容一致，无需同步",
        WorkspaceSyncPrediction.FastForward => "同步包较新，可以安全更新本机",
        WorkspaceSyncPrediction.LocalAhead => "本机内容较新，请导出本机同步包",
        WorkspaceSyncPrediction.Diverged => "两端都有修改，将保留分叉冲突副本",
        _ => "同步状态待确认",
    };

    private static string ResultSummary(WorkspaceSyncResult result)
    {
        var summary = result.Outcome switch
        {
            WorkspaceSyncOutcome.WorkspaceAdopted =>
                $"已连接新书库，共载入 {result.Library.Projects.Count} 部作品和 {result.Library.Series.Count} 个系列。",
            WorkspaceSyncOutcome.NoChange => "两台设备的内容已经一致。",
            WorkspaceSyncOutcome.FastForward => "本机已更新到同步包中的最新版本。",
            WorkspaceSyncOutcome.LocalAhead => "本机版本较新，没有覆盖现有内容。请导出本机同步包到另一台设备。",
            WorkspaceSyncOutcome.ConflictsPreserved =>
                $"同步完成：新增 {result.ImportedProjects} 部作品和 {result.ImportedSeries} 个系列；"
                + $"保留 {result.ConflictCopies} 个作品冲突副本和 {result.SeriesConflictCopies} 个系列冲突副本。",
            _ => "同步完成。",
        };
        return result.InterruptedTasks > 0
            ? $"{summary} {result.InterruptedTasks} 个异机 AI 任务已标记为中断，可在任务中心重试。"
            : summary;
    }

    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        HasError = isError;
        HasStatus = true;
    }

    private static string ShortId(string value) => string.IsNullOrWhiteSpace(value)
        ? "未知"
        : value[..Math.Min(8, value.Length)];

    private static string ShortDeviceId(string value) => string.IsNullOrWhiteSpace(value)
        ? "未知"
        : value[..Math.Min(6, value.Length)];

    private static string FriendlyError(Exception error) => error switch
    {
        OperationCanceledException => "操作已取消。",
        NotSupportedException => $"同步包版本不受支持：{error.Message}",
        InvalidDataException => $"同步包内容无效：{error.Message}",
        UnauthorizedAccessException => "没有读取或写入该位置的权限。",
        IOException => $"文件读写失败：{error.Message}",
        _ => error.Message,
    };
}
