using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inkstone.Core.Models;
using Inkstone.Core.Services;
using Inkstone.Mobile.Services;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;

namespace Inkstone.Mobile.ViewModels;

public partial class AppUpdateViewModel(
    AppUpdateSettingsStore settingsStore,
    AppUpdateService updateService,
    IMobilePackageInstaller packageInstaller) : ObservableObject
{
    private const string AndroidPackageName = "com.inkstone.writer";
    public const string DefaultAndroidFeedUrl =
        "https://github.com/Cyy555-code/Inkstone/releases/download/android-latest/update-manifest-android.json";
    private const string LegacyLatestReleaseFeedUrl =
        "https://github.com/Cyy555-code/Inkstone/releases/latest/download/update-manifest-android.json";

    private AppUpdateSettings _settings = new();
    private AppUpdateCheckResult? _checkResult;
    private CancellationTokenSource? _operationCancellation;
    private string? _verifiedPackagePath;
    private bool _isApplyingSettings;
    private bool _operationCancelledByUser;
    private bool _isWaitingForInstallPermission;

    public string CurrentVersionText => $"v{AppInfo.Current.VersionString} ({AppInfo.Current.BuildString})";

    [ObservableProperty] private bool isInitialized;
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool isDownloading;
    [ObservableProperty] private bool showBusyIndicator;
    [ObservableProperty] private bool canCheck = true;
    [ObservableProperty] private bool canEditSource = true;
    [ObservableProperty] private bool hasStatus = true;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private bool hasRelease;
    [ObservableProperty] private bool hasUpdate;
    [ObservableProperty] private bool isMandatory;
    [ObservableProperty] private bool hasDownloadProgress;
    [ObservableProperty] private bool isProgressIndeterminate;
    [ObservableProperty] private bool isVerified;
    [ObservableProperty] private bool showDownloadAction;
    [ObservableProperty] private bool showInstallAction;
    [ObservableProperty] private bool showCancelAction;
    [ObservableProperty] private string feedUrl = DefaultAndroidFeedUrl;
    [ObservableProperty] private string statusMessage = "点击“检查更新”获取最新 Android 版本。";
    [ObservableProperty] private string lastCheckedText = "尚未检查";
    [ObservableProperty] private string releaseVersionText = string.Empty;
    [ObservableProperty] private string releaseStateText = string.Empty;
    [ObservableProperty] private string releaseDateText = string.Empty;
    [ObservableProperty] private string releaseSizeText = string.Empty;
    [ObservableProperty] private string releaseNotes = string.Empty;
    [ObservableProperty] private string sha256Text = string.Empty;
    [ObservableProperty] private string verificationText = "等待下载";
    [ObservableProperty] private string downloadProgressText = string.Empty;
    [ObservableProperty] private double downloadProgress;

    partial void OnFeedUrlChanged(string value)
    {
        if (_isApplyingSettings || !IsInitialized) return;
        ResetRelease();
        SetStatus("更新源已修改，请保存或直接检查。", false);
    }

    public async Task InitializeAsync()
    {
        if (IsInitialized) return;
        Exception? loadError = null;
        try
        {
            _settings = await settingsStore.LoadAsync();
        }
        catch (Exception error) when (
            error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _settings = new AppUpdateSettings();
            loadError = error;
        }

        var storedFeed = _settings.FeedUrl.Trim();
        var migrateLegacyFeed = storedFeed.Length == 0
            || string.Equals(storedFeed, LegacyLatestReleaseFeedUrl, StringComparison.OrdinalIgnoreCase);
        _isApplyingSettings = true;
        FeedUrl = migrateLegacyFeed ? DefaultAndroidFeedUrl : storedFeed;
        _isApplyingSettings = false;
        Exception? migrationSaveError = null;
        if (loadError is null
            && migrateLegacyFeed
            && !string.Equals(_settings.FeedUrl, FeedUrl, StringComparison.Ordinal))
        {
            _settings.FeedUrl = FeedUrl;
            try
            {
                await settingsStore.SaveAsync(_settings);
            }
            catch (Exception error)
            {
                migrationSaveError = error;
            }
        }
        LastCheckedText = _settings.LastCheckedAtUtc is { } checkedAt
            ? $"上次检查 {checkedAt.ToLocalTime():MM-dd HH:mm}"
            : "尚未检查";
        IsInitialized = true;
        RefreshActions();
        if (loadError is not null)
        {
            SetStatus("更新配置无法读取，已临时使用默认源；原配置文件没有被覆盖。", true);
        }
        else if (migrationSaveError is not null)
        {
            SetStatus(
                $"已切换到 Android 独立更新通道，但暂时无法保存配置：{migrationSaveError.Message}",
                true);
        }
    }

    public void CancelActiveOperation()
    {
        if (_operationCancellation is null) return;
        _operationCancelledByUser = true;
        _operationCancellation.Cancel();
    }

    public async Task ResumePendingInstallAsync()
    {
        if (!_isWaitingForInstallPermission || IsBusy) return;
        if (string.IsNullOrWhiteSpace(_verifiedPackagePath) || !File.Exists(_verifiedPackagePath))
        {
            _isWaitingForInstallPermission = false;
            IsVerified = false;
            VerificationText = "APK 已不存在";
            SetStatus("待安装的 APK 已被系统清理，请重新下载。", true);
            RefreshActions();
            return;
        }

        try
        {
            if (!packageInstaller.CanInstallPackages)
            {
                SetStatus("尚未允许砚台安装未知应用；授权后返回即可继续安装。", false);
                return;
            }

            _isWaitingForInstallPermission = false;
            SetStatus("安装权限已允许，正在继续安装…", false);
            await InstallVerifiedPackageAsync();
        }
        catch (Exception error)
        {
            SetStatus($"无法继续安装：{AppUpdateService.GetFriendlyErrorMessage(error)}", true);
        }
    }

    [RelayCommand]
    private async Task SaveSourceAsync()
    {
        if (IsBusy) return;
        try
        {
            var source = ValidateFeed();
            _settings.FeedUrl = source;
            await settingsStore.SaveAsync(_settings);
            SetStatus("Android 更新源已保存。", false);
        }
        catch (Exception error)
        {
            SetStatus(error.Message, true);
        }
    }

    [RelayCommand]
    private async Task CheckAsync()
    {
        if (IsBusy) return;
        CancellationTokenSource? cancellation = null;
        BeginBusy(downloading: false);
        try
        {
            var source = ValidateFeed();
            _settings.FeedUrl = source;
            await settingsStore.SaveAsync(_settings);
            cancellation = BeginOperation(TimeSpan.FromSeconds(30));
            SetStatus("正在连接 Android 更新源…", false);
            var result = await updateService.CheckAsync(
                source,
                AppInfo.Current.VersionString,
                GetCurrentVersionCode(),
                cancellation.Token);
            EnsureAndroidPackage(result.Manifest);
            _checkResult = result;
            _verifiedPackagePath = null;
            _isWaitingForInstallPermission = false;
            HasRelease = true;
            HasUpdate = result.IsUpdateAvailable;
            IsMandatory = result.IsMandatory;
            ReleaseVersionText = $"砚台 v{result.Manifest.Version} ({result.Manifest.VersionCode})";
            ReleaseStateText = result.IsMandatory
                ? "必须更新"
                : result.IsUpdateAvailable ? "发现新版本" : "当前最新";
            ReleaseDateText = result.Manifest.ReleaseDate == default
                ? "发布日期未提供"
                : result.Manifest.ReleaseDate.ToLocalTime().ToString("yyyy-MM-dd");
            ReleaseSizeText = result.Manifest.InstallerSizeBytes > 0
                ? FormatBytes(result.Manifest.InstallerSizeBytes)
                : "大小由服务器返回";
            ReleaseNotes = string.IsNullOrWhiteSpace(result.Manifest.ReleaseNotes)
                ? "本次更新未提供更新日志。"
                : result.Manifest.ReleaseNotes;
            Sha256Text = GroupSha256(result.Manifest.Sha256);
            IsVerified = result.IsUpdateAvailable
                && await RestoreDownloadedPackageAsync(result.Manifest, cancellation.Token);
            VerificationText = result.IsUpdateAvailable
                ? IsVerified ? "已下载，SHA-256 复核通过" : "等待下载并校验"
                : "无需下载";
            _settings.LastCheckedAtUtc = DateTimeOffset.UtcNow;
            await settingsStore.SaveAsync(_settings);
            LastCheckedText = $"刚刚检查 · {DateTime.Now:HH:mm}";
            SetStatus(result.IsUpdateAvailable
                ? IsVerified
                    ? $"发现 Android 新版本 v{result.Manifest.Version}，已复用校验通过的 APK。"
                    : $"发现 Android 新版本 v{result.Manifest.Version}。"
                : "当前已是最新版本。", false);
        }
        catch (OperationCanceledException)
        {
            SetStatus(_operationCancelledByUser
                ? "检查已取消。"
                : "连接更新服务器超时，请检查网络后重试。", true);
        }
        catch (HttpRequestException error)
            when (error.StatusCode == System.Net.HttpStatusCode.NotFound && IsOfficialFeed(FeedUrl))
        {
            SetStatus(
                "Android 更新通道尚未发布清单（HTTP 404）。这不是手机断网；发布 android-latest APK 和清单后即可正常检查。",
                true);
        }
        catch (Exception error)
        {
            SetStatus($"检查失败：{AppUpdateService.GetFriendlyErrorMessage(error)}", true);
        }
        finally
        {
            EndOperation(cancellation);
            EndBusy();
        }
    }

    [RelayCommand]
    private async Task DownloadAsync()
    {
        if (IsBusy || _checkResult?.IsUpdateAvailable != true) return;
        CancellationTokenSource? cancellation = null;
        BeginBusy(downloading: true);
        try
        {
            EnsureAndroidPackage(_checkResult.Manifest);
            cancellation = BeginOperation();
            HasDownloadProgress = true;
            IsProgressIndeterminate = true;
            DownloadProgress = 0;
            DownloadProgressText = "准备下载…";
            VerificationText = "等待下载完成";
            SetStatus("正在下载 APK，完成后自动校验 SHA-256…", false);
            var progress = new Progress<UpdateDownloadProgress>(UpdateDownloadProgress);
            var fileName = GetPackageFileName(_checkResult.Manifest);
            _verifiedPackagePath = await updateService.DownloadPackageAsync(
                _checkResult.Manifest,
                GetUpdateDirectory(),
                fileName,
                progress,
                cancellation.Token);
            DownloadProgress = 1;
            IsProgressIndeterminate = false;
            DownloadProgressText = $"已完成 · {FormatBytes(new FileInfo(_verifiedPackagePath).Length)}";
            VerificationText = "SHA-256 校验通过";
            IsVerified = true;
            SetStatus("APK 下载完成，SHA-256 校验通过。", false);
        }
        catch (OperationCanceledException)
        {
            VerificationText = "下载已取消";
            SetStatus("下载已取消，未完成文件已清理。", false);
        }
        catch (Exception error)
        {
            _verifiedPackagePath = null;
            _isWaitingForInstallPermission = false;
            IsVerified = false;
            VerificationText = "校验未通过";
            SetStatus($"下载失败：{AppUpdateService.GetFriendlyErrorMessage(error)}", true);
        }
        finally
        {
            EndOperation(cancellation);
            EndBusy();
        }
    }

    [RelayCommand]
    private void CancelDownload()
    {
        if (!IsDownloading) return;
        SetStatus("正在取消下载…", false);
        CancelActiveOperation();
    }

    [RelayCommand]
    private Task InstallAsync() => InstallVerifiedPackageAsync();

    private async Task InstallVerifiedPackageAsync()
    {
        if (IsBusy || !IsVerified || _checkResult is null) return;
        if (string.IsNullOrWhiteSpace(_verifiedPackagePath) || !File.Exists(_verifiedPackagePath))
        {
            _isWaitingForInstallPermission = false;
            IsVerified = false;
            VerificationText = "APK 已不存在";
            SetStatus("已验证的 APK 不存在，请重新下载。", true);
            RefreshActions();
            return;
        }

        BeginBusy(downloading: false);
        try
        {
            SetStatus("安装前再次校验 SHA-256…", false);
            if (!await AppUpdateService.VerifySha256Async(
                    _verifiedPackagePath,
                    _checkResult.Manifest.Sha256))
                throw new InvalidDataException("安装前 SHA-256 复核失败，已阻止安装。");
            var result = await packageInstaller.LaunchAsync(
                _verifiedPackagePath,
                AndroidPackageName,
                _checkResult.Manifest.VersionCode
                    ?? throw new InvalidDataException("Android 更新清单缺少 versionCode。"));
            _isWaitingForInstallPermission = result.PermissionRequired;
            SetStatus(result.Message, false);
        }
        catch (Exception error)
        {
            SetStatus($"无法打开安装器：{AppUpdateService.GetFriendlyErrorMessage(error)}", true);
        }
        finally
        {
            EndBusy();
        }
    }

    private void UpdateDownloadProgress(UpdateDownloadProgress progress)
    {
        IsProgressIndeterminate = progress.Percentage is null;
        if (progress.Percentage is { } percentage)
        {
            DownloadProgress = percentage / 100d;
            if (percentage >= 100)
            {
                VerificationText = "正在校验 SHA-256";
                SetStatus("下载完成，正在校验 SHA-256…", false);
            }
        }
        DownloadProgressText = progress.TotalBytes is > 0
            ? $"{FormatBytes(progress.BytesReceived)} / {FormatBytes(progress.TotalBytes.Value)} · {progress.Percentage:0}%"
            : $"已下载 {FormatBytes(progress.BytesReceived)}";
    }

    private string ValidateFeed()
    {
        var source = FeedUrl.Trim();
        if (source.Length == 0) throw new InvalidDataException("请填写 Android 更新清单地址。");
        _ = AppUpdateService.ValidateUpdateUri(source, "更新清单地址");
        return source;
    }

    private static void EnsureAndroidPackage(AppUpdateManifest manifest)
    {
        var packageUri = AppUpdateService.ValidateUpdateUri(manifest.InstallerUrl, "APK 地址");
        if (!packageUri.AbsolutePath.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("手机端更新清单必须指向 .apk 安装包。");
        if (manifest.VersionCode is not > 0)
            throw new InvalidDataException("Android 更新清单必须包含正整数 versionCode。");
        if (!manifest.IsInstallerSigned)
            throw new InvalidDataException("Android 更新清单必须声明 APK 已签名。");
    }

    private static long GetCurrentVersionCode()
    {
        if (!long.TryParse(AppInfo.Current.BuildString, out var versionCode) || versionCode <= 0)
            throw new InvalidDataException("无法读取当前 Android versionCode，已停止检查更新。");
        return versionCode;
    }

    private async Task<bool> RestoreDownloadedPackageAsync(
        AppUpdateManifest manifest,
        CancellationToken cancellationToken)
    {
        var packagePath = Path.Combine(GetUpdateDirectory(), GetPackageFileName(manifest));
        if (!File.Exists(packagePath)) return false;

        SetStatus("发现已下载的 APK，正在复核文件大小和 SHA-256…", false);
        if (!await AppUpdateService.VerifyDownloadedPackageAsync(manifest, packagePath, cancellationToken))
        {
            TryDeleteCachedPackage(packagePath);
            return false;
        }

        _verifiedPackagePath = packagePath;
        HasDownloadProgress = true;
        IsProgressIndeterminate = false;
        DownloadProgress = 1;
        DownloadProgressText = $"已缓存 · {FormatBytes(new FileInfo(packagePath).Length)}";
        return true;
    }

    private static string GetUpdateDirectory() =>
        Path.Combine(FileSystem.CacheDirectory, "Updates");

    private static string GetPackageFileName(AppUpdateManifest manifest) =>
        $"Inkstone-Android-{SafeVersion(manifest.Version)}.apk";

    private static bool IsOfficialFeed(string value) =>
        string.Equals(value.Trim(), DefaultAndroidFeedUrl, StringComparison.OrdinalIgnoreCase);

    private static void TryDeleteCachedPackage(string packagePath)
    {
        try
        {
            File.Delete(packagePath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private CancellationTokenSource BeginOperation(TimeSpan? timeout = null)
    {
        _operationCancellation?.Cancel();
        _operationCancellation?.Dispose();
        _operationCancelledByUser = false;
        _operationCancellation = timeout is { } value
            ? new CancellationTokenSource(value)
            : new CancellationTokenSource();
        return _operationCancellation;
    }

    private void EndOperation(CancellationTokenSource? cancellation)
    {
        if (cancellation is null || !ReferenceEquals(_operationCancellation, cancellation)) return;
        _operationCancellation.Dispose();
        _operationCancellation = null;
        _operationCancelledByUser = false;
    }

    private void BeginBusy(bool downloading)
    {
        IsBusy = true;
        IsDownloading = downloading;
        ShowBusyIndicator = !downloading;
        RefreshActions();
    }

    private void EndBusy()
    {
        IsBusy = false;
        IsDownloading = false;
        ShowBusyIndicator = false;
        RefreshActions();
    }

    private void RefreshActions()
    {
        CanCheck = !IsBusy;
        CanEditSource = !IsBusy;
        ShowCancelAction = IsDownloading;
        ShowDownloadAction = HasUpdate && !IsVerified && !IsDownloading;
        ShowInstallAction = HasUpdate && IsVerified && !IsDownloading;
    }

    private void ResetRelease()
    {
        _checkResult = null;
        _verifiedPackagePath = null;
        _isWaitingForInstallPermission = false;
        HasRelease = false;
        HasUpdate = false;
        IsMandatory = false;
        IsVerified = false;
        HasDownloadProgress = false;
        IsProgressIndeterminate = false;
        DownloadProgress = 0;
        DownloadProgressText = string.Empty;
        VerificationText = "等待下载";
        RefreshActions();
    }

    private void SetStatus(string message, bool error)
    {
        StatusMessage = message;
        HasError = error;
        HasStatus = true;
    }

    private static string SafeVersion(string value) =>
        string.Concat(value.Where(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_'));

    private static string GroupSha256(string value)
    {
        var normalized = value.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        return string.Join(" ", Enumerable.Range(0, normalized.Length / 8)
            .Select(index => normalized.Substring(index * 8, 8)));
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024L * 1024L => $"{bytes / (1024d * 1024d * 1024d):0.0} GB",
        >= 1024L * 1024L => $"{bytes / (1024d * 1024d):0.0} MB",
        >= 1024L => $"{bytes / 1024d:0.0} KB",
        _ => $"{bytes} B",
    };

}
