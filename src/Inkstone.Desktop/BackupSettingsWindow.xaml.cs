using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Microsoft.Win32;

namespace Inkstone.Desktop;

public partial class BackupSettingsWindow : Window
{
    private readonly string _defaultDirectory;
    private readonly BackupSettings _initialSettings;
    private readonly CloudBackupCoordinator _cloudCoordinator;
    private readonly Func<CloudBackupItem, Task>? _restoreCloudBackupAsync;
    private IReadOnlyList<CloudSyncFolderCandidate> _cloudFolders = [];
    private CloudBackupSettings _cloudSettings;
    private CloudDeviceAuthorization? _deviceAuthorization;
    private CancellationTokenSource? _cloudOperationCancellation;
    private bool _isUpdatingLocationPreview;
    private bool _connectionModeEdited;
    private bool _cloudBusy;

    public BackupSettingsWindow(
        BackupSettings settings,
        string defaultDirectory,
        CloudBackupCoordinator cloudCoordinator,
        Func<CloudBackupItem, Task>? restoreCloudBackupAsync = null)
    {
        _defaultDirectory = Path.GetFullPath(defaultDirectory);
        _initialSettings = BackupSettings.Normalize(settings.Copy());
        _cloudCoordinator = cloudCoordinator ?? throw new ArgumentNullException(nameof(cloudCoordinator));
        _restoreCloudBackupAsync = restoreCloudBackupAsync;
        _cloudSettings = _cloudCoordinator.Settings;
        InitializeComponent();
        DirectoryBox.Text = string.IsNullOrWhiteSpace(_initialSettings.DirectoryPath)
            ? _defaultDirectory
            : _initialSettings.DirectoryPath;
        RetentionBox.Text = _initialSettings.RetentionCount.ToString();
        SyncFolderCheckBox.IsChecked = _initialSettings.ConnectionMode == BackupConnectionMode.SyncedFolder;
        DefaultDirectoryText.Text = $"默认位置：{_defaultDirectory}";
        CloudProviderBox.SelectedIndex = _cloudSettings.ProviderId == CloudBackupProviderIds.WebDav ? 1 : 0;
        OneDriveClientIdBox.Text = _cloudSettings.OneDriveClientId;
        WebDavEndpointBox.Text = _cloudSettings.WebDavEndpoint;
        AllowInsecureWebDavCheckBox.IsChecked = _cloudSettings.WebDavAllowInsecureHttp;
        RemoteFolderBox.Text = _cloudSettings.RemoteFolder;
        CloudAutoUploadCheckBox.IsChecked = _cloudSettings.AutoUploadEnabled;
        UpdateCloudProviderPanels();
        UpdateCloudConnectionState();
        UpdateLocationPreview(inferConnectionMode: true);
    }

