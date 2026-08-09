using System.Text.Json;

namespace Inkstone.Core.Services;

public sealed record CloudSyncFolderCandidate(
    string ProviderId,
    string ProviderName,
    string RootDirectory,
    string BackupDirectory,
    bool IsWritable,
    string StatusText);

public static class CloudSyncFolderDiscoveryService
{
    public const string BackupFolderName = "Inkstone Backups";

    private static readonly ProviderDefinition[] Providers =
    [
        new("onedrive", "OneDrive", ["OneDrive", "OneDriveConsumer", "OneDriveCommercial"], ["OneDrive"]),
        new("dropbox", "Dropbox", [], ["Dropbox"]),
        new("nutstore", "坚果云", [], ["Nutstore", "坚果云"]),
        new("baidu", "百度网盘", [], ["BaiduNetdisk", "BaiduNetdiskWorkspace", "百度网盘", "百度网盘同步空间"]),
        new("aliyun", "阿里云盘", [], ["AliyunDrive", "Alibaba Cloud Drive", "阿里云盘"]),
        new("weiyun", "腾讯微云", [], ["Weiyun", "微云同步盘"]),
        new("google-drive", "Google Drive", ["GoogleDrive"], ["Google Drive"]),
        new("icloud", "iCloud Drive", ["iCloudDrive"], ["iCloudDrive"]),
    ];

    public static IReadOnlyList<CloudSyncFolderCandidate> Discover(
        string? userProfile = null,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        userProfile = ResolveUserProfile(userProfile, environment);
        var discovered = new List<CloudSyncFolderCandidate>();
        var seenPaths = new HashSet<string>(PathComparer);

        foreach (var provider in Providers)
        {
            foreach (var variable in provider.EnvironmentVariables)
                AddCandidate(provider, EnvironmentValue(variable, environment), discovered, seenPaths);
            foreach (var folderName in provider.KnownFolderNames)
                AddCandidate(provider, Path.Combine(userProfile, folderName), discovered, seenPaths);
        }

        AddOneDriveOrganizationFolders(userProfile, discovered, seenPaths);
        AddDropboxConfigurationFolders(environment, discovered, seenPaths);
        return discovered
            .OrderByDescending(candidate => candidate.IsWritable)
            .ThenBy(candidate => ProviderOrder(candidate.ProviderId))
            .ThenBy(candidate => candidate.RootDirectory, PathComparer)
            .ToList();
    }

    public static CloudSyncFolderCandidate? FindContainingProvider(
        string directory,
        IEnumerable<CloudSyncFolderCandidate> candidates)
    {
        if (string.IsNullOrWhiteSpace(directory)) return null;
        string fullPath;
        try { fullPath = Path.GetFullPath(directory); }
        catch { return null; }

        return candidates
            .Where(candidate => IsSameOrChildPath(fullPath, candidate.RootDirectory))
            .OrderByDescending(candidate => candidate.RootDirectory.Length)
            .FirstOrDefault();
    }

    public static string GetProviderName(string? providerId) =>
        Providers.FirstOrDefault(provider =>
            string.Equals(provider.Id, providerId, StringComparison.OrdinalIgnoreCase))?.Name
        ?? "网盘同步目录";

    public static bool IsKnownProvider(string? providerId) =>
        Providers.Any(provider => string.Equals(provider.Id, providerId, StringComparison.OrdinalIgnoreCase));

    private static void AddCandidate(
        ProviderDefinition provider,
        string? path,
        ICollection<CloudSyncFolderCandidate> candidates,
        ISet<string> seenPaths)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string fullPath;
        try { fullPath = Path.GetFullPath(path.Trim().Trim('"')).TrimEnd(Path.DirectorySeparatorChar); }
        catch { return; }
        if (!Directory.Exists(fullPath) || !seenPaths.Add(fullPath)) return;

        var writable = CanWrite(fullPath);
        candidates.Add(new CloudSyncFolderCandidate(
            provider.Id,
            provider.Name,
            fullPath,
            Path.Combine(fullPath, BackupFolderName),
            writable,
            writable ? "已连接 · 可写" : "已找到 · 当前不可写"));
    }

    private static void AddOneDriveOrganizationFolders(
        string userProfile,
        ICollection<CloudSyncFolderCandidate> candidates,
        ISet<string> seenPaths)
    {
        try
        {
            var provider = Providers.First(item => item.Id == "onedrive");
            foreach (var path in Directory.EnumerateDirectories(userProfile, "OneDrive - *", SearchOption.TopDirectoryOnly))
                AddCandidate(provider, path, candidates, seenPaths);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // A restricted profile can still use environment-variable and manual selection paths.
        }
    }

    private static void AddDropboxConfigurationFolders(
        IReadOnlyDictionary<string, string?>? environment,
        ICollection<CloudSyncFolderCandidate> candidates,
        ISet<string> seenPaths)
    {
        var provider = Providers.First(item => item.Id == "dropbox");
        foreach (var baseDirectory in new[]
                 {
                     EnvironmentValue("APPDATA", environment),
                     EnvironmentValue("LOCALAPPDATA", environment),
                 })
        {
            if (string.IsNullOrWhiteSpace(baseDirectory)) continue;
            var configPath = Path.Combine(baseDirectory, "Dropbox", "info.json");
            if (!File.Exists(configPath)) continue;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(configPath));
                foreach (var account in document.RootElement.EnumerateObject())
                {
                    if (account.Value.TryGetProperty("path", out var pathElement))
                        AddCandidate(provider, pathElement.GetString(), candidates, seenPaths);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                                          or InvalidOperationException or System.Security.SecurityException)
            {
                // A damaged client config should not block other providers or manual selection.
            }
        }
    }

    private static bool CanWrite(string directory)
    {
        var probePath = Path.Combine(directory, $".inkstone-cloud-probe-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(probePath, "inkstone");
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
                                      or System.Security.SecurityException)
        {
            return false;
        }
        finally
        {
            try { if (File.Exists(probePath)) File.Delete(probePath); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                          or System.Security.SecurityException) { }
        }
    }

    private static string ResolveUserProfile(
        string? userProfile,
        IReadOnlyDictionary<string, string?>? environment)
    {
        var value = string.IsNullOrWhiteSpace(userProfile)
            ? EnvironmentValue("USERPROFILE", environment)
            : userProfile;
        if (string.IsNullOrWhiteSpace(value))
            value = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.GetFullPath(value);
    }

    private static string? EnvironmentValue(
        string name,
        IReadOnlyDictionary<string, string?>? environment)
    {
        if (environment is null) return Environment.GetEnvironmentVariable(name);
        var pair = environment.FirstOrDefault(item => string.Equals(item.Key, name, StringComparison.OrdinalIgnoreCase));
        return pair.Key is null ? null : pair.Value;
    }

    private static bool IsSameOrChildPath(string candidate, string parent)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(parent), Path.GetFullPath(candidate));
        return relative == "."
               || (!Path.IsPathRooted(relative)
                   && relative != ".."
                   && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                   && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal));
    }

    private static int ProviderOrder(string providerId) =>
        Array.FindIndex(Providers, provider => provider.Id == providerId) is var index && index >= 0
            ? index
            : int.MaxValue;

    private static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private sealed record ProviderDefinition(
        string Id,
        string Name,
        string[] EnvironmentVariables,
        string[] KnownFolderNames);
}
