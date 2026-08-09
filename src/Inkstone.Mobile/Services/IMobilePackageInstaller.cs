namespace Inkstone.Mobile.Services;

public interface IMobilePackageInstaller
{
    bool CanInstallPackages { get; }

    Task<PackageInstallLaunchResult> LaunchAsync(
        string packagePath,
        string expectedPackageName,
        long expectedVersionCode);
}

public sealed record PackageInstallLaunchResult(
    bool Started,
    bool PermissionRequired,
    string Message);