    public BackupSettings? Result { get; private set; }
    public bool CopyExistingBackups => CopyExistingCheckBox.IsChecked == true;

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ClampToCurrentWorkArea();
        BackupContentGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        if (BackupContentGrid.RenderTransform is TranslateTransform translate)
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });

        try
        {
            _cloudFolders = await Task.Run(() => CloudSyncFolderDiscoveryService.Discover());
            if (!IsLoaded) return;
            CloudFolderList.ItemsSource = _cloudFolders.Select(candidate => new CloudFolderItem(candidate)).ToList();
            CloudFolderList.Visibility = _cloudFolders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            NoCloudFolderPanel.Visibility = _cloudFolders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var writable = _cloudFolders.Count(candidate => candidate.IsWritable);
            CloudDiscoveryText.Text = _cloudFolders.Count == 0
                ? "未发现可识别的同步目录"
                : $"发现 {_cloudFolders.Count} 个目录 · {writable} 个可写";
            if (_cloudFolders.Count > 0 && SystemParameters.ClientAreaAnimation)
                CloudFolderList.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            UpdateLocationPreview(inferConnectionMode: !_connectionModeEdited);
            if (_cloudSettings.Enabled) await RefreshCloudVersionsAsync();
        }
        catch (Exception error)
        {
            CloudDiscoveryText.Text = $"自动检测暂不可用：{error.Message}";
            NoCloudFolderPanel.Visibility = Visibility.Visible;
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _cloudOperationCancellation?.Cancel();
        _cloudOperationCancellation?.Dispose();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var directory = DirectoryBox.Text.Trim();
        var dialog = new OpenFolderDialog
        {
            Title = "选择砚台自动备份文件夹",
            Multiselect = false,
            InitialDirectory = Directory.Exists(directory) ? directory : _defaultDirectory,
        };
        if (dialog.ShowDialog(this) == true) DirectoryBox.Text = dialog.FolderName;
    }

    private void SelectCloudFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CloudFolderItem item } || !item.IsWritable) return;
        DirectoryBox.Text = item.BackupDirectory;
        StatusText.Foreground = (Brush)FindResource("TealBrush");
        StatusText.Text = $"已选择 {item.ProviderName}，保存时会验证并创建独立的 {CloudSyncFolderDiscoveryService.BackupFolderName} 文件夹。";
    }

    private void DirectoryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        _connectionModeEdited = false;
        UpdateLocationPreview(inferConnectionMode: true);
        StatusText.Text = string.Empty;
    }

    private void SyncFolderCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingLocationPreview) return;
        _connectionModeEdited = true;
        UpdateLocationPreview(inferConnectionMode: false);
    }

    private void UseDefault_Click(object sender, RoutedEventArgs e)
    {
        DirectoryBox.Text = _defaultDirectory;
        StatusText.Text = string.Empty;
    }

    private void CloudProviderBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        UpdateCloudProviderPanels();
        UpdateCloudConnectionState();
    }

    private void UpdateCloudProviderPanels()
    {
        var isOneDrive = SelectedCloudProviderId() == CloudBackupProviderIds.OneDrive;
        OneDriveSettingsPanel.Visibility = isOneDrive ? Visibility.Visible : Visibility.Collapsed;
        WebDavSettingsPanel.Visibility = isOneDrive ? Visibility.Collapsed : Visibility.Visible;
        DeviceAuthorizationPanel.Visibility = isOneDrive && _deviceAuthorization is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void ConnectCloud_Click(object sender, RoutedEventArgs e)
    {
        if (_cloudBusy) return;
        CloudBackupSettings draft;
        try { draft = BuildCloudSettings(requireConnectionValues: true); }
        catch (Exception error)
        {
            SetCloudStatus(error.Message, isError: true);
            return;
        }

        CloudBackupCredential? credential = null;
        if (draft.ProviderId == CloudBackupProviderIds.WebDav)
        {
            if (string.IsNullOrWhiteSpace(WebDavUserNameBox.Text)
                || string.IsNullOrWhiteSpace(WebDavPasswordBox.Password))
            {
                SetCloudStatus("请填写 WebDAV 用户名和应用密码。", isError: true);
                return;
            }
            credential = new CloudBackupCredential
            {
                UserName = WebDavUserNameBox.Text.Trim(),
                Password = WebDavPasswordBox.Password,
                AccountLabel = WebDavUserNameBox.Text.Trim(),
            };
        }

        BeginCloudOperation();
        _deviceAuthorization = null;
        UpdateCloudProviderPanels();
        var progress = new Progress<CloudBackupProgress>(value =>
        {
            SetCloudStatus(value.Message);
            if (value.DeviceAuthorization is not { } authorization) return;
            _deviceAuthorization = authorization;
            DeviceCodeText.Text = authorization.UserCode;
            UpdateCloudProviderPanels();
        });
        try
        {
            var result = await _cloudCoordinator.ConnectAsync(
                draft, credential, progress, _cloudOperationCancellation!.Token);
            if (!result.IsSuccess || result.Value is null)
            {
                SetCloudStatus(result.Message, isError: true);
                return;
            }
            _cloudSettings = _cloudCoordinator.Settings;
            _deviceAuthorization = null;
            SetCloudStatus($"已连接 {result.Value.ProviderDisplayName} · {result.Value.AccountDisplayName}");
            UpdateCloudConnectionState();
            UpdateCloudProviderPanels();
            await RefreshCloudVersionsAsync();
        }
        catch (OperationCanceledException)
        {
            SetCloudStatus("连接已取消。", isError: true);
        }
        catch (Exception error)
        {
            SetCloudStatus($"连接失败：{error.Message}", isError: true);
        }
        finally
        {
            EndCloudOperation();
        }
    }

    private async void DisconnectCloud_Click(object sender, RoutedEventArgs e)
    {
        if (_cloudBusy) return;
        var providerId = SelectedCloudProviderId();
        BeginCloudOperation();
        try
        {
            await _cloudCoordinator.DisconnectAsync(providerId, _cloudOperationCancellation!.Token);
            _cloudSettings = _cloudCoordinator.Settings;
            CloudVersionList.ItemsSource = null;
            CloudVersionEmptyText.Text = "连接后可查看云端历史版本";
            CloudVersionEmptyText.Visibility = Visibility.Visible;
            SetCloudStatus("连接和本机保存的登录凭据已移除。");
            UpdateCloudConnectionState();
        }
        catch (Exception error)
        {
            SetCloudStatus($"断开失败：{error.Message}", isError: true);
        }
        finally
        {
            EndCloudOperation();
        }
    }

    private void OpenDeviceAuthorization_Click(object sender, RoutedEventArgs e)
    {
        if (_deviceAuthorization is null) return;
        try
        {
            Process.Start(new ProcessStartInfo(_deviceAuthorization.VerificationUri) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            SetCloudStatus($"无法打开验证页：{error.Message}", isError: true);
        }
    }

    private async void RefreshCloudVersions_Click(object sender, RoutedEventArgs e) =>
        await RefreshCloudVersionsAsync();

    private async Task RefreshCloudVersionsAsync()
    {
        if (_cloudBusy) return;
        BeginCloudOperation();
        try
        {
            SetCloudStatus("正在读取云端版本...");
            var result = await _cloudCoordinator.ListAsync(_cloudOperationCancellation!.Token);
            if (!result.IsSuccess || result.Value is null)
            {
                CloudVersionList.ItemsSource = null;
                CloudVersionEmptyText.Text = result.Message;
                CloudVersionEmptyText.Visibility = Visibility.Visible;
                SetCloudStatus(result.Message, isError: true);
                return;
            }
            var items = result.Value
                .Where(item => !item.IsDirectory
                               && item.Name.StartsWith("library-", StringComparison.OrdinalIgnoreCase)
                               && item.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => item.LastModifiedAt)
                .Select(item => new CloudBackupItemView(item))
                .ToList();
            CloudVersionList.ItemsSource = items;
            CloudVersionEmptyText.Text = items.Count == 0 ? "云端还没有书库版本" : string.Empty;
            CloudVersionEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SetCloudStatus(items.Count == 0 ? "连接可用，等待首次上传。" : $"已读取 {items.Count} 个云端版本");
            UpdateCloudConnectionState();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            SetCloudStatus($"读取云端版本失败：{error.Message}", isError: true);
        }
        finally
        {
            EndCloudOperation();
        }
    }

    private void CloudVersionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => UpdateCloudVersionButtons();

    private void UpdateCloudVersionButtons()
    {
        var selected = CloudVersionList.SelectedItem is CloudBackupItemView;
        DownloadCloudVersionButton.IsEnabled = selected && !_cloudBusy;
        RestoreCloudVersionButton.IsEnabled = selected && !_cloudBusy && _restoreCloudBackupAsync is not null;
    }

    private async void DownloadCloudVersion_Click(object sender, RoutedEventArgs e)
    {
        if (CloudVersionList.SelectedItem is not CloudBackupItemView selected || _cloudBusy) return;
        BeginCloudOperation();
        try
        {
            var targetDirectory = Path.GetFullPath(DirectoryBox.Text.Trim());
            var progress = new Progress<CloudBackupProgress>(value => SetCloudStatus(value.Message));
            var result = await _cloudCoordinator.DownloadAsync(
                selected.Item, targetDirectory, progress, _cloudOperationCancellation!.Token);
            SetCloudStatus(result.IsSuccess
                ? $"已下载到本机：{result.Value}"
                : result.Message, !result.IsSuccess);
        }
        catch (Exception error)
        {
            SetCloudStatus($"下载失败：{error.Message}", isError: true);
        }
        finally
        {
            EndCloudOperation();
        }
    }

    private async void RestoreCloudVersion_Click(object sender, RoutedEventArgs e)
    {
        if (CloudVersionList.SelectedItem is not CloudBackupItemView selected
            || _restoreCloudBackupAsync is null
            || _cloudBusy) return;
        if (MessageBox.Show(this,
                $"恢复云端版本“{selected.Title}”吗？\n\n当前书库会先创建本机安全版本。",
                "恢复云端版本", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        BeginCloudOperation();
        try
        {
            SetCloudStatus("正在下载并验证云端版本...");
            await _restoreCloudBackupAsync(selected.Item);
            SetCloudStatus("云端版本已恢复，当前书库已重新载入。");
        }
        catch (Exception error)
        {
            SetCloudStatus($"恢复失败：{error.Message}", isError: true);
        }
        finally
        {
            EndCloudOperation();
        }
    }

    private CloudBackupSettings BuildCloudSettings(bool requireConnectionValues = false)
    {
        var providerId = SelectedCloudProviderId();
        var remoteFolder = RemoteFolderBox.Text.Trim();
        if (remoteFolder.Length == 0) remoteFolder = CloudBackupSettings.DefaultRemoteFolder;
        if (requireConnectionValues
            && providerId == CloudBackupProviderIds.OneDrive
            && string.IsNullOrWhiteSpace(OneDriveClientIdBox.Text))
            throw new InvalidOperationException("请填写 Microsoft 应用 Client ID。");
        if (requireConnectionValues
            && providerId == CloudBackupProviderIds.WebDav
            && !Uri.TryCreate(WebDavEndpointBox.Text.Trim(), UriKind.Absolute, out _))
            throw new InvalidOperationException("请填写完整的 WebDAV 服务地址。");
        return CloudBackupSettings.Normalize(new CloudBackupSettings
        {
            Enabled = _cloudSettings.Enabled
                      && string.Equals(_cloudSettings.ProviderId, providerId, StringComparison.OrdinalIgnoreCase),
            AutoUploadEnabled = CloudAutoUploadCheckBox.IsChecked == true,
            ProviderId = providerId,
            OneDriveClientId = OneDriveClientIdBox.Text.Trim(),
            WebDavEndpoint = WebDavEndpointBox.Text.Trim(),
            WebDavAllowInsecureHttp = AllowInsecureWebDavCheckBox.IsChecked == true,
            RemoteFolder = remoteFolder,
            AccountLabel = _cloudSettings.AccountLabel,
            LastSuccessfulSyncAt = _cloudSettings.LastSuccessfulSyncAt,
        });
    }

    private string SelectedCloudProviderId() =>
        (CloudProviderBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() == CloudBackupProviderIds.WebDav
            ? CloudBackupProviderIds.WebDav
            : CloudBackupProviderIds.OneDrive;

    private void UpdateCloudConnectionState()
    {
        var selectedProvider = SelectedCloudProviderId();
        var connection = _cloudCoordinator.CurrentConnection;
        var connected = connection is not null
                        && string.Equals(connection.ProviderId, selectedProvider, StringComparison.OrdinalIgnoreCase);
        CloudConnectionStateText.Text = connected
            ? $"已连接 · {connection!.AccountDisplayName}"
            : _cloudSettings.Enabled
              && string.Equals(_cloudSettings.ProviderId, selectedProvider, StringComparison.OrdinalIgnoreCase)
                ? "等待恢复连接"
                : "未连接";
        CloudConnectionStateText.Foreground = (Brush)FindResource(connected ? "TealBrush" : "InkFaintBrush");
        CloudConnectionStateBadge.Background = (Brush)FindResource(connected ? "TealSoftBrush" : "PaperSoftBrush");
        DisconnectCloudButton.IsEnabled = !_cloudBusy && (connected
            || string.Equals(_cloudSettings.ProviderId, selectedProvider, StringComparison.OrdinalIgnoreCase));
    }

    private void BeginCloudOperation()
    {
        _cloudBusy = true;
        _cloudOperationCancellation?.Cancel();
        _cloudOperationCancellation?.Dispose();
        _cloudOperationCancellation = new CancellationTokenSource();
        ConnectCloudButton.IsEnabled = false;
        DisconnectCloudButton.IsEnabled = false;
        DownloadCloudVersionButton.IsEnabled = false;
        RestoreCloudVersionButton.IsEnabled = false;
    }

    private void EndCloudOperation()
    {
        _cloudBusy = false;
        ConnectCloudButton.IsEnabled = true;
        UpdateCloudConnectionState();
        UpdateCloudVersionButtons();
    }

    private void SetCloudStatus(string message, bool isError = false)
    {
        CloudStatusText.Foreground = (Brush)FindResource(isError ? "AccentBrush" : "TealBrush");
        CloudStatusText.Text = message;
    }

    private void UpdateLocationPreview(bool inferConnectionMode)
    {
        if (!IsInitialized) return;
        var directory = DirectoryBox.Text.Trim();
        var provider = CloudSyncFolderDiscoveryService.FindContainingProvider(directory, _cloudFolders);
        var preserveInitialProvider = provider is null
                                      && _initialSettings.ConnectionMode == BackupConnectionMode.SyncedFolder
                                      && SamePath(directory, InitialResolvedDirectory());
        if (inferConnectionMode)
        {
            _isUpdatingLocationPreview = true;
            SyncFolderCheckBox.IsChecked = provider is not null || preserveInitialProvider;
            _isUpdatingLocationPreview = false;
        }
        var isSyncedFolder = SyncFolderCheckBox.IsChecked == true;
        if (isSyncedFolder)
        {
            var providerId = provider?.ProviderId ?? _initialSettings.ProviderId;
            ConnectionProviderText.Text = provider?.ProviderName
                                          ?? (preserveInitialProvider
                                              ? CloudSyncFolderDiscoveryService.GetProviderName(providerId)
                                              : "自选网盘同步目录");
            ConnectionModeText.Text = "客户端同步连接";
            ConnectionModeText.Foreground = (Brush)FindResource("TealBrush");
            HeaderConnectionText.Text = "网盘同步备份";
            HeaderConnectionDot.Fill = (Brush)FindResource("TealBrush");
        }
        else
        {
            ConnectionProviderText.Text = SamePath(directory, _defaultDirectory) ? "砚台本机备份" : "自选本机文件夹";
            ConnectionModeText.Text = "仅保存在本机";
            ConnectionModeText.Foreground = (Brush)FindResource("InkFaintBrush");
            HeaderConnectionText.Text = "本机备份";
            HeaderConnectionDot.Fill = (Brush)FindResource("InkFaintBrush");
        }
        ConnectionPathText.Text = directory.Length == 0 ? "尚未选择目录" : directory;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(RetentionBox.Text.Trim(), out var retention)
            || retention is < BackupSettings.MinimumRetentionCount or > BackupSettings.MaximumRetentionCount)
        {
            SetError($"版本数量需要设置为 {BackupSettings.MinimumRetentionCount} 到 {BackupSettings.MaximumRetentionCount}。");
            RetentionBox.Focus();
            RetentionBox.SelectAll();
            return;
        }

        try
        {
            var directory = Path.GetFullPath(DirectoryBox.Text.Trim());
            BackupSettingsStore.ValidateDirectory(directory);
            var provider = CloudSyncFolderDiscoveryService.FindContainingProvider(directory, _cloudFolders);
            var preserveInitialProvider = provider is null
                                          && _initialSettings.ConnectionMode == BackupConnectionMode.SyncedFolder
                                          && SamePath(directory, InitialResolvedDirectory());
            var isSyncedFolder = SyncFolderCheckBox.IsChecked == true;
            Result = new BackupSettings
            {
                DirectoryPath = SamePath(directory, _defaultDirectory) ? string.Empty : directory,
                RetentionCount = retention,
                ConnectionMode = isSyncedFolder ? BackupConnectionMode.SyncedFolder : BackupConnectionMode.LocalFolder,
                ProviderId = isSyncedFolder
                    ? provider?.ProviderId
                      ?? (preserveInitialProvider ? _initialSettings.ProviderId : BackupSettings.CustomSyncProviderId)
                    : BackupSettings.LocalProviderId,
            };
            var cloudSettings = BuildCloudSettings();
            await _cloudCoordinator.SaveSettingsAsync(cloudSettings);
            _cloudSettings = cloudSettings;
            DialogResult = true;
        }
        catch (Exception error)
        {
            SetError($"该目录暂时不可用：{error.Message}");
        }
    }

    private string InitialResolvedDirectory() => string.IsNullOrWhiteSpace(_initialSettings.DirectoryPath)
        ? _defaultDirectory
        : _initialSettings.DirectoryPath;

    private static bool SamePath(string first, string second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second)) return false;
        try
        {
            return string.Equals(
                Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private void SetError(string message)
    {
        StatusText.Foreground = (Brush)FindResource("AccentBrush");
        StatusText.Text = message;
    }

    private void ClampToCurrentWorkArea()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var source = PresentationSource.FromVisual(this);
        if (monitor == IntPtr.Zero
            || !GetMonitorInfo(monitor, ref info)
            || source?.CompositionTarget is null) return;

        var transform = source.CompositionTarget.TransformFromDevice;
        var topLeft = transform.Transform(new Point(info.WorkArea.Left, info.WorkArea.Top));
        var bottomRight = transform.Transform(new Point(info.WorkArea.Right, info.WorkArea.Bottom));
        const double margin = 12;
        var availableWidth = Math.Max(MinWidth, bottomRight.X - topLeft.X - margin * 2);
        var availableHeight = Math.Max(MinHeight, bottomRight.Y - topLeft.Y - margin * 2);
        var targetWidth = Math.Min(ActualWidth, availableWidth);
        var targetHeight = Math.Min(ActualHeight, availableHeight);
        if (ActualWidth > availableWidth) Width = availableWidth;
        if (ActualHeight > availableHeight) Height = availableHeight;
        Left = Math.Clamp(Left, topLeft.X + margin, bottomRight.X - targetWidth - margin);
        Top = Math.Clamp(Top, topLeft.Y + margin, bottomRight.Y - targetHeight - margin);
    }

    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect MonitorArea;
        public NativeRect WorkArea;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}

public sealed class CloudFolderItem
{
    public CloudFolderItem(CloudSyncFolderCandidate candidate)
    {
        ProviderId = candidate.ProviderId;
        ProviderName = candidate.ProviderName;
        RootDirectory = candidate.RootDirectory;
        BackupDirectory = candidate.BackupDirectory;
        IsWritable = candidate.IsWritable;
        StatusText = candidate.StatusText;
    }

    public string ProviderId { get; }
    public string ProviderName { get; }
    public string RootDirectory { get; }
    public string BackupDirectory { get; }
    public bool IsWritable { get; }
    public string StatusText { get; }
}

public sealed class CloudBackupItemView
{
    public CloudBackupItemView(CloudBackupItem item)
    {
        Item = item;
        Title = item.LastModifiedAt?.ToLocalTime().ToString("MM月dd日 HH:mm:ss") ?? item.Name;
        Meta = item.Name;
        SizeText = item.Size switch
        {
            >= 1024 * 1024 => $"{item.Size.Value / 1024d / 1024d:0.0} MB",
            >= 1024 => $"{item.Size.Value / 1024d:0} KB",
            >= 0 => $"{item.Size} B",
            _ => "--",
        };
    }

    public CloudBackupItem Item { get; }
    public string Title { get; }
    public string Meta { get; }
    public string SizeText { get; }
}
