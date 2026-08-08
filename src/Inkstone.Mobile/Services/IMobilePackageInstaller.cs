namespace Inkstone.Mobile.Services;

public interface IMobilePackageInstaller
{
    bool CanInstallPackages { get; }

    Task<PackageInstallLaunchResult> LaunchAsync(string packagePath);
}

public sealed record PackageInstallLaunchResult(
    bool Started,
    bool PermissionRequired,
    string Message);
