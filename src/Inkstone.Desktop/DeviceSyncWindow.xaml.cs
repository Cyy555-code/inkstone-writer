using System.IO;
using System.Windows;
using System.Windows.Media;
using Inkstone.Core.Services;
using Microsoft.Win32;

namespace Inkstone.Desktop;

public partial class DeviceSyncWindow : Window
{
    private readonly WorkspaceSyncService _syncService;
    private readonly Func<Task> _flushPendingSave;
    private readonly Func<string, Task<bool>> _createSafetyBackup;
    private WorkspaceSyncInspection? _inspection;
    private bool _isBusy;

    public DeviceSyncWindow(
        WorkspaceSyncService syncService,
        Func<Task> flushPendingSave,
        Func<string, Task<bool>> createSafetyBackup)
    {
        InitializeComponent();
        _syncService = syncService;
        _flushPendingSave = flushPendingSave;
        _createSafetyBackup = createSafetyBackup;
    }

    public WorkspaceSyncResult? AppliedResult { get; private set; }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var dialog = new SaveFileDialog
        {
            Title = "生成砚台设备同步包",
            FileName = $"砚台-设备同步-{DateTime.Now:yyyyMMdd-HHmm}",
            DefaultExt = ".inkstone-sync.json",
            AddExtension = true,
            Filter = "砚台设备同步包 (*.inkstone-sync.json)|*.inkstone-sync.json|JSON 文件 (*.json)|*.json",
        };
        if (dialog.ShowDialog(this) != true) return;

