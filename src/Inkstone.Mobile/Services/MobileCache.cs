using Microsoft.Maui.Storage;

namespace Inkstone.Mobile.Services;

/// <summary>
/// Keeps generated transfer files and downloaded update packages out of the app root
/// and removes abandoned cache entries without touching the user's library.
/// </summary>
public static class MobileCache
{
    public const string Transfers = "Transfers";
    public const string Updates = "Updates";

    private static readonly TimeSpan StaleAge = TimeSpan.FromDays(3);

    public static string GetDirectory(string bucket)
    {
        if (bucket is not (Transfers or Updates))
            throw new ArgumentException("Unknown mobile cache bucket.", nameof(bucket));

        var directory = Path.Combine(FileSystem.CacheDirectory, bucket);
        Directory.CreateDirectory(directory);
        return directory;
    }

    public static string GetPath(string bucket, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var directory = GetDirectory(bucket);
        var safeName = Path.GetFileName(fileName);
        if (!string.Equals(safeName, fileName, StringComparison.Ordinal)
            || safeName is "." or "..")
            throw new ArgumentException("Cache file name must not contain a directory path.", nameof(fileName));
        return Path.Combine(directory, safeName);
    }

    public static void CleanupStaleFiles()
    {
        try
        {
            var cutoff = DateTime.UtcNow - StaleAge;
            foreach (var bucket in new[] { Transfers, Updates })
                CleanupDirectory(Path.Combine(FileSystem.CacheDirectory, bucket), cutoff);

            // Older releases used these temporary import folders directly under CacheDirectory.
            foreach (var directory in Directory.EnumerateDirectories(FileSystem.CacheDirectory, "manuscript-*"))
                TryDeleteIfStale(directory, cutoff);
        }
        catch (Exception error) when (error is IOException
                                      or UnauthorizedAccessException
                                      or System.Security.SecurityException)
        {
            System.Diagnostics.Debug.WriteLine($"Mobile cache cleanup skipped: {error.Message}");
        }
    }

    private static void CleanupDirectory(string directory, DateTime cutoff)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
            TryDeleteIfStale(file, cutoff);
        foreach (var child in Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly))
            TryDeleteIfStale(child, cutoff);
    }

    private static void TryDeleteIfStale(string path, DateTime cutoff)
    {
        try
        {
            var lastWrite = File.GetLastWriteTimeUtc(path);
            if (lastWrite >= cutoff) return;
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
            else if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception error) when (error is IOException
                                      or UnauthorizedAccessException
                                      or System.Security.SecurityException)
        {
            System.Diagnostics.Debug.WriteLine($"Mobile cache entry could not be removed: {error.Message}");
        }
    }
}
