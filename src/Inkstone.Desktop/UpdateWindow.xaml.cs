using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Inkstone.Core.Models;
using Inkstone.Core.Services;

namespace Inkstone.Desktop;

public partial class UpdateWindow : Window
{
    private readonly string _currentVersion;
    private readonly string _updateDirectory;
    private readonly AppUpdateSettingsStore _settingsStore;
    private readonly AppUpdateService _updateService;
    private AppUpdateSettings _settings;
    private AppUpdateCheckResult? _checkResult;
    private CancellationTokenSource? _operationCancellation;
    private string? _verifiedInstallerPath;

    public UpdateWindow(
        string currentVersion,
        string dataDirectory,
        AppUpdateSettings settings,
        AppUpdateSettingsStore settingsStore,
        AppUpdateService updateService,
        AppUpdateCheckResult? initialResult = null)
    {
        _currentVersion = currentVersion;
        _updateDirectory = Path.Combine(dataDirectory, "Updates");
        _settings = settings.Copy();
        _settingsStore = settingsStore;
        _updateService = updateService;
        _checkResult = initialResult;
        InitializeComponent();
        CurrentVersionText.Text = $"v{_currentVersion}";
        FeedUrlBox.Text = _settings.FeedUrl;
        AutomaticCheckBox.IsChecked = _settings.AutomaticChecksEnabled;
        CheckIntervalCombo.SelectedItem = CheckIntervalCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag?.ToString() == _settings.CheckIntervalHours.ToString())
            ?? CheckIntervalCombo.Items.OfType<ComboBoxItem>().First(item => item.Tag?.ToString() == "12");
        if (_checkResult?.IsUpdateAvailable == true) ShowRelease(_checkResult);
        else if (string.IsNullOrWhiteSpace(_settings.FeedUrl))
            SetStatus("尚未配置更新源。填写 HTTPS 清单地址后即可检查。", "AmberBrush", "AmberSoftBrush");
    }

    public AppUpdateCheckResult? LatestResult => _checkResult;
    public AppUpdateSettings Settings => _settings.Copy();

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = (IEasingFunction)FindResource("InterfaceEase"),
        });
    }

    private void Window_Closing(object? sender, CancelEventArgs e) => _operationCancellation?.Cancel();

    private async void SaveSource_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await SaveSettingsAsync(requireFeed: false);
            SetStatus(string.IsNullOrWhiteSpace(_settings.FeedUrl) ? "配置已保存，当前不会联网检查。" : "更新配置已保存。", "TealBrush", "TealSoftBrush");
        }
        catch (Exception error)
        {
            SetStatus(error.Message, "AccentBrush", "AccentSoftBrush");
        }
    }

    private async void CheckButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await SaveSettingsAsync(requireFeed: true);
            SetChecking(true);
            SetStatus("正在连接更新源…", "AmberBrush", "AmberSoftBrush");
            _operationCancellation?.Cancel();
            _operationCancellation?.Dispose();
            _operationCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            _checkResult = await _updateService.CheckAsync(_settings.FeedUrl, _currentVersion, _operationCancellation.Token);
            _settings.LastCheckedAtUtc = DateTimeOffset.UtcNow;
            await _settingsStore.SaveAsync(_settings);
            if (_checkResult.IsUpdateAvailable)
            {
                ShowRelease(_checkResult);
                SetStatus($"发现新版本 v{_checkResult.Manifest.Version}。", "TealBrush", "TealSoftBrush");
            }
            else
            {
                ReleasePanel.Visibility = Visibility.Collapsed;
                DownloadButton.Visibility = Visibility.Collapsed;
                InstallButton.Visibility = Visibility.Collapsed;
                SetStatus("当前已是最新版本。", "TealBrush", "TealSoftBrush");
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus("检查超时或已取消，请确认网络和更新源地址。", "AccentBrush", "AccentSoftBrush");
        }
        catch (Exception error)
        {
            SetStatus($"检查失败：{error.Message}", "AccentBrush", "AccentSoftBrush");
        }
        finally
        {
            SetChecking(false);
        }
    }

    private async void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_checkResult?.IsUpdateAvailable != true) return;
        _operationCancellation?.Cancel();
        _operationCancellation?.Dispose();
        _operationCancellation = new CancellationTokenSource();
        SetDownloadState(true);
        SetStatus("正在下载安装包，完成后会自动校验…", "AmberBrush", "AmberSoftBrush");
        try
        {
            var progress = new Progress<UpdateDownloadProgress>(UpdateDownloadProgress);
            _verifiedInstallerPath = await _updateService.DownloadInstallerAsync(
                _checkResult.Manifest, _updateDirectory, progress, _operationCancellation.Token);
            DownloadProgressBar.IsIndeterminate = false;
            DownloadProgressBar.Value = 100;
            DownloadProgressText.Text = $"已完成 · {FormatBytes(new FileInfo(_verifiedInstallerPath).Length)}";
            DownloadButton.Visibility = Visibility.Collapsed;
            InstallButton.Visibility = Visibility.Visible;
            SetStatus("安装包下载完成，SHA-256 校验通过。", "TealBrush", "TealSoftBrush");
        }
        catch (OperationCanceledException)
        {
            SetStatus("下载已取消。", "AmberBrush", "AmberSoftBrush");
        }
        catch (Exception error)
        {
            SetStatus($"下载失败：{error.Message}", "AccentBrush", "AccentSoftBrush");
        }
        finally
        {
            SetDownloadState(false);
        }
    }

    private void CancelDownload_Click(object sender, RoutedEventArgs e) => _operationCancellation?.Cancel();

    private async void InstallButton_Click(object sender, RoutedEventArgs e)
    {
        var installerPath = _verifiedInstallerPath;
        if (_checkResult is null || string.IsNullOrWhiteSpace(installerPath) || !File.Exists(installerPath))
        {
            SetStatus("已验证的安装包不存在，请重新下载。", "AccentBrush", "AccentSoftBrush");
            InstallButton.Visibility = Visibility.Collapsed;
            DownloadButton.Visibility = Visibility.Visible;
            return;
        }

        InstallButton.IsEnabled = false;
        try
        {
            if (!await AppUpdateService.VerifySha256Async(installerPath, _checkResult.Manifest.Sha256))
                throw new InvalidDataException("安装前 SHA-256 复核失败，已阻止运行该文件。");
            Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
            Application.Current.Shutdown();
        }
        catch (Exception error)
        {
            SetStatus($"无法启动安装程序：{error.Message}", "AccentBrush", "AccentSoftBrush");
            InstallButton.IsEnabled = true;
        }
    }

    private async Task SaveSettingsAsync(bool requireFeed)
    {
        var feedUrl = FeedUrlBox.Text.Trim();
        if (requireFeed && feedUrl.Length == 0) throw new InvalidDataException("请先填写更新清单地址。");
        if (feedUrl.Length > 0) _ = AppUpdateService.ValidateHttpsUri(feedUrl, "更新清单地址");
        _settings.FeedUrl = feedUrl;
        _settings.AutomaticChecksEnabled = AutomaticCheckBox.IsChecked == true;
        _settings.CheckIntervalHours = int.TryParse((CheckIntervalCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var interval)
            ? interval
            : AppUpdateSettings.DefaultCheckIntervalHours;
        await _settingsStore.SaveAsync(_settings);
    }

    private void ShowRelease(AppUpdateCheckResult result)
    {
        ReleasePanel.Visibility = Visibility.Visible;
        ReleaseVersionText.Text = $"砚台 v{result.Manifest.Version}";
        ReleaseDateText.Text = result.Manifest.ReleaseDate == default
            ? string.Empty
            : result.Manifest.ReleaseDate.ToLocalTime().ToString("yyyy-MM-dd");
        ReleaseNotesText.Text = string.IsNullOrWhiteSpace(result.Manifest.ReleaseNotes)
            ? "本次更新未提供更新日志。"
            : result.Manifest.ReleaseNotes;
        MandatoryBadge.Visibility = result.IsMandatory ? Visibility.Visible : Visibility.Collapsed;
        UnsignedWarningBorder.Visibility = result.Manifest.IsInstallerSigned ? Visibility.Collapsed : Visibility.Visible;
        DownloadButton.Visibility = Visibility.Visible;
        InstallButton.Visibility = Visibility.Collapsed;
        _verifiedInstallerPath = null;
        DownloadProgressPanel.Visibility = Visibility.Collapsed;
    }

    private void SetChecking(bool checking)
    {
        CheckButton.IsEnabled = !checking;
        SaveSourceButton.IsEnabled = !checking;
        CheckButton.Content = checking ? "正在检查…" : "检查更新";
    }

    private void SetDownloadState(bool downloading)
    {
        DownloadButton.IsEnabled = !downloading;
        CheckButton.IsEnabled = !downloading;
        SaveSourceButton.IsEnabled = !downloading;
        CancelDownloadButton.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
        if (downloading)
        {
            DownloadProgressPanel.Visibility = Visibility.Visible;
            DownloadProgressBar.IsIndeterminate = true;
            DownloadProgressBar.Value = 0;
            DownloadProgressText.Text = "准备下载…";
        }
    }

    private void UpdateDownloadProgress(UpdateDownloadProgress progress)
    {
        DownloadProgressBar.IsIndeterminate = progress.Percentage is null;
        if (progress.Percentage is { } percentage) DownloadProgressBar.Value = percentage;
        DownloadProgressText.Text = progress.TotalBytes is > 0
            ? $"{FormatBytes(progress.BytesReceived)} / {FormatBytes(progress.TotalBytes.Value)} · {progress.Percentage:0}%"
            : $"已下载 {FormatBytes(progress.BytesReceived)}";
    }

    private void SetStatus(string message, string foregroundResource, string backgroundResource)
    {
        StatusText.Text = message;
        StatusText.Foreground = (Brush)FindResource(foregroundResource);
        StatusDot.Fill = (Brush)FindResource(foregroundResource);
        StatusBorder.Background = backgroundResource.StartsWith('#')
            ? (Brush)new BrushConverter().ConvertFromString(backgroundResource)!
            : (Brush)FindResource(backgroundResource);
        StatusBorder.BorderBrush = (Brush)FindResource(foregroundResource);
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024L * 1024L => $"{bytes / (1024d * 1024d * 1024d):0.0} GB",
        >= 1024L * 1024L => $"{bytes / (1024d * 1024d):0.0} MB",
        >= 1024L => $"{bytes / 1024d:0.0} KB",
        _ => $"{bytes} B",
    };
}
