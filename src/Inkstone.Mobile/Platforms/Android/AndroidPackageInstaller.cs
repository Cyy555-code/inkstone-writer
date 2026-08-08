using Android.Content;
using Android.OS;
using Android.Provider;
using Microsoft.Maui.ApplicationModel;

namespace Inkstone.Mobile.Services;

public sealed class AndroidPackageInstaller : IMobilePackageInstaller
{
    public bool CanInstallPackages
    {
        get
        {
            if (Build.VERSION.SdkInt < BuildVersionCodes.O) return true;
            var packageManager = GetContext().PackageManager
                ?? throw new InvalidOperationException("无法读取 Android 安装服务。");
            return packageManager.CanRequestPackageInstalls();
        }
    }

    public Task<PackageInstallLaunchResult> LaunchAsync(string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        if (!File.Exists(packagePath)) throw new FileNotFoundException("已验证的 APK 不存在。", packagePath);

        var context = GetContext();

        if (!CanInstallPackages)
        {
            var permissionIntent = new Intent(Settings.ActionManageUnknownAppSources);
            permissionIntent.SetData(Android.Net.Uri.Parse($"package:{context.PackageName}"));
            permissionIntent.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(permissionIntent);
            return Task.FromResult(new PackageInstallLaunchResult(
                false,
                true,
                "请允许砚台安装未知应用；返回后会自动复核并继续安装。"));
        }

        var authority = $"{context.PackageName}.fileProvider";
        var packageUri = AndroidX.Core.Content.FileProvider.GetUriForFile(
            context,
            authority,
            new Java.IO.File(packagePath));
        var installIntent = new Intent(Intent.ActionView);
        installIntent.SetDataAndType(packageUri, "application/vnd.android.package-archive");
        installIntent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
        context.StartActivity(installIntent);
        return Task.FromResult(new PackageInstallLaunchResult(
            true,
            false,
            "已交给 Android 安装器，请核对版本后确认覆盖安装。"));
    }

    private static Context GetContext() =>
        Platform.CurrentActivity ?? Android.App.Application.Context;
}