        SetBusy(true);
        try
        {
            ShowStatus("正在保存当前编辑并生成同步包…", false);
            await _flushPendingSave();
            await _syncService.ExportSnapshotAsync(dialog.FileName);
            ShowStatus($"同步包已生成：{dialog.FileName}", false);
        }
        catch (Exception error)
        {
            ShowStatus($"生成同步包失败：{error.Message}", true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var dialog = new OpenFileDialog
        {
            Title = "选择砚台设备同步包",
            CheckFileExists = true,
            Multiselect = false,
            Filter = "砚台设备同步包 (*.inkstone-sync.json;*.json)|*.inkstone-sync.json;*.json|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true) return;

        SetBusy(true);
        try
        {
            ShowStatus("正在保存当前编辑并检查同步包…", false);
            await _flushPendingSave();
            _inspection = await _syncService.InspectSnapshotAsync(dialog.FileName);
            ShowInspection(_inspection, Path.GetFileName(dialog.FileName));
            ShowStatus("预检完成。请核对来源、时间和处理方式后再继续。", false);
        }
        catch (Exception error)
        {
            _inspection = null;
            PreviewPanel.Visibility = Visibility.Collapsed;
            PredictionPanel.Visibility = Visibility.Collapsed;
            AdoptionCheckBox.Visibility = Visibility.Collapsed;
            ApplyButton.Visibility = Visibility.Collapsed;
            ShowStatus($"无法读取同步包：{error.Message}", true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ShowInspection(WorkspaceSyncInspection inspection, string fileName)
    {
        PackageNameText.Text = fileName;
        SourceDeviceText.Text = CompactId(inspection.SourceDeviceId, "未知设备");
        CreatedAtText.Text = inspection.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        ContentCountText.Text = $"{inspection.ProjectCount} 部作品 · {inspection.SeriesCount} 个系列";
        WorkspaceRelationText.Text = inspection.IsSameWorkspace ? "同一书库" : "不同书库";

        var (title, detail) = DescribePrediction(inspection.Prediction);
        PredictionTitleText.Text = title;
        PredictionDetailText.Text = detail;
        var warning = inspection.Prediction is WorkspaceSyncPrediction.DifferentWorkspace or WorkspaceSyncPrediction.Diverged;
        PredictionPanel.Background = (Brush)FindResource(warning ? "AmberSoftBrush" : "TealSoftBrush");
        PredictionPanel.BorderBrush = (Brush)FindResource(warning ? "AmberBrush" : "TealBrush");
        PredictionTitleText.Foreground = (Brush)FindResource(warning ? "AmberBrush" : "TealBrush");

        AdoptionCheckBox.IsChecked = false;
        AdoptionCheckBox.Visibility = inspection.RequiresExplicitAdoption ? Visibility.Visible : Visibility.Collapsed;
        ApplyButton.Content = inspection.Prediction switch
        {
            WorkspaceSyncPrediction.DifferentWorkspace => "接管此书库",
            WorkspaceSyncPrediction.NoChange => "确认完成",
            WorkspaceSyncPrediction.LocalAhead => "保留本机版本",
            WorkspaceSyncPrediction.Diverged => "合并并保留冲突",
            _ => "应用同步包",
        };
        ApplyButton.IsEnabled = !inspection.RequiresExplicitAdoption;
        ApplyButton.Visibility = Visibility.Visible;
        PreviewPanel.Visibility = Visibility.Visible;
        PredictionPanel.Visibility = Visibility.Visible;
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _inspection is null) return;
        var adoptDifferentWorkspace = _inspection.RequiresExplicitAdoption
            && AdoptionCheckBox.IsChecked == true;
        if (_inspection.RequiresExplicitAdoption && !adoptDifferentWorkspace)
        {
            ShowStatus("请先勾选接管确认。", true);
            return;
        }

        var willWrite = _inspection.Prediction is
            WorkspaceSyncPrediction.DifferentWorkspace or
            WorkspaceSyncPrediction.FastForward or
            WorkspaceSyncPrediction.Diverged;
        if (willWrite && MessageBox.Show(
                this,
                ConfirmationText(_inspection.Prediction),
                "确认设备同步",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        SetBusy(true);
        try
        {
            if (willWrite)
            {
                ShowStatus("正在创建同步前完整安全版本…", false);
                if (!await _createSafetyBackup("before-device-sync"))
                {
                    ShowStatus("未能创建完整安全版本，已取消同步写入。", true);
                    return;
                }
            }

            ShowStatus("正在应用同步结果…", false);
            AppliedResult = await _syncService.ApplySnapshotAsync(
                _inspection.Snapshot,
                adoptDifferentWorkspace);
            DialogResult = true;
        }
        catch (Exception error)
        {
            ShowStatus($"应用同步包失败：{error.Message}", true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void AdoptionChoice_Changed(object sender, RoutedEventArgs e)
    {
        if (_inspection?.RequiresExplicitAdoption == true)
            ApplyButton.IsEnabled = AdoptionCheckBox.IsChecked == true;
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        ExportButton.IsEnabled = !busy;
        ImportButton.IsEnabled = !busy;
        ApplyButton.IsEnabled = !busy
            && (_inspection?.RequiresExplicitAdoption != true || AdoptionCheckBox.IsChecked == true);
        CloseButton.IsEnabled = !busy;
        BusyProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowStatus(string message, bool error)
    {
        StatusText.Text = message;
        StatusText.Foreground = (Brush)FindResource(error ? "AccentBrush" : "InkSoftBrush");
        StatusPanel.BorderBrush = (Brush)FindResource(error ? "AccentBrush" : "LineBrush");
        StatusPanel.Visibility = Visibility.Visible;
    }

    private static (string Title, string Detail) DescribePrediction(WorkspaceSyncPrediction prediction) => prediction switch
    {
        WorkspaceSyncPrediction.DifferentWorkspace => (
            "检测到不同书库",
            "继续会以同步包中的完整书库接管本机作品数据。只有明确勾选确认后才能写入，写入前会创建完整安全版本。"),
        WorkspaceSyncPrediction.NoChange => (
            "两端内容一致",
            "同步包与本机书库内容相同，不会写入任何数据。"),
        WorkspaceSyncPrediction.FastForward => (
            "同步包包含较新的修改",
            "本机将快进到同步包版本。写入前会保存当前编辑并创建完整安全版本。"),
        WorkspaceSyncPrediction.LocalAhead => (
            "本机版本更新",
            "本机已经包含同步包的修改，并有更近的本地修改；不会回退或写入数据。"),
        WorkspaceSyncPrediction.Diverged => (
            "两端均有独立修改",
            "将保留本机内容，并把无法自动统一的远端作品或系列保存为带“同步冲突”标记的副本。"),
        _ => ("未知同步结果", "请取消操作并重新检查同步包。"),
    };

    private static string ConfirmationText(WorkspaceSyncPrediction prediction) => prediction switch
    {
        WorkspaceSyncPrediction.DifferentWorkspace =>
            "同步包属于另一个书库。继续将以同步包中的完整作品数据接管当前书库。\n\n本机身份、AI 密钥、编辑偏好和更新设置保持不变，当前书库会先保存为完整安全版本。\n\n确定继续吗？",
        WorkspaceSyncPrediction.Diverged =>
            "两端均有修改。继续会合并内容，并为冲突作品或系列创建副本。\n\n当前书库会先保存为完整安全版本。确定继续吗？",
        _ =>
            "同步包包含较新的书库内容。当前书库会先保存为完整安全版本。\n\n确定应用吗？",
    };

    private static string CompactId(string value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        value = value.Trim();
        return value.Length <= 16 ? value : $"{value[..12]}…";
    }
}
