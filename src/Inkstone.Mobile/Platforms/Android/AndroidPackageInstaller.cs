using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Microsoft.Maui.ApplicationModel;
using System.Security.Cryptography;

namespace Inkstone.Mobile.Services;

public sealed class AndroidPackageInstaller : IMobilePackageInstaller
{
    private const string OfficialPackageName = "com.inkstone.writer";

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

    public Task<PackageInstallLaunchResult> LaunchAsync(
        string packagePath,
        string expectedPackageName,
        long expectedVersionCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedPackageName);
        if (expectedVersionCode <= 0)
            throw new ArgumentOutOfRangeException(nameof(expectedVersionCode), "更新清单中的 versionCode 必须是正整数。");
        if (!File.Exists(packagePath)) throw new FileNotFoundException("已验证的 APK 不存在。", packagePath);

        var context = GetContext();
        ValidatePackage(context, packagePath, expectedPackageName, expectedVersionCode);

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
        installIntent.ClipData = ClipData.NewRawUri("Inkstone update", packageUri);
        installIntent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
        context.StartActivity(installIntent);
        return Task.FromResult(new PackageInstallLaunchResult(
            true,
            false,
            "已交给 Android 安装器，请核对版本后确认覆盖安装。"));
    }

    private static Context GetContext() =>
        Platform.CurrentActivity ?? Android.App.Application.Context;

    private static void ValidatePackage(
        Context context,
        string packagePath,
        string expectedPackageName,
        long expectedVersionCode)
    {
        if (!string.Equals(expectedPackageName, OfficialPackageName, StringComparison.Ordinal)
            || !string.Equals(context.PackageName, OfficialPackageName, StringComparison.Ordinal))
            throw new InvalidDataException("更新目标包名不是 com.inkstone.writer，已阻止安装。");

        var packageManager = context.PackageManager
            ?? throw new InvalidOperationException("无法读取 Android 安装服务。");
        var flags = OperatingSystem.IsAndroidVersionAtLeast(28)
            ? PackageInfoFlags.SigningCertificates
            : PackageInfoFlags.Signatures;
        var candidate = packageManager.GetPackageArchiveInfo(packagePath, flags)
            ?? throw new InvalidDataException("无法解析 APK，文件可能损坏或不是有效的 Android 安装包。");
        var current = packageManager.GetPackageInfo(context.PackageName!, flags)
            ?? throw new InvalidOperationException("无法读取当前砚台的安装信息。");

        if (!string.Equals(candidate.PackageName, OfficialPackageName, StringComparison.Ordinal))
            throw new InvalidDataException(
                $"APK 包名“{candidate.PackageName ?? "未知"}”不是 {OfficialPackageName}，已阻止安装。");

        var candidateVersionCode = GetVersionCode(candidate);
        var currentVersionCode = GetVersionCode(current);
        if (candidateVersionCode != expectedVersionCode)
            throw new InvalidDataException(
                $"APK versionCode {candidateVersionCode} 与更新清单 {expectedVersionCode} 不一致，已阻止安装。");
        if (candidateVersionCode <= currentVersionCode)
            throw new InvalidDataException(
                $"APK versionCode {candidateVersionCode} 未高于当前版本 {currentVersionCode}，已阻止降级或重复安装。");

        var currentSigners = GetSignerFingerprints(current);
        var candidateSigners = GetSignerFingerprints(candidate);
        if (currentSigners.Count == 0 || candidateSigners.Count == 0)
            throw new InvalidDataException("无法读取 APK 签名证书，文件可能损坏或未签名。");
        if (!currentSigners.SetEquals(candidateSigners))
            throw new InvalidDataException(
                "APK 签名证书与当前砚台不一致，已阻止安装，以确保作品数据可以安全继承。");
    }

    private static long GetVersionCode(PackageInfo packageInfo)
    {
        return OperatingSystem.IsAndroidVersionAtLeast(28)
            ? packageInfo.LongVersionCode
            : packageInfo.VersionCode;
    }

    private static HashSet<string> GetSignerFingerprints(PackageInfo packageInfo)
    {
        IList<Signature>? signatures = OperatingSystem.IsAndroidVersionAtLeast(28)
            ? packageInfo.SigningInfo?.GetApkContentsSigners()
            : packageInfo.Signatures;
        var fingerprints = new HashSet<string>(StringComparer.Ordinal);
        if (signatures is null) return fingerprints;
        foreach (var signature in signatures)
        {
            var certificate = signature.ToByteArray();
            if (certificate is not { Length: > 0 }) continue;
            fingerprints.Add(Convert.ToHexString(SHA256.HashData(certificate)));
        }
        return fingerprints;
    }
}
